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
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<FileReceipt>> _receipts = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _outgoing = new();

    public FileTransferManager(SessionWriter writer, CancellationToken sessionCancellation)
    {
        _writer = writer;
        _sessionCancellation = sessionCancellation;
    }

    public Func<FileOffer, Task<FileReceiveChoice>>? FileOffered { get; set; }
    public event Action<string>? StatusChanged;
    public event Action<TransferProgress>? ProgressChanged;
    public event Action<string>? FileSaved;
    public bool RequireReceipts { get; set; }
    private readonly ConcurrentDictionary<Guid, long> _lastProgress = new();
    private void Report(TransferProgress progress)
    {
        var now = Environment.TickCount64;
        if (progress.Active && progress.Completed < progress.Total && _lastProgress.TryGetValue(progress.Id, out var last) && now - last < 100) return;
        if (progress.Active) _lastProgress[progress.Id] = now; else _lastProgress.TryRemove(progress.Id, out _);
        ProgressChanged?.Invoke(progress);
    }

    public async Task CancelAsync(Guid id)
    {
        if (!_outgoing.ContainsKey(id) && !_incoming.ContainsKey(id)) return;
        if (_outgoing.TryGetValue(id, out var cancel)) { try { cancel.Cancel(); } catch (ObjectDisposedException) { } }
        if (_incoming.TryRemove(id, out var incoming))
        {
            await incoming.DisposeAsync().ConfigureAwait(false); TryDelete(incoming.PartialPath);
            Report(new(id, incoming.Offer.FileName, incoming.Received, incoming.Offer.Length, "Recibiendo", "Cancelado"));
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await _writer.WriteJsonAsync(MessageType.FileCancel, new FileCancel(id, "Cancelado por el usuario."), timeout.Token).ConfigureAwait(false);
    }

    public Task SendFileAsync(string path, string? destinationDirectory = null, Guid? downloadRequestId = null) => SendFileCoreAsync(path, false, null, destinationDirectory, downloadRequestId);

    public async Task SendDirectoryAsync(string path, string? destinationDirectory = null, Guid? downloadRequestId = null)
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
            await Task.Run(() => CreateDirectoryArchive(directory.FullName, archivePath, _sessionCancellation), _sessionCancellation).ConfigureAwait(false);
            await SendFileCoreAsync(archivePath, true, directory.Name, destinationDirectory, downloadRequestId);
        }
        finally
        {
            TryDelete(archivePath);
        }
    }

    private async Task SendFileCoreAsync(string path, bool isDirectoryArchive, string? directoryName, string? destinationDirectory, Guid? downloadRequestId)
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
        if (_outgoing.Count >= 16) throw new InvalidOperationException("Hay demasiadas transferencias en curso. Espera a que termine alguna.");
        using var transferCancellation = CancellationTokenSource.CreateLinkedTokenSource(_sessionCancellation);
        _outgoing[transferId] = transferCancellation;
        var receiptSource = new TaskCompletionSource<FileReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        _receipts[transferId] = receiptSource;
        var displayName = isDirectoryArchive ? directoryName ?? "Carpeta" : file.Name;
        var decisionSource = new TaskCompletionSource<FileDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pendingDecisions.TryAdd(transferId, decisionSource))
        {
            throw new InvalidOperationException("No se pudo crear la transferencia.");
        }

        try
        {
            Report(new(transferId, displayName, 0, file.Length, "Enviando", "Preparando"));
            await _writer.WriteJsonAsync(MessageType.FileOffer,
                new FileOffer(transferId, isDirectoryArchive ? displayName + ".zip" : file.Name, file.Length, isDirectoryArchive, directoryName, destinationDirectory, downloadRequestId), transferCancellation.Token);
            StatusChanged?.Invoke($"Preparando la recepción remota de {displayName}…");
            var decision = await decisionSource.Task.WaitAsync(TimeSpan.FromSeconds(90), transferCancellation.Token);
            if (!decision.Accepted)
            {
                throw new InvalidOperationException(decision.Message);
            }

            await using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[ChunkSize];
            long sent = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, transferCancellation.Token)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                var payload = new byte[16 + read];
                transferId.TryWriteBytes(payload);
                Buffer.BlockCopy(buffer, 0, payload, 16, read);
                await _writer.WriteAsync(MessageType.FileChunk, payload, transferCancellation.Token);
                sent += read;
                Report(new(transferId, displayName, sent, file.Length, "Enviando", "Transfiriendo"));
                StatusChanged?.Invoke($"Enviando {displayName}: {sent * 100 / Math.Max(1, file.Length)} %");
            }

            var digest = Convert.ToHexString(hash.GetHashAndReset());
            await _writer.WriteJsonAsync(MessageType.FileComplete, new FileComplete(transferId, sent, digest), transferCancellation.Token);
            if (RequireReceipts)
            {
                Report(new(transferId, displayName, sent, file.Length, "Enviando", "Verificando"));
                var receipt = await receiptSource.Task.WaitAsync(TimeSpan.FromSeconds(90), transferCancellation.Token).ConfigureAwait(false);
                if (!receipt.Success) throw new IOException(receipt.Message);
            }
            Report(new(transferId, displayName, sent, file.Length, "Enviando", "Completado"));
            StatusChanged?.Invoke($"{(isDirectoryArchive ? "Carpeta enviada" : "Archivo enviado")}: {displayName} ({sent:N0} bytes{(isDirectoryArchive ? " comprimidos" : string.Empty)}).");
        }
        catch (Exception exception)
        {
            Report(new(transferId, displayName, 0, file.Length, "Enviando", exception is OperationCanceledException ? "Cancelado" : "Error"));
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
            _receipts.TryRemove(transferId, out _); _outgoing.TryRemove(transferId, out _);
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
                await HandleCancelAsync(RemoteProtocol.ReadJson<FileCancel>(message));
                return true;
            case MessageType.FileReceipt:
                var receipt = RemoteProtocol.ReadJson<FileReceipt>(message);
                if (_receipts.TryGetValue(receipt.TransferId, out var completion)) completion.TrySetResult(receipt);
                return true;
            default:
                return false;
        }
    }

    private async Task HandleOfferAsync(FileOffer offer)
    {
        if (_incoming.Count >= 16 || offer.TransferId == Guid.Empty || offer.Length is < 0 or > MaximumFileLength || offer.FileName.Length > 512 || string.IsNullOrWhiteSpace(Path.GetFileName(offer.FileName)))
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

        try
        {
            await incoming.Gate.WaitAsync(_sessionCancellation).ConfigureAwait(false);
            try
            {
                if (incoming.Closed || !_incoming.ContainsKey(transferId)) return;
                var data = payload.AsMemory(16);
                if (incoming.Received + data.Length > incoming.Offer.Length) throw new InvalidDataException("Se recibieron más bytes de los ofrecidos.");
                await incoming.Stream.WriteAsync(data, _sessionCancellation).ConfigureAwait(false);
                incoming.Hash.AppendData(data.Span); incoming.Received += data.Length;
                Report(new(incoming.Offer.TransferId, incoming.Offer.FileName, incoming.Received, incoming.Offer.Length, "Recibiendo", "Transfiriendo"));
            }
            finally { incoming.Gate.Release(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { await CancelIncomingAsync(transferId, incoming, error.Message).ConfigureAwait(false); }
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
                throw new InvalidDataException("La verificación SHA-256 del archivo recibido falló.");
            }

            var destination = incoming.DestinationPath;
            if (incoming.Offer.IsDirectoryArchive)
            {
                var staging = destination + ".gallinerodesk-part-" + Guid.NewGuid().ToString("N");
                try
                {
                    ExtractDirectoryArchive(incoming.PartialPath, staging);
                    for (var attempt = 0; ; attempt++)
                    {
                        if (attempt >= 100) throw new IOException("No se pudo reservar un nombre libre para la carpeta.");
                        destination = RemoteFiles.UniqueDestination(Path.GetDirectoryName(incoming.DestinationPath)!, Path.GetFileName(incoming.DestinationPath));
                        try { Directory.Move(staging, destination); break; }
                        catch (IOException) when (Directory.Exists(destination) || File.Exists(destination)) { }
                    }
                }
                finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            }
            else
            {
                for (var attempt = 0; ; attempt++)
                {
                    if (attempt >= 100) throw new IOException("No se pudo reservar un nombre libre para el archivo.");
                    destination = RemoteFiles.UniqueDestination(Path.GetDirectoryName(incoming.DestinationPath)!, Path.GetFileName(incoming.DestinationPath));
                    try { File.Move(incoming.PartialPath, destination); break; }
                    catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { }
                }
            }
            TryDelete(incoming.PartialPath);
            Report(new(completed.TransferId, incoming.Offer.FileName, incoming.Received, incoming.Offer.Length, "Recibiendo", "Completado", destination));
            FileSaved?.Invoke(destination);
            StatusChanged?.Invoke($"Recibido y verificado: {destination}");
            await _writer.WriteJsonAsync(MessageType.FileReceipt, new FileReceipt(completed.TransferId, true, "Guardado y verificado con SHA-256.", destination), _sessionCancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            TryDelete(incoming.PartialPath);
            Report(new(completed.TransferId, incoming.Offer.FileName, incoming.Received, incoming.Offer.Length, "Recibiendo", "Error"));
            StatusChanged?.Invoke("No se pudo guardar el archivo: " + error.Message);
            await _writer.WriteJsonAsync(MessageType.FileReceipt, new FileReceipt(completed.TransferId, false, error.Message), _sessionCancellation).ConfigureAwait(false);
        }
        finally { await incoming.DisposeAsync().ConfigureAwait(false); }
    }

    private async Task HandleCancelAsync(FileCancel cancel)
    {
        if (_outgoing.TryGetValue(cancel.TransferId, out var cancellation)) cancellation.Cancel();
        if (_receipts.TryGetValue(cancel.TransferId, out var receipt)) receipt.TrySetException(new IOException(cancel.Reason));
        if (_pendingDecisions.TryGetValue(cancel.TransferId, out var pending))
        {
            pending.TrySetException(new IOException(cancel.Reason));
        }
        if (_incoming.TryRemove(cancel.TransferId, out var incoming))
        {
            await incoming.DisposeAsync().ConfigureAwait(false);
            TryDelete(incoming.PartialPath);
            Report(new(cancel.TransferId, incoming.Offer.FileName, incoming.Received, incoming.Offer.Length, "Recibiendo", "Cancelado"));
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

    private static void CreateDirectoryArchive(string directory, string archivePath, CancellationToken token)
    {
        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
        long total = 0; var count = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var path in Directory.EnumerateFileSystemEntries(directory, "*", options))
        {
            token.ThrowIfCancellationRequested(); if (++count > 100_000) throw new InvalidDataException("La carpeta contiene más de 100.000 elementos.");
            var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
            if (Directory.Exists(path)) { archive.CreateEntry(relative + "/"); continue; }
            var size = new FileInfo(path).Length; total = checked(total + size);
            if (total > MaximumFileLength) throw new InvalidDataException("La carpeta supera el límite de 4 GiB.");
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = archive.CreateEntry(relative, CompressionLevel.Fastest).Open();
            var buffer = new byte[65536]; int read; long copied = 0;
            while ((read = input.Read(buffer)) > 0) { token.ThrowIfCancellationRequested(); copied += read; if (copied > size) throw new IOException("Un archivo cambió durante la compresión. Vuelve a enviarlo."); output.Write(buffer, 0, read); }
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
            if (archive.Entries.Count > 100_000) throw new InvalidDataException("La carpeta contiene demasiados archivos.");
            long expanded = 0;
            foreach (var entry in archive.Entries)
            {
                var segments = entry.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                if ((entry.ExternalAttributes >> 16 & 0xF000) == 0xA000 || segments.Any(segment => segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                    throw new InvalidDataException("La carpeta comprimida contiene un nombre o enlace no permitido.");
                expanded = checked(expanded + entry.Length);
                if (expanded > MaximumFileLength) throw new InvalidDataException("La carpeta descomprimida supera el límite de 4 GiB.");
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
        foreach (var outgoing in _outgoing.Values) outgoing.Cancel();
        foreach (var receipt in _receipts.Values) receipt.TrySetCanceled();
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
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public bool Closed { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try { if (Closed) return; Closed = true; await Stream.DisposeAsync().ConfigureAwait(false); Hash.Dispose(); }
            finally { Gate.Release(); }
        }
    }
}
