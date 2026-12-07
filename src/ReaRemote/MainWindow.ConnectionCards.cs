using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Button = System.Windows.Controls.Button;
using Brushes = System.Windows.Media.Brushes;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
namespace ReaRemote;
public partial class MainWindow
{
    private readonly StackPanel _connectionCards = new();
    private readonly StackPanel _homeConnectionCards = new();
    private readonly StackPanel _homeFavoriteCards = new();
    private readonly StackPanel _homeNetworkCards = new();
    private readonly Dictionary<string, bool> _reachableDevices = new();
    private readonly Dictionary<string, (LocalDeviceEndpoint Endpoint, long Seen)> _networkDevices = new();
    private readonly HashSet<string> _networkCodeConflicts = [];
    private string _networkScanStatus = "Buscando equipos disponibles…";
    private bool _checkingDevicePresence;
    private readonly HashSet<string> _allCardSections = [];
    private long _lastThumbnailTime;
    private bool _savingThumbnail;
    private readonly Dictionary<string, (ImageSource? Image, long ReadAt)> _cardPreviewCache = new();
    private ImageSource? CardPreview(string code)
    {
        var now = Environment.TickCount64;
        if (_cardPreviewCache.TryGetValue(code, out var cached) && now - cached.ReadAt < 20_000) return cached.Image;
        if (_cardPreviewCache.Count >= 32) _cardPreviewCache.Remove(_cardPreviewCache.MinBy(p => p.Value.ReadAt).Key);
        var image = RecentPreviewStore.Read(code); _cardPreviewCache[code] = (image, now); return image;
    }
    private async void SaveRecentThumbnail(ImageSource image)
    {
        if (_savingThumbnail || !_viewer.IsConnected || _viewer.IsDemo || Environment.TickCount64 - _lastThumbnailTime < 30_000 || image is not BitmapSource bitmap || !LocalDiscovery.ValidCode(ViewerCodeTextBox.Text)) return;
        _lastThumbnailTime = Environment.TickCount64; _savingThumbnail = true;
        try
        {
            var snapshot = bitmap.CloneCurrentValue(); snapshot.Freeze(); var code = ViewerCodeTextBox.Text;
            await RecentPreviewStore.SaveAsync(code, snapshot); (_workspaceOwner ?? this)._cardPreviewCache.Remove(code); (_workspaceOwner ?? this).RefreshSavedCards();
        }
        catch (Exception error) { StatusTextBlock.Text = "No se guardó la vista previa: " + error.Message; }
        finally { _savingThumbnail = false; }
    }
    private void RefreshConnectionCards()
    {
        _connectionCards.Children.Clear(); _homeConnectionCards.Children.Clear(); _homeNetworkCards.Children.Clear(); _homeFavoriteCards.Children.Clear(); var query = _deviceFilter.Text.Trim();
        var all = DeviceBookStore.Load().ToArray();
        var history = ConnectionHistoryStore.Load().Where(h => h.Direction == "Saliente" && h.Result == "Conectado" && LocalDiscovery.ValidCode(h.Peer)).GroupBy(h => h.Peer).ToDictionary(g => g.Key, g => g.Max(h => h.OccurredAt));
        foreach (var entry in all) if (entry.LastConnectedAt is null && history.TryGetValue(entry.Code, out var when)) entry.LastConnectedAt = when;
        var entries = all.Where(d => string.IsNullOrEmpty(query) || $"{d.Alias} {d.Code} {d.Group}".Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var target in new[] { _connectionCards, _homeConnectionCards })
        {
            var home = ReferenceEquals(target, _homeConnectionCards);
            var section = home ? _homeDashboard?.Section ?? "All" : "All";
            var source = home ? all : entries;
            var networkTarget = ReferenceEquals(target, _homeConnectionCards) ? _homeNetworkCards : target;
            var networkQuery = home ? "" : query;
            var discovered = _networkDevices.Values.Select(d => d.Endpoint).Where(d => string.IsNullOrEmpty(networkQuery) || $"{d.Name} {d.Code}".Contains(networkQuery, StringComparison.OrdinalIgnoreCase)).OrderBy(d => d.Name).Take(256).ToArray();
            const string networkSection = "Equipos descubiertos";
            AddSectionTitle(networkTarget, networkSection, discovered.Length, home);
            if (!home || discovered.Length == 0)
            {
                var description = new TextBlock { Text = _networkScanStatus, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
                description.SetResourceReference(TextBlock.ForegroundProperty, home ? "DashboardMuted" : "MutedBrush");
                networkTarget.Children.Add(description);
            }
            var networkCards = new WrapPanel { Margin = new Thickness(0, 0, 0, 22) }; networkTarget.Children.Add(networkCards);
            foreach (var device in discovered.Take(_allCardSections.Contains(networkSection) ? 256 : 6))
            {
                var saved = all.FirstOrDefault(d => d.Code == device.Code);
                networkCards.Children.Add(CreateDeviceCard(saved ?? new DeviceBookEntry { Code = device.Code, Alias = device.Name, Group = "Red local" }, device, home));
            }
            if (home) _homeNetworkCards.Visibility = section is "All" or "Network" ? Visibility.Visible : Visibility.Collapsed;
            var favorites = source.Where(d => d.Favorite).OrderBy(d => d.Alias).ToArray();
            if (section == "Favorites" || (section == "All" && (!home || favorites.Length > 0)))
                AddCardSection(home ? _homeFavoriteCards : target, "Favoritos", favorites, "Marca la estrella de un equipo para tenerlo siempre a mano.", home);
            if (section is "All" or "Recent")
                AddCardSection(target, "Sesiones recientes", source.Where(d => d.LastConnectedAt is not null).OrderByDescending(d => d.LastConnectedAt).ToArray(), "Aquí aparecerán las conexiones autorizadas que realices o recibas.", home, showPreview: true);
        }
        AddCardSection(_connectionCards, "Todos los equipos guardados", entries.OrderByDescending(d => d.Favorite).ThenBy(d => d.Group).ThenBy(d => d.Alias).ToArray(), "Añade un equipo en Ajustes y seguridad o conecta con su código.");
    }

    private void AddSectionTitle(StackPanel target, string title, int count, bool home)
    {
        var header = new DockPanel();
        var more = new Button
        {
            Content = _allCardSections.Contains(title) ? "Mostrar menos" : $"Mostrar todos ({count})",
            Style = (Style)FindResource(home ? "HeaderButton" : "SubtleButton"),
            Visibility = count > 6 ? Visibility.Visible : Visibility.Collapsed
        };
        DockPanel.SetDock(more, Dock.Right);
        header.Children.Add(more);
        more.Click += (_, _) => { if (!_allCardSections.Add(title)) _allCardSections.Remove(title); RefreshSavedCards(); };
        var label = new TextBlock { Text = title, FontSize = home ? 14 : 19, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        if (home) label.SetResourceReference(TextBlock.ForegroundProperty, "DashboardInk");
        header.Children.Add(label);
        var divider = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 8), Margin = new Thickness(0, 0, 0, 10), Child = header };
        divider.SetResourceReference(Border.BorderBrushProperty, home ? "DashboardBorder" : "CardBorderBrush");
        target.Children.Add(divider);
    }

    private void AddCardSection(StackPanel target, string title, DeviceBookEntry[] entries, string empty, bool home = false, bool showPreview = false)
    {
        AddSectionTitle(target, title, entries.Length, home);
        var cards = new WrapPanel { Margin = new Thickness(0, 0, 0, 22) };
        target.Children.Add(cards);
        foreach (var entry in entries.Take(_allCardSections.Contains(title) ? entries.Length : 6))
            cards.Children.Add(CreateDeviceCard(entry, home: home, showPreview: showPreview));
        if (entries.Length == 0)
        {
            var description = new TextBlock { Text = empty, TextWrapping = TextWrapping.Wrap, MaxWidth = 650, Margin = new Thickness(0, 4, 0, 14) };
            description.SetResourceReference(TextBlock.ForegroundProperty, home ? "DashboardMuted" : "MutedBrush");
            cards.Children.Add(description);
        }
    }
    private FrameworkElement CreateDeviceCard(DeviceBookEntry entry, LocalDeviceEndpoint? network = null, bool home = false, bool showPreview = false)
    {
        var active = _sessionWindows.Any(w => w.ViewerCodeTextBox.Text == entry.Code && w._viewer.IsConnected) || _host?.Participants.Any(p => p.Code == entry.Code) == true;
        var available = active || _reachableDevices.GetValueOrDefault(entry.Code);
        var failedProbe = _networkChecks.TryGetValue(entry.Code, out var networkCheck) && !networkCheck.Available;
        var conflict = _networkCodeConflicts.Contains(entry.Code);
        var preview = !home || showPreview ? CardPreview(entry.Code) : null;
        var useTheme = home && preview is null;
        var root = new Grid { Clip = new RectangleGeometry(new Rect(0, 0, 244, 170), 8, 8) };
        if (useTheme) root.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty, "DashboardSurface");
        else
        {
            root.Background = new LinearGradientBrush(Color.FromRgb(39, 22, 63), Color.FromRgb(24, 49, 82), 35);
            if (preview is not null) root.Children.Add(new Image { Source = preview, Stretch = Stretch.UniformToFill });
            root.Children.Add(new Border { Background = new LinearGradientBrush(Color.FromArgb(145, 20, 12, 30), Color.FromArgb(235, 12, 11, 21), 90) });
        }
        var open = new Button { Style = (Style)FindResource("DeviceCardButton"), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(14), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, ToolTip = "Conectar a " + entry.Alias };
        var body = new Grid(); body.RowDefinitions.Add(new() { Height = GridLength.Auto }); body.RowDefinitions.Add(new()); body.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var name = new TextBlock { Text = string.IsNullOrWhiteSpace(entry.Alias) ? entry.Code : entry.Alias, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 30, 0) }; body.Children.Add(name);
        if (useTheme) name.SetResourceReference(TextBlock.ForegroundProperty, "DashboardInk");
        var group = new TextBlock { Text = network?.DiscoveredVia is not null ? "Red compartida" : entry.Group, ToolTip = network?.Gateway is not null ? "Conexión directa o mediante un enlace local cifrado, sin configurar direcciones." : null, Foreground = Brushes.WhiteSmoke, FontSize = 11, Opacity = .8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, 5, 0, 0) }; Grid.SetRow(group, 1); body.Children.Add(group);
        if (useTheme) group.SetResourceReference(TextBlock.ForegroundProperty, "DashboardMuted");
        var footer = new StackPanel();
        footer.Children.Add(new TextBlock { Text = conflict ? "Código duplicado · revisar instalación" : active ? "Conectado ahora" : failedProbe ? "Detectado · revisar conexión" : network is not null ? network.Sessions > 0 ? $"Disponible · {network.Sessions} sesión(es)" : "Disponible · Windows" : entry.LastConnectedAt is { } date ? $"{entry.LastDirection} · {date.ToLocalTime():dd/MM HH:mm}" : "Windows · Guardado", Foreground = conflict || failedProbe ? Brushes.Gold : Brushes.WhiteSmoke, FontSize = 11, Margin = new Thickness(0, 0, 0, 5) });
        footer.Children.Add(new TextBlock { Text = ConnectionRequestWindow.FormatCode(entry.Code), Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.SemiBold }); Grid.SetRow(footer, 2); body.Children.Add(footer); open.Content = body; root.Children.Add(open);
        if (useTheme)
        {
            ((TextBlock)footer.Children[0]).SetResourceReference(TextBlock.ForegroundProperty, "DashboardMuted");
            ((TextBlock)footer.Children[1]).SetResourceReference(TextBlock.ForegroundProperty, "DashboardInk");
        }
        open.Click += async (_, _) =>
        {
            if (conflict) { ToastWindow.Notify("Código duplicado", "Dos equipos anuncian el mismo código con identidades diferentes. Revisa las instalaciones antes de conectar.", error: true); return; }
            QuickConnectionPasswordBox.Clear(); ViewerUnattendedPasswordBox.Clear();
            var endpoint = _networkDevices.TryGetValue(entry.Code, out var found) ? found.Endpoint : network;
            await OpenSessionWindowAsync(entry.Code, endpoint, promptForCredentials: true);
        };
        var status = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = failedProbe ? Brushes.Orange : available ? Brushes.LimeGreen : Brushes.SlateGray, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, 42, 0, 0), ToolTip = active ? "Hay una sesión activa" : failedProbe ? networkCheck.Detail : available ? "Disponible en esta red" : _reachableDevices.ContainsKey(entry.Code) ? "No respondió a la última búsqueda en la red" : "Disponibilidad sin comprobar" }; root.Children.Add(status);
        var favorite = new Button { Width = 30, MinWidth = 0, Height = 30, Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 8, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = entry.Favorite ? "Quitar de favoritos" : "Añadir a favoritos" };
        favorite.Content = new System.Windows.Shapes.Path { Data = Geometry.Parse("M10,1 L12.8,7 L19.5,7.8 L14.5,12.4 L16,19 L10,15.7 L4,19 L5.5,12.4 L.5,7.8 L7.2,7 Z"), Width = 18, Height = 18, Stretch = Stretch.Uniform, Stroke = Brushes.White, StrokeThickness = 1.3, Fill = entry.Favorite ? Brushes.Gold : Brushes.Transparent };
        if (home && favorite.Content is System.Windows.Shapes.Path star)
        {
            if (useTheme) star.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "DashboardAccent");
            if (entry.Favorite) star.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "DashboardAccent");
        }
        favorite.Click += (_, _) => { entry.Favorite = !entry.Favorite; DeviceBookStore.Upsert(entry); RefreshDeviceBook(); }; root.Children.Add(favorite);
        var menuButton = new Button { Content = "···", FontSize = 19, Width = 30, MinWidth = 0, Height = 30, Padding = new Thickness(0), Background = Brushes.Transparent, Foreground = Brushes.White, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 7, 7), ToolTip = "Opciones del equipo" }; root.Children.Add(menuButton);
        if (useTheme) menuButton.SetResourceReference(Button.ForegroundProperty, "DashboardInk");
        menuButton.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = menuButton };
            void Add(string text, Action action) { var item = new MenuItem { Header = text }; item.Click += (_, _) => action(); menu.Items.Add(item); }
            Add("Copiar código", () => System.Windows.Clipboard.SetText(entry.Code));
            Add("Editar en la libreta", () => AddressBook_Click(this, new RoutedEventArgs()));
            Add("Encender equipo", async () => await WakeDeviceAsync(entry.Code));
            Add("Olvidar contraseña", () => { ConnectionSecretStore.Remove(entry.Code); ToastWindow.Notify("Contraseña olvidada", "Se pedirá en la próxima conexión."); });
            Add("Borrar vista previa", () => { RecentPreviewStore.Remove(entry.Code); _cardPreviewCache.Remove(entry.Code); RefreshSavedCards(); });
            menu.IsOpen = true;
        };
        var card = new Border { Width = 244, Height = 170, CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 12, 12), Child = root };
        if (home)
        {
            card.BorderThickness = new Thickness(1, 1, 1, showPreview ? 3 : 1);
            card.SetResourceReference(Border.BorderBrushProperty, showPreview ? "DashboardAccent" : "DashboardBorder");
        }
        return card;
    }
    private async Task RefreshDevicePresenceAsync()
    {
        if (!Environment.GetCommandLineArgs().Any(a => a.EndsWith("-verify", StringComparison.Ordinal))) await RepairLocalDiscoveryAsync();
        if (_checkingDevicePresence || _sessionWindow || !IsVisible || WindowState == WindowState.Minimized || Environment.GetCommandLineArgs().Any(a => a.EndsWith("-verify", StringComparison.Ordinal))) return;
        _checkingDevicePresence = true;
        _networkScanStatus = "Buscando equipos disponibles…"; RefreshSavedCards();
        try
        {
            var results = await LocalDiscovery.ScanAsync(_localConnectionCancellation.Token);
            var now = Environment.TickCount64;
            _networkCodeConflicts.Clear();
            foreach (var group in results.GroupBy(d => d.Code))
            {
                if (group.Select(d => d.Fingerprint).Distinct().Skip(1).Any()) _networkCodeConflicts.Add(group.Key);
                if (group.Key == PersistentDeviceIdentity.Code) continue;
                _networkDevices[group.Key] = (group.First(), now);
                if (!_networkCodeConflicts.Contains(group.Key)) WakeTargetStore.Default.Remember(group.First());
            }
            foreach (var code in _networkDevices.Where(d => now - d.Value.Seen > 45_000).Select(d => d.Key).ToArray()) _networkDevices.Remove(code);
            foreach (var code in _reachableDevices.Keys.ToArray()) _reachableDevices[code] = _networkDevices.ContainsKey(code);
            foreach (var code in _networkDevices.Keys) _reachableDevices[code] = true;
            // Older hosts answer code lookups but do not advertise a LAN roster.
            using var limit = new SemaphoreSlim(4);
            await Task.WhenAll(DeviceBookStore.Load().Where(d => d.Code != PersistentDeviceIdentity.Code && !_networkDevices.ContainsKey(d.Code)).Take(32).Select(async entry =>
            {
                await limit.WaitAsync(_localConnectionCancellation.Token);
                try { _reachableDevices[entry.Code] = await LocalDiscovery.FindAsync(entry.Code, _localConnectionCancellation.Token, timeout: TimeSpan.FromMilliseconds(450)) is not null; }
                finally { limit.Release(); }
            }));
            _networkScanStatus = _networkDevices.Count == 0 ? "No se encontraron equipos. Actualiza GallineroDesk en las otras PCs y activa «Disponible en la red local»." : $"{_networkDevices.Count} equipo(s) detectado(s) · Selecciona uno para conectar · Se actualiza cada 15 segundos";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _networkScanStatus = "No se pudo buscar en la red: " + error.Message; }
        finally { _checkingDevicePresence = false; if (!_localConnectionCancellation.IsCancellationRequested) { RefreshSavedCards(); UpdateReadiness(); await ProbeNetworkDevicesAsync(); } }
    }
}
