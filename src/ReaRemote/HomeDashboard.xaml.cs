namespace ReaRemote;

public partial class HomeDashboard : System.Windows.Controls.UserControl
{
    internal event Action? FilterChanged;

    internal string Section => FavoritesFilter.IsChecked == true ? "Favorites"
        : RecentFilter.IsChecked == true ? "Recent"
        : NetworkFilter.IsChecked == true ? "Network" : "All";

    public HomeDashboard()
    {
        InitializeComponent();
        foreach (var filter in new[] { AllFilter, FavoritesFilter, RecentFilter, NetworkFilter })
            filter.Checked += (_, _) => FilterChanged?.Invoke();
    }
}
