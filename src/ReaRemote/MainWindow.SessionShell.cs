using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Brush = System.Windows.Media.Brush;
using Panel = System.Windows.Controls.Panel;

namespace ReaRemote;
public partial class MainWindow
{
    private readonly Dictionary<MainWindow, TabItem> _sessionTabs = new();
    private readonly Dictionary<string, Window> _actionWindows = new();
    private MainWindow DialogOwner => _workspaceOwner ?? this;
    private MainWindow? ActiveSession => _sessionTabs.FirstOrDefault(pair => ReferenceEquals(pair.Value, SessionTabs.SelectedItem)).Key;
    private void InitializeSessionShell()
    {
        if (_sessionWindow) return;
        if (SyncClipboardCheckBox.Parent is Panel clipboardParent && SectionOf(DisplayNameTextBox) is Border { Child: StackPanel preferences }) { clipboardParent.Children.Remove(SyncClipboardCheckBox); SyncClipboardCheckBox.Margin = new Thickness(0, 10, 0, 0); preferences.Children.Add(SyncClipboardCheckBox); }
        IsVisibleChanged += async (_, _) => await SyncSessionVisibilityAsync();
        System.Net.NetworkInformation.NetworkAddressChangedEventHandler networkChanged = (_, _) => { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(async () => { _lastExternalProbe = null; _firewall = null; _networkChecks.Clear(); UpdateReadiness(); await RefreshDevicePresenceAsync(); }); };
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += networkChanged;
        Closed += (_, _) => System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= networkChanged;
        Closed += (_, _) => { foreach (var window in _actionWindows.Values.ToArray()) window.Close(); };
        if (HomeTab.Content is ScrollViewer { Content: StackPanel home })
        {
            home.MaxWidth = double.PositiveInfinity; home.HorizontalAlignment = HorizontalAlignment.Stretch;
            // Keep identity, connection and network status together above device cards.
            var quick = (Border)QuickConnectCodeTextBox.Parent.GetVisualAncestor<Border>();
            var identity = (Border)SessionCodeTextBox.Parent.GetVisualAncestor<Border>();
            if (quick.Parent is Panel quickParent && identity.Parent is Panel identityParent)
            {
                quickParent.Children.Remove(quick); identityParent.Children.Remove(identity);
                if (identityParent.Parent is Grid legacyDetails) legacyDetails.Visibility = Visibility.Collapsed;
                AvailabilityTextBlock.Visibility = Visibility.Collapsed;
                if (ToggleAvailabilityButton.Parent is Panel toggleParent) toggleParent.Children.Remove(ToggleAvailabilityButton);
                SessionCodeTextBox.Margin = new Thickness(0, 10, 0, 0); SessionCodeTextBox.FontSize = 30;
                if (identity.Child is StackPanel identityFields && identityFields.Children.OfType<Grid>().FirstOrDefault()?.Children.OfType<StackPanel>().FirstOrDefault() is { } identityHeader)
                    foreach (var caption in identityHeader.Children.OfType<TextBlock>().Skip(1)) caption.Visibility = Visibility.Collapsed;
                var hero = new Grid { Margin = new Thickness(0, 0, 0, 18) };
                hero.ColumnDefinitions.Add(new() { Width = new GridLength(320) }); hero.ColumnDefinitions.Add(new() { Width = new GridLength(18) }); hero.ColumnDefinitions.Add(new());
                quick.Margin = new Thickness(0); identity.Margin = new Thickness(0); Grid.SetColumn(quick, 2); hero.Children.Add(identity); hero.Children.Add(quick);
                quick.Padding = new Thickness(18); QuickConnectionStatusTextBlock.Visibility = Visibility.Collapsed;
                if (QuickConnectCodeTextBox.Parent is FrameworkElement codeRow) codeRow.Margin = new Thickness(0, 10, 0, 0);
                if (QuickConnectionPasswordBox.Parent is FrameworkElement passwordColumn && passwordColumn.Parent is FrameworkElement passwordRow) passwordRow.Margin = new Thickness(0, 8, 0, 0);
                _rememberConnection.Margin = new Thickness(0, 5, 0, 0); _rememberConnection.FontSize = 12;
                home.Children.Insert(2, hero);
            }
            home.Children.Insert(3, BuildReadinessPanel());
        }
    }
    private void AttachSessionTab(MainWindow child, string code, string? name)
    {
        child.ViewerCodeTextBox.Text = code;
        var content = (UIElement)child.ConnectTab.Content; child.ConnectTab.Content = null;
        child.SyncClipboardCheckBox.IsChecked = SyncClipboardCheckBox.IsChecked;
        ConfigureInlineConnection(child, code, name);
        var viewerArea = ((Grid)content).Children.OfType<Grid>().FirstOrDefault(element => Grid.GetRow(element) == 2);
        if (viewerArea is not null) viewerArea.Visibility = Visibility.Collapsed;
        child.ShellRoot.Children.Remove(child.MainRoot);
        child.MainRoot.Children.Remove(child.FullscreenOverlay);
        var wrapper = new Grid { Background = (Brush)FindResource("WindowBrush") }; wrapper.RowDefinitions.Add(new()); wrapper.RowDefinitions.Add(new() { Height = GridLength.Auto });
        wrapper.Children.Add(content);
        var statusParent = (DockPanel)child.StatusTextBlock.Parent; statusParent.Children.Remove(child.StatusTextBlock);
        var footer = new Border { Padding = new Thickness(14, 8, 14, 8), Background = System.Windows.Media.Brushes.White, Child = child.StatusTextBlock };
        Grid.SetRow(footer, 1); wrapper.Children.Add(footer); Grid.SetRowSpan(child.FullscreenOverlay, 2); wrapper.Children.Add(child.FullscreenOverlay);
        var header = new DockPanel();
        var close = new Button { Content = "×", Width = 25, MinWidth = 0, Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(12, 0, 0, 0), ToolTip = "Cerrar esta conexión", Style = (Style)FindResource("SubtleButton") };
        DockPanel.SetDock(close, Dock.Right); header.Children.Add(close);
        var label = new TextBlock { Text = string.IsNullOrWhiteSpace(name) ? ConnectionRequestWindow.FormatCode(code) : name, MaxWidth = 165, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = code };
        header.Children.Add(label);
        var tab = new TabItem { Header = header, Content = wrapper, ToolTip = code };
        _sessionTabs[child] = tab; SessionTabs.Items.Add(tab); SessionTabs.SelectedItem = tab;
        CompactSessionToolbar(child);
        close.Click += async (_, _) => await CloseSessionTabAsync(child);
        child._viewer.ConnectionStateChanged += (connected, _) => Dispatcher.BeginInvoke(() => { label.Opacity = connected ? 1 : .55; if (connected && child._viewer.HostName is { } hostName) label.Text = hostName; if (viewerArea is not null) viewerArea.Visibility = connected ? Visibility.Visible : Visibility.Collapsed; child.ConnectionSetupPanel.Visibility = connected ? Visibility.Collapsed : Visibility.Visible; });
    }
    private void ConfigureInlineConnection(MainWindow child, string code, string? name)
    {
        static void Detach(FrameworkElement element) { if (element.Parent is Panel panel) panel.Children.Remove(element); }
        foreach (var element in new FrameworkElement[] { child.ViewerCodeTextBox, child.ViewerUnattendedPasswordBox, child.ViewerInvitationTextBox, child._rememberConnection, child.ConnectButton, child.QuickConnectionStatusTextBlock }) Detach(element);
        child.ConnectionSetupPanel.Children.Clear(); child.ConnectionSetupPanel.Margin = new Thickness(28, 32, 28, 20); child.ConnectionSetupPanel.MaxWidth = 590; child.ConnectionSetupPanel.HorizontalAlignment = HorizontalAlignment.Center;
        var form = new StackPanel();
        form.Children.Add(new TextBlock { Text = "Conectar a " + (string.IsNullOrWhiteSpace(name) ? ConnectionRequestWindow.FormatCode(code) : name), FontSize = 25, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        form.Children.Add(new TextBlock { Text = "Introduce su contraseña para entrar directamente o solicita autorización al usuario.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 18), Foreground = System.Windows.Media.Brushes.DimGray });
        form.Children.Add(new TextBlock { Text = "Equipo", Margin = new Thickness(0, 0, 0, 5) }); child.ViewerCodeTextBox.FontSize = 17; child.ViewerCodeTextBox.IsReadOnly = true; form.Children.Add(child.ViewerCodeTextBox);
        form.Children.Add(new TextBlock { Text = "Contraseña de conexión", Margin = new Thickness(0, 16, 0, 5) }); form.Children.Add(child.ViewerUnattendedPasswordBox);
        child.ViewerUnattendedPasswordBox.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await child.ConnectByCodeAsync(code); } };
        child._rememberConnection.IsChecked = _rememberConnection.IsChecked; form.Children.Add(child._rememberConnection);
        var buttons = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) }; child.ConnectButton.Content = "Conectar"; child.ConnectButton.Margin = new Thickness(0, 0, 8, 8); buttons.Children.Add(child.ConnectButton);
        var consent = new Button { Content = "Solicitar autorización", Style = (Style)FindResource("SecondaryButton"), Margin = new Thickness(0, 0, 0, 8) }; buttons.Children.Add(consent);
        consent.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(IsEnabled)) { Source = child.ConnectButton });
        consent.Click += async (_, _) => { child.ViewerUnattendedPasswordBox.Clear(); child.ViewerInvitationTextBox.Clear(); await child.ConnectByCodeAsync(code); }; form.Children.Add(buttons);
        child.QuickConnectionStatusTextBlock.Visibility = Visibility.Visible; child.QuickConnectionStatusTextBlock.MaxWidth = 500; child.QuickConnectionStatusTextBlock.TextWrapping = TextWrapping.Wrap; form.Children.Add(child.QuickConnectionStatusTextBlock);
        var invitation = new Expander { Header = "Usar una invitación temporal", Margin = new Thickness(0, 12, 0, 0), Content = child.ViewerInvitationTextBox }; form.Children.Add(invitation);
        var diagnose = new Button { Content = "Revisar disponibilidad de red", HorizontalAlignment = HorizontalAlignment.Left, Style = (Style)FindResource("SubtleButton"), Margin = new Thickness(0, 14, 0, 0) }; diagnose.Click += (_, _) => ShowNetworkDiagnostics(); form.Children.Add(diagnose);
        child.ConnectionSetupPanel.Children.Add(new Border { Padding = new Thickness(26), Background = System.Windows.Media.Brushes.White, BorderBrush = (Brush)FindResource("CardBorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = form });
    }
    private void CompactSessionToolbar(MainWindow child)
    {
        if (child.ViewerSendFileButton.Parent is not Panel toolbar) return;
        var extra = new List<Button> { child.RecordButton, child.RestartRemoteButton };
        foreach (var button in toolbar.Children.OfType<Button>().ToArray())
        {
            if (button.Content?.ToString() == "Bloquear Windows") extra.Add(button);
            if (button.Content?.ToString() == "Calidad de vídeo") button.Content = "Vídeo";
            if (button.Content?.ToString() == "Explorar archivos") button.Content = "Archivos";
        }
        child.FullscreenButton.Content = "Pantalla completa"; child.FullscreenButton.ToolTip = "Pantalla completa (F11)";
        child.ViewerSendFileButton.Content = "Enviar archivo"; child.ViewerSendFolderButton.Content = "Carpeta";
        foreach (var button in extra) button.Visibility = Visibility.Collapsed;
        var more = new Button { Content = "Más ▾", Style = (Style)FindResource("SecondaryButton"), Margin = new Thickness(8, 0, 0, 0) }; toolbar.Children.Add(more);
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = more };
            foreach (var button in extra) { var item = new MenuItem { Header = button.Content, IsEnabled = button.IsEnabled }; item.Click += (_, _) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); menu.Items.Add(item); }
            var clipboard = new MenuItem { Header = "Sincronizar texto del portapapeles", IsCheckable = true, IsChecked = child.SyncClipboardCheckBox.IsChecked == true, IsEnabled = child._viewer.GrantedPermissions.Clipboard };
            clipboard.Click += (_, _) => child.SyncClipboardCheckBox.IsChecked = clipboard.IsChecked; menu.Items.Add(clipboard); menu.IsOpen = true;
        };
    }
    private async Task CloseSessionTabAsync(MainWindow child)
    {
        if (!_sessionTabs.TryGetValue(child, out var tab)) return;
        child._localConnectionCancellation.Cancel();
        child.ExitFullscreen(); await child.ReleasePressedKeysAsync(); await child._viewer.DisconnectAsync();
        _sessionTabs.Remove(child); SessionTabs.Items.Remove(tab); tab.Content = null;
        child._exitApplication = true; child.Close();
        if (SessionTabs.SelectedItem is null) SessionTabs.SelectedItem = OverviewTab;
    }
    private async void SessionTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != SessionTabs || _settings is null) return;
        await SyncSessionVisibilityAsync();
    }
    private async Task SyncSessionVisibilityAsync()
    {
        foreach (var pair in _sessionTabs.ToArray())
        {
            var selected = ReferenceEquals(pair.Value, SessionTabs.SelectedItem) && IsVisible && WindowState != WindowState.Minimized;
            try { if (!selected) { await pair.Key.ReleasePressedKeysAsync(); await pair.Key._viewer.ReleaseInputAsync(); } await pair.Key._viewer.SetVideoVisibleAsync(selected); }
            catch (Exception error) { StatusTextBlock.Text = error.Message; }
        }
    }
    private void Actions_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ActionsButton };
        void Add(string title, Action action) { var item = new MenuItem { Header = title }; item.Click += (_, _) => action(); menu.Items.Add(item); }
        Add("Estado y diagnóstico de red", ShowNetworkDiagnostics);
        Add("Contraseña de conexión", () => OpenActionPanel("Contraseña de conexión", SectionOf(UnattendedPasswordBox)));
        Add("Preferencias", () => OpenActionPanel("Preferencias", SectionOf(DisplayNameTextBox)));
        Add("Detalles de este equipo", () => { if (HostFingerprintTextBox.Parent.GetVisualAncestor<Grid>() is FrameworkElement details) OpenActionPanel("Detalles de este equipo", details); });
        Add("Inicio con Windows", () => OpenActionPanel("Inicio con Windows", SectionOf(StartWithWindowsCheckBox)));
        Add("Actualizaciones", () => OpenActionPanel("Actualizaciones", SectionOf(AutomaticUpdatesCheckBox)));
        Add("Historial de conexiones", () => OpenActionPanel("Historial de conexiones", SectionOf(ConnectionHistoryListBox)));
        Add("Invitación temporal", () => OpenActionPanel("Invitación temporal", SectionOf(InvitationMinutesTextBox)));
        Add("Conexiones y participantes", () => OpenActionPanel("Conexiones y participantes", ConnectionManagementPanel));
        Add("Licencias", () => AuthenticationLicenses_Click(this, new RoutedEventArgs()));
        menu.Items.Add(new Separator()); Add("Salir de GallineroDesk", ExitApplication); menu.IsOpen = true;
    }
    private static FrameworkElement SectionOf(DependencyObject control)
    {
        for (var current = LogicalTreeHelper.GetParent(control); current is not null; current = LogicalTreeHelper.GetParent(current)) if (current is Border border) return border;
        throw new InvalidOperationException("No se encontró el panel de la acción.");
    }
    private void OpenActionPanel(string title, FrameworkElement content, TabItem? sourceTab = null)
    {
        if (_actionWindows.TryGetValue(title, out var opened)) { opened.Activate(); return; }
        var parent = content.Parent as Panel; var index = parent?.Children.IndexOf(content) ?? -1;
        if (parent is not null) parent.Children.Remove(content); else if (sourceTab is not null) sourceTab.Content = null; else return;
        var oldMargin = content.Margin; var oldVisibility = content.Visibility; content.Visibility = Visibility.Visible; content.Margin = new Thickness(0);
        var dialog = new Window { Owner = this, Title = title + " · GallineroDesk", Width = sourceTab is null ? 620 : 1000, Height = 620, MinWidth = 480, MinHeight = 380, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (Brush)FindResource("WindowBrush"), Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(22), Content = content } };
        _actionWindows[title] = dialog;
        dialog.Closed += (_, _) => { ((ScrollViewer)dialog.Content).Content = null; content.Margin = oldMargin; content.Visibility = oldVisibility; if (parent is not null) parent.Children.Insert(Math.Min(index, parent.Children.Count), content); else if (sourceTab is not null) sourceTab.Content = content; _actionWindows.Remove(title); UpdateReadiness(); };
        dialog.Show();
    }
    private async void AddressBook_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new NetworkAddressBookWindow(_networkDevices.Values.Select(d => d.Endpoint).ToArray(), WakeDeviceAsync) { Owner = this };
        dialog.ShowDialog(); RefreshDeviceBook();
        if (dialog.ConnectCode is { } code) await OpenSessionWindowAsync(code, _networkDevices.GetValueOrDefault(code).Endpoint, promptForCredentials: true);
    }
    private void Permissions_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new DevicePermissionsWindow(_settings.DefaultPermissions) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _settings.DefaultPermissions = dialog.DefaultPermissions; SettingsStore.Save(_settings);
        var p = _settings.DefaultPermissions;
        PermissionScreenCheckBox.IsChecked = p.ViewScreen; PermissionControlCheckBox.IsChecked = p.ControlInput; PermissionAudioCheckBox.IsChecked = p.Audio;
        PermissionClipboardCheckBox.IsChecked = p.Clipboard; PermissionFilesCheckBox.IsChecked = p.Files; PermissionChatCheckBox.IsChecked = p.Chat; PermissionRestartCheckBox.IsChecked = p.Restart;
        if (_host is not null) _host.DefaultPermissions = p;
        ToastWindow.Notify("Permisos guardados", "Se aplicarán a las nuevas conexiones. Reconecta las sesiones activas para usar el nuevo perfil.");
    }
}

internal static class VisualAncestorExtensions
{
    internal static DependencyObject GetVisualAncestor<T>(this DependencyObject element) where T : DependencyObject
    {
        for (var parent = LogicalTreeHelper.GetParent(element); parent is not null; parent = LogicalTreeHelper.GetParent(parent)) if (parent is T) return parent;
        throw new InvalidOperationException("No se encontró el contenedor del control.");
    }
}
