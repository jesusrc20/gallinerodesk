using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace ReaRemote;
public partial class MainWindow
{
    private void AuthenticationLicenses_Click(object sender, RoutedEventArgs e)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("GallineroDesk.OPAQUE-LICENSE.txt")!;
        using var reader = new StreamReader(resource);
        new Window
        {
            Owner = this, Title = "Licencias de autenticación · GallineroDesk", Width = 720, Height = 550, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new System.Windows.Controls.TextBox { Text = reader.ReadToEnd(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(16) }
        }.Show();
    }
}
