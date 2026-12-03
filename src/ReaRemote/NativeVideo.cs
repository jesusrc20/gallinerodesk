using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Channels;

namespace ReaRemote;

internal enum VideoCodec { Jpeg, Auto, H264, H265, AV1 }
internal sealed record VideoSettings(VideoCodec Codec = VideoCodec.Auto, int FramesPerSecond = 60, int MaximumWidth = 1920, int MaximumHeight = 1080, int Bitrate = 8_000_000)
{
    public VideoSettings Validated() => new(Enum.IsDefined(Codec) ? Codec : VideoCodec.Auto, Math.Clamp(FramesPerSecond, 5, 144), Math.Clamp(MaximumWidth, 320, 3840), Math.Clamp(MaximumHeight, 180, 2160), Math.Clamp(Bitrate, 300_000, 50_000_000));
}
internal sealed record VideoHeader(VideoCodec Codec, int Width, int Height, int FramesPerSecond, string Encoder, bool Hardware);
internal sealed record EncoderChoice(VideoCodec Codec, string Name, bool Hardware);

internal static class NativeEncoders
{
    private static readonly ConcurrentDictionary<VideoCodec, Lazy<Task<EncoderChoice?>>> Choices = new();
    public static void Reset() => Choices.Clear();
    public static Task<EncoderChoice?> FindAsync(VideoCodec codec) => Choices.GetOrAdd(codec, c => new(() => ProbeAsync(c))).Value;
    private static async Task<EncoderChoice?> ProbeAsync(VideoCodec codec)
    {
        var executable = await NativeVideoRuntime.EnsureAsync().ConfigureAwait(false);
        if (executable is null || codec == VideoCodec.Jpeg) return null;
        var codecs = codec == VideoCodec.Auto ? new[] { VideoCodec.H265, VideoCodec.H264 } : new[] { codec };
        foreach (var candidate in codecs)
        {
            var prefix = candidate switch { VideoCodec.H265 => "hevc", VideoCodec.AV1 => "av1", _ => "h264" };
            foreach (var suffix in new[] { "qsv", "mf", "amf", "nvenc" })
            {
                var name = prefix + "_" + suffix;
                var args = new List<string> { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30", "-frames:v", "1", "-pix_fmt", "nv12", "-c:v", name };
                if (suffix == "mf") args.AddRange(["-hw_encoding", "1"]);
                args.AddRange(["-f", "null", "-"]);
                if (await WorksAsync(executable, args).ConfigureAwait(false)) return new(candidate, name, true);
            }
        }
        if (codec is VideoCodec.Auto or VideoCodec.H264)
        {
            var args = new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30", "-frames:v", "1", "-pix_fmt", "nv12", "-c:v", "h264_mf", "-hw_encoding", "0", "-f", "null", "-" };
            if (await WorksAsync(executable, args).ConfigureAwait(false)) return new(VideoCodec.H264, "h264_mf", false);
        }
        return null;
    }
    private static async Task<bool> WorksAsync(string executable, IEnumerable<string> args)
    {
        using var process = new Process { StartInfo = NativeVideoRuntime.StartInfo(executable, args) };
        try
        {
            process.Start();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var stderr = NativeVideoRuntime.ReadErrorsAsync(process.StandardError, timeout.Token);
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await Task.WhenAll(stderr, stdout).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Exception error) when (error is OperationCanceledException or System.ComponentModel.Win32Exception or IOException) { return false; }
        finally { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } }
    }
}

internal sealed class NativeVideoHub : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, EncoderStream> _streams = new();
    private readonly bool _testPattern;
    public NativeVideoHub(bool testPattern = false) => _testPattern = testPattern;
    internal sealed class Subscription : IDisposable
    {
        private Action? _dispose;
        private int _visible = 1;
        public bool Visible { get => Volatile.Read(ref _visible) == 1; set => Volatile.Write(ref _visible, value ? 1 : 0); }
        public VideoHeader Header { get; }
        public Channel<byte[]> Pipe { get; } = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(8) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest });
        public Subscription(VideoHeader header, Action dispose) { Header = header; _dispose = dispose; }
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
    public Subscription Subscribe(string executable, EncoderChoice choice, Rectangle bounds, VideoSettings requested)
    {
        var settings = requested.Validated();
        if (!choice.Hardware) settings = settings with { FramesPerSecond = Math.Min(30, settings.FramesPerSecond), MaximumWidth = Math.Min(1280, settings.MaximumWidth), MaximumHeight = Math.Min(720, settings.MaximumHeight) };
        var scale = Math.Min(1d, Math.Min(settings.MaximumWidth / (double)Math.Max(1, bounds.Width), settings.MaximumHeight / (double)Math.Max(1, bounds.Height)));
        var width = Math.Max(2, (int)(bounds.Width * scale) / 2 * 2); var height = Math.Max(2, (int)(bounds.Height * scale) / 2 * 2);
        var header = new VideoHeader(choice.Codec, width, height, settings.FramesPerSecond, choice.Name, choice.Hardware);
        var key = $"{bounds}:{header}:{settings.Bitrate}";
        lock (_gate)
        {
            if (!_streams.TryGetValue(key, out var stream))
            {
                if (_streams.Count >= 16) throw new IOException("El equipo alcanzó el límite de perfiles de vídeo simultáneos.");
                _streams[key] = stream = new EncoderStream(executable, choice, bounds, settings, header, _testPattern);
            }
            Subscription? subscriber = null;
            subscriber = new Subscription(header, () =>
            {
                lock (_gate)
                {
                    stream.Remove(subscriber!);
                    if (stream.Count == 0) { _streams.Remove(key); stream.Dispose(); }
                }
            });
            stream.Add(subscriber);
            return subscriber;
        }
    }
    public void Dispose() { lock (_gate) { foreach (var stream in _streams.Values) stream.Dispose(); _streams.Clear(); } }

    private sealed class EncoderStream : IDisposable
    {
        private readonly object _gate = new();
        private readonly List<Subscription> _subscribers = [];
        private readonly CancellationTokenSource _stop = new();
        private readonly string _executable;
        private readonly string[] _arguments;
        private Process? _process;
        private Task? _pump;
        private readonly bool _av1;
        private readonly Av1ObuFramer _obu = new();
        private int _disposed;
        public int Count { get { lock (_gate) return _subscribers.Count; } }
        public EncoderStream(string executable, EncoderChoice choice, Rectangle bounds, VideoSettings settings, VideoHeader header, bool test)
        {
            _executable = executable;
            _av1 = choice.Codec == VideoCodec.AV1;
            var fps = settings.FramesPerSecond.ToString(CultureInfo.InvariantCulture);
            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin" };
            if (test) args.AddRange(["-re", "-f", "lavfi", "-i", $"testsrc2=size={bounds.Width}x{bounds.Height}:rate={fps}"]);
            else args.AddRange(["-f", "gdigrab", "-framerate", fps, "-draw_mouse", "0", "-offset_x", bounds.Left.ToString(CultureInfo.InvariantCulture), "-offset_y", bounds.Top.ToString(CultureInfo.InvariantCulture), "-video_size", $"{bounds.Width}x{bounds.Height}", "-i", "desktop"]);
            var pixelFormat = choice.Name == "libsvtav1" ? "yuv420p" : "nv12";
            args.AddRange(["-an", "-vf", $"scale={header.Width}:{header.Height}:flags=fast_bilinear,format={pixelFormat}", "-c:v", choice.Name, "-g", fps, "-bf", "0", "-b:v", settings.Bitrate.ToString(CultureInfo.InvariantCulture)]);
            if (choice.Name == "libsvtav1") args.AddRange(["-preset", "11", "-minrate", settings.Bitrate.ToString(CultureInfo.InvariantCulture), "-maxrate", settings.Bitrate.ToString(CultureInfo.InvariantCulture), "-bufsize", settings.Bitrate.ToString(CultureInfo.InvariantCulture), "-svtav1-params", "lp=2:lookahead=0:enable-tf=0:pred-struct=1"]);
            if (choice.Name.EndsWith("_mf")) args.AddRange(["-hw_encoding", choice.Hardware ? "1" : "0"]);
            if (choice.Name.EndsWith("_qsv")) args.AddRange(["-async_depth", "1", "-look_ahead", "0"]);
            if (choice.Name.EndsWith("_nvenc")) args.AddRange(["-tune", "ull", "-preset", "p1", "-zerolatency", "1"]);
            args.AddRange(["-flush_packets", "1"]);
            if (!_av1) args.AddRange(["-muxdelay", "0", "-muxpreload", "0", "-mpegts_flags", "resend_headers"]);
            args.AddRange(["-f", _av1 ? "obu" : "mpegts", "pipe:1"]);
            _arguments = args.ToArray();
        }
        public void Add(Subscription subscriber)
        {
            lock (_gate)
            {
                _subscribers.Add(subscriber); _pump ??= Task.Run(PumpAsync);
            }
        }
        public void Remove(Subscription subscriber) { lock (_gate) { _subscribers.Remove(subscriber); subscriber.Pipe.Writer.TryComplete(); } }
        private bool AnyVisible { get { lock (_gate) return _subscribers.Any(s => s.Visible); } }
        private async Task PumpAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    if (!AnyVisible) { await Task.Delay(150, _stop.Token).ConfigureAwait(false); continue; }
                    using var process = new Process { StartInfo = NativeVideoRuntime.StartInfo(_executable, _arguments) };
                    _process = process;
                    lock (_gate) _obu.Reset();
                    process.Start();
                    var errors = NativeVideoRuntime.ReadErrorsAsync(process.StandardError, _stop.Token);
                    using var kill = _stop.Token.Register(() => Kill(process));
                    var idleWatch = Task.Run(async () =>
                    {
                        var since = Stopwatch.GetTimestamp();
                        while (!_stop.IsCancellationRequested && !process.HasExited)
                        {
                            if (AnyVisible) since = Stopwatch.GetTimestamp();
                            else if (Stopwatch.GetElapsedTime(since).TotalSeconds > 1.5) { Kill(process); return; }
                            await Task.Delay(250, _stop.Token).ConfigureAwait(false);
                        }
                    }, _stop.Token);
                    var buffer = new byte[32768]; int count;
                    while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, _stop.Token).ConfigureAwait(false)) > 0)
                    {
                        lock (_gate)
                        {
                            var packets = _av1 ? _obu.AppendTemporalUnits(buffer.AsSpan(0, count)) : new[] { buffer.AsSpan(0, count).ToArray() };
                            foreach (var bytes in packets) foreach (var subscriber in _subscribers) if (subscriber.Visible) subscriber.Pipe.Writer.TryWrite(bytes);
                        }
                    }
                    await process.WaitForExitAsync(_stop.Token).ConfigureAwait(false);
                    var error = await errors.ConfigureAwait(false);
                    try { await idleWatch.ConfigureAwait(false); } catch (OperationCanceledException) { }
                    if (AnyVisible && !_stop.IsCancellationRequested) throw new IOException("El codificador de vídeo terminó: " + error[..Math.Min(800, error.Length)]);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { lock (_gate) foreach (var subscriber in _subscribers) subscriber.Pipe.Writer.TryComplete(error); }
            finally { lock (_gate) foreach (var subscriber in _subscribers) subscriber.Pipe.Writer.TryComplete(); }
        }
        private static void Kill(Process process) { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _stop.Cancel(); if (_process is not null) Kill(_process);
            if (_pump is null) _stop.Dispose(); else _ = _pump.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
        }
    }
}

internal sealed class DecodedVideoFrame : IDisposable
{
    private byte[]? _bytes;
    public byte[] Bytes => _bytes ?? throw new ObjectDisposedException(nameof(DecodedVideoFrame));
    public int Width { get; }
    public int Height { get; }
    public DecodedVideoFrame(byte[] bytes, int width, int height) { _bytes = bytes; Width = width; Height = height; }
    public void Dispose() { if (Interlocked.Exchange(ref _bytes, null) is { } bytes) ArrayPool<byte>.Shared.Return(bytes); }
}

internal sealed class NativeVideoDecoder : IAsyncDisposable
{
    private readonly Process _process;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _read;
    private readonly Task<string> _errors;
    private readonly VideoHeader _header;
    private bool _ivfStarted;
    private long _ivfFrame;
    private volatile string _diagnostic = string.Empty;
    internal string Diagnostic => "Decoder exited=" + _process.HasExited + "; reader=" + _read.Status + "; " + _diagnostic;
    public NativeVideoDecoder(string executable, VideoHeader header, Action<DecodedVideoFrame> frame)
    {
        _header = header;
        if (header.Width is < 2 or > 3840 || header.Height is < 2 or > 2160 || header.Width * (long)header.Height > 3840L * 2160) throw new InvalidDataException("Tamaño de vídeo no válido.");
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-hwaccel", "auto" };
        if (header.Codec != VideoCodec.AV1) args.AddRange(["-fflags", "nobuffer", "-flags", "low_delay"]);
        args.AddRange(["-probesize", "32768", "-analyzeduration", "1", "-fpsprobesize", "0", "-max_pixels", "8294400", "-threads", "2", "-f", header.Codec == VideoCodec.AV1 ? "ivf" : "mpegts"]);
        args.AddRange(["-i", "pipe:0", "-an", "-vf", $"scale={header.Width}:{header.Height}", "-pix_fmt", "bgra", "-fps_mode", "passthrough", "-f", "rawvideo", "pipe:1"]);
        _process = Process.Start(NativeVideoRuntime.StartInfo(executable, args)) ?? throw new IOException("No se pudo iniciar el decodificador.");
        _errors = NativeVideoRuntime.ReadErrorsAsync(_process.StandardError, _stop.Token, text => _diagnostic = text);
        _read = Task.Run(async () =>
        {
            var length = checked(header.Width * header.Height * 4);
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var bytes = ArrayPool<byte>.Shared.Rent(length); var offset = 0;
                    try
                    {
                        while (offset < length)
                        {
                            var count = await _process.StandardOutput.BaseStream.ReadAsync(bytes.AsMemory(offset, length - offset), _stop.Token).ConfigureAwait(false);
                            if (count == 0) return; offset += count;
                        }
                        var decoded = new DecodedVideoFrame(bytes, header.Width, header.Height); bytes = null!;
                        try { frame(decoded); } catch { decoded.Dispose(); throw; }
                    }
                    finally { if (bytes is not null) ArrayPool<byte>.Shared.Return(bytes); }
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) when (_stop.IsCancellationRequested) { }
        });
    }
    public async Task WriteAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        try
        {
            if (_header.Codec == VideoCodec.AV1)
            {
                if (!_ivfStarted)
                {
                    var header = new byte[32]; "DKIF"u8.CopyTo(header); BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 32); "AV01"u8.CopyTo(header.AsSpan(8));
                    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)_header.Width); BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (ushort)_header.Height);
                    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), (uint)Math.Clamp(_header.FramesPerSecond, 1, 144)); BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), 1);
                    await _process.StandardInput.BaseStream.WriteAsync(header, cancellationToken).ConfigureAwait(false); _ivfStarted = true;
                }
                var packetHeader = new byte[12]; BinaryPrimitives.WriteUInt32LittleEndian(packetHeader, (uint)bytes.Length); BinaryPrimitives.WriteInt64LittleEndian(packetHeader.AsSpan(4), _ivfFrame++);
                await _process.StandardInput.BaseStream.WriteAsync(packetHeader, cancellationToken).ConfigureAwait(false);
            }
            await _process.StandardInput.BaseStream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false); await _process.StandardInput.BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException) when (cancellationToken.IsCancellationRequested) { throw new OperationCanceledException(cancellationToken); }
        catch (IOException error)
        {
            var detail = _process.HasExited ? await _errors.ConfigureAwait(false) : string.Empty;
            throw new IOException("El decodificador de vídeo terminó. " + detail, error);
        }
    }
    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { _process.StandardInput.Close(); if (!_process.HasExited) _process.Kill(true); } catch (InvalidOperationException) { }
        try { await _read.ConfigureAwait(false); } catch (OperationCanceledException) { }
        try { await _errors.ConfigureAwait(false); } catch (OperationCanceledException) { }
        _process.Dispose(); _stop.Dispose();
    }
}
