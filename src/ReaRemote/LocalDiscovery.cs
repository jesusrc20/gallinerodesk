using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace ReaRemote;

internal sealed record LocalDeviceEndpoint(string Code, IPAddress Address, int Port, string Fingerprint, string Name = "", int Version = 1, bool PasswordEnabled = false, int Sessions = 0, string? MacAddress = null, IPAddress? DiscoveredVia = null);
internal sealed record DiscoveryMessage(string Protocol, string Type, string Code, string Nonce, int Port = 0, string? Fingerprint = null, string Name = "", int Version = 1, bool PasswordEnabled = false, int Sessions = 0, string? MacAddress = null, bool IncludeNeighbors = false, string? Address = null);

internal static class LocalDiscovery
{
    internal const int Port = 49151;
    internal const string Protocol = "GallineroDesk.Discovery/1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<LocalDeviceEndpoint?> FindAsync(string code, CancellationToken cancellationToken,
        IEnumerable<IPEndPoint>? destinations = null, TimeSpan? timeout = null)
    {
        if (!ValidCode(code)) throw new ArgumentException("Introduce un código de nueve dígitos.", nameof(code));
        var results = await QueryAsync(code, cancellationToken, destinations, timeout ?? TimeSpan.FromMilliseconds(1800), true).ConfigureAwait(false);
        if (results.Select(d => d.Fingerprint).Distinct().Skip(1).Any()) throw new System.IO.InvalidDataException("Dos equipos anuncian el mismo código con identidades diferentes. Revisa las instalaciones antes de conectar.");
        return results.FirstOrDefault();
    }

    // One short discovery round, including the known local gateways. No IP-range
    // scans, session forwarding, or public Internet discovery.
    public static Task<IReadOnlyList<LocalDeviceEndpoint>> ScanAsync(CancellationToken cancellationToken,
        IEnumerable<IPEndPoint>? destinations = null, TimeSpan? timeout = null, bool includeNeighbors = true) =>
        QueryAsync(null, cancellationToken, destinations, timeout ?? TimeSpan.FromMilliseconds(1600), includeNeighbors);

    private static async Task<IReadOnlyList<LocalDeviceEndpoint>> QueryAsync(string? code, CancellationToken cancellationToken,
        IEnumerable<IPEndPoint>? destinations, TimeSpan timeout, bool includeNeighbors)
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var query = JsonSerializer.SerializeToUtf8Bytes(new DiscoveryMessage(Protocol, code is null ? "scan" : "find", code ?? "000000000", nonce, IncludeNeighbors: includeNeighbors), JsonOptions);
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
                var endpoint = ReadEndpoint(packet.Buffer, packet.RemoteEndPoint.Address, nonce, includeNeighbors);
                if (endpoint is null || (code is not null && endpoint.Code != code)) continue;
                var key = $"{endpoint.Code}/{endpoint.Fingerprint}/{endpoint.Address}";
                if (!results.TryGetValue(key, out var previous) || previous.DiscoveredVia is not null) results[key] = endpoint;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        cancellationToken.ThrowIfCancellationRequested();
        return results.Values.OrderBy(d => d.DiscoveredVia is not null).ToArray();
    }

    internal static LocalDeviceEndpoint? ReadEndpoint(byte[] bytes, IPAddress sender, string nonce, bool includeNeighbors)
    {
        if (!IsLocalAddress(sender)) return null;
        var reply = Read(bytes);
        if (reply is null || reply.Nonce != nonce || reply.Port is < 1024 or > 65535 || !UpdateClient.IsHash(reply.Fingerprint)) return null;
        var address = sender;
        IPAddress? via = null;
        if (reply.Type == "neighbor" && includeNeighbors)
        {
            // The directory is only a hint from a directly attached LAN peer.
            // TLS and the usual password/consent still authenticate the target.
            if ((!IsPrivateAddress(sender) && !IPAddress.IsLoopback(sender)) || !IPAddress.TryParse(reply.Address, out var routed) || !IsPrivateAddress(routed)) return null;
            address = routed; via = sender;
        }
        else if (reply.Type != "found") return null;
        return new(reply.Code, address, reply.Port, SessionIdentity.NormalizeFingerprint(reply.Fingerprint!), CleanName(reply.Name), Math.Clamp(reply.Version, 1, 100), reply.PasswordEnabled, Math.Clamp(reply.Sessions, 0, 16), WakeTargetStore.ValidMac(reply.MacAddress) ? reply.MacAddress : null, via);
    }

    internal static byte[] NeighborReply(LocalDeviceEndpoint endpoint, string nonce) => JsonSerializer.SerializeToUtf8Bytes(
        new DiscoveryMessage(Protocol, "neighbor", endpoint.Code, nonce, endpoint.Port, endpoint.Fingerprint, CleanName(endpoint.Name), endpoint.Version, endpoint.PasswordEnabled, endpoint.Sessions, endpoint.MacAddress, Address: endpoint.Address.ToString()), JsonOptions);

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
        JsonSerializer.SerializeToUtf8Bytes(new DiscoveryMessage(Protocol, "found", code, nonce, port, fingerprint, CleanName(name), 5, passwordEnabled, sessions, macAddress), JsonOptions);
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

    internal static bool IsPrivateAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) || (bytes[0] == 192 && bytes[1] == 168);
    }

    internal static bool CanShareDiscovery => Interfaces().Where(i => IsPrivateAddress(i.Address))
        .Select(i => string.Join(".", i.Address.GetAddressBytes().Zip(i.Mask.GetAddressBytes(), (a, m) => a & m)) + "/" + i.Mask).Distinct().Skip(1).Any();

    internal static bool IsOwnAddress(IPAddress address) => IPAddress.IsLoopback(address) || Interfaces().Any(i => i.Address.Equals(address));

    internal static bool ShareLocalSubnet(IPAddress left, IPAddress right) => Interfaces().Any(item =>
    {
        var local = item.Address.GetAddressBytes(); var mask = item.Mask.GetAddressBytes();
        var a = left.GetAddressBytes(); var b = right.GetAddressBytes();
        return a.Length == 4 && b.Length == 4 && Enumerable.Range(0, 4).All(i => (a[i] & mask[i]) == (local[i] & mask[i]) && (b[i] & mask[i]) == (local[i] & mask[i]));
    });

    private static IEnumerable<IPEndPoint> BroadcastTargets()
    {
        yield return new IPEndPoint(IPAddress.Broadcast, Port);
        foreach (var item in Interfaces())
        {
            var address = item.Address.GetAddressBytes();
            var mask = item.Mask.GetAddressBytes();
            yield return new IPEndPoint(new IPAddress(Enumerable.Range(0, 4).Select(index => (byte)(address[index] | ~mask[index])).ToArray()), Port);
        }
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            foreach (var gateway in adapter.GetIPProperties().GatewayAddresses.Where(g => IsPrivateAddress(g.Address) && IsLocalAddress(g.Address)).Take(8))
                yield return new IPEndPoint(gateway.Address, Port);
    }
}

internal sealed class LocalDiscoveryResponder : IAsyncDisposable
{
    private readonly UdpClient _socket;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _loop;
    private readonly LocalDiscoveryDirectory? _directory;
    private readonly bool _explicitDirectory;
    private readonly List<Task> _directoryTasks = [];
    private readonly object _budgetLock = new();
    private long _budgetWindow;
    private int _budgetCount;
    private int _disposed;
    public int DiscoveryPort => ((IPEndPoint)_socket.Client.LocalEndPoint!).Port;

    public LocalDiscoveryResponder(string code, int tcpPort, string fingerprint, IPEndPoint? listenOn = null,
        Func<string>? name = null, Func<bool>? passwordEnabled = null, Func<int>? sessions = null,
        Func<CancellationToken, Task<IReadOnlyList<LocalDeviceEndpoint>>>? neighbors = null)
    {
        if (!LocalDiscovery.ValidCode(code) || !UpdateClient.IsHash(fingerprint) || tcpPort is < 1024 or > 65535)
            throw new ArgumentException("La identidad de descubrimiento no es válida.");
        _socket = new UdpClient(listenOn ?? new IPEndPoint(IPAddress.Any, LocalDiscovery.Port));
        _explicitDirectory = neighbors is not null;
        if (neighbors is not null || listenOn is null) _directory = new(neighbors ?? (ct => LocalDiscovery.ScanAsync(ct, timeout: TimeSpan.FromMilliseconds(650), includeNeighbors: false)));
        _loop = ReceiveAsync(code, tcpPort, fingerprint, name, passwordEnabled, sessions);
    }

    private async Task ReceiveAsync(string code, int tcpPort, string fingerprint, Func<string>? name, Func<bool>? passwordEnabled, Func<int>? sessions)
    {
        var limits = new Dictionary<IPAddress, (long Window, int Count)>();
        var directoryRequests = new Dictionary<string, long>(StringComparer.Ordinal);
        try
        {
            while (!_cancellation.IsCancellationRequested)
            {
                var packet = await _socket.ReceiveAsync(_cancellation.Token).ConfigureAwait(false);
                if (!LocalDiscovery.IsLocalAddress(packet.RemoteEndPoint.Address)) continue;
                var message = LocalDiscovery.Read(packet.Buffer);
                if (message is null || !(message.Type == "find" || (message.Type == "scan" && message.Code == "000000000"))) continue;
                var now = Environment.TickCount64 / 1000;
                if (limits.Count > 256) limits.Clear();
                limits.TryGetValue(packet.RemoteEndPoint.Address, out var rate);
                rate = rate.Window == now ? (now, rate.Count + 1) : (now, 1);
                limits[packet.RemoteEndPoint.Address] = rate;
                if (rate.Count > 8) continue;
                try
                {
                    if (message.Type == "scan" || message.Code == code)
                        await _socket.SendAsync(LocalDiscovery.Reply(code, message.Nonce, tcpPort, fingerprint, name?.Invoke() ?? Environment.MachineName, passwordEnabled?.Invoke() ?? false, sessions?.Invoke() ?? 0, NetworkDeviceInfo.MacForPeer(packet.RemoteEndPoint.Address)), packet.RemoteEndPoint, _cancellation.Token).ConfigureAwait(false);
                }
                catch (SocketException) when (!_cancellation.IsCancellationRequested) { /* A peer may leave the Wi-Fi. */ }
                _directoryTasks.RemoveAll(t => t.IsCompleted);
                if (message.IncludeNeighbors && _directory is not null && _directoryTasks.Count < 4 &&
                    (_explicitDirectory || (LocalDiscovery.CanShareDiscovery && !LocalDiscovery.IsOwnAddress(packet.RemoteEndPoint.Address))) &&
                    (LocalDiscovery.IsPrivateAddress(packet.RemoteEndPoint.Address) || (_explicitDirectory && IPAddress.IsLoopback(packet.RemoteEndPoint.Address))))
                {
                    // A client sends the same nonce via broadcast and its gateway.
                    // Share one roster per query rather than multiplying replies.
                    var key = packet.RemoteEndPoint + "/" + message.Nonce;
                    if (directoryRequests.TryGetValue(key, out var seen) && now - seen < 10) continue;
                    if (directoryRequests.Count >= 256) directoryRequests.Clear();
                    directoryRequests[key] = now;
                    _directoryTasks.Add(SendNeighborsAsync(code, message, packet.RemoteEndPoint));
                }
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (_cancellation.IsCancellationRequested) { }
        catch (SocketException) when (_cancellation.IsCancellationRequested) { }
    }

    private async Task SendNeighborsAsync(string ownCode, DiscoveryMessage request, IPEndPoint peer)
    {
        try
        {
            var neighbors = await _directory!.GetAsync(_cancellation.Token).ConfigureAwait(false);
            foreach (var endpoint in neighbors.Where(d => d.DiscoveredVia is null && d.Code != ownCode &&
                LocalDiscovery.IsPrivateAddress(d.Address) && !LocalDiscovery.ShareLocalSubnet(d.Address, peer.Address) &&
                (request.Type == "scan" || d.Code == request.Code)).Take(64))
            {
                lock (_budgetLock)
                {
                    var now = Environment.TickCount64 / 1000;
                    if (now != _budgetWindow) { _budgetWindow = now; _budgetCount = 0; }
                    if (++_budgetCount > 256) break;
                }
                await _socket.SendAsync(LocalDiscovery.NeighborReply(endpoint, request.Nonce), peer, _cancellation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (_cancellation.IsCancellationRequested) { }
        catch (SocketException) { }
        catch (NetworkInformationException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cancellation.Cancel();
        _socket.Dispose();
        try { await _loop.ConfigureAwait(false); await Task.WhenAll(_directoryTasks).ConfigureAwait(false); }
        finally { _cancellation.Dispose(); }
    }
}

internal sealed class LocalDiscoveryDirectory(Func<CancellationToken, Task<IReadOnlyList<LocalDeviceEndpoint>>> scan, Func<long>? clock = null)
{
    private readonly object _gate = new();
    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    private Task<IReadOnlyList<LocalDeviceEndpoint>>? _refresh;
    private long _expires;
    public Task<IReadOnlyList<LocalDeviceEndpoint>> GetAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_refresh is null || (_refresh.IsCompleted && _clock() >= _expires))
            {
                _expires = _clock() + 10_000;
                _refresh = scan(cancellationToken);
            }
            return _refresh;
        }
    }
}
