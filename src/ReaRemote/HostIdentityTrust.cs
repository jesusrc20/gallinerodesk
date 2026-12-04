using System.IO;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ReaRemote;

internal sealed class HostIdentityChangedException : AuthenticationException
{
    public string Code { get; }
    public string PreviousFingerprint { get; }
    public string CurrentFingerprint { get; }
    public HostIdentityChangedException(string code, string previous, string current, Exception? inner = null)
        : base($"El equipo {code} renovó su identidad. Conecta con su contraseña para verificarlo automáticamente. Ambas PCs deben tener GallineroDesk 0.13 o posterior.", inner)
    { Code = code; PreviousFingerprint = previous; CurrentFingerprint = current; }
}

internal sealed class HostTrustStore
{
    private readonly string _path;
    private readonly string? _legacyPath;
    private readonly string _mutexName;
    private sealed record TrustedDevice(string Fingerprint, DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt);
    public HostTrustStore(string path, string? legacyPath = null)
    {
        _path = Path.GetFullPath(path); _legacyPath = legacyPath;
        _mutexName = "Local\\GallineroDesk.HostTrust-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_path.ToUpperInvariant())))[..24];
    }
    private static string Canonical(string? value)
    { if (value is null) return string.Empty; var normalized = SessionIdentity.NormalizeFingerprint(value); return normalized.Length == 64 ? normalized : value; }
    private static string ValidFingerprint(string fingerprint)
    {
        var normalized = SessionIdentity.NormalizeFingerprint(fingerprint);
        if (!UpdateClient.IsHash(normalized)) throw new InvalidDataException("La huella debe contener los 64 caracteres de SHA-256.");
        return normalized;
    }
    public string? GetFingerprint(string code) => Load().TryGetValue(code, out var entry) ? Canonical(entry.Fingerprint) : null;
    public bool VerifyOrTrust(string code, string fingerprint)
    {
        if (!LocalDiscovery.ValidCode(code)) throw new InvalidDataException("Código de equipo no válido.");
        fingerprint = ValidFingerprint(fingerprint);
        return Update(devices =>
        {
            if (devices.TryGetValue(code, out var existing))
            {
                if (Canonical(existing.Fingerprint) != fingerprint) throw new HostIdentityChangedException(code, Canonical(existing.Fingerprint), fingerprint);
                devices[code] = existing with { Fingerprint = fingerprint, LastSeenAt = DateTimeOffset.UtcNow }; return false;
            }
            devices[code] = new(fingerprint, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow); return true;
        });
    }
    public void ReplaceVerified(string code, string expectedPrevious, string confirmedFingerprint)
    {
        if (!LocalDiscovery.ValidCode(code)) throw new InvalidDataException("Código de equipo no válido.");
        var replacement = ValidFingerprint(confirmedFingerprint);
        Update(devices =>
        {
            if (!devices.TryGetValue(code, out var existing) || Canonical(existing.Fingerprint) != Canonical(expectedPrevious))
                throw new InvalidOperationException("La identidad guardada cambió mientras la verificabas. Vuelve a intentar la conexión.");
            devices[code] = existing with { Fingerprint = replacement, LastSeenAt = DateTimeOffset.UtcNow }; return true;
        });
    }
    // Call only after mutual PAKE and TLS channel confirmation. Other device pins
    // remain intact; a concurrent verification cannot be silently overwritten.
    public void TrustPasswordAuthenticated(string code, string? previous, string fingerprint)
    {
        if (previous is null) VerifyOrTrust(code, fingerprint);
        else if (Canonical(previous) == ValidFingerprint(fingerprint)) VerifyOrTrust(code, fingerprint);
        else ReplaceVerified(code, previous, fingerprint);
    }
    private T Update<T>(Func<Dictionary<string, TrustedDevice>, T> change)
    {
        using var mutex = new Mutex(false, _mutexName); var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(3)); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Otro proceso está guardando las identidades. Intenta de nuevo.");
            var devices = Load(); var result = change(devices);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temporary, JsonSerializer.Serialize(devices, new JsonSerializerOptions { WriteIndented = true })); File.Move(temporary, _path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return result;
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }
    private Dictionary<string, TrustedDevice> Load()
    {
        var source = File.Exists(_path) ? _path : _legacyPath is not null && File.Exists(_legacyPath) ? _legacyPath : null;
        if (source is null) return new(StringComparer.Ordinal);
        using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException("El archivo de identidades supera el tamaño permitido.");
        return JsonSerializer.Deserialize<Dictionary<string, TrustedDevice>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("El archivo de identidades guardadas está vacío o dañado.");
    }
}

internal static class HostIdentityProof
{
    public static string Create(string code, string fingerprint)
    {
        var normalized = SessionIdentity.NormalizeFingerprint(fingerprint);
        if (!LocalDiscovery.ValidCode(code) || !UpdateClient.IsHash(normalized)) throw new InvalidDataException("La identificación del equipo no es válida.");
        return $"GDHOST1:{code}:{normalized}";
    }
    public static bool Matches(string proof, string code, string fingerprint)
    {
        if (proof.Length > 512) return false;
        var parts = proof.Trim().Split(':');
        return parts.Length == 3 && parts[0] == "GDHOST1" && parts[1] == code && UpdateClient.IsHash(parts[2]) && string.Equals(parts[2], fingerprint, StringComparison.OrdinalIgnoreCase);
    }
}
