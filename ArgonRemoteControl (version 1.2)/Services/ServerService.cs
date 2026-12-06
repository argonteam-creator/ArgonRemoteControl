using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ArgonRemoteControl.Network;

namespace ArgonRemoteControl.Services;

/// <summary>Принимает только TLS-соединения, подтверждённые пользователями на обоих компьютерах.</summary>
public sealed class ServerService : IAsyncDisposable
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private readonly SemaphoreSlim _handshakeGate = new(16, 16);
    private readonly ConcurrentDictionary<TcpConnection, AuthRequest> _connections = new();
    private readonly ConcurrentDictionary<int, Task> _handshakes = new();
    private readonly ConcurrentDictionary<string, AuthFailureState> _authFailures = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _activeHandshakesByIp = new(StringComparer.OrdinalIgnoreCase);
    private int _nextHandshakeId;

    private sealed class AuthFailureState
    {
        public readonly object Sync = new();
        public DateTimeOffset WindowStart = DateTimeOffset.UtcNow;
        public DateTimeOffset BlockedUntil;
        public int Failures;
    }

    private static readonly TimeSpan AuthWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan AuthBlock = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan PairingTimeout = TimeSpan.FromMinutes(2);
    private const int MaxAuthFailuresPerWindow = 5;
    private const int MaxTrackedAuthAddresses = 2048;
    private const int MaxConcurrentHandshakesPerAddress = 3;
    private const int MaxAuthenticatedSessions = 16;
    private readonly SemaphoreSlim _sessionGate = new(MaxAuthenticatedSessions, MaxAuthenticatedSessions);

    public event Action<TcpConnection, AuthRequest>? OnClientConnected;
    public event Action<TcpConnection, AuthRequest>? OnClientDisconnected;
    public event Func<PendingPairingRequest, Task>? OnPairingRequested;
    public event Action<Exception>? OnError;
    public event Action? OnStoppedUnexpectedly;

    public bool IsRunning { get; private set; }
    public int Port { get; private set; }
    public string IpAddress { get; private set; } = "";

    public Task StartAsync(string ip, int port)
    {
        if (IsRunning) return Task.CompletedTask;
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));

        var bindAddress = IPAddress.Parse(ip);
        if (!ArgonRemoteControl.Utils.NetworkHelper.IsLocalLanAddress(bindAddress))
            throw new InvalidOperationException("Сервер можно привязать только к активному локальному IPv4-адресу сетевого адаптера. Привязка ко всем интерфейсам запрещена.");

        // Fail early if the local TLS certificate cannot be loaded.
        _ = CertificateService.GetCertificate();
        var listener = new TcpListener(bindAddress, port);
        listener.Start(32);
        _listener = listener;
        IpAddress = bindAddress.ToString();
        Port = port;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        _acceptTask = AcceptLoopAsync(_cts.Token);
        return Task.CompletedTask;
    }

    public async Task RestartAsync(string ip, int port)
    {
        await StopAsync().ConfigureAwait(false);
        await StartAsync(ip, port).ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (SocketException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested) SafeRaiseError(ex);
                break;
            }

            client.NoDelay = true;
            var sourceIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "неизвестный адрес";
            if (!TryAcquireAddressHandshake(sourceIp))
            {
                client.Dispose();
                continue;
            }

            bool acquired;
            try { acquired = await _handshakeGate.WaitAsync(0, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { ReleaseAddressHandshake(sourceIp); client.Dispose(); break; }
            if (!acquired)
            {
                ReleaseAddressHandshake(sourceIp);
                client.Dispose();
                continue;
            }

            var handshakeId = Interlocked.Increment(ref _nextHandshakeId);
            var handshakeTask = HandleIncomingClientAsync(client, sourceIp, cancellationToken);
            _handshakes[handshakeId] = handshakeTask;
            _ = handshakeTask.ContinueWith(
                completedTask => _handshakes.TryRemove(handshakeId, out _),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        var unexpected = !cancellationToken.IsCancellationRequested;
        IsRunning = false;
        if (unexpected)
        {
            try { _listener?.Stop(); } catch { }
            foreach (var connection in _connections.Keys) connection.Close();
            try { OnStoppedUnexpectedly?.Invoke(); } catch { }
        }
    }

    private async Task HandleIncomingClientAsync(TcpClient client, string sourceIp, CancellationToken cancellationToken)
    {
        SslStream? ssl = null;
        TcpConnection? connection = null;
        var pairingDecisionMade = false;
        var sessionSlotAcquired = false;
        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshakeCts.CancelAfter(PairingTimeout);
        var handshakeToken = handshakeCts.Token;

        try
        {
            if (IsAuthAddressBlocked(sourceIp)) return;

            var serverCertificate = CertificateService.GetCertificate();
            ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = serverCertificate,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificateRequired = false,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, handshakeToken).ConfigureAwait(false);

            var startPacket = await NetworkProtocol.ReadPacketAsync(ssl, handshakeToken, maxPayloadLength: 4096).ConfigureAwait(false);
            if (startPacket.Header.Type != MessageType.PairingStart)
                throw new InvalidDataException("Первое сообщение должно содержать запрос на подтверждение подключения.");

            var start = NetworkProtocol.Deserialize<PairingStartMessage>(startPacket.Data)
                ?? throw new InvalidDataException("Запрос на подключение повреждён или имеет неверный формат.");
            if (!Guid.TryParse(start.DeviceId, out _) ||
                string.IsNullOrWhiteSpace(start.DeviceName) || start.DeviceName.Length > 128 ||
                start.DeviceName.Any(char.IsControl) || start.ClientNonce is null ||
                start.ClientNonce.Length != PairingCodeGenerator.NonceLength)
                throw new InvalidDataException("Данные подключаемого компьютера некорректны.");

            var code = PairingCodeGenerator.CreateCode(serverCertificate.RawData, start.ClientNonce);
            var device = new AuthRequest { DeviceId = start.DeviceId, DeviceName = start.DeviceName };
            using var pending = new PendingPairingRequest(sourceIp, start.DeviceName, code, handshakeToken);
            Task serverDialogTask;
            var pairingRequestedHandler = OnPairingRequested;
            if (pairingRequestedHandler is null)
            {
                pending.SetServerDecision(false);
                serverDialogTask = Task.CompletedTask;
            }
            else
            {
                try
                {
                    serverDialogTask = pairingRequestedHandler.Invoke(pending);
                }
                catch (Exception ex)
                {
                    SafeRaiseError(ex);
                    pending.SetServerDecision(false);
                    serverDialogTask = Task.CompletedTask;
                }
            }

            // The client decision is read while the server-side confirmation dialog is open.
            using var decisionReadCts = CancellationTokenSource.CreateLinkedTokenSource(handshakeToken);
            var clientDecisionTask = ReadClientDecisionAsync(ssl, pending, decisionReadCts.Token);
            var approvedByBothUsers = await pending.WaitForDecisionAsync(handshakeToken).ConfigureAwait(false);
            pairingDecisionMade = true;

            if (!approvedByBothUsers)
            {
                // A client-side rejection also closes the still-open server dialog immediately.
                pending.CancelDialog();
                decisionReadCts.Cancel();
                RegisterAuthFailure(sourceIp);
                try
                {
                    await NetworkProtocol.WritePacketAsync(ssl,
                        new MessageHeader { Type = MessageType.PairingResult },
                        NetworkProtocol.Serialize(new PairingResultMessage
                        {
                            Accepted = false,
                            Error = "Подключение отклонено. Коды не совпали или один из пользователей отказал в подтверждении."
                        }), CancellationToken.None).ConfigureAwait(false);
                }
                catch { /* The peer may already have closed the connection. */ }
                try { await clientDecisionTask.ConfigureAwait(false); } catch { }
                try { await serverDialogTask.ConfigureAwait(false); } catch { }
                return;
            }

            // Approval can only complete after the server dialog has returned true and the client
            // decision packet has been received. Await both tasks to avoid orphaned dialog/read tasks.
            await serverDialogTask.WaitAsync(handshakeToken).ConfigureAwait(false);
            await clientDecisionTask.WaitAsync(handshakeToken).ConfigureAwait(false);

            if (!_sessionGate.Wait(0))
            {
                await NetworkProtocol.WritePacketAsync(ssl,
                    new MessageHeader { Type = MessageType.PairingResult },
                    NetworkProtocol.Serialize(new PairingResultMessage
                    {
                        Accepted = false,
                        Error = $"Сервер уже обслуживает максимальное количество устройств ({MaxAuthenticatedSessions}). Отключите ненужное устройство и повторите попытку."
                    }), handshakeToken).ConfigureAwait(false);
                return;
            }

            sessionSlotAcquired = true;
            await NetworkProtocol.WritePacketAsync(ssl,
                new MessageHeader { Type = MessageType.PairingResult },
                NetworkProtocol.Serialize(new PairingResultMessage { Accepted = true }), handshakeToken).ConfigureAwait(false);
            _authFailures.TryRemove(sourceIp, out _);

            connection = new TcpConnection(client, ssl);
            ssl = null;
            _connections[connection] = device;
            connection.OnConnectionError += SafeRaiseError;
            connection.OnDisconnected += () =>
            {
                _connections.TryRemove(connection, out _);
                try { _sessionGate.Release(); } catch (SemaphoreFullException) { }
                try { OnClientDisconnected?.Invoke(connection, device); }
                catch (Exception ex) { SafeRaiseError(ex); }
            };
            sessionSlotAcquired = false; // The disconnect handler now owns the session slot.

            try { OnClientConnected?.Invoke(connection, device); }
            catch (Exception ex) { SafeRaiseError(ex); connection.Close(); return; }
            connection.StartListening();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (OperationCanceledException) when (handshakeCts.IsCancellationRequested)
        {
            SafeRaiseError(new TimeoutException("Время ожидания подтверждения подключения истекло."));
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                if (!pairingDecisionMade) RegisterAuthFailure(sourceIp);
                SafeRaiseError(ex);
            }
            if (connection is not null) connection.Close();
        }
        finally
        {
            ReleaseAddressHandshake(sourceIp);
            _handshakeGate.Release();
            if (sessionSlotAcquired)
            {
                try { _sessionGate.Release(); } catch (SemaphoreFullException) { }
            }
            if (connection is null)
            {
                try { ssl?.Dispose(); } catch { }
                try { client.Dispose(); } catch { }
            }
        }
    }

    private static async Task ReadClientDecisionAsync(Stream ssl, PendingPairingRequest pending, CancellationToken token)
    {
        try
        {
            var packet = await NetworkProtocol.ReadPacketAsync(ssl, token, maxPayloadLength: 4096).ConfigureAwait(false);
            if (packet.Header.Type != MessageType.PairingDecision)
                throw new InvalidDataException("Получено неожиданное сообщение вместо подтверждения клиента.");
            var decision = NetworkProtocol.Deserialize<PairingDecisionMessage>(packet.Data)
                ?? throw new InvalidDataException("Ответ клиента о совпадении кодов повреждён.");
            pending.SetClientDecision(decision.Accepted);
        }
        catch
        {
            pending.SetClientDecision(false);
            throw;
        }
    }

    private bool TryAcquireAddressHandshake(string sourceIp)
    {
        while (true)
        {
            var current = _activeHandshakesByIp.GetOrAdd(sourceIp, 0);
            if (current >= MaxConcurrentHandshakesPerAddress) return false;
            if (_activeHandshakesByIp.TryUpdate(sourceIp, current + 1, current)) return true;
        }
    }

    private void ReleaseAddressHandshake(string sourceIp)
    {
        while (_activeHandshakesByIp.TryGetValue(sourceIp, out var current))
        {
            if (current <= 1)
            {
                var collection = (ICollection<KeyValuePair<string, int>>)_activeHandshakesByIp;
                if (collection.Remove(new KeyValuePair<string, int>(sourceIp, current))) return;
            }
            else if (_activeHandshakesByIp.TryUpdate(sourceIp, current - 1, current)) return;
        }
    }

    private bool IsAuthAddressBlocked(string sourceIp)
    {
        if (!_authFailures.TryGetValue(sourceIp, out var state)) return false;
        var now = DateTimeOffset.UtcNow;
        lock (state.Sync)
        {
            if (state.BlockedUntil > now) return true;
            if (now - state.WindowStart > AuthWindow)
            {
                state.WindowStart = now;
                state.Failures = 0;
                state.BlockedUntil = default;
            }
            return false;
        }
    }

    private void RegisterAuthFailure(string sourceIp)
    {
        if (_authFailures.Count >= MaxTrackedAuthAddresses && !_authFailures.ContainsKey(sourceIp))
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var pair in _authFailures)
            {
                lock (pair.Value.Sync)
                {
                    if (pair.Value.BlockedUntil <= now && now - pair.Value.WindowStart > AuthWindow)
                        _authFailures.TryRemove(pair.Key, out _);
                }
            }
            if (_authFailures.Count >= MaxTrackedAuthAddresses) return;
        }

        var state = _authFailures.GetOrAdd(sourceIp, _ => new AuthFailureState());
        var nowUtc = DateTimeOffset.UtcNow;
        lock (state.Sync)
        {
            if (nowUtc - state.WindowStart > AuthWindow)
            {
                state.WindowStart = nowUtc;
                state.Failures = 0;
                state.BlockedUntil = default;
            }
            state.Failures++;
            if (state.Failures >= MaxAuthFailuresPerWindow)
                state.BlockedUntil = nowUtc.Add(AuthBlock);
        }
    }

    private void SafeRaiseError(Exception exception)
    {
        try { OnError?.Invoke(exception); } catch { }
    }

    public async Task StopAsync()
    {
        var cts = _cts;
        if (cts is null && !IsRunning) return;
        IsRunning = false;
        try { cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        foreach (var connection in _connections.Keys) connection.Close();
        if (_acceptTask is not null)
        {
            try { await _acceptTask.ConfigureAwait(false); } catch { }
        }
        _connections.Clear();
        var pendingHandshakes = _handshakes.Values.ToArray();
        if (pendingHandshakes.Length > 0)
        {
            try { await Task.WhenAll(pendingHandshakes).ConfigureAwait(false); } catch { }
        }
        _handshakes.Clear();
        cts?.Dispose();
        _cts = null;
        _listener = null;
        _acceptTask = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _handshakeGate.Dispose();
        _sessionGate.Dispose();
    }
}
