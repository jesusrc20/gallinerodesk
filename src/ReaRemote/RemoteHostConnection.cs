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

internal sealed class RemoteHostConnection : IAsyncDisposable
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
    public string PeerId { get; set; } = Guid.NewGuid().ToString("N");
    public string HostName { get; set; } = Environment.MachineName;
    public string PeerName { get; private set; } = "Participante";
    public Participant Participant => new(PeerId, PeerName, CursorColors.For(PeerId), CurrentPermissions.ControlInput, CurrentPermissions, _controllerCode);
    public SharedFrameCache FrameCache { get; set; } = new();
    public SharedAudioHub AudioHub { get; set; } = new();
    public AuthenticationThrottle Authentication { get; set; } = new();
    public SharedInputState InputState { get; set; } = new();
    public Func<ConnectionRequest, Task<ConnectionConsentDecision>>? ConsentDecisionRequested { get; set; }
    private string? _controllerCode;
    public Func<string, DesktopCommandMessage, Task<SystemCommandResponse>>? DesktopCommandRequested { get; set; }
    public NativeVideoHub VideoHub { get; set; } = new();
    private VideoSettings _videoSettings = new(VideoCodec.Jpeg);
    private NativeVideoHub.Subscription? _nativeSubscription;
    private CancellationTokenSource? _videoChange;
    public event Action<CursorPresenceMessage>? CursorMoved;
    public event Action<TransferProgress>? TransferProgressChanged;
    public event Action<string>? FileSaved;
    public Task CancelTransferAsync(Guid id) => _fileTransfers?.CancelAsync(id) ?? Task.CompletedTask;
    private long _lastCursorTimestamp;
    private bool _videoVisible = true;
    private string? _localMac;
    private int _presencePending;
    public async Task SendPresenceAsync<T>(MessageType type, T value)
    {
        if (Interlocked.CompareExchange(ref _presencePending, 1, 0) != 0) return;
        try { await SendSessionJsonAsync(type, value).ConfigureAwait(false); }
        finally { Interlocked.Exchange(ref _presencePending, 0); }
    }
    public Task SendJsonAsync<T>(MessageType type, T value) => SendSessionJsonAsync(type, value);

    public async Task RunAcceptedAsync(TcpClient client, CancellationToken cancellationToken)
    {
        _identity = SessionIdentity.Create();
        _serverCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeClient = client;
        _localMac = NetworkDeviceInfo.MacForAddress((client.Client.LocalEndPoint as IPEndPoint)?.Address);
        try { await AuthenticateServerAndRunAsync(client.GetStream(), client.Client.RemoteEndPoint?.ToString() ?? "local", _serverCancellation.Token).ConfigureAwait(false); }
        finally { InputState.Release(PeerId); client.Dispose(); }
    }

    public RemoteHostConnection(IPAddress? bindAddress = null)
    {
        _bindAddress = bindAddress ?? IPAddress.Any;
    }

    public Func<ConnectionRequest, Task<bool>>? ConsentRequested { get; set; }
    public Func<FileOffer, Task<FileReceiveChoice>>? FileOffered { get; set; }
    public Func<string?, bool> InvitationValidator { get; set; } = InvitationStore.TryConsume;
    public Func<string?, string?, bool> UnattendedValidator { get; set; } = UnattendedAccessStore.Verify;
    public Func<PasswordRegistration?> PasswordRegistrationProvider { get; set; } = UnattendedAccessStore.GetPasswordRegistration;
    public Func<string?, SessionPermissions?> PermissionsForController { get; set; } = ControllerPermissionStore.Default.GetPermissions;
    public event Action<AuthorizedController>? ControllerAuthorized;
    public event Action<string>? NetworkProbeReceived;
    public Func<IPAddress, CancellationToken, Task<IReadOnlyList<LocalDeviceEndpoint>>>? LocalDirectoryProvider { get; set; }
    public Func<IPAddress, string, string, CancellationToken, Task<LocalDeviceEndpoint?>>? LocalBridgeResolver { get; set; }
    public bool IsBridging { get; private set; }
    public int LocalDirectoryPort { get; set; } = 49152;
    public Func<string?, bool> ClientCertificateAllowed { get; set; } = ControllerTrustStore.IsAllowed;
    public string? ControllerFingerprint { get; private set; }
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

        var ownedListener = _listener is not null || Mode == "relay";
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
        if (ownedListener) StatusChanged?.Invoke("Anfitrión detenido.");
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
        using var stream = new SslStream(transport, leaveInnerStreamOpen: false, (_, certificate, _, _) =>
        {
            var fingerprint = certificate?.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
            return ClientCertificateAllowed(fingerprint);
        });
        using var tlsTimeout = CancellationTokenSource.CreateLinkedTokenSource(serverCancellation);
        tlsTimeout.CancelAfter(TimeSpan.FromSeconds(15));
        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = _identity!.Certificate,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ClientCertificateRequired = true,
            CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck
        }, tlsTimeout.Token).ConfigureAwait(false);
        ControllerFingerprint = stream.RemoteCertificate?.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
        await HandleSecureSessionAsync(stream, endpoint, serverCancellation);
    }

    private async Task HandleSecureSessionAsync(SslStream stream, string endpoint, CancellationToken serverCancellation)
    {
        using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(serverCancellation);
        handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(30));
        var helloMessage = await RemoteProtocol.ReadAsync(stream, handshakeTimeout.Token, 16_384);
        if (helloMessage?.Type == MessageType.NetworkProbe)
        {
            var probe = RemoteProtocol.ReadJson<NetworkProbeRequest>(helloMessage);
            if (probe.Nonce is not { Length: 32 } || !probe.Nonce.All(Uri.IsHexDigit)) return;
            await RemoteProtocol.WriteJsonAsync(stream, MessageType.NetworkProbeResult, new NetworkProbeResult(probe.Nonce, _identity!.Code, HostName, _localMac), handshakeTimeout.Token);
            NetworkProbeReceived?.Invoke(endpoint); return;
        }
        if (helloMessage?.Type == MessageType.NetworkDirectory)
        {
            var request = RemoteProtocol.ReadJson<NetworkDirectoryRequest>(helloMessage);
            if (LocalDirectoryProvider is null || request.Nonce is not { Length: 32 } || !request.Nonce.All(Uri.IsHexDigit) ||
                (request.Code is not null && !LocalDiscovery.ValidCode(request.Code)) || !IPEndPoint.TryParse(endpoint, out var peer) ||
                !LocalDiscovery.IsLocalAddress(peer.Address)) return;
            var peers = await LocalDirectoryProvider(peer.Address, handshakeTimeout.Token).ConfigureAwait(false);
            var devices = new List<DiscoveryMessage>();
            if (request.Code is null || request.Code == _identity!.Code)
                devices.Add(new(LocalDiscovery.Protocol, "found", _identity!.Code, request.Nonce, LocalDirectoryPort, _identity.Fingerprint, LocalDiscovery.CleanName(HostName), 7, PasswordRegistrationProvider() is not null));
            devices.AddRange(peers.Where(d => d.DiscoveredVia is null && LocalDiscovery.IsPrivateAddress(d.Address) &&
                (request.Code is null || request.Code == d.Code)).Take(64).Select(d =>
                new DiscoveryMessage(LocalDiscovery.Protocol, "neighbor", d.Code, request.Nonce, d.Port, d.Fingerprint, LocalDiscovery.CleanName(d.Name), d.Version, d.PasswordEnabled, d.Sessions, d.MacAddress, Address: d.Address.ToString(), GatewayPort: LocalBridgeResolver is null ? 0 : LocalDirectoryPort, GatewayFingerprint: LocalBridgeResolver is null ? null : _identity!.Fingerprint)));
            await RemoteProtocol.WriteJsonAsync(stream, MessageType.NetworkDirectoryResult, new NetworkDirectoryResult(request.Nonce, devices.ToArray()), handshakeTimeout.Token).ConfigureAwait(false);
            NetworkProbeReceived?.Invoke(endpoint); return;
        }
        if (helloMessage?.Type == MessageType.LocalBridge)
        {
            var request = RemoteProtocol.ReadJson<LocalBridgeRequest>(helloMessage);
            if (request.Nonce is not { Length: 32 } || !request.Nonce.All(Uri.IsHexDigit) || !LocalDiscovery.ValidCode(request.Code) || !UpdateClient.IsHash(request.Fingerprint) ||
                !IPEndPoint.TryParse(endpoint, out var peer) || !LocalDiscovery.IsLocalAddress(peer.Address) ||
                (!LocalDiscovery.IsPrivateAddress(peer.Address) && !IPAddress.IsLoopback(peer.Address))) return;
            TcpClient? target = null;
            try
            {
                var destination = LocalBridgeResolver is null ? null : await LocalBridgeResolver(peer.Address, request.Code, SessionIdentity.NormalizeFingerprint(request.Fingerprint), handshakeTimeout.Token).ConfigureAwait(false);
                // The request contains no IP or port. Only a directly discovered
                // private LAN endpoint with this code and identity may be used.
                if (destination is null || destination.Code != request.Code || destination.Fingerprint != SessionIdentity.NormalizeFingerprint(request.Fingerprint) ||
                    destination.DiscoveredVia is not null || destination.Gateway is not null || destination.AlternateGateways?.Count > 0 || !LocalDiscovery.IsPrivateAddress(destination.Address) ||
                    !LocalDiscovery.IsLocalAddress(destination.Address) || destination.Port is < 1024 or > 65535 ||
                    (LocalDiscovery.IsOwnAddress(destination.Address) && destination.Port == LocalDirectoryPort))
                { await RemoteProtocol.WriteJsonAsync(stream, MessageType.LocalBridgeResult, new LocalBridgeResult(request.Nonce, false, "El puente no encuentra ese equipo activo con la identidad indicada."), handshakeTimeout.Token); return; }
                target = new TcpClient { NoDelay = true };
                using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(handshakeTimeout.Token);
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                await target.ConnectAsync(destination.Address, destination.Port, connectTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is SocketException or IOException or OperationCanceledException)
            {
                target?.Dispose();
                if (!handshakeTimeout.IsCancellationRequested)
                    await RemoteProtocol.WriteJsonAsync(stream, MessageType.LocalBridgeResult, new LocalBridgeResult(request.Nonce, false, "No se pudo alcanzar el destino desde el puente local."), handshakeTimeout.Token);
                return;
            }
            using (target)
            {
                await RemoteProtocol.WriteJsonAsync(stream, MessageType.LocalBridgeResult, new LocalBridgeResult(request.Nonce, true, "Puente local listo; verifica el destino."), handshakeTimeout.Token);
                IsBridging = true; NetworkProbeReceived?.Invoke(endpoint);
                try { await LocalBridge.CopyAsync(stream, target.GetStream(), serverCancellation).ConfigureAwait(false); }
                finally { IsBridging = false; }
            }
            return;
        }
        StatusChanged?.Invoke("TLS extremo a extremo establecido.");
        var passwordAuthenticated = false;
        if (helloMessage?.Type == MessageType.PasswordParameters)
        {
            if (!Authentication.CanAttempt(endpoint)) throw new AuthenticationException("Demasiados intentos. Espera un minuto.");
            try
            {
                await PasswordAuthentication.ServerAsync(stream, RemoteProtocol.ReadJson<PasswordParameters>(helloMessage), _identity!.Code, PasswordRegistrationProvider, handshakeTimeout.Token).ConfigureAwait(false);
                passwordAuthenticated = true;
            }
            finally { Authentication.Record(endpoint, passwordAuthenticated); }
            helloMessage = await RemoteProtocol.ReadAsync(stream, handshakeTimeout.Token, 16_384);
        }
        if (helloMessage is null || helloMessage.Type != MessageType.Hello)
        {
            throw new InvalidDataException("No se recibió un saludo válido.");
        }

        var hello = RemoteProtocol.ReadJson<HelloRequest>(helloMessage);
        _videoSettings = hello.Video?.Validated() ?? new(VideoCodec.Jpeg);
        var clientName = SanitizeClientName(hello.ClientName);
        _controllerCode = LocalDiscovery.ValidCode(hello.ControllerCode) ? hello.ControllerCode : null;
        PeerName = clientName;
        if (!CodesMatch(hello.Code, _identity!.Code))
        {
            await RemoteProtocol.WriteJsonAsync(stream, MessageType.HelloResponse,
                new HelloResponse(false, "Código único incorrecto.", 0, 0, FramesPerSecond), serverCancellation);
            StatusChanged?.Invoke($"Se rechazó un código incorrecto desde {endpoint}.");
            AuditEvent?.Invoke(new ConnectionHistoryEntry(DateTimeOffset.UtcNow, "Entrante", clientName, endpoint, "Código rechazado", string.Empty));
            return;
        }

        var requestedPermissions = hello.RequestedPermissions ?? SessionPermissions.All;
        var grantedPermissions = requestedPermissions.Intersect(PermissionsForController(ControllerFingerprint) ?? DefaultPermissions);
        var authorizationMethod = "consentimiento";
        bool approved;
        string rejectionMessage;

        if (passwordAuthenticated)
        {
            approved = true;
            authorizationMethod = "contraseña e identidad verificadas";
            rejectionMessage = string.Empty;
        }
        else if (!string.IsNullOrWhiteSpace(hello.InvitationToken))
        {
            approved = InvitationValidator(hello.InvitationToken);
            authorizationMethod = "invitación temporal";
            rejectionMessage = "La invitación es incorrecta, expiró o ya fue utilizada.";
        }
        else if (!string.IsNullOrEmpty(hello.UnattendedPassword) || !string.IsNullOrWhiteSpace(hello.TotpCode))
        {
            approved = Authentication.CanAttempt(endpoint) && await Task.Run(() => UnattendedValidator(hello.UnattendedPassword, hello.TotpCode), serverCancellation).ConfigureAwait(false);
            Authentication.Record(endpoint, approved);
            authorizationMethod = "contraseña de conexión";
            rejectionMessage = "No se pudo autorizar la conexión. Revisa la contraseña o espera un minuto tras varios intentos.";
        }
        else
        {
            StatusChanged?.Invoke($"{clientName} ({endpoint}) solicita acceso.");
            var request = new ConnectionRequest(endpoint, clientName, grantedPermissions, handshakeTimeout.Token, _controllerCode, ControllerFingerprint, PeerId);
            if (ConsentDecisionRequested is not null)
            {
                var decision = await ConsentDecisionRequested(request).WaitAsync(handshakeTimeout.Token).ConfigureAwait(false);
                approved = decision.Accepted; grantedPermissions = grantedPermissions.Intersect(decision.Permissions);
            }
            else approved = ConsentRequested is not null && await ConsentRequested(request).WaitAsync(handshakeTimeout.Token).ConfigureAwait(false);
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
            new HelloResponse(true, $"Conexión autorizada mediante {authorizationMethod}.", bounds.Width, bounds.Height, FramesPerSecond, grantedPermissions, authorizationMethod, PeerId, HostName, 3, _localMac), serverCancellation);
        CurrentPermissions = grantedPermissions;
        if (ControllerFingerprint is not null) ControllerAuthorized?.Invoke(new(ControllerFingerprint, clientName, _controllerCode, endpoint));
        SessionActivityChanged?.Invoke(true, $"Sesión activa desde {clientName} · {endpoint} · {authorizationMethod}");
        StatusChanged?.Invoke($"Sesión remota activa con permisos: {grantedPermissions.ToDisplayText()}.");
        AuditEvent?.Invoke(new ConnectionHistoryEntry(DateTimeOffset.UtcNow, "Entrante", clientName, endpoint, $"Autorizado · {authorizationMethod}", grantedPermissions.ToDisplayText()));

        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(serverCancellation);
        using var writer = new SessionWriter(stream);
        var displayState = new SessionDisplayState();
        var streamController = new AdaptiveStreamController(hello.PerformanceMode);
        await using var transfers = new FileTransferManager(writer, sessionCancellation.Token)
        {
            RequireReceipts = hello.ProtocolVersion >= 2,
            FileOffered = offer => grantedPermissions.Files
                ? FileOffered?.Invoke(offer) ?? Task.FromResult(new FileReceiveChoice(false, null, "Transferencias deshabilitadas."))
                : Task.FromResult(new FileReceiveChoice(false, null, "La sesión no tiene permiso para transferir archivos."))
        };
        transfers.StatusChanged += message => StatusChanged?.Invoke(message);
        transfers.ProgressChanged += progress => TransferProgressChanged?.Invoke(progress with { Peer = PeerName, PeerId = PeerId });
        transfers.FileSaved += path => FileSaved?.Invoke(path);
        lock (_stateGate)
        {
            _fileTransfers = transfers;
            _activeWriter = writer;
            _activeSessionCancellation = sessionCancellation;
        }
        SessionActivityChanged?.Invoke(true, clientName);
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

    private async Task SendFramesAsync(SessionWriter writer, SessionDisplayState displayState, AdaptiveStreamController streamController, CancellationToken cancellationToken)
    {
        byte[]? lastFrame = null;
        var lastSent = Stopwatch.GetTimestamp();
        while (!cancellationToken.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            var requestedVideo = _videoSettings;
            if (requestedVideo.Codec != VideoCodec.Jpeg && NativeVideoRuntime.Bundled)
            {
                var encoder = NativeEncoders.FindAsync(requestedVideo.Codec);
                if (encoder.IsCompleted)
                {
                    try
                    {
                        var choice = await encoder.ConfigureAwait(false);
                        if (choice is not null) { await SendNativeVideoAsync(writer, displayState, streamController, requestedVideo, choice, cancellationToken).ConfigureAwait(false); continue; }
                        StatusChanged?.Invoke("El códec solicitado no está disponible. Se mantiene el vídeo JPEG adaptativo.");
                        _videoSettings = requestedVideo with { Codec = VideoCodec.Jpeg };
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                    catch (Exception error) { StatusChanged?.Invoke("Se usa vídeo JPEG: " + error.Message); _videoSettings = requestedVideo with { Codec = VideoCodec.Jpeg }; }
                }
            }
            var settings = streamController.GetSettings();
            if (!_videoVisible) { await Task.Delay(150, cancellationToken).ConfigureAwait(false); continue; }
            var frame = FrameCache.Capture(displayState.Bounds, settings);
            if (lastFrame is not null && frame.AsSpan().SequenceEqual(lastFrame) && Stopwatch.GetElapsedTime(lastSent).TotalSeconds < 2)
            { await Task.Delay(Math.Max(settings.IntervalMilliseconds, 100), cancellationToken).ConfigureAwait(false); continue; }
            lastFrame = frame; lastSent = Stopwatch.GetTimestamp();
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

    private async Task SendNativeVideoAsync(SessionWriter writer, SessionDisplayState display, AdaptiveStreamController controller, VideoSettings settings, EncoderChoice choice, CancellationToken cancellationToken)
    {
        var executable = await NativeVideoRuntime.EnsureAsync(cancellationToken).ConfigureAwait(false) ?? throw new IOException("El motor de vídeo no está preparado.");
        using var changed = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var subscription = VideoHub.Subscribe(executable, choice, display.Bounds, settings);
        _videoChange = changed; _nativeSubscription = subscription; subscription.Visible = _videoVisible;
        try
        {
            await writer.WriteJsonAsync(MessageType.VideoStart, subscription.Header, changed.Token).ConfigureAwait(false);
            StatusChanged?.Invoke($"Vídeo {choice.Codec} · {choice.Name} · {subscription.Header.Width}×{subscription.Header.Height} · objetivo {subscription.Header.FramesPerSecond} FPS.");
            await foreach (var bytes in subscription.Pipe.Reader.ReadAllAsync(changed.Token).ConfigureAwait(false))
            {
                if (!subscription.Visible) continue;
                var sequence = controller.RegisterFrame();
                var payload = new byte[8 + bytes.Length]; BinaryPrimitives.WriteInt64BigEndian(payload, sequence); bytes.CopyTo(payload, 8);
                await writer.WriteAsync(MessageType.VideoPacket, payload, changed.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_videoChange, changed)) { _videoChange = null; _nativeSubscription = null; } }
    }

    private async Task SendAudioAsync(SessionWriter writer, CancellationToken cancellationToken)
    {
        try
        {
            using var audio = AudioHub.Subscribe();
            await writer.WriteJsonAsync(MessageType.AudioFormat, audio.Format, cancellationToken);
            await foreach (var chunk in audio.Reader.ReadAllAsync(cancellationToken))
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
                    var pointer = RemoteProtocol.ReadJson<PointerCommand>(message);
                    if (permissions.ViewScreen && double.IsFinite(pointer.X) && double.IsFinite(pointer.Y) && Stopwatch.GetElapsedTime(_lastCursorTimestamp).TotalMilliseconds >= 40)
                    {
                        _lastCursorTimestamp = Stopwatch.GetTimestamp();
                        var desktop = DesktopFrameSource.GetVirtualBounds();
                        var selected = displayState.Bounds;
                        var x = (selected.Left - desktop.Left + Math.Clamp(pointer.X, 0, 1) * selected.Width) / desktop.Width;
                        var y = (selected.Top - desktop.Top + Math.Clamp(pointer.Y, 0, 1) * selected.Height) / desktop.Height;
                        CursorMoved?.Invoke(new(PeerId, PeerName, CursorColors.For(PeerId), x, y));
                    }
                    if (permissions.ControlInput)
                    {
                        InputState.Apply(PeerId, pointer, displayState.Bounds);
                    }
                    break;
                case MessageType.DesktopCommand:
                    var desktopCommand = RemoteProtocol.ReadJson<DesktopCommandMessage>(message);
                    var desktopResult = permissions.ControlInput && DesktopCommandRequested is not null
                        ? await DesktopCommandRequested(PeerId, desktopCommand).ConfigureAwait(false)
                        : new SystemCommandResponse(desktopCommand.CommandId, false, "El anfitrión no permite esta operación.");
                    await writer.WriteJsonAsync(MessageType.SystemCommandResponse, desktopResult, cancellationToken).ConfigureAwait(false);
                    break;
                case MessageType.ReleaseInput:
                    InputState.Release(PeerId);
                    break;
                case MessageType.Key:
                    if (permissions.ControlInput)
                    {
                        InputState.Apply(PeerId, RemoteProtocol.ReadJson<KeyCommand>(message));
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
                        ChatReceived?.Invoke(chat with { Sender = PeerName, SenderId = PeerId, Text = LimitText(chat.Text, 4000), SentAt = DateTimeOffset.UtcNow });
                    }
                    break;
                case MessageType.VideoSubscription:
                    var wasVisible = _videoVisible;
                    _videoVisible = RemoteProtocol.ReadJson<VideoSubscriptionMessage>(message).Visible;
                    if (_nativeSubscription is { } video) video.Visible = _videoVisible;
                    if (_videoVisible && !wasVisible) _videoChange?.Cancel();
                    break;
                case MessageType.VideoSettingsSelect:
                    if (permissions.ViewScreen)
                    {
                        _videoSettings = RemoteProtocol.ReadJson<VideoSettings>(message).Validated();
                        _videoChange?.Cancel();
                    }
                    break;
                case MessageType.DirectoryRequest:
                    if (permissions.Files)
                    {
                        var request = RemoteProtocol.ReadJson<DirectoryRequest>(message);
                        var listing = request.DropPoint is { } point
                            ? new DirectoryResponse(request.RequestId, await ExplorerDropFolder.ResolveAsync(point, cancellationToken).ConfigureAwait(false) ?? "", null, [])
                            : await Task.Run(() => RemoteFiles.List(request), cancellationToken).ConfigureAwait(false);
                        await writer.WriteJsonAsync(MessageType.DirectoryResponse, listing, cancellationToken).ConfigureAwait(false);
                    }
                    break;
                case MessageType.FileDownloadRequest:
                    if (permissions.Files)
                    {
                        var request = RemoteProtocol.ReadJson<FileDownloadRequest>(message);
                        _ = Task.Run(async () =>
                        {
                            try { if (Directory.Exists(request.Path)) await transfers.SendDirectoryAsync(request.Path, downloadRequestId: request.RequestId); else await transfers.SendFileAsync(request.Path, downloadRequestId: request.RequestId); }
                            catch (Exception error)
                            {
                                StatusChanged?.Invoke("No se pudo enviar el archivo solicitado: " + error.Message);
                                try { await writer.WriteJsonAsync(MessageType.FileRequestError, new FileRequestError(request.RequestId, error.Message), cancellationToken).ConfigureAwait(false); }
                                catch (Exception failure) when (failure is IOException or OperationCanceledException or ObjectDisposedException) { }
                            }
                        }, cancellationToken);
                    }
                    break;
                case MessageType.DisplaySelect:
                    if (permissions.ViewScreen && displayState.Select(RemoteProtocol.ReadJson<DisplaySelectMessage>(message).DisplayId))
                    {
                        var selected = displayState.Displays.First(item => item.Id == displayState.SelectedId);
                        StatusChanged?.Invoke($"El visor seleccionó {selected.Name} ({selected.Width}×{selected.Height}).");
                        _videoChange?.Cancel();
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
