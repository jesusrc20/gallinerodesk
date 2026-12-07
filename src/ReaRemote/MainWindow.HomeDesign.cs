using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;

namespace ReaRemote;

public partial class MainWindow
{
    private HomeDashboard? _homeDashboard;

    private void InitializeHomeDashboard()
    {
        var quick = (Border)QuickConnectCodeTextBox.Parent.GetVisualAncestor<Border>();
        var form = (StackPanel)quick.Child;
        var fields = (Grid)QuickConnectCodeTextBox.Parent;
        var passwords = (Grid)QuickConnectionPasswordBox.Parent.GetVisualAncestor<Grid>();
        var status = QuickConnectionStatusTextBlock;
        form.Children.Remove(fields);
        form.Children.Remove(passwords);
        form.Children.Remove(status);

        var headerStyle = (Style)FindResource("HeaderButton");
        var dashboard = new HomeDashboard();
        _homeDashboard = dashboard;
        MainStatusBorder.Visibility = Visibility.Collapsed;
        NavigationTabs.Template = (ControlTemplate)FindResource("DashboardContentTemplate");

        fields.Margin = new Thickness(0);
        fields.ColumnDefinitions[1].Width = GridLength.Auto;
        var passwordToggle = new Button
        {
            Content = "🔑", Style = headerStyle, Width = 34,
            ToolTip = "Mostrar u ocultar la contraseña opcional",
            Margin = new Thickness(3, 0, 3, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(passwordToggle, "Contraseña de conexión opcional");
        Grid.SetColumn(passwordToggle, 1);
        fields.Children.Add(passwordToggle);
        passwords.Visibility = Visibility.Collapsed;
        passwordToggle.Click += (_, _) =>
        {
            var show = passwords.Visibility != Visibility.Visible;
            passwords.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) QuickConnectionPasswordBox.Focus();
        };
        QuickConnectCodeTextBox.FontSize = 14;
        QuickConnectCodeTextBox.FontFamily = FontFamily;
        QuickConnectCodeTextBox.Padding = new Thickness(10, 5, 10, 5);
        QuickConnectCodeTextBox.SetResourceReference(BackgroundProperty, "DashboardBackground");
        QuickConnectCodeTextBox.SetResourceReference(ForegroundProperty, "DashboardInk");
        QuickConnectCodeTextBox.SetResourceReference(BorderBrushProperty, "DashboardBorder");
        QuickConnectCodeTextBox.ToolTip = "Introduce el código del otro equipo";
        System.Windows.Automation.AutomationProperties.SetName(QuickConnectCodeTextBox, "Código del otro equipo");
        var placeholder = new TextBlock
        {
            Text = "Introduce el código del otro equipo", IsHitTestVisible = false,
            Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "DashboardMuted");
        fields.Children.Add(placeholder);
        QuickConnectCodeTextBox.TextChanged += (_, _) => placeholder.Visibility =
            string.IsNullOrEmpty(QuickConnectCodeTextBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        QuickConnectButton.Style = headerStyle;
        QuickConnectButton.MinWidth = 0;
        QuickConnectButton.Width = 38;
        QuickConnectButton.Content = "→";
        QuickConnectButton.ToolTip = "Conectar";
        System.Windows.Automation.AutomationProperties.SetName(QuickConnectButton, "Conectar");
        QuickConnectButton.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 117, 222));

        status.Text = "";
        status.Margin = new Thickness(0, 5, 0, 0);
        status.TextWrapping = TextWrapping.Wrap;
        status.Visibility = Visibility.Collapsed;
        status.SetResourceReference(TextBlock.ForegroundProperty, "DashboardInk");

        var connection = new StackPanel();
        connection.Children.Add(fields);
        connection.Children.Add(passwords);
        connection.Children.Add(status);
        dashboard.ConnectionSlot.Content = connection;

        dashboard.CopyCodeButton.Style = headerStyle;
        dashboard.CopyCodeButton.SetResourceReference(ForegroundProperty, "DashboardAccent");
        dashboard.CopyCodeButton.Content = ConnectionRequestWindow.FormatCode(PersistentDeviceIdentity.Code);
        dashboard.CopyCodeButton.Click += (_, _) =>
        {
            try
            {
                System.Windows.Clipboard.SetText(PersistentDeviceIdentity.Code);
                ToastWindow.Notify("Código copiado", "Compártelo con quien te ayudará.");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                ToastWindow.Notify("Portapapeles ocupado", "Vuelve a intentarlo.", error: true);
            }
        };
        dashboard.ActionsButton.Style = headerStyle;
        dashboard.ActionsButton.Click += Actions_Click;
        dashboard.NetworkStatusButton.Style = headerStyle;
        dashboard.NetworkStatusButton.ToolTip = "Comprobando disponibilidad de red";
        System.Windows.Automation.AutomationProperties.SetName(dashboard.NetworkStatusButton, "Estado de red");
        dashboard.NetworkStatusButton.Click += NetworkStatus_Click;
        foreach (var cards in new[] { _homeNetworkCards, _homeConnectionCards, _homeFavoriteCards })
            if (cards.Parent is Panel parent) parent.Children.Remove(cards);
        var devices = new StackPanel();
        devices.Children.Add(_homeConnectionCards);
        devices.Children.Add(_homeNetworkCards);
        devices.Children.Add(_homeFavoriteCards);
        dashboard.DevicesSlot.Content = devices;
        dashboard.FilterChanged += RefreshSavedCards;
        HomeTab.Content = dashboard;
        InitializeTheme();
        RefreshSavedCards();
    }

    private void InitializeTheme()
    {
        var items = ThemeSelector.Items.OfType<ComboBoxItem>();
        ThemeSelector.SelectedItem = items.FirstOrDefault(item => Equals(item.Tag, _settings.Appearance)) ?? items.First();
        ApplyTheme();
        Microsoft.Win32.UserPreferenceChangedEventHandler preferenceChanged = (_, _) =>
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(() => { if (_settings.Appearance == "System") ApplyTheme(); });
        };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += preferenceChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= preferenceChanged;
    }

    private void ThemeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settings is null || ThemeSelector.SelectedItem is not ComboBoxItem { Tag: string appearance }) return;
        if (_settings.Appearance != appearance)
        {
            _settings.Appearance = appearance;
            SettingsStore.Save(_settings);
        }
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        var dark = _settings.Appearance == "Dark" ||
            (_settings.Appearance == "System" && Equals(Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1), 0));
        SetBrush("DashboardBackground", dark ? "#000000" : "#FFFFFF");
        SetBrush("DashboardSurface", dark ? "#15121A" : "#F8F6FB");
        SetBrush("DashboardInk", dark ? "#F6F2FB" : "#21172C");
        SetBrush("DashboardMuted", dark ? "#C4BACF" : "#5A5067");
        SetBrush("DashboardBorder", dark ? "#3A3044" : "#DDD5E6");
        SetBrush("DashboardAccent", dark ? "#C793FA" : "#6E28AD");
    }

    private void SetBrush(string key, string color)
    {
        var brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));
        brush.Freeze();
        Resources[key] = brush;
    }
}
