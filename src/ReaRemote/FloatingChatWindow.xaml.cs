using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;

namespace ReaRemote;
public partial class FloatingChatWindow : Window
{
    private readonly Func<string, Task> _send;
    private bool _sending;
    private bool _exit;
    internal FloatingChatWindow(ObservableCollection<ChatMessage> messages, Func<string, Task> send)
    {
        InitializeComponent(); _send = send; MessagesList.ItemsSource = messages;
        messages.CollectionChanged += (_, _) => { if (messages.Count > 0 && IsVisible) MessagesList.ScrollIntoView(messages[^1]); };
        Loaded += (_, _) => { var work = SystemParameters.WorkArea; Left = Math.Max(work.Left, work.Right - Width - 18); Top = Math.Max(work.Top, work.Bottom - Height - 18); };
    }
    public void SetParticipants(string names) => ParticipantsText.Text = string.IsNullOrWhiteSpace(names) ? "Sin participantes conectados" : names;
    private async void SendButton_Click(object sender, RoutedEventArgs e) => await SendAsync();
    private async void MessageInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    { if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { e.Handled = true; await SendAsync(); } }
    private async Task SendAsync()
    {
        if (_sending || string.IsNullOrWhiteSpace(MessageInput.Text)) return;
        var text = MessageInput.Text.Trim(); _sending = true; SendButton.IsEnabled = false;
        try { await _send(text); MessageInput.Clear(); StatusText.Text = string.Empty; }
        catch (Exception error) { StatusText.Text = error.Message; }
        finally { _sending = false; SendButton.IsEnabled = true; }
    }
    protected override void OnClosing(CancelEventArgs e) { if (!_exit) { e.Cancel = true; Hide(); } base.OnClosing(e); }
    public void Exit() { _exit = true; Close(); }
}
