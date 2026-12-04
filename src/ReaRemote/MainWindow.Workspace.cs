using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Brush = System.Windows.Media.Brush;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace ReaRemote;

public partial class MainWindow
{
    private readonly List<MainWindow> _sessionWindows = [];
    private readonly Dictionary<MainWindow, System.Windows.Controls.Image> _previews = new();
    private readonly Dictionary<MainWindow, CheckBox> _batchSelection = new();
    private readonly Canvas _viewerCursors = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Dictionary<string, FrameworkElement> _viewerCursorVisuals = new();
    private MainWindow? _workspaceOwner;
    private event Action<ImageSource>? FramePresented;
    private FileBrowserWindow? _fileBrowser;
    private TransfersWindow? _transfersWindow;
    private readonly System.Collections.ObjectModel.ObservableCollection<TransferProgress> _transferProgress = [];
    private void ShowTransfers()
    {
        if (_transfersWindow is not null) { _transfersWindow.Activate(); return; }
        _transfersWindow = new TransfersWindow(_transferProgress, async id =>
        { if (_viewer.IsConnected) await _viewer.CancelTransferAsync(id); if (_host is not null) await _host.CancelTransferAsync(id); });
        _transfersWindow.Closed += (_, _) => _transfersWindow = null;
        _transfersWindow.Show();
    }
    private void UpdateTransferProgress(TransferProgress progress)
    {
        var index = _transferProgress.ToList().FindIndex(t => t.Id == progress.Id);
        if (index < 0)
        {
            while (_transferProgress.Count >= 200 && _transferProgress.FirstOrDefault(t => !t.Active) is { } oldest) _transferProgress.Remove(oldest);
            _transferProgress.Add(progress);
        }
        else _transferProgress[index] = progress;
    }
    private void NotifyFileSaved(string path)
    { ToastWindow.Notify("Archivo guardado", System.IO.Path.GetFileName(path) + " se recibió y verificó correctamente.", "Ver transferencias", ShowTransfers); }
    private void OpenFileBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewer.IsConnected || !_viewer.GrantedPermissions.Files) { ToastWindow.Notify("Archivos no disponibles", "Conecta una sesión con permiso de archivos para abrir el explorador."); return; }
        if (_viewer.ProtocolVersion < 2) { ToastWindow.Notify("Actualiza el otro equipo", "El explorador remoto necesita GallineroDesk 0.12 o posterior. Puedes usar Enviar archivo mientras se actualiza."); return; }
        if (_fileBrowser is not null) { _fileBrowser.Activate(); return; }
        _fileBrowser = new FileBrowserWindow(_viewer, _settings.ReceiveDirectory);
        _fileBrowser.Closed += (_, _) => _fileBrowser = null;
        _fileBrowser.Show();
    }

    private void WorkspaceConnect_Click(object sender, RoutedEventArgs e) { NavigationTabs.SelectedItem = HomeTab; QuickConnectCodeTextBox.Focus(); }
    private async Task OpenSessionWindowAsync(string code, LocalDeviceEndpoint? discovered = null, bool promptForCredentials = false)
    {
        var existing = _sessionWindows.FirstOrDefault(w => w.ViewerCodeTextBox.Text == code);
        if (existing is not null) { SessionTabs.SelectedItem = _sessionTabs.GetValueOrDefault(existing); return; }
        if (_sessionWindows.Count >= 16) { ShowConnectionStatus("Ya hay 16 sesiones abiertas. Cierra una antes de añadir otra."); return; }
        var child = new MainWindow(true) { _workspaceOwner = this, _selectedDiscoveredEndpoint = discovered, Title = $"GallineroDesk · {code}", Width = 1160, Height = 760 };
        child.ViewerCodeTextBox.Text = code;
        child.ViewerInvitationTextBox.Text = ViewerInvitationTextBox.Text;
        child.ViewerUnattendedPasswordBox.Password = string.IsNullOrEmpty(QuickConnectionPasswordBox.Password) ? ViewerUnattendedPasswordBox.Password : QuickConnectionPasswordBox.Password;
        if (string.IsNullOrEmpty(child.ViewerUnattendedPasswordBox.Password)) child.ViewerUnattendedPasswordBox.Password = ConnectionSecretStore.Read(code) ?? string.Empty;
        var connectionPassword = child.ViewerUnattendedPasswordBox.Password;
        child.ViewerTotpTextBox.Text = string.IsNullOrWhiteSpace(QuickTotpTextBox.Text) ? ViewerTotpTextBox.Text : QuickTotpTextBox.Text;
        child.HomeTab.Visibility = Visibility.Collapsed; child.WorkspaceTab.Visibility = Visibility.Collapsed; child.ProTab.Visibility = Visibility.Collapsed;
        child.NavigationTabs.SelectedItem = child.ConnectTab;
        child.WindowIdentityTextBlock.Text = $"GallineroDesk · Conectando a {code}";
        _sessionWindows.Add(child);
        child.Closed += (_, _) => { _sessionWindows.Remove(child); if (_sessionTabs.Remove(child, out var tab)) { SessionTabs.Items.Remove(tab); tab.Content = null; } _previews.Remove(child); _batchSelection.Remove(child); RefreshWorkspace(); };
        child.FramePresented += image => { if (_previews.TryGetValue(child, out var preview)) preview.Source = image; };
        AttachSessionTab(child, code, discovered?.Name ?? DeviceBookStore.Load().FirstOrDefault(d => d.Code == code)?.Alias);
        child.ViewerCodeTextBox.IsReadOnly = true;
        RefreshWorkspace();
        if (promptForCredentials && string.IsNullOrEmpty(connectionPassword))
        {
            child.ShowConnectionStatus("Introduce la contraseña del equipo o pulsa Conectar para solicitar autorización. No necesitas copiar identidades.");
            child.ViewerUnattendedPasswordBox.Focus(); return;
        }
        ShowConnectionStatus("Buscando el equipo y verificando la autorización…");
        await child.ConnectByCodeAsync(code);
        if (!child._viewer.IsConnected)
        {
            ShowConnectionStatus(child.QuickConnectionStatusTextBlock.Text);
            child.ConnectionSetupPanel.Visibility = Visibility.Visible; return;
        }
        child.WindowIdentityTextBlock.Text = $"{child._viewer.HostName ?? code} · GallineroDesk";
        child.Title = child.WindowIdentityTextBlock.Text;
        await SyncSessionVisibilityAsync();
        if (_rememberConnection.IsChecked == true && !string.IsNullOrEmpty(connectionPassword)) ConnectionSecretStore.Save(code, connectionPassword);
        child.ViewerUnattendedPasswordBox.Clear(); child.ViewerTotpTextBox.Clear();
        ShowConnectionStatus("Conectado. Puedes abrir otra sesión con otro código.");
        QuickConnectionPasswordBox.Clear(); QuickTotpTextBox.Clear();
        RefreshWorkspace();
    }
    private void RefreshWorkspace()
    {
        RefreshSavedCards();
        WorkspaceCardsPanel.Children.Clear();
        foreach (var window in _sessionWindows.ToArray())
        {
            var panel = new StackPanel();
            var selected = _batchSelection.TryGetValue(window, out var old) && old.IsChecked == true;
            var checkbox = new CheckBox { Content = window._viewer.HostName ?? window.ViewerCodeTextBox.Text, IsChecked = selected, Margin = new Thickness(0, 0, 0, 8) };
            panel.Children.Add(checkbox); _batchSelection[window] = checkbox;
            checkbox.Unchecked += async (_, _) => await window._viewer.ReleaseInputAsync();
            var preview = new System.Windows.Controls.Image { Source = window.RemoteImage.Source, Height = 144, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 10) };
            _previews[window] = preview; panel.Children.Add(preview);
            panel.Children.Add(new TextBlock { Text = window._viewer.IsConnected ? "Conectado" : "Sin conexión", Foreground = (Brush)FindResource("MutedBrush"), Margin = new Thickness(0, 0, 0, 8) });
            var open = new Button { Content = "Abrir sesión", HorizontalAlignment = HorizontalAlignment.Left };
            open.Click += (_, _) => SessionTabs.SelectedItem = _sessionTabs.GetValueOrDefault(window); panel.Children.Add(open);
            WorkspaceCardsPanel.Children.Add(new Border { Width = 274, Padding = new Thickness(14), Margin = new Thickness(0, 0, 12, 12), Background = (Brush)FindResource("CardBrush"), BorderBrush = (Brush)FindResource("CardBorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = panel });
        }
    }
    private IEnumerable<MainWindow> SelectedWindows => _sessionWindows.Where(w => _batchSelection.TryGetValue(w, out var checkbox) && checkbox.IsChecked == true && w._viewer.IsConnected).ToArray();
    private async void BatchSendFile_Click(object sender, RoutedEventArgs e)
    {
        var targets = SelectedWindows.ToArray();
        if (targets.Length == 0) { ToastWindow.Notify("Selecciona los equipos", "Marca las sesiones que deben recibir el archivo."); return; }
        var picker = new Microsoft.Win32.OpenFileDialog { Title = "Enviar archivo a los equipos seleccionados" };
        if (picker.ShowDialog(DialogOwner) != true) return;
        using var limit = new SemaphoreSlim(3);
        await Task.WhenAll(targets.Select(async target =>
        {
            await limit.WaitAsync();
            try { await target._viewer.SendFileAsync(picker.FileName); }
            catch (Exception error) { ToastWindow.Notify("No se pudo enviar a un equipo", error.Message, error: true); }
            finally { limit.Release(); }
        }));
    }
    private async void BatchDisconnect_Click(object sender, RoutedEventArgs e)
    {
        GroupControlCheckBox.IsChecked = false;
        foreach (var target in SelectedWindows.ToArray()) { await target._viewer.DisconnectAsync(); target.Close(); }
        RefreshWorkspace();
    }
    private async void DisconnectParticipant_Click(object sender, RoutedEventArgs e)
    { if (_host is not null && ParticipantsListBox.SelectedItem is Participant selected) await _host.DisconnectAsync(selected.Id); }
    private void UpdateWorkspaceParticipants(ParticipantsMessage message) => ParticipantsListBox.ItemsSource = message.Participants;

    private async Task MirrorPointerAsync(MainWindow source, PointerCommand command)
    {
        if (GroupControlCheckBox.IsChecked != true) return;
        foreach (var target in SelectedWindows.Where(w => w != source))
            try { await target._viewer.SendPointerAsync(command); } catch (Exception error) { StatusTextBlock.Text = error.Message; }
    }
    private async Task MirrorKeyAsync(MainWindow source, KeyCommand command)
    {
        if (GroupControlCheckBox.IsChecked != true) return;
        foreach (var target in SelectedWindows.Where(w => w != source))
            try { await target._viewer.SendKeyAsync(command); } catch (Exception error) { StatusTextBlock.Text = error.Message; }
    }
    private void RenderViewerCursor(CursorPresenceMessage cursor)
    {
        if (!_settings.ShowParticipantCursors || !double.IsFinite(cursor.X) || !double.IsFinite(cursor.Y)) return;
        var surface = _isFullscreen ? FullscreenRemoteSurface : RemoteSurface;
        var imageControl = _isFullscreen ? FullscreenRemoteImage : RemoteImage;
        if (_viewerCursors.Parent is Grid previous && !ReferenceEquals(previous, surface.Child)) previous.Children.Remove(_viewerCursors);
        if (surface.Child is Grid existingGrid)
        {
            if (!existingGrid.Children.Contains(_viewerCursors)) existingGrid.Children.Add(_viewerCursors);
        }
        else
        {
            var image = surface.Child; surface.Child = null;
            var grid = new Grid(); grid.Children.Add(image); grid.Children.Add(_viewerCursors); surface.Child = grid;
        }
        if (!_viewerCursorVisuals.TryGetValue(cursor.Id, out var visual))
        {
            if (_viewerCursorVisuals.Count >= 17) return;
            visual = CursorVisual.Create(cursor.Name, cursor.Color); _viewerCursorVisuals[cursor.Id] = visual; _viewerCursors.Children.Add(visual);
        }
        // Match the letterboxed image, then map the virtual-desktop coordinates
        // to the selected display, rather than stretching pointers over margins.
        var display = DisplayComboBox.SelectedItem as DisplayInfo;
        var all = (DisplayComboBox.ItemsSource as IReadOnlyList<DisplayInfo>)?.FirstOrDefault(d => d.AllDisplays);
        double x = cursor.X, y = cursor.Y;
        if (display is not null && !display.AllDisplays && all is not null)
        { x = (all.Left + cursor.X * all.Width - display.Left) / display.Width; y = (all.Top + cursor.Y * all.Height - display.Top) / display.Height; }
        visual.Visibility = x is >= 0 and <= 1 && y is >= 0 and <= 1 ? Visibility.Visible : Visibility.Collapsed;
        var width = _viewer.RemoteWidth; var height = _viewer.RemoteHeight;
        if (imageControl.Source is System.Windows.Media.Imaging.BitmapSource bitmap) { width = bitmap.PixelWidth; height = bitmap.PixelHeight; }
        var scale = Math.Min(imageControl.ActualWidth / Math.Max(1, width), imageControl.ActualHeight / Math.Max(1, height));
        Canvas.SetLeft(visual, (imageControl.ActualWidth - width * scale) / 2 + x * width * scale);
        Canvas.SetTop(visual, (imageControl.ActualHeight - height * scale) / 2 + y * height * scale);
    }
    private void SaveExperiencePreferences_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = new string(DisplayNameTextBox.Text.Where(c => !char.IsControl(c)).Take(60).ToArray()).Trim();
            if (name.Length == 0) throw new InvalidOperationException("Escribe el nombre que verán los demás participantes.");
            var directory = Path.GetFullPath(ReceiveDirectoryTextBox.Text.Trim()); Directory.CreateDirectory(directory);
            _settings.DisplayName = name; _settings.ReceiveDirectory = directory;
            _settings.AutomaticFileReception = AutomaticFilesCheckBox.IsChecked == true;
            _settings.ShowParticipantCursors = ShowCursorsCheckBox.IsChecked == true;
            _settings.CloseToTray = CloseToTrayCheckBox.IsChecked == true;
            SettingsStore.Save(_settings); _viewer.DisplayName = name;
            if (_host is not null) _host.DisplayName = name;
            WindowIdentityTextBlock.Text = $"GallineroDesk {UpdateService.DisplayVersion} · {name}";
            ToastWindow.Notify("Preferencias guardadas", "El nombre se aplicará a las nuevas sesiones. La recepción de archivos ya usa tus preferencias.");
        }
        catch (Exception error) { ToastWindow.Notify("No se pudieron guardar las preferencias", error.Message, error: true); }
    }
    private async void WakeSelectedDevice_Click(object sender, RoutedEventArgs e)
    {
        await WakeDeviceAsync(_selectedDevice?.Code ?? DeviceCodeTextBox.Text);
    }
    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.SaveFileDialog { Title = "Guardar diagnóstico de GallineroDesk", Filter = "Archivo ZIP|*.zip", FileName = $"GallineroDesk-diagnostico-{DateTime.Now:yyyyMMdd-HHmm}.zip" };
        if (picker.ShowDialog(DialogOwner) != true) return;
        try { DiagnosticsExporter.Export(picker.FileName, _settings, _host?.Participants.Count ?? 0, _sessionWindows.Count); ToastWindow.Notify("Diagnóstico guardado", "Incluye versiones, configuración no confidencial y eventos. No contiene contraseñas, identidades privadas ni pantallas."); }
        catch (Exception error) { ToastWindow.Notify("No se pudo guardar el diagnóstico", error.Message, error: true); }
    }
}
