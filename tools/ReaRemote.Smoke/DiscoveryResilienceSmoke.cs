using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using ReaRemote;

internal static class DiscoveryResilienceSmoke
{
    public static async Task RunAsync()
    {
        const string code = "987654321";
        var neighbor = new LocalDeviceEndpoint(code, IPAddress.Parse("10.42.0.20"), 49152, new string('B', 64), "Equipo destino", 6);
        await using (var responder = new LocalDiscoveryResponder("333444555", 49152, new string('A', 64), new(IPAddress.Loopback, 0),
            neighbors: async ct => { await Task.Delay(70, ct); return new[] { neighbor }; }))
        {
            var endpoint = new IPEndPoint(IPAddress.Loopback, responder.DiscoveryPort);
            // A query can finish before a delayed directory reply. The resulting
            // ICMP error must not kill the listener for all subsequent clients.
            using (var departed = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var query = new DiscoveryMessage(LocalDiscovery.Protocol, "scan", "000000000", new string('C', 32), IncludeNeighbors: true);
                await departed.SendAsync(JsonSerializer.SerializeToUtf8Bytes(query), endpoint);
            }
            await Task.Delay(200);
            Require(responder.IsRunning, "Un cliente que cerró el puerto detuvo el descubrimiento de los demás.");
            using var unusedPort = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var closed = (IPEndPoint)unusedPort.Client.LocalEndPoint!; unusedPort.Dispose();
            for (var i = 0; i < 3; i++)
                Require((await LocalDiscovery.FindAsync("333444555", CancellationToken.None, new[] { closed, endpoint }, TimeSpan.FromMilliseconds(200))) is not null,
                    "La respuesta ICMP de un puerto cerrado anuló la respuesta de un equipo válido.");
            Require(responder.IsRunning, "El servicio UDP dejó de recibir después de consultas repetidas.");
        }

        var attempts = 0;
        var cache = new LocalDiscoveryDirectory(_ => ++attempts == 1
            ? Task.FromException<IReadOnlyList<LocalDeviceEndpoint>>(new SocketException((int)SocketError.ConnectionReset))
            : Task.FromResult<IReadOnlyList<LocalDeviceEndpoint>>(new[] { neighbor }));
        try { await cache.GetAsync(CancellationToken.None); } catch (SocketException) { }
        Require((await cache.GetAsync(CancellationToken.None)).Count == 1 && attempts == 2, "Un error temporal quedó guardado como fallo del directorio.");

        var consent = 0; var sessions = 0; var directoryCalls = 0;
        await using var gateway = new RemoteHost(IPAddress.Loopback)
        {
            DisplayName = "PC que comparte Wi-Fi", EnableAudio = false,
            ClientCertificateAllowed = _ => true,
            ConsentRequested = _ => { consent++; return Task.FromResult(false); },
            LocalDirectoryProvider = (_, _) => { directoryCalls++; return Task.FromResult<IReadOnlyList<LocalDeviceEndpoint>>(new[] { neighbor, neighbor with { Code = "888999000", Address = IPAddress.Parse("8.8.8.8") } }); }
        };
        gateway.ControllerAuthorized += _ => sessions++;
        await gateway.StartAsync(0);
        var tcp = new IPEndPoint(IPAddress.Loopback, gateway.Port);
        var previousTrust = TrustedDeviceStore.GetFingerprint(code);
        using var silentUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var unavailableUdp = new[] { (IPEndPoint)silentUdp.Client.LocalEndPoint! };
        var found = await LocalDiscovery.FindAsync(code, CancellationToken.None, unavailableUdp, TimeSpan.FromMilliseconds(800), new[] { tcp });
        Require(found is not null && found.Name == "Equipo destino" && found.Address.Equals(neighbor.Address) && found.DiscoveredVia?.Equals(IPAddress.Loopback) == true,
            "La búsqueda por código dependía de UDP aunque la puerta de enlace respondiera por TCP.");
        var roster = await LocalDiscovery.ScanAsync(CancellationToken.None, unavailableUdp, TimeSpan.FromMilliseconds(800), directoryGateways: new[] { tcp });
        Require(roster.Any(d => d.Code == code) && roster.Any(d => d.Code == gateway.SessionCode && d.Fingerprint == gateway.Fingerprint && d.Port == gateway.Port) && roster.All(d => d.Address.ToString() != "8.8.8.8"),
            "El listado TCP perdió la PC de enlace, cambió su certificado/puerto o anunció una dirección pública.");
        Require(consent == 0 && sessions == 0 && !gateway.HasActiveSession && TrustedDeviceStore.GetFingerprint(code) == previousTrust,
            "Buscar por TCP abrió una sesión, pidió acceso o modificó la identidad guardada.");
        var beforeInvalid = directoryCalls;
        await InvalidRequestAsync(tcp, new("invalid", code));
        await InvalidRequestAsync(tcp, new(new string('D', 32), "bad-code"));
        Require(directoryCalls == beforeInvalid, "Una solicitud inválida pudo activar el directorio.");
        Console.WriteLine("OK DISCOVERY RESILIENCE: clientes que desaparecen e ICMP no detienen UDP; caché recuperable; código/listado por TCP con UDP sin respuesta; certificados, límites privados, sin sesión ni cambios de confianza; solicitudes inválidas rechazadas.");
    }

    private static async Task InvalidRequestAsync(IPEndPoint endpoint, NetworkDirectoryRequest request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var client = new TcpClient(); await client.ConnectAsync(endpoint.Address, endpoint.Port, deadline.Token);
        using var tls = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
        using var identity = ControllerIdentity.CreateCertificate();
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "directory validation", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, ClientCertificates = new X509CertificateCollection { identity } }, deadline.Token);
        await RemoteProtocol.WriteJsonAsync(tls, MessageType.NetworkDirectory, request, deadline.Token);
        Require(await RemoteProtocol.ReadAsync(tls, deadline.Token, 65_536) is null, "Respondió a una solicitud de directorio inválida.");
    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
