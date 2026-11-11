using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace ReaRemote;

internal sealed record UpdateManifest(string Version, string Url, string Sha256);
internal sealed record UpdateCheckResult(bool UpdateAvailable, Version CurrentVersion, Version? AvailableVersion, UpdateManifest? Manifest, string Message);

internal static class UpdateService
{
    internal const string Repository = "jesusrc20/gallinerodesk-updates";
    internal const string GitHubLatestUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";
    internal const string PublicManifestUrl = "https://github.com/" + Repository + "/releases/latest/download/update-manifest.json";
    internal static readonly Version CurrentVersion = UpdateClient.Normalize(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0));
    public static string DisplayVersion => CurrentVersion.ToString(3);
    internal static string InstalledExecutable => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GallineroDesk", "GallineroDesk.exe");
    public static bool IsInstalled => string.Equals(Environment.ProcessPath, InstalledExecutable, StringComparison.OrdinalIgnoreCase);
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly UpdateClient Client = new(Http, CurrentVersion, Path.Combine(AppDataPaths.LocalData, "updates"));

    public static Task<UpdateCheckResult> CheckAsync(string source, CancellationToken token) => Client.CheckAsync(source, token);
    public static Task<string> DownloadAsync(UpdateManifest manifest, CancellationToken token, IProgress<int>? progress = null) => Client.DownloadAsync(manifest, token, progress);
    internal static bool CanApply(bool viewerConnected, bool hostBusy, bool recording, bool reconnecting) => !viewerConnected && !hostBusy && !recording && !reconnecting;
    internal static bool IsLegacyPrivateSource(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Host is "api.github.com" or "github.com" or "raw.githubusercontent.com"
        && (uri.AbsolutePath.StartsWith("/repos/jesusrc20/gallinerodesk/", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.StartsWith("/jesusrc20/gallinerodesk/", StringComparison.OrdinalIgnoreCase));

    public static void StartInstaller(string package, string target, string sha256, int? parentProcessId = null)
    {
        var info = new ProcessStartInfo(package) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("--apply-update");
        info.ArgumentList.Add(Path.GetFullPath(target));
        info.ArgumentList.Add((parentProcessId ?? Environment.ProcessId).ToString());
        info.ArgumentList.Add(sha256);
        _ = Process.Start(info) ?? throw new IOException("No se pudo iniciar la actualización.");
    }

    public static bool TryRunUpdateHelper(string[] args)
    {
        if (args.Length == 0 || !string.Equals(args[0], "--apply-update", StringComparison.OrdinalIgnoreCase)) return false;
        string? target = null;
        var validTarget = false;
        try
        {
            if (args.Length is not (3 or 4) || !int.TryParse(args[2], out var processId) || processId <= 0)
                throw new InvalidDataException("Parámetros de actualización incorrectos.");
            target = Path.GetFullPath(args[1]);
            if (!string.Equals(Path.GetFileName(target), "GallineroDesk.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
                throw new InvalidDataException("El destino de actualización no es válido.");
            validTarget = true;
            var source = Environment.ProcessPath ?? throw new IOException("No se encontró el ejecutable de actualización.");
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("El origen y destino deben ser distintos.");
            var digest = args.Length == 4 ? args[3] : HashFile(source); // Compatibility with the existing 0.8 manual updater.
            VerifyHash(source, digest);
            var available = UpdateClient.ParseVersion(FileVersionInfo.GetVersionInfo(source).FileVersion ?? "");
            var installed = UpdateClient.ParseVersion(FileVersionInfo.GetVersionInfo(target).FileVersion ?? "");
            if (available < installed) throw new InvalidDataException("No se permite instalar una versión anterior.");
            try
            {
                using var parent = Process.GetProcessById(processId);
                if (!parent.WaitForExit(60_000)) throw new IOException("La aplicación sigue abierta; se conserva la versión instalada.");
            }
            catch (ArgumentException) { /* The application already closed. */ }

            // A sibling file and File.Replace keep the old executable intact until replacement succeeds.
            ReplaceExecutable(source, target, digest);
            if (string.Equals(target, InstalledExecutable, StringComparison.OrdinalIgnoreCase))
            {
                using var registration = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\GallineroDesk", true);
                registration?.SetValue("DisplayVersion", available.ToString(3));
            }
            WriteResult(true, available.ToString(3), "Actualización aplicada correctamente.");
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            WriteResult(false, null, "No se aplicó la actualización: " + exception.Message);
            if (validTarget && target is not null && File.Exists(target))
            {
                try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
                catch { /* The original executable and backup remain available. */ }
            }
        }
        return true;
    }

    internal static void ReplaceExecutable(string source, string target, string sha256)
    {
        VerifyHash(source, sha256);
        var staged = target + ".new-" + Guid.NewGuid().ToString("N");
        var backup = target + ".previous";
        try
        {
            File.Copy(source, staged);
            VerifyHash(staged, sha256);
            for (var attempt = 0; ; attempt++)
            {
                try { File.Replace(staged, target, backup, ignoreMetadataErrors: true); break; }
                catch (IOException) when (attempt < 14) { Thread.Sleep(1000); }
            }
        }
        finally { if (File.Exists(staged)) File.Delete(staged); }
    }

    internal static string HashFile(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    internal static void VerifyHash(string path, string expected)
    {
        if (!UpdateClient.IsHash(expected) || !string.Equals(HashFile(path), expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("La actualización no coincide con su SHA-256; se conserva la versión instalada.");
    }

    private static void WriteResult(bool success, string? version, string message)
    {
        try { JsonFile.Save(Path.Combine(AppDataPaths.LocalData, "updates", "last-result.json"), new { success, version, message, at = DateTimeOffset.UtcNow }); }
        catch { /* Logging must not interfere with restoring the application. */ }
    }
}

internal sealed class UpdateClient(HttpClient http, Version currentVersion, string downloadRoot)
{
    private const long MaximumPackageSize = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<UpdateCheckResult> CheckAsync(string source, CancellationToken cancellationToken)
    {
        var uri = ValidateUri(string.IsNullOrWhiteSpace(source) ? UpdateService.PublicManifestUrl : source);
        using var response = await SendAsync(uri, false, cancellationToken).ConfigureAwait(false);
        var json = await ReadMetadataAsync(response, cancellationToken).ConfigureAwait(false);
        UpdateManifest manifest;
        if (uri.AbsoluteUri.TrimEnd('/').Equals(UpdateService.GitHubLatestUrl, StringComparison.OrdinalIgnoreCase))
        {
            using var release = JsonDocument.Parse(json);
            var root = release.RootElement;
            if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
                throw new InvalidDataException("El canal automático solo admite versiones estables.");
            var version = ParseVersion((root.GetProperty("tag_name").GetString() ?? "").TrimStart('v'));
            var assets = root.GetProperty("assets").EnumerateArray()
                .Where(asset => asset.GetProperty("name").GetString() == "GallineroDesk.exe" && asset.GetProperty("state").GetString() == "uploaded").ToArray();
            if (assets.Length != 1) throw new InvalidDataException("La versión publicada no contiene GallineroDesk.exe.");
            var asset = assets[0];
            var url = asset.GetProperty("url").GetString() ?? "";
            if (!IsRepositoryApi(ValidateUri(url)) || !new Uri(url).AbsolutePath.StartsWith("/repos/" + UpdateService.Repository + "/releases/assets/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("El archivo publicado no pertenece al repositorio de GallineroDesk.");
            var digest = asset.GetProperty("digest").GetString() ?? "";
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("GitHub no publicó el SHA-256 del archivo.");
            var size = asset.GetProperty("size").GetInt64();
            if (size <= 0 || size > MaximumPackageSize) throw new InvalidDataException("El tamaño de la actualización no es válido.");
            manifest = new UpdateManifest(version.ToString(4), url, digest[7..]);
        }
        else
        {
            manifest = JsonSerializer.Deserialize<UpdateManifest>(json, JsonOptions) ?? throw new InvalidDataException("El manifiesto está vacío.");
        }
        var available = ValidateManifest(manifest);
        var current = Normalize(currentVersion);
        var hasUpdate = available > current;
        return new UpdateCheckResult(hasUpdate, current, available, manifest,
            hasUpdate ? $"GallineroDesk {available.ToString(3)} está disponible." : $"GallineroDesk {current.ToString(3)} está actualizado.");
    }

    public async Task<string> DownloadAsync(UpdateManifest manifest, CancellationToken cancellationToken, IProgress<int>? progress = null)
    {
        var version = ValidateManifest(manifest);
        if (version <= Normalize(currentVersion)) throw new InvalidDataException("La actualización debe ser más reciente que la versión actual.");
        var directory = Path.Combine(downloadRoot, version.ToString(4));
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, "GallineroDesk.exe");
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            using var response = await SendAsync(ValidateUri(manifest.Url), true, cancellationToken).ConfigureAwait(false);
            var length = response.Content.Headers.ContentLength;
            if (length > MaximumPackageSize) throw new InvalidDataException("La actualización supera el tamaño permitido.");
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
            {
                var buffer = new byte[128 * 1024];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaximumPackageSize) throw new InvalidDataException("La actualización supera el tamaño permitido.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    if (length > 0) progress?.Report((int)Math.Min(99, total * 100 / length.Value));
                }
                if (length is not null && total != length) throw new InvalidDataException("La descarga está incompleta.");
            }
            // Close the hash stream before moving/deleting the file (required on Windows).
            await using (var input = File.OpenRead(temporary))
            {
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false));
                if (!hash.Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("La descarga no coincide con el SHA-256 publicado.");
            }
            var fileVersion = ParseVersion(FileVersionInfo.GetVersionInfo(temporary).FileVersion ?? "");
            if (fileVersion != version) throw new InvalidDataException("La versión del ejecutable no coincide con la publicada.");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, true);
            progress?.Report(100);
            return destination;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri uri, bool binary, CancellationToken cancellationToken)
    {
        for (var redirects = 0; redirects < 6; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("GallineroDesk/" + UpdateService.DisplayVersion);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            request.Headers.Accept.ParseAdd(binary ? "application/octet-stream" : "application/vnd.github+json");
            if (IsRepositoryApi(uri))
            {
                request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
            }
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location is null) throw new InvalidDataException("GitHub devolvió una redirección vacía.");
                var next = ValidateUri(new Uri(uri, location).AbsoluteUri);
                if (!uri.IsLoopback && next.IsLoopback) throw new InvalidDataException("La actualización redirige a una dirección local.");
                uri = next; // Updates are always anonymous, including redirects and the public GitHub API.
                continue;
            }
            if (!response.IsSuccessStatusCode)
            {
                var status = response.StatusCode;
                response.Dispose();
                if (IsRepositoryApi(uri) && status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                    throw new InvalidOperationException("El canal público de actualizaciones no está disponible. Se volverá a intentar; no necesitas iniciar sesión.");
                throw new HttpRequestException($"El servidor de actualizaciones respondió {(int)status}.");
            }
            return response;
        }
        throw new InvalidDataException("Demasiadas redirecciones al descargar la actualización.");
    }

    private static async Task<byte[]> ReadMetadataAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        const int limit = 1024 * 1024;
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Los datos de actualización son demasiado grandes.");
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (output.Length + read > limit) throw new InvalidDataException("Los datos de actualización son demasiado grandes.");
            output.Write(buffer, 0, read);
        }
        var bytes = output.ToArray();
        return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? bytes[3..] : bytes;
    }

    private static Version ValidateManifest(UpdateManifest manifest)
    {
        var version = ParseVersion(manifest.Version);
        if (!IsHash(manifest.Sha256)) throw new InvalidDataException("La actualización no contiene un SHA-256 válido.");
        ValidateUri(manifest.Url);
        return version;
    }

    internal static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
    internal static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
    internal static Version ParseVersion(string version) => Version.TryParse(version, out var result) ? Normalize(result) : throw new InvalidDataException("La versión publicada no es válida.");
    internal static bool IsRepositoryApi(Uri uri) => uri.Scheme == "https" && uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.AbsolutePath.StartsWith("/repos/" + UpdateService.Repository + "/", StringComparison.OrdinalIgnoreCase);
    internal static Uri ValidateUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 || (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)))
            throw new InvalidDataException("La URL de actualización debe usar HTTPS.");
        return uri;
    }
}
