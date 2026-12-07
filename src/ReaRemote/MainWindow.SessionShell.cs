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
        if (HomeTab.Content is ScrollViewer { Content: StackPanel }) InitializeHomeDashboard();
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
        var wrapper = new Grid(); wrapper.SetResourceReference(Panel.BackgroundProperty, "DashboardBackground"); wrapper.RowDefinitions.Add(new()); wrapper.RowDefinitions.Add(new() { Height = GridLength.Auto });
        wrapper.Children.Add(content);
        var statusParent = (DockPanel)child.StatusTextBlock.Parent; statusParent.Children.Remove(child.StatusTextBlock);
        var footer = new Border { Padding = new Thickness(14, 8, 14, 8), Child = child.StatusTextBlock };
        footer.SetResourceReference(Border.BackgroundProperty, "DashboardSurface");
        child.StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "DashboardMuted");
        Grid.SetRow(footer, 1); wrapper.Children.Add(footer); Grid.SetRowSpan(child.FullscreenOverlay, 2); wrapper.Children.Add(child.FullscreenOverlay);
        var tab = new TabItem { Content = wrapper, ToolTip = code, Tag = "Pending" };
        _sessionTabs[child] = tab;
        SessionTabs.Items.Insert(SessionTabs.Items.IndexOf(OverviewTab), tab);
        SessionTabs.SelectedItem = tab;
        CompactSessionToolbar(child);
        child._viewer.ConnectionStateChanged += (connected, _) => Dispatcher.BeginInvoke(() => { if (connected) { tab.Tag = null; SessionListToggle.IsChecked = true; } UpdateSidebarNavigation(); if (viewerArea is not null) viewerArea.Visibility = connected ? Visibility.Visible : Visibility.Collapsed; child.ConnectionSetupPanel.Visibility = connected ? Visibility.Collapsed : Visibility.Visible; });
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
        var cancel = new Button { Content = "Cancelar conexión", HorizontalAlignment = HorizontalAlignment.Left, Style = (Style)FindResource("SubtleButton"), Margin = new Thickness(0, 8, 0, 0) };
        cancel.Click += async (_, _) => await CloseSessionTabAsync(child);
        form.Children.Add(cancel);
        child.ConnectionSetupPanel.Children.Add(new Border { Padding = new Thickness(26), Background = System.Windows.Media.Brushes.White, BorderBrush = (Brush)FindResource("CardBorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = form });
    }
    private void CompactSessionToolbar(MainWindow child)
    {
        if (child.ViewerSendFileButton.Parent is not Panel toolbar) return;
        var extra = new List<Button> { child.RecordButton, child.RestartRemoteButton };
        void Icon(Button button, string glyph, string label)
        {
            button.Content = new TextBlock { Text = glyph, FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), FontSize = 16 };
            button.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.MinWidth = 0;
            button.Width = 36;
            button.Padding = new Thickness(5);
            button.Style = (Style)FindResource("HeaderButton");
        }
        var display = new Button { Margin = new Thickness(8, 0, 0, 0) };
        var more = new Button { Margin = new Thickness(8, 0, 0, 0) };
        foreach (var button in toolbar.Children.OfType<Button>().ToArray())
        {
            switch (button.Content?.ToString())
            {
                case "Bloquear Windows": extra.Add(button); break;
                case "Calidad de vídeo":
                case "Pantalla y rendimiento":
                    button.Content = "Configuración avanzada de pantalla";
                    extra.Add(button);
                    break;
                case "Explorar archivos": Icon(button, "\uE8A5", "Archivos"); break;
                case "Transferencias": Icon(button, "\uE8AB", "Transferencias"); break;
            }
        }
        Icon(child.FullscreenButton, "\uE740", "Pantalla completa (F11)");
        Icon(child.ViewerSendFileButton, "\uE898", "Enviar archivo");
        Icon(child.ViewerSendFolderButton, "\uE8B7", "Enviar carpeta");
        Icon(display, "\uE7F4", "Pantalla y rendimiento");
        Icon(more, "\uE712", "Más opciones");
        display.Click += (_, _) => child.SessionDisplayOptions.Visibility =
            child.SessionDisplayOptions.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in extra) button.Visibility = Visibility.Collapsed;
        toolbar.Children.Insert(Math.Min(4, toolbar.Children.Count), display);
        toolbar.Children.Add(more);
        toolbar.Children.Remove(child.DisconnectButton);
        child.DisconnectButton.Margin = new Thickness(8, 0, 0, 0);
        toolbar.Children.Add(child.DisconnectButton);
        if (toolbar.Parent is StackPanel header)
        {
            var index = header.Children.IndexOf(toolbar);
            header.Children.Remove(toolbar);
            var row = new DockPanel();
            DockPanel.SetDock(toolbar, Dock.Right);
            row.Children.Add(toolbar);
            var peer = new TextBlock
            {
                Text = "●  Conectado  ·  " + ConnectionRequestWindow.FormatCode(child.ViewerCodeTextBox.Text),
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0)
            };
            peer.SetResourceReference(TextBlock.ForegroundProperty, "DashboardInk");
            row.Children.Add(peer);
            header.Children.Insert(index, row);
        }
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = more };
            foreach (var button in extra) { var item = new MenuItem { Header = button.Content, IsEnabled = button.IsEnabled }; item.Click += (_, _) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); menu.Items.Add(item); }
            var chat = new MenuItem { Header = "Chat" };
            chat.Click += (_, _) => child.ToggleFloatingChat();
            menu.Items.Add(chat);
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
        UpdateSidebarNavigation();
    }
    private async void SessionTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != SessionTabs || _settings is null) return;
        UpdateSidebarNavigation();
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
    private void AddressBook_Click(object sender, RoutedEventArgs e)
    {
        if (_dashboardBookTab is { } tab)
        {
            tab.Content = new NetworkAddressBookView(_networkDevices.Values.Select(d => d.Endpoint).ToArray(),
                WakeDeviceAsync, async code => await OpenSessionWindowAsync(code, _networkDevices.GetValueOrDefault(code).Endpoint, promptForCredentials: true),
                code => new DevicePermissionsView(_settings.DefaultPermissions, ApplyPermissions, code), RefreshDeviceBook);
            SessionTabs.SelectedItem = OverviewTab;
            NavigationTabs.SelectedItem = tab;
            return;
        }
    }
    private void Permissions_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new DevicePermissionsWindow(_settings.DefaultPermissions) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        ApplyPermissions(dialog.DefaultPermissions);
    }

    private void ApplyPermissions(SessionPermissions p)
    {
        _settings.DefaultPermissions = p;
        SettingsStore.Save(_settings);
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
