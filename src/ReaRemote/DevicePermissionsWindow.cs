using System.Windows;
using System.Windows.Controls;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Button = System.Windows.Controls.Button;
namespace ReaRemote;
internal sealed class DevicePermissionsWindow : Window
{
    public SessionPermissions DefaultPermissions { get; private set; }
    public DevicePermissionsWindow(SessionPermissions defaults, string? code = null)
    {
        Title = "Permisos de acceso · GallineroDesk"; Width = 590; Height = 615; MinHeight = 520; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DefaultPermissions = defaults;
        Content = new DevicePermissionsView(defaults, permissions => { DefaultPermissions = permissions; DialogResult = true; }, code);
    }
}

internal sealed class DevicePermissionsView : System.Windows.Controls.UserControl
{
    private readonly ComboBox _profiles = new() { Margin = new Thickness(0, 12, 0, 12) };
    private readonly CheckBox _inherit = new() { Content = "Usar permisos predeterminados", Margin = new Thickness(0, 0, 0, 16) };
    private readonly CheckBox[] _checks;
    private readonly Dictionary<string, SessionPermissions?> _pending = new();
    private readonly TextBlock _profileHint = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray, Margin = new Thickness(0, 0, 0, 12) };
    private string? _currentFingerprint;
    private bool _loading;
    private bool _unverifiedProfile;
    private sealed record UnverifiedDevice(string Name, string Code) { public override string ToString() => Name + " · " + ConnectionRequestWindow.FormatCode(Code) + " · pendiente"; }
    private SessionPermissions DefaultPermissions { get; set; }

    public DevicePermissionsView(SessionPermissions defaults, Action<SessionPermissions> onSaved, string? code = null)
    {
        DefaultPermissions = defaults;
        var panel = new StackPanel { Margin = new Thickness(26) }; Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text = "Permisos que concede este equipo", FontSize = 23, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "Define un perfil general y excepciones para las PCs que ya se han conectado a este equipo.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        var known = ControllerPermissionStore.Default.Load();
        _profiles.Items.Add("Predeterminados · cualquier equipo autorizado"); foreach (var item in known.OrderBy(e => e.Name)) _profiles.Items.Add(item);
        foreach (var saved in DeviceBookStore.Load().Where(d => known.All(k => k.Code != d.Code))) _profiles.Items.Add(new UnverifiedDevice(saved.Alias, saved.Code));
        panel.Children.Add(_profiles); panel.Children.Add(_profileHint); panel.Children.Add(_inherit);
        _checks = new[] { "Ver pantalla", "Controlar teclado y ratón", "Escuchar audio", "Portapapeles de texto", "Archivos y carpetas", "Chat", "Reiniciar el equipo" }.Select(text => new CheckBox { Content = text, Margin = new Thickness(0, 6, 0, 6) }).ToArray();
        foreach (var check in _checks) panel.Children.Add(check);
        panel.Children.Add(new TextBlock { Text = "Los perfiles se vinculan a la identidad autenticada, no al nombre ni al código anunciado. Se aplican a nuevas conexiones; reconecta las sesiones activas.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 16), Foreground = System.Windows.Media.Brushes.DimGray });
        var save = new Button { Content = "Guardar permisos", IsDefault = true }; panel.Children.Add(save);
        save.Click += (_, _) => { Capture(); foreach (var pair in _pending) ControllerPermissionStore.Default.SetPermissions(pair.Key, pair.Value); onSaved(DefaultPermissions); };
        _profiles.SelectionChanged += (_, _) => { if (!_loading) Capture(); LoadProfile(); };
        _inherit.Click += (_, _) => { foreach (var check in _checks) check.IsEnabled = _inherit.IsChecked != true; };
        _loading = true;
        _profiles.SelectedItem = code is null ? _profiles.Items[0] : _profiles.Items.Cast<object>().FirstOrDefault(item => item is ControllerPermissionEntry entry && entry.Code == code || item is UnverifiedDevice device && device.Code == code) ?? _profiles.Items[0];
        _loading = false;
        LoadProfile();
    }
    private SessionPermissions Read() => new(_checks[0].IsChecked == true, _checks[1].IsChecked == true, _checks[2].IsChecked == true, _checks[3].IsChecked == true, _checks[4].IsChecked == true, _checks[5].IsChecked == true, _checks[6].IsChecked == true);
    private void Capture() { if (_unverifiedProfile) return; if (_currentFingerprint is null) DefaultPermissions = Read(); else _pending[_currentFingerprint] = _inherit.IsChecked == true ? null : Read(); }
    private void LoadProfile()
    {
        _currentFingerprint = (_profiles.SelectedItem as ControllerPermissionEntry)?.Fingerprint;
        _unverifiedProfile = _profiles.SelectedItem is UnverifiedDevice;
        _profileHint.Text = _unverifiedProfile ? "Este equipo está en tu libreta. Debe conectarse a esta PC una vez para verificar su identidad automáticamente; después podrás asignarle permisos propios. Mientras tanto usa los predeterminados." : "Los equipos sin un perfil propio heredan los permisos predeterminados.";
        var entry = _profiles.SelectedItem as ControllerPermissionEntry;
        var custom = _currentFingerprint is not null && _pending.TryGetValue(_currentFingerprint, out var edited) ? edited : entry?.Permissions;
        var permissions = custom ?? DefaultPermissions;
        _inherit.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible; _inherit.IsChecked = custom is null;
        var flags = new[] { permissions.ViewScreen, permissions.ControlInput, permissions.Audio, permissions.Clipboard, permissions.Files, permissions.Chat, permissions.Restart };
        for (var i = 0; i < _checks.Length; i++) { _checks[i].IsChecked = flags[i]; _checks[i].IsEnabled = !_unverifiedProfile && (entry is null || custom is not null); }
    }
}
