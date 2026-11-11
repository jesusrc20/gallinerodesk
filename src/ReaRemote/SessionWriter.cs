using System.IO;

namespace ReaRemote;

internal sealed class SessionWriter : IDisposable
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SessionWriter(Stream stream)
    {
        _stream = stream;
    }

    public async Task WriteAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await RemoteProtocol.WriteAsync(_stream, type, payload, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task WriteJsonAsync<T>(MessageType type, T value, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await RemoteProtocol.WriteJsonAsync(_stream, type, value, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
