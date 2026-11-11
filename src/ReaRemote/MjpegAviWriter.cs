using System.Drawing;
using System.IO;
using System.Text;

namespace ReaRemote;

internal sealed class MjpegAviWriter : IDisposable
{
    private readonly FileStream _stream;
    private readonly BinaryWriter _writer;
    private readonly int _framesPerSecond;
    private readonly List<IndexEntry> _index = [];
    private long _riffSizeOffset;
    private long _totalFramesOffset;
    private long _streamLengthOffset;
    private long _moviSizeOffset;
    private long _moviTypeOffset;
    private int _width;
    private int _height;
    private bool _headerWritten;
    private bool _disposed;

    public MjpegAviWriter(string path, int framesPerSecond = 10)
    {
        _framesPerSecond = Math.Clamp(framesPerSecond, 1, 60);
        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        _writer = new BinaryWriter(_stream, Encoding.ASCII, leaveOpen: false);
    }

    public int FrameCount => _index.Count;

    public void AddFrame(ReadOnlySpan<byte> jpeg)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            throw new InvalidDataException("El fotograma no es un JPEG válido.");
        }

        if (!_headerWritten)
        {
            using var memory = new MemoryStream(jpeg.ToArray(), writable: false);
            using var image = Image.FromStream(memory, useEmbeddedColorManagement: false, validateImageData: true);
            _width = image.Width;
            _height = image.Height;
            WriteHeader();
        }

        var chunkOffset = _stream.Position - _moviTypeOffset;
        WriteFourCc("00dc");
        _writer.Write(jpeg.Length);
        _writer.Write(jpeg);
        if ((jpeg.Length & 1) != 0)
        {
            _writer.Write((byte)0);
        }
        _index.Add(new IndexEntry((uint)chunkOffset, (uint)jpeg.Length));
    }

    private void WriteHeader()
    {
        WriteFourCc("RIFF");
        _riffSizeOffset = ReserveUInt32();
        WriteFourCc("AVI ");

        WriteFourCc("LIST");
        var hdrlSizeOffset = ReserveUInt32();
        var hdrlDataStart = _stream.Position;
        WriteFourCc("hdrl");

        WriteFourCc("avih");
        _writer.Write(56u);
        _writer.Write((uint)Math.Round(1_000_000d / _framesPerSecond));
        _writer.Write(0u);
        _writer.Write(0u);
        _writer.Write(0x10u);
        _totalFramesOffset = ReserveUInt32();
        _writer.Write(0u);
        _writer.Write(1u);
        _writer.Write(0u);
        _writer.Write((uint)_width);
        _writer.Write((uint)_height);
        for (var index = 0; index < 4; index++) _writer.Write(0u);

        WriteFourCc("LIST");
        var strlSizeOffset = ReserveUInt32();
        var strlDataStart = _stream.Position;
        WriteFourCc("strl");

        WriteFourCc("strh");
        _writer.Write(56u);
        WriteFourCc("vids");
        WriteFourCc("MJPG");
        _writer.Write(0u);
        _writer.Write(0u);
        _writer.Write(0u);
        _writer.Write(1u);
        _writer.Write((uint)_framesPerSecond);
        _writer.Write(0u);
        _streamLengthOffset = ReserveUInt32();
        _writer.Write(0u);
        _writer.Write(uint.MaxValue);
        _writer.Write(0u);
        _writer.Write((short)0);
        _writer.Write((short)0);
        _writer.Write((short)Math.Min(short.MaxValue, _width));
        _writer.Write((short)Math.Min(short.MaxValue, _height));

        WriteFourCc("strf");
        _writer.Write(40u);
        _writer.Write(40u);
        _writer.Write(_width);
        _writer.Write(_height);
        _writer.Write((ushort)1);
        _writer.Write((ushort)24);
        WriteFourCc("MJPG");
        _writer.Write((uint)Math.Min(uint.MaxValue, (long)_width * _height * 3));
        _writer.Write(0);
        _writer.Write(0);
        _writer.Write(0u);
        _writer.Write(0u);

        PatchUInt32(strlSizeOffset, checked((uint)(_stream.Position - strlDataStart)));
        PatchUInt32(hdrlSizeOffset, checked((uint)(_stream.Position - hdrlDataStart)));

        WriteFourCc("LIST");
        _moviSizeOffset = ReserveUInt32();
        _moviTypeOffset = _stream.Position;
        WriteFourCc("movi");
        _headerWritten = true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (_headerWritten)
        {
            var moviEnd = _stream.Position;
            WriteFourCc("idx1");
            _writer.Write(checked((uint)(_index.Count * 16)));
            foreach (var entry in _index)
            {
                WriteFourCc("00dc");
                _writer.Write(0x10u);
                _writer.Write(entry.Offset);
                _writer.Write(entry.Length);
            }

            PatchUInt32(_moviSizeOffset, checked((uint)(moviEnd - _moviTypeOffset)));
            PatchUInt32(_totalFramesOffset, checked((uint)_index.Count));
            PatchUInt32(_streamLengthOffset, checked((uint)_index.Count));
            PatchUInt32(_riffSizeOffset, checked((uint)(_stream.Length - 8)));
        }
        _writer.Dispose();
    }

    private long ReserveUInt32()
    {
        var offset = _stream.Position;
        _writer.Write(0u);
        return offset;
    }

    private void PatchUInt32(long offset, uint value)
    {
        var position = _stream.Position;
        _stream.Position = offset;
        _writer.Write(value);
        _stream.Position = position;
    }

    private void WriteFourCc(string value)
    {
        if (value.Length != 4)
        {
            throw new ArgumentException("FourCC debe tener cuatro caracteres.", nameof(value));
        }
        _writer.Write(Encoding.ASCII.GetBytes(value));
    }

    private sealed record IndexEntry(uint Offset, uint Length);
}
