using System.Net;
using System.Net.NetworkInformation;

namespace ReaRemote;
internal static class NetworkDeviceInfo
{
    public static string? MacForAddress(IPAddress? local)
    {
        if (local is null) return null;
        if (local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
        return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetPhysicalAddress().GetAddressBytes().Length == 6)
            .FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(local)))?.GetPhysicalAddress().ToString();
    }
}
