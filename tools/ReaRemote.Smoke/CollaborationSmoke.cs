using System.Net;
using System.Security.Cryptography;
using System.Text;
using ReaRemote;

internal static class CollaborationSmoke
{
    public static async Task RunAsync()
    {
        var (passwordOnly, _) = UnattendedAccessStore.CreateConfiguration("prueba-password-segura", false);
        Require(UnattendedAccessStore.VerifyConfiguration(passwordOnly, "prueba-password-segura", null), "La contraseña real cifrada no permite acceso sin TOTP cuando está deshabilitado.");
        Require(!UnattendedAccessStore.VerifyConfiguration(passwordOnly, "contraseña-incorrecta", null), "Aceptó una contraseña incorrecta.");
        Require(!UnattendedAccessStore.VerifyConfiguration(passwordOnly with { RequireTotp = true }, "prueba-password-segura", null), "Una configuración con 2FA aceptó una contraseña sin código.");
        Require(UnattendedAccessStore.VerifyConfiguration(UnattendedAccessStore.PasswordOnly(passwordOnly with { RequireTotp = true }), "prueba-password-segura", null), "La migración a contraseña sola sigue pidiendo 2FA.");
        Require(System.Text.Json.JsonSerializer.Deserialize<UnattendedConfiguration>("{\"Enabled\":true}")!.RequireTotp, "La migración quitó 2FA de una configuración antigua.");
        var root = Path.Combine(Path.GetTempPath(), "GallineroDesk-Collaboration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var incoming = Path.Combine(root, "host"); var downloads = Path.Combine(root, "viewer");
        Directory.CreateDirectory(incoming); Directory.CreateDirectory(downloads);
        var consentCalls = 0; var filePrompts = 0;
        var (pakeConfiguration, _) = UnattendedAccessStore.CreateConfiguration("colaboracion-password-de-prueba", false);
        var registration = PasswordAuthentication.Create(pakeConfiguration, PersistentDeviceIdentity.Code);
        try
        {
            await using var host = new RemoteHost(IPAddress.Loopback)
            {
                EnableAudio = false, DisplayName = "Andrés",
                ClientCertificateAllowed = fingerprint => fingerprint == ControllerIdentity.Fingerprint,
                DefaultPermissions = new(ViewScreen: true, ControlInput: false, Audio: false, Clipboard: false, Files: true, Chat: true),
                ConsentRequested = _ => { Interlocked.Increment(ref consentCalls); return Task.FromResult(false); },
                UnattendedValidator = (password, _) => password == "colaboracion-password-de-prueba",
                PasswordRegistrationProvider = () => registration,
                FileOffered = offer => { Interlocked.Increment(ref filePrompts); return Task.FromResult(RemoteFiles.Receive(offer, incoming)); }
            };
            await host.StartAsync(0);
            var endpoint = new LocalDeviceEndpoint(host.SessionCode, IPAddress.Loopback, host.Port, host.Fingerprint);
            var credentials = new ConnectionCredentials(UnattendedPassword: "colaboracion-password-de-prueba");
            await using var jesus = new RemoteViewer { DisplayName = "Jesús", FileOffered = offer => Task.FromResult(RemoteFiles.Receive(offer, downloads)) };
            await using var marcos = new RemoteViewer { DisplayName = "Marcos", FileOffered = offer => Task.FromResult(RemoteFiles.Receive(offer, downloads)) };
            Require((await jesus.ConnectDiscoveredAsync(endpoint, host.SessionCode, credentials, CancellationToken.None)).Accepted, "La contraseña no autorizó al primer participante.");
            Require((await marcos.ConnectDiscoveredAsync(endpoint, host.SessionCode, credentials, CancellationToken.None)).Accepted, "La contraseña no autorizó al segundo participante.");
            await UntilAsync(() => host.Participants.Count == 2, "No mantiene dos sesiones simultáneas.");
            Require(consentCalls == 0, "Pidió aceptación a pesar de conocer la contraseña configurada.");
            Require(!host.TryPauseForUpdate(), "Permite actualizar mientras hay participantes.");
            var message = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            marcos.ChatReceived += chat => { if (chat.Text == "Prueba de chat en grupo") message.TrySetResult(chat); };
            await jesus.SendChatAsync("Prueba de chat en grupo");
            Require((await message.Task.WaitAsync(TimeSpan.FromSeconds(5))).Sender == "Jesús", "No reenvió el chat con el nombre autenticado.");
            var cursor = new TaskCompletionSource<CursorPresenceMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            marcos.CursorMoved += presence => cursor.TrySetResult(presence);
            await jesus.SendPointerAsync(new(.25, .4, PointerAction.Move));
            Require((await cursor.Task.WaitAsync(TimeSpan.FromSeconds(5))).Name == "Jesús", "No llegó el puntero identificado al otro observador.");
            Require(!jesus.GrantedPermissions.ControlInput, "El observador recibió permiso de controlar.");
            var listing = await jesus.ListDirectoryAsync(incoming);
            Require(listing.Error is null && Path.GetFullPath(listing.Path) == Path.GetFullPath(incoming), "No pudo explorar la carpeta remota.");
            var source = Path.Combine(root, "ejemplo.txt"); await File.WriteAllTextAsync(source, "Transferencia automática verificada.", Encoding.UTF8);
            await jesus.UploadAsync(source, incoming);
            var received = Path.Combine(incoming, "ejemplo.txt");
            await UntilAsync(() => File.Exists(received), "No recibió el archivo sin un cuadro de aceptación.");
            Require(File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(received)), "Cambió el contenido recibido.");
            await Task.WhenAll(jesus.UploadAsync(source, incoming), marcos.UploadAsync(source, incoming));
            Require(Directory.GetFiles(incoming, "ejemplo*.txt").Length == 3, "Las transferencias simultáneas sobrescribieron un archivo existente.");
            var sourceFolder = Path.Combine(root, "carpeta"); Directory.CreateDirectory(sourceFolder);
            await File.WriteAllTextAsync(Path.Combine(sourceFolder, "contenido.txt"), "Contenido de carpeta");
            await jesus.UploadAsync(sourceFolder, incoming);
            await UntilAsync(() => File.Exists(Path.Combine(incoming, "carpeta", "contenido.txt")), "No extrajo la carpeta automáticamente.");
            await marcos.RequestDownloadAsync(received);
            await UntilAsync(() => File.Exists(Path.Combine(downloads, "ejemplo.txt")), "No pudo descargar el archivo remoto sin intervención del anfitrión.");
            Require(filePrompts == 4, "No llegaron las ofertas de transferencia al receptor autorizado.");
            var large = Path.Combine(root, "cancelar.bin");
            await using (var largeStream = File.Create(large)) largeStream.SetLength(64 * 1024 * 1024);
            var cancelled = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
            jesus.TransferProgressChanged += progress => { if (progress.Name == "cancelar.bin" && progress.Completed > 0 && progress.Active) cancelled.TrySetResult(progress.Id); };
            var sendLarge = jesus.UploadAsync(large, incoming);
            var cancelId = await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)); await jesus.CancelTransferAsync(cancelId);
            var wasCancelled = false;
            try { await sendLarge.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception error) when (error is OperationCanceledException or IOException) { wasCancelled = true; }
            Require(wasCancelled && jesus.IsConnected && !File.Exists(Path.Combine(incoming, "cancelar.bin")), "Cancelar un archivo no detuvo la tarea o interrumpió la sesión.");
            await jesus.DisconnectAsync();
            await UntilAsync(() => host.Participants.Count == 1, "Desconectar un participante afectó a las otras sesiones.");
            Require(marcos.IsConnected, "La segunda sesión se desconectó junto con la primera.");
            await using (var denied = new RemoteViewer())
            {
                var rejected = false;
                try { var response = await denied.ConnectDiscoveredAsync(endpoint, host.SessionCode, new(UnattendedPassword: "incorrecta"), CancellationToken.None); rejected = !response.Accepted; }
                catch (Exception error) when (error is System.Security.Authentication.AuthenticationException or IOException) { rejected = true; }
                Require(rejected && !denied.IsConnected && consentCalls == 0, "Una contraseña incorrecta concedió acceso o solicitó consentimiento alternativo.");
            }
            host.ClientCertificateAllowed = _ => false;
            await using (var notPaired = new RemoteViewer())
            {
                var rejected = false;
                try { var result = await notPaired.ConnectDiscoveredAsync(endpoint, host.SessionCode, credentials, CancellationToken.None); rejected = !result.Accepted; }
                catch (Exception error) when (error is System.Security.Authentication.AuthenticationException or IOException) { rejected = true; }
                Require(rejected && !notPaired.IsConnected, "La lista permitida no rechazó una identidad no autorizada.");
            }
            host.ClientCertificateAllowed = fingerprint => fingerprint == ControllerIdentity.Fingerprint;
            await marcos.DisconnectAsync();
            await UntilAsync(() => !host.IsBusy, "No liberó todas las conexiones.");
            Require(host.TryPauseForUpdate(), "No reservó el anfitrión después de desconectar a todos.");
            await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await using (var policyHost = new RemoteHost(IPAddress.Loopback)
            {
                EnableAudio = false, ClientCertificateAllowed = _ => true,
                DefaultPermissions = new(true, false, false, false, false, true),
                ConsentDecisionRequested = _ => Task.FromResult(new ConnectionConsentDecision(true, SessionPermissions.All))
            })
            {
                await policyHost.StartAsync(0); await using var restricted = new RemoteViewer();
                var policyResponse = await restricted.ConnectDiscoveredAsync(new(policyHost.SessionCode, IPAddress.Loopback, policyHost.Port, policyHost.Fingerprint), policyHost.SessionCode, new(RequestedPermissions: new(true, true, true, true, true, false, true)), CancellationToken.None);
                Require(policyResponse.Accepted && restricted.GrantedPermissions.ViewScreen && !restricted.GrantedPermissions.ControlInput && !restricted.GrantedPermissions.Files && !restricted.GrantedPermissions.Chat, "La nueva vista de consentimiento pudo superar los permisos solicitados o los límites del anfitrión.");
                await restricted.DisconnectAsync();
            }
            var packet = WakeOnLan.CreatePacket("12:34:56:78:9A:BC");
            Require(packet.Length == 102 && packet.Take(6).All(b => b == 255) && packet.Skip(6).Take(6).SequenceEqual(Convert.FromHexString("123456789ABC")), "El paquete Wake-on-LAN no es válido.");
            var throttle = new AuthenticationThrottle();
            for (var i = 0; i < 5; i++) throttle.Record("192.168.10.12:" + (5000 + i), false);
            Require(!throttle.CanAttempt("192.168.10.12:6000") && throttle.CanAttempt("192.168.10.13:6000"), "El límite de intentos puede evitarse cambiando de puerto.");
            var applied = new List<KeyCommand>(); var input = new SharedInputState(applied.Add);
            input.Apply("Jesús", new(17, true)); input.Apply("Marcos", new(17, true)); input.Apply("Jesús", new(17, false));
            Require(applied.Count == 1 && applied[0].IsDown, "Un usuario liberó una tecla que el otro aún mantiene.");
            input.Release("Marcos"); Require(applied.Count == 2 && !applied[1].IsDown, "Quedó una tecla pulsada tras desconectar.");
            applied.Clear(); input.Apply("Jesús", new(39, true)); input.Apply("Jesús", new(39, true)); input.Apply("Jesús", new(39, false));
            Require(applied.Count == 3 && applied[0].IsDown && applied[1].IsDown && !applied[2].IsDown, "Mantener una tecla pulsada no repitió la entrada remota.");
            Console.WriteLine("OK COLLABORATION: dos participantes TLS, contraseña sin aceptación, permisos independientes, chat compartido, punteros identificados, explorador remoto, archivo/carpeta y descarga sin confirmación, desconexión aislada, actualización reservada, límite de contraseñas y paquete Wake-on-LAN.");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    private static async Task UntilAsync(Func<bool> condition, string message)
    { for (var i = 0; i < 250; i++) { if (condition()) return; await Task.Delay(20); } throw new InvalidOperationException(message); }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
