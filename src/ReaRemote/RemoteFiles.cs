using System.IO;

namespace ReaRemote;

internal static class RemoteFiles
{
    public static DirectoryResponse List(DirectoryRequest request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.Path))
                return new(request.RequestId, string.Empty, null, DriveInfo.GetDrives().Where(d => d.IsReady)
                    .Select(d => new RemoteFileEntry(d.Name, d.RootDirectory.FullName, true, 0, DateTimeOffset.MinValue)).ToArray());
            var path = Path.GetFullPath(request.Path);
            var directory = new DirectoryInfo(path);
            var entries = new List<RemoteFileEntry>();
            foreach (var item in directory.EnumerateFileSystemInfos().Take(5000))
            {
                try { entries.Add(new(item.Name, item.FullName, (item.Attributes & FileAttributes.Directory) != 0, item is FileInfo file ? file.Length : 0, item.LastWriteTimeUtc)); }
                catch (Exception error) when (error is UnauthorizedAccessException or IOException) { }
            }
            return new(request.RequestId, path, directory.Parent?.FullName, entries.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return new(request.RequestId, request.Path ?? string.Empty, null, [], error.Message); }
    }

    public static FileReceiveChoice Receive(FileOffer offer, string defaultDirectory)
    {
        try
        {
            var directory = string.IsNullOrWhiteSpace(offer.DestinationDirectory) ? defaultDirectory : Path.GetFullPath(offer.DestinationDirectory);
            if (string.IsNullOrWhiteSpace(offer.DestinationDirectory)) Directory.CreateDirectory(directory);
            else if (!Directory.Exists(directory)) return new(false, null, "La carpeta de destino ya no está disponible.");
            var root = Path.GetPathRoot(directory);
            if (root is { Length: 3 } && new DriveInfo(root).AvailableFreeSpace < offer.Length)
                return new(false, null, "No hay espacio suficiente para recibir el archivo.");
            var name = Path.GetFileName(offer.IsDirectoryArchive ? offer.DirectoryName : offer.FileName);
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
                return new(false, null, "El nombre del archivo no es válido.");
            var target = UniqueDestination(directory, name);
            return new(true, target, "Recepción autorizada por los permisos de la sesión.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return new(false, null, error.Message); }
    }

    public static string UniqueDestination(string directory, string name)
    {
        var target = Path.Combine(directory, name);
        for (var i = 1; File.Exists(target) || Directory.Exists(target); i++)
            target = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        return target;
    }
}
