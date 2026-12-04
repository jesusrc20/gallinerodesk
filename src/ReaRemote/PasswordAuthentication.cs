using System.IO;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Authentication.ExtendedProtection;
using System.Security.Cryptography;
using System.Text;
using OPAQUE.Net;

namespace ReaRemote;

// The existing PBKDF2 verifier is the input to OPAQUE. This lets installed hosts
// enroll locally without recovering, transmitting or asking users to reset passwords.
// OPAQUE authenticates both parties. Explicit confirmations bind its session key to
// this TLS connection (tls-unique + both certificates), target code and KDF metadata.
internal sealed record PasswordRegistration(string Salt, int Iterations, string Setup, string Record);
internal sealed record PasswordParameters(string Code, string Salt = "", int Iterations = 0, string Suite = "GD-OPAQUE-PBKDF2-TLS12/1");
internal sealed record PasswordChallenge(string Value);
internal sealed record PasswordProof(string Value, string Confirmation);
internal sealed record PasswordConfirmed(string Confirmation);

internal static class PasswordAuthentication
{
    private const string ClientIdentity = "GallineroDesk unattended access v1";
    private static readonly SemaphoreSlim Work = new(2, 2);
    private static AuthenticationException Failed() => new("No se pudo autenticar el equipo con esa contraseña. Comprueba la contraseña y que ambas PCs tengan GallineroDesk 0.13 o posterior.");

    public static PasswordRegistration Create(UnattendedConfiguration configuration, string code)
    {
        ValidateParameters(new(code, configuration.PasswordSalt, configuration.PasswordIterations));
        if (!configuration.Enabled || Convert.FromBase64String(configuration.PasswordHash).Length != 32) throw Failed();
        var server = new OpaqueServer(); var client = new OpaqueClient();
        var password = configuration.PasswordHash;
        if (!server.CreateSetup(out var setup) || !client.StartRegistration(password, out var start) || start is null ||
            !server.CreateRegistrationResponse(setup!, code, start.RegistrationRequest, out var response) ||
            !client.FinishRegistration(password, response!, start.ClientRegistrationState, ClientIdentity, code, null, out var finish) || finish is null) throw Failed();
        return new(configuration.PasswordSalt, configuration.PasswordIterations, setup!, finish.RegistrationRecord);
    }

    public static async Task ClientAsync(SslStream stream, string code, string password, CancellationToken token)
    {
        await RemoteProtocol.WriteJsonAsync(stream, MessageType.PasswordParameters, new PasswordParameters(code), token);
        var parameters = await ReadAsync<PasswordParameters>(stream, MessageType.PasswordParameters, token);
        ValidateParameters(parameters);
        if (parameters.Code != code) throw Failed();
        var derived = await Task.Run(() => Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(parameters.Salt), parameters.Iterations, HashAlgorithmName.SHA256, 32), token);
        byte[]? key = null;
        try
        {
            var credential = Convert.ToBase64String(derived); var client = new OpaqueClient();
            if (!client.StartLogin(credential, out var start) || start is null) throw Failed();
            await RemoteProtocol.WriteJsonAsync(stream, MessageType.PasswordChallenge, new PasswordChallenge(start.StartLoginRequest), token);
            var challenge = await ReadAsync<PasswordChallenge>(stream, MessageType.PasswordChallenge, token);
            await Work.WaitAsync(token);
            OPAQUE.Net.Types.Results.FinishClientLoginResult? finish;
            try
            {
                finish = await Task.Run(() => client.FinishLogin(start.ClientLoginState, challenge.Value, credential, ClientIdentity, code, null, out var result) ? result : null, token);
            }
            finally { Work.Release(); }
            if (finish is null) throw Failed();
            key = DecodeKey(finish.SessionKey);
            var transcript = Transcript(stream, parameters, start.StartLoginRequest, challenge.Value, true);
            await RemoteProtocol.WriteJsonAsync(stream, MessageType.PasswordProof, new PasswordProof(finish.FinishLoginRequest, Confirm(key, transcript, "client")), token);
            var confirmation = await ReadAsync<PasswordConfirmed>(stream, MessageType.PasswordConfirmed, token);
            Verify(key, transcript, "server", confirmation.Confirmation);
        }
        finally { CryptographicOperations.ZeroMemory(derived); if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }

    public static async Task ServerAsync(SslStream stream, PasswordParameters request, string code, Func<PasswordRegistration?> provider, CancellationToken token)
    {
        if (request.Code != code || request.Suite != "GD-OPAQUE-PBKDF2-TLS12/1") throw Failed();
        await Work.WaitAsync(token);
        PasswordRegistration? registration;
        try { registration = await Task.Run(provider, token); }
        finally { Work.Release(); }
        if (registration is null) throw Failed();
        var parameters = new PasswordParameters(code, registration.Salt, registration.Iterations);
        ValidateParameters(parameters);
        await RemoteProtocol.WriteJsonAsync(stream, MessageType.PasswordParameters, parameters, token);
        var challenge = await ReadAsync<PasswordChallenge>(stream, MessageType.PasswordChallenge, token);
        var server = new OpaqueServer();
        if (!server.StartLogin(registration.Setup, challenge.Value, code, registration.Record, ClientIdentity, code, out var start, out _) || start is null) throw Failed();
        await RemoteProtocol.WriteJsonAsync(stream, MessageType.PasswordChallenge, new PasswordChallenge(start.LoginResponse), token);
        var proof = await ReadAsync<PasswordProof>(stream, MessageType.PasswordProof, token);
        if (!server.FinishLogin(start.ServerLoginState, proof.Value, out var sessionKey)) throw Failed();
        var key = DecodeKey(sessionKey!);
        try
        {
            var transcript = Transcript(stream, parameters, challenge.Value, start.LoginResponse, false);
            Verify(key, transcript, "client", proof.Confirmation);
            // Password changes / disabling access revoke handshakes already in flight.
            var current = provider();
            if (current is null || current.Record != registration.Record || current.Setup != registration.Setup) throw Failed();
            await RemoteProtocol.WriteJsonAsync(stream, MessageType.PasswordConfirmed, new PasswordConfirmed(Confirm(key, transcript, "server")), token);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static void ValidateParameters(PasswordParameters p)
    {
        if (p.Suite != "GD-OPAQUE-PBKDF2-TLS12/1" || !LocalDiscovery.ValidCode(p.Code) || p.Iterations is < 100_000 or > 600_000 || p.Salt.Length > 64 || Convert.FromBase64String(p.Salt).Length != 24) throw Failed();
    }
    private static byte[] Transcript(SslStream stream, PasswordParameters p, string request, string response, bool client)
    {
        // tls-unique is defined for TLS 1.2. Never fall back to a public certificate
        // hash alone: that would allow an active TLS relay to steal the session.
        if (stream.SslProtocol != SslProtocols.Tls12 || stream.RemoteCertificate is null || stream.LocalCertificate is null) throw Failed();
        using var binding = stream.TransportContext?.GetChannelBinding(ChannelBindingKind.Unique);
        if (binding is null || binding.IsInvalid || binding.Size is < 12 or > 4096) throw new AuthenticationException("Windows no pudo vincular la autenticación a TLS. Actualiza Windows y vuelve a intentar.");
        var bytes = new byte[binding.Size]; Marshal.Copy(binding.DangerousGetHandle(), bytes, 0, bytes.Length);
        var local = stream.LocalCertificate.GetCertHashString(HashAlgorithmName.SHA256);
        var remote = stream.RemoteCertificate.GetCertHashString(HashAlgorithmName.SHA256);
        return SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', p.Suite, p.Code, p.Salt, p.Iterations.ToString(System.Globalization.CultureInfo.InvariantCulture), client ? remote : local, client ? local : remote, Convert.ToBase64String(bytes), request, response)));
    }
    private static string Confirm(byte[] key, byte[] transcript, string role) => Convert.ToBase64String(HMACSHA256.HashData(key, (byte[])[.. Encoding.UTF8.GetBytes("GallineroDesk PAKE confirmation/1/" + role), .. transcript]));
    private static byte[] DecodeKey(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        var result = Convert.FromBase64String(normalized.PadRight((normalized.Length + 3) / 4 * 4, '='));
        if (result.Length != 64) throw Failed();
        return result;
    }
    private static void Verify(byte[] key, byte[] transcript, string role, string value)
    {
        if (value.Length > 64 || !CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(Confirm(key, transcript, role)), Convert.FromBase64String(value))) throw Failed();
    }
    private static async Task<T> ReadAsync<T>(Stream stream, MessageType type, CancellationToken token)
    {
        var message = await RemoteProtocol.ReadAsync(stream, token, 16_384);
        if (message?.Type != type) throw Failed();
        return RemoteProtocol.ReadJson<T>(message);
    }
}
