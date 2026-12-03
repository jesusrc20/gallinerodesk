using System.Net;
using System.Security.Authentication;
using System.Text.Json;
using ReaRemote;

internal static class IdentityTrustSmoke
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "GallineroDesk-Identity-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var consentCalls = 0;
            var passwordsReceived = 0;
            await using var host = new RemoteHost(IPAddress.Loopback)
            {
                EnableAudio = false, ClientCertificateAllowed = _ => true,
                DefaultPermissions = new(false, false, false, false, false, true),
                UnattendedValidator = (_, _) => { Interlocked.Increment(ref passwordsReceived); return true; },
                ConsentRequested = _ => { Interlocked.Increment(ref consentCalls); return Task.FromResult(true); }
            };
            await host.StartAsync(0);
            var endpoint = new LocalDeviceEndpoint(host.SessionCode, IPAddress.Loopback, host.Port, host.Fingerprint);
            var firstStore = new HostTrustStore(Path.Combine(directory, "pc-a.json"));
            var secondStore = new HostTrustStore(Path.Combine(directory, "pc-b.json"));
            var rejectedStore = new HostTrustStore(Path.Combine(directory, "rejected.json"));
            var stale = new string('0', 64); secondStore.VerifyOrTrust(host.SessionCode, stale);
            var unrelatedCode = host.SessionCode == "999999999" ? "888888888" : "999999999";
            secondStore.VerifyOrTrust(unrelatedCode, new string('A', 64));
            await using var pcA = new RemoteViewer { HostTrust = firstStore };
            await using var pcB = new RemoteViewer { HostTrust = secondStore };
            HostIdentityChangedException? conflict = null;
            try { await pcB.ConnectDiscoveredAsync(endpoint, host.SessionCode, new(UnattendedPassword: "no-debe-transmitirse"), CancellationToken.None); }
            catch (HostIdentityChangedException error) { conflict = error; }
            Require(conflict is not null && conflict.CurrentFingerprint == host.Fingerprint && conflict.PreviousFingerprint == stale && !pcB.IsConnected, "No detectó el certificado realmente presentado frente a la identidad guardada.");
            Require(secondStore.GetFingerprint(host.SessionCode) == stale && consentCalls == 0 && passwordsReceived == 0, "Cambió la confianza o envió credenciales antes de verificar TLS.");
            try { await pcB.ConnectDiscoveredAsync(endpoint with { Fingerprint = stale }, host.SessionCode, new(UnattendedPassword: "no-debe-transmitirse"), CancellationToken.None); throw new InvalidOperationException("Aceptó el certificado cambiado porque el anuncio coincidía con el antiguo."); }
            catch (HostIdentityChangedException changed) { Require(changed.CurrentFingerprint == host.Fingerprint && passwordsReceived == 0, "La recuperación utiliza el anuncio en lugar del certificado real, o transmitió la contraseña."); }
            Require((await pcA.ConnectDiscoveredAsync(endpoint, host.SessionCode, null, CancellationToken.None)).Accepted, "La PC sin el registro antiguo no pudo conectar.");
            await pcA.DisconnectAsync();
            Require(secondStore.GetFingerprint(host.SessionCode) == stale, "La conexión de una PC modificó la confianza de la otra.");
            Require((await pcA.ConnectDiscoveredAsync(endpoint with { Fingerprint = stale }, host.SessionCode, null, CancellationToken.None)).Accepted, "Un anuncio desactualizado bloqueó un certificado TLS que sí coincide con el guardado.");
            await pcA.DisconnectAsync();
            await using (var unknown = new RemoteViewer { HostTrust = rejectedStore })
            {
                var blocked = false;
                try { await unknown.ConnectDiscoveredAsync(endpoint with { Fingerprint = stale }, host.SessionCode, null, CancellationToken.None); }
                catch (Exception error) when (error is AuthenticationException or IOException) { blocked = true; }
                Require(blocked && rejectedStore.GetFingerprint(host.SessionCode) is null, "Confió en un certificado diferente del anuncio durante el primer contacto.");
            }
            var proof = HostIdentityProof.Create(host.SessionCode, host.Fingerprint);
            Require(HostIdentityProof.Matches(proof, host.SessionCode, host.Fingerprint) && !HostIdentityProof.Matches(proof, unrelatedCode, host.Fingerprint) && !HostIdentityProof.Matches(proof, host.SessionCode, stale), "La comprobación permite pegar la identificación de otra PC o de otro certificado.");
            secondStore.ReplaceVerified(host.SessionCode, stale, host.Fingerprint);
            Require(secondStore.GetFingerprint(unrelatedCode) == new string('A', 64), "La recuperación borró las identidades de otros equipos.");
            Require((await pcB.ConnectDiscoveredAsync(endpoint, host.SessionCode, new(UnattendedPassword: "autorizada-solo-test"), CancellationToken.None)).Accepted && passwordsReceived == 1, "No pudo autenticar después de verificar la nueva identidad.");
            await pcB.DisconnectAsync();
            var raced = false;
            try { secondStore.ReplaceVerified(host.SessionCode, stale, new string('B', 64)); } catch (InvalidOperationException) { raced = true; }
            Require(raced && secondStore.GetFingerprint(host.SessionCode) == host.Fingerprint, "Una recuperación antigua sobrescribió una verificación posterior.");
            var formattedPath = Path.Combine(directory, "formatted.json");
            var formatted = string.Join(":", Enumerable.Range(0, 32).Select(i => host.Fingerprint.Substring(i * 2, 2).ToLowerInvariant()));
            File.WriteAllText(formattedPath, JsonSerializer.Serialize(new Dictionary<string, object> { [host.SessionCode] = new { fingerprint = formatted, firstSeenAt = DateTimeOffset.UtcNow, lastSeenAt = DateTimeOffset.UtcNow } }));
            await using (var formattedViewer = new RemoteViewer { HostTrust = new(formattedPath) })
            { Require((await formattedViewer.ConnectDiscoveredAsync(endpoint, host.SessionCode, null, CancellationToken.None)).Accepted, "Los separadores o minúsculas provocan un cambio de identidad falso."); await formattedViewer.DisconnectAsync(); }
            host.ConsentRequested = _ => Task.FromResult(false);
            await using (var rejected = new RemoteViewer { HostTrust = rejectedStore })
            { Require(!(await rejected.ConnectDiscoveredAsync(endpoint, host.SessionCode, null, CancellationToken.None)).Accepted && rejectedStore.GetFingerprint(host.SessionCode) is null, "Guardó confianza antes de autorizar la sesión."); }
            var sharedPath = Path.Combine(directory, "concurrent.json");
            await Task.WhenAll(Enumerable.Range(0, 24).Select(index => Task.Run(() => new HostTrustStore(sharedPath).VerifyOrTrust((100_000_100 + index).ToString(), new string('C', 64)))));
            var shared = new HostTrustStore(sharedPath);
            Require(Enumerable.Range(0, 24).All(index => shared.GetFingerprint((100_000_100 + index).ToString()) == new string('C', 64)), "El guardado simultáneo perdió identidades de otro proceso o instancia.");
            Console.WriteLine("OK IDENTITY TRUST: PCs con almacenes independientes; caché antigua bloqueada antes del saludo; TLS real válido frente a anuncio obsoleto; rechazo de primer contacto alterado; recuperación verificada de un solo equipo; formato normalizado; cambios concurrentes y consentimiento respetados.");
        }
        finally { Directory.Delete(directory, true); }
    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
