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
            foreach (var (appearance, expectedDark) in new[]
            {
                ("Light", false), ("Dark", true), ("System", RemotoAppearance.IsDark("System"))
            })
            {
                var startup = new StartupWindow(appearance);
                var expectedColor = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                    RemotoAppearance.BackgroundColor(expectedDark));
                RequireDemo(startup.Background is System.Windows.Media.SolidColorBrush background && background.Color == expectedColor &&
                    startup.Content is System.Windows.Controls.Image { Source: not null, HorizontalAlignment: System.Windows.HorizontalAlignment.Center, VerticalAlignment: VerticalAlignment.Center },
                    "La pantalla inicial no aplica el tema y el logo centrado.");
                startup.Close();
            }
            RequireDemo(_homeDashboard is not null && HomeTab.Content == _homeDashboard && QuickConnectCodeTextBox.IsVisible && QuickConnectButton.IsVisible && SidebarCodeButton.IsVisible, "La nueva pantalla no muestra los controles reales.");
            _networkDevices["123456789"] = (new("123456789", IPAddress.Parse("192.168.1.20"), 49152, new string('A',64), "PC de Oficina", 4, true), Environment.TickCount64);
            _networkDevices["234567890"] = (new("234567890", IPAddress.Parse("192.168.1.21"), 49152, new string('B',64), "Laptop de Diseño", 4, true), Environment.TickCount64);
            _networkScanStatus = "2 equipos de ejemplo · verificación visual";
            RefreshSavedCards(); UpdateLayout();
            RequireDemo(_homeNetworkCards.Children.OfType<WrapPanel>().Single().Children.Count == 2, "Faltan equipos descubiertos.");
            SaveDemoView(Path.Combine(directory,"GallineroDesk-Inicio.png"));
            _homeDashboard!.FavoritesFilter.IsChecked = true;
            RequireDemo(_homeNetworkCards.Visibility == Visibility.Collapsed, "Favoritos no ocultó el descubrimiento.");
            _homeDashboard.NetworkFilter.IsChecked = true;
            RequireDemo(_homeNetworkCards.Visibility == Visibility.Visible, "Descubiertos no restauró los equipos.");
            var priorTheme = ThemeSelector.SelectedIndex;
            ThemeSelector.SelectedIndex = 1;
            await Task.Delay(100);
            RequireDemo(_homeDashboard.Background is System.Windows.Media.SolidColorBrush brush && brush.Color == System.Windows.Media.Color.FromRgb(28, 28, 30), "El inicio oscuro no aplica el fondo aprobado.");
            SaveDemoView(Path.Combine(directory, "GallineroDesk-Inicio-Oscuro.png"));
            ThemeSelector.SelectedIndex = priorTheme;
            _homeDashboard.AllFilter.IsChecked = true;
            Width = 940; Height = 680; await Task.Delay(150); UpdateLayout();
            RequireDemo(QuickConnectCodeTextBox.ActualWidth >= 260 && SidebarCodeButton.ActualWidth >= 180, "El inicio compacto no deja espacio a código y conexión.");
            SaveDemoView(Path.Combine(directory,"GallineroDesk-Inicio-Compacto.png"));
            SidebarSettings_Click(this, new RoutedEventArgs());
            RequireDemo(NavigationTabs.SelectedItem == _dashboardSettingsTab && !QuickConnectCodeTextBox.IsVisible, "Configuración no abrió como módulo.");
            AddressBook_Click(this, new RoutedEventArgs());
            RequireDemo(NavigationTabs.SelectedItem == _dashboardBookTab && _dashboardBookTab?.Content is NetworkAddressBookView, "La libreta no quedó integrada.");
            SidebarEquipment_Click(this, new RoutedEventArgs());
            SidebarToggle_Click(this, new RoutedEventArgs());
            RequireDemo(ShellSidebar.Visibility == Visibility.Collapsed, "El panel no se plegó.");
            SidebarToggle_Click(this, new RoutedEventArgs());
            RequireDemo(ShellSidebar.Visibility == Visibility.Visible, "El panel no se restauró.");
            RequireDemo(MainStatusBorder.Visibility == Visibility.Collapsed && OverviewTab.Header?.ToString() == "Nueva conexión", "La barra y la navegación de inicio no coinciden con el diseño.");
            await File.WriteAllTextAsync(Path.Combine(directory,"home-result.txt"),"OK: controles reales, descubrimiento, favoritos, temas y tamaño compacto.\n");
            await PrepareShutdownAsync(); System.Windows.Application.Current.Shutdown(0);
        }
        catch(Exception error)
        {
            await File.WriteAllTextAsync(Path.Combine(directory,"home-result.txt"),error.ToString());
            await PrepareShutdownAsync(); System.Windows.Application.Current.Shutdown(1);
        }
    }
}
