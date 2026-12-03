using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace ReaRemote;
// The application fetches the original LGPL package directly from its vendor.
// No third-party binaries or modified libraries are published in our releases.
internal static class NativeVideoRuntime
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _executable;
    private static JsonDocument Catalog() => JsonDocument.Parse(Assembly.GetExecutingAssembly().GetManifestResourceStream("GallineroDesk.VideoRuntime.json")!);
    private static string DirectoryFor(JsonDocument catalog) => Path.Combine(AppDataPaths.LocalData, "video", catalog.RootElement.GetProperty("Version").GetString()!);
    public static bool Bundled => true; // An approved catalog is always shipped; the runtime is an optional download.
    public static async Task<string?> EnsureAsync(CancellationToken cancellationToken = default)
    {
        if (_executable is not null) return _executable;
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_executable is not null) return _executable;
            using var catalog = Catalog(); var directory = DirectoryFor(catalog);
            if (!await ValidAsync(directory, catalog, cancellationToken).ConfigureAwait(false)) return null;
            return _executable = Path.Combine(directory, "bin", "ffmpeg.exe");
        }
        finally { Gate.Release(); }
    }
    public static async Task InstallAsync(IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            using var catalog = Catalog(); var destination = DirectoryFor(catalog);
            if (await ValidAsync(destination, catalog, cancellationToken).ConfigureAwait(false)) { _executable = Path.Combine(destination, "bin", "ffmpeg.exe"); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            temporary = destination + ".download-" + Guid.NewGuid().ToString("N"); Directory.CreateDirectory(temporary);
            var archive = Path.Combine(temporary, "vendor.zip");
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(4) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("GallineroDesk/0.12");
            using var response = await client.GetAsync(catalog.RootElement.GetProperty("DownloadUri").GetString(), HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 83_000_000;
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536]; long received = 0; int count;
                while ((count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    received += count; if (received > 110_000_000) throw new InvalidDataException("El paquete de vídeo supera el tamaño esperado.");
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false); progress?.Report((int)Math.Clamp(received * 90 / Math.Max(1, total), 0, 90));
                }
            }
            if (!await MatchesAsync(archive, catalog.RootElement.GetProperty("ArchiveSha256").GetString()!, cancellationToken).ConfigureAwait(false)) throw new InvalidDataException("El motor de vídeo no coincide con la compilación verificada.");
            await Task.Run(() => ZipFile.ExtractToDirectory(archive, temporary), cancellationToken).ConfigureAwait(false);
            var source = Path.Combine(temporary, catalog.RootElement.GetProperty("Package").GetString()!);
            if (!await ValidAsync(source, catalog, cancellationToken).ConfigureAwait(false)) throw new InvalidDataException("Los componentes del motor no superaron la verificación.");
            // Install each approved component atomically. Keep all vendor docs and licenses.
            Directory.CreateDirectory(destination);
            foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(destination, Path.GetRelativePath(source, path)); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(path, target, true);
            }
            _executable = Path.Combine(destination, "bin", "ffmpeg.exe"); NativeEncoders.Reset(); progress?.Report(100);
        }
        finally
        {
            if (temporary is not null && Directory.Exists(temporary)) { try { Directory.Delete(temporary, true); } catch (IOException) { } }
            Gate.Release();
        }
    }
    private static async Task<bool> ValidAsync(string directory, JsonDocument catalog, CancellationToken token)
    {
        foreach (var file in catalog.RootElement.GetProperty("Files").EnumerateArray())
        {
            var path = Path.Combine(directory, "bin", file.GetProperty("Name").GetString()!);
            if (!File.Exists(path) || !await MatchesAsync(path, file.GetProperty("Sha256").GetString()!, token).ConfigureAwait(false)) return false;
        }
        return true;
    }
    private static async Task<bool> MatchesAsync(string path, string expected, CancellationToken token)
    { await using var stream = File.OpenRead(path); return Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).Equals(expected, StringComparison.OrdinalIgnoreCase); }
    public static ProcessStartInfo StartInfo(string executable, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = Path.GetDirectoryName(executable)! };
        foreach (var argument in arguments) info.ArgumentList.Add(argument); return info;
    }
    public static async Task<string> ReadErrorsAsync(StreamReader reader, CancellationToken token, Action<string>? changed = null)
    {
        var text = new System.Text.StringBuilder(); var buffer = new char[1024]; int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        { text.Append(buffer, 0, count); if (text.Length > 8192) text.Remove(0, text.Length - 8192); changed?.Invoke(text.ToString()); }
        return text.ToString();
    }
}
