using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReaRemote;

internal static class RemotoAppearance
{
    internal static bool IsDark(string appearance) => appearance == "Dark" ||
        (appearance == "System" && Equals(Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1), 0));

    internal static string BackgroundColor(bool dark) => dark ? "#1C1C1E" : "#FFFFFF";
}

internal sealed class StartupWindow : Window
{
    internal StartupWindow(string appearance)
    {
        Title = "Remoto";
        Width = 360;
        Height = 250;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
            RemotoAppearance.BackgroundColor(RemotoAppearance.IsDark(appearance))));
        Content = new System.Windows.Controls.Image
        {
            Source = new BitmapImage(new Uri("pack://application:,,,/Assets/RemotoLogo.png")),
            Width = 112,
            Height = 112,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }
}
