using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace ReaRemote;
internal sealed record NetworkProbeRequest(string Nonce);
internal sealed record NetworkProbeResult(string Nonce, string Code, string Name, string? MacAddress);
internal sealed record NetworkDirectoryRequest(string Nonce, string? Code = null);
internal sealed record NetworkDirectoryResult(string Nonce, DiscoveryMessage[] Devices);
internal sealed record FirewallReadiness(int Profiles, bool TcpRule, bool UdpRule, string? Error = null);
internal static class NetworkReadiness
{
    public static string DescribeProfiles(int profiles) => profiles == 0 ? "sin determinar" : string.Join(", ", new[] { (Flag: 1, Name: "dominio"), (Flag: 2, Name: "privado"), (Flag: 4, Name: "público") }.Where(p => (profiles & p.Flag) != 0).Select(p => p.Name));
    public static bool HasLocalNetwork => NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork));
    internal static async Task<IReadOnlyList<LocalDeviceEndpoint>> ReadDirectoryAsync(IPEndPoint gateway, string? code, CancellationToken token, string? expectedFingerprint = null)
    {
        if (!LocalDiscovery.IsLocalAddress(gateway.Address) || (!LocalDiscovery.IsPrivateAddress(gateway.Address) && !IPAddress.IsLoopback(gateway.Address))) throw new IOException("El directorio debe pertenecer a una puerta de enlace local.");
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(gateway.Address, gateway.Port, token).ConfigureAwait(false);
        string? gatewayFingerprint = null;
        // This channel only obtains untrusted discovery hints. It sends no
        // password, creates no session and never writes the trusted-host store.
        using var tls = new SslStream(client.GetStream(), false, (_, cert, _, _) =>
        { gatewayFingerprint = cert?.GetCertHashString(HashAlgorithmName.SHA256); return gatewayFingerprint is not null && (expectedFingerprint is null || SessionIdentity.NormalizeFingerprint(gatewayFingerprint) == expectedFingerprint); });
        using var controller = ControllerIdentity.CreateCertificate();
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "GallineroDesk local directory", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, ClientCertificates = new X509CertificateCollection { controller }, CertificateRevocationCheckMode = X509RevocationMode.NoCheck }, token).ConfigureAwait(false);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await RemoteProtocol.WriteJsonAsync(tls, MessageType.NetworkDirectory, new NetworkDirectoryRequest(nonce, code), token).ConfigureAwait(false);
        var message = await RemoteProtocol.ReadAsync(tls, token, 65_536).ConfigureAwait(false);
        if (message?.Type != MessageType.NetworkDirectoryResult) throw new IOException("La puerta de enlace necesita actualizar GallineroDesk.");
        var result = RemoteProtocol.ReadJson<NetworkDirectoryResult>(message);
        if (result.Nonce != nonce || result.Devices is null || result.Devices.Length > 65) throw new IOException("Respuesta de directorio no válida.");
        var devices = new List<LocalDeviceEndpoint>();
        foreach (var device in result.Devices)
        {
            if (device is null || (device.Type == "found" && SessionIdentity.NormalizeFingerprint(device.Fingerprint ?? "") != SessionIdentity.NormalizeFingerprint(gatewayFingerprint!))) continue;
            var endpoint = LocalDiscovery.ReadEndpoint(JsonSerializer.SerializeToUtf8Bytes(device), gateway.Address, nonce, true);
            if (endpoint is not null && (code is null || endpoint.Code == code)) devices.Add(endpoint);
        }
        return devices;
    }
    public static async Task<NetworkProbeResult> ProbeAsync(LocalDeviceEndpoint endpoint, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(TimeSpan.FromSeconds(LocalBridge.CanUse(endpoint) ? 10 : 3));
        using var transport = await LocalBridge.OpenAsync(endpoint, deadline.Token).ConfigureAwait(false);
        // This is only a reachability probe: untrusted metadata cannot create a
        // session, change host trust, grant permissions or receive credentials.
        using var tls = new SslStream(transport.Stream, false, (_, cert, _, _) => cert is not null && SessionIdentity.NormalizeFingerprint(cert.GetCertHashString(HashAlgorithmName.SHA256)) == endpoint.Fingerprint);
        using var controller = ControllerIdentity.CreateCertificate();
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "GallineroDesk network probe", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, ClientCertificates = new X509CertificateCollection { controller }, CertificateRevocationCheckMode = X509RevocationMode.NoCheck }, deadline.Token).ConfigureAwait(false);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await RemoteProtocol.WriteJsonAsync(tls, MessageType.NetworkProbe, new NetworkProbeRequest(nonce), deadline.Token).ConfigureAwait(false);
        var message = await RemoteProtocol.ReadAsync(tls, deadline.Token, 4096).ConfigureAwait(false);
        if (message?.Type != MessageType.NetworkProbeResult) throw new IOException("El equipo necesita una versión con diagnóstico de red.");
        var result = RemoteProtocol.ReadJson<NetworkProbeResult>(message);
        if (result.Nonce != nonce || result.Code != endpoint.Code) throw new IOException("La respuesta de red no corresponde al equipo solicitado.");
        return result;
    }
    public static FirewallReadiness ReadFirewall()
    {
        object? instance = null;
        try
        {
            instance = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!);
            dynamic policy = instance!; int profiles = policy.CurrentProfileTypes; bool tcp = false, udp = false;
            foreach (dynamic rule in policy.Rules)
            {
                try
                {
                    if (!(bool)rule.Enabled || (int)rule.Direction != 1 || (int)rule.Action != 1 || ((int)rule.Profiles & profiles) == 0 || !string.Equals((string?)rule.ApplicationName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                    int protocol = rule.Protocol;
                    if (protocol is 6 or 256) tcp = true;
                    if (protocol is 17 or 256) udp = true;
                }
                finally { if (Marshal.IsComObject(rule)) Marshal.FinalReleaseComObject(rule); }
            }
            return new(profiles, tcp, udp);
        }
        catch (Exception error) { return new(0, false, false, error.Message); }
        finally { if (instance is not null && Marshal.IsComObject(instance)) Marshal.FinalReleaseComObject(instance); }
    }
    public static bool TryRunConfiguration(string[] args)
    {
        if (!args.Contains("--configure-private-network", StringComparer.Ordinal)) return false;
        var executable = Environment.ProcessPath!;
        var suffix = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(executable)))[..12];
        object? instance = null;
        try
        {
            instance = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!); dynamic policy = instance!;
            foreach (var protocol in new[] { 6, 17 })
            {
                var name = "GallineroDesk LAN " + (protocol == 6 ? "TCP " : "UDP ") + suffix;
                object? ruleObject = null; bool created = false;
                try
                {
                    try { ruleObject = policy.Rules.Item(name); }
                    catch (COMException) { ruleObject = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule")!); created = true; }
                    dynamic rule = ruleObject!;
                    rule.Name = name; rule.Description = "GallineroDesk: recepción únicamente desde la subred local en red privada o dominio.";
                    rule.ApplicationName = executable; rule.Protocol = protocol; rule.LocalPorts = protocol == 17 ? "49151" : "*";
                    rule.Direction = 1; rule.Action = 1; rule.Profiles = 3; rule.RemoteAddresses = "LocalSubnet"; rule.EdgeTraversal = false; rule.Enabled = true;
                    if (created) policy.Rules.Add(rule);
                }
                finally { if (ruleObject is not null && Marshal.IsComObject(ruleObject)) Marshal.FinalReleaseComObject(ruleObject); }
            }
            Environment.ExitCode = 0;
        }
        catch (Exception) { Environment.ExitCode = 5; }
        finally { if (instance is not null && Marshal.IsComObject(instance)) Marshal.FinalReleaseComObject(instance); }
        return true;
    }
}
