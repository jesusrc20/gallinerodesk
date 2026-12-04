using System.Net;
using System.Net.NetworkInformation;

namespace ReaRemote;
internal static class NetworkDeviceInfo
{
    public static string? MacForPeer(IPAddress peer)
    {
        if (peer.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || IPAddress.IsLoopback(peer)) return null;
        var remote = peer.GetAddressBytes();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            foreach (var address in adapter.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && a.IPv4Mask is not null))
            {
                var local = address.Address.GetAddressBytes(); var mask = address.IPv4Mask!.GetAddressBytes();
                if (Enumerable.Range(0, 4).All(i => (local[i] & mask[i]) == (remote[i] & mask[i]))) return adapter.GetPhysicalAddress().ToString();
            }
        return null;
    }
    public static string? MacForAddress(IPAddress? local)
    {
        if (local is null) return null;
        if (local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
        return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetPhysicalAddress().GetAddressBytes().Length == 6)
            .FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(local)))?.GetPhysicalAddress().ToString();
    }
}
