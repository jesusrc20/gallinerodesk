using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;

namespace ReaRemote;
public partial class MainWindow
{
    private readonly TextBox _deviceFilter = new() { ToolTip = "Buscar por nombre, código o grupo", Margin = new Thickness(0, 8, 0, 14) };
    private readonly CheckBox _rememberConnection = new() { Content = "Recordar contraseña en esta PC", Margin = new Thickness(0, 8, 0, 0), ToolTip = "Se cifra con tu cuenta de Windows." };
    private void InitializeSavedDevices()
    {
        if (QuickConnectionPasswordBox.Parent is StackPanel passwordPanel) passwordPanel.Children.Add(_rememberConnection);
        if (WorkspaceCardsPanel.Parent is StackPanel workspace)
        {
            var at = workspace.Children.IndexOf(WorkspaceCardsPanel);
            var saved = new StackPanel { Margin = new Thickness(0, 16, 0, 20) };
            saved.Children.Add(new TextBlock { Text = "Buscar por nombre, código o grupo", Margin = new Thickness(0, 12, 0, 0) });
            saved.Children.Add(_deviceFilter); saved.Children.Add(_connectionCards); workspace.Children.Insert(at + 1, saved);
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
    private void RefreshSavedCards() => RefreshConnectionCards();
    private void RememberConnectedDevice(string code)
    {
        var entry = DeviceBookStore.Load().FirstOrDefault(d => d.Code == code) ?? new DeviceBookEntry { Code = code, Alias = _viewer.HostName ?? code };
        entry.LocalHost = ViewerHostTextBox.Text; if (int.TryParse(ViewerPortTextBox.Text, out var port)) entry.LocalPort = port;
        entry.LastConnectedAt = DateTimeOffset.UtcNow; entry.LastDirection = "Saliente";
        if (!string.IsNullOrWhiteSpace(_viewer.MacAddress)) entry.MacAddress = _viewer.MacAddress;
        DeviceBookStore.Upsert(entry); _workspaceOwner?.RefreshDeviceBook();
    }
}
