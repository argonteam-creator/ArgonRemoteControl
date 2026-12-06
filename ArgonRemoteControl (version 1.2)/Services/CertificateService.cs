using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ArgonRemoteControl.Services;

public static class CertificateService
{
    private static readonly Lazy<X509Certificate2> Certificate = new(LoadOrCreate);

    public static X509Certificate2 GetCertificate() => Certificate.Value;

    public static string GetFingerprint()
        => NormalizeFingerprint(GetCertificate().GetCertHashString(HashAlgorithmName.SHA256));

    public static string NormalizeFingerprint(string? fingerprint)
        => new string((fingerprint ?? string.Empty).Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());

    private static X509Certificate2 LoadOrCreate()
    {
        AppPaths.EnsureDirectory();
        if (File.Exists(AppPaths.CertificateFile))
        {
            var storedBytes = File.ReadAllBytes(AppPaths.CertificateFile);
            var isProtected = SecretProtectionService.IsProtectedBytes(storedBytes);
            byte[] pfxBytes;
            try
            {
                pfxBytes = SecretProtectionService.UnprotectBytes(storedBytes, out isProtected);
            }
            catch (CryptographicException ex)
            {
                throw new InvalidOperationException(
                    "Не удалось расшифровать закрытый ключ сертификата текущей учётной записи Windows. Файл сертификата не был заменён. Запустите приложение под прежней учётной записью Windows или выполните осознанную процедуру перевыпуска сертификата.", ex);
            }

            try
            {
                X509Certificate2 certificate;
                try
                {
                    certificate = X509CertificateLoader.LoadPkcs12(
                        pfxBytes, null,
                        X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);
                    if (!certificate.HasPrivateKey)
                    {
                        certificate.Dispose();
                        throw new CryptographicException("В сертификате отсутствует закрытый ключ.");
                    }
                }
                catch (CryptographicException) when (!isProtected)
                {
                    var backup = AppPaths.CertificateFile + ".invalid-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                    File.Move(AppPaths.CertificateFile, backup, true);
                    return CreateAndStoreCertificate();
                }

                // Migrate legacy plaintext PFX to a DPAPI-protected file without changing the certificate fingerprint.
                if (!isProtected)
                    WriteAtomically(AppPaths.CertificateFile, SecretProtectionService.ProtectBytes(pfxBytes));
                return certificate;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfxBytes);
                CryptographicOperations.ZeroMemory(storedBytes);
            }
        }

        return CreateAndStoreCertificate();
    }

    private static X509Certificate2 CreateAndStoreCertificate()
    {
        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest(
            "CN=remotecontrol.local", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, critical: false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("remotecontrol.local");
        request.CertificateExtensions.Add(san.Build(critical: false));

        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(5));
        var pfxBytes = created.Export(X509ContentType.Pfx);
        try
        {
            WriteAtomically(AppPaths.CertificateFile, SecretProtectionService.ProtectBytes(pfxBytes));
            return X509CertificateLoader.LoadPkcs12(
                pfxBytes, null,
                X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfxBytes);
        }
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            if (File.Exists(path)) File.Move(tempPath, path, overwrite: true);
            else File.Move(tempPath, path);
        }
        finally { try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { } }
    }
}
