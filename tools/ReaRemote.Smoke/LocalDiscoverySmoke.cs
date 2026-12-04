using System.Net;
using System.Net.Sockets;
using ReaRemote;

internal static class LocalDiscoverySmoke
{
    public static async Task RunAsync()
    {
        await using var host = new RemoteHost(IPAddress.Loopback) { EnableAudio = false, ConsentRequested = _ => Task.FromResult(false) };
        await host.StartAsync(0);
        await using var responder = new LocalDiscoveryResponder(host.SessionCode, host.Port, host.Fingerprint, new IPEndPoint(IPAddress.Loopback, 0), () => "PC de Andrés", () => true, () => 2);
        var target = new[] { new IPEndPoint(IPAddress.Loopback, responder.DiscoveryPort) };
        var found = await LocalDiscovery.FindAsync(host.SessionCode, CancellationToken.None, target);
        Require(found is not null && found.Port == host.Port && found.Fingerprint == host.Fingerprint, "No encontró el equipo por código sin IP manual.");
        var otherCode = host.SessionCode == "999999999" ? "888888888" : "999999999";
        await using var second = new LocalDiscoveryResponder(otherCode, host.Port, new string('C', 64), new IPEndPoint(IPAddress.Loopback, 0), () => "PC de Marcos");
        var targets = target.Append(new IPEndPoint(IPAddress.Loopback, second.DiscoveryPort)).ToArray();
        var scan = await LocalDiscovery.ScanAsync(CancellationToken.None, targets, TimeSpan.FromMilliseconds(250));
        Require(scan.Count == 2 && scan.Any(d => d.Code == host.SessionCode && d.Name == "PC de Andrés" && d.PasswordEnabled && d.Sessions == 2 && d.Version == 6) && scan.Any(d => d.Code == otherCode && d.Name == "PC de Marcos"), "No descubrió equipos desconocidos con nombre, estado y capacidad de autenticación.");
        await using (var duplicate = new LocalDiscoveryResponder(otherCode, host.Port, new string('D', 64), new IPEndPoint(IPAddress.Loopback, 0)))
        {
            var duplicates = await LocalDiscovery.ScanAsync(CancellationToken.None, targets.Append(new IPEndPoint(IPAddress.Loopback, duplicate.DiscoveryPort)), TimeSpan.FromMilliseconds(250));
            Require(duplicates.Where(d => d.Code == otherCode).Select(d => d.Fingerprint).Distinct().Count() == 2, "Ocultó dos identidades que anuncian el mismo código.");
            var blocked = false;
            try { await LocalDiscovery.FindAsync(otherCode, CancellationToken.None, targets.Append(new IPEndPoint(IPAddress.Loopback, duplicate.DiscoveryPort))); }
            catch (InvalidDataException) { blocked = true; }
            Require(blocked, "Conectar por código eligió arbitrariamente entre dos identidades distintas.");
        }
        Require(LocalDiscovery.CleanName("PC\n\u202eMarcos").Equals("PCMarcos"), "No saneó el nombre recibido por UDP.");
        Require(await LocalDiscovery.FindAsync(otherCode, CancellationToken.None, target, TimeSpan.FromMilliseconds(120)) is null, "Respondió por un código que no es suyo.");
        Require(LocalDiscovery.Read(new byte[1025]) is null && LocalDiscovery.Read("not json"u8.ToArray()) is null, "Aceptó un anuncio inválido.");

        await using var viewer = new RemoteViewer();
        var knownBefore = TrustedDeviceStore.GetFingerprint(host.SessionCode);
        try
        {
            var staleAnnouncement = await viewer.ConnectDiscoveredAsync(found! with { Fingerprint = new string('0', 64) }, host.SessionCode, null, CancellationToken.None);
            Require(knownBefore == host.Fingerprint && !staleAnnouncement.Accepted, "Aceptó una identidad desconocida sin comprobar el anuncio, o conectó sin consentimiento.");
        }
        catch (Exception exception) when (exception is System.Security.Authentication.AuthenticationException or IOException) { }
        Require(TrustedDeviceStore.GetFingerprint(host.SessionCode) == knownBefore, "Guardó una identidad no verificada.");
        await WaitIdleAsync(host);
        var rejected = await viewer.ConnectDiscoveredAsync(found!, host.SessionCode, null, CancellationToken.None);
        Require(!rejected.Accepted && !viewer.IsConnected, "Conectó sin consentimiento.");
        Require(TrustedDeviceStore.GetFingerprint(host.SessionCode) == knownBefore, "Guardó confianza antes de la autorización.");
        await WaitIdleAsync(host);

        host.ConsentRequested = _ => Task.FromResult(true);
        var frame = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        viewer.FrameReceived += value => frame.TrySetResult(value);
        var accepted = await viewer.ConnectDiscoveredAsync(found!, host.SessionCode, null, CancellationToken.None);
        Require(accepted.Accepted && viewer.IsConnected, "No conectó después de autorizar.");
        var jpeg = await frame.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Require(jpeg.Length > 100 && jpeg[0] == 0xFF && jpeg[1] == 0xD8, "No llegó la pantalla por la conexión descubierta.");
        Require(host.IsBusy && !host.TryPauseForUpdate(), "Una actualización puede interrumpir la sesión activa.");
        await viewer.DisconnectAsync();
        await WaitIdleAsync(host);
        Require(host.TryPauseForUpdate(), "No pudo reservar un anfitrión libre para actualizar.");
        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Require(!host.IsRunning, "El anfitrión no cerró sus sockets.");

        using var fake = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var fakeTarget = new[] { (IPEndPoint)fake.Client.LocalEndPoint! };
        var fakeReply = Task.Run(async () =>
        {
            var query = await fake.ReceiveAsync();
            await fake.SendAsync(LocalDiscovery.Reply(otherCode, new string('A', 32), 49152, new string('B', 64)), query.RemoteEndPoint);
        });
        Require(await LocalDiscovery.FindAsync(otherCode, CancellationToken.None, fakeTarget, TimeSpan.FromMilliseconds(200)) is null, "Aceptó una respuesta con otro nonce.");
        await fakeReply;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try { await LocalDiscovery.FindAsync(otherCode, cancellation.Token, fakeTarget); throw new InvalidOperationException("Ignoró la cancelación."); }
        catch (OperationCanceledException) { }
        try { await LocalDiscovery.ScanAsync(cancellation.Token, fakeTarget); throw new InvalidOperationException("La búsqueda general ignoró la cancelación."); }
        catch (OperationCanceledException) { }
        var stoppedTarget = new IPEndPoint(IPAddress.Loopback, second.DiscoveryPort);
        await second.DisposeAsync();
        Require((await LocalDiscovery.ScanAsync(CancellationToken.None, new[] { stoppedTarget }, TimeSpan.FromMilliseconds(100))).Count == 0, "Inventó disponibilidad de un equipo que dejó de responder.");
        await SharedNetworkDiscoverySmoke.RunAsync();
        await DiscoveryResilienceSmoke.RunAsync();
        Console.WriteLine("OK LOCAL CODE: descubrimiento UDP de varios equipos sin código; red compartida de un salto; nombre, contraseña y sesiones; códigos duplicados visibles; código/nonce, saneamiento, TLS y permisos; pantalla JPEG; actualización, cancelación y desconexión.");
    }

    private static async Task WaitIdleAsync(RemoteHost host)
    {
        for (var attempt = 0; attempt < 100 && host.IsBusy; attempt++) await Task.Delay(20);
        Require(!host.IsBusy, "La sesión no terminó dentro del tiempo esperado.");
    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
