using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using ReaRemote;
internal static class NetworkWorkspaceSmoke
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "GallineroDesk-Workspace-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            const string password = "contraseña-workspace-segura";
            var (configuration, _) = UnattendedAccessStore.CreateConfiguration(password, false);
            var registration = PasswordAuthentication.Create(configuration, PersistentDeviceIdentity.Code);
            var policies = new ControllerPermissionStore(Path.Combine(directory, "policies.json"));
            policies.Remember(new(ControllerIdentity.Fingerprint, "Marcos", "123456789"));
            var custom = new SessionPermissions(false, false, false, false, true, true);
            policies.SetPermissions(ControllerIdentity.Fingerprint, custom);
            var probes = 0; var sessions = 0; var consent = 0;
            await using var host = new RemoteHost(IPAddress.Loopback)
            {
                DisplayName = "Andrés", EnableAudio = false, ClientCertificateAllowed = _ => true,
                PasswordRegistrationProvider = () => registration, PermissionsForController = policies.GetPermissions,
                DefaultPermissions = new(false, false, false, false, false, true),
                ConsentRequested = _ => { consent++; return Task.FromResult(false); }
            };
            host.NetworkProbeReceived += _ => probes++;
            host.ControllerAuthorized += _ => sessions++;
            await host.StartAsync(0);
            var endpoint = new LocalDeviceEndpoint(host.SessionCode, IPAddress.Loopback, host.Port, host.Fingerprint, "Andrés", 4);
            var probe = await NetworkReadiness.ProbeAsync(endpoint, CancellationToken.None);
            Require(probe.Code == host.SessionCode && probe.Name == "Andrés" && probes == 1 && sessions == 0 && consent == 0 && !host.HasActiveSession, "El diagnóstico abrió sesión, autorizó acceso o devolvió un equipo incorrecto.");
            var blocked = false;
            try { await NetworkReadiness.ProbeAsync(endpoint with { Fingerprint = new string('F', 64) }, CancellationToken.None); }
            catch (Exception error) when (error is AuthenticationException or IOException) { blocked = true; }
            Require(blocked && probes == 1, "La comprobación no validó el certificado anunciado.");
            await using (var viewer = new RemoteViewer { HostTrust = new(Path.Combine(directory, "trust.json")) })
            {
                var response = await viewer.ConnectDiscoveredAsync(endpoint, host.SessionCode, new(UnattendedPassword: password), CancellationToken.None);
                Require(response.Accepted && response.GrantedPermissions == custom && consent == 0, "No aplicó los permisos personalizados a la identidad real del controlador.");
                await viewer.DisconnectAsync();
            }
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            using (var tcp = new TcpClient())
            using (var otherIdentity = PersistentDeviceIdentity.CreateCertificate())
            {
                await tcp.ConnectAsync(IPAddress.Loopback, host.Port, deadline.Token);
                using var tls = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "policy spoof test", ClientCertificates = new X509CertificateCollection { otherIdentity }, EnabledSslProtocols = SslProtocols.Tls12, AllowTlsResume = false }, deadline.Token);
                await PasswordAuthentication.ClientAsync(tls, host.SessionCode, password, deadline.Token);
                await RemoteProtocol.WriteJsonAsync(tls, MessageType.Hello, new HelloRequest(host.SessionCode, "Marcos", ControllerCode: "123456789"), deadline.Token);
                var message = await RemoteProtocol.ReadAsync(tls, deadline.Token) ?? throw new IOException("No llegó la autorización.");
                var response = RemoteProtocol.ReadJson<HelloResponse>(message);
                Require(response.Accepted && response.GrantedPermissions?.Files == false && response.GrantedPermissions.Chat, "Otro certificado heredó permisos al imitar un nombre y un código conocidos.");
            }
            Require(policies.GetPermissions(new string('B', 64)) is null, "Asignó el perfil de otro equipo a una identidad desconocida.");
            var cachePath = Path.Combine(directory, "wake.json"); var cache = new WakeTargetStore(cachePath);
            cache.Remember(endpoint with { MacAddress = "001122334455" });
            Require(new WakeTargetStore(cachePath).FindMac(host.SessionCode) == "001122334455", "No recordó automáticamente el dato de encendido entre ejecuciones.");
            cache.Remember(endpoint with { MacAddress = "002233445566", Fingerprint = new string('D', 64) });
            Require(cache.FindMac(host.SessionCode) == "001122334455", "Un anuncio con otra identidad sustituyó los datos de encendido guardados.");
            Require(!WakeTargetStore.ValidMac("FFFFFFFFFFFF") && !WakeTargetStore.ValidMac("000000000000") && WakeOnLan.CreatePacket(cache.FindMac(host.SessionCode)!).Length == 102, "El encendido no construye un paquete válido usando datos automáticos.");
            var firewall = NetworkReadiness.ReadFirewall(); Console.WriteLine(firewall.Error is null ? $"FIREWALL READ: perfiles={firewall.Profiles}; consulta de solo lectura correcta." : "FIREWALL READ: Windows no permite consultar las reglas; el diagnóstico conserva este estado sin confirmar.");
            Console.WriteLine("OK NETWORK WORKSPACE: diagnóstico TLS sin sesión/consentimiento; certificados comprobados; perfiles por identidad con aislamiento ante códigos/nombres falsos; datos Wake-on-LAN automáticos persistidos y protegidos de sustitución de identidad.");
        }
        finally { Directory.Delete(directory, true); }
    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
