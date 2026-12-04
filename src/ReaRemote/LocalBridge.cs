using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ReaRemote;

internal sealed record LocalGatewayEndpoint(IPAddress Address, int Port, string Fingerprint);
internal sealed record LocalBridgeRequest(string Nonce, string Code, string Fingerprint);
internal sealed record LocalBridgeResult(string Nonce, bool Accepted, string Message);

internal sealed class LocalTransport(Stream stream, IDisposable owner, bool bridged) : IDisposable
{
    public Stream Stream { get; } = stream;
    public bool Bridged { get; } = bridged;
    public void Dispose() { try { Stream.Dispose(); } finally { owner.Dispose(); } }
}

internal static class LocalBridge
{
    public static bool CanUse(LocalGatewayEndpoint? gateway) => gateway is not null &&
        gateway.Port is >= 1024 and <= 65535 && UpdateClient.IsHash(gateway.Fingerprint) &&
        LocalDiscovery.IsLocalAddress(gateway.Address) && (LocalDiscovery.IsPrivateAddress(gateway.Address) || IPAddress.IsLoopback(gateway.Address));

    private static IEnumerable<LocalGatewayEndpoint> Routes(LocalDeviceEndpoint endpoint) =>
        new[] { endpoint.Gateway }.Concat(endpoint.AlternateGateways ?? []).OfType<LocalGatewayEndpoint>().Where(CanUse).Distinct().Take(4);
    public static bool CanUse(LocalDeviceEndpoint endpoint) => Routes(endpoint).Any();

    public static async Task<LocalTransport> OpenAsync(LocalDeviceEndpoint endpoint, CancellationToken token)
    {
        var canBridge = CanUse(endpoint);
        // A directory from a directly attached peer supplies the route for a
        // different subnet. Avoid waiting for an impossible direct NAT return.
        if (canBridge && !LocalDiscovery.IsLocalAddress(endpoint.Address)) return await OpenBridgeAsync(endpoint, token).ConfigureAwait(false);
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var direct = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (canBridge) direct.CancelAfter(TimeSpan.FromMilliseconds(1200));
            await client.ConnectAsync(endpoint.Address, endpoint.Port, direct.Token).ConfigureAwait(false);
            return new(client.GetStream(), client, false);
        }
        catch (Exception error) when (canBridge && !token.IsCancellationRequested && error is SocketException or OperationCanceledException)
        { client.Dispose(); return await OpenBridgeAsync(endpoint, token).ConfigureAwait(false); }
        catch { client.Dispose(); throw; }
    }

    private static async Task<LocalTransport> OpenBridgeAsync(LocalDeviceEndpoint endpoint, CancellationToken token)
    {
        Exception? last = null;
        foreach (var gateway in Routes(endpoint))
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token); attempt.CancelAfter(TimeSpan.FromMilliseconds(4500));
            try { return await OpenBridgeViaAsync(endpoint, gateway, attempt.Token).ConfigureAwait(false); }
            catch (Exception error) when (!token.IsCancellationRequested && error is SocketException or IOException or AuthenticationException or System.Text.Json.JsonException or OperationCanceledException) { last = error; }
        }
        token.ThrowIfCancellationRequested();
        throw new IOException("No se pudo usar un enlace local. Mantén GallineroDesk activo y actualizado en la PC que comunica ambas redes.", last);
    }

    private static async Task<LocalTransport> OpenBridgeViaAsync(LocalDeviceEndpoint endpoint, LocalGatewayEndpoint gateway, CancellationToken token)
    {
        var client = new TcpClient { NoDelay = true };
        SslStream? outer = null;
        try
        {
            await client.ConnectAsync(gateway.Address, gateway.Port, token).ConfigureAwait(false);
            outer = new SslStream(client.GetStream(), false, (_, certificate, _, _) => certificate is not null &&
                SessionIdentity.NormalizeFingerprint(certificate.GetCertHashString(HashAlgorithmName.SHA256)) == SessionIdentity.NormalizeFingerprint(gateway.Fingerprint));
            using var controller = ControllerIdentity.CreateCertificate();
            await outer.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "GallineroDesk local bridge", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificates = new X509CertificateCollection { controller }, CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, token).ConfigureAwait(false);
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            await RemoteProtocol.WriteJsonAsync(outer, MessageType.LocalBridge, new LocalBridgeRequest(nonce, endpoint.Code, endpoint.Fingerprint), token).ConfigureAwait(false);
            var message = await RemoteProtocol.ReadAsync(outer, token, 4096).ConfigureAwait(false);
            if (message?.Type != MessageType.LocalBridgeResult) throw new IOException("Actualiza GallineroDesk en la PC que enlaza ambas redes.");
            var result = RemoteProtocol.ReadJson<LocalBridgeResult>(message);
            if (result.Nonce != nonce || !result.Accepted) throw new IOException(result.Nonce == nonce ? result.Message : "La respuesta del puente local no corresponde a esta conexión.");
            // The caller now establishes a second, end-to-end TLS session with
            // the destination. The bridge never terminates that inner TLS.
            return new(outer, client, true);
        }
        catch { outer?.Dispose(); client.Dispose(); throw; }
    }

    public static async Task CopyAsync(Stream controller, Stream destination, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var outbound = controller.CopyToAsync(destination, 64 * 1024, stop.Token);
        var inbound = destination.CopyToAsync(controller, 64 * 1024, stop.Token);
        await Task.WhenAny(outbound, inbound).ConfigureAwait(false);
        stop.Cancel();
        try { await Task.WhenAll(outbound, inbound).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (IOException) { /* Closing either session closes both directions. */ }
    }
}
