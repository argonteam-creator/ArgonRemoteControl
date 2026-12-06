using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ArgonRemoteControl.Network;

/// <summary>
/// Generates a per-connection short authentication string (SAS).
/// The code is calculated independently from the server certificate and a fresh client nonce;
/// the code itself is never sent over the network.
/// </summary>
public static class PairingCodeGenerator
{
    public const int NonceLength = 32;
    private const uint CodeSpace = 100_000_000;
    private static readonly byte[] Domain = Encoding.UTF8.GetBytes("RemoteControl.Pairing.SAS.v2");

    public static byte[] CreateClientNonce() => RandomNumberGenerator.GetBytes(NonceLength);

    public static string CreateCode(ReadOnlySpan<byte> serverCertificateDer, ReadOnlySpan<byte> clientNonce)
    {
        if (serverCertificateDer.IsEmpty)
            throw new ArgumentException("Сертификат сервера не содержит данных.", nameof(serverCertificateDer));
        if (clientNonce.Length != NonceLength)
            throw new ArgumentException("Длина случайного запроса должна составлять 32 байта.", nameof(clientNonce));

        var certificateHash = SHA256.HashData(serverCertificateDer);
        var input = new byte[Domain.Length + certificateHash.Length + clientNonce.Length + sizeof(uint)];
        try
        {
            var offset = 0;
            Domain.CopyTo(input, offset);
            offset += Domain.Length;
            certificateHash.CopyTo(input, offset);
            offset += certificateHash.Length;
            clientNonce.CopyTo(input.AsSpan(offset));
            offset += clientNonce.Length;

            // Rejection sampling avoids modulo bias in the eight-digit value.
            var limit = (1UL << 32) / CodeSpace * CodeSpace;
            for (uint counter = 0; ; counter++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(input.AsSpan(offset, sizeof(uint)), counter);
                var digest = SHA256.HashData(input);
                var sample = BinaryPrimitives.ReadUInt32BigEndian(digest);
                CryptographicOperations.ZeroMemory(digest);
                if ((ulong)sample < limit)
                    return (sample % CodeSpace).ToString("D8", CultureInfo.InvariantCulture);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(certificateHash);
            CryptographicOperations.ZeroMemory(input);
        }
    }
}
