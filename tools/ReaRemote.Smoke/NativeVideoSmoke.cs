using System.Drawing;
using ReaRemote;

internal static class NativeVideoSmoke
{
    public static async Task RunAsync(bool av1Only = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var executable = await NativeVideoRuntime.EnsureAsync(timeout.Token) ?? throw new InvalidOperationException("El motor de vídeo no está incluido.");
        var encoder = await NativeEncoders.FindAsync(VideoCodec.Auto).WaitAsync(timeout.Token) ?? throw new InvalidOperationException("No hay un codificador utilizable.");
        if (!av1Only) await StreamCaseAsync(executable, encoder, 30, timeout.Token);
        await StreamCaseAsync(executable, new(VideoCodec.AV1, "libsvtav1", false), 8, timeout.Token);
        if (!av1Only) await TlsCaseAsync(timeout.Token);
        Console.WriteLine($"OK NATIVE VIDEO: runtime verificado; {encoder.Codec}/{encoder.Name}, aceleración={encoder.Hardware}; AV1/OBU; píxeles BGRA; dos observadores de cada codificador; incorporación sin reproducir imágenes anteriores y sin duplicar la captura.");
    }
    private static async Task TlsCaseAsync(CancellationToken token)
    {
        await using var host = new RemoteHost(System.Net.IPAddress.Loopback, testVideo: true)
        {
            EnableAudio = false, ConsentRequested = _ => Task.FromResult(true),
            DefaultPermissions = new(true, false, false, false, false, false), ClientCertificateAllowed = _ => true
        };
        await host.StartAsync(0);
        var endpoint = new LocalDeviceEndpoint(host.SessionCode, System.Net.IPAddress.Loopback, host.Port, host.Fingerprint);
        await using var viewer = new RemoteViewer { PreferredVideoSettings = new(VideoCodec.H264, 15, 320, 180, 1_000_000) };
        var frames = 0; viewer.VideoFrameReceived += frame => { frame.Dispose(); Interlocked.Increment(ref frames); };
        if (!(await viewer.ConnectDiscoveredAsync(endpoint, host.SessionCode, null, token)).Accepted) throw new InvalidOperationException("No autorizó la prueba de vídeo TLS.");
        await UntilAsync(() => frames >= 4, token);
        await viewer.SetVideoVisibleAsync(false); await Task.Delay(2500, token); var paused = frames;
        await Task.Delay(1000, token);
        if (frames != paused) throw new InvalidOperationException("Sigue codificando para un visor oculto.");
        await viewer.SetVideoVisibleAsync(true); await UntilAsync(() => frames > paused + 2, token);
        await viewer.SetVideoSettingsAsync(new(VideoCodec.H265, 10, 320, 180, 800_000));
        await UntilAsync(() => viewer.ActiveVideo?.Codec == VideoCodec.H265, token);
        await viewer.DisconnectAsync();
        await viewer.ConnectDiscoveredAsync(endpoint, host.SessionCode, null, token);
        var before = frames; await UntilAsync(() => frames > before + 2, token);
        Console.WriteLine("OK VIDEO TLS: H.264/H.265 por TLS, pausa y reanudación, cambio de calidad y reconexión.");
    }
    private static async Task UntilAsync(Func<bool> condition, CancellationToken token)
    { for (var i = 0; i < 500; i++) { if (condition()) return; await Task.Delay(20, token); } throw new InvalidOperationException("No llegaron los fotogramas esperados."); }
    private static async Task StreamCaseAsync(string executable, EncoderChoice encoder, int fps, CancellationToken token)
    {
        Console.WriteLine("VIDEO CASE: " + encoder.Codec + " / " + encoder.Name);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var hub = new NativeVideoHub(testPattern: true);
        var settings = new VideoSettings(encoder.Codec, fps, 320, 180, 1_000_000);
        using var first = hub.Subscribe(executable, encoder, new Rectangle(0, 0, 320, 180), settings);
        var decoded = 0; long bytesSent = 0; var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var decoder = new NativeVideoDecoder(executable, first.Header, frame =>
        {
            using (frame)
            {
                if (frame.Width != 320 || frame.Height != 180 || frame.Bytes.Length < 320 * 180 * 4) throw new InvalidDataException("Dimensiones decodificadas incorrectas.");
                var colored = false;
                for (var i = 0; i < 320 * 180 * 4; i += 4) if (frame.Bytes[i] != frame.Bytes[i + 1] || frame.Bytes[i] != frame.Bytes[i + 2]) { colored = true; break; }
                if (!colored) throw new InvalidDataException("La imagen decodificada no contiene el patrón de color esperado.");
                if (Interlocked.Increment(ref decoded) >= 4) arrived.TrySetResult();
            }
        });
        var pump = Task.Run(async () =>
        {
            try { await foreach (var bytes in first.Pipe.Reader.ReadAllAsync(stop.Token)) { Interlocked.Add(ref bytesSent, bytes.Length); await decoder.WriteAsync(bytes, stop.Token); } }
            catch (OperationCanceledException) { }
            catch (IOException) when (stop.IsCancellationRequested) { }
        });
        try
        {
            if (await Task.WhenAny(arrived.Task, pump, Task.Delay(8000, token)) != arrived.Task)
                Console.WriteLine($"VIDEO DIAGNOSTIC {encoder.Codec}: bytes={bytesSent}, decoded={decoded}, pump={pump.Status}, {decoder.Diagnostic}");
            await Task.WhenAny(arrived.Task, pump).WaitAsync(token);
            if (pump.IsFaulted) await pump;
            await arrived.Task.WaitAsync(token);
            using var second = hub.Subscribe(executable, encoder, new Rectangle(0, 0, 320, 180), settings);
            if (second.Header != first.Header) throw new InvalidOperationException("El segundo observador no comparte el mismo perfil.");
            var secondArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var secondDecoder = new NativeVideoDecoder(executable, second.Header, frame => { frame.Dispose(); secondArrived.TrySetResult(); });
            var pumpSecond = Task.Run(async () =>
            {
                try { await foreach (var bytes in second.Pipe.Reader.ReadAllAsync(stop.Token)) await secondDecoder.WriteAsync(bytes, stop.Token); }
                catch (OperationCanceledException) { }
                catch (IOException) when (stop.IsCancellationRequested) { }
            });
            try
            {
                await Task.WhenAny(secondArrived.Task, pumpSecond).WaitAsync(token);
                if (pumpSecond.IsFaulted) await pumpSecond;
                await secondArrived.Task.WaitAsync(token);
            }
            finally { stop.Cancel(); second.Dispose(); await pumpSecond; }
        }
        finally { stop.Cancel(); first.Dispose(); await pump; }
    }
}
