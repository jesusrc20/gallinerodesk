using System.Diagnostics;

namespace ReaRemote;

internal readonly record struct FrameStreamSettings(
    int IntervalMilliseconds,
    int JpegQuality,
    int MaximumWidth,
    int MaximumHeight)
{
    public int FramesPerSecond => Math.Max(1, (int)Math.Round(1000d / IntervalMilliseconds));
}

internal sealed class AdaptiveStreamController
{
    private readonly object _gate = new();
    private readonly Dictionary<long, long> _pendingFrames = [];
    private PerformanceMode _mode;
    private long _nextSequence;
    private long _lastTelemetryTimestamp;
    private double _smoothedRoundTripMilliseconds = 55;
    private double _streamPressure;

    public AdaptiveStreamController(PerformanceMode mode)
    {
        _mode = Normalize(mode);
    }

    public void SetMode(PerformanceMode mode)
    {
        lock (_gate)
        {
            _mode = Normalize(mode);
            _streamPressure = 0;
        }
    }

    public long RegisterFrame()
    {
        lock (_gate)
        {
            var sequence = ++_nextSequence;
            _pendingFrames[sequence] = Stopwatch.GetTimestamp();
            if (_pendingFrames.Count > 96)
            {
                foreach (var expired in _pendingFrames.Keys.Order().Take(_pendingFrames.Count - 64).ToArray())
                {
                    _pendingFrames.Remove(expired);
                }
            }
            return sequence;
        }
    }

    public void Acknowledge(long sequence)
    {
        lock (_gate)
        {
            if (!_pendingFrames.Remove(sequence, out var sentAt))
            {
                return;
            }

            var roundTrip = Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds;
            if (roundTrip is > 0 and < 30_000)
            {
                _smoothedRoundTripMilliseconds = (_smoothedRoundTripMilliseconds * 0.78) + (roundTrip * 0.22);
            }

            foreach (var older in _pendingFrames.Keys.Where(item => item < sequence - 24).ToArray())
            {
                _pendingFrames.Remove(older);
            }
        }
    }

    public void ObserveFrame(int byteLength, TimeSpan captureAndSendTime, FrameStreamSettings settings)
    {
        lock (_gate)
        {
            var overloaded = byteLength > 850_000 || captureAndSendTime.TotalMilliseconds > settings.IntervalMilliseconds * 1.15;
            _streamPressure = overloaded
                ? Math.Min(1d, _streamPressure + 0.18)
                : Math.Max(0d, _streamPressure - 0.07);
        }
    }

    public FrameStreamSettings GetSettings()
    {
        lock (_gate)
        {
            var settings = _mode switch
            {
                PerformanceMode.Efficiency => new FrameStreamSettings(125, 50, 1280, 720),
                PerformanceMode.Responsive => new FrameStreamSettings(42, 54, 1440, 810),
                _ => new FrameStreamSettings(67, 64, 1600, 900)
            };

            var congestion = _smoothedRoundTripMilliseconds switch
            {
                > 320 => 3d,
                > 180 => 2d,
                > 95 => 1.35d,
                _ => 1d
            };
            congestion = Math.Max(congestion, 1d + (_streamPressure * 1.6));
            if (_pendingFrames.Count > 6)
            {
                congestion = Math.Max(congestion, 2.2d);
            }
            else if (_pendingFrames.Count > 3)
            {
                congestion = Math.Max(congestion, 1.45d);
            }

            var interval = Math.Clamp((int)Math.Round(settings.IntervalMilliseconds * congestion), settings.IntervalMilliseconds, 300);
            var qualityPenalty = (int)Math.Round((congestion - 1d) * 11d);
            var quality = Math.Clamp(settings.JpegQuality - qualityPenalty, 32, 78);
            var width = settings.MaximumWidth;
            var height = settings.MaximumHeight;
            if (congestion >= 2.2d)
            {
                width = Math.Min(width, 960);
                height = Math.Min(height, 540);
            }
            else if (congestion >= 1.4d)
            {
                width = Math.Min(width, 1280);
                height = Math.Min(height, 720);
            }

            return new FrameStreamSettings(interval, quality, width, height);
        }
    }

    public bool TryCreateTelemetry(out PerformanceTelemetryMessage telemetry)
    {
        lock (_gate)
        {
            var now = Stopwatch.GetTimestamp();
            if (_lastTelemetryTimestamp != 0 && Stopwatch.GetElapsedTime(_lastTelemetryTimestamp, now) < TimeSpan.FromMilliseconds(650))
            {
                telemetry = null!;
                return false;
            }
            _lastTelemetryTimestamp = now;
            var settings = GetSettingsLocked();
            telemetry = new PerformanceTelemetryMessage(
                _mode,
                Math.Round(_smoothedRoundTripMilliseconds),
                settings.FramesPerSecond,
                settings.JpegQuality,
                settings.MaximumWidth,
                settings.MaximumHeight);
            return true;
        }
    }

    private FrameStreamSettings GetSettingsLocked()
    {
        var settings = _mode switch
        {
            PerformanceMode.Efficiency => new FrameStreamSettings(125, 50, 1280, 720),
            PerformanceMode.Responsive => new FrameStreamSettings(42, 54, 1440, 810),
            _ => new FrameStreamSettings(67, 64, 1600, 900)
        };
        var congestion = _smoothedRoundTripMilliseconds switch
        {
            > 320 => 3d,
            > 180 => 2d,
            > 95 => 1.35d,
            _ => 1d
        };
        congestion = Math.Max(congestion, 1d + (_streamPressure * 1.6));
        if (_pendingFrames.Count > 6) congestion = Math.Max(congestion, 2.2d);
        else if (_pendingFrames.Count > 3) congestion = Math.Max(congestion, 1.45d);
        var interval = Math.Clamp((int)Math.Round(settings.IntervalMilliseconds * congestion), settings.IntervalMilliseconds, 300);
        var quality = Math.Clamp(settings.JpegQuality - (int)Math.Round((congestion - 1d) * 11d), 32, 78);
        var width = congestion >= 2.2d ? Math.Min(settings.MaximumWidth, 960) : congestion >= 1.4d ? Math.Min(settings.MaximumWidth, 1280) : settings.MaximumWidth;
        var height = congestion >= 2.2d ? Math.Min(settings.MaximumHeight, 540) : congestion >= 1.4d ? Math.Min(settings.MaximumHeight, 720) : settings.MaximumHeight;
        return new FrameStreamSettings(interval, quality, width, height);
    }

    private static PerformanceMode Normalize(PerformanceMode mode) => Enum.IsDefined(mode) ? mode : PerformanceMode.Balanced;
}
