using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
namespace ReaRemote;
internal sealed class NetworkAddressBookWindow : Window
{
    private readonly ListBox _devices = new() { MinWidth = 260, Margin = new Thickness(0, 0, 22, 0) };
    private readonly TextBox _name = new() { MaxLength = 64 }, _code = new() { MaxLength = 9 }, _group = new() { MaxLength = 60 };
    private readonly CheckBox _favorite = new() { Content = "Añadir a favoritos", Margin = new Thickness(0, 14, 0, 14) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
    private readonly IReadOnlyList<LocalDeviceEndpoint> _network;
    public string? ConnectCode { get; private set; }
    public NetworkAddressBookWindow(IReadOnlyList<LocalDeviceEndpoint> network, Func<string, Task> wake)
    {
        _network = network; Title = "Libreta de equipos · GallineroDesk"; Width = 860; Height = 570; MinWidth = 760; MinHeight = 520; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new Grid { Margin = new Thickness(26) }; root.RowDefinitions.Add(new() { Height = GridLength.Auto }); root.RowDefinitions.Add(new()); Content = root;
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 20) }; heading.Children.Add(new TextBlock { Text = "Libreta de equipos", FontSize = 24, FontWeight = FontWeights.SemiBold }); heading.Children.Add(new TextBlock { Text = "Elige una PC de la red y guárdala con un nombre. Sin IP, puertos ni MAC.", Margin = new Thickness(0, 7, 0, 0) }); root.Children.Add(heading);
        var grid = new Grid(); Grid.SetRow(grid, 1); root.Children.Add(grid); grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new() { Width = new GridLength(1.3, GridUnitType.Star) }); grid.Children.Add(_devices);
        var form = new StackPanel(); Grid.SetColumn(form, 1); grid.Children.Add(form);
        void Field(string label, UIElement field) { form.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 9, 0, 5) }); form.Children.Add(field); }
        Field("Nombre", _name); Field("Código del equipo", _code); Field("Grupo", _group); form.Children.Add(_favorite);
        var save = new Button { Content = "Guardar equipo", Margin = new Thickness(0, 0, 0, 8) }; form.Children.Add(save);
        save.Click += (_, _) =>
        {
            if (!LocalDiscovery.ValidCode(_code.Text) || _code.Text == PersistentDeviceIdentity.Code) { _status.Text = "Selecciona otra PC o introduce su código de nueve dígitos."; return; }
            var entry = DeviceBookStore.Load().FirstOrDefault(d => d.Code == _code.Text) ?? new DeviceBookEntry { Code = _code.Text };
            entry.Alias = string.IsNullOrWhiteSpace(_name.Text) ? entry.Code : _name.Text.Trim(); entry.Group = string.IsNullOrWhiteSpace(_group.Text) ? "Red local" : _group.Text.Trim(); entry.Favorite = _favorite.IsChecked == true;
            DeviceBookStore.Upsert(entry); Reload(); _status.Text = "Equipo guardado.";
        };
        var buttons = new WrapPanel(); form.Children.Add(buttons);
        var connect = new Button { Content = "Conectar", Margin = new Thickness(0, 0, 8, 8), Style = (Style)System.Windows.Application.Current.FindResource("SecondaryButton") }; buttons.Children.Add(connect);
        connect.Click += (_, _) => { if (LocalDiscovery.ValidCode(_code.Text) && _code.Text != PersistentDeviceIdentity.Code) { ConnectCode = _code.Text; Close(); } else _status.Text = "Selecciona el código de otra computadora."; };
        var power = new Button { Content = "Encender", Margin = new Thickness(0, 0, 8, 8), Style = (Style)System.Windows.Application.Current.FindResource("SecondaryButton") }; buttons.Children.Add(power);
        power.Click += async (_, _) => { if (!LocalDiscovery.ValidCode(_code.Text)) return; power.IsEnabled = false; try { await wake(_code.Text); } finally { power.IsEnabled = true; } };
        var remove = new Button { Content = "Quitar de la libreta", Style = (Style)System.Windows.Application.Current.FindResource("SubtleButton") }; buttons.Children.Add(remove);
        remove.Click += (_, _) => { if (DeviceBookStore.Load().FirstOrDefault(d => d.Code == _code.Text) is { } saved) { DeviceBookStore.Remove(saved.Id); Reload(); _status.Text = "Equipo quitado de la libreta. Puede seguir apareciendo si está disponible en la red."; } };
        form.Children.Add(_status);
        _devices.SelectionChanged += (_, _) => { if (_devices.SelectedItem is DeviceBookEntry entry) { _name.Text = entry.Alias; _code.Text = entry.Code; _group.Text = entry.Group; _favorite.IsChecked = entry.Favorite; } };
        Reload();
    }
    private void Reload()
    {
        var saved = DeviceBookStore.Load().ToList();
        foreach (var endpoint in _network.Where(d => saved.All(e => e.Code != d.Code))) saved.Add(new() { Code = endpoint.Code, Alias = endpoint.Name, Group = "Detectado en la red" });
        _devices.ItemsSource = saved; _devices.SelectedIndex = saved.Count > 0 ? 0 : -1;
        if (saved.Count == 0) _status.Text = "Aún no hay equipos. Déjalos disponibles en la misma red o introduce un código para guardarlo.";
    }
}
