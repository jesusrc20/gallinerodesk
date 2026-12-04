using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ReaRemote;

if (args.Contains("--local-bridge", StringComparer.OrdinalIgnoreCase))
{
    await LocalBridgeSmoke.RunAsync(); return;
}

if (args.Contains("--network-workspace", StringComparer.OrdinalIgnoreCase))
{
    await NetworkWorkspaceSmoke.RunAsync(); return;
}

if (args.Contains("--password-auth", StringComparer.OrdinalIgnoreCase))
{
    await PasswordAuthenticationSmoke.RunAsync(); return;
}

if (args.Contains("--identity-trust", StringComparer.OrdinalIgnoreCase))
{
    await IdentityTrustSmoke.RunAsync(); return;
}

if (args.Contains("--install-video", StringComparer.OrdinalIgnoreCase))
{
    await NativeVideoRuntime.InstallAsync(); Console.WriteLine("OK VIDEO RUNTIME: descarga oficial e integridad verificadas."); return;
}

if (args.FirstOrDefault() == "--av1-framer")
{
    var framer = new Av1ObuFramer();
    using var input = File.OpenRead(args[1]); using var output = File.Create(args[2]);
    var buffer = new byte[4096]; int read, units = 0;
    while ((read = input.Read(buffer)) > 0) foreach (var bytes in framer.AppendTemporalUnits(buffer.AsSpan(0, read))) { output.Write(bytes); units++; }
    Console.WriteLine($"OBU units={units}, bytes={output.Length}");
    return;
}

if (args.Contains("--native-video", StringComparer.OrdinalIgnoreCase))
{
    await NativeVideoSmoke.RunAsync(args.Contains("--av1-only"));
    return;
}

if (args.Contains("--collaboration", StringComparer.OrdinalIgnoreCase))
{
    await CollaborationSmoke.RunAsync();
    return;
}

if (args.Contains("--local-code", StringComparer.OrdinalIgnoreCase))
{
    await LocalDiscoverySmoke.RunAsync();
    return;
}
if (args.Contains("--updates", StringComparer.OrdinalIgnoreCase))
{
    await UpdateSmoke.RunAsync();
    return;
}
if (args.Contains("--updates-live", StringComparer.OrdinalIgnoreCase))
{
    await UpdateSmoke.LiveAsync(args.Contains("--download"));
    return;
}

if (args.Contains("--demo", StringComparer.OrdinalIgnoreCase))
{
    await DemoSmoke.RunAsync();
    return;
}

var temporaryDirectory = Path.Combine(Path.GetTempPath(), $"ReaRemoteSmoke-{Guid.NewGuid():N}");
Directory.CreateDirectory(temporaryDirectory);
try
{
    var viewerSource = Path.Combine(temporaryDirectory, "viewer-source.txt");
    var hostDestination = Path.Combine(temporaryDirectory, "host-received.txt");
    var hostSource = Path.Combine(temporaryDirectory, "host-source.bin");
    var viewerDestination = Path.Combine(temporaryDirectory, "viewer-received.bin");
    var viewerFolderSource = Path.Combine(temporaryDirectory, "viewer-folder-source");
    var hostFolderDestination = Path.Combine(temporaryDirectory, "host-folder-received");
    var recordingPath = Path.Combine(temporaryDirectory, "session.avi");
    await File.WriteAllTextAsync(viewerSource, "GallineroDesk file transfer smoke test " + Guid.NewGuid());
    await File.WriteAllBytesAsync(hostSource, RandomNumberGenerator.GetBytes(180_000));
    Directory.CreateDirectory(Path.Combine(viewerFolderSource, "nested"));
    await File.WriteAllTextAsync(Path.Combine(viewerFolderSource, "readme.txt"), "folder-transfer-root");
    await File.WriteAllBytesAsync(Path.Combine(viewerFolderSource, "nested", "payload.bin"), RandomNumberGenerator.GetBytes(32_000));

    var portProbe = new TcpListener(IPAddress.Loopback, 0);
    portProbe.Start();
    var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
    portProbe.Stop();

    await using var host = new RemoteHost(IPAddress.Loopback)
    {
        ConsentRequested = _ => Task.FromResult(true),
        FileOffered = offer => Task.FromResult(new FileReceiveChoice(true, offer.IsDirectoryArchive ? hostFolderDestination : hostDestination, "Prueba local")),
        EnableAudio = true
    };
    await using var viewer = new RemoteViewer
    {
        FileOffered = offer => Task.FromResult(new FileReceiveChoice(true, viewerDestination, "Prueba local")),
        PreferredPerformanceMode = PerformanceMode.Responsive
    };
    var frameReceived = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
    var audioNegotiated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var displaysReceived = new TaskCompletionSource<DisplayListMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    var hostClipboardReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var viewerClipboardReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var hostChatReceived = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    var viewerChatReceived = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    var responsiveTelemetry = new TaskCompletionSource<PerformanceTelemetryMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    var efficiencyTelemetry = new TaskCompletionSource<PerformanceTelemetryMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    viewer.FrameReceived += frame => frameReceived.TrySetResult(frame);
    viewer.DisplayListReceived += displays => displaysReceived.TrySetResult(displays);
    viewer.PerformanceTelemetryReceived += telemetry =>
    {
        if (telemetry.Mode == PerformanceMode.Responsive) responsiveTelemetry.TrySetResult(telemetry);
        if (telemetry.Mode == PerformanceMode.Efficiency) efficiencyTelemetry.TrySetResult(telemetry);
    };
    viewer.ClipboardTextReceived += text => viewerClipboardReceived.TrySetResult(text);
    viewer.ChatReceived += message =>
    {
        if (message.Text == "mensaje-del-host") viewerChatReceived.TrySetResult(message);
    };
    host.ClipboardTextReceived += text => hostClipboardReceived.TrySetResult(text);
    host.ChatReceived += message =>
    {
        if (message.Text == "mensaje-del-visor") hostChatReceived.TrySetResult(message);
    };
    viewer.StatusChanged += message =>
    {
        Console.WriteLine($"VIEWER: {message}");
        if (message.StartsWith("Audio remoto", StringComparison.Ordinal))
        {
            audioNegotiated.TrySetResult();
        }
    };
    host.StatusChanged += message => Console.WriteLine($"HOST: {message}");

    await host.StartAsync(port);
    if (host.SessionCode.Length != 9 || host.SessionCode.Any(character => !char.IsDigit(character)))
    {
        throw new InvalidDataException("El código persistente del equipo no tiene nueve dígitos.");
    }
    var response = await viewer.ConnectAsync("127.0.0.1", port, host.SessionCode);
    if (!response.Accepted)
    {
        throw new InvalidOperationException("El anfitrión rechazó la prueba local.");
    }

    var frame = await frameReceived.Task.WaitAsync(TimeSpan.FromSeconds(12));
    if (frame.Length < 4 || frame[0] != 0xFF || frame[1] != 0xD8)
    {
        throw new InvalidDataException("El primer fotograma no es un JPEG válido.");
    }
    var initialTelemetry = await responsiveTelemetry.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (initialTelemetry.TargetFramesPerSecond < 10 || initialTelemetry.RoundTripMilliseconds < 0)
    {
        throw new InvalidDataException("La telemetría adaptativa inicial no es válida.");
    }
    await viewer.SetPerformanceModeAsync(PerformanceMode.Efficiency);
    var changedTelemetry = await efficiencyTelemetry.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (changedTelemetry.Mode != PerformanceMode.Efficiency || changedTelemetry.MaximumWidth > 1280)
    {
        throw new InvalidDataException("El cambio de perfil de rendimiento no se aplicó.");
    }
    await audioNegotiated.Task.WaitAsync(TimeSpan.FromSeconds(8));

    var displays = await displaysReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (displays.Displays.Count < 2 || displays.Displays.All(display => !display.AllDisplays))
    {
        throw new InvalidDataException("No se recibió una lista de monitores válida.");
    }
    await viewer.SelectDisplayAsync(displays.SelectedId);

    await viewer.SendClipboardTextAsync("portapapeles-del-visor");
    if (await hostClipboardReceived.Task.WaitAsync(TimeSpan.FromSeconds(5)) != "portapapeles-del-visor")
    {
        throw new InvalidDataException("El portapapeles del visor no llegó al anfitrión.");
    }
    await host.SendClipboardTextAsync("portapapeles-del-host");
    if (await viewerClipboardReceived.Task.WaitAsync(TimeSpan.FromSeconds(5)) != "portapapeles-del-host")
    {
        throw new InvalidDataException("El portapapeles del anfitrión no llegó al visor.");
    }

    await viewer.SendChatAsync("mensaje-del-visor");
    await hostChatReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await host.SendChatAsync("mensaje-del-host");
    await viewerChatReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));

    using (var recording = new MjpegAviWriter(recordingPath, 10))
    {
        recording.AddFrame(frame);
        recording.AddFrame(frame);
    }
    var avi = await File.ReadAllBytesAsync(recordingPath);
    if (avi.Length < 256 || Encoding.ASCII.GetString(avi, 0, 4) != "RIFF" || Encoding.ASCII.GetString(avi, 8, 4) != "AVI " || !Encoding.ASCII.GetString(avi).Contains("idx1", StringComparison.Ordinal))
    {
        throw new InvalidDataException("La grabación AVI no contiene una estructura válida.");
    }

    await viewer.SendFileAsync(viewerSource);
    await WaitForFileAsync(hostDestination);
    AssertSameFile(viewerSource, hostDestination);

    await host.SendFileAsync(hostSource);
    await WaitForFileAsync(viewerDestination);
    AssertSameFile(hostSource, viewerDestination);

    await viewer.SendDirectoryAsync(viewerFolderSource);
    await WaitForFileAsync(Path.Combine(hostFolderDestination, "nested", "payload.bin"));
    AssertSameFile(Path.Combine(viewerFolderSource, "readme.txt"), Path.Combine(hostFolderDestination, "readme.txt"));
    AssertSameFile(Path.Combine(viewerFolderSource, "nested", "payload.bin"), Path.Combine(hostFolderDestination, "nested", "payload.bin"));

    await viewer.DisconnectAsync();
    await host.StopAsync();

    host.DefaultPermissions = new SessionPermissions(ViewScreen: false, ControlInput: false, Audio: false, Clipboard: false, Files: false, Chat: true, Restart: false);
    host.InvitationValidator = token => token == "INVITACION-PRUEBA";
    host.ConsentRequested = _ => Task.FromResult(false);
    await host.StartAsync(port);
    var invitationResponse = await viewer.ConnectAsync("127.0.0.1", port, host.SessionCode,
        new ConnectionCredentials(InvitationToken: "INVITACION-PRUEBA", RequestedPermissions: SessionPermissions.All));
    if (!invitationResponse.Accepted || invitationResponse.AuthorizationMethod != "invitación temporal" || invitationResponse.GrantedPermissions?.Chat != true || invitationResponse.GrantedPermissions?.Files == true)
    {
        throw new InvalidDataException("La invitación temporal o la intersección de permisos no funcionó.");
    }
    try
    {
        await viewer.SendFileAsync(viewerSource);
        throw new InvalidDataException("El visor permitió enviar archivos sin el permiso correspondiente.");
    }
    catch (InvalidOperationException)
    {
    }
    await viewer.DisconnectAsync();
    await host.StopAsync();
    Console.WriteLine($"OK: TLS, permisos, invitación temporal, audio, perfiles y telemetría adaptativa, monitores, portapapeles, chat, AVI, archivos y carpetas verificados por loopback.");
}
finally
{
    if (Directory.Exists(temporaryDirectory))
    {
        Directory.Delete(temporaryDirectory, recursive: true);
    }
}

static async Task WaitForFileAsync(string path)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    while (!File.Exists(path))
    {
        await Task.Delay(50, timeout.Token);
    }
}

static void AssertSameFile(string expectedPath, string actualPath)
{
    var expected = SHA256.HashData(File.ReadAllBytes(expectedPath));
    var actual = SHA256.HashData(File.ReadAllBytes(actualPath));
    if (!CryptographicOperations.FixedTimeEquals(expected, actual))
    {
        throw new InvalidDataException($"Los archivos {expectedPath} y {actualPath} no coinciden.");
    }
}
