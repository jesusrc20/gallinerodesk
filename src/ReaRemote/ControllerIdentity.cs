using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace ReaRemote;

internal sealed record ControllerPairing(string Code, string Name, string Fingerprint);
internal static class ControllerIdentity
{
    private sealed record IdentityFile(string ProtectedPfx);
    private static readonly Lazy<IdentityFile> Identity = new(LoadOrCreate, LazyThreadSafetyMode.ExecutionAndPublication);
    private static string FilePath => Path.Combine(AppDataPaths.LocalData, "controller-identity.json");
    private static IdentityFile LoadOrCreate()
    {
        if (File.Exists(FilePath)) return JsonFile.Load<IdentityFile>(FilePath, () => throw new InvalidDataException("La identidad del controlador no es válida."));
        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest("CN=GallineroDesk Controller", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.2") }, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        var pfx = certificate.Export(X509ContentType.Pfx);
        try
        {
            var file = new IdentityFile(Convert.ToBase64String(ProtectedData.Protect(pfx, null, DataProtectionScope.CurrentUser)));
            JsonFile.Save(FilePath, file); return file;
        }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }
    public static X509Certificate2 CreateCertificate()
    {
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(Identity.Value.ProtectedPfx), null, DataProtectionScope.CurrentUser);
        try { return X509CertificateLoader.LoadPkcs12(bytes, null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public static string Fingerprint { get { using var certificate = CreateCertificate(); return certificate.GetCertHashString(HashAlgorithmName.SHA256); } }
    public static string PairingInfo(string name) => "GDPAIR1:" + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new ControllerPairing(PersistentDeviceIdentity.Code, name, Fingerprint)));
    public static ControllerPairing ReadPairing(string text)
    {
        if (text.Length > 8192 || !text.Trim().StartsWith("GDPAIR1:", StringComparison.Ordinal)) throw new InvalidDataException("Pega la información de emparejamiento copiada en el otro equipo.");
        var pair = JsonSerializer.Deserialize<ControllerPairing>(Convert.FromBase64String(text.Trim()[8..])) ?? throw new InvalidDataException("Emparejamiento vacío.");
        if (!LocalDiscovery.ValidCode(pair.Code) || pair.Fingerprint.Length != 64 || !pair.Fingerprint.All(Uri.IsHexDigit)) throw new InvalidDataException("La identidad del equipo no es válida.");
        var name = new string(pair.Name.Where(c => !char.IsControl(c)).Take(80).ToArray()).Trim();
        return pair with { Name = name.Length == 0 ? pair.Code : name, Fingerprint = pair.Fingerprint.ToUpperInvariant() };
    }
}

internal sealed record ControllerTrustConfiguration(bool Required, IReadOnlyList<ControllerPairing> Controllers);
internal static class ControllerTrustStore
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(AppDataPaths.LocalData, "trusted-controllers.json");
    public static ControllerTrustConfiguration Load() { lock (Gate) return JsonFile.Load(FilePath, () => new ControllerTrustConfiguration(false, [])); }
    public static bool IsAllowed(string? fingerprint)
    {
        try { var settings = Load(); return !settings.Required || (fingerprint is not null && settings.Controllers.Any(c => c.Fingerprint.Equals(fingerprint, StringComparison.OrdinalIgnoreCase))); }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }
    public static void Save(ControllerTrustConfiguration settings) { lock (Gate) JsonFile.Save(FilePath, settings); }
}
