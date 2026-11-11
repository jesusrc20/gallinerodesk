using ReaRemote;

internal static class DemoSmoke
{
    public static async Task RunAsync()
    {
        await using var viewer = new RemoteViewer { PreferredPerformanceMode = PerformanceMode.Responsive };
        var firstFrame = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowNetwork = new TaskCompletionSource<PerformanceTelemetryMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chatReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames = 0;
        viewer.FrameReceived += frame => { Interlocked.Increment(ref frames); firstFrame.TrySetResult(frame); };
        viewer.PerformanceTelemetryReceived += telemetry =>
        {
            if (telemetry.RoundTripMilliseconds >= 180 && telemetry.TargetFramesPerSecond <= 10)
                slowNetwork.TrySetResult(telemetry);
        };
        viewer.ChatReceived += chat => { if (chat.Text.StartsWith("Mensaje recibido")) chatReply.TrySetResult(); };
        var response = await viewer.StartDemoAsync();
        Require(response.Accepted && viewer.IsDemo && viewer.IsConnected, "La demo no inició.");
        Require(!viewer.GrantedPermissions.Audio && !viewer.GrantedPermissions.Clipboard, "La demo habilitó audio o portapapeles real.");
        var jpeg = await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Require(jpeg.Length > 100 && jpeg[0] == 0xFF && jpeg[1] == 0xD8, "La demo no renderizó un JPEG válido.");

        await Pointer(viewer, 100, 275, PointerAction.LeftDown);
        await Pointer(viewer, 100, 275, PointerAction.LeftUp);
        Require(viewer.DemoSnapshot?.Application == "Notas", "El clic no abrió Notas.");
        await viewer.SendKeyAsync(new KeyCommand(17, true));
        await viewer.SendKeyAsync(new KeyCommand(65, true));
        await viewer.SendKeyAsync(new KeyCommand(17, false));
        await viewer.SendKeyAsync(new KeyCommand(72, true));
        await viewer.SendKeyAsync(new KeyCommand(79, true));
        Require(viewer.DemoSnapshot?.Notes == "ho", "El teclado no llegó a la demo.");
        viewer.SetDemoControl(false);
        await viewer.SendKeyAsync(new KeyCommand(88, true));
        Require(viewer.DemoSnapshot?.Notes == "ho", "Solo visualización permitió escribir.");
        viewer.SetDemoControl(true);
        await Pointer(viewer, 400, 145, PointerAction.LeftDown);
        await Pointer(viewer, 500, 205, PointerAction.Move);
        await Pointer(viewer, 500, 205, PointerAction.LeftUp);
        Require(viewer.DemoSnapshot is { WindowX: 375, WindowY: 185 }, "El arrastre no movió la ventana correctamente.");
        await viewer.SendPointerAsync(new PointerCommand(0.5, 0.5, PointerAction.Wheel, 120));
        Require(viewer.DemoSnapshot?.Scrolls == 1, "No se recibió la rueda.");
        await viewer.SelectDisplayAsync("demo-second");
        Require(viewer.DemoSnapshot?.DisplayId == "demo-second", "No se cambió el monitor simulado.");
        viewer.SetDemoNetwork(DemoNetworkCondition.Slow);
        await slowNetwork.Task.WaitAsync(TimeSpan.FromSeconds(4));
        await viewer.SendChatAsync("Hola, equipo de prueba");
        await chatReply.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await viewer.SendDemoSampleAsync();
        Require(viewer.DemoSnapshot?.ReceivedItems == 1, "No terminó la transferencia simulada.");
        // A nonexistent source succeeds in demo: only its display name is used.
        await viewer.SendFileAsync("C:\\GallineroDesk-Demo-NoExiste\\ejemplo.txt");
        Require(viewer.DemoSnapshot?.ReceivedItems == 2, "La demo intentó acceder al archivo real.");
        viewer.PasteDemoSample();
        Require(viewer.DemoSnapshot?.Notes.Contains("texto es de ejemplo") == true, "No se pegó el texto de ejemplo.");
        await viewer.RestartDemoAsync();
        Require(viewer.IsConnected && viewer.DemoSnapshot?.Application == "Inicio", "El reinicio simulado no restauró el escritorio.");
        await viewer.DisconnectAsync();
        var endedFrames = frames;
        await Task.Delay(200);
        Require(!viewer.IsConnected && frames == endedFrames, "La demo no detuvo sus fotogramas.");
        await viewer.StartDemoAsync();
        Require(viewer.DemoSnapshot?.ReceivedItems == 0, "La segunda demo no inició limpia.");
        await viewer.DisconnectAsync();
        Console.WriteLine("OK DEMO: JPEG, clics, teclado, solo ver, arrastre, rueda, monitores, red simulada, chat, transferencias sin archivos reales, pegado de ejemplo, reinicio, salida y nueva sesión.");
    }

    private static Task Pointer(RemoteViewer viewer, int x, int y, PointerAction action) =>
        viewer.SendPointerAsync(new PointerCommand(x / (double)(DemoSession.Width - 1), y / (double)(DemoSession.Height - 1), action));
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
}
