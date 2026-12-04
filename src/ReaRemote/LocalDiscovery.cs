using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace ReaRemote;

internal sealed record LocalDeviceEndpoint(string Code, IPAddress Address, int Port, string Fingerprint, string Name = "", int Version = 1, bool PasswordEnabled = false, int Sessions = 0, string? MacAddress = null, IPAddress? DiscoveredVia = null, LocalGatewayEndpoint? Gateway = null, IReadOnlyList<LocalGatewayEndpoint>? AlternateGateways = null);
internal sealed record DiscoveryMessage(string Protocol, string Type, string Code, string Nonce, int Port = 0, string? Fingerprint = null, string Name = "", int Version = 1, bool PasswordEnabled = false, int Sessions = 0, string? MacAddress = null, bool IncludeNeighbors = false, string? Address = null, int GatewayPort = 0, string? GatewayFingerprint = null);

internal static class LocalDiscovery
{
    internal const int Port = 49151;
    internal const string Protocol = "GallineroDesk.Discovery/1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<LocalDeviceEndpoint?> FindAsync(string code, CancellationToken cancellationToken,
        IEnumerable<IPEndPoint>? destinations = null, TimeSpan? timeout = null, IEnumerable<IPEndPoint>? directoryGateways = null, bool includeNeighbors = true)
    {
        if (!ValidCode(code)) throw new ArgumentException("Introduce un código de nueve dígitos.", nameof(code));
        var results = await QueryAsync(code, cancellationToken, destinations, timeout ?? TimeSpan.FromMilliseconds(2200), includeNeighbors, directoryGateways).ConfigureAwait(false);
        if (results.Select(d => d.Fingerprint).Distinct().Skip(1).Any()) throw new System.IO.InvalidDataException("Dos equipos anuncian el mismo código con identidades diferentes. Revisa las instalaciones antes de conectar.");
        return results.FirstOrDefault();
    }

    // One short discovery round, including the known local gateways. No IP-range
    // scans, session forwarding, or public Internet discovery.
    public static Task<IReadOnlyList<LocalDeviceEndpoint>> ScanAsync(CancellationToken cancellationToken,
        IEnumerable<IPEndPoint>? destinations = null, TimeSpan? timeout = null, bool includeNeighbors = true, IEnumerable<IPEndPoint>? directoryGateways = null) =>
        QueryAsync(null, cancellationToken, destinations, timeout ?? TimeSpan.FromMilliseconds(1900), includeNeighbors, directoryGateways);

    private static async Task<IReadOnlyList<LocalDeviceEndpoint>> QueryAsync(string? code, CancellationToken cancellationToken,
        IEnumerable<IPEndPoint>? destinations, TimeSpan timeout, bool includeNeighbors, IEnumerable<IPEndPoint>? directoryGateways)
    {
        using var socket = CreateSocket(new IPEndPoint(IPAddress.Any, 0));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var query = JsonSerializer.SerializeToUtf8Bytes(new DiscoveryMessage(Protocol, code is null ? "scan" : "find", code ?? "000000000", nonce, IncludeNeighbors: includeNeighbors), JsonOptions);
        var results = new Dictionary<string, LocalDeviceEndpoint>(StringComparer.Ordinal);
        var directoryTargets = includeNeighbors && (destinations is null || directoryGateways is not null)
            ? (directoryGateways ?? DirectoryTargets()).Distinct().Take(4).ToArray() : [];
        var queriedDirectories = directoryTargets.ToHashSet();
        var peerDirectories = new List<Task<IReadOnlyList<LocalDeviceEndpoint>>>();
        var directories = directoryTargets.Length > 0
            ? QueryDirectoriesAsync(code, directoryTargets, deadline.Token)
            : Task.FromResult<IReadOnlyList<LocalDeviceEndpoint>>([]);
        void Remember(LocalDeviceEndpoint endpoint)
        {
            if (code is not null && endpoint.Code != code) return;
            var key = $"{endpoint.Code}/{endpoint.Fingerprint}/{endpoint.Address}";
            if (!results.TryGetValue(key, out var previous)) results[key] = endpoint;
            else
            {
                var routes = new[] { previous.Gateway, endpoint.Gateway }.Concat(previous.AlternateGateways ?? []).Concat(endpoint.AlternateGateways ?? []).OfType<LocalGatewayEndpoint>().Distinct().Take(4).ToArray();
                var preferred = previous.DiscoveredVia is null ? previous : endpoint;
                results[key] = preferred with { Gateway = routes.FirstOrDefault(), AlternateGateways = routes.Skip(1).ToArray() };
            }
        }
        try
        {
            foreach (var target in (destinations ?? BroadcastTargets()).Distinct())
            {
                try { await socket.SendAsync(query, target, deadline.Token).ConfigureAwait(false); }
                catch (SocketException) { }
            }
            for (var received = 0; received < 2048 && results.Count < 256; received++)
            {
                var packet = await ReceiveDatagramAsync(socket, deadline.Token).ConfigureAwait(false);
                var endpoint = ReadEndpoint(packet.Buffer, packet.RemoteEndPoint.Address, nonce, includeNeighbors);
                if (endpoint is null || (code is not null && endpoint.Code != code)) continue;
                Remember(endpoint);
                // At most two directly discovered peers can also supply a LAN
                // roster. This covers Wi-Fi peer isolation with a reachable
                // wired helper, without making every PC broadcast every roster.
                var peerDirectory = new IPEndPoint(endpoint.Address, endpoint.Port);
                if (includeNeighbors && destinations is null && endpoint.DiscoveredVia is null && endpoint.Version >= 7 &&
                    !IsOwnAddress(endpoint.Address) && peerDirectories.Count < 2 && queriedDirectories.Add(peerDirectory))
                    peerDirectories.Add(ReadDirectorySafeAsync(peerDirectory, code, deadline.Token, endpoint.Fingerprint));
            }
        }
        catch (SocketException) { /* Keep any UDP replies and the independent TCP directory result. */ }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        foreach (var endpoint in await directories.ConfigureAwait(false)) Remember(endpoint);
        foreach (var endpoint in (await Task.WhenAll(peerDirectories).ConfigureAwait(false)).SelectMany(d => d)) Remember(endpoint);
        cancellationToken.ThrowIfCancellationRequested();
        return results.Values.OrderBy(d => d.DiscoveredVia is not null).ToArray();
    }

    private static async Task<IReadOnlyList<LocalDeviceEndpoint>> QueryDirectoriesAsync(string? code, IEnumerable<IPEndPoint> gateways, CancellationToken token)
    {
        var tasks = gateways.Distinct().Take(4).Select(gateway => ReadDirectorySafeAsync(gateway, code, token));
        return (await Task.WhenAll(tasks).ConfigureAwait(false)).SelectMany(d => d).Take(256).ToArray();
    }

    private static async Task<IReadOnlyList<LocalDeviceEndpoint>> ReadDirectorySafeAsync(IPEndPoint gateway, string? code, CancellationToken token, string? fingerprint = null)
    {
        try { return await NetworkReadiness.ReadDirectoryAsync(gateway, code, token, fingerprint).ConfigureAwait(false); }
        catch (Exception error) when (error is SocketException or System.IO.IOException or System.Security.Authentication.AuthenticationException or JsonException or OperationCanceledException) { return []; }
    }

    private static IEnumerable<IPEndPoint> DirectoryTargets()
    {
        foreach (var gateway in GatewayAddresses()) yield return new(gateway, 49152);
        foreach (var saved in DeviceBookStore.Load().Take(32))
            if (IPAddress.TryParse(saved.LocalHost, out var address) && IsPrivateAddress(address) && IsLocalAddress(address) && !IsOwnAddress(address) && saved.LocalPort is >= 1024 and <= 65535)
                yield return new(address, saved.LocalPort);
    }

    internal static UdpClient CreateSocket(IPEndPoint endpoint)
    {
        var socket = new UdpClient(endpoint) { EnableBroadcast = true };
        if (OperatingSystem.IsWindows())
        {
            // ICMP Port Unreachable belongs to an earlier datagram, not to the
            // discovery listener. Windows must not terminate it on a closed peer.
            try { socket.Client.IOControl(unchecked((int)0x9800000C), new byte[4], null); } // SIO_UDP_CONNRESET
            catch (SocketException) { /* ReceiveDatagramAsync also handles this provider's transient errors. */ }
        }
        return socket;
    }

    internal static async Task<UdpReceiveResult> ReceiveDatagramAsync(UdpClient socket, CancellationToken token)
    {
        while (true)
        {
            try { return await socket.ReceiveAsync(token).ConfigureAwait(false); }
            catch (SocketException error) when (!token.IsCancellationRequested && error.SocketErrorCode is SocketError.ConnectionReset or SocketError.NetworkReset or SocketError.NetworkDown or SocketError.ConnectionRefused or SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.MessageSize)
            { await Task.Delay(20, token).ConfigureAwait(false); }
        }
    }

    internal static LocalDeviceEndpoint? ReadEndpoint(byte[] bytes, IPAddress sender, string nonce, bool includeNeighbors)
    {
        if (!IsLocalAddress(sender)) return null;
        var reply = Read(bytes);
        if (reply is null || reply.Nonce != nonce || reply.Port is < 1024 or > 65535 || !UpdateClient.IsHash(reply.Fingerprint)) return null;
        var address = sender;
        IPAddress? via = null;
        LocalGatewayEndpoint? gateway = null;
        if (reply.Type == "neighbor" && includeNeighbors)
        {
            // The directory is only a hint from a directly attached LAN peer.
            // TLS and the usual password/consent still authenticate the target.
            if ((!IsPrivateAddress(sender) && !IPAddress.IsLoopback(sender)) || !IPAddress.TryParse(reply.Address, out var routed) || !IsPrivateAddress(routed)) return null;
            address = routed; via = sender;
            if (reply.GatewayPort is >= 1024 and <= 65535 && UpdateClient.IsHash(reply.GatewayFingerprint))
                gateway = new(sender, reply.GatewayPort, SessionIdentity.NormalizeFingerprint(reply.GatewayFingerprint!));
        }
        else if (reply.Type != "found") return null;
        return new(reply.Code, address, reply.Port, SessionIdentity.NormalizeFingerprint(reply.Fingerprint!), CleanName(reply.Name), Math.Clamp(reply.Version, 1, 100), reply.PasswordEnabled, Math.Clamp(reply.Sessions, 0, 16), WakeTargetStore.ValidMac(reply.MacAddress) ? reply.MacAddress : null, via, gateway);
    }

    internal static byte[] NeighborReply(LocalDeviceEndpoint endpoint, string nonce, int gatewayPort = 0, string? gatewayFingerprint = null) => JsonSerializer.SerializeToUtf8Bytes(
        new DiscoveryMessage(Protocol, "neighbor", endpoint.Code, nonce, endpoint.Port, endpoint.Fingerprint, CleanName(endpoint.Name), endpoint.Version, endpoint.PasswordEnabled, endpoint.Sessions, endpoint.MacAddress, Address: endpoint.Address.ToString(), GatewayPort: gatewayPort, GatewayFingerprint: gatewayFingerprint), JsonOptions);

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
        JsonSerializer.SerializeToUtf8Bytes(new DiscoveryMessage(Protocol, "found", code, nonce, port, fingerprint, CleanName(name), 7, passwordEnabled, sessions, macAddress), JsonOptions);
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
        foreach (var gateway in GatewayAddresses()) yield return new IPEndPoint(gateway, Port);
    }

    private static IEnumerable<IPAddress> GatewayAddresses() => NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
        .SelectMany(n => n.GetIPProperties().GatewayAddresses).Select(g => g.Address).Where(a => IsPrivateAddress(a) && IsLocalAddress(a)).Distinct().Take(4);
}

internal sealed class LocalDiscoveryResponder : IAsyncDisposable
{
    private readonly UdpClient _socket;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _loop;
    private readonly string _code;
    private readonly LocalDiscoveryDirectory? _directory;
    private readonly Func<string, CancellationToken, Task<LocalDeviceEndpoint?>> _directLookup;
    private readonly bool _explicitDirectory;
    private readonly List<Task> _directoryTasks = [];
    private readonly object _budgetLock = new();
    private long _budgetWindow;
    private int _budgetCount;
    private int _disposed;
    public int DiscoveryPort => ((IPEndPoint)_socket.Client.LocalEndPoint!).Port;
    public bool IsRunning => Volatile.Read(ref _disposed) == 0 && !_loop.IsCompleted;

    public LocalDiscoveryResponder(string code, int tcpPort, string fingerprint, IPEndPoint? listenOn = null,
        Func<string>? name = null, Func<bool>? passwordEnabled = null, Func<int>? sessions = null,
        Func<CancellationToken, Task<IReadOnlyList<LocalDeviceEndpoint>>>? neighbors = null,
        Func<string, CancellationToken, Task<LocalDeviceEndpoint?>>? directLookup = null)
    {
        if (!LocalDiscovery.ValidCode(code) || !UpdateClient.IsHash(fingerprint) || tcpPort is < 1024 or > 65535)
            throw new ArgumentException("La identidad de descubrimiento no es válida.");
        _code = code;
        _socket = LocalDiscovery.CreateSocket(listenOn ?? new IPEndPoint(IPAddress.Any, LocalDiscovery.Port));
        _explicitDirectory = neighbors is not null;
        _directLookup = directLookup ?? ((requested, ct) => LocalDiscovery.FindAsync(requested, ct, timeout: TimeSpan.FromMilliseconds(1100), includeNeighbors: false));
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
                var packet = await LocalDiscovery.ReceiveDatagramAsync(_socket, _cancellation.Token).ConfigureAwait(false);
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
                    (_explicitDirectory || ((LocalDiscovery.CanShareDiscovery || (message.Type == "find" && message.Code != code)) && !LocalDiscovery.IsOwnAddress(packet.RemoteEndPoint.Address))) &&
                    (LocalDiscovery.IsPrivateAddress(packet.RemoteEndPoint.Address) || (_explicitDirectory && IPAddress.IsLoopback(packet.RemoteEndPoint.Address))))
                {
                    // A client sends the same nonce via broadcast and its gateway.
                    // Share one roster per query rather than multiplying replies.
                    var key = packet.RemoteEndPoint + "/" + message.Nonce;
                    if (directoryRequests.TryGetValue(key, out var seen) && now - seen < 10) continue;
                    if (directoryRequests.Count >= 256) directoryRequests.Clear();
                    directoryRequests[key] = now;
                    _directoryTasks.Add(SendNeighborsAsync(message, packet.RemoteEndPoint, tcpPort, fingerprint));
                }
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (_cancellation.IsCancellationRequested) { }
        catch (SocketException) when (_cancellation.IsCancellationRequested) { }
    }

    private async Task SendNeighborsAsync(DiscoveryMessage request, IPEndPoint peer, int tcpPort, string fingerprint)
    {
        try
        {
            var neighbors = await GetNeighborsAsync(peer.Address, _cancellation.Token).ConfigureAwait(false);
            if (request.Type == "find" && request.Code != _code && !neighbors.Any(d => d.Code == request.Code))
            {
                var recovered = await _directLookup(request.Code, _cancellation.Token).ConfigureAwait(false);
                if (recovered is not null && recovered.Code == request.Code && recovered.DiscoveredVia is null && LocalDiscovery.IsPrivateAddress(recovered.Address) && LocalDiscovery.IsLocalAddress(recovered.Address))
                    neighbors = new[] { recovered };
            }
            foreach (var endpoint in neighbors.Where(d => request.Type == "scan" || d.Code == request.Code).Take(64))
            {
                lock (_budgetLock)
                {
                    var now = Environment.TickCount64 / 1000;
                    if (now != _budgetWindow) { _budgetWindow = now; _budgetCount = 0; }
                    if (++_budgetCount > 256) break;
                }
                await _socket.SendAsync(LocalDiscovery.NeighborReply(endpoint, request.Nonce, tcpPort, fingerprint), peer, _cancellation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (_cancellation.IsCancellationRequested) { }
        catch (SocketException) { }
        catch (NetworkInformationException) { }
    }

    public async Task<IReadOnlyList<LocalDeviceEndpoint>> GetNeighborsAsync(IPAddress peer, CancellationToken token)
    {
        if (_directory is null || (!LocalDiscovery.IsPrivateAddress(peer) && !(_explicitDirectory && IPAddress.IsLoopback(peer))) ||
            (!_explicitDirectory && LocalDiscovery.IsOwnAddress(peer))) return [];
        var neighbors = await _directory.GetAsync(_cancellation.Token).WaitAsync(token).ConfigureAwait(false);
        return neighbors.Where(d => d.DiscoveredVia is null && d.Code != _code && LocalDiscovery.IsPrivateAddress(d.Address)).Take(256).ToArray();
    }

    public async Task<LocalDeviceEndpoint?> ResolveBridgeTargetAsync(IPAddress peer, string code, string fingerprint, CancellationToken token)
    {
        if (_directory is null || !LocalDiscovery.IsLocalAddress(peer) || (!LocalDiscovery.IsPrivateAddress(peer) && !IPAddress.IsLoopback(peer))) return null;
        var neighbors = await _directory.GetAsync(_cancellation.Token).WaitAsync(token).ConfigureAwait(false);
        var matches = neighbors.Where(d => d.Code == code && d.DiscoveredVia is null && d.Gateway is null &&
            LocalDiscovery.IsPrivateAddress(d.Address) && LocalDiscovery.IsLocalAddress(d.Address)).ToArray();
        if (matches.Select(d => d.Fingerprint).Distinct().Skip(1).Any()) throw new System.IO.InvalidDataException("El código corresponde a más de una identidad en la red.");
        var cached = matches.FirstOrDefault(d => d.Fingerprint == fingerprint);
        if (cached is not null) return cached;
        // A short broadcast round may omit a Wi-Fi peer. Recheck the requested
        // code directly instead of turning a partial roster into unavailability.
        var recovered = await _directLookup(code, token).ConfigureAwait(false);
        return recovered is not null && recovered.Code == code && recovered.Fingerprint == fingerprint && recovered.DiscoveredVia is null && recovered.Gateway is null &&
            LocalDiscovery.IsPrivateAddress(recovered.Address) && LocalDiscovery.IsLocalAddress(recovered.Address) ? recovered : null;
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
            if (_refresh is null || _refresh.IsFaulted || _refresh.IsCanceled || (_refresh.IsCompleted && _clock() >= _expires))
            {
                _expires = _clock() + 10_000;
                _refresh = scan(cancellationToken);
            }
            return _refresh;
        }
    }
}
