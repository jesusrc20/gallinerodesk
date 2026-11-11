using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;
using System.Buffers.Binary;

namespace ReaRemote;

internal sealed class RemoteHost : IAsyncDisposable
{
    private const int FramesPerSecond = 15;
    private readonly object _stateGate = new();
    private readonly IPAddress _bindAddress;
    private CancellationTokenSource? _serverCancellation;
    private TcpListener? _listener;
    private TcpClient? _activeClient;
    private ClientWebSocket? _relaySocket;
    private Task? _acceptLoop;
    private SessionIdentity? _identity;
    private FileTransferManager? _fileTransfers;
    private SessionWriter? _activeWriter;
    private CancellationTokenSource? _activeSessionCancellation;
    private bool _pausedForUpdate;

    public RemoteHost(IPAddress? bindAddress = null)
    {
        _bindAddress = bindAddress ?? IPAddress.Any;
    }

    public Func<ConnectionRequest, Task<bool>>? ConsentRequested { get; set; }
    public Func<FileOffer, Task<FileReceiveChoice>>? FileOffered { get; set; }
    public Func<string?, bool> InvitationValidator { get; set; } = InvitationStore.TryConsume;
    public Func<string?, string?, bool> UnattendedValidator { get; set; } = UnattendedAccessStore.Verify;
    public event Action<string>? StatusChanged;
    public event Action<bool, string>? SessionActivityChanged;
    public event Action<string>? ClipboardTextReceived;
    public event Action<ChatMessage>? ChatReceived;
    public event Action<ConnectionHistoryEntry>? AuditEvent;

    public bool EnableAudio { get; set; } = true;
    public bool LocalNetworkOnly { get; set; } = true;
    public SessionPermissions DefaultPermissions { get; set; } = SessionPermissions.All;
    public SessionPermissions CurrentPermissions { get; private set; } = new(false, false, false, false, false, false, false);
    public bool IsRunning => _serverCancellation is not null;
    public bool HasActiveSession => _activeWriter is not null;
    public bool IsBusy { get { lock (_stateGate) return _activeClient is not null || _activeWriter is not null; } }
    public bool TryPauseForUpdate()
    {
        lock (_stateGate)
        {
            if (_activeClient is not null || _activeWriter is not null) return false;
            _pausedForUpdate = true;
            return true;
        }
    }
    public string SessionCode => _identity?.Code ?? PersistentDeviceIdentity.Code;
    public string Fingerprint => _identity?.Fingerprint ?? string.Empty;
    public int Port { get; private set; }
    public string Mode { get; private set; } = string.Empty;

    public Task StartAsync(int port)
    {
        EnsureNotRunning();
        _pausedForUpdate = false;
        _identity = SessionIdentity.Create();
        _serverCancellation = new CancellationTokenSource();
        _listener = new TcpListener(_bindAddress, port);
        _listener.Start(4);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Mode = "local";
        _acceptLoop = AcceptLoopAsync(_serverCancellation.Token);
        StatusChanged?.Invoke($"Esperando una conexión local en el puerto {port}.");
        return Task.CompletedTask;
    }

    public async Task StartRelayAsync(Uri relayBaseUri, string? token = null)
    {
        EnsureNotRunning();
        _identity = SessionIdentity.Create();
        _serverCancellation = new CancellationTokenSource();
        Port = 0;
        Mode = "relay";
        try
        {
            var firstSocket = await ConnectRelayHostAsync(relayBaseUri, token, _serverCancellation.Token);
            _relaySocket = firstSocket;
            _acceptLoop = RelayHostLoopAsync(firstSocket, relayBaseUri, token, _serverCancellation.Token);
        }
        catch
        {
            _serverCancellation.Dispose();
            _serverCancellation = null;
            _identity.Dispose();
            _identity = null;
            Mode = string.Empty;
            throw;
        }
    }

    public Task SendFileAsync(string path)
    {
        if (!CurrentPermissions.Files)
        {
            throw new InvalidOperationException("La sesión no tiene permiso para transferir archivos.");
        }
        var transfers = _fileTransfers ?? throw new InvalidOperationException("No hay una sesión remota activa.");
        return transfers.SendFileAsync(path);
    }

    public Task SendDirectoryAsync(string path)
    {
        if (!CurrentPermissions.Files)
        {
            throw new InvalidOperationException("La sesión no tiene permiso para transferir carpetas.");
        }
        var transfers = _fileTransfers ?? throw new InvalidOperationException("No hay una sesión remota activa.");
        return transfers.SendDirectoryAsync(path);
    }

    public Task SendClipboardTextAsync(string text)
    {
        if (!CurrentPermissions.Clipboard)
        {
            throw new InvalidOperationException("La sesión no tiene permiso para sincronizar el portapapeles.");
        }
        return SendSessionJsonAsync(MessageType.ClipboardText, new ClipboardTextMessage(LimitText(text, 1_000_000)));
    }

    public Task SendChatAsync(string text)
    {
        if (!CurrentPermissions.Chat)
        {
            throw new InvalidOperationException("La sesión no tiene permiso para usar el chat.");
        }
        var message = new ChatMessage(Environment.MachineName, LimitText(text, 4000), DateTimeOffset.UtcNow);
        ChatReceived?.Invoke(message);
        return SendSessionJsonAsync(MessageType.ChatText, message);
    }

    private async Task SendSessionJsonAsync<T>(MessageType type, T value)
    {
        SessionWriter? writer;
        CancellationToken token;
        lock (_stateGate)
        {
            writer = _activeWriter;
            token = _activeSessionCancellation?.Token ?? CancellationToken.None;
        }
        if (writer is null || token.IsCancellationRequested)
        {
            throw new InvalidOperationException("No hay una sesión remota activa.");
        }
        await writer.WriteJsonAsync(type, value, token);
    }

    public async Task StopAsync()
    {
        if (_serverCancellation is null && _identity is null)
        {
            return;
        }

        var cancellation = _serverCancellation;
        var listener = _listener;
        var loop = _acceptLoop;
        var client = _activeClient;
        var relay = _relaySocket;
        _listener = null;
        _acceptLoop = null;
        _serverCancellation = null;
        _relaySocket = null;
        cancellation?.Cancel();
        listener?.Stop();
        client?.Close();
        relay?.Abort();
        relay?.Dispose();

        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (WebSocketException)
            {
            }
        }

        cancellation?.Dispose();
        _identity?.Dispose();
        _identity = null;
        Port = 0;
        Mode = string.Empty;
        CurrentPermissions = new(false, false, false, false, false, false, false);
        SessionActivityChanged?.Invoke(false, "Sesión detenida");
        StatusChanged?.Invoke("Anfitrión detenido.");
    }

    private void EnsureNotRunning()
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("El anfitrión ya está iniciado.");
        }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                var listener = _listener;
                if (listener is null) break;
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                if (LocalNetworkOnly && (client.Client.RemoteEndPoint is not IPEndPoint peer || !LocalDiscovery.IsLocalAddress(peer.Address)))
                {
                    client.Dispose();
                    continue;
                }
                client.NoDelay = true;
                lock (_stateGate)
                {
                    if (_pausedForUpdate) { client.Dispose(); continue; }
                    _activeClient = client;
                }
                await AuthenticateServerAndRunAsync(client.GetStream(), client.Client.RemoteEndPoint?.ToString() ?? "equipo desconocido", cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                StatusChanged?.Invoke($"Conexión finalizada: {exception.Message}");
            }
            finally
            {
                client?.Dispose();
                lock (_stateGate)
                {
                    if (ReferenceEquals(_activeClient, client))
                    {
                        _activeClient = null;
                    }
                }
                SessionActivityChanged?.Invoke(false, "Esperando conexión");
            }
        }
    }

    private async Task<ClientWebSocket> ConnectRelayHostAsync(Uri baseUri, string? token, CancellationToken cancellationToken)
    {
        var socket = await RelayConnector.OpenAsync(baseUri, token, cancellationToken);
        try
        {
            await RelayConnector.SendJoinAsync(socket, "host", _identity!.Code, cancellationToken, _identity.Fingerprint);
            var status = await RelayConnector.ReceiveStatusAsync(socket, cancellationToken);
            if (!string.Equals(status.Status, "waiting", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(status.Message);
            }
            StatusChanged?.Invoke(status.Message);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task RelayHostLoopAsync(ClientWebSocket firstSocket, Uri baseUri, string? token, CancellationToken cancellationToken)
    {
        ClientWebSocket? socket = firstSocket;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                socket ??= await ConnectRelayHostAsync(baseUri, token, cancellationToken);
                lock (_stateGate)
                {
                    _relaySocket = socket;
                }
                var paired = await RelayConnector.ReceiveStatusAsync(socket, cancellationToken);
                if (!string.Equals(paired.Status, "paired", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(paired.Message);
                }
                await AuthenticateServerAndRunAsync(new WebSocketStream(socket), $"relay · {paired.Peer ?? "equipo remoto"}", cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                StatusChanged?.Invoke($"Relay desconectado: {exception.Message}");
            }
            finally
            {
                socket?.Dispose();
                socket = null;
                lock (_stateGate)
                {
                    _relaySocket = null;
                }
                SessionActivityChanged?.Invoke(false, "Esperando conexión por relay");
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(1200, cancellationToken);
                StatusChanged?.Invoke("Volviendo a registrar la sesión en el relay…");
            }
        }
    }

    private async Task AuthenticateServerAndRunAsync(Stream transport, string endpoint, CancellationToken serverCancellation)
    {
        using var stream = new SslStream(transport, leaveInnerStreamOpen: false);
        StatusChanged?.Invoke($"Negociando TLS extremo a extremo con {endpoint}…");
        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = _identity!.Certificate,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ClientCertificateRequired = false,
            CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck
        }, serverCancellation);
        StatusChanged?.Invoke("TLS extremo a extremo establecido.");
        await HandleSecureSessionAsync(stream, endpoint, serverCancellation);
    }

    private async Task HandleSecureSessionAsync(SslStream stream, string endpoint, CancellationToken serverCancellation)
    {
        using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(serverCancellation);
        handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(30));
        var helloMessage = await RemoteProtocol.ReadAsync(stream, handshakeTimeout.Token);
        if (helloMessage is null || helloMessage.Type != MessageType.Hello)
        {
            throw new InvalidDataException("No se recibió un saludo válido.");
        }

        var hello = RemoteProtocol.ReadJson<HelloRequest>(helloMessage);
        var clientName = SanitizeClientName(hello.ClientName);
        if (!CodesMatch(hello.Code, _identity!.Code))
        {
            await RemoteProtocol.WriteJsonAsync(stream, MessageType.HelloResponse,
                new HelloResponse(false, "Código único incorrecto.", 0, 0, FramesPerSecond), serverCancellation);
            StatusChanged?.Invoke($"Se rechazó un código incorrecto desde {endpoint}.");
            AuditEvent?.Invoke(new ConnectionHistoryEntry(DateTimeOffset.UtcNow, "Entrante", clientName, endpoint, "Código rechazado", string.Empty));
            return;
        }

        var requestedPermissions = hello.RequestedPermissions ?? SessionPermissions.All;
        var grantedPermissions = requestedPermissions.Intersect(DefaultPermissions);
        var authorizationMethod = "consentimiento";
        bool approved;
        string rejectionMessage;

        if (!string.IsNullOrWhiteSpace(hello.InvitationToken))
        {
            approved = InvitationValidator(hello.InvitationToken);
            authorizationMethod = "invitación temporal";
            rejectionMessage = "La invitación es incorrecta, expiró o ya fue utilizada.";
        }
        else if (!string.IsNullOrEmpty(hello.UnattendedPassword) || !string.IsNullOrWhiteSpace(hello.TotpCode))
        {
            approved = UnattendedValidator(hello.UnattendedPassword, hello.TotpCode);
            authorizationMethod = "acceso desatendido con 2FA";
            rejectionMessage = "La contraseña o el código 2FA del acceso desatendido no es válido.";
        }
        else
        {
            StatusChanged?.Invoke($"{clientName} ({endpoint}) solicita acceso.");
            approved = ConsentRequested is not null && await ConsentRequested(new ConnectionRequest(endpoint, clientName, requestedPermissions));
            rejectionMessage = "El usuario del equipo remoto rechazó la solicitud.";
        }

        if (!approved)
        {
            await RemoteProtocol.WriteJsonAsync(stream, MessageType.HelloResponse,
                new HelloResponse(false, rejectionMessage, 0, 0, FramesPerSecond), serverCancellation);
            AuditEvent?.Invoke(new ConnectionHistoryEntry(DateTimeOffset.UtcNow, "Entrante", clientName, endpoint, "Acceso rechazado", grantedPermissions.ToDisplayText()));
            return;
        }

        var bounds = DesktopFrameSource.GetVirtualBounds();
        await RemoteProtocol.WriteJsonAsync(stream, MessageType.HelloResponse,
            new HelloResponse(true, $"Conexión autorizada mediante {authorizationMethod}.", bounds.Width, bounds.Height, FramesPerSecond, grantedPermissions, authorizationMethod), serverCancellation);
        CurrentPermissions = grantedPermissions;
        SessionActivityChanged?.Invoke(true, $"Sesión activa desde {clientName} · {endpoint} · {authorizationMethod}");
        StatusChanged?.Invoke($"Sesión remota activa con permisos: {grantedPermissions.ToDisplayText()}.");
        AuditEvent?.Invoke(new ConnectionHistoryEntry(DateTimeOffset.UtcNow, "Entrante", clientName, endpoint, $"Autorizado · {authorizationMethod}", grantedPermissions.ToDisplayText()));

        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(serverCancellation);
        using var writer = new SessionWriter(stream);
        var displayState = new SessionDisplayState();
        var streamController = new AdaptiveStreamController(hello.PerformanceMode);
        await using var transfers = new FileTransferManager(writer, sessionCancellation.Token)
        {
            FileOffered = offer => grantedPermissions.Files
                ? FileOffered?.Invoke(offer) ?? Task.FromResult(new FileReceiveChoice(false, null, "Transferencias deshabilitadas."))
                : Task.FromResult(new FileReceiveChoice(false, null, "La sesión no tiene permiso para transferir archivos."))
        };
        transfers.StatusChanged += message => StatusChanged?.Invoke(message);
        lock (_stateGate)
        {
            _fileTransfers = transfers;
            _activeWriter = writer;
            _activeSessionCancellation = sessionCancellation;
        }
        await writer.WriteJsonAsync(MessageType.DisplayList,
            new DisplayListMessage(displayState.Displays, displayState.SelectedId), sessionCancellation.Token);

        var tasks = new List<Task>
        {
            ReceiveCommandsAsync(stream, writer, transfers, displayState, streamController, grantedPermissions, sessionCancellation.Token)
        };
        if (grantedPermissions.ViewScreen)
        {
            tasks.Add(SendFramesAsync(writer, displayState, streamController, sessionCancellation.Token));
        }
        if (EnableAudio && grantedPermissions.Audio)
        {
            tasks.Add(SendAudioAsync(writer, sessionCancellation.Token));
        }

        await Task.WhenAny(tasks);
        sessionCancellation.Cancel();
        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        finally
        {
            lock (_stateGate)
            {
                if (ReferenceEquals(_fileTransfers, transfers))
                {
                    _fileTransfers = null;
                }
                if (ReferenceEquals(_activeWriter, writer))
                {
                    _activeWriter = null;
                    _activeSessionCancellation = null;
                    CurrentPermissions = new(false, false, false, false, false, false, false);
                }
            }
        }
        StatusChanged?.Invoke("El cliente se desconectó.");
        AuditEvent?.Invoke(new ConnectionHistoryEntry(DateTimeOffset.UtcNow, "Entrante", clientName, endpoint, "Sesión finalizada", grantedPermissions.ToDisplayText()));
    }

    private static async Task SendFramesAsync(SessionWriter writer, SessionDisplayState displayState, AdaptiveStreamController streamController, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            var settings = streamController.GetSettings();
            var frame = DesktopFrameSource.CaptureJpeg(
                displayState.Bounds,
                settings.JpegQuality,
                settings.MaximumWidth,
                settings.MaximumHeight);
            var sequence = streamController.RegisterFrame();
            var payload = new byte[sizeof(long) + frame.Length];
            BinaryPrimitives.WriteInt64BigEndian(payload, sequence);
            frame.CopyTo(payload, sizeof(long));
            await writer.WriteAsync(MessageType.Frame, payload, cancellationToken);

            var elapsed = Stopwatch.GetElapsedTime(started);
            streamController.ObserveFrame(frame.Length, elapsed, settings);
            var remaining = TimeSpan.FromMilliseconds(settings.IntervalMilliseconds) - elapsed;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, cancellationToken);
            }
        }
    }

    private async Task SendAudioAsync(SessionWriter writer, CancellationToken cancellationToken)
    {
        try
        {
            using var audio = new DesktopAudioCapture();
            await writer.WriteJsonAsync(MessageType.AudioFormat, audio.Format, cancellationToken);
            audio.Start();
            await foreach (var chunk in audio.ReadAllAsync(cancellationToken))
            {
                await writer.WriteAsync(MessageType.AudioData, chunk, cancellationToken);
            }
            if (!cancellationToken.IsCancellationRequested)
            {
                StatusChanged?.Invoke("La captura de audio terminó; la sesión de pantalla continúa.");
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StatusChanged?.Invoke($"Audio no disponible: {exception.Message}");
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private async Task ReceiveCommandsAsync(Stream stream, SessionWriter writer, FileTransferManager transfers, SessionDisplayState displayState, AdaptiveStreamController streamController, SessionPermissions permissions, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var message = await RemoteProtocol.ReadAsync(stream, cancellationToken);
            if (message is null || message.Type == MessageType.Disconnect)
            {
                break;
            }
            if (await transfers.HandleMessageAsync(message))
            {
                continue;
            }
            switch (message.Type)
            {
                case MessageType.Pointer:
                    if (permissions.ControlInput)
                    {
                        RemoteInput.Apply(RemoteProtocol.ReadJson<PointerCommand>(message), displayState.Bounds);
                    }
                    break;
                case MessageType.Key:
                    if (permissions.ControlInput)
                    {
                        RemoteInput.Apply(RemoteProtocol.ReadJson<KeyCommand>(message));
                    }
                    break;
                case MessageType.ClipboardText:
                    if (permissions.Clipboard)
                    {
                        ClipboardTextReceived?.Invoke(LimitText(RemoteProtocol.ReadJson<ClipboardTextMessage>(message).Text, 1_000_000));
                    }
                    break;
                case MessageType.ChatText:
                    if (permissions.Chat)
                    {
                        var chat = RemoteProtocol.ReadJson<ChatMessage>(message);
                        ChatReceived?.Invoke(chat with { Text = LimitText(chat.Text, 4000) });
                    }
                    break;
                case MessageType.DisplaySelect:
                    if (permissions.ViewScreen && displayState.Select(RemoteProtocol.ReadJson<DisplaySelectMessage>(message).DisplayId))
                    {
                        var selected = displayState.Displays.First(item => item.Id == displayState.SelectedId);
                        StatusChanged?.Invoke($"El visor seleccionó {selected.Name} ({selected.Width}×{selected.Height}).");
                    }
                    break;
                case MessageType.FrameAcknowledgement:
                    if (permissions.ViewScreen)
                    {
                        streamController.Acknowledge(RemoteProtocol.ReadJson<FrameAcknowledgement>(message).Sequence);
                        if (streamController.TryCreateTelemetry(out var telemetry))
                        {
                            await writer.WriteJsonAsync(MessageType.PerformanceTelemetry, telemetry, cancellationToken);
                        }
                    }
                    break;
                case MessageType.PerformanceModeSelect:
                    if (permissions.ViewScreen)
                    {
                        var selectedMode = RemoteProtocol.ReadJson<PerformanceModeSelectMessage>(message).Mode;
                        streamController.SetMode(selectedMode);
                        StatusChanged?.Invoke($"Perfil de vídeo cambiado a {selectedMode}.");
                    }
                    break;
                case MessageType.SystemCommand:
                    var command = RemoteProtocol.ReadJson<SystemCommandMessage>(message);
                    if (!permissions.Restart || command.Action != RemoteSystemAction.Restart)
                    {
                        await writer.WriteJsonAsync(MessageType.SystemCommandResponse,
                            new SystemCommandResponse(command.CommandId, false, "La sesión no tiene permiso para reiniciar el equipo."), cancellationToken);
                        break;
                    }
                    var reconnectInvitation = InvitationStore.Create(TimeSpan.FromMinutes(10));
                    await writer.WriteJsonAsync(MessageType.SystemCommandResponse,
                        new SystemCommandResponse(command.CommandId, true, "Reinicio programado. GallineroDesk intentará reconectar.", reconnectInvitation.Token), cancellationToken);
                    StatusChanged?.Invoke("El visor autorizó un reinicio remoto; Windows se reiniciará en 10 segundos.");
                    Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 10 /c \"Reinicio solicitado mediante GallineroDesk\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    break;
            }
        }
    }

    private static string LimitText(string? value, int maximumLength)
    {
        value ??= string.Empty;
        return value.Length <= maximumLength ? value : value[..maximumLength];
    }

    private static bool CodesMatch(string supplied, string expected)
    {
        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied ?? string.Empty));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash);
    }

    private static string SanitizeClientName(string value)
    {
        var clean = new string((value ?? string.Empty).Where(character => !char.IsControl(character)).Take(80).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "Cliente GallineroDesk" : clean;
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
