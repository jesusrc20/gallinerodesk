using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
namespace ReaRemote;
public partial class MainWindow
{
    private async Task VerifyHomeDashboardAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        try
        {
            RequireDemo(_homeDashboard is not null && HomeTab.Content == _homeDashboard && QuickConnectCodeTextBox.IsVisible && QuickConnectButton.IsVisible && SessionCodeTextBox.IsVisible, "La nueva pantalla no muestra los controles reales.");
            _networkDevices["123456789"] = (new("123456789", IPAddress.Parse("192.168.1.20"), 49152, new string('A',64), "PC de Oficina", 4, true), Environment.TickCount64);
            _networkDevices["234567890"] = (new("234567890", IPAddress.Parse("192.168.1.21"), 49152, new string('B',64), "Laptop de Diseño", 4, true), Environment.TickCount64);
            _networkScanStatus = "2 equipos de ejemplo · verificación visual";
            RefreshSavedCards(); UpdateLayout();
            RequireDemo(_homeNetworkCards.Children.OfType<WrapPanel>().Single().Children.Count == 2, "Faltan equipos descubiertos.");
            SaveDemoView(Path.Combine(directory,"GallineroDesk-Inicio.png"));
            _homeDashboard!.FavoritesFilter.IsChecked = true;
            RequireDemo(_homeNetworkCards.Visibility == Visibility.Collapsed, "Favoritos no ocultó el descubrimiento.");
            _homeDashboard.NetworkFilter.IsChecked = true;
            _homeDashboard.SearchBox.Text = "Oficina"; await Task.Delay(300);
            RequireDemo(_homeNetworkCards.Children.OfType<WrapPanel>().Single().Children.Count == 1, "El filtro de búsqueda no llegó a las tarjetas.");
            _homeDashboard.SearchBox.Clear(); await Task.Delay(300);
            _homeDashboard.AllFilter.IsChecked = true;
            Width = 940; Height = 680; await Task.Delay(150); UpdateLayout();
            RequireDemo(QuickConnectButton.ActualWidth >= 100 && SessionCodeTextBox.ActualWidth >= 260, "El inicio compacto no deja espacio a código y conexión.");
            SaveDemoView(Path.Combine(directory,"GallineroDesk-Inicio-Compacto.png"));
            _homeDashboard.FocusConnectionButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            RequireDemo(QuickConnectCodeTextBox.IsKeyboardFocused, "Nueva conexión no enfocó el código.");
            await File.WriteAllTextAsync(Path.Combine(directory,"home-result.txt"),"OK: controles reales, descubrimiento, favoritos, búsqueda con retardo, tamaño compacto y foco de conexión.\n");
            await PrepareShutdownAsync(); System.Windows.Application.Current.Shutdown(0);
        }
        catch(Exception error)
        {
            await File.WriteAllTextAsync(Path.Combine(directory,"home-result.txt"),error.ToString());
            await PrepareShutdownAsync(); System.Windows.Application.Current.Shutdown(1);
        }
    }
}
