using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace ReaRemote.Relay;

internal sealed record TotpEnrollment(string Secret, string OtpAuthUri);
internal sealed record TotpConfirmation(string Code);

internal sealed class TotpService
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private readonly ConcurrentDictionary<string, PendingSecret> _pending = new(StringComparer.OrdinalIgnoreCase);

    public TotpEnrollment Begin(string username, string issuer)
    {
        var secret = EncodeBase32(RandomNumberGenerator.GetBytes(20));
        _pending[username] = new PendingSecret(secret, DateTimeOffset.UtcNow.AddMinutes(10));
        var label = Uri.EscapeDataString($"{issuer}:{username}");
        var uri = $"otpauth://totp/{label}?secret={secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period=30";
        return new TotpEnrollment(secret, uri);
    }

    public bool TryConfirm(string username, string? code, out string secret)
    {
        secret = string.Empty;
        if (!_pending.TryGetValue(username, out var pending) || pending.ExpiresAt <= DateTimeOffset.UtcNow || !Verify(pending.Secret, code))
        {
            return false;
        }
        _pending.TryRemove(username, out _);
        secret = pending.Secret;
        return true;
    }

    public static bool Verify(string secret, string? code, DateTimeOffset? now = null)
    {
        if (code is null || code.Length != 6 || !code.All(char.IsDigit))
        {
            return false;
        }
        var counter = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;
        for (var drift = -1; drift <= 1; drift++)
        {
            if (string.Equals(Generate(secret, counter + drift), code, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static string Generate(string secret, long counter)
    {
        Span<byte> counterBytes = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counterBytes, counter);
        using var hmac = new HMACSHA1(DecodeBase32(secret));
        var hash = hmac.ComputeHash(counterBytes.ToArray());
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    private static string EncodeBase32(ReadOnlySpan<byte> bytes)
    {
        var output = new System.Text.StringBuilder((bytes.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                output.Append(Alphabet[(buffer >> bits) & 31]);
            }
        }
        if (bits > 0)
        {
            output.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }
        return output.ToString();
    }

    private static byte[] DecodeBase32(string value)
    {
        var output = new List<byte>();
        var buffer = 0;
        var bits = 0;
        foreach (var character in value.ToUpperInvariant())
        {
            var index = Alphabet.IndexOf(character);
            if (index < 0) continue;
            buffer = (buffer << 5) | index;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                output.Add((byte)(buffer >> bits));
                buffer &= (1 << bits) - 1;
            }
        }
        return output.ToArray();
    }

    private sealed record PendingSecret(string Secret, DateTimeOffset ExpiresAt);
}
