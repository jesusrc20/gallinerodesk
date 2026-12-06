using System.IO;
using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace ReaRemote;
public partial class MainWindow
{
    private async Task VerifyDisplayPanelAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        VideoSettingsWindow? dialog = null;
        try
        {
            await _viewer.StartDemoAsync();
            var view = ""; string? monitor = null; var fullscreen = false; VideoSettings? saved = null;
            dialog = new VideoSettingsWindow(_viewer, new VideoSettings(), s => saved = s,
                DemoSession.Displays().Displays, "demo-main", id => monitor = id, () => fullscreen = true,
                (mode, cursor, muted) => { view = mode; ApplySessionPresentation(mode, cursor, muted); }, statistics: () => "DEMO · estadísticas simuladas") { Owner = this };
            dialog.Show(); await Task.Delay(200);
            ((RadioButton)dialog.FindName("EfficiencyMode")).IsChecked = true;
            RequireDemo((int)((ComboBox)dialog.FindName("FpsComboBox")).SelectedItem == 15, "Eficiencia no preparó FPS reducidos.");
            ((RadioButton)dialog.FindName("ResponsiveMode")).IsChecked = true;
            ((RadioButton)dialog.FindName("ReducedView")).IsChecked = true;
            ((ComboBox)dialog.FindName("MonitorComboBox")).SelectedIndex = 1;
            ((Button)dialog.FindName("ApplyVideoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var attempt = 0; attempt < 30 && saved is null; attempt++) await Task.Delay(50);
            RequireDemo(saved is { FramesPerSecond: 60 } && _viewer.PreferredPerformanceMode == PerformanceMode.Responsive && view == "Reduced" && monitor == "demo-second", "No se aplicaron perfil, vista y monitor.");
            RequireDemo(RemoteImage.MaxWidth == 960 && FullscreenRemoteImage.MaxHeight == 540, "La vista reducida difiere en pantalla completa.");
            SaveVerificationWindow(dialog, Path.Combine(directory, "GallineroDesk-Pantalla-Rendimiento.png"));
            var scroll = ((DockPanel)dialog.Content).Children.OfType<ScrollViewer>().Single();
            foreach (var button in ((StackPanel)scroll.Content).Children.OfType<Button>())
                if (button.Content?.ToString()?.Contains("F11") == true) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            RequireDemo(fullscreen, "El botón de pantalla completa no invocó la sesión.");
            await _viewer.DisconnectAsync();
            await File.WriteAllTextAsync(Path.Combine(directory, "display-result.txt"), "OK: panel renderizado, perfiles, FPS, vista reducida, monitor, aplicación y pantalla completa.\n");
            await PrepareShutdownAsync(); System.Windows.Application.Current.Shutdown(0);
        }
        catch (Exception error)
        {
            dialog?.Close();
            await File.WriteAllTextAsync(Path.Combine(directory, "display-result.txt"), error.ToString());
            await PrepareShutdownAsync(); System.Windows.Application.Current.Shutdown(1);
        }
    }
}
