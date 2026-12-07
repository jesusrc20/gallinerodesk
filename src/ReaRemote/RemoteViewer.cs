using System.IO;
using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Buffers.Binary;

namespace ReaRemote;

internal sealed class RemoteViewer : IAsyncDisposable
{
    private CancellationTokenSource? _sessionCancellation;
    private IDisposable? _transportOwner;
    private SslStream? _stream;
    private SessionWriter? _writer;
    private FileTransferManager? _fileTransfers;
    private Task? _readerLoop;
    private RemoteAudioPlayer? _audioPlayer;
    private DemoSession? _demo;
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<SystemCommandResponse>> _pendingSystemCommands = new();
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<DirectoryResponse>> _pendingDirectories = new();
    private readonly ConcurrentDictionary<Guid, string> _downloadDestinations = new();
    private readonly SemaphoreSlim _closingGate = new(1, 1);
    private int _connecting;
    public HostTrustStore HostTrust { get; init; } = TrustedDeviceStore.Default;
    public string DisplayName { get; set; } = Environment.MachineName;
    public string? PeerId { get; private set; }
    public string? HostName { get; private set; }
    public int ProtocolVersion { get; private set; }
    public string? MacAddress { get; private set; }
    public bool UsingLocalBridge { get; private set; }
    public VideoSettings? PreferredVideoSettings { get; set; }
    public VideoHeader? ActiveVideo { get; private set; }
    public event Action<DecodedVideoFrame>? VideoFrameReceived;
    private NativeVideoDecoder? _videoDecoder;
    private long _lastNativeAck;
    private long _receivedBytes, _decodedFrames, _presentedFrames;
    private long _lastMetricsTime = Environment.TickCount64, _lastMetricsBytes, _lastMetricsDecoded, _lastMetricsPresented;
    private double _roundTrip;
    public void FrameDecoded() => Interlocked.Increment(ref _decodedFrames);
    public void FramePresented() => Interlocked.Increment(ref _presentedFrames);
    public VideoStatistics ReadStatistics()
    {
        var now = Environment.TickCount64; var seconds = Math.Max(.001, (now - _lastMetricsTime) / 1000d);
        var bytes = Interlocked.Read(ref _receivedBytes); var decoded = Interlocked.Read(ref _decodedFrames); var shown = Interlocked.Read(ref _presentedFrames);
        var result = new VideoStatistics(Math.Max(0, bytes - _lastMetricsBytes) * 8 / seconds / 1_000_000, Math.Max(0, decoded - _lastMetricsDecoded) / seconds, Math.Max(0, shown - _lastMetricsPresented) / seconds, _roundTrip);
        _lastMetricsTime = now; _lastMetricsBytes = bytes; _lastMetricsDecoded = decoded; _lastMetricsPresented = shown;
        return result;
    }
    public event Action<TransferProgress>? TransferProgressChanged;
    public event Action<string>? FileSaved;
    public Task CancelTransferAsync(Guid id) => _fileTransfers?.CancelAsync(id) ?? Task.CompletedTask;
    public event Action<ParticipantsMessage>? ParticipantsChanged;
    public event Action<CursorPresenceMessage>? CursorMoved;

    public event Action<byte[]>? FrameReceived;
    public event Action<bool, string>? ConnectionStateChanged;
    public event Action<string>? StatusChanged;
    public event Action<string>? ClipboardTextReceived;
    public event Action<ChatMessage>? ChatReceived;
    public event Action<DisplayListMessage>? DisplayListReceived;
    public event Action<PerformanceTelemetryMessage>? PerformanceTelemetryReceived;
    public Func<FileOffer, Task<FileReceiveChoice>>? FileOffered { get; set; }

    public bool IsConnected => _stream is not null || _demo is not null;
    public bool IsDemo => _demo is not null;
    internal DemoDesktopSnapshot? DemoSnapshot => _demo?.Snapshot;
    public int RemoteWidth { get; private set; }
    public int RemoteHeight { get; private set; }
    public SessionPermissions GrantedPermissions { get; private set; } = new(false, false, false, false, false, false, false);
    public PerformanceMode PreferredPerformanceMode { get; set; } = PerformanceMode.Balanced;

    public Task<HelloResponse> StartDemoAsync()
    {
        EnsureDisconnected();
        var demo = new DemoSession(PreferredPerformanceMode);
        demo.FrameReceived += frame => FrameReceived?.Invoke(frame);
        demo.TelemetryReceived += telemetry => PerformanceTelemetryReceived?.Invoke(telemetry);
        demo.ChatReceived += chat => ChatReceived?.Invoke(chat);
        demo.StatusChanged += status => StatusChanged?.Invoke(status);
        _demo = demo;
        RemoteWidth = DemoSession.Width;
        RemoteHeight = DemoSession.Height;
        GrantedPermissions = SessionPermissions.All with { Audio = false, Clipboard = false };
        var response = new HelloResponse(true, "DEMO · conectado a PC de prueba. No hay conexión a otro equipo.", RemoteWidth, RemoteHeight, 24, GrantedPermissions, "simulación local");
        ConnectionStateChanged?.Invoke(true, response.Message);
        DisplayListReceived?.Invoke(DemoSession.Displays());
        ChatReceived?.Invoke(new ChatMessage("Lucía · asistente simulado", "¡Hola! Soy el contacto ficticio de esta demo. Escribe un mensaje para probar el chat.", DateTimeOffset.UtcNow));
        demo.Start();
        return Task.FromResult(response);
    }

    public void SetDemoNetwork(DemoNetworkCondition condition) => _demo?.SetNetwork(condition);
    public void SetDemoControl(bool allowed) => GrantedPermissions = IsDemo ? GrantedPermissions with { ControlInput = allowed } : GrantedPermissions;
    public Task SendDemoSampleAsync() => _demo?.SimulateTransferAsync("Documento de ejemplo.pdf") ?? Task.CompletedTask;
    public void PasteDemoSample() => _demo?.SetClipboard("Hola desde GallineroDesk. Este texto es de ejemplo y no usa tu portapapeles real.");
    public Task RestartDemoAsync() => _demo?.RestartAsync() ?? Task.CompletedTask;

    public Task<HelloResponse> ConnectAsync(string host, int port, string code)
        => ConnectAsync(host, port, code, null);

    public async Task<HelloResponse> ConnectAsync(string host, int port, string code, ConnectionCredentials? credentials)
        => await ConnectDirectAsync(host, port, code, null, credentials, CancellationToken.None).ConfigureAwait(false);

    public Task<HelloResponse> ConnectDiscoveredAsync(LocalDeviceEndpoint endpoint, string code, ConnectionCredentials? credentials, CancellationToken cancellationToken)
    {
        if (endpoint.Code != code) throw new InvalidDataException("El código descubierto no coincide con el solicitado.");
        return ConnectDirectAsync(endpoint.Address.ToString(), endpoint.Port, code, endpoint.Fingerprint, credentials, cancellationToken, endpoint);
    }

    private async Task<HelloResponse> ConnectDirectAsync(string host, int port, string code, string? fingerprint, ConnectionCredentials? credentials, CancellationToken cancellationToken, LocalDeviceEndpoint? discovered = null)
    {
        EnsureDisconnected();
        if (Interlocked.CompareExchange(ref _connecting, 1, 0) != 0) throw new InvalidOperationException("Ya hay una conexión en curso.");
        LocalTransport? transport = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            if (discovered is not null) transport = await LocalBridge.OpenAsync(discovered, timeout.Token).ConfigureAwait(false);
            else
            {
                var client = new TcpClient { NoDelay = true };
                try { await client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false); }
                catch { client.Dispose(); throw; }
                transport = new(client.GetStream(), client, false);
            }
            UsingLocalBridge = transport.Bridged;
            if (UsingLocalBridge) StatusChanged?.Invoke("Conectando mediante un enlace de tu red local…");
            var response = await ConnectTransportAsync(transport.Stream, transport, code, fingerprint, credentials, timeout.Token).ConfigureAwait(false);
            if (!response.Accepted) UsingLocalBridge = false;
            return response;
        }
        catch
        {
            UsingLocalBridge = false; transport?.Dispose();
            throw;
        }
        finally { Volatile.Write(ref _connecting, 0); }
    }

    public Task<HelloResponse> ConnectRelayAsync(Uri relayBaseUri, string code)
        => ConnectRelayAsync(relayBaseUri, null, code, null);

    public Task<HelloResponse> ConnectRelayAsync(Uri relayBaseUri, string? token, string code)
        => ConnectRelayAsync(relayBaseUri, token, code, null);

    public async Task<HelloResponse> ConnectRelayAsync(Uri relayBaseUri, string? token, string code, ConnectionCredentials? credentials)
    {
        EnsureDisconnected();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var socket = await RelayConnector.OpenAsync(relayBaseUri, token, timeout.Token);
        try
        {
            await RelayConnector.SendJoinAsync(socket, "viewer", code, timeout.Token);
            var paired = await RelayConnector.ReceiveStatusAsync(socket, timeout.Token);
            if (!string.Equals(paired.Status, "paired", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(paired.Message);
            }
            StatusChanged?.Invoke($"Relay emparejado con {paired.Peer ?? "anfitrión autenticado"}.");
            if (string.IsNullOrWhiteSpace(paired.Fingerprint))
            {
                throw new InvalidDataException("El relay no proporcionó la identidad TLS del equipo remoto.");
            }
            return await ConnectTransportAsync(new WebSocketStream(socket), socket, code, paired.Fingerprint, credentials, timeout.Token);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public Task SendPointerAsync(PointerCommand command) => GrantedPermissions.ControlInput || (GrantedPermissions.ViewScreen && command.Action == PointerAction.Move) ? SendJsonAsync(MessageType.Pointer, command) : Task.CompletedTask;
    public Task SendKeyAsync(KeyCommand command) => GrantedPermissions.ControlInput ? SendJsonAsync(MessageType.Key, command) : Task.CompletedTask;
    public Task SendClipboardTextAsync(string text) => GrantedPermissions.Clipboard
        ? SendJsonAsync(MessageType.ClipboardText, new ClipboardTextMessage(LimitText(text, 1_000_000)))
        : Task.CompletedTask;
    public Task SelectDisplayAsync(string displayId) => GrantedPermissions.ViewScreen
        ? SendJsonAsync(MessageType.DisplaySelect, new DisplaySelectMessage(displayId))
        : Task.CompletedTask;
    public Task SetPerformanceModeAsync(PerformanceMode mode)
    {
        PreferredPerformanceMode = Enum.IsDefined(mode) ? mode : PerformanceMode.Balanced;
        return GrantedPermissions.ViewScreen
            ? SendJsonAsync(MessageType.PerformanceModeSelect, new PerformanceModeSelectMessage(PreferredPerformanceMode))
            : Task.CompletedTask;
    }

    public Task SendChatAsync(string text)
    {
        if (!GrantedPermissions.Chat)
        {
            throw new InvalidOperationException("La sesión no tiene permiso para usar el chat.");
        }
        var message = new ChatMessage(DisplayName, LimitText(text, 4000), DateTimeOffset.UtcNow, PeerId);
        ChatReceived?.Invoke(message);
        return SendJsonAsync(MessageType.ChatText, message);
    }

    public Task SendFileAsync(string path)
    {
        if (!GrantedPermissions.Files)
        {
            throw new InvalidOperationException("La sesión no tiene permiso para transferir archivos.");
        }
        if (_demo is { } demo) return demo.SimulateTransferAsync(Path.GetFileName(path));
        var transfers = _fileTransfers ?? throw new InvalidOperationException("No hay una sesión remota activa.");
        return transfers.SendFileAsync(path);
    }

    public Task SendDirectoryAsync(string path)
    {
        if (!GrantedPermissions.Files)
        {
            throw new InvalidOperationException("La sesión no tiene permiso para transferir carpetas.");
        }
        if (_demo is { } demo) return demo.SimulateTransferAsync(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) + " (carpeta)");
        var transfers = _fileTransfers ?? throw new InvalidOperationException("No hay una sesión remota activa.");
        return transfers.SendDirectoryAsync(path);
    }

    public async Task<SystemCommandResponse> SendSystemCommandAsync(RemoteSystemAction action)
    {
        if (_demo is { } demo)
        {
            await demo.RestartAsync();
            return new SystemCommandResponse(Guid.NewGuid(), true, "DEMO · reinicio simulado completado.");
        }
        if (!GrantedPermissions.Restart)
        {
            return new SystemCommandResponse(Guid.Empty, false, "La sesión no tiene permiso para reiniciar el equipo.");
        }
        var command = new SystemCommandMessage(Guid.NewGuid(), action);
        var completion = new TaskCompletionSource<SystemCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pendingSystemCommands.TryAdd(command.CommandId, completion))
        {
            throw new InvalidOperationException("No se pudo registrar el comando remoto.");
        }
        try
        {
            await SendJsonAsync(MessageType.SystemCommand, command);
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            _pendingSystemCommands.TryRemove(command.CommandId, out _);
        }
    }

    public async Task<SystemCommandResponse> SendDesktopCommandAsync(DesktopAction action)
    {
        if (!GrantedPermissions.ControlInput || ProtocolVersion < 2) return new(Guid.Empty, false, "Se necesita permiso de control y GallineroDesk 0.12 en el anfitrión.");
        var command = new DesktopCommandMessage(Guid.NewGuid(), action);
        var completion = new TaskCompletionSource<SystemCommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingSystemCommands[command.CommandId] = completion;
        try { await SendJsonAsync(MessageType.DesktopCommand, command); return await completion.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        finally { _pendingSystemCommands.TryRemove(command.CommandId, out _); }
    }
    public void SetMuted(bool muted) => _audioPlayer?.SetMuted(muted);
    public Task ReleaseInputAsync() => IsConnected && ProtocolVersion >= 2 ? SendJsonAsync(MessageType.ReleaseInput, new { }) : Task.CompletedTask;
    public Task SetVideoVisibleAsync(bool visible) => IsConnected ? SendJsonAsync(MessageType.VideoSubscription, new VideoSubscriptionMessage(visible)) : Task.CompletedTask;
    public Task SetVideoSettingsAsync(VideoSettings settings)
    { PreferredVideoSettings = settings.Validated(); return IsConnected ? SendJsonAsync(MessageType.VideoSettingsSelect, PreferredVideoSettings) : Task.CompletedTask; }
    public async Task<DirectoryResponse> ListDirectoryAsync(string? path, CancellationToken cancellationToken = default)
        => await QueryDirectoryAsync(new DirectoryRequest(Guid.NewGuid(), path), cancellationToken).ConfigureAwait(false);
    public async Task<string?> ResolveDropFolderAsync(ExplorerDropPoint point, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        var result = await QueryDirectoryAsync(new DirectoryRequest(Guid.NewGuid(), null, point), timeout.Token).ConfigureAwait(false);
        return result.Error is null && !string.IsNullOrWhiteSpace(result.Path) ? result.Path : null;
    }
    private async Task<DirectoryResponse> QueryDirectoryAsync(DirectoryRequest request, CancellationToken cancellationToken)
    {
        if (!GrantedPermissions.Files) throw new InvalidOperationException("La sesión no tiene permiso de archivos.");
        var completion = new TaskCompletionSource<DirectoryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingDirectories[request.RequestId] = completion;
        try
        {
            await SendJsonAsync(MessageType.DirectoryRequest, request).ConfigureAwait(false);
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
        }
        finally { _pendingDirectories.TryRemove(request.RequestId, out _); }
    }
    public async Task RequestDownloadAsync(string path, string? localDirectory = null)
    {
        if (!GrantedPermissions.Files) throw new InvalidOperationException("La sesión no tiene permiso de archivos.");
        if (_downloadDestinations.Count >= 64) throw new InvalidOperationException("Hay demasiadas descargas pendientes.");
        var id = Guid.NewGuid();
        if (localDirectory is not null) _downloadDestinations[id] = Path.GetFullPath(localDirectory);
        try { await SendJsonAsync(MessageType.FileDownloadRequest, new FileDownloadRequest(id, path)); }
        catch { _downloadDestinations.TryRemove(id, out _); throw; }
    }
    public Task UploadAsync(string path, string directory) => _fileTransfers is { } transfers && GrantedPermissions.Files
        ? Directory.Exists(path) ? transfers.SendDirectoryAsync(path, directory) : transfers.SendFileAsync(path, directory)
        : throw new InvalidOperationException("No hay una sesión autorizada para archivos.");

    private async Task<HelloResponse> ConnectTransportAsync(Stream transport, IDisposable owner, string code, string? relayFingerprint, ConnectionCredentials? credentials, CancellationToken timeoutToken)
    {
        using var controllerCertificate = ControllerIdentity.CreateCertificate();
        var knownFingerprint = HostTrust.GetFingerprint(code);
        var announcedFingerprint = relayFingerprint is null ? null : SessionIdentity.NormalizeFingerprint(relayFingerprint);
        if (announcedFingerprint is not null && !UpdateClient.IsHash(announcedFingerprint)) throw new AuthenticationException("El anuncio del equipo no contiene una identidad TLS válida.");
        var trustedFingerprint = knownFingerprint ?? announcedFingerprint;
        var passwordAuthentication = !string.IsNullOrEmpty(credentials?.UnattendedPassword);
        string? observedFingerprint = null;

        var stream = new SslStream(transport, leaveInnerStreamOpen: false, (_, certificate, _, _) =>
        {
            if (certificate is null)
            {
                return false;
            }
            var actual = SessionIdentity.NormalizeFingerprint(certificate.GetCertHashString(HashAlgorithmName.SHA256));
            observedFingerprint = actual;
            // An unpinned transport can carry PAKE only. No password or session
            // data is sent until the peer proves the password and this TLS channel.
            return passwordAuthentication || trustedFingerprint is null || string.Equals(actual, trustedFingerprint, StringComparison.Ordinal);
        });

        try
        {
            StatusChanged?.Invoke("Negociando TLS extremo a extremo…");
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "GallineroDesk Session",
                ClientCertificates = new X509CertificateCollection { controllerCertificate },
                EnabledSslProtocols = passwordAuthentication ? SslProtocols.Tls12 : SslProtocols.Tls12 | SslProtocols.Tls13,
                AllowTlsResume = !passwordAuthentication,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, timeoutToken);
            if (observedFingerprint is null)
            {
                throw new AuthenticationException("No se pudo leer la identidad TLS del equipo remoto.");
            }
            StatusChanged?.Invoke("TLS extremo a extremo establecido.");
            if (!passwordAuthentication && knownFingerprint is not null && announcedFingerprint is not null && knownFingerprint != announcedFingerprint)
                StatusChanged?.Invoke("La identidad TLS guardada se verificó correctamente. Se descartó un anuncio de red desactualizado.");
            if (passwordAuthentication)
            {
                StatusChanged?.Invoke("Autenticando el equipo con tu contraseña…");
                try { await PasswordAuthentication.ClientAsync(stream, code, credentials!.UnattendedPassword!, timeoutToken).ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or CryptographicException or FormatException)
                { throw new AuthenticationException("No se pudo autenticar el equipo con esa contraseña. Comprueba la contraseña y actualiza ambas PCs a GallineroDesk 0.13 o posterior.", error); }
            }
            var videoSettings = await NativeVideoRuntime.EnsureAsync(timeoutToken).ConfigureAwait(false) is not null ? PreferredVideoSettings : new VideoSettings(VideoCodec.Jpeg);

            await RemoteProtocol.WriteJsonAsync(stream, MessageType.Hello,
                new HelloRequest(
                    code,
                    DisplayName,
                    credentials?.InvitationToken,
                    null,
                    credentials?.TotpCode,
                    credentials?.RequestedPermissions ?? SessionPermissions.All,
                    PreferredPerformanceMode, 3, videoSettings, PersistentDeviceIdentity.Code), timeoutToken);
            var responseMessage = await RemoteProtocol.ReadAsync(stream, timeoutToken);
            if (responseMessage is null || responseMessage.Type != MessageType.HelloResponse)
            {
                throw new InvalidDataException("El anfitrión no respondió correctamente.");
            }

            var response = RemoteProtocol.ReadJson<HelloResponse>(responseMessage);
            if (!response.Accepted)
            {
                stream.Dispose();
                owner.Dispose();
                return response;
            }

            timeoutToken.ThrowIfCancellationRequested();

            if (passwordAuthentication)
            {
                HostTrust.TrustPasswordAuthenticated(code, knownFingerprint, observedFingerprint);
                StatusChanged?.Invoke("Contraseña e identidad del equipo verificadas automáticamente.");
            }
            else if (HostTrust.VerifyOrTrust(code, observedFingerprint))
                StatusChanged?.Invoke($"Primera conexión: identidad segura guardada para el equipo {code}.");
            _stream = stream;
            _transportOwner = owner;
            _sessionCancellation = new CancellationTokenSource();
            _writer = new SessionWriter(stream);
            _audioPlayer = new RemoteAudioPlayer();
            GrantedPermissions = response.GrantedPermissions ?? new SessionPermissions();
            PeerId = response.PeerId;
            HostName = response.HostName;
            ProtocolVersion = response.ProtocolVersion;
            MacAddress = response.MacAddress;
            _fileTransfers = new FileTransferManager(_writer, _sessionCancellation.Token)
            {
                RequireReceipts = response.ProtocolVersion >= 2,
                FileOffered = offer => GrantedPermissions.Files
                    ? offer.DownloadRequestId is { } requestId && _downloadDestinations.TryRemove(requestId, out var target)
                        ? Task.FromResult(RemoteFiles.Receive(offer with { DestinationDirectory = null }, target))
                        : FileOffered?.Invoke(offer with { DestinationDirectory = null }) ?? Task.FromResult(new FileReceiveChoice(false, null, "Transferencias deshabilitadas."))
                    : Task.FromResult(new FileReceiveChoice(false, null, "La sesión no tiene permiso para transferir archivos."))
            };
            _fileTransfers.StatusChanged += message => StatusChanged?.Invoke(message);
            _fileTransfers.ProgressChanged += progress => TransferProgressChanged?.Invoke(progress with { Peer = HostName ?? "Equipo remoto" });
            _fileTransfers.FileSaved += path => FileSaved?.Invoke(path);
            RemoteWidth = response.VirtualWidth;
            RemoteHeight = response.VirtualHeight;
            _readerLoop = ReadMessagesAsync(stream, _sessionCancellation.Token);
            ConnectionStateChanged?.Invoke(true, response.Message);
            return response;
        }
        catch (Exception error)
        {
            stream.Dispose();
            if (ReferenceEquals(_stream, stream)) await CloseTransportAsync(stream).ConfigureAwait(false);
            if (!passwordAuthentication && error is AuthenticationException && knownFingerprint is not null && observedFingerprint is not null && knownFingerprint != observedFingerprint)
                throw new HostIdentityChangedException(code, knownFingerprint, observedFingerprint, error);
            throw;
        }
    }

    private void EnsureDisconnected()
    {
        if (IsConnected || _readerLoop is not null || Volatile.Read(ref _connecting) != 0)
        {
            throw new InvalidOperationException("Ya existe una conexión activa.");
        }
    }

    private async Task SendJsonAsync<T>(MessageType type, T command)
    {
        if (_demo is { } demo)
        {
            switch (command)
            {
                case PointerCommand pointer: demo.Apply(pointer); break;
                case KeyCommand key: demo.Apply(key); break;
                case DisplaySelectMessage display:
                    demo.SelectDisplay(display.DisplayId);
                    DisplayListReceived?.Invoke(DemoSession.Displays(display.DisplayId));
                    break;
                case PerformanceModeSelectMessage mode: demo.SetMode(mode.Mode); break;
                case ClipboardTextMessage clipboard: demo.SetClipboard(clipboard.Text); break;
                case ChatMessage chat: await demo.SendChatAsync(chat.Text); break;
            }
            return;
        }
        var writer = _writer;
        var cancellation = _sessionCancellation;
        if (writer is null || cancellation is null || cancellation.IsCancellationRequested)
        {
            return;
        }
        await writer.WriteJsonAsync(type, command, cancellation.Token);
    }

    public async Task DisconnectAsync()
    {
        var demo = Interlocked.Exchange(ref _demo, null);
        if (demo is not null)
        {
            await demo.DisposeAsync().ConfigureAwait(false);
            RemoteWidth = 0;
            RemoteHeight = 0;
            GrantedPermissions = new(false, false, false, false, false, false, false);
            ConnectionStateChanged?.Invoke(false, "Demostración finalizada. Puedes volver a iniciarla cuando quieras.");
            return;
        }
        var expectedStream = _stream;
        var writer = _writer;
        var cancellation = _sessionCancellation;
        var reader = _readerLoop;
        if (writer is not null && cancellation is not null && !cancellation.IsCancellationRequested)
        {
            try
            {
                using var disconnectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await writer.WriteAsync(MessageType.Disconnect, ReadOnlyMemory<byte>.Empty, disconnectTimeout.Token);
            }
            catch
            {
            }
            cancellation.Cancel();
            _stream?.Dispose();
            _transportOwner?.Dispose();
        }

        if (reader is not null && reader.Id != Task.CurrentId)
        {
            try
            {
                await reader;
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
        }
        await CloseTransportAsync(expectedStream);
    }

    private async Task ReadMessagesAsync(Stream stream, CancellationToken cancellationToken)
    {
        var closingMessage = "El anfitrión cerró la conexión.";
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var message = await RemoteProtocol.ReadAsync(stream, cancellationToken);
                if (message is null || message.Type == MessageType.Disconnect)
                {
                    break;
                }
                Interlocked.Add(ref _receivedBytes, message.Payload.Length + 5);
                if (_fileTransfers is not null && await _fileTransfers.HandleMessageAsync(message))
                {
                    continue;
                }
                switch (message.Type)
                {
                    case MessageType.Frame:
                        if (Interlocked.Exchange(ref _videoDecoder, null) is { } oldDecoder) await oldDecoder.DisposeAsync().ConfigureAwait(false);
                        ActiveVideo = null;
                        if (message.Payload.Length > sizeof(long) + 2 && !(message.Payload[0] == 0xFF && message.Payload[1] == 0xD8))
                        {
                            var sequence = BinaryPrimitives.ReadInt64BigEndian(message.Payload);
                            await SendJsonAsync(MessageType.FrameAcknowledgement, new FrameAcknowledgement(sequence));
                            FrameReceived?.Invoke(message.Payload[sizeof(long)..]);
                        }
                        else
                        {
                            FrameReceived?.Invoke(message.Payload);
                        }
                        break;
                    case MessageType.AudioFormat:
                        try
                        {
                            _audioPlayer?.Configure(RemoteProtocol.ReadJson<AudioFormatInfo>(message));
                            StatusChanged?.Invoke("Audio remoto activo.");
                        }
                        catch (Exception exception)
                        {
                            _audioPlayer?.Dispose();
                            _audioPlayer = null;
                            StatusChanged?.Invoke($"Audio remoto no disponible: {exception.Message}");
                        }
                        break;
                    case MessageType.AudioData:
                        try
                        {
                            _audioPlayer?.AddSamples(message.Payload);
                        }
                        catch (Exception exception)
                        {
                            StatusChanged?.Invoke($"Audio remoto interrumpido: {exception.Message}");
                        }
                        break;
                    case MessageType.ClipboardText:
                        ClipboardTextReceived?.Invoke(LimitText(RemoteProtocol.ReadJson<ClipboardTextMessage>(message).Text, 1_000_000));
                        break;
                    case MessageType.ChatText:
                        var chat = RemoteProtocol.ReadJson<ChatMessage>(message);
                        ChatReceived?.Invoke(chat with { Text = LimitText(chat.Text, 4000) });
                        break;
                    case MessageType.DisplayList:
                        DisplayListReceived?.Invoke(RemoteProtocol.ReadJson<DisplayListMessage>(message));
                        break;
                    case MessageType.PerformanceTelemetry:
                        var telemetry = RemoteProtocol.ReadJson<PerformanceTelemetryMessage>(message);
                        _roundTrip = telemetry.RoundTripMilliseconds;
                        PerformanceTelemetryReceived?.Invoke(telemetry);
                        break;
                    case MessageType.SystemCommandResponse:
                        var response = RemoteProtocol.ReadJson<SystemCommandResponse>(message);
                        if (_pendingSystemCommands.TryGetValue(response.CommandId, out var completion))
                        {
                            completion.TrySetResult(response);
                        }
                        break;
                    case MessageType.Participants:
                        ParticipantsChanged?.Invoke(RemoteProtocol.ReadJson<ParticipantsMessage>(message));
                        break;
                    case MessageType.CursorPresence:
                        CursorMoved?.Invoke(RemoteProtocol.ReadJson<CursorPresenceMessage>(message));
                        break;
                    case MessageType.DirectoryResponse:
                        var directory = RemoteProtocol.ReadJson<DirectoryResponse>(message);
                        if (_pendingDirectories.TryGetValue(directory.RequestId, out var directoryResult)) directoryResult.TrySetResult(directory);
                        break;
                    case MessageType.FileRequestError:
                        var error = RemoteProtocol.ReadJson<FileRequestError>(message);
                        _downloadDestinations.TryRemove(error.RequestId, out _);
                        StatusChanged?.Invoke("No se pudo descargar: " + error.Message);
                        TransferProgressChanged?.Invoke(new(error.RequestId, error.Message, 0, 0, "Recibiendo", "Error", Peer: HostName ?? "Equipo remoto"));
                        break;
                    case MessageType.VideoStart:
                        if (_videoDecoder is not null) await _videoDecoder.DisposeAsync().ConfigureAwait(false);
                        ActiveVideo = RemoteProtocol.ReadJson<VideoHeader>(message);
                        var executable = await NativeVideoRuntime.EnsureAsync(cancellationToken).ConfigureAwait(false) ?? throw new IOException("El motor de vídeo no está preparado.");
                        _videoDecoder = new NativeVideoDecoder(executable, ActiveVideo, frame =>
                        { FrameDecoded(); if (VideoFrameReceived is { } received) received(frame); else frame.Dispose(); });
                        StatusChanged?.Invoke($"{ActiveVideo.Codec} · {ActiveVideo.Encoder} · {ActiveVideo.Width}×{ActiveVideo.Height} · objetivo {ActiveVideo.FramesPerSecond} FPS");
                        break;
                    case MessageType.VideoPacket:
                        if (message.Payload.Length <= 8 || _videoDecoder is null) break;
                        try
                        {
                            await _videoDecoder.WriteAsync(message.Payload.AsSpan(8).ToArray(), cancellationToken).ConfigureAwait(false);
                            if (Environment.TickCount64 - _lastNativeAck > 500)
                            { _lastNativeAck = Environment.TickCount64; await SendJsonAsync(MessageType.FrameAcknowledgement, new FrameAcknowledgement(BinaryPrimitives.ReadInt64BigEndian(message.Payload))).ConfigureAwait(false); }
                        }
                        catch (IOException)
                        {
                            await _videoDecoder.DisposeAsync().ConfigureAwait(false); _videoDecoder = null;
                            await SetVideoSettingsAsync(new(VideoCodec.Jpeg)).ConfigureAwait(false);
                            StatusChanged?.Invoke("El decodificador no está disponible. Se solicitó vídeo JPEG adaptativo.");
                        }
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            closingMessage = "Conexión finalizada.";
        }
        catch (Exception exception)
        {
            closingMessage = $"Conexión interrumpida: {exception.Message}";
        }
        finally
        {
            await CloseTransportAsync((SslStream)stream);
            ConnectionStateChanged?.Invoke(false, closingMessage);
        }
    }

    private async Task CloseTransportAsync(SslStream? expected)
    {
        await _closingGate.WaitAsync().ConfigureAwait(false);
        try
        {
        if (!ReferenceEquals(expected, _stream)) return;
        var cancellation = Interlocked.Exchange(ref _sessionCancellation, null);
        cancellation?.Cancel();
        if (Interlocked.Exchange(ref _videoDecoder, null) is { } decoder) await decoder.DisposeAsync().ConfigureAwait(false);
        ActiveVideo = null;
        var transfers = Interlocked.Exchange(ref _fileTransfers, null);
        if (transfers is not null)
        {
            await transfers.DisposeAsync();
        }
        Interlocked.Exchange(ref _writer, null)?.Dispose();
        Interlocked.Exchange(ref _stream, null)?.Dispose();
        Interlocked.Exchange(ref _transportOwner, null)?.Dispose();
        UsingLocalBridge = false;
        Interlocked.Exchange(ref _audioPlayer, null)?.Dispose();
        cancellation?.Dispose();
        foreach (var pending in _pendingSystemCommands.Values)
        {
            pending.TrySetCanceled();
        }
        _pendingSystemCommands.Clear();
        foreach (var pending in _pendingDirectories.Values) pending.TrySetCanceled();
        _pendingDirectories.Clear();
        _downloadDestinations.Clear();
        _pendingSystemCommands.Clear();
        _readerLoop = null;
        RemoteWidth = 0;
        RemoteHeight = 0;
        GrantedPermissions = new(false, false, false, false, false, false, false);
        }
        finally { _closingGate.Release(); }
    }

    private static string LimitText(string? value, int maximumLength)
    {
        value ??= string.Empty;
        return value.Length <= maximumLength ? value : value[..maximumLength];
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);
}
