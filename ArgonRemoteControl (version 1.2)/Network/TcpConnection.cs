using System.Net.Sockets;

namespace ArgonRemoteControl.Network;

/// <summary>Authenticated, encrypted TCP session. All writes are serialized per connection.</summary>
public sealed class TcpConnection : IDisposable
{
    private readonly TcpClient _client;
    private readonly Stream _stream;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _listenCts = new();
    private Task? _listenTask;
    private int _started;
    private int _closed;

    public event Func<MessageHeader, byte[], Task>? MessageReceived;
    public event Action? OnDisconnected;
    public event Action<Exception>? OnConnectionError;
    public bool IsClosed => Volatile.Read(ref _closed) != 0;
    public string RemoteEndPoint => _client.Client.RemoteEndPoint?.ToString() ?? "Неизвестный адрес";

    public TcpConnection(TcpClient client, Stream secureStream)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _stream = secureStream ?? throw new ArgumentNullException(nameof(secureStream));
    }

    public void StartListening()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("Приём сообщений уже запущен.");
        _listenTask = Task.Run(ListenAsync);
    }

    private async Task ListenAsync()
    {
        try
        {
            while (!_listenCts.IsCancellationRequested && !IsClosed)
            {
                var packet = await NetworkProtocol.ReadPacketAsync(_stream, _listenCts.Token).ConfigureAwait(false);
                var handlers = MessageReceived;
                if (handlers is null) continue;

                foreach (Func<MessageHeader, byte[], Task> handler in handlers.GetInvocationList())
                    await handler(packet.Header, packet.Data).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_listenCts.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (IsClosed) { }
        catch (IOException) when (IsClosed) { }
        catch (Exception ex)
        {
            try { OnConnectionError?.Invoke(ex); } catch { }
        }
        finally
        {
            CloseCore();
        }
    }

    public async Task SendAsync(MessageHeader header, byte[]? data = null, CancellationToken cancellationToken = default)
    {
        if (IsClosed) throw new IOException("Соединение уже закрыто.");
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsClosed) throw new IOException("Соединение уже закрыто.");
            cancellationToken.ThrowIfCancellationRequested();
            // Once a framed packet starts writing, do not cancel halfway through it;
            // a partial write would desynchronise the TCP framing for all later messages.
            await NetworkProtocol.WritePacketAsync(_stream, header, data, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            CloseCore();
            throw;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public void Close() => CloseCore();
    public void Dispose() => CloseCore();

    private void CloseCore()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        try { _listenCts.Cancel(); } catch { }
        try { _stream.Dispose(); } catch { }
        try { _client.Close(); } catch { }
        try { OnDisconnected?.Invoke(); } catch { }
    }
}
