using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ReaRemote;

internal static class SharedNetworkDiscoverySmoke
{
    public static async Task RunAsync()
    {
        const string gatewayCode = "333444555";
        const string targetCode = "987654321";
        var fingerprint = new string('B', 64);
        var target = new LocalDeviceEndpoint(targetCode, IPAddress.Parse("10.42.0.20"), 49152, fingerprint, "PC destino", 4, true, 2);
        var scans = 0;
        await using var gateway = new LocalDiscoveryResponder(gatewayCode, 49152, new string('A', 64), new(IPAddress.Loopback, 0), neighbors: async ct =>
        {
            Interlocked.Increment(ref scans); await Task.Delay(20, ct);
            return new[] { target, target with { Code = "123123123", Address = IPAddress.Parse("8.8.8.8") }, target with { Code = "234234234", DiscoveredVia = IPAddress.Parse("192.168.137.1") } };
        });
        var gatewayEndpoint = new IPEndPoint(IPAddress.Loopback, gateway.DiscoveryPort);
        var destinations = new[] { gatewayEndpoint };
        var results = await LocalDiscovery.ScanAsync(CancellationToken.None, destinations, TimeSpan.FromMilliseconds(250));
        Require(results.Count == 2 && results[0].Code == gatewayCode, "El directorio reenviaba destinos públicos, anuncios de otro salto o desplazó la respuesta directa.");
        var found = results.Single(d => d.Code == targetCode);
        Require(found.Address.Equals(target.Address) && found.DiscoveredVia?.Equals(IPAddress.Loopback) == true && found.Fingerprint == fingerprint && found.Name == target.Name && found.PasswordEnabled && found.Sessions == 2 && found.Version == 4,
            "El destino de otra subred se confundió con la dirección, el puerto o la identidad de la PC que comparte la red.");
        Require((await LocalDiscovery.FindAsync(targetCode, CancellationToken.None, destinations, TimeSpan.FromMilliseconds(250)))?.Address.Equals(target.Address) == true && scans == 1,
            "No resolvió el código por la red compartida o repitió el barrido durante la caché.");

        // An older client must never mistake a forwarded identity for the gateway.
        using (var legacy = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            var nonce = new string('C', 32);
            var query = JsonSerializer.SerializeToUtf8Bytes(new DiscoveryMessage(LocalDiscovery.Protocol, "scan", "000000000", nonce), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            await legacy.SendAsync(query, gatewayEndpoint);
            using var deadline = new CancellationTokenSource(200);
            var own = await legacy.ReceiveAsync(deadline.Token);
            Require(LocalDiscovery.Read(own.Buffer)?.Code == gatewayCode, "La respuesta propia perdió compatibilidad con clientes anteriores.");
            try { await legacy.ReceiveAsync(deadline.Token); throw new InvalidOperationException("Envió vecinos a un cliente que no los pidió."); }
            catch (OperationCanceledException) { }
        }
        Require((await LocalDiscovery.ScanAsync(CancellationToken.None, destinations, TimeSpan.FromMilliseconds(150), includeNeighbors: false)).All(d => d.DiscoveredVia is null), "Un escaneo interno volvió a consultar otros directorios.");

        var validNonce = new string('D', 32);
        foreach (var forbidden in new[] { "8.8.8.8", "127.0.0.1", "169.254.10.1", "224.0.0.1", "::1", "0.0.0.0" })
            Require(LocalDiscovery.ReadEndpoint(LocalDiscovery.NeighborReply(target with { Address = IPAddress.Parse(forbidden) }, validNonce), IPAddress.Loopback, validNonce, true) is null, "Aceptó un destino no privado: " + forbidden);
        var validReply = LocalDiscovery.NeighborReply(target, validNonce);
        var bridgeReply = LocalDiscovery.ReadEndpoint(LocalDiscovery.NeighborReply(target, validNonce, 51234, new string('A', 64)), IPAddress.Loopback, validNonce, true);
        Require(bridgeReply?.Gateway is { Port: 51234 } route && route.Address.Equals(IPAddress.Loopback) && route.Fingerprint == new string('A', 64) && bridgeReply.Fingerprint == fingerprint,
            "El anuncio mezcló el puerto o el certificado del puente con los del destino.");
        Require(LocalDiscovery.ReadEndpoint(LocalDiscovery.NeighborReply(target, validNonce, 80, new string('A', 64)), IPAddress.Loopback, validNonce, true)?.Gateway is null,
            "Aceptó un puerto de puente no permitido.");
        Require(LocalDiscovery.ReadEndpoint(validReply, IPAddress.Loopback, validNonce, false) is null &&
            LocalDiscovery.ReadEndpoint(validReply, IPAddress.Loopback, new string('E', 32), true) is null &&
            LocalDiscovery.ReadEndpoint(validReply, IPAddress.Parse("198.51.100.20"), validNonce, true) is null &&
            LocalDiscovery.ReadEndpoint(LocalDiscovery.NeighborReply(target with { Port = 22 }, validNonce), IPAddress.Loopback, validNonce, true) is null,
            "Aceptó un vecino no solicitado, con nonce incorrecto, de origen externo o con puerto no permitido.");
        await using (var conflict = new LocalDiscoveryResponder("666777888", 49152, new string('F', 64), new(IPAddress.Loopback, 0),
            neighbors: _ => Task.FromResult<IReadOnlyList<LocalDeviceEndpoint>>(new[] { target with { Fingerprint = new string('F', 64) } })))
        {
            var blocked = false;
            try { await LocalDiscovery.FindAsync(targetCode, CancellationToken.None, destinations.Append(new(IPAddress.Loopback, conflict.DiscoveryPort)), TimeSpan.FromMilliseconds(250)); }
            catch (InvalidDataException) { blocked = true; }
            Require(blocked, "El directorio ocultó dos identidades que usan el mismo código.");
        }

        var now = 0L; var refreshes = 0;
        var ready = new TaskCompletionSource<IReadOnlyList<LocalDeviceEndpoint>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new LocalDiscoveryDirectory(_ => { refreshes++; return ready.Task; }, () => now);
        var first = cache.GetAsync(CancellationToken.None);
        Require(ReferenceEquals(first, cache.GetAsync(CancellationToken.None)) && refreshes == 1, "Varias consultas iniciaron escaneos simultáneos.");
        ready.SetResult(new[] { target }); await first;
        now = 9999; await cache.GetAsync(CancellationToken.None); Require(refreshes == 1, "No respetó la caché breve.");
        now = 10000; await cache.GetAsync(CancellationToken.None); Require(refreshes == 2, "No renovó el listado al expirar.");

        await VerifyDirectConnectionAsync(gatewayCode);
        Console.WriteLine("OK SHARED NETWORK: código y listado por vecino local; IP/TLS del destino; un salto y solo direcciones privadas; compatibilidad, caché concurrente y vencimiento; conflictos; conexión directa con consentimiento.");
    }

    private static async Task VerifyDirectConnectionAsync(string gatewayCode)
    {
        var address = SessionIdentity.GetLocalIpv4Addresses().Select(IPAddress.Parse).FirstOrDefault(LocalDiscovery.IsPrivateAddress);
        if (address is null) { Console.WriteLine("SHARED NETWORK: sin adaptador privado para la prueba de conexión; validación de directorio completa."); return; }
        var directory = Path.Combine(Path.GetTempPath(), "GallineroDesk-SharedNetwork-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await using var host = new RemoteHost { DisplayName = "Destino por red compartida", EnableAudio = false, ConsentRequested = _ => Task.FromResult(false) };
            await host.StartAsync(0);
            var advertised = new LocalDeviceEndpoint(host.SessionCode, address, host.Port, host.Fingerprint, host.DisplayName, 5);
            await using var gateway = new LocalDiscoveryResponder(gatewayCode, 49152, new string('A', 64), new(IPAddress.Loopback, 0),
                neighbors: _ => Task.FromResult<IReadOnlyList<LocalDeviceEndpoint>>(new[] { advertised }));
            var found = await LocalDiscovery.FindAsync(host.SessionCode, CancellationToken.None, new[] { new IPEndPoint(IPAddress.Loopback, gateway.DiscoveryPort) }, TimeSpan.FromMilliseconds(250));
            Require(found?.Address.Equals(address) == true && found.DiscoveredVia is not null, "No obtuvo la dirección directa del destino desde el directorio.");
            var probe = await NetworkReadiness.ProbeAsync(found!, CancellationToken.None);
            Require(probe.Code == host.SessionCode && !host.HasActiveSession, "La comprobación de un vecino abrió una sesión.");
            await using var viewer = new RemoteViewer { HostTrust = new(Path.Combine(directory, "trust.json")) };
            var rejected = await viewer.ConnectDiscoveredAsync(found!, host.SessionCode, null, CancellationToken.None);
            Require(!rejected.Accepted && !viewer.IsConnected, "El anuncio del vecino sustituyó la autorización del destino.");
            for (var i = 0; i < 100 && host.IsBusy; i++) await Task.Delay(20);
            host.ConsentRequested = _ => Task.FromResult(true);
            var frame = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            viewer.FrameReceived += bytes => frame.TrySetResult(bytes);
            var accepted = await viewer.ConnectDiscoveredAsync(found!, host.SessionCode, null, CancellationToken.None);
            Require(accepted.Accepted && viewer.IsConnected && (await frame.Task.WaitAsync(TimeSpan.FromSeconds(8))).Length > 100, "No estableció la sesión directa con imagen después del descubrimiento compartido.");
            await viewer.DisconnectAsync();
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
