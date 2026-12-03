using System.Collections;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
namespace ReaRemote;
public partial class ConnectionRequestWindow : Window
{
    private readonly TaskCompletionSource<ConnectionConsentDecision> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConnectionRequest _request;
    private readonly SessionPermissions _ceiling;
    private readonly List<System.Windows.Controls.CheckBox> _permissions = [];
    private readonly Func<Task> _disconnect;
    private readonly Func<string, Task> _sendChat, _sendPath;
    private readonly Action _openMain;
    private bool _active, _accepted, _updating;
    internal Task<ConnectionConsentDecision> Answer => _answer.Task;
    internal ConnectionRequestWindow(ConnectionRequest request, ObservableCollection<ChatMessage> chat, ObservableCollection<TransferProgress> transfers, bool automaticFiles, Func<Task> disconnect, Func<string, Task> sendChat, Func<string, Task> sendPath, Action openMain)
    {
        InitializeComponent(); _request = request; _ceiling = request.RequestedPermissions ?? new(); _disconnect = disconnect; _sendChat = sendChat; _sendPath = sendPath; _openMain = openMain;
        PeerNameText.Text = request.ClientName; PeerCodeText.Text = request.Code is null ? "Equipo de tu red local" : FormatCode(request.Code);
        IdentityText.Text = $"Origen: {request.RemoteEndpoint}\nIdentidad TLS: {(request.Fingerprint is { Length: >= 16 } fingerprint ? fingerprint[..16] + "…" : "verificada en esta conexión")}";
        FilesHintText.Text = automaticFiles ? "Con permiso de archivos, los envíos se guardan sin pedir aceptación adicional." : "Se pedirá confirmación al recibir archivos.";
        var labels = new[] { "Ver pantalla", "Controlar teclado y ratón", "Escuchar audio", "Compartir portapapeles", "Archivos y carpetas", "Chat", "Reiniciar equipo" };
        var allowed = Values(_ceiling);
        for (var i = 0; i < labels.Length; i++) { var box = new System.Windows.Controls.CheckBox { Content = labels[i], IsChecked = allowed[i], IsEnabled = allowed[i], Margin = new Thickness(0, 0, 0, 9) }; _permissions.Add(box); PermissionsPanel.Children.Add(box); box.Click += (_, _) => { if (!_updating) ProfileComboBox.SelectedIndex = 3; }; }
        ProfileComboBox.ItemsSource = new[] { "Control remoto", "Solo visualizar", "Solo archivos y chat", "Personalizado" }; ProfileComboBox.SelectedIndex = 0;
        ChatList.ItemsSource = chat;
        var view = new ListCollectionView((IList)transfers) { Filter = item => item is TransferProgress transfer && transfer.PeerId == request.PeerId }; TransfersGrid.ItemsSource = view;
        ActivityList.Items.Add($"{DateTime.Now:HH:mm} · Solicitud recibida"); ActivityList.Items.Add("Conexión TLS verificada. Esperando tu decisión.");
        Closed += (_, _) => _answer.TrySetResult(new(false, new(false, false, false, false, false, false, false)));
    }
    internal static string FormatCode(string code) => code.Length == 9 ? $"{code[..3]} {code[3..6]} {code[6..]}" : code;
    private static bool[] Values(SessionPermissions p) => [p.ViewScreen, p.ControlInput, p.Audio, p.Clipboard, p.Files, p.Chat, p.Restart];
    private SessionPermissions Selected => new(_permissions[0].IsChecked == true, _permissions[1].IsChecked == true, _permissions[2].IsChecked == true, _permissions[3].IsChecked == true, _permissions[4].IsChecked == true, _permissions[5].IsChecked == true, _permissions[6].IsChecked == true);
    private void ProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_permissions.Count != 7 || _active || _accepted || ProfileComboBox.SelectedIndex == 3) return;
        var chosen = ProfileComboBox.SelectedIndex switch { 1 => new SessionPermissions(true, false, true, false, false, true), 2 => new(false, false, false, false, true, true), _ => _ceiling };
        var values = Values(chosen.Intersect(_ceiling)); _updating = true; for (var i = 0; i < 7; i++) _permissions[i].IsChecked = values[i]; _updating = false;
    }
    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (_accepted) { _openMain(); return; }
        _accepted = true; _answer.TrySetResult(new(true, Selected.Intersect(_ceiling))); ProfileComboBox.IsEnabled = false; foreach (var box in _permissions) box.IsEnabled = false;
        AcceptButton.Content = "Abrir programa"; RejectButton.Content = "Desconectar"; ConnectionStateText.Text = "Autorizada · iniciando sesión…"; ActivityList.Items.Add($"{DateTime.Now:HH:mm} · Aceptaste la conexión");
    }
    private async void Reject_Click(object sender, RoutedEventArgs e)
    { if (_accepted) { try { await _disconnect(); } catch (Exception error) { ActivityList.Items.Add(error.Message); } } Close(); }
    internal void SetActive(Participant participant)
    {
        _active = true; _accepted = true; _answer.TrySetResult(new(true, participant.Permissions ?? _ceiling));
        ConnectionStateText.Text = "Conectado a tu equipo"; AcceptButton.Content = "Abrir programa"; RejectButton.Content = "Desconectar"; ProfileComboBox.IsEnabled = false;
        var permissions = participant.Permissions ?? _ceiling; var values = Values(permissions); for (var i = 0; i < 7; i++) { _permissions[i].IsChecked = values[i]; _permissions[i].IsEnabled = false; }
        ProfileComboBox.SelectedIndex = permissions.ControlInput ? 0 : permissions.ViewScreen ? 1 : permissions.Files ? 2 : 3;
        ChatInput.IsEnabled = SendChatButton.IsEnabled = permissions.Chat; SendFileButton.IsEnabled = SendFolderButton.IsEnabled = permissions.Files;
        ChatHintText.Text = permissions.Chat ? "Los participantes autorizados de esta sesión verán tus mensajes." : "Esta sesión no tiene permiso de chat.";
        TransferHintText.Text = permissions.Files ? "Los envíos se dirigen a este participante. Puedes ver el progreso aquí." : "Esta sesión no tiene permiso de archivos.";
        ConnectionTabs.SelectedIndex = permissions.Chat ? 1 : permissions.Files ? 2 : 0;
        ActivityList.Items.Add($"{DateTime.Now:HH:mm} · Sesión activa · {permissions.ToDisplayText()}");
    }
    internal void SetEnded()
    { _active = false; ConnectionStateText.Text = "Conexión finalizada"; RejectButton.Content = "Cerrar"; ChatInput.IsEnabled = SendChatButton.IsEnabled = SendFileButton.IsEnabled = SendFolderButton.IsEnabled = false; ActivityList.Items.Add($"{DateTime.Now:HH:mm} · Conexión finalizada"); }
    private async void SendChat_Click(object sender, RoutedEventArgs e) => await SendMessageAsync();
    private async void ChatInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; await SendMessageAsync(); } }
    private async Task SendMessageAsync() { if (!_active || string.IsNullOrWhiteSpace(ChatInput.Text)) return; try { await _sendChat(ChatInput.Text.Trim()); ChatInput.Clear(); } catch (Exception error) { ChatHintText.Text = error.Message; } }
    private async void SendFile_Click(object sender, RoutedEventArgs e) { var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Enviar a " + _request.ClientName }; if (picker.ShowDialog(this) == true) foreach (var path in picker.FileNames) await SendPathAsync(path); }
    private async void SendFolder_Click(object sender, RoutedEventArgs e) { var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Enviar carpeta a " + _request.ClientName }; if (picker.ShowDialog(this) == true) await SendPathAsync(picker.FolderName); }
    private async Task SendPathAsync(string path) { try { await _sendPath(path); } catch (Exception error) { TransferHintText.Text = error.Message; } }
}
