using System.IO;

namespace ReaRemote;

// Raw AV1 uses size-delimited OBUs. Keep only sequence configuration for new
// observers; never replay an earlier user's desktop image to a late joiner.
internal sealed class Av1ObuFramer
{
    private byte[] _buffer = new byte[65536];
    private int _length;
    private readonly MemoryStream _unit = new();
    private bool _unitContainsSequence;
    public byte[]? SequenceHeader { get; private set; }
    public void Reset() { _length = 0; _unit.SetLength(0); _unitContainsSequence = false; SequenceHeader = null; }
    public IReadOnlyList<byte[]> AppendTemporalUnits(ReadOnlySpan<byte> bytes)
    {
        var units = new List<byte[]>();
        foreach (var packet in Append(bytes))
        {
            var type = (packet[0] >> 3) & 15;
            if (type == 2 && _unit.Length > 0)
            {
                var current = _unit.ToArray();
                var hasDelimiter = ((current[0] >> 3) & 15) == 2;
                var delimiterLength = hasDelimiter ? 2 : 0;
                using var complete = new MemoryStream();
                complete.Write(new byte[] { 0x12, 0 });
                if (!_unitContainsSequence && SequenceHeader is { } configuration) complete.Write(configuration);
                complete.Write(current.AsSpan(delimiterLength));
                units.Add(complete.ToArray()); _unit.SetLength(0); _unitContainsSequence = false;
            }
            if (_unit.Length + packet.Length > 12 * 1024 * 1024 - 4096) throw new InvalidDataException("La unidad temporal AV1 supera el tamaño permitido.");
            _unit.Write(packet); _unitContainsSequence |= type == 1;
        }
        return units;
    }
    public IReadOnlyList<byte[]> Append(ReadOnlySpan<byte> bytes)
    {
        const int limit = 12 * 1024 * 1024;
        if (_length + bytes.Length > limit) throw new InvalidDataException("El bloque AV1 supera el límite permitido.");
        if (_buffer.Length < _length + bytes.Length) Array.Resize(ref _buffer, Math.Min(limit, Math.Max(_buffer.Length * 2, _length + bytes.Length)));
        bytes.CopyTo(_buffer.AsSpan(_length)); _length += bytes.Length;
        var result = new List<byte[]>(); var consumed = 0;
        while (_length - consumed >= 2)
        {
            var header = _buffer[consumed];
            if ((header & 0x80) != 0 || (header & 2) == 0) throw new InvalidDataException("Cabecera AV1 no válida.");
            var position = consumed + 1 + ((header & 4) != 0 ? 1 : 0);
            ulong payload = 0; var shift = 0; var complete = false;
            while (position < _length && shift <= 49)
            {
                var value = _buffer[position++]; payload |= (ulong)(value & 127) << shift;
                if ((value & 128) == 0) { complete = true; break; } shift += 7;
            }
            if (!complete) break;
            if (payload > limit) throw new InvalidDataException("OBU AV1 demasiado grande.");
            var total = checked(position - consumed + (int)payload);
            if (total > _length - consumed) break;
            var packet = _buffer.AsSpan(consumed, total).ToArray();
            if (((header >> 3) & 15) == 1) SequenceHeader = packet;
            result.Add(packet); consumed += total;
        }
        if (consumed > 0) { _buffer.AsSpan(consumed, _length - consumed).CopyTo(_buffer); _length -= consumed; }
        return result;
    }
}
