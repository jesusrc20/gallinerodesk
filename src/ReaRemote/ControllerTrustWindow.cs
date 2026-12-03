using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;
using ListBox = System.Windows.Controls.ListBox;

namespace ReaRemote;
internal sealed class ControllerTrustWindow : Window
{
    public ControllerTrustWindow(string name, Func<Task> enforce)
    {
        Title = "Equipos autorizados · GallineroDesk"; Width = 650; Height = 630; MinWidth = 550; MinHeight = 530;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var config = ControllerTrustStore.Load(); var controllers = config.Controllers.ToList();
        var panel = new StackPanel { Margin = new Thickness(24) }; Content = new ScrollViewer { Content = panel };
        panel.Children.Add(new TextBlock { Text = "Equipos autorizados", FontSize = 24, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "El emparejamiento identifica al controlador. La contraseña o tu aceptación siguen autorizando cada sesión.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 16) });
        var required = new CheckBox { Content = "Aceptar conexiones solo de los equipos de esta lista", IsChecked = config.Required, Margin = new Thickness(0, 0, 0, 14) }; panel.Children.Add(required);
        var list = new ListBox { Height = 150, DisplayMemberPath = "Name", ItemsSource = controllers }; panel.Children.Add(list);
        var remove = new Button { Content = "Quitar equipo seleccionado", Margin = new Thickness(0, 10, 0, 16) }; panel.Children.Add(remove);
        remove.Click += (_, _) => { if (list.SelectedItem is ControllerPairing pair) { controllers.Remove(pair); list.Items.Refresh(); } };
        panel.Children.Add(new TextBlock { Text = "Añadir un equipo", FontWeight = FontWeights.SemiBold });
        var input = new TextBox { AcceptsReturn = true, Height = 70, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8), ToolTip = "Pega aquí GDPAIR1:… copiado desde el otro equipo" }; panel.Children.Add(input);
        var add = new Button { Content = "Añadir identidad pegada" }; panel.Children.Add(add);
        add.Click += (_, _) =>
        {
            try { var pair = ControllerIdentity.ReadPairing(input.Text); controllers.RemoveAll(c => c.Fingerprint == pair.Fingerprint); controllers.Add(pair); list.Items.Refresh(); input.Clear(); }
            catch (Exception error) { ToastWindow.Notify("No se pudo añadir el equipo", error.Message, error: true); }
        };
        var copy = new Button { Content = "Copiar identidad de esta PC para autorizarla en otra", Margin = new Thickness(0, 16, 0, 8) }; panel.Children.Add(copy);
        copy.Click += (_, _) => { System.Windows.Clipboard.SetText(ControllerIdentity.PairingInfo(name)); ToastWindow.Notify("Identidad copiada", "Pégala en Equipos autorizados de la PC que recibirá tus conexiones."); };
        var save = new Button { Content = "Guardar cambios", Margin = new Thickness(0, 16, 0, 0) }; panel.Children.Add(save);
        save.Click += async (_, _) =>
        {
            try
            {
                if (required.IsChecked == true && controllers.Count == 0) throw new InvalidOperationException("Añade al menos un equipo antes de restringir las conexiones.");
                ControllerTrustStore.Save(new(required.IsChecked == true, controllers.ToArray())); await enforce(); Close();
                ToastWindow.Notify("Equipos autorizados guardados", "Las conexiones que ya no estén permitidas se han cerrado.");
            }
            catch (Exception error) { ToastWindow.Notify("No se pudo guardar", error.Message, error: true); }
        };
    }
}
