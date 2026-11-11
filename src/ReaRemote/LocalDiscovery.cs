using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace ReaRemote;

internal sealed record LocalDeviceEndpoint(string Code, IPAddress Address, int Port, string Fingerprint);
internal sealed record DiscoveryMessage(string Protocol, string Type, string Code, string Nonce, int Port = 0, string? Fingerprint = null);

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
                return new LocalDeviceEndpoint(code, packet.RemoteEndPoint.Address, reply.Port, reply.Fingerprint!);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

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

    internal static byte[] Reply(string code, string nonce, int port, string fingerprint) =>
        JsonSerializer.SerializeToUtf8Bytes(new DiscoveryMessage(Protocol, "found", code, nonce, port, fingerprint), JsonOptions);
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
    public int DiscoveryPort => ((IPEndPoint)_socket.Client.LocalEndPoint!).Port;

    public LocalDiscoveryResponder(string code, int tcpPort, string fingerprint, IPEndPoint? listenOn = null)
    {
        if (!LocalDiscovery.ValidCode(code) || !UpdateClient.IsHash(fingerprint) || tcpPort is < 1024 or > 65535)
            throw new ArgumentException("La identidad de descubrimiento no es válida.");
        _socket = new UdpClient(listenOn ?? new IPEndPoint(IPAddress.Any, LocalDiscovery.Port));
        _loop = ReceiveAsync(code, tcpPort, fingerprint);
    }

    private async Task ReceiveAsync(string code, int tcpPort, string fingerprint)
    {
        var limits = new Dictionary<IPAddress, (long Window, int Count)>();
        try
        {
            while (!_cancellation.IsCancellationRequested)
            {
                var packet = await _socket.ReceiveAsync(_cancellation.Token).ConfigureAwait(false);
                if (!LocalDiscovery.IsLocalAddress(packet.RemoteEndPoint.Address)) continue;
                var message = LocalDiscovery.Read(packet.Buffer);
                if (message is null || message.Type != "find" || message.Code != code) continue;
                var now = Environment.TickCount64 / 1000;
                if (limits.Count > 256) limits.Clear();
                limits.TryGetValue(packet.RemoteEndPoint.Address, out var rate);
                rate = rate.Window == now ? (now, rate.Count + 1) : (now, 1);
                limits[packet.RemoteEndPoint.Address] = rate;
                if (rate.Count > 8) continue;
                await _socket.SendAsync(LocalDiscovery.Reply(code, message.Nonce, tcpPort, fingerprint), packet.RemoteEndPoint, _cancellation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (_cancellation.IsCancellationRequested) { }
        catch (SocketException) when (_cancellation.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        _cancellation.Cancel();
        _socket.Dispose();
        try { await _loop.ConfigureAwait(false); }
        finally { _cancellation.Dispose(); }
    }
}
