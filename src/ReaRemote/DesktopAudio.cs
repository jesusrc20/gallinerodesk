using System.Threading.Channels;
using NAudio.Wave;

namespace ReaRemote;

internal sealed class DesktopAudioCapture : IDisposable
{
    private readonly WasapiLoopbackCapture _capture;
    private readonly Channel<byte[]> _chunks;
    private bool _started;

    public DesktopAudioCapture()
    {
        _capture = new WasapiLoopbackCapture();
        _chunks = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(24)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _capture.DataAvailable += (_, args) =>
        {
            if (args.BytesRecorded <= 0)
            {
                return;
            }
            var copy = new byte[args.BytesRecorded];
            Buffer.BlockCopy(args.Buffer, 0, copy, 0, args.BytesRecorded);
            _chunks.Writer.TryWrite(copy);
        };
        _capture.RecordingStopped += (_, _) => _chunks.Writer.TryComplete();
    }

    public AudioFormatInfo Format
    {
        get
        {
            var format = _capture.WaveFormat;
            return new AudioFormatInfo(
                format.SampleRate,
                format.BitsPerSample,
                format.Channels,
                (int)format.Encoding,
                format.AverageBytesPerSecond,
                format.BlockAlign);
        }
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }
        _capture.StartRecording();
        _started = true;
    }

    public IAsyncEnumerable<byte[]> ReadAllAsync(CancellationToken cancellationToken)
        => _chunks.Reader.ReadAllAsync(cancellationToken);

    public void Dispose()
    {
        if (_started)
        {
            try
            {
                _capture.StopRecording();
            }
            catch
            {
            }
        }
        _capture.Dispose();
        _chunks.Writer.TryComplete();
    }
}

internal sealed class RemoteAudioPlayer : IDisposable
{
    private readonly object _gate = new();
    private WaveOutEvent? _output;
    private BufferedWaveProvider? _buffer;
    private bool _muted;

    public void Configure(AudioFormatInfo info)
    {
        lock (_gate)
        {
            _output?.Dispose();
            var format = WaveFormat.CreateCustomFormat(
                (WaveFormatEncoding)info.Encoding,
                info.SampleRate,
                info.Channels,
                info.AverageBytesPerSecond,
                info.BlockAlign,
                info.BitsPerSample);
            _buffer = new BufferedWaveProvider(format)
            {
                DiscardOnBufferOverflow = true
            };
            _output = new WaveOutEvent { DesiredLatency = 120, NumberOfBuffers = 3, Volume = _muted ? 0f : 1f };
            _output.Init(_buffer);
            _output.Play();
        }
    }

    public void AddSamples(byte[] data)
    {
        lock (_gate)
        {
            _buffer?.AddSamples(data, 0, data.Length);
        }
    }

    public void SetMuted(bool muted)
    {
        lock (_gate)
        {
            _muted = muted;
            if (_output is not null)
            {
                _output.Volume = muted ? 0f : 1f;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _output?.Stop();
            _output?.Dispose();
            _output = null;
            _buffer = null;
        }
    }
}
