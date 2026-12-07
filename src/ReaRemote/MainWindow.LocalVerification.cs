using System.IO;
using System.Windows;

namespace ReaRemote;

public partial class MainWindow
{
    private async Task VerifyLocalUiAsync(string outputDirectory)
    {
        var directory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(directory);
        var previousAvailability = _settings.AvailableOnOpen;
        var previousPort = HostPortTextBox.Text;
        var exitCode = 0;
        _localVerification = true;
        try
        {
            NavigationTabs.SelectedItem = HomeTab;
            UpdateLayout();
            RequireDemo(QuickConnectButton.IsVisible && QuickConnectCodeTextBox.IsVisible && _homeDashboard?.CopyCodeButton.IsVisible == true, "No se mostró la pantalla por código.");
            var pagePeer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(NavigationTabs);
            RequireDemo(pagePeer?.GetChildren()?.Count > 0, "Inicio no expone sus controles a las herramientas de accesibilidad.");
            RequireDemo(!StartInternetHostButton.IsVisible && RelayAccountTab.Visibility == Visibility.Collapsed, "La interfaz sigue ofreciendo Internet.");
            RequireDemo(!QuickTotpTextBox.IsVisible && !ViewerTotpTextBox.IsVisible && !RequireTotpCheckBox.IsVisible, "La interfaz sigue pidiendo 2FA.");
            await SetAvailabilityAsync(true, persist: false);
            RequireDemo(_host?.IsRunning == true && _localDiscovery is not null, "No se activó la disponibilidad local.");
            await ConnectByCodeAsync(PersistentDeviceIdentity.Code);
            RequireDemo(!_viewer.IsConnected && QuickConnectionStatusTextBlock.Text.Contains("Ese es tu código"), "Se permitió conectar al propio equipo.");
            await SetAvailabilityAsync(false, persist: false);
            RequireDemo(_host is null && _localDiscovery is null, "Pausar acceso no cerró los sockets.");
            await SetAvailabilityAsync(true, persist: false);
            RequireDemo(_host?.IsRunning == true, "No se pudo reanudar el acceso.");
            QuickConnectionStatusTextBlock.Text = "Solo necesitas el código de nueve dígitos. La otra persona acepta la solicitud.";
            UpdateLayout();
            SaveDemoView(Path.Combine(directory, "GallineroDesk-Local.png"));
            RequireDemo(MinimizeWindowButton.IsVisible && MaximizeWindowButton.IsVisible && CloseWindowButton.IsVisible, "No se mostraron los controles de ventana.");
            NavigationTabs.SelectedItem = WorkspaceTab; UpdateLayout();
            SaveDemoView(Path.Combine(directory, "GallineroDesk-Workspace.png"));
            NavigationTabs.SelectedItem = ProTab; UpdateLayout();
            SaveDemoView(Path.Combine(directory, "GallineroDesk-Settings.png"));
            NavigationTabs.SelectedItem = ConnectTab;
            UpdateLayout();
            RequireDemo(!ConnectInternetButton.IsVisible && !ViewerHostTextBox.IsVisible && !ViewerPortTextBox.IsVisible, "Conectar sigue pidiendo IP, puerto o Internet.");
            RequireDemo(UpdateService.PublicManifestUrl.Contains("gallinerodesk-updates"), "No se configuró el canal público.");
            await VerifyWindowsExperienceAsync(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "local-ui-result.txt"), "OK: pantalla por código, disponibilidad al abrir, rechazo del código propio, pausa y reanudación, IP/puerto/Internet ocultos y canal público sin inicio de sesión.\n");
        }
        catch (Exception exception)
        {
            exitCode = 1;
            await File.WriteAllTextAsync(Path.Combine(directory, "local-ui-result.txt"), exception.ToString());
        }
        finally
        {
            _settings.AvailableOnOpen = previousAvailability;
            HostPortTextBox.Text = previousPort;
            // Close while listening, to exercise normal shutdown without blocking the UI thread.
            await PrepareShutdownAsync();
            System.Windows.Application.Current.Shutdown(exitCode);
        }
    }
}
