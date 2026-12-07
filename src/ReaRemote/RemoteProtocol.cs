using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace ReaRemote;

internal enum MessageType : byte
{
    Hello = 1,
    HelloResponse = 2,
    Frame = 3,
    Pointer = 4,
    Key = 5,
    Disconnect = 6,
    AudioFormat = 7,
    AudioData = 8,
    FileOffer = 9,
    FileDecision = 10,
    FileChunk = 11,
    FileComplete = 12,
    FileCancel = 13,
    ClipboardText = 14,
    ChatText = 15,
    DisplayList = 16,
    DisplaySelect = 17,
    SystemCommand = 18,
    SystemCommandResponse = 19,
    FrameAcknowledgement = 20,
    PerformanceModeSelect = 21,
    PerformanceTelemetry = 22,
    Participants = 23,
    CursorPresence = 24,
    DirectoryRequest = 25,
    DirectoryResponse = 26,
    FileDownloadRequest = 27,
    VideoSubscription = 28,
    FileReceipt = 29,
    FileRequestError = 30,
    VideoStart = 31,
    VideoPacket = 32,
    VideoSettingsSelect = 33,
    ReleaseInput = 34,
    DesktopCommand = 35,
    PasswordParameters = 36,
    PasswordChallenge = 37,
    PasswordProof = 38,
    PasswordConfirmed = 39,
    NetworkProbe = 40,
    NetworkProbeResult = 41,
    NetworkDirectory = 42,
    NetworkDirectoryResult = 43,
    LocalBridge = 44,
    LocalBridgeResult = 45
}

internal enum PerformanceMode
{
    Efficiency,
    Balanced,
    Responsive
}

internal enum PointerAction
{
    Move,
    LeftDown,
    LeftUp,
    RightDown,
    RightUp,
    MiddleDown,
    MiddleUp,
    Wheel
}

internal sealed record SessionPermissions(
    bool ViewScreen = true,
    bool ControlInput = true,
    bool Audio = true,
    bool Clipboard = true,
    bool Files = true,
    bool Chat = true,
    bool Restart = false)
{
    public static SessionPermissions All { get; } = new(Restart: true);

    public SessionPermissions Intersect(SessionPermissions other) => new(
        ViewScreen && other.ViewScreen,
        ControlInput && other.ControlInput,
        Audio && other.Audio,
        Clipboard && other.Clipboard,
        Files && other.Files,
        Chat && other.Chat,
        Restart && other.Restart);

    public string ToDisplayText()
    {
        var enabled = new List<string>();
        if (ViewScreen) enabled.Add("pantalla");
        if (ControlInput) enabled.Add("teclado y ratón");
        if (Audio) enabled.Add("audio");
        if (Clipboard) enabled.Add("portapapeles");
        if (Files) enabled.Add("archivos");
        if (Chat) enabled.Add("chat");
        if (Restart) enabled.Add("reinicio remoto");
        return enabled.Count == 0 ? "sin permisos" : string.Join(", ", enabled);
    }
}

internal sealed record ConnectionCredentials(
    string? InvitationToken = null,
    string? UnattendedPassword = null,
    string? TotpCode = null,
    SessionPermissions? RequestedPermissions = null);

internal sealed record HelloRequest(
    string Code,
    string ClientName,
    string? InvitationToken = null,
    string? UnattendedPassword = null,
    string? TotpCode = null,
    SessionPermissions? RequestedPermissions = null,
    PerformanceMode PerformanceMode = PerformanceMode.Balanced,
    int ProtocolVersion = 1,
    VideoSettings? Video = null,
    string? ControllerCode = null);

internal sealed record HelloResponse(
    bool Accepted,
    string Message,
    int VirtualWidth,
    int VirtualHeight,
    int FramesPerSecond,
    SessionPermissions? GrantedPermissions = null,
    string AuthorizationMethod = "consentimiento",
    string? PeerId = null,
    string? HostName = null,
    int ProtocolVersion = 1,
    string? MacAddress = null);
internal sealed record PointerCommand(double X, double Y, PointerAction Action, int WheelDelta = 0);
internal sealed record KeyCommand(int VirtualKey, bool IsDown);
internal enum DesktopAction { Privacy, PrivacyAndBlockLocalInput, RestoreLocalScreen, Lock }
internal sealed record DesktopCommandMessage(Guid CommandId, DesktopAction Action);
internal sealed record ConnectionRequest(string RemoteEndpoint, string ClientName, SessionPermissions? RequestedPermissions = null, CancellationToken CancellationToken = default, string? Code = null, string? Fingerprint = null, string PeerId = "");
internal sealed record ConnectionConsentDecision(bool Accepted, SessionPermissions Permissions);
internal sealed record AudioFormatInfo(int SampleRate, int BitsPerSample, int Channels, int Encoding, int AverageBytesPerSecond, int BlockAlign);
internal sealed record FileOffer(Guid TransferId, string FileName, long Length, bool IsDirectoryArchive = false, string? DirectoryName = null, string? DestinationDirectory = null, Guid? DownloadRequestId = null);
internal sealed record FileDecision(Guid TransferId, bool Accepted, string Message);
internal sealed record FileComplete(Guid TransferId, long Length, string Sha256);
internal sealed record FileReceipt(Guid TransferId, bool Success, string Message, string? DestinationPath = null);
internal sealed record TransferProgress(Guid Id, string Name, long Completed, long Total, string Direction, string State, string? Destination = null, string Peer = "", string PeerId = "")
{
    public int Percent => (int)Math.Clamp(Completed * 100d / Math.Max(1, Total), 0, 100);
    public bool Active => State is "Preparando" or "Transfiriendo" or "Verificando";
}
internal sealed record FileCancel(Guid TransferId, string Reason);
internal sealed record FileReceiveChoice(bool Accepted, string? DestinationPath, string Message);
internal sealed record ClipboardTextMessage(string Text);
internal sealed record ChatMessage(string Sender, string Text, DateTimeOffset SentAt, string? SenderId = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public string DisplayTime => SentAt.LocalDateTime.ToString("HH:mm");
}
internal sealed record Participant(string Id, string Name, string Color, bool CanControl, SessionPermissions? Permissions = null, string? Code = null);
internal sealed record ParticipantsMessage(IReadOnlyList<Participant> Participants);
internal sealed record CursorPresenceMessage(string Id, string Name, string Color, double X, double Y, string DisplayId = "all");
internal sealed record ExplorerDropPoint(string DisplayId, double X, double Y);
internal sealed record DirectoryRequest(Guid RequestId, string? Path, ExplorerDropPoint? DropPoint = null);
internal sealed record RemoteFileEntry(string Name, string Path, bool IsDirectory, long Length, DateTimeOffset ModifiedAt)
{
    [System.Text.Json.Serialization.JsonIgnore] public string KindText => IsDirectory ? "Carpeta" : "Archivo";
    [System.Text.Json.Serialization.JsonIgnore] public string SizeText => IsDirectory ? "—" : Length >= 1_048_576 ? $"{Length / 1048576d:0.#} MB" : Length >= 1024 ? $"{Length / 1024d:0.#} KB" : $"{Length} B";
}
internal sealed record DirectoryResponse(Guid RequestId, string Path, string? Parent, IReadOnlyList<RemoteFileEntry> Entries, string? Error = null);
internal sealed record FileDownloadRequest(Guid RequestId, string Path);
internal sealed record FileRequestError(Guid RequestId, string Message);
internal sealed record VideoSubscriptionMessage(bool Visible);
internal sealed record DisplayInfo(string Id, string Name, int Left, int Top, int Width, int Height, bool Primary, bool AllDisplays);
internal sealed record DisplayListMessage(IReadOnlyList<DisplayInfo> Displays, string SelectedId);
internal sealed record DisplaySelectMessage(string DisplayId);
internal sealed record FrameAcknowledgement(long Sequence);
internal sealed record PerformanceModeSelectMessage(PerformanceMode Mode);
internal sealed record PerformanceTelemetryMessage(
    PerformanceMode Mode,
    double RoundTripMilliseconds,
    int TargetFramesPerSecond,
    int JpegQuality,
    int MaximumWidth,
    int MaximumHeight);
internal enum RemoteSystemAction
{
    Restart
}
internal sealed record SystemCommandMessage(Guid CommandId, RemoteSystemAction Action);
internal sealed record SystemCommandResponse(Guid CommandId, bool Accepted, string Message, string? ReconnectToken = null);
internal sealed record WireMessage(MessageType Type, byte[] Payload);

internal static class RemoteProtocol
{
    private const int HeaderLength = 5;
    private const int MaximumPayloadLength = 12 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async ValueTask WriteAsync(Stream stream, MessageType type, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        if (payload.Length > MaximumPayloadLength)
        {
            throw new InvalidDataException("El mensaje supera el tamaño permitido.");
        }

        var header = new byte[HeaderLength];
        header[0] = (byte)type;
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1), payload.Length);
        await stream.WriteAsync(header, cancellationToken);
        if (!payload.IsEmpty)
        {
            await stream.WriteAsync(payload, cancellationToken);
        }
        await stream.FlushAsync(cancellationToken);
    }

    public static ValueTask WriteJsonAsync<T>(Stream stream, MessageType type, T value, CancellationToken cancellationToken)
    {
        return WriteAsync(stream, type, JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions), cancellationToken);
    }

    public static async ValueTask<WireMessage?> ReadAsync(Stream stream, CancellationToken cancellationToken, int maximumLength = MaximumPayloadLength)
    {
        var header = new byte[HeaderLength];
        if (!await ReadExactAsync(stream, header, allowCleanEnd: true, cancellationToken))
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
        if (length < 0 || length > Math.Min(maximumLength, MaximumPayloadLength))
        {
            throw new InvalidDataException("Longitud de mensaje no válida.");
        }

        var payload = new byte[length];
        if (length > 0)
        {
            await ReadExactAsync(stream, payload, allowCleanEnd: false, cancellationToken);
        }
        return new WireMessage((MessageType)header[0], payload);
    }

    public static T ReadJson<T>(WireMessage message)
    {
        return JsonSerializer.Deserialize<T>(message.Payload, JsonOptions)
            ?? throw new InvalidDataException("El mensaje JSON está vacío.");
    }

    private static async ValueTask<bool> ReadExactAsync(Stream stream, Memory<byte> buffer, bool allowCleanEnd, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], cancellationToken);
            if (read == 0)
            {
                if (allowCleanEnd && offset == 0)
                {
                    return false;
                }
                throw new EndOfStreamException("La conexión terminó durante un mensaje.");
            }
            offset += read;
        }
        return true;
    }
}
