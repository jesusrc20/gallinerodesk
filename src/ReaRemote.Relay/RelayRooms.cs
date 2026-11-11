using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;

namespace ReaRemote.Relay;

internal sealed record RelayJoin(string Role, string Code, string? Fingerprint = null);
internal sealed record RelayStatus(string Status, string Message, string? Peer = null, string? Fingerprint = null);
internal sealed record RelayPeer(WebSocket Socket, string Username, CancellationToken RequestAborted);

internal sealed class PendingHost
{
    public PendingHost(string code, string fingerprint, RelayPeer host)
    {
        Code = code;
        Fingerprint = fingerprint;
        Host = host;
    }

    public string Code { get; }
    public string Fingerprint { get; }
    public RelayPeer Host { get; }
    public TaskCompletionSource<RelayPeer> Viewer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class RelayRoomManager
{
    private readonly ConcurrentDictionary<string, PendingHost> _hosts = new(StringComparer.Ordinal);

    public PendingHost? Register(string code, string fingerprint, RelayPeer host)
    {
        var pending = new PendingHost(code, fingerprint, host);
        return _hosts.TryAdd(code, pending) ? pending : null;
    }

    public PendingHost? Take(string code)
    {
        return _hosts.TryRemove(code, out var pending) ? pending : null;
    }

    public void Remove(PendingHost pending)
    {
        _hosts.TryRemove(new KeyValuePair<string, PendingHost>(pending.Code, pending));
    }
}

internal static class RelaySocketProtocol
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<T> ReceiveJsonAsync<T>(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        using var output = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
            if (result.MessageType != WebSocketMessageType.Text)
            {
                throw new InvalidDataException("Se esperaba un mensaje de control JSON.");
            }
            await output.WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken);
            if (output.Length > 32 * 1024)
            {
                throw new InvalidDataException("Mensaje de control demasiado grande.");
            }
        } while (!result.EndOfMessage);
        return JsonSerializer.Deserialize<T>(output.ToArray(), JsonOptions)
            ?? throw new InvalidDataException("Mensaje de control vacío.");
    }

    public static Task SendStatusAsync(WebSocket socket, RelayStatus status, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(status, JsonOptions);
        return socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
    }

    public static async Task PumpBidirectionalAsync(RelayPeer host, RelayPeer viewer, ILogger logger)
    {
        logger.LogInformation("Iniciando bombeo binario entre {Host} y {Viewer}", host.Username, viewer.Username);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(host.RequestAborted, viewer.RequestAborted);
        var hostToViewer = PumpAsync(host.Socket, viewer.Socket, $"{host.Username}->{viewer.Username}", logger, cancellation.Token);
        var viewerToHost = PumpAsync(viewer.Socket, host.Socket, $"{viewer.Username}->{host.Username}", logger, cancellation.Token);
        await Task.WhenAny(hostToViewer, viewerToHost);
        cancellation.Cancel();
        try
        {
            await Task.WhenAll(hostToViewer, viewerToHost);
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        await TryCloseAsync(host.Socket);
        await TryCloseAsync(viewer.Socket);
    }

    private static async Task PumpAsync(WebSocket source, WebSocket destination, string direction, ILogger logger, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        var loggedFirst = false;
        while (!cancellationToken.IsCancellationRequested && source.State == WebSocketState.Open && destination.State == WebSocketState.Open)
        {
            var result = await source.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
            if (!loggedFirst)
            {
                logger.LogInformation("Primer frame {Direction}: {Count} bytes, {Type}", direction, result.Count, result.MessageType);
            }
            if (result.MessageType == WebSocketMessageType.Close)
            {
                break;
            }
            if (result.MessageType != WebSocketMessageType.Binary)
            {
                throw new InvalidDataException("Solo se permiten tramas binarias después del emparejamiento.");
            }
            await destination.SendAsync(new ArraySegment<byte>(buffer, 0, result.Count), WebSocketMessageType.Binary, result.EndOfMessage, cancellationToken);
            if (!loggedFirst)
            {
                logger.LogInformation("Frame reenviado {Direction}: {Count} bytes", direction, result.Count);
                loggedFirst = true;
            }
        }
    }

    private static async Task TryCloseAsync(WebSocket socket)
    {
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Sesión finalizada", CancellationToken.None);
            }
        }
        catch
        {
            socket.Abort();
        }
    }
}
