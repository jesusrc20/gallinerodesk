using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Threading.Channels;

namespace ReaRemote;

internal sealed class SharedFrameCache : IDisposable
{
    private sealed class Entry { public readonly object Gate = new(); public long Timestamp; public byte[]? Frame; }
    private readonly ConcurrentDictionary<string, Entry> _entries = new();
    private readonly object _captureGate = new();
    private readonly Dictionary<string, (DesktopFrameSource.ReusableCapture Capture, long Used)> _captures = new();
    public byte[] Capture(Rectangle bounds, FrameStreamSettings settings)
    {
        var key = $"{bounds}:{settings.JpegQuality}:{settings.MaximumWidth}:{settings.MaximumHeight}";
        if (_entries.Count > 32)
            foreach (var old in _entries.Where(p => Stopwatch.GetElapsedTime(p.Value.Timestamp).TotalSeconds > 3).Select(p => p.Key).ToArray()) _entries.TryRemove(old, out _);
        var entry = _entries.GetOrAdd(key, _ => new Entry());
        lock (entry.Gate)
        {
            if (entry.Frame is not null && Stopwatch.GetElapsedTime(entry.Timestamp).TotalMilliseconds < Math.Max(15, settings.IntervalMilliseconds * .8)) return entry.Frame;
            lock (_captureGate)
            {
                var captureKey = $"{bounds}:{settings.MaximumWidth}:{settings.MaximumHeight}";
                if (!_captures.TryGetValue(captureKey, out var capture))
                {
                    if (_captures.Count >= 4) { var oldest = _captures.MinBy(p => p.Value.Used); oldest.Value.Capture.Dispose(); _captures.Remove(oldest.Key); }
                    capture = (new DesktopFrameSource.ReusableCapture(bounds, settings.MaximumWidth, settings.MaximumHeight), 0);
                }
                _captures[captureKey] = (capture.Capture, Environment.TickCount64);
                entry.Frame = capture.Capture.Capture(settings.JpegQuality);
            }
            entry.Timestamp = Stopwatch.GetTimestamp();
            return entry.Frame;
        }
    }
    public void Dispose() { lock (_captureGate) { foreach (var capture in _captures.Values) capture.Capture.Dispose(); _captures.Clear(); _entries.Clear(); } }
}

internal sealed class AuthenticationThrottle
{
    private sealed record Attempts(int Failures, DateTimeOffset Until);
    private readonly ConcurrentDictionary<string, Attempts> _attempts = new();
    private static string Address(string endpoint) => IPEndPoint.TryParse(endpoint, out var peer) ? peer.Address.ToString() : endpoint;
    public bool CanAttempt(string endpoint)
    {
        var key = Address(endpoint);
        if (_attempts.TryGetValue(key, out var attempts)) return attempts.Failures < 5 || attempts.Until <= DateTimeOffset.UtcNow;
        if (_attempts.Count < 512) return true;
        foreach (var expired in _attempts.Where(p => p.Value.Until <= DateTimeOffset.UtcNow).Select(p => p.Key).ToArray()) _attempts.TryRemove(expired, out _);
        return _attempts.Count < 512;
    }
    public void Record(string endpoint, bool success)
    {
        var key = Address(endpoint);
        if (success) { _attempts.TryRemove(key, out _); return; }
        _attempts.AddOrUpdate(key, _ => new(1, DateTimeOffset.UtcNow.AddMinutes(1)), (_, previous) =>
            previous.Until <= DateTimeOffset.UtcNow ? new(1, DateTimeOffset.UtcNow.AddMinutes(1)) : previous with { Failures = previous.Failures + 1 });
    }
}

internal sealed class SharedAudioHub
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Channel<byte[]>> _subscribers = new();
    private DesktopAudioCapture? _capture;
    private CancellationTokenSource? _stop;
    public sealed class Subscription : IDisposable
    {
        private Action? _dispose;
        public AudioFormatInfo Format { get; }
        public ChannelReader<byte[]> Reader { get; }
        public Subscription(AudioFormatInfo format, ChannelReader<byte[]> reader, Action dispose) { Format = format; Reader = reader; _dispose = dispose; }
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
    public Subscription Subscribe()
    {
        lock (_gate)
        {
            if (_capture is null)
            {
                _capture = new DesktopAudioCapture();
                _stop = new CancellationTokenSource();
                var capture = _capture;
                var token = _stop.Token;
                capture.Start();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await foreach (var bytes in capture.ReadAllAsync(token))
                            lock (_gate) foreach (var channel in _subscribers.Values) channel.Writer.TryWrite(bytes);
                    }
                    catch (OperationCanceledException) { }
                    finally { lock (_gate) if (ReferenceEquals(_capture, capture)) foreach (var channel in _subscribers.Values) channel.Writer.TryComplete(); }
                });
            }
            var id = Guid.NewGuid();
            var pipe = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(4) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest });
            _subscribers[id] = pipe;
            return new Subscription(_capture.Format, pipe.Reader, () =>
            {
                lock (_gate)
                {
                    _subscribers.Remove(id);
                    pipe.Writer.TryComplete();
                    if (_subscribers.Count == 0) Stop();
                }
            });
        }
    }
    public void Stop()
    {
        lock (_gate)
        {
            _stop?.Cancel(); _capture?.Dispose(); _capture = null;
            _stop?.Dispose(); _stop = null;
            foreach (var pipe in _subscribers.Values) pipe.Writer.TryComplete();
            _subscribers.Clear();
        }
    }
}
