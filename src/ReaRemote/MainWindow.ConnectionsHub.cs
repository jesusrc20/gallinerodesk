using System.Windows;
namespace ReaRemote;
public partial class MainWindow
{
    private readonly Dictionary<string, ConnectionRequestWindow> _requestWindows = new();
    private HashSet<string> _incomingParticipants = [];
    private void InitializeConnectionsHub()
    {
        RequireTotpCheckBox.IsChecked = false; RequireTotpCheckBox.Visibility = Visibility.Collapsed;
        if (QuickTotpTextBox.Parent is FrameworkElement quick) quick.Visibility = Visibility.Collapsed;
        if (ViewerTotpTextBox.Parent is FrameworkElement advanced) advanced.Visibility = Visibility.Collapsed;
        if (QuickConnectionPasswordBox.Parent is UIElement quickPassword) System.Windows.Controls.Grid.SetColumnSpan(quickPassword, 3);
        if (ViewerUnattendedPasswordBox.Parent is UIElement advancedPassword) System.Windows.Controls.Grid.SetColumnSpan(advancedPassword, 3);
        Closed += (_, _) => { foreach (var window in _requestWindows.Values.ToArray()) window.Close(); };
        FramePresented += image => SaveRecentThumbnail(image);
        if (!_sessionWindow && HomeTab.Content is System.Windows.Controls.ScrollViewer { Content: System.Windows.Controls.StackPanel home }) { home.Children.Insert(2, _homeNetworkCards); home.Children.Add(_homeConnectionCards); }
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) }; timer.Tick += async (_, _) => await RefreshDevicePresenceAsync();
        Loaded += async (_, _) => { timer.Start(); await RefreshDevicePresenceAsync(); }; Closed += (_, _) => timer.Stop();
    }
    private Task<ConnectionConsentDecision> ShowConnectionRequestAsync(ConnectionRequest request)
        => Dispatcher.InvokeAsync(async () =>
        {
            var window = CreateConnectionWindow(request);
            using var cancellation = request.CancellationToken.Register(() => Dispatcher.BeginInvoke(() => { if (!window.Answer.IsCompleted) window.Close(); }));
            window.Show();
            return await window.Answer;
        }).Task.Unwrap();
    private ConnectionRequestWindow CreateConnectionWindow(ConnectionRequest request)
    {
        if (_requestWindows.TryGetValue(request.PeerId, out var existing)) return existing;
        var window = new ConnectionRequestWindow(request, _conversation, _transferProgress, _settings.AutomaticFileReception,
            () => _host?.DisconnectAsync(request.PeerId) ?? Task.CompletedTask,
            text => _host?.SendChatAsync(text) ?? Task.FromException(new InvalidOperationException("La sesión terminó.")),
            path => _host?.SendToParticipantAsync(request.PeerId, path) ?? Task.FromException(new InvalidOperationException("La sesión terminó.")),
            RestoreMainWindow);
        _requestWindows[request.PeerId] = window;
        window.Closed += (_, _) => _requestWindows.Remove(request.PeerId);
        return window;
    }
    private void ObserveHostParticipants(ParticipantsMessage message)
    {
        var current = message.Participants.Select(p => p.Id).ToHashSet();
        foreach (var participant in message.Participants)
        {
            if (_incomingParticipants.Contains(participant.Id)) continue;
            if (LocalDiscovery.ValidCode(participant.Code) && participant.Code != PersistentDeviceIdentity.Code)
            {
                var entry = DeviceBookStore.Load().FirstOrDefault(d => d.Code == participant.Code) ?? new DeviceBookEntry { Code = participant.Code!, Alias = participant.Name };
                entry.LastConnectedAt = DateTimeOffset.UtcNow; entry.LastDirection = "Entrante"; DeviceBookStore.Upsert(entry); RefreshDeviceBook();
            }
            if (_requestWindows.TryGetValue(participant.Id, out var pending)) pending.SetActive(participant);
            else ToastWindow.Notify("Conexión entrante", participant.Name + " se ha conectado a tu equipo.", "Ver conexión", () =>
            {
                if (_host?.Participants.FirstOrDefault(p => p.Id == participant.Id) is not { } active) { ToastWindow.Notify("Conexión finalizada", "Este participante ya se desconectó."); return; }
                var window = CreateConnectionWindow(new("Red local", active.Name, active.Permissions, Code: active.Code, PeerId: active.Id)); window.SetActive(active); window.Show(); window.Activate();
            });
        }
        foreach (var id in _incomingParticipants.Where(id => !current.Contains(id)).ToArray()) if (_requestWindows.TryGetValue(id, out var window)) window.SetEnded();
        _incomingParticipants = current;
    }
}
