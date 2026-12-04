using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace ReaRemote;

public partial class MainWindow
{
    private readonly ObservableCollection<ChatMessage> _conversation = [];
    private FloatingChatWindow? _floatingChat;
    private System.Windows.Forms.NotifyIcon? _tray;
    private ParticipantOverlayWindow? _participantOverlay;
    private LocalPointerTracker? _localPointerTracker;
    private bool _exitApplication;
    private int _unreadMessages;
    private string _participantNames = string.Empty;
    private void InitializeDesktopExperience()
    {
        _viewer.DisplayName = _settings.DisplayName;
        InitializeVideoExperience();
        if (ViewerSendFileButton.Parent is System.Windows.Controls.Panel toolbar)
        {
            var browser = new System.Windows.Controls.Button { Content = "Explorar archivos", Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource("SecondaryButton") };
            browser.Click += OpenFileBrowser_Click; toolbar.Children.Add(browser);
            var transfers = new System.Windows.Controls.Button { Content = "Transferencias", Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource("SecondaryButton") };
            transfers.Click += (_, _) => ShowTransfers(); toolbar.Children.Add(transfers);
        }
        _viewer.TransferProgressChanged += progress => Dispatcher.BeginInvoke(() => UpdateTransferProgress(progress));
        _viewer.FileSaved += path => Dispatcher.BeginInvoke(() => NotifyFileSaved(path));
        DisplayNameTextBox.Text = _settings.DisplayName;
        ReceiveDirectoryTextBox.Text = _settings.ReceiveDirectory;
        AutomaticFilesCheckBox.IsChecked = _settings.AutomaticFileReception;
        ShowCursorsCheckBox.IsChecked = _settings.ShowParticipantCursors;
        CloseToTrayCheckBox.IsChecked = _settings.CloseToTray;
        InitializeSavedDevices();
        InitializePrivacyExperience();
        InitializeConnectionsHub();
        InitializeSessionShell();
        HostSendFileButton.Content = "Enviar archivo a participantes"; HostSendFolderButton.Content = "Enviar carpeta a participantes";
        _viewer.ParticipantsChanged += message => Dispatcher.BeginInvoke(() => UpdateParticipants(message));
        _viewer.CursorMoved += message => Dispatcher.BeginInvoke(() => ShowViewerCursor(message));
        RequireTotpCheckBox.IsChecked = UnattendedAccessStore.IsEnabled && UnattendedAccessStore.RequiresTotp;
        WindowIdentityTextBlock.Text = $"GallineroDesk {UpdateService.DisplayVersion} · {_settings.DisplayName}";
        Closing += DesktopWindow_Closing;
        Closed += (_, _) => { _floatingChat?.Exit(); _tray?.Dispose(); _participantOverlay?.Close(); _localPointerTracker?.Dispose(); };
        Closed += (_, _) => { _fileBrowser?.Close(); _transfersWindow?.Close(); foreach (var child in _sessionWindows.ToArray()) { child._exitApplication = true; if (!child._windowClosed) child.Close(); } };
        StateChanged += async (_, _) =>
        {
            MaximizeWindowIcon.Data = System.Windows.Media.Geometry.Parse(WindowState == WindowState.Maximized ? "M3,1 L11,1 L11,9 M1,3 L9,3 L9,11 L1,11 Z" : "M1,1 L11,1 L11,11 L1,11 Z");
            try { await _viewer.SetVideoVisibleAsync(WindowState != WindowState.Minimized && IsVisible); } catch (Exception error) { StatusTextBlock.Text = error.Message; }
            await SyncSessionVisibilityAsync();
        };
        if (_sessionWindow || !UpdateService.IsInstalled || Environment.GetCommandLineArgs().Any(a => a.EndsWith("-verify", StringComparison.Ordinal))) return;
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            Text = "GallineroDesk · disponible en tu red", Visible = true
        };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Abrir GallineroDesk", null, (_, _) => Dispatcher.Invoke(RestoreMainWindow));
        menu.Items.Add("Mostrar u ocultar chat", null, (_, _) => Dispatcher.Invoke(ToggleFloatingChat));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Salir de GallineroDesk", null, (_, _) => Dispatcher.Invoke(ExitApplication));
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreMainWindow);
    }
    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();
    private async void DesktopWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_exitApplication && !_applyingUpdate && _tray is not null && _settings.CloseToTray)
        {
            e.Cancel = true; Hide();
            ToastWindow.Notify("GallineroDesk sigue disponible", "Puedes recibir conexiones y mensajes con la ventana cerrada. Para terminar el programa usa Salir en la bandeja.", "Abrir", RestoreMainWindow);
            return;
        }
        if (_shutdownPrepared) return;
        e.Cancel = true;
        await PrepareShutdownAsync();
        if (!_windowClosed) _ = Dispatcher.BeginInvoke(() => { if (!_windowClosed) Close(); });
    }
    internal void RestoreMainWindow() { if (_workspaceOwner is { } owner) { owner.RestoreMainWindow(); owner.SessionTabs.SelectedItem = owner._sessionTabs.GetValueOrDefault(this); return; } Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
    private async void ExitApplication()
    {
        if (_exitingApplication) return;
        _exitingApplication = true; _exitApplication = true;
        await PrepareShutdownAsync();
        System.Windows.Application.Current.Shutdown();
    }
    private void ToggleFloatingChat_Click(object sender, RoutedEventArgs e) { if (ActiveSession is { } session) session.ToggleFloatingChat(); else ToggleFloatingChat(); }
    private void ToggleFloatingChat()
    {
        _floatingChat ??= new FloatingChatWindow(_conversation, SendFloatingMessageAsync);
        _floatingChat.SetParticipants(_participantNames);
        if (_floatingChat.IsVisible) _floatingChat.Hide();
        else { _floatingChat.Show(); _floatingChat.Activate(); _unreadMessages = 0; }
    }
    private void OpenFloatingChat() { if (_floatingChat?.IsVisible != true) ToggleFloatingChat(); else _floatingChat.Activate(); _unreadMessages = 0; }
    private Task SendFloatingMessageAsync(string text)
    {
        if (_viewer.IsConnected) return _viewer.SendChatAsync(text);
        if (_host?.HasActiveSession == true) return _host.SendChatAsync(text);
        return Task.FromException(new InvalidOperationException("Conecta un equipo para enviar un mensaje."));
    }
    private void PublishFloatingChat(ChatMessage message)
    {
        while (_conversation.Count >= 500) _conversation.RemoveAt(0);
        _conversation.Add(message);
        var own = message.SenderId is not null ? message.SenderId == (_viewer.IsConnected ? _viewer.PeerId : "host") : message.Sender == _settings.DisplayName;
        if (!own && _settings.ChatNotifications && (_floatingChat?.IsVisible != true || _floatingChat.WindowState == WindowState.Minimized))
        {
            _unreadMessages++;
            ToastWindow.Notify($"{message.Sender} te escribió", message.Text, $"Abrir chat · {_unreadMessages} sin leer", OpenFloatingChat);
        }
    }
    private void UpdateParticipants(ParticipantsMessage message)
    {
        var ids = message.Participants.Select(p => p.Id).Append("host").ToHashSet();
        _participantOverlay?.Retain(ids);
        foreach (var id in _viewerCursorVisuals.Keys.Where(id => !ids.Contains(id)).ToArray()) { _viewerCursors.Children.Remove(_viewerCursorVisuals[id]); _viewerCursorVisuals.Remove(id); }
        var names = string.Join(" · ", new[] { _viewer.IsConnected ? _viewer.HostName : _settings.DisplayName }.Concat(message.Participants.Select(p => p.Name)));
        _participantNames = names;
        _floatingChat?.SetParticipants(names);
        if (_host?.HasActiveSession == true)
        {
            _localPointerTracker ??= new LocalPointerTracker(cursor =>
            {
                if (_host?.HasActiveSession != true) return;
                var local = cursor with { Id = "host", Name = _settings.DisplayName, Color = CursorColors.For("host") };
                ShowHostCursor(local); _ = _host.BroadcastCursorAsync(local);
            });
        }
        else { _localPointerTracker?.Dispose(); _localPointerTracker = null; }
        if (_host?.HasActiveSession != true && _participantOverlay is not null) { _participantOverlay.Close(); _participantOverlay = null; }
        UpdateWorkspaceParticipants(message);
    }
    private void ShowHostCursor(CursorPresenceMessage cursor)
    {
        if (!_settings.ShowParticipantCursors || _host?.HasActiveSession != true) return;
        if (_participantOverlay is null) { _participantOverlay = new ParticipantOverlayWindow(); _participantOverlay.Show(); }
        _participantOverlay.UpdateCursor(cursor);
    }
    private void ShowViewerCursor(CursorPresenceMessage cursor) => RenderViewerCursor(cursor);
    private Task<bool> ShowConsentToastAsync(ConnectionRequest request)
    {
        return Dispatcher.InvokeAsync(async () =>
        {
            var permissions = request.RequestedPermissions?.Intersect(ReadPermissionSettings()) ?? ReadPermissionSettings();
            var files = !permissions.Files ? "" : _settings.AutomaticFileReception ? "\nLos archivos se recibirán sin confirmación adicional durante esta sesión autorizada." : "\nSe pedirá confirmación para recibir archivos.";
            var toast = new ToastWindow($"{request.ClientName} quiere conectarse", $"Permisos solicitados: {permissions.ToDisplayText()}." + files, consent: true);
            using var cancellation = request.CancellationToken.Register(() => Dispatcher.BeginInvoke(() => toast.Close()));
            toast.Show();
            return await toast.Answer;
        }).Task.Unwrap();
    }
}
