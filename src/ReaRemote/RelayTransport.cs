using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ReaRemote;

internal sealed record RelayJoin(string Role, string Code, string? Fingerprint = null);
internal sealed record RelayStatus(string Status, string Message, string? Peer = null, string? Fingerprint = null);
internal sealed record AccountCredentials(string Username, string Password, string? Otp = null);
internal sealed record AccountSession(string Username, string Token, DateTimeOffset ExpiresAt);
internal sealed record TotpEnrollment(string Secret, string OtpAuthUri);

internal static class RelayConnector
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<ClientWebSocket> OpenAsync(Uri baseUri, string? token, CancellationToken cancellationToken)
    {
        var relayUri = BuildRelayUri(baseUri);
        EnsureSecureOrLoopback(relayUri);
        var socket = new ClientWebSocket();
        if (!string.IsNullOrWhiteSpace(token))
        {
            socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
        }
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        await socket.ConnectAsync(relayUri, cancellationToken);
        return socket;
    }

    public static async Task SendJoinAsync(ClientWebSocket socket, string role, string code, CancellationToken cancellationToken, string? fingerprint = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new RelayJoin(role, code, fingerprint), JsonOptions);
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
    }

    public static async Task<RelayStatus> ReceiveStatusAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var bytes = await ReceiveTextAsync(socket, cancellationToken);
        return JsonSerializer.Deserialize<RelayStatus>(bytes, JsonOptions)
            ?? throw new InvalidDataException("El relay devolvió una respuesta vacía.");
    }

    public static Uri BuildRelayUri(Uri baseUri)
    {
        if (!baseUri.IsAbsoluteUri)
        {
            throw new ArgumentException("La dirección del relay debe ser absoluta.", nameof(baseUri));
        }
        var builder = new UriBuilder(baseUri)
        {
            Scheme = baseUri.Scheme switch
            {
                "https" => "wss",
                "http" => "ws",
                "wss" => "wss",
                "ws" => "ws",
                _ => throw new ArgumentException("El relay debe usar HTTPS/WSS.", nameof(baseUri))
            },
            Path = "/relay",
            Query = string.Empty
        };
        return builder.Uri;
    }

    public static void EnsureSecureOrLoopback(Uri uri)
    {
        if (uri.Scheme is "https" or "wss")
        {
            return;
        }
        if (uri.Scheme is not ("http" or "ws") || !IsLoopbackHost(uri.Host))
        {
            throw new InvalidOperationException("Las cuentas y el relay requieren HTTPS/WSS fuera de localhost.");
        }
    }

    private static bool IsLoopbackHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
    }

    private static async Task<byte[]> ReceiveTextAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        using var output = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new IOException("El relay cerró la conexión.");
            }
            if (result.MessageType != WebSocketMessageType.Text)
            {
                throw new InvalidDataException("Se esperaba una respuesta de control del relay.");
            }
            await output.WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken);
            if (output.Length > 32 * 1024)
            {
                throw new InvalidDataException("Respuesta del relay demasiado grande.");
            }
        } while (!result.EndOfMessage);
        return output.ToArray();
    }
}

internal sealed class AccountClient
{
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(15) };

    public Task<AccountSession> RegisterAsync(Uri baseUri, string username, string password, CancellationToken cancellationToken)
        => SendCredentialsAsync(baseUri, "/api/accounts/register", username, password, null, cancellationToken);

    public Task<AccountSession> LoginAsync(Uri baseUri, string username, string password, CancellationToken cancellationToken, string? otp = null)
        => SendCredentialsAsync(baseUri, "/api/accounts/login", username, password, otp, cancellationToken);

    public async Task<TotpEnrollment> BeginTotpEnrollmentAsync(Uri baseUri, string token, CancellationToken cancellationToken)
    {
        using var response = await SendAuthorizedAsync(baseUri, "/api/accounts/2fa/begin", token, new { }, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TotpEnrollment>(cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("El relay no devolvió los datos de 2FA.");
    }

    public async Task ConfirmTotpEnrollmentAsync(Uri baseUri, string token, string code, CancellationToken cancellationToken)
    {
        using var response = await SendAuthorizedAsync(baseUri, "/api/accounts/2fa/confirm", token, new { code }, cancellationToken);
    }

    public async Task LogoutAsync(Uri baseUri, string token, CancellationToken cancellationToken)
    {
        RelayConnector.EnsureSecureOrLoopback(baseUri);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "/api/accounts/logout"));
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private async Task<AccountSession> SendCredentialsAsync(Uri baseUri, string path, string username, string password, string? otp, CancellationToken cancellationToken)
    {
        RelayConnector.EnsureSecureOrLoopback(baseUri);
        var endpoint = new Uri(baseUri, path);
        using var response = await _httpClient.PostAsJsonAsync(endpoint, new AccountCredentials(username, password, otp), cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken);
            try
            {
                using var document = JsonDocument.Parse(detail);
                detail = document.RootElement.TryGetProperty("message", out var message) ? message.GetString() ?? detail : detail;
            }
            catch (JsonException)
            {
            }
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? $"El servidor respondió {(int)response.StatusCode}." : detail);
        }
        return await response.Content.ReadFromJsonAsync<AccountSession>(cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("El servidor no devolvió una sesión.");
    }

    private async Task<HttpResponseMessage> SendAuthorizedAsync(Uri baseUri, string path, string token, object body, CancellationToken cancellationToken)
    {
        RelayConnector.EnsureSecureOrLoopback(baseUri);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, path));
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(body);
        var response = await _httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }
        var detail = await response.Content.ReadAsStringAsync(cancellationToken);
        response.Dispose();
        try
        {
            using var document = JsonDocument.Parse(detail);
            detail = document.RootElement.TryGetProperty("message", out var message) ? message.GetString() ?? detail : detail;
        }
        catch (JsonException)
        {
        }
        throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? "El relay rechazó la operación." : detail);
    }
}

internal sealed class WebSocketStream : Stream
{
    private readonly WebSocket _socket;
    private readonly Action<string>? _trace;
    private int _readTraceCount;
    private int _writeTraceCount;

    public WebSocketStream(WebSocket socket, Action<string>? trace = null)
    {
        _socket = socket;
        _trace = trace;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }
        if (_readTraceCount == 0)
        {
            _trace?.Invoke($"túnel espera lectura en buffer de {buffer.Length} bytes");
        }
        while (true)
        {
            var result = await _socket.ReceiveAsync(buffer, cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return 0;
            }
            if (result.MessageType != WebSocketMessageType.Binary)
            {
                throw new InvalidDataException("El relay mezcló datos de control con el túnel binario.");
            }
            if (result.Count > 0)
            {
                if (Interlocked.Increment(ref _readTraceCount) <= 3)
                {
                    _trace?.Invoke($"túnel recibió {result.Count} bytes");
                }
                return result.Count;
            }
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Increment(ref _writeTraceCount) <= 3)
        {
            _trace?.Invoke($"túnel envió {buffer.Length} bytes");
        }
        return _socket.SendAsync(buffer, WebSocketMessageType.Binary, true, cancellationToken);
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
