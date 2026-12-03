using System.Windows;
namespace ReaRemote;
public partial class MainWindow
{
    private void InitializePrivacyExperience()
    {
        if (ViewerSendFileButton.Parent is System.Windows.Controls.Panel toolbar)
        {
            var button = new System.Windows.Controls.Button { Content = "Bloquear Windows", Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource("SecondaryButton") };
            button.Click += async (_, _) =>
            {
                try { var result = await _viewer.SendDesktopCommandAsync(DesktopAction.Lock); ToastWindow.Notify("Bloqueo remoto", result.Message, error: !result.Accepted); }
                catch (Exception error) { ToastWindow.Notify("No se pudo bloquear", error.Message, error: true); }
            };
            toolbar.Children.Add(button);
        }
    }
    private Task<SystemCommandResponse> HandleDesktopCommandAsync(string peer, DesktopCommandMessage command)
        => Dispatcher.InvokeAsync(() =>
        {
            if (command.Action != DesktopAction.Lock) return new SystemCommandResponse(command.CommandId, false, "La cortina y el bloqueo de entrada local no están disponibles en esta versión.");
            var success = WindowsDesktop.Lock();
            return new SystemCommandResponse(command.CommandId, success, success ? "Windows ha bloqueado el escritorio. Para controlar la pantalla de inicio de sesión se necesita el servicio de Windows." : "Windows no pudo bloquear el escritorio.");
        }).Task;
}
