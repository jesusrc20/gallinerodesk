using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace ReaRemote;

internal sealed class FileTransferManager : IAsyncDisposable
{
    private const int ChunkSize = 64 * 1024;
    private const long MaximumFileLength = 4L * 1024 * 1024 * 1024;
    private readonly SessionWriter _writer;
    private readonly CancellationToken _sessionCancellation;
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<FileDecision>> _pendingDecisions = new();
    private readonly ConcurrentDictionary<Guid, IncomingTransfer> _incoming = new();

    public FileTransferManager(SessionWriter writer, CancellationToken sessionCancellation)
    {
        _writer = writer;
        _sessionCancellation = sessionCancellation;
    }

    public Func<FileOffer, Task<FileReceiveChoice>>? FileOffered { get; set; }
    public event Action<string>? StatusChanged;

    public Task SendFileAsync(string path) => SendFileCoreAsync(path, false, null);

    public async Task SendDirectoryAsync(string path)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            throw new DirectoryNotFoundException("La carpeta ya no existe.");
        }

        var temporaryDirectory = Path.Combine(Path.GetTempPath(), "GallineroDesk", "Outgoing");
        Directory.CreateDirectory(temporaryDirectory);
        var archivePath = Path.Combine(temporaryDirectory, $"{Guid.NewGuid():N}.zip");
        try
        {
            StatusChanged?.Invoke($"Comprimiendo la carpeta {directory.Name}…");
            ZipFile.CreateFromDirectory(directory.FullName, archivePath, CompressionLevel.Fastest, includeBaseDirectory: false);
            await SendFileCoreAsync(archivePath, true, directory.Name);
        }
        finally
        {
            TryDelete(archivePath);
        }
    }

    private async Task SendFileCoreAsync(string path, bool isDirectoryArchive, string? directoryName)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException("El archivo ya no existe.", path);
        }
        if (file.Length > MaximumFileLength)
        {
            throw new InvalidOperationException("El archivo supera el límite de 4 GiB.");
        }

        var transferId = Guid.NewGuid();
        var decisionSource = new TaskCompletionSource<FileDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pendingDecisions.TryAdd(transferId, decisionSource))
        {
            throw new InvalidOperationException("No se pudo crear la transferencia.");
        }

        try
        {
            var displayName = isDirectoryArchive ? directoryName ?? "Carpeta" : file.Name;
            await _writer.WriteJsonAsync(MessageType.FileOffer,
                new FileOffer(transferId, isDirectoryArchive ? displayName + ".zip" : file.Name, file.Length, isDirectoryArchive, directoryName), _sessionCancellation);
            StatusChanged?.Invoke($"Esperando aceptación para enviar {displayName}…");
            var decision = await decisionSource.Task.WaitAsync(TimeSpan.FromSeconds(90), _sessionCancellation);
            if (!decision.Accepted)
            {
                throw new InvalidOperationException(decision.Message);
            }

            await using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[ChunkSize];
            long sent = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, _sessionCancellation)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                var payload = new byte[16 + read];
                transferId.TryWriteBytes(payload);
                Buffer.BlockCopy(buffer, 0, payload, 16, read);
                await _writer.WriteAsync(MessageType.FileChunk, payload, _sessionCancellation);
                sent += read;
                StatusChanged?.Invoke($"Enviando {displayName}: {sent * 100 / Math.Max(1, file.Length)} %");
            }

            var digest = Convert.ToHexString(hash.GetHashAndReset());
            await _writer.WriteJsonAsync(MessageType.FileComplete, new FileComplete(transferId, sent, digest), _sessionCancellation);
            StatusChanged?.Invoke($"{(isDirectoryArchive ? "Carpeta enviada" : "Archivo enviado")}: {displayName} ({sent:N0} bytes{(isDirectoryArchive ? " comprimidos" : string.Empty)}).");
        }
        catch (Exception exception)
        {
            try
            {
                using var cancelTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _writer.WriteJsonAsync(MessageType.FileCancel, new FileCancel(transferId, exception.Message), cancelTimeout.Token);
            }
            catch
            {
            }
            throw;
        }
        finally
        {
            _pendingDecisions.TryRemove(transferId, out _);
        }
    }

    public async Task<bool> HandleMessageAsync(WireMessage message)
    {
        switch (message.Type)
        {
            case MessageType.FileOffer:
                await HandleOfferAsync(RemoteProtocol.ReadJson<FileOffer>(message));
                return true;
            case MessageType.FileDecision:
                var decision = RemoteProtocol.ReadJson<FileDecision>(message);
                if (_pendingDecisions.TryGetValue(decision.TransferId, out var pending))
                {
                    pending.TrySetResult(decision);
                }
                return true;
            case MessageType.FileChunk:
                await HandleChunkAsync(message.Payload);
                return true;
            case MessageType.FileComplete:
                await HandleCompleteAsync(RemoteProtocol.ReadJson<FileComplete>(message));
                return true;
            case MessageType.FileCancel:
                HandleCancel(RemoteProtocol.ReadJson<FileCancel>(message));
                return true;
            default:
                return false;
        }
    }

    private async Task HandleOfferAsync(FileOffer offer)
    {
        if (offer.Length is < 0 or > MaximumFileLength || string.IsNullOrWhiteSpace(Path.GetFileName(offer.FileName)))
        {
            await _writer.WriteJsonAsync(MessageType.FileDecision,
                new FileDecision(offer.TransferId, false, "Oferta de archivo no válida."), _sessionCancellation);
            return;
        }

        var safeDirectoryName = string.IsNullOrWhiteSpace(offer.DirectoryName) ? null : Path.GetFileName(offer.DirectoryName.Trim());
        if (offer.IsDirectoryArchive && (string.IsNullOrWhiteSpace(safeDirectoryName) || safeDirectoryName is "." or ".." ||
            safeDirectoryName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            await _writer.WriteJsonAsync(MessageType.FileDecision,
                new FileDecision(offer.TransferId, false, "La carpeta ofrecida no tiene un nombre válido."), _sessionCancellation);
            return;
        }
        var safeOffer = offer with { FileName = Path.GetFileName(offer.FileName), DirectoryName = safeDirectoryName };
        var choice = FileOffered is null
            ? new FileReceiveChoice(false, null, "El receptor no habilitó transferencias.")
            : await FileOffered(safeOffer);
        if (!choice.Accepted || string.IsNullOrWhiteSpace(choice.DestinationPath))
        {
            await _writer.WriteJsonAsync(MessageType.FileDecision,
                new FileDecision(offer.TransferId, false, choice.Message), _sessionCancellation);
            return;
        }

        var destination = Path.GetFullPath(choice.DestinationPath);
        if (safeOffer.IsDirectoryArchive ? Directory.Exists(destination) || File.Exists(destination) : File.Exists(destination))
        {
            await _writer.WriteJsonAsync(MessageType.FileDecision,
                new FileDecision(offer.TransferId, false, "El archivo de destino ya existe."), _sessionCancellation);
            return;
        }

        var partialPath = safeOffer.IsDirectoryArchive
            ? Path.Combine(Path.GetTempPath(), "GallineroDesk", "Incoming", $"{offer.TransferId:N}.zip.part")
            : destination + $".gallinerodesk-part-{offer.TransferId:N}";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(partialPath)!);
            var stream = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, ChunkSize, useAsync: true);
            var incoming = new IncomingTransfer(safeOffer, destination, partialPath, stream);
            if (!_incoming.TryAdd(offer.TransferId, incoming))
            {
                await incoming.DisposeAsync();
                throw new InvalidOperationException("La transferencia ya existe.");
            }
            await _writer.WriteJsonAsync(MessageType.FileDecision,
                new FileDecision(offer.TransferId, true, "Transferencia aceptada."), _sessionCancellation);
            StatusChanged?.Invoke($"Recibiendo {safeOffer.FileName}…");
        }
        catch (Exception exception)
        {
            await _writer.WriteJsonAsync(MessageType.FileDecision,
                new FileDecision(offer.TransferId, false, $"No se pudo crear el destino: {exception.Message}"), _sessionCancellation);
        }
    }

    private async Task HandleChunkAsync(byte[] payload)
    {
        if (payload.Length < 16)
        {
            return;
        }
        var transferId = new Guid(payload.AsSpan(0, 16));
        if (!_incoming.TryGetValue(transferId, out var incoming))
        {
            return;
        }

        var data = payload.AsMemory(16);
        if (incoming.Received + data.Length > incoming.Offer.Length)
        {
            await CancelIncomingAsync(transferId, incoming, "Se recibieron más bytes de los ofrecidos.");
            return;
        }

        await incoming.Stream.WriteAsync(data, _sessionCancellation);
        incoming.Hash.AppendData(data.Span);
        incoming.Received += data.Length;
        StatusChanged?.Invoke($"Recibiendo {incoming.Offer.FileName}: {incoming.Received * 100 / Math.Max(1, incoming.Offer.Length)} %");
    }

    private async Task HandleCompleteAsync(FileComplete completed)
    {
        if (!_incoming.TryRemove(completed.TransferId, out var incoming))
        {
            return;
        }

        try
        {
            await incoming.Stream.FlushAsync(_sessionCancellation);
            await incoming.Stream.DisposeAsync();
            var actualHash = Convert.ToHexString(incoming.Hash.GetHashAndReset());
            incoming.Hash.Dispose();
            if (incoming.Received != incoming.Offer.Length || completed.Length != incoming.Received ||
                !string.Equals(actualHash, completed.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(incoming.PartialPath);
                StatusChanged?.Invoke($"Se descartó {incoming.Offer.FileName}: la verificación SHA-256 falló.");
                return;
            }

            if (incoming.Offer.IsDirectoryArchive)
            {
                ExtractDirectoryArchive(incoming.PartialPath, incoming.DestinationPath);
                File.Delete(incoming.PartialPath);
                StatusChanged?.Invoke($"Carpeta recibida y verificada: {incoming.DestinationPath}");
            }
            else
            {
                File.Move(incoming.PartialPath, incoming.DestinationPath);
                StatusChanged?.Invoke($"Archivo recibido y verificado: {incoming.DestinationPath}");
            }
        }
        catch
        {
            TryDelete(incoming.PartialPath);
            throw;
        }
    }

    private void HandleCancel(FileCancel cancel)
    {
        if (_pendingDecisions.TryGetValue(cancel.TransferId, out var pending))
        {
            pending.TrySetException(new IOException(cancel.Reason));
        }
        if (_incoming.TryRemove(cancel.TransferId, out var incoming))
        {
            incoming.Stream.Dispose();
            incoming.Hash.Dispose();
            TryDelete(incoming.PartialPath);
        }
        StatusChanged?.Invoke($"Transferencia cancelada: {cancel.Reason}");
    }

    private async Task CancelIncomingAsync(Guid id, IncomingTransfer incoming, string reason)
    {
        _incoming.TryRemove(id, out _);
        await incoming.DisposeAsync();
        TryDelete(incoming.PartialPath);
        await _writer.WriteJsonAsync(MessageType.FileCancel, new FileCancel(id, reason), _sessionCancellation);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
        }
    }

    private static void ExtractDirectoryArchive(string archivePath, string destinationPath)
    {
        if (Directory.Exists(destinationPath) || File.Exists(destinationPath))
        {
            throw new IOException("El destino de la carpeta ya existe.");
        }

        Directory.CreateDirectory(destinationPath);
        var root = Path.GetFullPath(destinationPath) + Path.DirectorySeparatorChar;
        try
        {
            using var archive = ZipFile.OpenRead(archivePath);
            foreach (var entry in archive.Entries)
            {
                var target = Path.GetFullPath(Path.Combine(destinationPath, entry.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("La carpeta comprimida contiene una ruta no segura.");
                }
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: false);
            }
        }
        catch
        {
            try
            {
                Directory.Delete(destinationPath, recursive: true);
            }
            catch
            {
            }
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var pending in _pendingDecisions.Values)
        {
            pending.TrySetCanceled();
        }
        foreach (var pair in _incoming)
        {
            await pair.Value.DisposeAsync();
            TryDelete(pair.Value.PartialPath);
        }
        _pendingDecisions.Clear();
        _incoming.Clear();
    }

    private sealed class IncomingTransfer
    {
        public IncomingTransfer(FileOffer offer, string destinationPath, string partialPath, FileStream stream)
        {
            Offer = offer;
            DestinationPath = destinationPath;
            PartialPath = partialPath;
            Stream = stream;
            Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        }

        public FileOffer Offer { get; }
        public string DestinationPath { get; }
        public string PartialPath { get; }
        public FileStream Stream { get; }
        public IncrementalHash Hash { get; }
        public long Received { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Stream.DisposeAsync();
            Hash.Dispose();
        }
    }
}
