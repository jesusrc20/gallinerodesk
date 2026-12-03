using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ReaRemote;
internal static class ConnectionSecretStore
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(AppDataPaths.LocalData, "connection-secrets.json");
    public static string? Read(string code)
    {
        lock (Gate)
        {
            try
            {
                var secrets = JsonFile.Load(FilePath, () => new Dictionary<string, string>());
                if (!secrets.TryGetValue(code, out var protectedPassword)) return null;
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedPassword), null, DataProtectionScope.CurrentUser);
                try { return Encoding.UTF8.GetString(bytes); } finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            catch (Exception error) when (error is CryptographicException or FormatException or IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { return null; }
        }
    }
    public static void Save(string code, string password)
    {
        if (!LocalDiscovery.ValidCode(code)) throw new ArgumentException("Código no válido.");
        lock (Gate)
        {
            var secrets = JsonFile.Load(FilePath, () => new Dictionary<string, string>());
            var bytes = Encoding.UTF8.GetBytes(password);
            try { secrets[code] = Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            JsonFile.Save(FilePath, secrets);
        }
    }
    public static void Remove(string code)
    { lock (Gate) { var secrets = JsonFile.Load(FilePath, () => new Dictionary<string, string>()); if (secrets.Remove(code)) JsonFile.Save(FilePath, secrets); } }
}
