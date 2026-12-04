using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace ReaRemote;

// One listener, one identity and shared capture resources. Every authenticated
// participant owns its writer, permissions, file transfers and cancellation.
internal sealed class RemoteHost : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly IPAddress _bindAddress;
    private readonly ConcurrentDictionary<string, RemoteHostConnection> _connections = new();
    private readonly ConcurrentDictionary<string, Task> _tasks = new();
    private readonly SharedFrameCache _frames = new();
    private readonly AuthenticationThrottle _authentication = new();
    private readonly SharedAudioHub _audio = new();
    private readonly SharedInputState _input = new();
    private readonly NativeVideoHub _videoHub;
    private CancellationTokenSource? _stop;
    private TcpListener? _listener;
    private SessionIdentity? _identity;
    private Task? _acceptLoop;
    private bool _pausedForUpdate;
    private RemoteHostConnection? _legacyRelay;
    private int _controllers;
    public bool LockOnLastDisconnect { get; set; }
    internal Action LockDesktop { get; set; } = () => WindowsDesktop.Lock();
    public RemoteHost(IPAddress? bindAddress = null, bool testVideo = false) { _bindAddress = bindAddress ?? IPAddress.Any; _videoHub = new(testVideo); }
    public Func<ConnectionRequest, Task<bool>>? ConsentRequested { get; set; }
    public Func<ConnectionRequest, Task<ConnectionConsentDecision>>? ConsentDecisionRequested { get; set; }
    public Func<FileOffer, Task<FileReceiveChoice>>? FileOffered { get; set; }
    public Func<string?, bool> InvitationValidator { get; set; } = InvitationStore.TryConsume;
    public Func<string?, string?, bool> UnattendedValidator { get; set; } = UnattendedAccessStore.Verify;
    public Func<PasswordRegistration?> PasswordRegistrationProvider { get; set; } = UnattendedAccessStore.GetPasswordRegistration;
    public Func<string?, SessionPermissions?> PermissionsForController { get; set; } = ControllerPermissionStore.Default.GetPermissions;
    public event Action<AuthorizedController>? ControllerAuthorized;
    public event Action<string>? NetworkProbeReceived;
    public Func<IPAddress, CancellationToken, Task<IReadOnlyList<LocalDeviceEndpoint>>>? LocalDirectoryProvider { get; set; }
    public Func<IPAddress, string, string, CancellationToken, Task<LocalDeviceEndpoint?>>? LocalBridgeResolver { get; set; }
    public Func<string?, bool> ClientCertificateAllowed { get; set; } = ControllerTrustStore.IsAllowed;
    public Func<string, DesktopCommandMessage, Task<SystemCommandResponse>>? DesktopCommandRequested { get; set; }
    public event Action<string>? StatusChanged;
    public event Action<bool, string>? SessionActivityChanged;
    public event Action<string>? ClipboardTextReceived;
    public event Action<ChatMessage>? ChatReceived;
    public event Action<ConnectionHistoryEntry>? AuditEvent;
    public event Action<ParticipantsMessage>? ParticipantsChanged;
    public event Action<CursorPresenceMessage>? CursorMoved;
    public event Action<TransferProgress>? TransferProgressChanged;
    public event Action<string>? FileSaved;
    public bool EnableAudio { get; set; } = true;
    public bool LocalNetworkOnly { get; set; } = true;
    public string DisplayName { get; set; } = Environment.MachineName;
    public int MaximumParticipants { get; set; } = 8;
    public SessionPermissions DefaultPermissions { get; set; } = SessionPermissions.All;
    public SessionPermissions CurrentPermissions
    {
        get
        {
            var permissions = Active.Select(c => c.CurrentPermissions).ToArray();
            return new(permissions.Any(p => p.ViewScreen), permissions.Any(p => p.ControlInput), permissions.Any(p => p.Audio), permissions.Any(p => p.Clipboard), permissions.Any(p => p.Files), permissions.Any(p => p.Chat), permissions.Any(p => p.Restart));
        }
    }
    public bool IsRunning => _stop is not null || _legacyRelay?.IsRunning == true;
    public bool HasActiveSession => _connections.Values.Any(c => c.HasActiveSession) || _legacyRelay?.HasActiveSession == true;
    public int BridgeConnections => _connections.Values.Count(c => c.IsBridging);
    public bool IsBusy { get { lock (_gate) return !_connections.IsEmpty || _legacyRelay?.IsBusy == true; } }
    public string SessionCode => _identity?.Code ?? PersistentDeviceIdentity.Code;
    public string Fingerprint => _identity?.Fingerprint ?? _legacyRelay?.Fingerprint ?? string.Empty;
    public int Port { get; private set; }
    public string Mode { get; private set; } = string.Empty;
    private RemoteHostConnection[] Active => _connections.Values.Where(c => c.HasActiveSession).Concat(_legacyRelay?.HasActiveSession == true ? new[] { _legacyRelay } : []).ToArray();
    public IReadOnlyList<Participant> Participants => Active.Select(c => c.Participant).ToArray();

    public bool TryPauseForUpdate()
    {
        lock (_gate)
        {
            if (IsBusy) return false;
            _pausedForUpdate = true;
            return true;
        }
    }

    public Task StartAsync(int port)
    {
        if (IsRunning) throw new InvalidOperationException("El anfitrión ya está iniciado.");
        _identity = SessionIdentity.Create();
        _stop = new CancellationTokenSource();
        _pausedForUpdate = false;
        _listener = new TcpListener(_bindAddress, port);
        _listener.Start(16);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Mode = "local";
        _acceptLoop = AcceptAsync(_stop.Token);
        StatusChanged?.Invoke("Disponible en la red local por código.");
        return Task.CompletedTask;
    }

    private RemoteHostConnection CreateConnection(string id)
    {
        var connection = new RemoteHostConnection
        {
            PeerId = id, HostName = DisplayName, EnableAudio = EnableAudio, LocalDirectoryProvider = LocalDirectoryProvider, LocalDirectoryPort = Port, LocalBridgeResolver = LocalBridgeResolver,
            DefaultPermissions = DefaultPermissions, ConsentRequested = ConsentRequested, ConsentDecisionRequested = ConsentDecisionRequested,
            FileOffered = FileOffered, InvitationValidator = InvitationValidator,
            UnattendedValidator = UnattendedValidator, PasswordRegistrationProvider = PasswordRegistrationProvider, FrameCache = _frames,
            PermissionsForController = PermissionsForController,
            AudioHub = _audio, Authentication = _authentication, InputState = _input, VideoHub = _videoHub, ClientCertificateAllowed = ClientCertificateAllowed, DesktopCommandRequested = DesktopCommandRequested
        };
        connection.StatusChanged += message => StatusChanged?.Invoke(message);
        connection.ControllerAuthorized += controller => ControllerAuthorized?.Invoke(controller);
        connection.NetworkProbeReceived += endpoint => NetworkProbeReceived?.Invoke(endpoint);
        connection.ClipboardTextReceived += text => ClipboardTextReceived?.Invoke(text);
        connection.AuditEvent += entry => AuditEvent?.Invoke(entry);
        connection.TransferProgressChanged += progress => TransferProgressChanged?.Invoke(progress);
        connection.FileSaved += path => FileSaved?.Invoke(path);
        connection.SessionActivityChanged += (_, _) => _ = PublishParticipantsAsync();
        connection.ChatReceived += message =>
        {
            ChatReceived?.Invoke(message);
            _ = BroadcastAsync(MessageType.ChatText, message, c => c.PeerId != id && c.CurrentPermissions.Chat);
        };
        connection.CursorMoved += cursor =>
        {
            CursorMoved?.Invoke(cursor);
            _ = BroadcastAsync(MessageType.CursorPresence, cursor, c => c.CurrentPermissions.ViewScreen);
        };
        return connection;
    }

    private async Task AcceptAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                if (LocalNetworkOnly && (client.Client.RemoteEndPoint is not IPEndPoint peer || !LocalDiscovery.IsLocalAddress(peer.Address))) { client.Dispose(); continue; }
                var id = Guid.NewGuid().ToString("N");
                RemoteHostConnection connection;
                lock (_gate)
                {
                    if (_pausedForUpdate || _connections.Count >= Math.Clamp(MaximumParticipants, 1, 16)) { client.Dispose(); continue; }
                    connection = CreateConnection(id);
                    _connections[id] = connection;
                }
                client.NoDelay = true;
                var accepted = client;
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _tasks[id] = done.Task;
                _ = Task.Run(async () =>
                {
                    try { await connection.RunAcceptedAsync(accepted, cancellationToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    catch (Exception exception) { StatusChanged?.Invoke("Conexión finalizada: " + exception.Message); }
                    finally
                    {
                        _connections.TryRemove(id, out _);
                        await connection.DisposeAsync().ConfigureAwait(false);
                        await PublishParticipantsAsync().ConfigureAwait(false);
                        done.TrySetResult();
                        _tasks.TryRemove(id, out _);
                    }
                });
                client = null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (SocketException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception exception) { StatusChanged?.Invoke("No se pudo recibir una conexión: " + exception.Message); }
            finally { client?.Dispose(); }
        }
    }

    private async Task PublishParticipantsAsync()
    {
        var roster = new ParticipantsMessage(Participants);
        var controllers = Active.Count(c => c.CurrentPermissions.ControlInput);
        var previous = Interlocked.Exchange(ref _controllers, controllers);
        if (LockOnLastDisconnect && previous > 0 && controllers == 0) LockDesktop();
        ParticipantsChanged?.Invoke(roster);
        SessionActivityChanged?.Invoke(roster.Participants.Count > 0,
            roster.Participants.Count > 0 ? $"{roster.Participants.Count} participante(s): {string.Join(", ", roster.Participants.Select(p => p.Name))}" : "Disponible en esta red");
        await BroadcastAsync(MessageType.Participants, roster, _ => true).ConfigureAwait(false);
    }

    private Task BroadcastAsync<T>(MessageType type, T message, Func<RemoteHostConnection, bool> predicate)
        => Task.WhenAll(Active.Where(predicate).Select(async c =>
        {
            try { if (type == MessageType.CursorPresence) await c.SendPresenceAsync(type, message).ConfigureAwait(false); else await c.SendJsonAsync(type, message).ConfigureAwait(false); }
            catch (Exception exception) when (exception is OperationCanceledException or System.IO.IOException or ObjectDisposedException or InvalidOperationException) { }
        }));

    public Task SendChatAsync(string text)
    {
        var message = new ChatMessage(DisplayName, text[..Math.Min(text.Length, 4000)], DateTimeOffset.UtcNow, "host");
        ChatReceived?.Invoke(message);
        return BroadcastAsync(MessageType.ChatText, message, c => c.CurrentPermissions.Chat);
    }
    public Task SendClipboardTextAsync(string text) => BroadcastAsync(MessageType.ClipboardText, new ClipboardTextMessage(text), c => c.CurrentPermissions.Clipboard);
    public Task SendFileAsync(string path) => Task.WhenAll(Active.Where(c => c.CurrentPermissions.Files).Select(c => c.SendFileAsync(path)));
    public Task SendDirectoryAsync(string path) => Task.WhenAll(Active.Where(c => c.CurrentPermissions.Files).Select(c => c.SendDirectoryAsync(path)));
    public Task SendToParticipantAsync(string id, string path)
    {
        var peer = Active.FirstOrDefault(c => c.PeerId == id && c.CurrentPermissions.Files) ?? throw new InvalidOperationException("El participante no tiene una sesión activa con permiso de archivos.");
        return System.IO.Directory.Exists(path) ? peer.SendDirectoryAsync(path) : peer.SendFileAsync(path);
    }
    public Task CancelTransferAsync(Guid id) => Task.WhenAll(Active.Select(c => c.CancelTransferAsync(id)));
    public Task DisconnectAsync(string id) => _connections.TryGetValue(id, out var connection) ? connection.StopAsync() : Task.CompletedTask;
    public Task EnforceClientTrustAsync() => Task.WhenAll(Active.Where(c => !ClientCertificateAllowed(c.ControllerFingerprint)).Select(c => c.StopAsync()));
    public Task BroadcastCursorAsync(CursorPresenceMessage cursor) => BroadcastAsync(MessageType.CursorPresence, cursor, c => c.CurrentPermissions.ViewScreen);
    public async Task StartRelayAsync(Uri uri, string? token = null)
    {
        if (IsRunning) throw new InvalidOperationException("El anfitrión ya está iniciado.");
        _legacyRelay = CreateConnection(Guid.NewGuid().ToString("N"));
        await _legacyRelay.StartRelayAsync(uri, token).ConfigureAwait(false);
        Mode = "relay";
    }
    public async Task StopAsync()
    {
        var stop = _stop;
        if (stop is null && _legacyRelay is null) return;
        stop?.Cancel();
        _listener?.Stop();
        if (_acceptLoop is not null) await _acceptLoop.ConfigureAwait(false);
        await Task.WhenAll(_connections.Values.Select(c => c.StopAsync())).ConfigureAwait(false);
        await Task.WhenAll(_tasks.Values).ConfigureAwait(false);
        if (_legacyRelay is not null) await _legacyRelay.DisposeAsync().ConfigureAwait(false);
        _legacyRelay = null;
        _audio.Stop();
        _frames.Dispose();
        _videoHub.Dispose();
        _identity?.Dispose(); _identity = null;
        _stop = null; _listener = null; _acceptLoop = null; stop?.Dispose();
        Port = 0; Mode = string.Empty;
        SessionActivityChanged?.Invoke(false, "Disponible cuando reanudes el acceso");
        StatusChanged?.Invoke("Anfitrión detenido.");
    }
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
