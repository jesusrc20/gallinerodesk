using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using ReaRemote;

internal static class LocalBridgeSmoke
{
    public static async Task RunAsync()
    {
        var local = SessionIdentity.GetLocalIpv4Addresses().Select(IPAddress.Parse).FirstOrDefault(LocalDiscovery.IsPrivateAddress);
        if (local is null) throw new InvalidOperationException("Se necesita un adaptador IPv4 privado para probar el puente local.");
        var nonLocal = new[] { "10.254.251.251", "172.30.254.254", "192.168.254.254" }.Select(IPAddress.Parse).First(a => !LocalDiscovery.IsLocalAddress(a));
        var folder = Path.Combine(Path.GetTempPath(), "GallineroDesk-Bridge-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try
        {
            const string password = "clave-exclusiva-prueba-puente";
            var (configuration, _) = UnattendedAccessStore.CreateConfiguration(password, false);
            var registration = PasswordAuthentication.Create(configuration, PersistentDeviceIdentity.Code);
            var targetConsent = 0; var gatewayConsent = 0; var gatewaySessions = 0; var resolves = 0;
            var saved = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var receivedChat = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var target = new RemoteHost
            {
                DisplayName = "Destino privado", EnableAudio = false,
                ClientCertificateAllowed = fp => SessionIdentity.NormalizeFingerprint(fp ?? "") == ControllerIdentity.Fingerprint,
                PasswordRegistrationProvider = () => registration, PermissionsForController = _ => SessionPermissions.All,
                ConsentRequested = _ => { targetConsent++; return Task.FromResult(false); },
                FileOffered = _ => Task.FromResult(new FileReceiveChoice(true, Path.Combine(folder, "received.bin"), "Prueba"))
            };
            target.FileSaved += path => saved.TrySetResult(path);
            target.ChatReceived += chat => { if (chat.Text == "chat-a-traves-del-puente") receivedChat.TrySetResult(); };
            await target.StartAsync(0);
            var actual = new LocalDeviceEndpoint(target.SessionCode, local, target.Port, target.Fingerprint, target.DisplayName, 7, true);
            var recoveries = 0;
            await using (var partial = new LocalDiscoveryResponder("333444555", 49152, new string('A', 64), new(IPAddress.Loopback, 0),
                neighbors: _ => Task.FromResult<IReadOnlyList<LocalDeviceEndpoint>>([]),
                directLookup: (code, _) => { recoveries++; return Task.FromResult<LocalDeviceEndpoint?>(code == actual.Code ? actual : null); }))
            {
                var recovered = await partial.ResolveBridgeTargetAsync(IPAddress.Loopback, actual.Code, actual.Fingerprint, CancellationToken.None);
                Require(recovered?.Port == actual.Port && recoveries == 1, "Una lista inicial incompleta impidió resolver el destino activo por código.");
                var discovered = await LocalDiscovery.FindAsync(actual.Code, CancellationToken.None, new[] { new IPEndPoint(IPAddress.Loopback, partial.DiscoveryPort) }, TimeSpan.FromMilliseconds(250));
                Require(discovered?.Address.Equals(actual.Address) == true, "El equipo no apareció por código al faltar en la caché inicial.");
            }
            await using var gateway = new RemoteHost(IPAddress.Loopback)
            {
                EnableAudio = false, ClientCertificateAllowed = _ => true,
                ConsentRequested = _ => { gatewayConsent++; return Task.FromResult(false); },
                LocalBridgeResolver = (_, code, fp, _) => { resolves++; return Task.FromResult<LocalDeviceEndpoint?>(code == actual.Code && fp == actual.Fingerprint ? actual : null); }
            };
            gateway.ControllerAuthorized += _ => gatewaySessions++;
            await gateway.StartAsync(0);
            var route = new LocalGatewayEndpoint(IPAddress.Loopback, gateway.Port, gateway.Fingerprint);
            var routed = actual with { Address = nonLocal, DiscoveredVia = route.Address, Gateway = route };
            var knownBefore = TrustedDeviceStore.GetFingerprint(actual.Code);
            var probe = await NetworkReadiness.ProbeAsync(routed, CancellationToken.None);
            Require(probe.Code == actual.Code && probe.Name == target.DisplayName && gatewayConsent == 0 && gatewaySessions == 0 && !target.HasActiveSession && TrustedDeviceStore.GetFingerprint(actual.Code) == knownBefore,
                "El diagnóstico por puente cambió la confianza, autorizó una sesión o no verificó el destino.");
            var goneBridge = new TcpListener(IPAddress.Loopback, 0); goneBridge.Start();
            var goneBridgePort = ((IPEndPoint)goneBridge.LocalEndpoint).Port; goneBridge.Stop();
            var alternativeProbe = await NetworkReadiness.ProbeAsync(routed with { Gateway = route with { Port = goneBridgePort }, AlternateGateways = new[] { route } }, CancellationToken.None);
            Require(alternativeProbe.Code == actual.Code, "Una PC de enlace apagada impidió usar otra ruta local disponible.");
            using (var direct = await LocalBridge.OpenAsync(actual with { Gateway = route }, CancellationToken.None))
                Require(!direct.Bridged, "Usó el puente aunque el destino respondía directamente.");
            {
                var closed = new TcpListener(local, 0); closed.Start();
                var tcpPort = ((IPEndPoint)closed.LocalEndpoint).Port; closed.Stop();
                using var fallback = await LocalBridge.OpenAsync(actual with { Port = tcpPort, Gateway = route }, CancellationToken.None);
                Require(fallback.Bridged, "No usó la ruta alternativa cuando falló el acceso directo.");
            }
            await WaitIdleAsync(target, gateway);

            await using var first = new RemoteViewer { HostTrust = new(Path.Combine(folder, "first-trust.json")), DisplayName = "Visor uno" };
            await using var second = new RemoteViewer { HostTrust = new(Path.Combine(folder, "second-trust.json")), DisplayName = "Visor dos" };
            var denied = await first.ConnectDiscoveredAsync(routed, actual.Code, null, CancellationToken.None);
            Require(!denied.Accepted && !first.IsConnected, "El puente sustituyó el consentimiento del destino.");
            await WaitIdleAsync(target, gateway);
            var wrongPassword = false;
            try { await first.ConnectDiscoveredAsync(routed, actual.Code, new(UnattendedPassword: "incorrecta"), CancellationToken.None); }
            catch (AuthenticationException) { wrongPassword = true; }
            Require(wrongPassword && first.HostTrust.GetFingerprint(actual.Code) is null, "El puente aceptó una contraseña incorrecta o guardó una identidad sin autorización.");
            await WaitIdleAsync(target, gateway);
            var frame1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var frame2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            first.FrameReceived += bytes => { if (bytes.Length > 100) frame1.TrySetResult(); };
            second.FrameReceived += bytes => { if (bytes.Length > 100) frame2.TrySetResult(); };
            var accepted1 = await first.ConnectDiscoveredAsync(routed, actual.Code, new(UnattendedPassword: password), CancellationToken.None);
            var accepted2 = await second.ConnectDiscoveredAsync(routed, actual.Code, new(UnattendedPassword: password), CancellationToken.None);
            await Task.WhenAll(frame1.Task, frame2.Task).WaitAsync(TimeSpan.FromSeconds(10));
            Require(accepted1.Accepted && accepted2.Accepted && first.UsingLocalBridge && second.UsingLocalBridge && gateway.BridgeConnections == 2 && !gateway.HasActiveSession && gatewayConsent == 0 && gatewaySessions == 0,
                "No mantuvo dos sesiones con TLS/contraseña del destino sin autorizar acceso a la PC intermedia.");
            Require(!gateway.TryPauseForUpdate(), "Permitió actualizar el puente mientras transportaba sesiones.");
            await first.SendChatAsync("chat-a-traves-del-puente"); await receivedChat.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var source = Path.Combine(folder, "source.bin"); await File.WriteAllBytesAsync(source, RandomNumberGenerator.GetBytes(2 * 1024 * 1024));
            await first.SendFileAsync(source); var destination = await saved.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var originalHash = SHA256.HashData(await File.ReadAllBytesAsync(source));
            var receivedHash = SHA256.HashData(await File.ReadAllBytesAsync(destination));
            Require(originalHash.SequenceEqual(receivedHash), "El archivo cambió al atravesar el puente.");
            await first.DisconnectAsync();
            Require(second.IsConnected, "Cerrar una sesión desconectó al otro participante.");
            await second.DisconnectAsync(); await WaitIdleAsync(target, gateway);

            var blocked = false;
            try { await NetworkReadiness.ProbeAsync(routed with { Gateway = route with { Fingerprint = new string('F', 64) } }, CancellationToken.None); }
            catch (Exception error) when (error is AuthenticationException or IOException) { blocked = true; }
            Require(blocked, "No comprobó el certificado del puente anunciado.");
            blocked = false;
            try { await NetworkReadiness.ProbeAsync(routed with { Fingerprint = new string('F', 64) }, CancellationToken.None); }
            catch (IOException) { blocked = true; }
            Require(blocked, "Permitió seleccionar una identidad de destino que el puente no había descubierto.");
            // A bridge that points at another TLS server must not be able to
            // substitute that server for the authenticated destination.
            using (var key = ECDsa.Create())
            using (var certificate = new CertificateRequest("CN=Destino distinto", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1)))
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                var rogue = new TcpListener(local, 0); rogue.Start();
                var roguePort = ((IPEndPoint)rogue.LocalEndpoint).Port;
                var rogueTask = Task.Run(async () =>
                {
                    try
                    {
                        using var tcp = await rogue.AcceptTcpClientAsync(timeout.Token);
                        using var tls = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
                        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, timeout.Token);
                    }
                    catch (Exception error) when (error is AuthenticationException or IOException or OperationCanceledException) { }
                });
                gateway.LocalBridgeResolver = (_, _, _, _) => Task.FromResult<LocalDeviceEndpoint?>(actual with { Port = roguePort });
                blocked = false;
                try { await NetworkReadiness.ProbeAsync(routed, timeout.Token); }
                catch (Exception error) when (error is AuthenticationException or IOException) { blocked = true; }
                finally { rogue.Stop(); }
                await rogueTask;
                Require(blocked, "El puente pudo sustituir la identidad TLS del destino.");
            }
            gateway.LocalBridgeResolver = (_, _, _, _) => Task.FromResult<LocalDeviceEndpoint?>(actual with { Address = IPAddress.Parse("8.8.8.8") });
            blocked = false;
            try { using var external = await LocalBridge.OpenAsync(routed, CancellationToken.None); }
            catch (IOException) { blocked = true; }
            Require(blocked && !LocalBridge.CanUse(route with { Address = IPAddress.Parse("8.8.8.8") }), "El puente permitió tráfico hacia una dirección pública.");
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            try { using var pending = await LocalBridge.OpenAsync(routed, cancelled.Token); throw new InvalidOperationException("Ignoró la cancelación del puente."); }
            catch (OperationCanceledException) { }
            await WaitIdleAsync(target, gateway);
            Require(gateway.TryPauseForUpdate(), "El puente no liberó los sockets al cerrar las sesiones.");
            Console.WriteLine("OK LOCAL BRIDGE: directo preferido y alternativa automática; diagnóstico TLS; OPAQUE extremo a extremo; contraseña/consentimiento; dos visores con imagen; chat y archivo de 2 MB íntegro; desconexión independiente; certificados de puente y destino; destinos públicos rechazados; cancelación y actualizaciones sin cortar sesiones.");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static async Task WaitIdleAsync(params RemoteHost[] hosts)
    {
        for (var i = 0; i < 100 && hosts.Any(h => h.IsBusy); i++) await Task.Delay(30);
        Require(hosts.All(h => !h.IsBusy), "El puente conservó una conexión que ya había terminado.");
    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
