using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace ReaRemote;

internal sealed record LocalDeviceEndpoint(string Code, IPAddress Address, int Port, string Fingerprint, string Name = "", int Version = 1, bool PasswordEnabled = false, int Sessions = 0, string? MacAddress = null);
internal sealed record DiscoveryMessage(string Protocol, string Type, string Code, string Nonce, int Port = 0, string? Fingerprint = null, string Name = "", int Version = 1, bool PasswordEnabled = false, int Sessions = 0, string? MacAddress = null);

internal static class LocalDiscovery
{
    internal const int Port = 49151;
    internal const string Protocol = "GallineroDesk.Discovery/1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<LocalDeviceEndpoint?> FindAsync(string code, CancellationToken cancellationToken,
        IEnumerable<IPEndPoint>? destinations = null, TimeSpan? timeout = null)
    {
        if (!ValidCode(code)) throw new ArgumentException("Introduce un código de nueve dígitos.", nameof(code));
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? TimeSpan.FromMilliseconds(1800));
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var query = JsonSerializer.SerializeToUtf8Bytes(new DiscoveryMessage(Protocol, "find", code, nonce), JsonOptions);
        var targets = (destinations ?? BroadcastTargets()).Distinct().ToArray();
        LocalDeviceEndpoint? found = null;
        try
        {
            foreach (var target in targets)
            {
                try { await socket.SendAsync(query, target, deadline.Token).ConfigureAwait(false); }
                catch (SocketException) { /* An adapter may disconnect while the query is sent. */ }
            }
            while (!deadline.IsCancellationRequested)
            {
                var packet = await socket.ReceiveAsync(deadline.Token).ConfigureAwait(false);
                if (!IsLocalAddress(packet.RemoteEndPoint.Address)) continue;
                var reply = Read(packet.Buffer);
                if (reply is null || reply.Type != "found" || reply.Code != code || reply.Nonce != nonce ||
                    reply.Port is < 1024 or > 65535 || !UpdateClient.IsHash(reply.Fingerprint)) continue;
                var endpoint = Endpoint(reply, packet.RemoteEndPoint.Address);
                if (found is not null && found.Fingerprint != endpoint.Fingerprint) throw new System.IO.InvalidDataException("Dos equipos anuncian el mismo código con identidades diferentes. Revisa las instalaciones antes de conectar.");
                if (found is null) { found = endpoint; deadline.CancelAfter(TimeSpan.FromMilliseconds(180)); }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        cancellationToken.ThrowIfCancellationRequested();
        return found;
    }

    // One short broadcast round; never probe an IP range or open remote sessions.
    public static async Task<IReadOnlyList<LocalDeviceEndpoint>> ScanAsync(CancellationToken cancellationToken,
        IEnumerable<IPEndPoint>? destinations = null, TimeSpan? timeout = null)
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? TimeSpan.FromMilliseconds(1400));
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var query = JsonSerializer.SerializeToUtf8Bytes(new DiscoveryMessage(Protocol, "scan", "000000000", nonce), JsonOptions);
        var results = new Dictionary<string, LocalDeviceEndpoint>(StringComparer.Ordinal);
        try
        {
            foreach (var target in (destinations ?? BroadcastTargets()).Distinct())
            {
                try { await socket.SendAsync(query, target, deadline.Token).ConfigureAwait(false); }
                catch (SocketException) { }
            }
            for (var received = 0; received < 2048 && results.Count < 256; received++)
            {
                var packet = await socket.ReceiveAsync(deadline.Token).ConfigureAwait(false);
                if (!IsLocalAddress(packet.RemoteEndPoint.Address)) continue;
                var reply = Read(packet.Buffer);
                if (reply is null || reply.Type != "found" || reply.Nonce != nonce || reply.Port is < 1024 or > 65535 || !UpdateClient.IsHash(reply.Fingerprint)) continue;
                var endpoint = Endpoint(reply, packet.RemoteEndPoint.Address);
                results[$"{endpoint.Code}/{endpoint.Fingerprint}/{endpoint.Address}"] = endpoint;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        cancellationToken.ThrowIfCancellationRequested();
        return results.Values.ToArray();
    }

    private static LocalDeviceEndpoint Endpoint(DiscoveryMessage message, IPAddress address) => new(message.Code, address, message.Port, SessionIdentity.NormalizeFingerprint(message.Fingerprint!), CleanName(message.Name), Math.Clamp(message.Version, 1, 100), message.PasswordEnabled, Math.Clamp(message.Sessions, 0, 16), WakeTargetStore.ValidMac(message.MacAddress) ? message.MacAddress : null);
    internal static string CleanName(string? name) => new((name ?? "").Where(c => !char.IsControl(c) && c is not ('\u202a' or '\u202b' or '\u202d' or '\u202e' or '\u202c' or '\u2066' or '\u2067' or '\u2068' or '\u2069')).Take(64).ToArray());

    internal static DiscoveryMessage? Read(byte[] bytes)
    {
        if (bytes.Length is 0 or > 1024) return null;
        try
        {
            var message = JsonSerializer.Deserialize<DiscoveryMessage>(bytes, JsonOptions);
            return message is not null && message.Protocol == Protocol && ValidCode(message.Code)
                && message.Nonce is { Length: 32 } && message.Nonce.All(Uri.IsHexDigit) ? message : null;
        }
        catch (JsonException) { return null; }
    }

    internal static byte[] Reply(string code, string nonce, int port, string fingerprint, string name = "", bool passwordEnabled = false, int sessions = 0, string? macAddress = null) =>
        JsonSerializer.SerializeToUtf8Bytes(new DiscoveryMessage(Protocol, "found", code, nonce, port, fingerprint, CleanName(name), 4, passwordEnabled, sessions, macAddress), JsonOptions);
    internal static bool ValidCode(string? code) => code is { Length: 9 } && code.All(char.IsAsciiDigit);

    private static IEnumerable<(IPAddress Address, IPAddress Mask)> Interfaces()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork && address.IPv4Mask is not null && address.IPv4Mask.GetAddressBytes().Any(value => value != 0))
            .Select(address => (address.Address, address.IPv4Mask));
    }

    internal static bool IsLocalAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var remote = address.GetAddressBytes();
        return Interfaces().Any(item =>
        {
            var local = item.Address.GetAddressBytes();
            var mask = item.Mask.GetAddressBytes();
            return Enumerable.Range(0, 4).All(index => (remote[index] & mask[index]) == (local[index] & mask[index]));
        });
    }

    private static IEnumerable<IPEndPoint> BroadcastTargets()
    {
        yield return new IPEndPoint(IPAddress.Broadcast, Port);
        foreach (var item in Interfaces())
        {
            var address = item.Address.GetAddressBytes();
            var mask = item.Mask.GetAddressBytes();
            yield return new IPEndPoint(new IPAddress(Enumerable.Range(0, 4).Select(index => (byte)(address[index] | ~mask[index])).ToArray()), Port);
        }
    }
}

internal sealed class LocalDiscoveryResponder : IAsyncDisposable
{
    private readonly UdpClient _socket;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _loop;
    private int _disposed;
    public int DiscoveryPort => ((IPEndPoint)_socket.Client.LocalEndPoint!).Port;

    public LocalDiscoveryResponder(string code, int tcpPort, string fingerprint, IPEndPoint? listenOn = null,
        Func<string>? name = null, Func<bool>? passwordEnabled = null, Func<int>? sessions = null)
    {
        if (!LocalDiscovery.ValidCode(code) || !UpdateClient.IsHash(fingerprint) || tcpPort is < 1024 or > 65535)
            throw new ArgumentException("La identidad de descubrimiento no es válida.");
        _socket = new UdpClient(listenOn ?? new IPEndPoint(IPAddress.Any, LocalDiscovery.Port));
        _loop = ReceiveAsync(code, tcpPort, fingerprint, name, passwordEnabled, sessions);
    }

    private async Task ReceiveAsync(string code, int tcpPort, string fingerprint, Func<string>? name, Func<bool>? passwordEnabled, Func<int>? sessions)
    {
        var limits = new Dictionary<IPAddress, (long Window, int Count)>();
        try
        {
            while (!_cancellation.IsCancellationRequested)
            {
                var packet = await _socket.ReceiveAsync(_cancellation.Token).ConfigureAwait(false);
                if (!LocalDiscovery.IsLocalAddress(packet.RemoteEndPoint.Address)) continue;
                var message = LocalDiscovery.Read(packet.Buffer);
                if (message is null || !((message.Type == "find" && message.Code == code) || (message.Type == "scan" && message.Code == "000000000"))) continue;
                var now = Environment.TickCount64 / 1000;
                if (limits.Count > 256) limits.Clear();
                limits.TryGetValue(packet.RemoteEndPoint.Address, out var rate);
                rate = rate.Window == now ? (now, rate.Count + 1) : (now, 1);
                limits[packet.RemoteEndPoint.Address] = rate;
                if (rate.Count > 8) continue;
                await _socket.SendAsync(LocalDiscovery.Reply(code, message.Nonce, tcpPort, fingerprint, name?.Invoke() ?? Environment.MachineName, passwordEnabled?.Invoke() ?? false, sessions?.Invoke() ?? 0, NetworkDeviceInfo.MacForPeer(packet.RemoteEndPoint.Address)), packet.RemoteEndPoint, _cancellation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (_cancellation.IsCancellationRequested) { }
        catch (SocketException) when (_cancellation.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cancellation.Cancel();
        _socket.Dispose();
        try { await _loop.ConfigureAwait(false); }
        finally { _cancellation.Dispose(); }
    }
}
