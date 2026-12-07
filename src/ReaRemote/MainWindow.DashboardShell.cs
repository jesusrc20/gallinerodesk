using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ReaRemote;

public partial class MainWindow
{
    private bool _dashboardSidebarOpen = true;
    private TabItem? _dashboardBookTab;
    private TabItem? _dashboardSettingsTab;

    private void InitializeDashboardShell()
    {
        _dashboardBookTab = new TabItem { Header = "Libreta de equipos" };
        _dashboardSettingsTab = new TabItem { Header = "Configuración", Content = BuildDashboardSettings() };
        NavigationTabs.Items.Add(_dashboardBookTab);
        NavigationTabs.Items.Add(_dashboardSettingsTab);
        NavigationTabs.SelectionChanged += (_, e) => { if (e.Source == NavigationTabs) UpdateSidebarNavigation(); };
        void UpdateProfile() => ProfileButton.Content = string.Concat(_settings.DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(word => char.ToUpperInvariant(word[0])));
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
            .AddValueChanged(WindowIdentityTextBlock, (_, _) => UpdateProfile());
        UpdateProfile();
        SessionTabs.SelectedItem = OverviewTab;
        NavigationTabs.SelectedItem = HomeTab;
        SetDashboardSidebarVisibility(true);
        UpdateSidebarNavigation();
    }

    private void SetDashboardSidebarVisibility(bool visible)
    {
        ShellSidebarColumn.Width = new GridLength(visible ? 232 : 0);
        ShellSidebar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SidebarToggle_Click(object sender, RoutedEventArgs e)
    {
        _dashboardSidebarOpen = !_dashboardSidebarOpen;
        SetDashboardSidebarVisibility(_dashboardSidebarOpen);
    }

    private void SidebarEquipment_Click(object sender, RoutedEventArgs e)
    {
        SessionTabs.SelectedItem = OverviewTab;
        NavigationTabs.SelectedItem = HomeTab;
        UpdateSidebarNavigation();
    }

    private void SidebarSettings_Click(object sender, RoutedEventArgs e)
    {
        SessionTabs.SelectedItem = OverviewTab;
        NavigationTabs.SelectedItem = _dashboardSettingsTab;
        UpdateSidebarNavigation();
    }

    private void SidebarPreferences_Click(object sender, RoutedEventArgs e)
    {
        if (_actionWindows.TryGetValue("Apariencia", out var existing)) { existing.Activate(); return; }
        HeaderBrand.Children.Remove(ThemeSelector);
        ThemeSelector.Visibility = Visibility.Visible;
        ThemeSelector.MinWidth = 180;
        var stack = new StackPanel { Margin = new Thickness(24) };
        stack.Children.Add(DashboardHeading("Apariencia", 20));
        stack.Children.Add(new TextBlock
        {
            Text = "Tema de la aplicación", Margin = new Thickness(0, 12, 0, 6),
            Foreground = (System.Windows.Media.Brush)FindResource("DashboardInk")
        });
        stack.Children.Add(ThemeSelector);
        System.Windows.Automation.AutomationProperties.SetName(ThemeSelector, "Tema de la aplicación");
        var dialog = new Window
        {
            Owner = this, Title = "Preferencias · GallineroDesk", Width = 410, Height = 215,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (System.Windows.Media.Brush)FindResource("DashboardBackground"), Content = stack
        };
        _actionWindows["Apariencia"] = dialog;
        dialog.Closed += (_, _) =>
        {
            stack.Children.Remove(ThemeSelector);
            ThemeSelector.Visibility = Visibility.Collapsed;
            HeaderBrand.Children.Add(ThemeSelector);
            _actionWindows.Remove("Apariencia");
        };
        dialog.Show();
        ThemeSelector.Focus();
    }

    private void ProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ProfileButton };
        menu.Items.Add(new MenuItem { Header = $"{_settings.DisplayName} · {ConnectionRequestWindow.FormatCode(PersistentDeviceIdentity.Code)}", IsEnabled = false });
        menu.Items.Add(new Separator());
        var profile = new MenuItem { Header = "Editar perfil del equipo" };
        profile.Click += (_, _) => OpenActionPanel("Perfil del equipo", SectionOf(DisplayNameTextBox));
        menu.Items.Add(profile);
        var password = new MenuItem { Header = "Contraseña de conexión" };
        password.Click += (_, _) => OpenActionPanel("Contraseña de conexión", SectionOf(UnattendedPasswordBox));
        menu.Items.Add(password);
        menu.IsOpen = true;
    }

    private void SessionListToggle_Click(object sender, RoutedEventArgs e) => UpdateSidebarNavigation();

    private void UpdateSidebarNavigation()
    {
        if (_homeDashboard is null) return;
        foreach (var button in new[] { SidebarEquipmentButton, SidebarBookButton, SidebarSettingsButton })
            button.Background = System.Windows.Media.Brushes.Transparent;
        var selected = !OverviewTab.IsSelected || NavigationTabs.SelectedItem == HomeTab ? SidebarEquipmentButton
            : NavigationTabs.SelectedItem == _dashboardBookTab ? SidebarBookButton
            : NavigationTabs.SelectedItem == _dashboardSettingsTab ? SidebarSettingsButton : null;
        selected?.SetResourceReference(BackgroundProperty, "DashboardSurface");

        SidebarSessions.Children.Clear();
        var sessions = _sessionTabs.Where(pair => pair.Key._viewer.IsConnected).ToArray();
        SessionListToggle.Visibility = sessions.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        SessionListToggle.Content = SessionListToggle.IsChecked == true ? "⌄" : "›";
        SidebarSessions.Visibility = SessionListToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (session, tab) in sessions)
        {
            var name = session._viewer.HostName ?? ConnectionRequestWindow.FormatCode(session.ViewerCodeTextBox.Text);
            var item = new Button
            {
                Content = name, ToolTip = name, Style = (Style)FindResource("SidebarAction"),
                ContentTemplate = (DataTemplate)FindResource("DashboardSessionLabel")
            };
            if (tab.IsSelected) item.SetResourceReference(BackgroundProperty, "DashboardSurface");
            item.Click += (_, _) => SessionTabs.SelectedItem = tab;
            SidebarSessions.Children.Add(item);
        }
    }

    private StackPanel BuildDashboardSettings()
    {
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(DashboardHeading("Configuración", 25));
        var layout = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        layout.ColumnDefinitions.Add(new() { Width = new GridLength(205) });
        layout.ColumnDefinitions.Add(new());
        root.Children.Add(layout);
        var navigation = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        var page = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        layout.Children.Add(navigation);
        layout.Children.Add(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetColumn(layout.Children[1], 1);
        var groups = new (string Group, string Name, (string Label, Action Open)[] Options)[]
        {
            ("Aplicación", "Apariencia", [("Preferencias", () => SidebarPreferences_Click(this, new RoutedEventArgs()))]),
            ("", "Inicio y actualizaciones", [("Inicio con Windows", () => OpenActionPanel("Inicio con Windows", SectionOf(StartWithWindowsCheckBox))), ("Actualizaciones", () => OpenActionPanel("Actualizaciones", SectionOf(AutomaticUpdatesCheckBox)))]),
            ("Acceso y red", "Permisos", [("Permisos de este equipo", () => Permissions_Click(this, new RoutedEventArgs())), ("Contraseña de conexión", () => OpenActionPanel("Contraseña de conexión", SectionOf(UnattendedPasswordBox)))]),
            ("", "Red local", [("Estado y diagnóstico de red", ShowNetworkDiagnostics), ("Buscar equipos en la red", async () => { SidebarEquipment_Click(this, new RoutedEventArgs()); if (_homeDashboard is { } dashboard) dashboard.NetworkFilter.IsChecked = true; await RefreshDevicePresenceAsync(); })]),
            ("Sesiones", "Conexiones e historial", [("Conexiones y participantes", () => OpenActionPanel("Conexiones y participantes", ConnectionManagementPanel)), ("Historial de conexiones", () => OpenActionPanel("Historial de conexiones", SectionOf(ConnectionHistoryListBox))), ("Chat", () => ToggleFloatingChat_Click(this, new RoutedEventArgs()))]),
            ("", "Invitación temporal", [("Invitación temporal", () => OpenActionPanel("Invitación temporal", SectionOf(InvitationMinutesTextBox)))]),
            ("Equipo", "Detalles del equipo", [("Perfil del equipo", () => OpenActionPanel("Perfil del equipo", SectionOf(DisplayNameTextBox))), ("Detalles de este equipo", () => OpenActionPanel("Detalles de este equipo", (FrameworkElement)HostFingerprintTextBox.Parent.GetVisualAncestor<Grid>()))]),
            ("", "Licencias y salida", [("Licencias", () => AuthenticationLicenses_Click(this, new RoutedEventArgs())), ("Salir de GallineroDesk", ExitApplication)])
        };
        var categories = new List<Button>();
        foreach (var (group, name, options) in groups)
        {
            if (group.Length > 0)
            {
                var label = DashboardHeading(group, 12);
                label.Margin = new Thickness(9, 10, 0, 4);
                label.SetResourceReference(TextBlock.ForegroundProperty, "DashboardMuted");
                navigation.Children.Add(label);
            }
            var category = new Button { Content = name, Style = (Style)FindResource("SidebarAction") };
            categories.Add(category);
            navigation.Children.Add(category);
            category.Click += (_, _) =>
            {
                foreach (var button in categories) button.Background = System.Windows.Media.Brushes.Transparent;
                category.SetResourceReference(BackgroundProperty, "DashboardSurface");
                page.Children.Clear();
                page.Children.Add(DashboardHeading(name, 21));
                foreach (var (label, open) in options)
                {
                    var action = new Button { Content = label, Style = (Style)FindResource("SidebarAction"), Margin = new Thickness(0, 8, 0, 0) };
                    action.SetResourceReference(BackgroundProperty, "DashboardSurface");
                    action.Click += (_, _) => open();
                    page.Children.Add(action);
                }
            };
        }
        categories[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return root;
    }

    private static TextBlock DashboardHeading(string text, double size)
    {
        var heading = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "DashboardInk");
        return heading;
    }
}
