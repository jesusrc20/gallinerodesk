using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;

namespace ReaRemote;
public partial class MainWindow
{
    private HomeDashboard? _homeDashboard;
    private void InitializeHomeDashboard(StackPanel previousHome)
    {
        var quick = (Border)QuickConnectCodeTextBox.Parent.GetVisualAncestor<Border>();
        var identity = (Border)SessionCodeTextBox.Parent.GetVisualAncestor<Border>();
        if (quick.Parent is not Panel quickParent || identity.Parent is not Panel identityParent) return;
        quickParent.Children.Remove(quick); identityParent.Children.Remove(identity);
        if (ToggleAvailabilityButton.Parent is Panel toggleParent) toggleParent.Children.Remove(ToggleAvailabilityButton);
        AvailabilityTextBlock.Visibility = Visibility.Collapsed;
        quick.Padding = new Thickness(0); quick.Margin = new Thickness(0); quick.BorderThickness = new Thickness(0); quick.Background = System.Windows.Media.Brushes.Transparent;
        if (quick.Child is StackPanel form)
        {
            var heading = form.Children.OfType<TextBlock>().FirstOrDefault();
            if (heading is not null) { heading.Text = "Conectar por código"; heading.FontSize = 13; heading.Foreground = System.Windows.Media.Brushes.WhiteSmoke; }
            if (QuickConnectionPasswordBox.Parent is FrameworkElement passwordColumn && passwordColumn.Parent is Grid passwordRow)
            {
                form.Children.Remove(passwordRow);
                form.Children.Add(new Expander { Header = "Contraseña de conexión (opcional)", Content = passwordRow, Margin = new Thickness(0, 8, 0, 0) });
            }
        }
        QuickConnectCodeTextBox.FontSize = 20; QuickConnectCodeTextBox.Padding = new Thickness(12, 9, 12, 9);
        QuickConnectButton.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 185, 0));
        QuickConnectButton.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(32, 24, 0));
        QuickConnectButton.Content = "Conectar →";
        QuickConnectionStatusTextBlock.Visibility = Visibility.Collapsed;
        identity.Padding = new Thickness(0); identity.Margin = new Thickness(0); identity.BorderThickness = new Thickness(0); identity.Background = System.Windows.Media.Brushes.Transparent;
        SessionCodeTextBox.FontSize = 36; SessionCodeTextBox.Padding = new Thickness(0, 10, 0, 10); SessionCodeTextBox.BorderThickness = new Thickness(0); SessionCodeTextBox.Background = System.Windows.Media.Brushes.Transparent;
        SessionCodeTextBox.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 185, 0));
        if (identity.Child is StackPanel fields)
        {
            foreach (var element in fields.Children.OfType<FrameworkElement>().Where(e => !ReferenceEquals(e, SessionCodeTextBox))) element.Visibility = Visibility.Collapsed;
            var copy = new Button { Content = "Copiar mi código", HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Style = (Style)FindResource("SecondaryButton") };
            copy.Click += (_, _) => { try { System.Windows.Clipboard.SetText(PersistentDeviceIdentity.Code); StatusTextBlock.Text = "Código copiado. Compártelo solo con quien te ayudará."; } catch (Exception error) { StatusTextBlock.Text = error.Message; } };
            fields.Children.Add(copy);
        }
        foreach (var cards in new[] { _homeNetworkCards, _homeConnectionCards }) if (cards.Parent is Panel parent) parent.Children.Remove(cards);
        var devices = new StackPanel(); devices.Children.Add(_homeNetworkCards); devices.Children.Add(_homeConnectionCards);
        _homeDashboard = new HomeDashboard();
        _homeDashboard.Attach(quick, identity, BuildReadinessPanel(), devices);
        if (string.IsNullOrEmpty(_readinessTitle.Text)) _readinessTitle.Text = "Comprobando disponibilidad de este equipo";
        _homeDashboard.ReadinessExpander.SetBinding(HeaderedContentControl.HeaderProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = _readinessTitle, StringFormat = "Estado · {0}" });
        _homeDashboard.FilterChanged += RefreshSavedCards;
        _homeDashboard.NewConnection += () => QuickConnectCodeTextBox.Focus();
        HomeTab.Content = _homeDashboard;
        RefreshSavedCards();
    }
}
