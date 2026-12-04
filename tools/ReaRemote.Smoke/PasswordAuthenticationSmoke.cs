using System.Net;
using System.Security.Authentication;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using ReaRemote;

internal static class PasswordAuthenticationSmoke
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "GallineroDesk-Password-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            const string password = "prueba-PAKE-segura-sin-2fa";
            var (configuration, _) = UnattendedAccessStore.CreateConfiguration(password, false);
            var registration = PasswordAuthentication.Create(configuration, PersistentDeviceIdentity.Code);
            var consent = 0; var rawPasswords = 0;
            await using var host = new RemoteHost(IPAddress.Loopback)
            {
                EnableAudio = false, ClientCertificateAllowed = _ => true,
                DefaultPermissions = new(false, false, false, false, false, true),
                PasswordRegistrationProvider = () => registration,
                UnattendedValidator = (_, _) => { rawPasswords++; return false; },
                ConsentRequested = _ => { consent++; return Task.FromResult(false); }
            };
            await host.StartAsync(0);
            var endpoint = new LocalDeviceEndpoint(host.SessionCode, IPAddress.Loopback, host.Port, new string('B', 64));
            var store = new HostTrustStore(Path.Combine(directory, "trust.json"));
            store.VerifyOrTrust(host.SessionCode, new string('A', 64));
            store.VerifyOrTrust("999999999" == host.SessionCode ? "888888888" : "999999999", new string('C', 64));
            await using var viewer = new RemoteViewer { HostTrust = store };
            var response = await viewer.ConnectDiscoveredAsync(endpoint, host.SessionCode, new(UnattendedPassword: password), CancellationToken.None);
            Require(response.Accepted && viewer.IsConnected && store.GetFingerprint(host.SessionCode) == host.Fingerprint && consent == 0 && rawPasswords == 0, "No autenticó y renovó la confianza sin contraseña en Hello / consentimiento.");
            await viewer.DisconnectAsync();
            await RelayAttackAsync(host, directory, password, configuration.PasswordHash);
            store.ReplaceVerified(host.SessionCode, host.Fingerprint, new string('A', 64));
            var failed = false;
            try { await viewer.ConnectDiscoveredAsync(endpoint, host.SessionCode, new(UnattendedPassword: "clave-incorrecta"), CancellationToken.None); }
            catch (Exception error) when (error is AuthenticationException or IOException) { failed = true; }
            Require(failed && !viewer.IsConnected && store.GetFingerprint(host.SessionCode) == new string('A', 64) && consent == 0 && rawPasswords == 0, "Contraseña incorrecta cambió la confianza o activó el acceso por consentimiento.");
            registration = null!;
            failed = false;
            try { await viewer.ConnectDiscoveredAsync(endpoint, host.SessionCode, new(UnattendedPassword: password), CancellationToken.None); }
            catch (Exception error) when (error is AuthenticationException or IOException) { failed = true; }
            Require(failed && !viewer.IsConnected && store.GetFingerprint(host.SessionCode) == new string('A', 64), "El acceso desactivado aceptó una contraseña o cambió la confianza.");
            Console.WriteLine("OK PASSWORD: migración desde PBKDF2; OPAQUE mutuo vinculado a TLS; recuperación automática de confianza; rechazo de relay TLS activo aunque copie certificados; clave incorrecta y acceso desactivado rechazados; sin contraseña ni hash transmitidos, consentimiento o 2FA.");
        }
        finally { Directory.Delete(directory, true); }
    }
    private static async Task RelayAttackAsync(RemoteHost host, string directory, string password, string hash)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var proxy = Task.Run(async () =>
        {
            using var incoming = await listener.AcceptTcpClientAsync(deadline.Token);
            using var serverCertificate = PersistentDeviceIdentity.CreateCertificate();
            using var front = new SslStream(incoming.GetStream(), false, (_, _, _, _) => true);
            await front.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = serverCertificate, ClientCertificateRequired = true, EnabledSslProtocols = SslProtocols.Tls12 }, deadline.Token);
            using var outgoing = new TcpClient(); await outgoing.ConnectAsync(IPAddress.Loopback, host.Port, deadline.Token);
            using var controller = ControllerIdentity.CreateCertificate();
            using var back = new SslStream(outgoing.GetStream(), false, (_, _, _, _) => true);
            await back.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "test relay", ClientCertificates = new X509CertificateCollection { controller }, EnabledSslProtocols = SslProtocols.Tls12, AllowTlsResume = false }, deadline.Token);
            async Task Forward(SslStream source, SslStream destination)
            {
                var packet = await RemoteProtocol.ReadAsync(source, deadline.Token, 16_384) ?? throw new IOException("Relay cerrado antes de la prueba.");
                var text = Encoding.UTF8.GetString(packet.Payload);
                Require(!text.Contains(password, StringComparison.Ordinal) && !text.Contains(hash, StringComparison.Ordinal), "PAKE transmitió contraseña o verificador PBKDF2.");
                await RemoteProtocol.WriteAsync(destination, packet.Type, packet.Payload, deadline.Token);
            }
            await Forward(front, back); await Forward(back, front); // public parameters
            await Forward(front, back); await Forward(back, front); // blinded OPAQUE
            await Forward(front, back); // proof valid for the front TLS channel only
            var accepted = await RemoteProtocol.ReadAsync(back, deadline.Token, 16_384);
            Require(accepted is null, "El anfitrión aceptó un relay TLS con una confirmación de otro canal.");
        });
        try
        {
            var store = new HostTrustStore(Path.Combine(directory, "relay-trust.json"));
            await using var viewer = new RemoteViewer { HostTrust = store };
            var failed = false;
            try { await viewer.ConnectDiscoveredAsync(new(host.SessionCode, IPAddress.Loopback, port, host.Fingerprint), host.SessionCode, new(UnattendedPassword: password), deadline.Token); }
            catch (Exception error) when (error is AuthenticationException or IOException) { failed = true; }
            await proxy;
            Require(failed && !viewer.IsConnected && store.GetFingerprint(host.SessionCode) is null, "El relay obtuvo una sesión o dejó confianza guardada.");
        }
        finally { listener.Stop(); }
    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
