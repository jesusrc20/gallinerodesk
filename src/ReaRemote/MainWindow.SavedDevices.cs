using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;

namespace ReaRemote;
public partial class MainWindow
{
    private readonly WrapPanel _savedCards = new();
    private readonly TextBox _deviceFilter = new() { ToolTip = "Buscar por nombre, código o grupo", Margin = new Thickness(0, 8, 0, 14) };
    private readonly CheckBox _rememberConnection = new() { Content = "Recordar contraseña en esta PC", Margin = new Thickness(0, 8, 0, 0), ToolTip = "Se cifra con tu cuenta de Windows. Nunca se guarda el código de dos pasos." };
    private void InitializeSavedDevices()
    {
        if (QuickConnectionPasswordBox.Parent is StackPanel passwordPanel) passwordPanel.Children.Add(_rememberConnection);
        if (WorkspaceCardsPanel.Parent is StackPanel workspace)
        {
            var at = workspace.Children.IndexOf(WorkspaceCardsPanel);
            var saved = new StackPanel { Margin = new Thickness(0, 16, 0, 20) };
            saved.Children.Add(new TextBlock { Text = "Equipos guardados", FontSize = 20, FontWeight = FontWeights.SemiBold });
            saved.Children.Add(new TextBlock { Text = "Buscar por nombre, código o grupo", Margin = new Thickness(0, 12, 0, 0) });
            saved.Children.Add(_deviceFilter); saved.Children.Add(_savedCards); workspace.Children.Insert(at + 1, saved);
        }
        _deviceFilter.TextChanged += (_, _) => RefreshSavedCards();
        if (CloseToTrayCheckBox.Parent is StackPanel preferences)
        {
            var lockLast = new CheckBox { Content = "Bloquear Windows al salir el último controlador", IsChecked = _settings.LockOnLastDisconnect, Margin = new Thickness(0, 10, 0, 0) };
            lockLast.Click += (_, _) => { _settings.LockOnLastDisconnect = lockLast.IsChecked == true; SettingsStore.Save(_settings); if (_host is not null) _host.LockOnLastDisconnect = _settings.LockOnLastDisconnect; }; preferences.Children.Add(lockLast);
            var trust = new Button { Content = "Gestionar equipos autorizados", Margin = new Thickness(0, 14, 0, 0) };
            trust.Click += (_, _) => { try { new ControllerTrustWindow(_settings.DisplayName, () => _host?.EnforceClientTrustAsync() ?? Task.CompletedTask) { Owner = this }.ShowDialog(); } catch (Exception error) { ToastWindow.Notify("No se pudo abrir la lista", error.Message, error: true); } }; preferences.Children.Add(trust);
            var quit = new Button { Content = "Salir completamente de GallineroDesk", Margin = new Thickness(0, 10, 0, 0) }; quit.Click += (_, _) => ExitApplication(); preferences.Children.Add(quit);
        }
        GroupControlCheckBox.Unchecked += async (_, _) => { foreach (var child in _sessionWindows.ToArray()) await child._viewer.ReleaseInputAsync(); };
        RefreshSavedCards();
    }
    private void RefreshSavedCards()
    {
        _savedCards.Children.Clear();
        var query = _deviceFilter.Text.Trim();
        var entries = DeviceBookStore.Load().Where(d => string.IsNullOrEmpty(query) || $"{d.Alias} {d.Code} {d.Group}".Contains(query, StringComparison.OrdinalIgnoreCase));
        foreach (var entry in entries.OrderByDescending(d => d.Favorite).ThenBy(d => d.Group).ThenBy(d => d.Alias))
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(entry.Alias) ? entry.Code : entry.Alias, FontSize = 17, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            content.Children.Add(new TextBlock { Text = $"{entry.Group} · {entry.Code}", Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"), Margin = new Thickness(0, 6, 0, 12) });
            var open = new Button { Content = "Conectar" }; content.Children.Add(open);
            open.Click += async (_, _) => { QuickConnectionPasswordBox.Clear(); ViewerUnattendedPasswordBox.Clear(); QuickTotpTextBox.Clear(); ViewerTotpTextBox.Clear(); await OpenSessionWindowAsync(entry.Code); };
            if (!string.IsNullOrWhiteSpace(entry.MacAddress))
            {
                var wake = new Button { Content = "Encender en esta red", Margin = new Thickness(0, 8, 0, 0) }; content.Children.Add(wake);
                wake.Click += async (_, _) => { try { await WakeOnLan.SendAsync(entry.MacAddress, entry.BroadcastAddress); ToastWindow.Notify("Señal enviada", "Wake-on-LAN debe estar habilitado en el equipo."); } catch (Exception error) { ToastWindow.Notify("No se pudo encender", error.Message, error: true); } };
            }
            var edit = new Button { Content = "Editar o eliminar", Margin = new Thickness(0, 8, 0, 0) }; content.Children.Add(edit);
            edit.Click += (_, _) => { NavigationTabs.SelectedItem = ProTab; DeviceBookListBox.SelectedItem = (DeviceBookListBox.ItemsSource as IEnumerable<DeviceBookEntry>)?.FirstOrDefault(d => d.Id == entry.Id); };
            var forget = new Button { Content = "Olvidar contraseña", Margin = new Thickness(0, 8, 0, 0) }; content.Children.Add(forget);
            forget.Click += (_, _) => { ConnectionSecretStore.Remove(entry.Code); ToastWindow.Notify("Contraseña olvidada", "La próxima conexión volverá a pedirla."); };
            _savedCards.Children.Add(new Border { Width = 250, Padding = new Thickness(16), Margin = new Thickness(0, 0, 12, 12), Background = (System.Windows.Media.Brush)FindResource("CardBrush"), BorderBrush = (System.Windows.Media.Brush)FindResource("CardBorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = content });
        }
        if (_savedCards.Children.Count == 0) _savedCards.Children.Add(new TextBlock { Text = "Los equipos se guardan después de una conexión autorizada. También puedes añadirlos en Ajustes y seguridad.", TextWrapping = TextWrapping.Wrap, MaxWidth = 650 });
    }
    private void RememberConnectedDevice(string code)
    {
        var entry = DeviceBookStore.Load().FirstOrDefault(d => d.Code == code) ?? new DeviceBookEntry { Code = code, Alias = _viewer.HostName ?? code };
        entry.LocalHost = ViewerHostTextBox.Text; if (int.TryParse(ViewerPortTextBox.Text, out var port)) entry.LocalPort = port;
        if (!string.IsNullOrWhiteSpace(_viewer.MacAddress)) entry.MacAddress = _viewer.MacAddress;
        DeviceBookStore.Upsert(entry); _workspaceOwner?.RefreshDeviceBook();
    }
}
