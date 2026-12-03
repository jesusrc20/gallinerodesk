using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.IO;

namespace ReaRemote;

internal static partial class PersistentDeviceIdentity
{
    private static readonly Lazy<DeviceIdentityFile> CurrentIdentity = new(LoadOrCreate, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string Code => CurrentIdentity.Value.Code;

    public static X509Certificate2 CreateCertificate()
    {
        var identity = CurrentIdentity.Value;
        return X509CertificateLoader.LoadPkcs12(
            Convert.FromBase64String(identity.CertificatePfx),
            identity.CertificatePassword,
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
    }

    internal static string StoragePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "GallineroDesk",
        "device-identity.json");

    private static string LegacyStoragePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "REA Remote",
        "device-identity.json");

    private static DeviceIdentityFile LoadOrCreate()
    {
        var sourcePath = File.Exists(StoragePath)
            ? StoragePath
            : File.Exists(LegacyStoragePath) ? LegacyStoragePath : null;

        if (sourcePath is not null)
        {
            try
            {
                var existing = JsonSerializer.Deserialize<DeviceIdentityFile>(File.ReadAllText(sourcePath));
                if (existing is not null && DeviceCodePattern().IsMatch(existing.Code))
                {
                    using var certificate = X509CertificateLoader.LoadPkcs12(
                        Convert.FromBase64String(existing.CertificatePfx),
                        existing.CertificatePassword,
                        X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
                    if (certificate.HasPrivateKey && certificate.NotAfter.ToUniversalTime() > DateTime.UtcNow.AddDays(30))
                    {
                        if (!string.Equals(sourcePath, StoragePath, StringComparison.OrdinalIgnoreCase))
                        {
                            Save(existing);
                        }
                        return existing;
                    }
                }
            }
            catch (Exception exception)
            {
                throw new InvalidDataException($"La identidad persistente está dañada: {sourcePath}. {exception.Message}", exception);
            }
        }

        var code = RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000).ToString();
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN=GallineroDesk Device {code}",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(15));
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var identity = new DeviceIdentityFile(1, code, Convert.ToBase64String(generated.Export(X509ContentType.Pfx, password)), password);

        Save(identity);
        return identity;
    }

    private static void Save(DeviceIdentityFile identity)
    {
        var directory = Path.GetDirectoryName(StoragePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = StoragePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(identity, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, StoragePath, overwrite: true);
    }

    [GeneratedRegex("^[0-9]{9}$", RegexOptions.CultureInvariant)]
    private static partial Regex DeviceCodePattern();

    private sealed record DeviceIdentityFile(int Version, string Code, string CertificatePfx, string CertificatePassword);
}

internal static class TrustedDeviceStore
{
    internal static HostTrustStore Default { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GallineroDesk", "trusted-devices.json"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "REA Remote", "trusted-devices.json"));
    public static string? GetFingerprint(string code) => Default.GetFingerprint(code);
    public static bool VerifyOrTrust(string code, string fingerprint) => Default.VerifyOrTrust(code, fingerprint);
}