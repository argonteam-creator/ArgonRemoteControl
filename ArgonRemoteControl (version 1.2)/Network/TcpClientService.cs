using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ArgonRemoteControl.Services;

namespace ArgonRemoteControl.Network;

public sealed class TcpClientService
{
    public async Task<TcpConnection> ConnectAsync(
        string host,
        int port,
        string deviceId,
        string deviceName,
        Func<string, string, CancellationToken, Task<bool>> confirmPairingAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmPairingAsync);

        if (string.IsNullOrWhiteSpace(host) ||
            !IPAddress.TryParse(host.Trim(), out var parsedHost) ||
            parsedHost.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("Введите корректный IPv4-адрес управляющего компьютера.", nameof(host));
        if (!ArgonRemoteControl.Utils.NetworkHelper.IsPrivateIpv4Address(parsedHost))
            throw new ArgumentException("Укажите IPv4-адрес компьютера в локальной сети.", nameof(host));
        if (port is < 1 or > 65535)
            throw new InvalidOperationException("Порт должен быть в диапазоне от 1 до 65535.");
        if (!Guid.TryParse(deviceId, out _))
            throw new InvalidOperationException("Не удалось определить идентификатор этого компьютера.");
        if (string.IsNullOrWhiteSpace(deviceName) || deviceName.Length > 128 || deviceName.Any(char.IsControl))
            throw new InvalidOperationException("Имя этого компьютера содержит недопустимые символы.");

        using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        overallCts.CancelAfter(TimeSpan.FromMinutes(2));
        var operationToken = overallCts.Token;

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(operationToken);
        connectCts.CancelAfter(TimeSpan.FromSeconds(12));

        var tcp = new TcpClient { NoDelay = true };
        SslStream? ssl = null;
        byte[]? peerCertificateDer = null;
        byte[]? clientNonce = null;
        try
        {
            await tcp.ConnectAsync(parsedHost, port, connectCts.Token).ConfigureAwait(false);
            ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false,
                userCertificateValidationCallback: (_, certificate, chain, errors) =>
                {
                    try
                    {
                        if (certificate is null) return false;
                        if (certificate is X509Certificate2 certificate2)
                            return ValidateServerCertificate(certificate2, chain, errors, out peerCertificateDer);

                        using var converted = new X509Certificate2(certificate);
                        return ValidateServerCertificate(converted, chain, errors, out peerCertificateDer);
                    }
                    catch
                    {
                        peerCertificateDer = null;
                        return false;
                    }
                });

            using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(operationToken);
            tlsCts.CancelAfter(TimeSpan.FromSeconds(15));
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "remotecontrol.local",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, tlsCts.Token).ConfigureAwait(false);

            if (peerCertificateDer is null || peerCertificateDer.Length == 0)
                throw new AuthenticationException("Сервер не предъявил корректный сертификат.");

            clientNonce = PairingCodeGenerator.CreateClientNonce();
            var pairingStart = new PairingStartMessage
            {
                DeviceId = deviceId,
                DeviceName = deviceName,
                ClientNonce = clientNonce
            };

            await NetworkProtocol.WritePacketAsync(ssl,
                new MessageHeader { Type = MessageType.PairingStart },
                NetworkProtocol.Serialize(pairingStart), operationToken).ConfigureAwait(false);

            var code = PairingCodeGenerator.CreateCode(peerCertificateDer, clientNonce);
            var remoteEndpoint = $"{parsedHost}:{port}";

            // Read the server's result while the user is comparing the code. This lets a server-side
            // rejection close the client prompt immediately instead of leaving it on screen.
            var resultTask = ReadPairingResultAsync(ssl, operationToken);
            using var dialogCts = CancellationTokenSource.CreateLinkedTokenSource(operationToken);
            var dialogTask = confirmPairingAsync(code, remoteEndpoint, dialogCts.Token);

            var firstCompleted = await Task.WhenAny(dialogTask, resultTask).ConfigureAwait(false);
            if (firstCompleted == resultTask)
            {
                PairingResultMessage earlyResult;
                try
                {
                    earlyResult = await resultTask.ConfigureAwait(false);
                }
                finally
                {
                    // Сервер мог отклонить запрос раньше, чем пользователь ответил на клиенте.
                    // Закрываем оставшееся модальное окно и дожидаемся его завершения.
                    dialogCts.Cancel();
                    try { await dialogTask.ConfigureAwait(false); } catch { }
                }

                if (!earlyResult.Accepted)
                    throw new UnauthorizedAccessException(string.IsNullOrWhiteSpace(earlyResult.Error)
                        ? "Сервер отклонил запрос на подключение."
                        : earlyResult.Error);
                throw new InvalidDataException("Сервер прислал преждевременное подтверждение подключения.");
            }

            var clientAccepted = await dialogTask.ConfigureAwait(false);
            operationToken.ThrowIfCancellationRequested();
            try
            {
                await NetworkProtocol.WritePacketAsync(ssl,
                    new MessageHeader { Type = MessageType.PairingDecision },
                    NetworkProtocol.Serialize(new PairingDecisionMessage { Accepted = clientAccepted }),
                    operationToken).ConfigureAwait(false);
            }
            catch (Exception) when (resultTask.IsCompleted || !clientAccepted)
            {
                // The server may already have rejected the request and closed the TLS stream.
            }

            if (!clientAccepted)
            {
                try { _ = await resultTask.ConfigureAwait(false); } catch { }
                throw new UnauthorizedAccessException("Подключение отклонено на этом компьютере.");
            }

            var result = await resultTask.ConfigureAwait(false);
            if (!result.Accepted)
                throw new UnauthorizedAccessException(string.IsNullOrWhiteSpace(result.Error)
                    ? "Подключение не было подтверждено на серверном компьютере."
                    : result.Error);

            var connection = new TcpConnection(tcp, ssl);
            ssl = null;
            return connection;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Время ожидания подтверждения подключения истекло. Повторите попытку.");
        }
        finally
        {
            if (clientNonce is not null) CryptographicOperations.ZeroMemory(clientNonce);
            if (peerCertificateDer is not null) CryptographicOperations.ZeroMemory(peerCertificateDer);
            try { ssl?.Dispose(); } catch { }
            if (ssl is not null || tcp.Connected == false)
            {
                try { tcp.Dispose(); } catch { }
            }
        }
    }

    private static async Task<PairingResultMessage> ReadPairingResultAsync(Stream stream, CancellationToken token)
    {
        var packet = await NetworkProtocol.ReadPacketAsync(stream, token, maxPayloadLength: 4096).ConfigureAwait(false);
        if (packet.Header.Type != MessageType.PairingResult)
            throw new InvalidDataException("Сервер прислал неожиданный ответ при подтверждении подключения.");
        return NetworkProtocol.Deserialize<PairingResultMessage>(packet.Data)
            ?? throw new InvalidDataException("Ответ сервера о подтверждении подключения повреждён.");
    }

    private static bool ValidateServerCertificate(
        X509Certificate2 certificate,
        X509Chain? chain,
        SslPolicyErrors errors,
        out byte[]? certificateDer)
    {
        certificateDer = null;
        if ((errors & (SslPolicyErrors.RemoteCertificateNotAvailable | SslPolicyErrors.RemoteCertificateNameMismatch)) != 0)
            return false;

        var now = DateTime.UtcNow;
        if (now < certificate.NotBefore.ToUniversalTime() || now > certificate.NotAfter.ToUniversalTime())
            return false;
        if (!string.Equals(certificate.GetNameInfo(X509NameType.DnsName, forIssuer: false),
                "remotecontrol.local", StringComparison.OrdinalIgnoreCase))
            return false;

        var hasServerAuth = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>()
            .SelectMany(extension => extension.EnhancedKeyUsages.Cast<Oid>())
            .Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1");
        if (!hasServerAuth) return false;

        var constraints = certificate.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault();
        if (constraints is null || constraints.CertificateAuthority) return false;
        using var rsa = certificate.GetRSAPublicKey();
        if (rsa is null || rsa.KeySize < 2048) return false;

        // This app creates a self-signed certificate. Unknown-root/partial-chain errors are expected;
        // name mismatch, expiry, revocation and all other chain errors remain fatal.
        if ((errors & SslPolicyErrors.RemoteCertificateChainErrors) != 0)
        {
            if (chain is null || chain.ChainStatus.Length == 0) return false;
            const X509ChainStatusFlags allowed = X509ChainStatusFlags.NoError |
                X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain;
            if (chain.ChainStatus.Any(status => (status.Status & ~allowed) != 0)) return false;
        }

        certificateDer = certificate.RawData;
        return certificateDer.Length > 0;
    }
}
