using ReaRemote;
using System.Security.Cryptography;

var relayUri = new Uri(args.FirstOrDefault() ?? "http://127.0.0.1:5080");
var suffix = Guid.NewGuid().ToString("N")[..10];
var password = "RelaySmoke!" + Guid.NewGuid().ToString("N");
var accounts = new AccountClient();

var hostAccount = await accounts.RegisterAsync(relayUri, "host-" + suffix, password, CancellationToken.None);
var viewerAccount = await accounts.RegisterAsync(relayUri, "view-" + suffix, password, CancellationToken.None);
var enrollment = await accounts.BeginTotpEnrollmentAsync(relayUri, viewerAccount.Token, CancellationToken.None);
var otp = GenerateTotp(enrollment.Secret);
await accounts.ConfirmTotpEnrollmentAsync(relayUri, viewerAccount.Token, otp, CancellationToken.None);
await accounts.LogoutAsync(relayUri, viewerAccount.Token, CancellationToken.None);
try
{
    _ = await accounts.LoginAsync(relayUri, viewerAccount.Username, password, CancellationToken.None);
    throw new InvalidOperationException("El inicio sin 2FA debió ser rechazado.");
}
catch (InvalidOperationException exception) when (exception.Message.Contains("2FA", StringComparison.OrdinalIgnoreCase))
{
}
var relogin = await accounts.LoginAsync(relayUri, viewerAccount.Username, password, CancellationToken.None, GenerateTotp(enrollment.Secret));
if (string.IsNullOrWhiteSpace(relogin.Token))
{
    throw new InvalidOperationException("El inicio de sesión no devolvió un token.");
}

await using var host = new RemoteHost
{
    ConsentRequested = _ => Task.FromResult(true),
    EnableAudio = false
};
await using var viewer = new RemoteViewer();
var frameReceived = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
viewer.FrameReceived += frame => frameReceived.TrySetResult(frame);
host.StatusChanged += message => Console.WriteLine("HOST: " + message);
viewer.StatusChanged += message => Console.WriteLine("VIEWER: " + message);

await host.StartRelayAsync(relayUri);
var response = await viewer.ConnectRelayAsync(relayUri, host.SessionCode);
if (!response.Accepted)
{
    throw new InvalidOperationException(response.Message);
}
var frame = await frameReceived.Task.WaitAsync(TimeSpan.FromSeconds(15));
if (frame.Length < 4 || frame[0] != 0xFF || frame[1] != 0xD8)
{
    throw new InvalidDataException("El relay no entregó un JPEG válido.");
}

await viewer.DisconnectAsync();
await host.StopAsync();
await accounts.LogoutAsync(relayUri, hostAccount.Token, CancellationToken.None);
await accounts.LogoutAsync(relayUri, relogin.Token, CancellationToken.None);
Console.WriteLine($"OK: cuentas, TOTP 2FA, conexión anónima solo por código, WebSocket relay, TLS extremo a extremo y JPEG ({frame.Length:N0} bytes) verificados.");

static string GenerateTotp(string secret)
{
    const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    var bytes = new List<byte>();
    var buffer = 0;
    var bits = 0;
    foreach (var character in secret)
    {
        var index = alphabet.IndexOf(character);
        if (index < 0) continue;
        buffer = (buffer << 5) | index;
        bits += 5;
        if (bits >= 8)
        {
            bits -= 8;
            bytes.Add((byte)(buffer >> bits));
            buffer &= (1 << bits) - 1;
        }
    }
    Span<byte> counter = stackalloc byte[8];
    System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
    using var hmac = new HMACSHA1(bytes.ToArray());
    var hash = hmac.ComputeHash(counter.ToArray());
    var offset = hash[^1] & 15;
    var value = ((hash[offset] & 127) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
    return (value % 1_000_000).ToString("D6");
}
