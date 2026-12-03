using System.Windows;
namespace ReaRemote;
public partial class MainWindow
{
    private HostIdentityChangedException? _identityConflict;
    private bool _verifyingHostIdentity;
    private void CopyHostIdentity_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var identity = SessionIdentity.Create();
            System.Windows.Clipboard.SetText(HostIdentityProof.Create(identity.Code, identity.Fingerprint));
            ToastWindow.Notify("Identificación copiada", "Incluye solo el código y la huella pública de esta PC. Úsala para verificarla si otra PC avisa de un cambio de identidad.");
        }
        catch (Exception error) { ToastWindow.Notify("No se pudo copiar la identificación", error.Message, error: true); }
    }
    private bool RecoverHostIdentity(HostIdentityChangedException conflict)
    {
        _verifyingHostIdentity = true;
        try
        {
            var window = new IdentityRecoveryWindow(conflict, _viewer.HostTrust) { Owner = _workspaceOwner ?? this };
            if (window.ShowDialog() != true) return false;
            ConnectionHistoryStore.Append(new(DateTimeOffset.UtcNow, "Seguridad", conflict.Code, "Verificación local", "Identidad actualizada tras verificación", ""));
            return true;
        }
        finally { _verifyingHostIdentity = false; }
    }
}
