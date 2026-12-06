using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RadioButton = System.Windows.Controls.RadioButton;
namespace ReaRemote;
public partial class HomeDashboard : System.Windows.Controls.UserControl
{
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(200) };
    internal event Action? FilterChanged;
    internal event Action? NewConnection;
    internal string Query => SearchBox.Text.Trim();
    internal string Section => FavoritesFilter.IsChecked == true ? "Favorites" : RecentFilter.IsChecked == true ? "Recent" : NetworkFilter.IsChecked == true ? "Network" : "All";
    public HomeDashboard()
    {
        InitializeComponent();
        foreach (var filter in new[] { AllFilter, FavoritesFilter, RecentFilter, NetworkFilter }) filter.Checked += (_, _) => FilterChanged?.Invoke();
        SearchBox.TextChanged += (_, _) => { _searchDelay.Stop(); _searchDelay.Start(); };
        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); FilterChanged?.Invoke(); };
        Unloaded += (_, _) => _searchDelay.Stop();
        FocusConnectionButton.Click += (_, _) => NewConnection?.Invoke();
    }
    internal void Attach(UIElement connection, UIElement identity, UIElement readiness, UIElement devices)
    { ConnectionSlot.Content = connection; IdentitySlot.Content = identity; ReadinessSlot.Content = readiness; DevicesSlot.Content = devices; }
}
