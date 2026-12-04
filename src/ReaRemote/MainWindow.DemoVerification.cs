using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReaRemote;

public partial class MainWindow
{
    // Opt-in development check: render this application's own visual tree, without
    // OS screen capture, native input injection or another computer.
    private async Task VerifyDemoUiAsync(string outputDirectory)
    {
        var directory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(directory);
        try
        {
            await StartDemoAsync();
            for (var attempt = 0; attempt < 40 && RemoteImage.Source is null; attempt++) await Task.Delay(100);
            RequireDemo(_viewer.IsDemo && RemoteImage.Source is not null, "No llegó el escritorio demo a la interfaz.");
            UpdateLayout();
            RequireDemo(RemoteSurface.ActualHeight > 300 && RemoteSurface.ActualWidth > 600, "La barra de controles dejó poco espacio al escritorio.");
            SaveDemoView(Path.Combine(directory, "GallineroDesk-Demo.png"));

            var previousState = WindowState;
            var f11 = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, Key.F11) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            MainWindow_PreviewKeyDown(this, f11);
            await Task.Delay(200);
            UpdateLayout();
            RequireDemo(f11.Handled && _isFullscreen && FullscreenOverlay.IsVisible && WindowStyle == WindowStyle.None, "F11 no activó la pantalla completa.");
            RequireDemo(ReferenceEquals(RemoteImage.Source, FullscreenRemoteImage.Source), "La pantalla completa no comparte el fotograma.");
            SaveDemoView(Path.Combine(directory, "GallineroDesk-Demo-Fullscreen.png"));
            var escape = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            MainWindow_PreviewKeyDown(this, escape);
            RequireDemo(escape.Handled && !_isFullscreen && WindowState == previousState, "Esc no restauró la ventana.");

            DemoViewOnlyCheckBox.IsChecked = true;
            RequireDemo(!_viewer.GrantedPermissions.ControlInput, "Solo ver no desactivó el control.");
            DemoViewOnlyCheckBox.IsChecked = false;
            DemoChatButton_Click(this, new RoutedEventArgs());
            RequireDemo(ReferenceEquals(NavigationTabs.SelectedItem, ChatTab), "El acceso al chat no funciona.");
            var beforeChat = ChatListBox.Items.Count;
            await _viewer.SendChatAsync("Prueba de interfaz demo");
            await Task.Delay(100);
            RequireDemo(ChatListBox.Items.Count >= beforeChat + 2, "No se mostraron ambos mensajes del chat demo.");
            NavigationTabs.SelectedItem = ConnectTab;
            await _viewer.DisconnectAsync();
            await Task.Delay(150);
            RequireDemo(!DemoControlsPanel.IsVisible && ConnectionSetupPanel.IsVisible, "Salir de la demo no restauró Conectar.");
            await StartDemoAsync();
            RequireDemo(_viewer.IsDemo, "No se pudo abrir una segunda demo.");
            await _viewer.DisconnectAsync();
            await File.WriteAllTextAsync(Path.Combine(directory, "demo-ui-result.txt"), "OK: escritorio renderizado, espacio de trabajo, F11, Escape, solo ver, chat, salida y segunda sesión.\n");
            await PrepareShutdownAsync(); System.Windows.Application.Current.Shutdown(0);
        }
        catch (Exception exception)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "demo-ui-result.txt"), exception.ToString());
            await PrepareShutdownAsync(); System.Windows.Application.Current.Shutdown(1);
        }
    }

    private void SaveDemoView(string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(ShellRoot.ActualWidth), (int)Math.Ceiling(ShellRoot.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(ShellRoot);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void RequireDemo(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
