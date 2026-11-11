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
        return ConnectDirectAsync(endpoint.Address.ToString(), endpoint.Port, code, endpoint.Fingerprint, credentials, cancellationToken);
    }

    private async Task<HelloResponse> ConnectDirectAsync(string host, int port, string code, string? fingerprint, ConnectionCredentials? credentials, CancellationToken cancellationToken)
    {
        EnsureDisconnected();
        var client = new TcpClient { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            await client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            return await ConnectTransportAsync(client.GetStream(), client, code, fingerprint, credentials, timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();
            throw;
        }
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

    public Task SendPointerAsync(PointerCommand command) => GrantedPermissions.ControlInput ? SendJsonAsync(MessageType.Pointer, command) : Task.CompletedTask;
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
        var message = new ChatMessage(Environment.MachineName, LimitText(text, 4000), DateTimeOffset.UtcNow);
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

    public void SetMuted(bool muted) => _audioPlayer?.SetMuted(muted);

    private async Task<HelloResponse> ConnectTransportAsync(Stream transport, IDisposable owner, string code, string? relayFingerprint, ConnectionCredentials? credentials, CancellationToken timeoutToken)
    {
        var knownFingerprint = TrustedDeviceStore.GetFingerprint(code);
        var announcedFingerprint = relayFingerprint is null ? null : SessionIdentity.NormalizeFingerprint(relayFingerprint);
        if (knownFingerprint is not null && announcedFingerprint is not null && knownFingerprint != announcedFingerprint)
            throw new AuthenticationException("La identidad anunciada no coincide con la guardada para este equipo.");
        var trustedFingerprint = knownFingerprint ?? announcedFingerprint;
        string? observedFingerprint = null;

        var stream = new SslStream(transport, leaveInnerStreamOpen: false, (_, certificate, _, _) =>
        {
            if (certificate is null)
            {
                return false;
            }
            var actual = SessionIdentity.NormalizeFingerprint(certificate.GetCertHashString(HashAlgorithmName.SHA256));
            observedFingerprint = actual;
            return trustedFingerprint is null || string.Equals(actual, trustedFingerprint, StringComparison.Ordinal);
        });

        try
        {
            StatusChanged?.Invoke("Negociando TLS extremo a extremo…");
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "GallineroDesk Session",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, timeoutToken);
            if (observedFingerprint is null)
            {
                throw new AuthenticationException("No se pudo leer la identidad TLS del equipo remoto.");
            }
            StatusChanged?.Invoke("TLS extremo a extremo establecido.");

            await RemoteProtocol.WriteJsonAsync(stream, MessageType.Hello,
                new HelloRequest(
                    code,
                    Environment.MachineName,
                    credentials?.InvitationToken,
                    credentials?.UnattendedPassword,
                    credentials?.TotpCode,
                    credentials?.RequestedPermissions ?? SessionPermissions.All,
                    PreferredPerformanceMode), timeoutToken);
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

            if (TrustedDeviceStore.VerifyOrTrust(code, observedFingerprint))
                StatusChanged?.Invoke($"Primera conexión: identidad segura guardada para el equipo {code}.");
            _stream = stream;
            _transportOwner = owner;
            _sessionCancellation = new CancellationTokenSource();
            _writer = new SessionWriter(stream);
            _audioPlayer = new RemoteAudioPlayer();
            GrantedPermissions = response.GrantedPermissions ?? new SessionPermissions();
            _fileTransfers = new FileTransferManager(_writer, _sessionCancellation.Token)
            {
                FileOffered = offer => GrantedPermissions.Files
                    ? FileOffered?.Invoke(offer) ?? Task.FromResult(new FileReceiveChoice(false, null, "Transferencias deshabilitadas."))
                    : Task.FromResult(new FileReceiveChoice(false, null, "La sesión no tiene permiso para transferir archivos."))
            };
            _fileTransfers.StatusChanged += message => StatusChanged?.Invoke(message);
            RemoteWidth = response.VirtualWidth;
            RemoteHeight = response.VirtualHeight;
            _readerLoop = ReadMessagesAsync(stream, _sessionCancellation.Token);
            ConnectionStateChanged?.Invoke(true, response.Message);
            return response;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private void EnsureDisconnected()
    {
        if (IsConnected)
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
        await CloseTransportAsync();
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
                if (_fileTransfers is not null && await _fileTransfers.HandleMessageAsync(message))
                {
                    continue;
                }
                switch (message.Type)
                {
                    case MessageType.Frame:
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
                        PerformanceTelemetryReceived?.Invoke(RemoteProtocol.ReadJson<PerformanceTelemetryMessage>(message));
                        break;
                    case MessageType.SystemCommandResponse:
                        var response = RemoteProtocol.ReadJson<SystemCommandResponse>(message);
                        if (_pendingSystemCommands.TryGetValue(response.CommandId, out var completion))
                        {
                            completion.TrySetResult(response);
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
            await CloseTransportAsync();
            ConnectionStateChanged?.Invoke(false, closingMessage);
        }
    }

    private async Task CloseTransportAsync()
    {
        var cancellation = Interlocked.Exchange(ref _sessionCancellation, null);
        cancellation?.Cancel();
        var transfers = Interlocked.Exchange(ref _fileTransfers, null);
        if (transfers is not null)
        {
            await transfers.DisposeAsync();
        }
        Interlocked.Exchange(ref _writer, null)?.Dispose();
        Interlocked.Exchange(ref _stream, null)?.Dispose();
        Interlocked.Exchange(ref _transportOwner, null)?.Dispose();
        Interlocked.Exchange(ref _audioPlayer, null)?.Dispose();
        cancellation?.Dispose();
        foreach (var pending in _pendingSystemCommands.Values)
        {
            pending.TrySetCanceled();
        }
        _pendingSystemCommands.Clear();
        _pendingSystemCommands.Clear();
        _readerLoop = null;
        RemoteWidth = 0;
        RemoteHeight = 0;
        GrantedPermissions = new(false, false, false, false, false, false, false);
    }

    private static string LimitText(string? value, int maximumLength)
    {
        value ??= string.Empty;
        return value.Length <= maximumLength ? value : value[..maximumLength];
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);
}
