using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace ReaRemote;

internal static class AppDataPaths
{
    public static string LocalData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GallineroDesk");

    public static string CommonData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GallineroDesk");
}
internal static class JsonFile
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static T Load<T>(string path, Func<T> fallback)
    {
        if (!File.Exists(path))
        {
            return fallback();
        }
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? fallback();
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options));
        File.Move(temporary, path, overwrite: true);
    }
}

internal sealed class GallineroDeskSettings
{
    public string RelayUrl { get; set; } = "http://127.0.0.1:5080";
    public int LocalPort { get; set; } = 49152;
    public bool ShareAudio { get; set; } = true;
    public bool AutoStartWithWindows { get; set; }
    public bool AutoStartLocalHost { get; set; }
    public bool AvailableOnOpen { get; set; } = true;
    public string UpdateManifestUrl { get; set; } = string.Empty;
    public string Appearance { get; set; } = "Light";
    public bool AutomaticUpdates { get; set; } = true;
    public string DisplayName { get; set; } = Environment.MachineName;
    public bool AutomaticFileReception { get; set; } = true;
    public string ReceiveDirectory { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "GallineroDesk");
    public bool CloseToTray { get; set; } = true;
    public bool ChatNotifications { get; set; } = true;
    public bool ShowParticipantCursors { get; set; } = true;
    public bool LockOnLastDisconnect { get; set; }
    public bool AllowPrivacyControl { get; set; }
    public int MaximumParticipants { get; set; } = 8;
    public bool BackgroundStartupConfigured { get; set; }
    public bool RecoverAfterCrash { get; set; } = true;
    public VideoSettings Video { get; set; } = new();
    public SessionPermissions DefaultPermissions { get; set; } = new();
}

internal static class SettingsStore
{
    private static readonly object Gate = new();
    private static readonly string PathName = Path.Combine(AppDataPaths.LocalData, "settings.json");

    public static GallineroDeskSettings Load()
    {
        lock (Gate)
        {
            return JsonFile.Load(PathName, () => new GallineroDeskSettings());
        }
    }

    public static void Save(GallineroDeskSettings settings)
    {
        lock (Gate)
        {
            JsonFile.Save(PathName, settings);
        }
    }
}

internal sealed class DeviceBookEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Alias { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string LocalHost { get; set; } = "127.0.0.1";
    public int LocalPort { get; set; } = 49152;
    public string RelayUrl { get; set; } = string.Empty;
    public bool Favorite { get; set; }
    public string Group { get; set; } = "General";
    public string MacAddress { get; set; } = string.Empty;
    public string BroadcastAddress { get; set; } = "255.255.255.255";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastConnectedAt { get; set; }
    public string LastDirection { get; set; } = "Saliente";

    public override string ToString()
    {
        var name = string.IsNullOrWhiteSpace(Alias) ? "Equipo sin nombre" : Alias.Trim();
        return $"{(Favorite ? "★ " : string.Empty)}{name}  ·  {Code}";
    }
}

internal static class DeviceBookStore
{
    private static readonly object Gate = new();
    private static readonly string PathName = Path.Combine(AppDataPaths.LocalData, "devices.json");

    public static IReadOnlyList<DeviceBookEntry> Load()
    {
        lock (Gate)
        {
            return JsonFile.Load(PathName, () => new List<DeviceBookEntry>())
                .OrderByDescending(item => item.Favorite)
                .ThenBy(item => item.Alias, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    public static void Upsert(DeviceBookEntry entry)
    {
        lock (Gate)
        {
            var items = JsonFile.Load(PathName, () => new List<DeviceBookEntry>());
            var existing = items.FindIndex(item => item.Id == entry.Id || string.Equals(item.Code, entry.Code, StringComparison.Ordinal));
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            if (existing >= 0)
            {
                items[existing] = entry;
            }
            else
            {
                items.Add(entry);
            }
            JsonFile.Save(PathName, items);
        }
    }

    public static void Remove(Guid id)
    {
        lock (Gate)
        {
            var items = JsonFile.Load(PathName, () => new List<DeviceBookEntry>());
            items.RemoveAll(item => item.Id == id);
            JsonFile.Save(PathName, items);
        }
    }
}

internal sealed record ConnectionHistoryEntry(
    DateTimeOffset OccurredAt,
    string Direction,
    string Peer,
    string Route,
    string Result,
    string Permissions)
{
    public override string ToString() => $"{OccurredAt.ToLocalTime():g}  ·  {Direction}  ·  {Peer}  ·  {Result}";
}

internal static class ConnectionHistoryStore
{
    private static readonly object Gate = new();
    private static readonly string PathName = Path.Combine(AppDataPaths.LocalData, "connection-history.json");

    public static IReadOnlyList<ConnectionHistoryEntry> Load()
    {
        lock (Gate)
        {
            return JsonFile.Load(PathName, () => new List<ConnectionHistoryEntry>())
                .OrderByDescending(item => item.OccurredAt)
                .ToList();
        }
    }

    public static void Append(ConnectionHistoryEntry entry)
    {
        lock (Gate)
        {
            var items = JsonFile.Load(PathName, () => new List<ConnectionHistoryEntry>());
            items.Add(entry);
            if (items.Count > 500)
            {
                items = items.OrderByDescending(item => item.OccurredAt).Take(500).ToList();
            }
            JsonFile.Save(PathName, items);
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            JsonFile.Save(PathName, new List<ConnectionHistoryEntry>());
        }
    }
}

internal sealed record TemporaryInvitation(string Token, DateTimeOffset ExpiresAt);
internal sealed record StoredInvitation(string TokenHash, DateTimeOffset ExpiresAt, bool Used);

internal static class InvitationStore
{
    private static readonly object Gate = new();
    private static readonly string PathName = Path.Combine(AppDataPaths.LocalData, "invitations.json");

    public static TemporaryInvitation Create(TimeSpan lifetime)
    {
        if (lifetime < TimeSpan.FromMinutes(1) || lifetime > TimeSpan.FromDays(7))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "La invitación debe durar entre 1 minuto y 7 días.");
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        var invitation = new StoredInvitation(Hash(token), DateTimeOffset.UtcNow.Add(lifetime), false);
        lock (Gate)
        {
            var items = LoadActive();
            items.Add(invitation);
            JsonFile.Save(PathName, items);
        }
        return new TemporaryInvitation(token, invitation.ExpiresAt);
    }

    public static bool TryConsume(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        lock (Gate)
        {
            var items = LoadActive();
            var supplied = Convert.FromHexString(Hash(token.Trim()));
            var index = items.FindIndex(item => !item.Used && item.ExpiresAt > DateTimeOffset.UtcNow &&
                CryptographicOperations.FixedTimeEquals(Convert.FromHexString(item.TokenHash), supplied));
            if (index < 0)
            {
                JsonFile.Save(PathName, items);
                return false;
            }
            items[index] = items[index] with { Used = true };
            JsonFile.Save(PathName, items);
            return true;
        }
    }

    public static void RevokeAll()
    {
        lock (Gate)
        {
            JsonFile.Save(PathName, new List<StoredInvitation>());
        }
    }

    private static List<StoredInvitation> LoadActive() => JsonFile.Load(PathName, () => new List<StoredInvitation>())
        .Where(item => !item.Used && item.ExpiresAt > DateTimeOffset.UtcNow)
        .ToList();

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

internal sealed record UnattendedEnrollment(string Secret, string OtpAuthUri);
internal sealed record UnattendedConfiguration(
    bool Enabled,
    string PasswordSalt,
    string PasswordHash,
    int PasswordIterations,
    string EncryptedTotpSecret,
    DateTimeOffset UpdatedAt,
    bool RequireTotp = true);

internal static class UnattendedAccessStore
{
    private const int Iterations = 210_000;
    private static readonly object Gate = new();
    private static readonly string PathName = Path.Combine(AppDataPaths.LocalData, "unattended-access.json");
    private static readonly string PakePath = Path.Combine(AppDataPaths.LocalData, "password-authentication.json");
    private static string? _pakeSource;
    private static PasswordRegistration? _pakeRegistration;
    private sealed record StoredPake(string Source, string ProtectedRegistration);

    public static PasswordRegistration? GetPasswordRegistration()
    {
        lock (Gate)
        {
            var configuration = Load();
            if (configuration?.Enabled != true) { _pakeSource = null; _pakeRegistration = null; return null; }
            var source = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', PersistentDeviceIdentity.Code, configuration.PasswordSalt, configuration.PasswordHash, configuration.PasswordIterations))));
            if (source == _pakeSource && _pakeRegistration is not null) return _pakeRegistration;
            PasswordRegistration? registration = null;
            try
            {
                var stored = JsonFile.Load<StoredPake?>(PakePath, () => null);
                if (stored?.Source == source)
                {
                    var bytes = ProtectedData.Unprotect(Convert.FromBase64String(stored.ProtectedRegistration), null, DataProtectionScope.CurrentUser);
                    try { registration = JsonSerializer.Deserialize<PasswordRegistration>(bytes); }
                    finally { CryptographicOperations.ZeroMemory(bytes); }
                }
            }
            catch (Exception error) when (error is CryptographicException or JsonException or FormatException) { /* Re-enroll the local verifier; no network trust is used. */ }
            if (registration is null)
            {
                registration = PasswordAuthentication.Create(configuration, PersistentDeviceIdentity.Code);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(registration);
                try { JsonFile.Save(PakePath, new StoredPake(source, Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)))); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            _pakeSource = source; return _pakeRegistration = registration;
        }
    }

    public static bool IsEnabled
    {
        get
        {
            lock (Gate)
            {
                try { return Load()?.Enabled == true; } catch { return false; }
            }
        }
    }

    public static bool RequiresTotp { get { lock (Gate) { try { return Load()?.RequireTotp != false; } catch { return true; } } } }

    public static UnattendedEnrollment Enable(string password, bool requireTotp = false)
    {
        var (configuration, enrollment) = CreateConfiguration(password, false);
        lock (Gate) JsonFile.Save(PathName, configuration);
        return enrollment;
    }

    internal static (UnattendedConfiguration Configuration, UnattendedEnrollment Enrollment) CreateConfiguration(string password, bool requireTotp)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 10)
        {
            throw new InvalidOperationException("La contraseña de acceso desatendido debe tener al menos 10 caracteres.");
        }

        var salt = RandomNumberGenerator.GetBytes(24);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        var secretBytes = RandomNumberGenerator.GetBytes(20);
        var secret = TotpCodec.ToBase32(secretBytes);
        using var certificate = PersistentDeviceIdentity.CreateCertificate();
        using var rsa = certificate.GetRSAPublicKey() ?? throw new CryptographicException("La identidad del equipo no contiene una clave RSA.");
        var encryptedSecret = rsa.Encrypt(secretBytes, RSAEncryptionPadding.OaepSHA256);
        var configuration = new UnattendedConfiguration(
            true,
            Convert.ToBase64String(salt),
            Convert.ToBase64String(hash),
            Iterations,
            Convert.ToBase64String(encryptedSecret),
            DateTimeOffset.UtcNow,
            requireTotp);

        var label = Uri.EscapeDataString($"GallineroDesk:{PersistentDeviceIdentity.Code}");
        var uri = $"otpauth://totp/{label}?secret={secret}&issuer=GallineroDesk&digits=6&period=30";
        CryptographicOperations.ZeroMemory(secretBytes);
        CryptographicOperations.ZeroMemory(hash);
        return (configuration, new UnattendedEnrollment(secret, uri));
    }

    public static void Disable()
    {
        lock (Gate)
        {
            if (File.Exists(PathName))
            {
                File.Delete(PathName);
            }
        }
    }

    public static bool Verify(string? password, string? totpCode)
    {
        lock (Gate)
        {
            try { return VerifyConfiguration(Load(), password, totpCode); }
            catch { return false; }
        }
    }
    internal static bool VerifyConfiguration(UnattendedConfiguration? configuration, string? password, string? totpCode)
    {
        if (string.IsNullOrEmpty(password))
        {
            return false;
        }

        lock (Gate)
        {
            try
            {
                if (configuration?.Enabled != true)
                {
                    return false;
                }

                var salt = Convert.FromBase64String(configuration.PasswordSalt);
                var suppliedHash = Rfc2898DeriveBytes.Pbkdf2(password, salt, configuration.PasswordIterations, HashAlgorithmName.SHA256, 32);
                var storedHash = Convert.FromBase64String(configuration.PasswordHash);
                if (!CryptographicOperations.FixedTimeEquals(suppliedHash, storedHash))
                {
                    return false;
                }
                if (!configuration.RequireTotp) return true;
                if (string.IsNullOrWhiteSpace(totpCode)) return false;

                using var certificate = PersistentDeviceIdentity.CreateCertificate();
                using var rsa = certificate.GetRSAPrivateKey() ?? throw new CryptographicException("La identidad del equipo no contiene la clave privada RSA.");
                var secret = rsa.Decrypt(Convert.FromBase64String(configuration.EncryptedTotpSecret), RSAEncryptionPadding.OaepSHA256);
                try { return TotpCodec.Verify(secret, totpCode.Trim(), DateTimeOffset.UtcNow); }
                finally { CryptographicOperations.ZeroMemory(secret); }
            }
            catch
            {
                return false;
            }
        }
    }

    internal static UnattendedConfiguration PasswordOnly(UnattendedConfiguration configuration) => configuration with { RequireTotp = false };
    private static UnattendedConfiguration? Load()
    {
        var configuration = File.Exists(PathName) ? JsonFile.Load<UnattendedConfiguration?>(PathName, () => null) : null;
        if (configuration is { RequireTotp: true }) { configuration = PasswordOnly(configuration); JsonFile.Save(PathName, configuration); }
        return configuration;
    }
}

internal static class TotpCodec
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string ToBase32(ReadOnlySpan<byte> bytes)
    {
        var output = new StringBuilder((bytes.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                output.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
        {
            output.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }
        return output.ToString();
    }

    public static bool Verify(byte[] secret, string code, DateTimeOffset now)
    {
        if (code.Length != 6 || !code.All(char.IsDigit))
        {
            return false;
        }
        for (var offset = -1; offset <= 1; offset++)
        {
            if (string.Equals(Generate(secret, now.ToUnixTimeSeconds() / 30 + offset), code, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static string Generate(byte[] secret, long counter)
    {
        Span<byte> counterBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counterBytes, counter);
        using var hmac = new HMACSHA1(secret);
        var digest = hmac.ComputeHash(counterBytes.ToArray());
        var offset = digest[^1] & 0x0f;
        var value = ((digest[offset] & 0x7f) << 24) |
                    ((digest[offset + 1] & 0xff) << 16) |
                    ((digest[offset + 2] & 0xff) << 8) |
                    (digest[offset + 3] & 0xff);
        return (value % 1_000_000).ToString("D6");
    }
}

internal static class StartupManager
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GallineroDesk";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
        if (enabled)
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("No se pudo determinar la ruta del ejecutable.");
            key.SetValue(ValueName, $"\"{executable}\" --autostart", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
