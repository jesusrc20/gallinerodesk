using System.Net;
using System.Net.WebSockets;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using ReaRemote.Relay;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<AccountStore>();
builder.Services.AddSingleton<TokenStore>();
builder.Services.AddSingleton<TotpService>();
builder.Services.AddSingleton<RelayRoomManager>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 90,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var app = builder.Build();
app.UseRateLimiter();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "GallineroDesk Relay" }));

app.MapPost("/api/accounts/register", async (AccountCredentials credentials, AccountStore accounts, TokenStore tokens) =>
{
    var result = await accounts.RegisterAsync(credentials);
    return result.Success
        ? Results.Ok(tokens.Issue(result.Username!))
        : Results.BadRequest(new { message = result.Message });
}).RequireRateLimiting("auth");

app.MapPost("/api/accounts/login", async (AccountCredentials credentials, AccountStore accounts, TokenStore tokens) =>
{
    var result = await accounts.ValidateAsync(credentials);
    return result.Success
        ? Results.Ok(tokens.Issue(result.Username!))
        : Results.Json(new { message = result.Message }, statusCode: StatusCodes.Status401Unauthorized);
}).RequireRateLimiting("auth");

app.MapPost("/api/accounts/2fa/begin", (HttpContext context, TokenStore tokens, TotpService totp) =>
{
    if (!tokens.TryValidate(context.Request.Headers.Authorization.ToString(), out var username))
    {
        return Results.Unauthorized();
    }
    return Results.Ok(totp.Begin(username, "GallineroDesk"));
}).RequireRateLimiting("auth");

app.MapPost("/api/accounts/2fa/confirm", async (HttpContext context, TotpConfirmation confirmation, TokenStore tokens, TotpService totp, AccountStore accounts) =>
{
    if (!tokens.TryValidate(context.Request.Headers.Authorization.ToString(), out var username))
    {
        return Results.Unauthorized();
    }
    if (!totp.TryConfirm(username, confirmation.Code, out var secret))
    {
        return Results.BadRequest(new { message = "Código 2FA incorrecto o configuración expirada." });
    }
    return await accounts.SetTotpSecretAsync(username, secret)
        ? Results.Ok(new { message = "Segundo factor activado." })
        : Results.NotFound();
}).RequireRateLimiting("auth");

app.MapPost("/api/accounts/logout", (HttpContext context, TokenStore tokens) =>
{
    tokens.Revoke(context.Request.Headers.Authorization.ToString());
    return Results.NoContent();
});

app.Map("/relay", async (HttpContext context, TokenStore tokens, RelayRoomManager rooms) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    var authenticated = tokens.TryValidate(context.Request.Headers.Authorization.ToString(), out var username);

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    PendingHost? pending = null;
    try
    {
        var join = await RelaySocketProtocol.ReceiveJsonAsync<RelayJoin>(socket, context.RequestAborted);
        if (!Regex.IsMatch(join.Code ?? string.Empty, "^[0-9]{9}$", RegexOptions.CultureInvariant))
        {
            await RelaySocketProtocol.SendStatusAsync(socket, new RelayStatus("error", "Código de sesión no válido."), context.RequestAborted);
            await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Código no válido", CancellationToken.None);
            return;
        }
        var sessionCode = join.Code!;
        if (!authenticated)
        {
            username = $"equipo-{join.Role}-{sessionCode}";
        }
        app.Logger.LogInformation("Relay join {Role} por {Username}", join.Role, username);

        var peer = new RelayPeer(socket, username, context.RequestAborted);
        if (string.Equals(join.Role, "host", StringComparison.OrdinalIgnoreCase))
        {
            var fingerprint = new string((join.Fingerprint ?? string.Empty).Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());
            if (fingerprint.Length != 64)
            {
                await RelaySocketProtocol.SendStatusAsync(socket, new RelayStatus("error", "Identidad TLS del anfitrión no válida."), context.RequestAborted);
                return;
            }
            pending = rooms.Register(sessionCode, fingerprint, peer);
            if (pending is null)
            {
                await RelaySocketProtocol.SendStatusAsync(socket, new RelayStatus("error", "El código ya está en uso."), context.RequestAborted);
                return;
            }

            await RelaySocketProtocol.SendStatusAsync(socket, new RelayStatus("waiting", "Equipo disponible; esperando una conexión por código."), context.RequestAborted);
            var viewer = await pending.Viewer.Task.WaitAsync(context.RequestAborted);
            app.Logger.LogInformation("Emparejando {Host} con {Viewer}", peer.Username, viewer.Username);
            await RelaySocketProtocol.SendStatusAsync(peer.Socket, new RelayStatus("paired", "Visor conectado.", viewer.Username), context.RequestAborted);
            await RelaySocketProtocol.SendStatusAsync(viewer.Socket, new RelayStatus("paired", "Anfitrión encontrado.", peer.Username, pending.Fingerprint), viewer.RequestAborted);
            app.Logger.LogInformation("Estados paired enviados");
            await RelaySocketProtocol.PumpBidirectionalAsync(peer, viewer, app.Logger);
        }
        else if (string.Equals(join.Role, "viewer", StringComparison.OrdinalIgnoreCase))
        {
            pending = rooms.Take(sessionCode);
            if (pending is null)
            {
                await RelaySocketProtocol.SendStatusAsync(socket, new RelayStatus("error", "No hay un anfitrión esperando con ese código."), context.RequestAborted);
                return;
            }
            pending.Viewer.TrySetResult(peer);
            await pending.Completion.Task.WaitAsync(context.RequestAborted);
        }
        else
        {
            await RelaySocketProtocol.SendStatusAsync(socket, new RelayStatus("error", "Rol de relay no válido."), context.RequestAborted);
        }
    }
    catch (OperationCanceledException)
    {
    }
    catch (WebSocketException)
    {
        app.Logger.LogWarning("WebSocket cerrado durante una sesión relay de {Username}", username);
    }
    catch (Exception exception)
    {
        app.Logger.LogError(exception, "Error en relay para {Username}", username);
        if (socket.State == WebSocketState.Open)
        {
            await RelaySocketProtocol.SendStatusAsync(socket, new RelayStatus("error", exception.Message), CancellationToken.None);
        }
    }
    finally
    {
        if (pending is not null)
        {
            rooms.Remove(pending);
            pending.Viewer.TrySetCanceled();
            pending.Completion.TrySetResult();
        }
    }
});

app.Run();
