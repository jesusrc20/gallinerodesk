using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReaRemote.Relay;

internal sealed record AccountCredentials(string Username, string Password, string? Otp = null);
internal sealed record AccountSession(string Username, string Token, DateTimeOffset ExpiresAt);
internal sealed record StoredAccount(string Username, string Salt, string PasswordHash, int Iterations, DateTimeOffset CreatedAt, string? TotpSecret = null);

internal sealed partial class AccountStore
{
    private const int Iterations = 210_000;
    private readonly string _databasePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, StoredAccount> _accounts;

    public AccountStore(IConfiguration configuration, IWebHostEnvironment environment)
    {
        var directory = configuration["DataDirectory"];
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Path.Combine(environment.ContentRootPath, "data");
        }
        else if (!Path.IsPathRooted(directory))
        {
            directory = Path.Combine(environment.ContentRootPath, directory);
        }
        Directory.CreateDirectory(directory);
        _databasePath = Path.Combine(directory, "accounts.json");
        _accounts = Load();
    }

    public static string? ValidateCredentials(AccountCredentials credentials)
    {
        if (!UsernamePattern().IsMatch(credentials.Username ?? string.Empty))
        {
            return "El usuario debe tener entre 3 y 32 caracteres: letras, números, punto, guion o guion bajo.";
        }
        if (credentials.Password is null || credentials.Password.Length is < 10 or > 256)
        {
            return "La contraseña debe tener entre 10 y 256 caracteres.";
        }
        return null;
    }

    public async Task<(bool Success, string Message, string? Username)> RegisterAsync(AccountCredentials credentials)
    {
        var validation = ValidateCredentials(credentials);
        if (validation is not null)
        {
            return (false, validation, null);
        }

        var key = Normalize(credentials.Username);
        await _gate.WaitAsync();
        try
        {
            if (_accounts.ContainsKey(key))
            {
                return (false, "El nombre de usuario ya existe.", null);
            }
            var salt = RandomNumberGenerator.GetBytes(32);
            var hash = Rfc2898DeriveBytes.Pbkdf2(credentials.Password, salt, Iterations, HashAlgorithmName.SHA256, 32);
            var account = new StoredAccount(credentials.Username.Trim(), Convert.ToBase64String(salt), Convert.ToBase64String(hash), Iterations, DateTimeOffset.UtcNow);
            _accounts[key] = account;
            await SaveAsync();
            return (true, "Cuenta creada.", account.Username);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(bool Success, string? Username, string Message)> ValidateAsync(AccountCredentials credentials)
    {
        var key = Normalize(credentials.Username ?? string.Empty);
        await _gate.WaitAsync();
        try
        {
            if (!_accounts.TryGetValue(key, out var account))
            {
                FakePasswordWork(credentials.Password ?? string.Empty);
                return (false, null, "Usuario o contraseña incorrectos.");
            }
            var salt = Convert.FromBase64String(account.Salt);
            var expected = Convert.FromBase64String(account.PasswordHash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(credentials.Password ?? string.Empty, salt, account.Iterations, HashAlgorithmName.SHA256, expected.Length);
            if (!CryptographicOperations.FixedTimeEquals(actual, expected))
            {
                return (false, null, "Usuario o contraseña incorrectos.");
            }
            if (!string.IsNullOrWhiteSpace(account.TotpSecret) && !TotpService.Verify(account.TotpSecret, credentials.Otp))
            {
                return (false, null, "Introduce un código 2FA válido de tu aplicación autenticadora.");
            }
            return (true, account.Username, "Cuenta autenticada.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> SetTotpSecretAsync(string username, string secret)
    {
        var key = Normalize(username);
        await _gate.WaitAsync();
        try
        {
            if (!_accounts.TryGetValue(key, out var account))
            {
                return false;
            }
            _accounts[key] = account with { TotpSecret = secret };
            await SaveAsync();
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private Dictionary<string, StoredAccount> Load()
    {
        if (!File.Exists(_databasePath))
        {
            return new Dictionary<string, StoredAccount>(StringComparer.OrdinalIgnoreCase);
        }
        try
        {
            var values = JsonSerializer.Deserialize<List<StoredAccount>>(File.ReadAllText(_databasePath)) ?? [];
            return values.ToDictionary(account => Normalize(account.Username), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception)
        {
            throw new InvalidDataException($"No se pudo leer {_databasePath}: {exception.Message}", exception);
        }
    }

    private async Task SaveAsync()
    {
        var temporaryPath = _databasePath + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(_accounts.Values.OrderBy(account => account.Username), new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, _databasePath, overwrite: true);
    }

    private static void FakePasswordWork(string password)
    {
        var salt = new byte[32];
        _ = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
    }

    private static string Normalize(string username) => username.Trim().ToLowerInvariant();

    [GeneratedRegex("^[A-Za-z0-9_.-]{3,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex UsernamePattern();
}

internal sealed class TokenStore
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TokenRecord> _tokens = new(StringComparer.Ordinal);

    public AccountSession Issue(string username)
    {
        CleanupExpired();
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expiresAt = DateTimeOffset.UtcNow.Add(Lifetime);
        _tokens[token] = new TokenRecord(username, expiresAt);
        return new AccountSession(username, token, expiresAt);
    }

    public bool TryValidate(string? authorization, out string username)
    {
        username = string.Empty;
        if (string.IsNullOrWhiteSpace(authorization) || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var token = authorization[7..].Trim();
        if (!_tokens.TryGetValue(token, out var record) || record.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            _tokens.TryRemove(token, out _);
            return false;
        }
        username = record.Username;
        return true;
    }

    public void Revoke(string? authorization)
    {
        if (string.IsNullOrWhiteSpace(authorization) || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        _tokens.TryRemove(authorization[7..].Trim(), out _);
    }

    private void CleanupExpired()
    {
        foreach (var pair in _tokens)
        {
            if (pair.Value.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                _tokens.TryRemove(pair.Key, out _);
            }
        }
    }

    private sealed record TokenRecord(string Username, DateTimeOffset ExpiresAt);
}
