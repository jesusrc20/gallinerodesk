using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ReaRemote;
internal static class WakeOnLan
{
    public static byte[] CreatePacket(string mac)
    {
        var value = mac.Replace(":", "").Replace("-", "").Replace(" ", "");
        if (value.Length != 12 || !value.All(Uri.IsHexDigit)) throw new ArgumentException("Escribe la dirección MAC del equipo: por ejemplo, AA:BB:CC:DD:EE:FF.");
        var address = Convert.FromHexString(value);
        var packet = new byte[102]; Array.Fill(packet, (byte)255, 0, 6);
        for (var i = 0; i < 16; i++) address.CopyTo(packet, 6 + i * 6);
        return packet;
    }
    public static async Task SendAsync(string mac, string broadcast = "255.255.255.255")
    {
        var packet = CreatePacket(mac);
        using var socket = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        var destinations = new HashSet<IPAddress> { IPAddress.Broadcast };
        if (IPAddress.TryParse(broadcast, out var supplied) && supplied.AddressFamily == AddressFamily.InterNetwork) destinations.Add(supplied);
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            foreach (var entry in adapter.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.IPv4Mask is not null))
            {
                var address = entry.Address.GetAddressBytes(); var mask = entry.IPv4Mask!.GetAddressBytes();
                if (mask.All(b => b == 0)) continue;
                destinations.Add(new IPAddress(address.Select((b, i) => (byte)(b | ~mask[i])).ToArray()));
            }
        foreach (var destination in destinations) await socket.SendAsync(packet, new IPEndPoint(destination, 9));
    }
}
