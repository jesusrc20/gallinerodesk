using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReaRemote;

internal static class UpdateSmoke
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "GallineroDeskUpdateSmoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var payload = await File.ReadAllBytesAsync(Environment.ProcessPath!);
            var version = UpdateClient.ParseVersion(FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion!).ToString(4);
            var digest = Convert.ToHexString(SHA256.HashData(payload));
            const string assetUrl = "https://api.github.com/repos/jesusrc20/gallinerodesk-updates/releases/assets/123";
            const string cdnUrl = "https://release-assets.githubusercontent.com/test/package";
            var manifest = new UpdateManifest(version, assetUrl, digest);
            var requests = new List<(string Url, string? Authorization)>();
            using var http = new HttpClient(new FakeHandler((request, _) =>
            {
                var url = request.RequestUri!.AbsoluteUri;
                requests.Add((url, request.Headers.Authorization?.ToString()));
                if (url == UpdateService.PublicManifestUrl) return Task.FromResult(Json(manifest));
                if (url == UpdateService.GitHubLatestUrl)
                    return Task.FromResult(Json(new
                    {
                        tag_name = "v" + version, draft = false, prerelease = false,
                        assets = new[] { new { name = "GallineroDesk.exe", state = "uploaded", url = assetUrl, digest = "sha256:" + digest, size = payload.Length } }
                    }));
                if (url == assetUrl)
                {
                    Require(request.Headers.Accept.Any(value => value.MediaType == "application/octet-stream"), "No solicitó el binario a GitHub.");
                    var response = new HttpResponseMessage(HttpStatusCode.Found);
                    response.Headers.Location = new Uri(cdnUrl);
                    return Task.FromResult(response);
                }
                if (url == cdnUrl) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
                if (url == "https://updates.test/equal") return Task.FromResult(Json(new UpdateManifest("0.10.0", cdnUrl, digest)));
                if (url == "https://updates.test/bom") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)))).ToArray())
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }));
            var client = new UpdateClient(http, new Version(0, 0), directory);
            var check = await client.CheckAsync("", CancellationToken.None);
            Require(check.UpdateAvailable && check.Manifest?.Sha256 == digest, "No descubrió la versión estable pública.");
            var downloaded = await client.DownloadAsync(check.Manifest!, CancellationToken.None);
            Require(File.Exists(downloaded) && UpdateService.HashFile(downloaded) == digest, "La descarga verificada no quedó disponible.");
            Require(requests.All(value => value.Authorization is null), "El actualizador intentó usar autenticación.");
            Require((await client.CheckAsync(UpdateService.GitHubLatestUrl, CancellationToken.None)).UpdateAvailable, "Falló el descubrimiento por la API pública.");
            Require((await client.CheckAsync("https://updates.test/bom", CancellationToken.None)).UpdateAvailable, "No admitió un manifiesto UTF-8 con BOM.");

            var sameVersionClient = new UpdateClient(http, new Version(0, 10, 0, 0), directory);
            Require(!(await sameVersionClient.CheckAsync("https://updates.test/equal", CancellationToken.None)).UpdateAvailable, "Confundió versiones de tres y cuatro componentes.");
            await RejectAsync(() => sameVersionClient.DownloadAsync(new UpdateManifest("0.9.0", cdnUrl, digest), CancellationToken.None), "Aceptó un downgrade.");
            await RejectAsync(() => client.DownloadAsync(manifest with { Version = "../../fuera" }, CancellationToken.None), "Aceptó una ruta como versión.");
            await RejectAsync(() => client.DownloadAsync(manifest with { Sha256 = new string('0', 64) }, CancellationToken.None), "Aceptó una descarga corrupta.");
            await RejectAsync(() => client.DownloadAsync(manifest with { Version = "99.0.0" }, CancellationToken.None), "Aceptó un ejecutable con otra versión.");
            Require(!Directory.EnumerateFiles(directory, "*.download", SearchOption.AllDirectories).Any(), "Quedaron descargas parciales tras el error.");
            Reject(() => UpdateClient.ValidateUri("http://updates.example.com/app.exe"), "Aceptó HTTP remoto.");
            Reject(() => UpdateClient.ValidateUri("file:///C:/app.exe"), "Aceptó una URL de archivo.");
            Reject(() => UpdateClient.ValidateUri("https://user:password@updates.example.com/app.exe"), "Aceptó credenciales en la URL.");

            using (var prereleaseHttp = new HttpClient(new FakeHandler((_, _) => Task.FromResult(Json(new { draft = false, prerelease = true })))))
            {
                var prereleaseClient = new UpdateClient(prereleaseHttp, new Version(0, 0), directory);
                await RejectAsync(() => prereleaseClient.CheckAsync(UpdateService.GitHubLatestUrl, CancellationToken.None), "Aceptó una prerelease en el canal estable.");
            }

            using (var cancellation = new CancellationTokenSource())
            {
                await RejectAsync(() => client.DownloadAsync(manifest, cancellation.Token, new CallbackProgress(_ => cancellation.Cancel())), "Ignoró la cancelación de la descarga.");
                Require(!Directory.EnumerateFiles(directory, "*.download", SearchOption.AllDirectories).Any(), "La cancelación dejó archivos parciales.");
            }

            var target = Path.Combine(directory, "GallineroDesk.exe");
            await File.WriteAllTextAsync(target, "previous installation");
            Reject(() => UpdateService.ReplaceExecutable(downloaded, target, new string('0', 64)), "Reemplazó una instalación con un paquete corrupto.");
            Require(await File.ReadAllTextAsync(target) == "previous installation", "El error dañó la instalación original.");
            UpdateService.ReplaceExecutable(downloaded, target, digest);
            Require(UpdateService.HashFile(target) == digest, "El reemplazo atómico no aplicó el ejecutable.");
            Require(await File.ReadAllTextAsync(target + ".previous") == "previous installation", "No conservó la versión anterior.");
            Require(!Directory.EnumerateFiles(directory, "*.new-*").Any(), "Quedó un reemplazo parcial.");

            Require(UpdateService.CanApply(false, false, false, false), "No permitió actualizar estando libre.");
            Require(!UpdateService.CanApply(true, false, false, false) && !UpdateService.CanApply(false, true, false, false)
                && !UpdateService.CanApply(false, false, true, false) && !UpdateService.CanApply(false, false, false, true), "Permite interrumpir una sesión o grabación.");
            Require(UpdateService.IsLegacyPrivateSource("https://api.github.com/repos/jesusrc20/gallinerodesk/releases/latest"), "No detectó el canal privado anterior.");
            Require(!UpdateService.IsLegacyPrivateSource(UpdateService.PublicManifestUrl), "Confundió el canal público con el privado.");
            Console.WriteLine("OK UPDATES: manifiesto y API públicos sin autenticación, redirecciones sin credenciales, SHA-256, versión del EXE, cancelación y limpieza, rechazo de downgrade/HTTP/rutas, reemplazo atómico, respaldo, sesiones activas y migración del canal privado.");
        }
        finally { Directory.Delete(directory, true); }
    }

    public static async Task LiveAsync(bool download)
    {
        var check = await UpdateService.CheckAsync("", CancellationToken.None);
        Require(check.Manifest is not null, "GitHub no devolvió un ejecutable.");
        if (download)
        {
            // The live probe acts as an older installation, while still validating the actual EXE version.
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            var client = new UpdateClient(http, new Version(0, 0), Path.Combine(AppDataPaths.LocalData, "updates"));
            var path = await client.DownloadAsync(check.Manifest!, CancellationToken.None);
            Console.WriteLine("OK LIVE DOWNLOAD: " + path);
        }
        Console.WriteLine($"OK LIVE PUBLIC: versión estable {check.AvailableVersion}; sin autenticación ni credenciales locales.");
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handler(request, cancellationToken);
    }
    private sealed class CallbackProgress(Action<int> callback) : IProgress<int> { public void Report(int value) => callback(value); }
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json") };
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static async Task RejectAsync(Func<Task> action, string message)
    {
        try { await action(); }
        catch (Exception exception) when (exception is InvalidDataException or OperationCanceledException) { return; }
        throw new InvalidOperationException(message);
    }
    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException(message);
    }
}
