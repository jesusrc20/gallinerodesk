using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;

namespace ReaRemote;

internal sealed class NetworkConnectionWindow : Window
{
    private readonly PasswordBox _password = new() { Margin = new Thickness(0, 6, 0, 16), MinHeight = 36 };
    private readonly CheckBox _remember = new() { Content = "Recordar contraseña en esta PC", Margin = new Thickness(0, 0, 0, 18) };
    public string Password => _password.Password;
    public bool Remember => _remember.IsChecked == true;
    public NetworkConnectionWindow(string name, string code, bool passwordEnabled, bool allowRequest = true)
    {
        Title = "Conectar · GallineroDesk"; Width = 440; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("CardBrush");
        var panel = new StackPanel { Margin = new Thickness(24) }; Content = panel;
        panel.Children.Add(new TextBlock { Text = "Conectar a " + (string.IsNullOrWhiteSpace(name) ? ConnectionRequestWindow.FormatCode(code) : name), FontSize = 21, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = passwordEnabled ? "Escribe la contraseña de conexión de este equipo." : "Usa su contraseña o envía una solicitud para que el usuario autorice el acceso.", Margin = new Thickness(0, 10, 0, 14), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "Contraseña de conexión" }); panel.Children.Add(_password); panel.Children.Add(_remember);
        var connect = new Button { Content = "Conectar con contraseña", IsDefault = true, Margin = new Thickness(0, 0, 0, 8) };
        connect.Click += (_, _) => { if (!string.IsNullOrEmpty(Password)) DialogResult = true; else _password.Focus(); }; panel.Children.Add(connect);
        var request = new Button { Content = "Solicitar autorización al usuario", Style = (Style)System.Windows.Application.Current.FindResource("SecondaryButton") };
        request.Click += (_, _) => { _password.Clear(); DialogResult = true; }; if (allowRequest) panel.Children.Add(request);
        Loaded += (_, _) => _password.Focus();
    }
}
