using System.Security.Cryptography;
using System.Text;

namespace ArgonRemoteControl.Services;

/// <summary>
/// Защита локальных секретов Windows DPAPI в области текущего пользователя.
/// Не защищает от вредоносного кода, уже работающего от имени этого пользователя.
/// </summary>
public static class SecretProtectionService
{
    private const string StringPrefix = "dpapi:v1:";
    // Keep the original entropy strings unchanged: existing DPAPI-protected values in
    // %LOCALAPPDATA%\RemoteControl must remain decryptable after the product rename.
    private static readonly byte[] StringEntropy = Encoding.UTF8.GetBytes("RemoteControl|version1.1|string-secret|v1");
    private static readonly byte[] BinaryEntropy = Encoding.UTF8.GetBytes("RemoteControl|version1.1|binary-secret|v1");
    private static readonly byte[] BinaryMagic = Encoding.ASCII.GetBytes("RCDPAPI1");

    public static bool IsProtectedString(string? value)
        => value?.StartsWith(StringPrefix, StringComparison.Ordinal) == true;

    public static string ProtectString(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext) || IsProtectedString(plaintext))
            return plaintext ?? string.Empty;

        var raw = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var protectedBytes = ProtectedData.Protect(raw, StringEntropy, DataProtectionScope.CurrentUser);
            return StringPrefix + Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    /// <summary>Читает и старые открытые строки; wasProtected=false означает миграцию при следующем сохранении.</summary>
    public static string UnprotectString(string? storedValue, out bool wasProtected)
    {
        var value = storedValue ?? string.Empty;
        if (!IsProtectedString(value))
        {
            wasProtected = false;
            return value;
        }

        wasProtected = true;
        var protectedBytes = Convert.FromBase64String(value[StringPrefix.Length..]);
        var raw = ProtectedData.Unprotect(protectedBytes, StringEntropy, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(raw); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    public static bool IsProtectedBytes(ReadOnlySpan<byte> value)
        => value.Length >= BinaryMagic.Length && value[..BinaryMagic.Length].SequenceEqual(BinaryMagic);

    public static byte[] ProtectBytes(ReadOnlySpan<byte> plaintext)
    {
        var raw = plaintext.ToArray();
        try
        {
            var protectedBytes = ProtectedData.Protect(raw, BinaryEntropy, DataProtectionScope.CurrentUser);
            var output = new byte[BinaryMagic.Length + protectedBytes.Length];
            BinaryMagic.CopyTo(output, 0);
            protectedBytes.CopyTo(output, BinaryMagic.Length);
            CryptographicOperations.ZeroMemory(protectedBytes);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    /// <summary>Поддерживает миграцию старого незашифрованного PFX; новые файлы всегда защищаются DPAPI.</summary>
    public static byte[] UnprotectBytes(byte[] storedBytes, out bool wasProtected)
    {
        ArgumentNullException.ThrowIfNull(storedBytes);
        if (!IsProtectedBytes(storedBytes))
        {
            wasProtected = false;
            return (byte[])storedBytes.Clone();
        }

        wasProtected = true;
        return ProtectedData.Unprotect(storedBytes.AsSpan(BinaryMagic.Length).ToArray(), BinaryEntropy, DataProtectionScope.CurrentUser);
    }
}
