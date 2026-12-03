using System.Windows;
using System.Windows.Controls;
namespace ReaRemote;
public partial class IdentityRecoveryWindow : Window
{
    private readonly HostIdentityChangedException _conflict;
    private readonly HostTrustStore _trust;
    internal IdentityRecoveryWindow(HostIdentityChangedException conflict, HostTrustStore trust)
    {
        InitializeComponent(); _conflict = conflict; _trust = trust;
        DeviceText.Text = "Código " + ConnectionRequestWindow.FormatCode(conflict.Code);
        PreviousText.Text = conflict.PreviousFingerprint; CurrentText.Text = conflict.CurrentFingerprint;
    }
    private void ProofChanged(object sender, TextChangedEventArgs e)
    {
        if (_conflict is null || ConfirmButton is null) return;
        var matches = HostIdentityProof.Matches(ProofText.Text, _conflict.Code, _conflict.CurrentFingerprint);
        ConfirmButton.IsEnabled = matches;
        StatusText.Text = matches ? "La identificación coincide con el código y el certificado de esta conexión." : "Pega la identificación de la PC de destino. Si no coincide, revisa que sea el equipo correcto.";
    }
    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!HostIdentityProof.Matches(ProofText.Text, _conflict.Code, _conflict.CurrentFingerprint)) return;
        try
        {
            _trust.ReplaceVerified(_conflict.Code, _conflict.PreviousFingerprint, _conflict.CurrentFingerprint);
            DialogResult = true;
        }
        catch (Exception error) { StatusText.Text = error.Message; ConfirmButton.IsEnabled = false; }
    }
}
