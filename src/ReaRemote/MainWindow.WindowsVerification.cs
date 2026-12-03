using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ReaRemote;
public partial class MainWindow
{
    private async Task VerifyWindowsExperienceAsync(string directory)
    {
        await using var host = new RemoteHost(IPAddress.Loopback, testVideo: true)
        {
            EnableAudio = false, DisplayName = "Equipo de prueba", ClientCertificateAllowed = _ => true,
            ConsentRequested = _ => Task.FromResult(true),
            DefaultPermissions = new(true, false, false, false, true, true)
        };
        await host.StartAsync(0);
        _viewer.PreferredVideoSettings = new(VideoCodec.H264, 15, 1280, 720, 2_000_000);
        var response = await _viewer.ConnectDiscoveredAsync(new(host.SessionCode, IPAddress.Loopback, host.Port, host.Fingerprint), host.SessionCode, null, CancellationToken.None);
        RequireDemo(response.Accepted, "No se autorizó la prueba visual de Windows.");
        ApplyConnectedViewer(response, "Prueba local"); NavigationTabs.SelectedItem = ConnectTab;
        for (var i = 0; i < 150 && _nativeBitmap is null; i++) await Task.Delay(50);
        RequireDemo(_nativeBitmap is not null, "El vídeo nativo no llegó a la interfaz WPF.");
        UpdateLayout(); SaveDemoView(Path.Combine(directory, "GallineroDesk-Session.png"));
        ToggleFullscreen(); await Task.Delay(100); ShowViewerCursor(new("test", "Jesús", "#2563EB", .4, .3)); UpdateLayout();
        RequireDemo(_viewerCursors.ActualWidth > 600 && _viewerCursorVisuals.Count > 0, "La pantalla completa no mostró los punteros etiquetados.");
        SaveDemoView(Path.Combine(directory, "GallineroDesk-Session-Fullscreen.png")); ExitFullscreen();
        var browser = new FileBrowserWindow(_viewer, Path.Combine(directory, "incoming-test")); browser.Show(); await Task.Delay(250); SaveVerificationWindow(browser, Path.Combine(directory, "GallineroDesk-Files.png")); browser.Close();
        var video = new VideoSettingsWindow(_viewer, _settings.Video); video.Show(); await Task.Delay(100); SaveVerificationWindow(video, Path.Combine(directory, "GallineroDesk-VideoSettings.png")); video.Close();
        PublishFloatingChat(new("Marcos", "Los archivos ya llegaron. Puedes continuar con la instalación.", DateTimeOffset.Now, "test"));
        OpenFloatingChat(); await Task.Delay(100); SaveVerificationWindow(_floatingChat!, Path.Combine(directory, "GallineroDesk-Chat.png")); _floatingChat!.Hide();
        await _viewer.DisconnectAsync(); await Task.Delay(100);
        await _viewer.ConnectDiscoveredAsync(new(host.SessionCode, IPAddress.Loopback, host.Port, host.Fingerprint), host.SessionCode, null, CancellationToken.None);
        for (var i = 0; i < 150 && RemoteImage.Source is null; i++) await Task.Delay(50);
        RequireDemo(RemoteImage.Source is not null, "La reconexión al mismo tamaño dejó la pantalla vacía.");
        await _viewer.DisconnectAsync(); await host.StopAsync();
    }
    private static void SaveVerificationWindow(Window window, string path)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var output = File.Create(path); encoder.Save(output);
    }
}
