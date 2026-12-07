using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ReaRemote;

public partial class MainWindow : Window
{
    private readonly RemoteViewer _viewer = new();
    private readonly AccountClient _accountClient = new();
    private readonly HashSet<int> _pressedKeys = [];
    private readonly DispatcherTimer _clipboardTimer;
    private readonly object _recordingGate = new();
    private RemoteHost? _host;
    private AccountSession? _accountSession;
    private Uri? _accountRelayUri;
    private PointerCommand? _pendingPointerMove;
    private int _pointerMovePumpRunning;
    private int _framePending;
    private string? _lastClipboardText;
    private MjpegAviWriter? _recording;
    private string? _recordingPath;
    private bool _updatingDisplayList;
    private GallineroDeskSettings _settings;
    private DeviceBookEntry? _selectedDevice;
    private ViewerConnectionPlan? _lastConnectionPlan;
    private CancellationTokenSource? _reconnectCancellation;
    private bool _autoStartProcessed;
    private bool _isFullscreen;
    private WindowStyle _previousWindowStyle;
    private WindowState _previousWindowState;
    private ResizeMode _previousResizeMode;
    private bool _previousTopmost;
    private bool _startingDemo;

    private readonly bool _sessionWindow;
    public MainWindow() : this(false) { }
    internal MainWindow(bool sessionWindow)
    {
        _sessionWindow = sessionWindow;
        InitializeComponent();
        VersionTextBlock.Text = $"v{UpdateService.DisplayVersion}";
        DemoPromotionCard.Visibility = DemoBuildInfo.AutoStart ? Visibility.Visible : Visibility.Collapsed;
        ConnectDemoButton.Visibility = DemoBuildInfo.AutoStart ? Visibility.Visible : Visibility.Collapsed;
        _viewer.FrameReceived += Viewer_FrameReceived;
        _viewer.ConnectionStateChanged += Viewer_ConnectionStateChanged;
        _viewer.StatusChanged += message => Dispatcher.BeginInvoke(() => StatusTextBlock.Text = message);
        _viewer.ClipboardTextReceived += text => Dispatcher.BeginInvoke(() => ApplyRemoteClipboard(text));
        _viewer.ChatReceived += message => Dispatcher.BeginInvoke(() => AppendChat(message));
        _viewer.DisplayListReceived += list => Dispatcher.BeginInvoke(() => ApplyDisplayList(list));
        _viewer.PerformanceTelemetryReceived += telemetry => Dispatcher.BeginInvoke(() => ApplyPerformanceTelemetry(telemetry));
        _viewer.FileOffered = PromptForIncomingFileAsync;
        PerformanceModeComboBox.ItemsSource = new[]
        {
            new PerformanceModeOption("Ahorro de datos · imagen más ligera", PerformanceMode.Efficiency),
            new PerformanceModeOption("Equilibrado · buena imagen y fluidez", PerformanceMode.Balanced),
            new PerformanceModeOption("Respuesta rápida · menos retraso", PerformanceMode.Responsive)
        };
        PerformanceModeComboBox.SelectedIndex = 2;
        DemoNetworkComboBox.ItemsSource = new[]
        {
            new DemoNetworkOption("Red fluida · simulada", DemoNetworkCondition.Fast),
            new DemoNetworkOption("Red lenta · simulada", DemoNetworkCondition.Slow),
            new DemoNetworkOption("Red inestable · simulada", DemoNetworkCondition.Unstable)
        };
        DemoNetworkComboBox.SelectedIndex = 0;
        SessionCodeTextBox.Text = PersistentDeviceIdentity.Code;
        _settings = SettingsStore.Load();
        InitializeDesktopExperience();
        if (UpdateService.IsLegacyPrivateSource(_settings.UpdateManifestUrl)) _settings.UpdateManifestUrl = string.Empty;
        ApplyStoredSettings();
        RefreshDeviceBook();
        RefreshHistory();
        RefreshUnattendedStatus();
        _clipboardTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, ClipboardTimer_Tick, Dispatcher);
        _clipboardTimer.Start();
        Loaded += MainWindow_Loaded;
    }

    private sealed record ViewerConnectionPlan(bool Relay, Uri? RelayUri, string Host, int Port, string Code, ConnectionCredentials Credentials, LocalDeviceEndpoint? Discovered = null);
    private sealed record PerformanceModeOption(string Name, PerformanceMode Mode);
    private sealed record DemoNetworkOption(string Name, DemoNetworkCondition Condition);

    private async void StartDemoButton_Click(object sender, RoutedEventArgs e) => await StartDemoAsync();

    private async Task StartDemoAsync()
    {
        if (_startingDemo) return;
        if (_viewer.IsConnected)
        {
            NavigationTabs.SelectedItem = ConnectTab;
            StatusTextBlock.Text = _viewer.IsDemo ? "La demostración ya está activa." : "Desconecta la sesión actual antes de abrir la demo.";
            return;
        }
        _startingDemo = true;
        StartDemoButton.IsEnabled = false;
        SetViewerConnectButtons(false);
        NavigationTabs.SelectedItem = ConnectTab;
        ConnectionSetupPanel.Visibility = Visibility.Collapsed;
        DemoControlsPanel.Visibility = Visibility.Visible;
        DemoViewOnlyCheckBox.IsChecked = false;
        DisconnectButton.Content = "Salir de la demo";
        RestartRemoteButton.Content = "Simular reinicio";
        MuteAudioCheckBox.IsEnabled = false;
        SyncClipboardCheckBox.IsEnabled = false;
        SyncClipboardCheckBox.ToolTip = "La demo utiliza únicamente el botón Pegar texto de ejemplo.";
        Title = "GallineroDesk · demostración";
        StatusTextBlock.Text = "DEMO · buscando PC de prueba…";
        try
        {
            await Task.Delay(300);
            StatusTextBlock.Text = "DEMO · solicitud aceptada por el equipo simulado…";
            await Task.Delay(300);
            _viewer.PreferredPerformanceMode = SelectedPerformanceMode;
            var response = await _viewer.StartDemoAsync();
            if (DemoNetworkComboBox.SelectedItem is DemoNetworkOption option) _viewer.SetDemoNetwork(option.Condition);
            ApplyConnectedViewer(response, "demostración local (sin otro equipo)");
            StatusTextBlock.Text = response.Message;
            RemoteSurface.Focus();
        }
        catch (Exception exception)
        {
            await _viewer.DisconnectAsync();
            RestoreAfterDemo();
            ShowError($"No se pudo iniciar la demostración: {exception.Message}");
        }
        finally { _startingDemo = false; }
    }

    private void RestoreAfterDemo()
    {
        DemoControlsPanel.Visibility = Visibility.Collapsed;
        ConnectionSetupPanel.Visibility = Visibility.Visible;
        DisconnectButton.Content = "Desconectar";
        RestartRemoteButton.Content = "Reiniciar y reconectar";
        MuteAudioCheckBox.IsEnabled = true;
        SyncClipboardCheckBox.IsEnabled = true;
        SyncClipboardCheckBox.ToolTip = null;
        StartDemoButton.IsEnabled = true;
        Title = "GallineroDesk";
        SetViewerConnectButtons(true);
    }

    private void DemoNetworkComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (DemoNetworkComboBox.SelectedItem is DemoNetworkOption option) _viewer.SetDemoNetwork(option.Condition);
    }

    private async void DemoSampleButton_Click(object sender, RoutedEventArgs e)
    {
        DemoSampleButton.IsEnabled = false;
        try { await _viewer.SendDemoSampleAsync(); }
        finally { DemoSampleButton.IsEnabled = true; }
    }

    private void DemoPasteButton_Click(object sender, RoutedEventArgs e) { _viewer.PasteDemoSample(); RemoteSurface.Focus(); }
    private void DemoChatButton_Click(object sender, RoutedEventArgs e) => NavigationTabs.SelectedItem = ChatTab;
    private void DemoViewOnlyCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        _viewer.SetDemoControl(DemoViewOnlyCheckBox.IsChecked != true);
        if (_viewer.IsDemo) StatusTextBlock.Text = DemoViewOnlyCheckBox.IsChecked == true
            ? "DEMO · solo visualización; el escritorio simulado no recibe ratón ni teclado."
            : "DEMO · control del escritorio simulado habilitado.";
    }

    private async void StartHostButton_Click(object sender, RoutedEventArgs e)
    {
        await SetAvailabilityAsync(true);
    }

    private async void StartInternetHostButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadRelayUri(out var relayUri))
        {
            return;
        }
        var token = _accountRelayUri == relayUri ? _accountSession?.Token : null;
        try
        {
            SetHostStartButtons(false);
            StatusTextBlock.Text = "Registrando la sesión en el relay…";
            _host = CreateHost();
            await _host.StartRelayAsync(relayUri, token);
            var identity = _accountSession is null ? "código único" : _accountSession.Username;
            ApplyStartedHost($"Internet · {identity}@{relayUri.Host}");
        }
        catch (Exception exception)
        {
            SetHostStartButtons(true);
            ShowError($"No se pudo iniciar por Internet: {exception.Message}");
            if (_host is not null)
            {
                await _host.DisposeAsync();
                _host = null;
            }
        }
    }

    private RemoteHost CreateHost(System.Net.IPAddress? bindAddress = null)
    {
        var host = new RemoteHost(bindAddress)
        {
            ConsentDecisionRequested = ShowConnectionRequestAsync,
            DesktopCommandRequested = HandleDesktopCommandAsync,
            FileOffered = PromptForIncomingFileAsync,
            DisplayName = _settings.DisplayName,
            MaximumParticipants = _settings.MaximumParticipants,
            LockOnLastDisconnect = _settings.LockOnLastDisconnect,
            EnableAudio = ShareAudioCheckBox.IsChecked == true,
            DefaultPermissions = ReadPermissionSettings()
        };
        host.StatusChanged += Host_StatusChanged;
        host.ControllerAuthorized += controller => { if (controller.RemoteEndpoint is { } endpoint) Dispatcher.BeginInvoke(() => ObserveNetworkProbe(endpoint)); try { ControllerPermissionStore.Default.Remember(controller); } catch (Exception error) { Dispatcher.BeginInvoke(() => StatusTextBlock.Text = "No se pudo registrar el perfil del equipo: " + error.Message); } };
        host.NetworkProbeReceived += endpoint => Dispatcher.BeginInvoke(() => ObserveNetworkProbe(endpoint));
        host.SessionActivityChanged += Host_SessionActivityChanged;
        host.ClipboardTextReceived += text => Dispatcher.BeginInvoke(() => ApplyRemoteClipboard(text));
        host.ChatReceived += message => Dispatcher.BeginInvoke(() => AppendChat(message));
        host.ParticipantsChanged += message => Dispatcher.BeginInvoke(() => { ObserveHostParticipants(message); UpdateParticipants(message); });
        host.AuditEvent += entry => Dispatcher.BeginInvoke(() =>
        {
            ConnectionHistoryStore.Append(entry);
            RefreshHistory();
        });
        host.TransferProgressChanged += progress => Dispatcher.BeginInvoke(() => UpdateTransferProgress(progress));
        host.FileSaved += path => Dispatcher.BeginInvoke(() => NotifyFileSaved(path));
        return host;
    }

    private void ApplyStartedHost(string route)
    {
        SessionCodeTextBox.Text = _host!.SessionCode;
        HostFingerprintTextBox.Text = FormatFingerprint(_host.Fingerprint);
        HostAddressesTextBox.Text = route;
        HostPortTextBox.IsEnabled = false;
        ShareAudioCheckBox.IsEnabled = false;
        StopHostButton.IsEnabled = true;
        CopySessionButton.IsEnabled = true;
        SetHostBanner(false, "Esperando conexión", "Los intentos válidos pedirán tu aprobación antes de compartir la pantalla.");
    }

    private void SetHostStartButtons(bool enabled)
    {
        StartHostButton.IsEnabled = enabled;
        StartInternetHostButton.IsEnabled = enabled;
    }

    private async void StopHostButton_Click(object sender, RoutedEventArgs e)
    {
        await SetAvailabilityAsync(false);
    }

    private async Task StopHostAsync()
    {
        var discovery = _localDiscovery;
        _localDiscovery = null;
        if (discovery is not null) await discovery.DisposeAsync();
        var host = _host;
        _host = null;
        if (host is not null)
        {
            await host.DisposeAsync();
        }

        SetHostStartButtons(true);
        StopHostButton.IsEnabled = false;
        StopHostButton.Visibility = Visibility.Collapsed;
        HostSendFileButton.Visibility = Visibility.Collapsed;
        HostSendFolderButton.Visibility = Visibility.Collapsed;
        HostSendFileButton.IsEnabled = false;
        HostSendFolderButton.IsEnabled = false;
        CopySessionButton.IsEnabled = true;
        HostPortTextBox.IsEnabled = true;
        ShareAudioCheckBox.IsEnabled = true;
        SessionCodeTextBox.Text = PersistentDeviceIdentity.Code;
        HostFingerprintTextBox.Text = "Se generará al iniciar";
        HostAddressesTextBox.Text = "Se mostrará al iniciar";
        SetHostBanner(false, "Sesión detenida", "Nadie puede conectarse mientras no la inicies.");
    }

    private Task<bool> RequestConsentAsync(ConnectionRequest request) => ShowConsentToastAsync(request);

    private void Host_StatusChanged(string message)
    {
        Dispatcher.BeginInvoke(() => StatusTextBlock.Text = message == "Anfitrión detenido." && _host?.IsRunning == true ? "Disponible en la red local por código." : message);
    }

    private void Host_SessionActivityChanged(bool active, string description)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (active)
            {
                StopHostButton.Visibility = Visibility.Visible;
                HostSendFileButton.Visibility = Visibility.Visible;
                HostSendFolderButton.Visibility = Visibility.Visible;
                HostSendFileButton.IsEnabled = _host?.CurrentPermissions.Files == true;
                HostSendFolderButton.IsEnabled = _host?.CurrentPermissions.Files == true;
                SetHostBanner(true, "CONTROL REMOTO ACTIVO", description + ". Pulsa Detener para cortar el acceso inmediatamente.");
            }
            else if (_host?.IsRunning == true)
            {
                StopHostButton.Visibility = Visibility.Collapsed;
                HostSendFileButton.Visibility = Visibility.Collapsed;
                HostSendFolderButton.Visibility = Visibility.Collapsed;
                HostSendFileButton.IsEnabled = false;
                HostSendFolderButton.IsEnabled = false;
                SetHostBanner(false, "Disponible en esta red", "El equipo sigue disponible, pero nadie está viendo ni controlando la pantalla.");
            }
        });
    }

    private void SetHostBanner(bool active, string title, string description)
    {
        HostActivityBanner.Background = new SolidColorBrush(active ? System.Windows.Media.Color.FromRgb(253, 235, 236) : System.Windows.Media.Color.FromRgb(247, 247, 245));
        HostActivityBanner.BorderBrush = new SolidColorBrush(active ? System.Windows.Media.Color.FromRgb(235, 87, 87) : System.Windows.Media.Color.FromRgb(233, 233, 231));
        HostActivityTitle.Foreground = new SolidColorBrush(active ? System.Windows.Media.Color.FromRgb(161, 38, 45) : System.Windows.Media.Color.FromRgb(55, 53, 47));
        HostActivityTitle.Text = title;
        HostActivityText.Text = description;
    }

    private void CopySessionButton_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(PersistentDeviceIdentity.Code);
        StatusTextBlock.Text = "Código copiado. Compártelo con la persona que te ayudará.";
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        await ConnectByCodeAsync(ViewerCodeTextBox.Text);
    }

    private async void ConnectInternetButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadRelayUri(out var relayUri))
        {
            return;
        }
        if (!IsValidDeviceCode(ViewerCodeTextBox.Text))
        {
            ShowError("Introduce el código único de nueve dígitos.");
            return;
        }

        SetViewerConnectButtons(false);
        StatusTextBlock.Text = "Conectando al relay y verificando TLS extremo a extremo…";
        try
        {
            _viewer.PreferredPerformanceMode = SelectedPerformanceMode;
            var credentials = ReadViewerCredentials();
            var code = ViewerCodeTextBox.Text.Trim();
            var response = await _viewer.ConnectRelayAsync(relayUri, null, code, credentials);
            if (!response.Accepted)
            {
                SetViewerConnectButtons(true);
                ShowError(response.Message);
                return;
            }
            _lastConnectionPlan = new ViewerConnectionPlan(true, relayUri, string.Empty, 0, code, credentials);
            RecordOutgoingHistory(code, relayUri.ToString(), "Conectado", response.GrantedPermissions);
            ApplyConnectedViewer(response, "relay de Internet");
        }
        catch (Exception exception)
        {
            SetViewerConnectButtons(true);
            RecordOutgoingHistory(ViewerCodeTextBox.Text.Trim(), relayUri.ToString(), $"Error: {exception.Message}", null);
            ShowError($"No se pudo conectar por Internet: {exception.Message}");
        }
    }

    private void ApplyConnectedViewer(HelloResponse response, string route)
    {
        ConnectionSetupPanel.Visibility = Visibility.Collapsed;
        var permissions = response.GrantedPermissions ?? new SessionPermissions();
        DisconnectButton.IsEnabled = true;
        ViewerSendFileButton.IsEnabled = permissions.Files;
        ViewerSendFolderButton.IsEnabled = permissions.Files;
        RecordButton.IsEnabled = permissions.ViewScreen;
        RestartRemoteButton.IsEnabled = permissions.Restart;
        FullscreenButton.IsEnabled = permissions.ViewScreen;
        RemotePlaceholder.Visibility = permissions.ViewScreen ? Visibility.Collapsed : Visibility.Visible;
        if (permissions.ViewScreen)
        {
            RemoteSurface.Focus();
        }
        _viewer.SetMuted(MuteAudioCheckBox.IsChecked == true);
        StatusTextBlock.Text = $"Conectado por {route} · {permissions.ToDisplayText()}";
    }

    private void SetViewerConnectButtons(bool enabled)
    {
        ConnectButton.IsEnabled = enabled;
        ConnectInternetButton.IsEnabled = enabled;
        QuickConnectButton.IsEnabled = enabled;
    }

    private async void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_workspaceOwner is { } owner)
        {
            await owner.CloseSessionTabAsync(this);
            return;
        }
        await ReleasePressedKeysAsync();
        await _viewer.DisconnectAsync();
    }

    private void Viewer_FrameReceived(byte[] jpegBytes)
    {
        lock (_recordingGate)
        {
            try
            {
                if (_recording is not null && Environment.TickCount64 - _lastRecordingFrame >= 100) { _lastRecordingFrame = Environment.TickCount64; _recording.AddFrame(jpegBytes); }
            }
            catch (Exception exception)
            {
                Dispatcher.BeginInvoke(() => StatusTextBlock.Text = $"No se pudo grabar un fotograma: {exception.Message}");
            }
        }
        if (Interlocked.Exchange(ref _framePending, 1) == 1)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            try
            {
                using var memory = new MemoryStream(jpegBytes, writable: false);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = memory;
                image.EndInit();
                _viewer.FrameDecoded();
                image.Freeze();
                RemoteImage.Source = image;
                FullscreenRemoteImage.Source = image;
                FramePresented?.Invoke(image);
                Interlocked.Exchange(ref _videoDirty, 1);
                RemotePlaceholder.Visibility = Visibility.Collapsed;
            }
            catch (Exception exception)
            {
                StatusTextBlock.Text = $"No se pudo mostrar un fotograma: {exception.Message}";
            }
            finally
            {
                Interlocked.Exchange(ref _framePending, 0);
            }
        });
    }

    private void Viewer_ConnectionStateChanged(bool connected, string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            StatusTextBlock.Text = message;
            SetViewerConnectButtons(!connected);
            DisconnectButton.IsEnabled = connected;
            ViewerSendFileButton.IsEnabled = connected && _viewer.GrantedPermissions.Files;
            ViewerSendFolderButton.IsEnabled = connected && _viewer.GrantedPermissions.Files;
            RecordButton.IsEnabled = connected && _viewer.GrantedPermissions.ViewScreen;
            RestartRemoteButton.IsEnabled = connected && _viewer.GrantedPermissions.Restart;
            FullscreenButton.IsEnabled = connected && _viewer.GrantedPermissions.ViewScreen;
            if (!connected)
            {
                ExitFullscreen();
                RestoreAfterDemo();
                StopRecording();
                RemoteImage.Source = null;
                FullscreenRemoteImage.Source = null;
                RemotePlaceholder.Visibility = Visibility.Visible;
                DisplayComboBox.ItemsSource = null;
                DisplayComboBox.IsEnabled = false;
                PerformanceStatusTextBlock.Text = $"{GetPerformanceModeName(SelectedPerformanceMode)} · esperando conexión";
                _pressedKeys.Clear();
                RefreshHistory();
            }
        });
    }

    private async void HostSendFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_host is null)
        {
            return;
        }
        await ChooseAndSendFileAsync(_host.SendFileAsync);
    }

    private async void HostSendFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_host is not null)
        {
            await ChooseAndSendFolderAsync(_host.SendDirectoryAsync);
        }
    }

    private async void ViewerSendFileButton_Click(object sender, RoutedEventArgs e)
    {
        await ChooseAndSendFileAsync(_viewer.SendFileAsync);
    }

    private async void ViewerSendFolderButton_Click(object sender, RoutedEventArgs e)
    {
        await ChooseAndSendFolderAsync(_viewer.SendDirectoryAsync);
    }

    private async Task ChooseAndSendFileAsync(Func<string, Task> sender)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Selecciona el archivo que deseas enviar",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(DialogOwner) != true)
        {
            return;
        }
        try
        {
            await sender(dialog.FileName);
        }
        catch (Exception exception)
        {
            ShowError($"La transferencia no se completó: {exception.Message}");
        }
    }

    private async Task ChooseAndSendFolderAsync(Func<string, Task> sender)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Selecciona la carpeta que deseas enviar",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }
        try
        {
            await sender(dialog.SelectedPath);
        }
        catch (Exception exception)
        {
            ShowError($"La transferencia de carpeta no se completó: {exception.Message}");
        }
    }

    private void Transfer_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) &&
            (ReferenceEquals(sender, RemoteSurface) || ReferenceEquals(sender, FullscreenRemoteSurface)))
        {
            ShowDesktopDrag(sender, e);
            e.Handled = true;
            return;
        }
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private async void HostTransfer_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (_host is not null)
        {
            await SendDroppedItemsAsync(e, _host.SendFileAsync, _host.SendDirectoryAsync);
        }
    }

    private async void ViewerTransfer_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (ReferenceEquals(sender, RemoteSurface) || ReferenceEquals(sender, FullscreenRemoteSurface))
        {
            await DropOnRemoteDesktopAsync(sender, e);
            return;
        }
        await SendDroppedItemsAsync(e, _viewer.SendFileAsync, _viewer.SendDirectoryAsync);
    }

    private async Task SendDroppedItemsAsync(System.Windows.DragEventArgs e, Func<string, Task> sendFile, Func<string, Task> sendDirectory)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            return;
        }
        try
        {
            foreach (var path in paths)
            {
                if (Directory.Exists(path))
                {
                    await sendDirectory(path);
                }
                else if (File.Exists(path))
                {
                    await sendFile(path);
                }
            }
        }
        catch (Exception exception)
        {
            ShowError($"No se pudieron enviar los elementos arrastrados: {exception.Message}");
        }
    }

    private Task<FileReceiveChoice> PromptForIncomingFileAsync(FileOffer offer)
    {
        if (_settings.AutomaticFileReception) return Task.FromResult(RemoteFiles.Receive(offer, _settings.ReceiveDirectory));
        return Dispatcher.InvokeAsync(() =>
        {
            Activate();
            var answer = System.Windows.MessageBox.Show(
                this,
                $"El otro equipo quiere enviarte:\n\n{offer.FileName}\n{offer.Length:N0} bytes\n\n¿Deseas elegir dónde guardarlo?",
                "Transferencia de archivo",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                return new FileReceiveChoice(false, null, "El usuario rechazó el archivo.");
            }

            if (offer.IsDirectoryArchive)
            {
                using var folderDialog = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "Elige la carpeta donde se creará la carpeta recibida",
                    UseDescriptionForTitle = true,
                    ShowNewFolderButton = true
                };
                if (folderDialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                {
                    return new FileReceiveChoice(false, null, "El usuario canceló la selección del destino.");
                }
                var target = Path.Combine(folderDialog.SelectedPath, offer.DirectoryName ?? "Carpeta recibida");
                if (Directory.Exists(target) || File.Exists(target))
                {
                    return new FileReceiveChoice(false, null, "El destino ya existe; elige otra ubicación.");
                }
                return new FileReceiveChoice(true, target, "Destino de carpeta seleccionado.");
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Guardar archivo recibido",
                FileName = offer.FileName,
                AddExtension = true,
                OverwritePrompt = false
            };
            if (dialog.ShowDialog(DialogOwner) != true)
            {
                return new FileReceiveChoice(false, null, "El usuario canceló la selección del destino.");
            }
            if (File.Exists(dialog.FileName))
            {
                return new FileReceiveChoice(false, null, "Por seguridad no se sobrescriben archivos existentes; elige otro nombre.");
            }
            return new FileReceiveChoice(true, dialog.FileName, "Destino seleccionado.");
        }).Task;
    }

    private void MuteAudioCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        _viewer.SetMuted(MuteAudioCheckBox.IsChecked == true);
    }

    private async void ClipboardTimer_Tick(object? sender, EventArgs e)
    {
        if (_workspaceOwner is { } owner && !ReferenceEquals(owner.ActiveSession, this)) return;
        if (_viewer.IsDemo) return;
        if (SyncClipboardCheckBox.IsChecked != true || (!_viewer.IsConnected && _host?.HasActiveSession != true))
        {
            return;
        }
        try
        {
            if (!System.Windows.Clipboard.ContainsText())
            {
                return;
            }
            var text = System.Windows.Clipboard.GetText();
            if (text.Length > 1_000_000 || string.Equals(text, _lastClipboardText, StringComparison.Ordinal))
            {
                return;
            }
            _lastClipboardText = text;
            if (_viewer.IsConnected && _viewer.GrantedPermissions.Clipboard)
            {
                await _viewer.SendClipboardTextAsync(text);
            }
            if (_host?.HasActiveSession == true && _host.CurrentPermissions.Clipboard)
            {
                await _host.SendClipboardTextAsync(text);
            }
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"No se pudo sincronizar el portapapeles: {exception.Message}";
        }
    }

    private void ApplyRemoteClipboard(string text)
    {
        if (SyncClipboardCheckBox.IsChecked != true)
        {
            return;
        }
        try
        {
            _lastClipboardText = text;
            System.Windows.Clipboard.SetText(text);
            StatusTextBlock.Text = "Texto del portapapeles recibido.";
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"No se pudo actualizar el portapapeles: {exception.Message}";
        }
    }

    private void ApplyDisplayList(DisplayListMessage list)
    {
        _updatingDisplayList = true;
        try
        {
            var monitorNumber = 0;
            var displays = list.Displays.Select(display => display with
            {
                Name = display.AllDisplays ? "Todas las pantallas"
                    : $"Pantalla {++monitorNumber}" + (display.Primary ? " (principal)" : "")
            }).ToArray();
            DisplayComboBox.ItemsSource = displays;
            DisplayComboBox.SelectedItem = displays.FirstOrDefault(display => display.Id == list.SelectedId) ?? displays.FirstOrDefault();
            DisplayComboBox.IsEnabled = list.Displays.Count > 1;
        }
        finally
        {
            _updatingDisplayList = false;
        }
    }

    private async void DisplayComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_updatingDisplayList || !_viewer.IsConnected || DisplayComboBox.SelectedItem is not DisplayInfo display)
        {
            return;
        }
        try
        {
            await _viewer.SelectDisplayAsync(display.Id);
            StatusTextBlock.Text = $"Mostrando {display.Name} · {display.Width}×{display.Height}.";
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"No se pudo cambiar de monitor: {exception.Message}";
        }
    }

    private PerformanceMode SelectedPerformanceMode =>
        PerformanceModeComboBox.SelectedItem is PerformanceModeOption option ? option.Mode : PerformanceMode.Responsive;

    private async void PerformanceModeComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var mode = SelectedPerformanceMode;
        _viewer.PreferredPerformanceMode = mode;
        PerformanceStatusTextBlock.Text = $"{GetPerformanceModeName(mode)} · ajuste automático activo";
        if (!_viewer.IsConnected)
        {
            return;
        }

        try
        {
            await _viewer.SetPerformanceModeAsync(mode);
            StatusTextBlock.Text = $"Perfil {GetPerformanceModeName(mode).ToLowerInvariant()} aplicado.";
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"No se pudo cambiar el perfil: {exception.Message}";
        }
    }

    private void ApplyPerformanceTelemetry(PerformanceTelemetryMessage telemetry)
    {
        if (!_viewer.IsDemo) return;
        var summary = $"{(_viewer.IsDemo ? "DEMO · cifras simuladas · " : string.Empty)}{GetPerformanceModeName(telemetry.Mode)} · {telemetry.TargetFramesPerSecond} FPS · {telemetry.RoundTripMilliseconds:0} ms · {telemetry.MaximumWidth}×{telemetry.MaximumHeight}";
        PerformanceStatusTextBlock.Text = summary;
        FullscreenPerformanceTextBlock.Text = summary;
    }

    private static string GetPerformanceModeName(PerformanceMode mode) => mode switch
    {
        PerformanceMode.Efficiency => "Ahorro de datos",
        PerformanceMode.Responsive => "Respuesta rápida",
        _ => "Equilibrado"
    };

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ExitFullscreenButton_Click(object sender, RoutedEventArgs e) => ExitFullscreen();

    private async void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var remoteHasFocus = ActiveSession is { } focused && (focused.RemoteSurface.IsKeyboardFocusWithin || focused.FullscreenRemoteSurface.IsKeyboardFocusWithin);
        if (!_sessionWindow && !remoteHasFocus && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Tab)
        {
            e.Handled = true; ActiveSession?.ExitFullscreen();
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1;
            SessionTabs.SelectedIndex = (SessionTabs.SelectedIndex + step + SessionTabs.Items.Count) % SessionTabs.Items.Count; return;
        }
        if (!_sessionWindow && !remoteHasFocus && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.W && ActiveSession is { } closeTarget)
        { e.Handled = true; await CloseSessionTabAsync(closeTarget); return; }
        if (!_sessionWindow && ActiveSession is { } session) { session.MainWindow_PreviewKeyDown(sender, e); return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.F11 && _viewer.IsConnected && _viewer.GrantedPermissions.ViewScreen)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
        else if (key == Key.Escape && _isFullscreen)
        {
            ExitFullscreen();
            e.Handled = true;
        }
    }

    private void ToggleFullscreen()
    {
        if (_isFullscreen)
        {
            ExitFullscreen();
            return;
        }
        if (!_viewer.IsConnected || !_viewer.GrantedPermissions.ViewScreen)
        {
            return;
        }

        var frameWindow = DialogOwner;
        _previousWindowStyle = frameWindow.WindowStyle;
        _previousWindowState = frameWindow.WindowState;
        _previousResizeMode = frameWindow.ResizeMode;
        _previousTopmost = frameWindow.Topmost;
        _isFullscreen = true;
        frameWindow.ShellRoot.RowDefinitions[0].Height = new GridLength(0);
        frameWindow.HeaderBrand.Visibility = frameWindow.HeaderControls.Visibility = Visibility.Collapsed;
        frameWindow.SetDashboardSidebarVisibility(false);
        System.Windows.Shell.WindowChrome.GetWindowChrome(frameWindow).CaptionHeight = 0;
        FullscreenRemoteImage.Source = RemoteImage.Source;
        FullscreenOverlay.Visibility = Visibility.Visible;
        frameWindow.WindowState = WindowState.Normal;
        frameWindow.WindowStyle = WindowStyle.None;
        frameWindow.ResizeMode = ResizeMode.NoResize;
        frameWindow.Topmost = false;
        frameWindow.WindowState = WindowState.Maximized;
        FullscreenRemoteSurface.Focus();
        StatusTextBlock.Text = "Pantalla completa activa. Pulsa Esc o F11 para salir.";
    }

    private void ExitFullscreen()
    {
        if (!_isFullscreen)
        {
            return;
        }

        Mouse.Capture(null);
        var frameWindow = DialogOwner;
        FullscreenOverlay.Visibility = Visibility.Collapsed;
        frameWindow.WindowState = WindowState.Normal;
        frameWindow.WindowStyle = _previousWindowStyle;
        frameWindow.ResizeMode = _previousResizeMode;
        frameWindow.Topmost = _previousTopmost;
        frameWindow.WindowState = _previousWindowState;
        _isFullscreen = false;
        frameWindow.ShellRoot.RowDefinitions[0].Height = new GridLength(44);
        frameWindow.HeaderBrand.Visibility = frameWindow.HeaderControls.Visibility = Visibility.Visible;
        frameWindow.SetDashboardSidebarVisibility(frameWindow._homeDashboard is not null && frameWindow._dashboardSidebarOpen);
        System.Windows.Shell.WindowChrome.GetWindowChrome(frameWindow).CaptionHeight = 44;
        if (_viewer.IsConnected)
        {
            RemoteSurface.Focus();
        }
    }

    private void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_recording is not null)
        {
            StopRecording();
            return;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Guardar grabación de la sesión",
            Filter = "Vídeo MJPEG AVI (*.avi)|*.avi",
            DefaultExt = ".avi",
            AddExtension = true,
            FileName = $"GallineroDesk-{DateTime.Now:yyyyMMdd-HHmmss}.avi",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(DialogOwner) != true)
        {
            return;
        }
        try
        {
            if (File.Exists(dialog.FileName))
            {
                File.Delete(dialog.FileName);
            }
            lock (_recordingGate)
            {
                _recording = new MjpegAviWriter(dialog.FileName, 10);
                _recordingPath = dialog.FileName;
            }
            RecordButton.Content = "Detener grabación";
            StatusTextBlock.Text = "Grabación MJPEG iniciada.";
        }
        catch (Exception exception)
        {
            ShowError($"No se pudo iniciar la grabación: {exception.Message}");
        }
    }

    private void StopRecording()
    {
        MjpegAviWriter? writer;
        string? path;
        lock (_recordingGate)
        {
            writer = _recording;
            path = _recordingPath;
            _recording = null;
            _recordingPath = null;
        }
        if (writer is null)
        {
            return;
        }
        try
        {
            var count = writer.FrameCount;
            writer.Dispose();
            StatusTextBlock.Text = $"Grabación guardada ({count:N0} fotogramas): {path}";
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"La grabación terminó con un error: {exception.Message}";
        }
        RecordButton.Content = "Grabar AVI";
    }

    private async void SendChatButton_Click(object sender, RoutedEventArgs e) => await SendChatAsync();

    private async void ChatInputTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SendChatAsync();
        }
    }

    private async Task SendChatAsync()
    {
        var text = ChatInputTextBox.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        try
        {
            if (_viewer.IsConnected)
            {
                await _viewer.SendChatAsync(text);
            }
            else if (_host?.HasActiveSession == true)
            {
                await _host.SendChatAsync(text);
            }
            else
            {
                ShowError("Conecta una sesión antes de usar el chat.");
                return;
            }
            ChatInputTextBox.Clear();
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"No se pudo enviar el mensaje: {exception.Message}";
        }
    }

    private void AppendChat(ChatMessage message)
    {
        PublishFloatingChat(message);
        ChatListBox.Items.Add($"[{message.SentAt.ToLocalTime():HH:mm:ss}] {message.Sender}: {message.Text}");
        ChatListBox.ScrollIntoView(ChatListBox.Items[^1]);
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        await AuthenticateAccountAsync(register: false);
    }

    private async void RegisterButton_Click(object sender, RoutedEventArgs e)
    {
        await AuthenticateAccountAsync(register: true);
    }

    private async Task AuthenticateAccountAsync(bool register)
    {
        if (!TryReadRelayUri(out var relayUri))
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(AccountUsernameTextBox.Text) || string.IsNullOrWhiteSpace(AccountPasswordBox.Password))
        {
            ShowError("Introduce el usuario y la contraseña.");
            return;
        }

        LoginButton.IsEnabled = false;
        RegisterButton.IsEnabled = false;
        AccountStatusTextBlock.Text = register ? "Creando cuenta…" : "Autenticando…";
        try
        {
            _accountSession = register
                ? await _accountClient.RegisterAsync(relayUri, AccountUsernameTextBox.Text.Trim(), AccountPasswordBox.Password, CancellationToken.None)
                : await _accountClient.LoginAsync(relayUri, AccountUsernameTextBox.Text.Trim(), AccountPasswordBox.Password, CancellationToken.None, AccountOtpTextBox.Text.Trim());
            _accountRelayUri = relayUri;
            AccountPasswordBox.Clear();
            AccountOtpTextBox.Clear();
            AccountStatusTextBlock.Text = $"Conectado como {_accountSession.Username}. Token válido hasta {_accountSession.ExpiresAt.LocalDateTime:g}.";
            LogoutButton.IsEnabled = true;
            RelayUrlTextBox.IsEnabled = false;
            AccountUsernameTextBox.IsEnabled = false;
            BeginTotpButton.IsEnabled = true;
            StatusTextBlock.Text = register ? "Cuenta creada e iniciada." : "Sesión de cuenta iniciada.";
        }
        catch (Exception exception)
        {
            ShowError($"No se pudo autenticar: {exception.Message}");
        }
        finally
        {
            LoginButton.IsEnabled = _accountSession is null;
            RegisterButton.IsEnabled = _accountSession is null;
        }
    }

    private async void BeginTotpButton_Click(object sender, RoutedEventArgs e)
    {
        if (_accountSession is null || _accountRelayUri is null)
        {
            return;
        }
        try
        {
            var enrollment = await _accountClient.BeginTotpEnrollmentAsync(_accountRelayUri, _accountSession.Token, CancellationToken.None);
            TotpSecretTextBox.Text = $"Clave: {enrollment.Secret}\nURI: {enrollment.OtpAuthUri}";
            ConfirmTotpButton.IsEnabled = true;
            AccountStatusTextBlock.Text = "Añade la clave a tu autenticador, escribe el código de seis dígitos y confirma.";
        }
        catch (Exception exception)
        {
            ShowError($"No se pudo iniciar la configuración 2FA: {exception.Message}");
        }
    }

    private async void ConfirmTotpButton_Click(object sender, RoutedEventArgs e)
    {
        if (_accountSession is null || _accountRelayUri is null || AccountOtpTextBox.Text.Trim().Length != 6)
        {
            ShowError("Introduce el código de seis dígitos de tu autenticador.");
            return;
        }
        try
        {
            await _accountClient.ConfirmTotpEnrollmentAsync(_accountRelayUri, _accountSession.Token, AccountOtpTextBox.Text.Trim(), CancellationToken.None);
            ConfirmTotpButton.IsEnabled = false;
            BeginTotpButton.IsEnabled = false;
            AccountOtpTextBox.Clear();
            AccountStatusTextBlock.Text = "2FA activado. Los siguientes inicios de sesión exigirán contraseña y código temporal.";
        }
        catch (Exception exception)
        {
            ShowError($"No se pudo confirmar 2FA: {exception.Message}");
        }
    }

    private async void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        var session = _accountSession;
        var relay = _accountRelayUri;
        _accountSession = null;
        _accountRelayUri = null;
        AccountStatusTextBlock.Text = "Sin autenticar";
        LogoutButton.IsEnabled = false;
        LoginButton.IsEnabled = true;
        RegisterButton.IsEnabled = true;
        RelayUrlTextBox.IsEnabled = true;
        AccountUsernameTextBox.IsEnabled = true;
        BeginTotpButton.IsEnabled = false;
        ConfirmTotpButton.IsEnabled = false;
        TotpSecretTextBox.Clear();
        StatusTextBlock.Text = "La sesión local de la cuenta se cerró.";
        if (session is not null && relay is not null)
        {
            try
            {
                await _accountClient.LogoutAsync(relay, session.Token, CancellationToken.None);
                StatusTextBlock.Text = "Sesión cerrada y token revocado en el relay.";
            }
            catch (Exception exception)
            {
                StatusTextBlock.Text = $"Sesión local cerrada; el relay no confirmó la revocación: {exception.Message}";
            }
        }
    }

    private bool TryGetAuthenticatedRelay(out Uri relayUri, out string token)
    {
        relayUri = _accountRelayUri!;
        token = _accountSession?.Token ?? string.Empty;
        if (_accountSession is null || _accountRelayUri is null || _accountSession.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            ShowError("Inicia sesión en la pestaña Cuenta y relay antes de usar Internet.");
            return false;
        }
        relayUri = _accountRelayUri;
        token = _accountSession.Token;
        return true;
    }

    private bool TryReadRelayUri(out Uri relayUri)
    {
        relayUri = null!;
        if (!Uri.TryCreate(RelayUrlTextBox.Text.Trim(), UriKind.Absolute, out var parsed))
        {
            ShowError("La URL del relay no es válida.");
            return false;
        }
        try
        {
            RelayConnector.EnsureSecureOrLoopback(parsed);
            relayUri = parsed;
            return true;
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
            return false;
        }
    }

    private void RemoteSurface_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var (surface, image) = GetRemoteInputContext(sender);
        if (!_viewer.IsConnected || !TryGetNormalizedPointer(e, surface, image, out var x, out var y))
        {
            return;
        }
        Interlocked.Exchange(ref _pendingPointerMove, new PointerCommand(x, y, PointerAction.Move));
        StartPointerMovePump();
    }

    private async void RemoteSurface_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var (surface, image) = GetRemoteInputContext(sender);
        if (!_viewer.IsConnected || !TryGetNormalizedPointer(e, surface, image, out var x, out var y))
        {
            return;
        }

        Interlocked.Exchange(ref _pendingPointerMove, null);
        surface.Focus();
        Mouse.Capture(surface);
        var action = e.ChangedButton switch
        {
            MouseButton.Left => PointerAction.LeftDown,
            MouseButton.Right => PointerAction.RightDown,
            MouseButton.Middle => PointerAction.MiddleDown,
            _ => PointerAction.Move
        };
        await SendPointerSafeAsync(new PointerCommand(x, y, action));
        e.Handled = true;
    }

    private async void RemoteSurface_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var (surface, image) = GetRemoteInputContext(sender);
        if (!_viewer.IsConnected || !TryGetNormalizedPointer(e, surface, image, out var x, out var y))
        {
            return;
        }

        Interlocked.Exchange(ref _pendingPointerMove, null);
        var action = e.ChangedButton switch
        {
            MouseButton.Left => PointerAction.LeftUp,
            MouseButton.Right => PointerAction.RightUp,
            MouseButton.Middle => PointerAction.MiddleUp,
            _ => PointerAction.Move
        };
        await SendPointerSafeAsync(new PointerCommand(x, y, action));
        if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released)
        {
            Mouse.Capture(null);
        }
        e.Handled = true;
    }

    private async void RemoteSurface_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var (surface, image) = GetRemoteInputContext(sender);
        if (_viewer.IsConnected && TryGetNormalizedPointer(e, surface, image, out var x, out var y))
        {
            await SendPointerSafeAsync(new PointerCommand(x, y, PointerAction.Wheel, e.Delta));
            e.Handled = true;
        }
    }

    private async void RemoteSurface_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_viewer.IsConnected || e.IsRepeat)
        {
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey > 0)
        {
            _pressedKeys.Add(virtualKey);
            await SendKeySafeAsync(new KeyCommand(virtualKey, true));
            e.Handled = true;
        }
    }

    private async void RemoteSurface_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_viewer.IsConnected)
        {
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey > 0)
        {
            _pressedKeys.Remove(virtualKey);
            await SendKeySafeAsync(new KeyCommand(virtualKey, false));
            e.Handled = true;
        }
    }

    private async void RemoteSurface_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        await ReleasePressedKeysAsync();
        try { await _viewer.ReleaseInputAsync(); } catch (Exception error) { StatusTextBlock.Text = error.Message; }
    }

    private (FrameworkElement Surface, System.Windows.Controls.Image Image) GetRemoteInputContext(object sender)
    {
        return ReferenceEquals(sender, FullscreenRemoteSurface)
            ? (FullscreenRemoteSurface, FullscreenRemoteImage)
            : (RemoteSurface, RemoteImage);
    }

    private static bool TryGetNormalizedPointer(System.Windows.Input.MouseEventArgs e, FrameworkElement surface, System.Windows.Controls.Image image, out double x, out double y)
        => TryMapRemotePoint(e.GetPosition(surface), surface, image, ReferenceEquals(Mouse.Captured, surface), out x, out y);

    private static bool TryMapRemotePoint(System.Windows.Point position, FrameworkElement surface, System.Windows.Controls.Image image, bool allowOutside, out double x, out double y)
    {
        x = 0;
        y = 0;
        var source = image.Source;
        if (source is null || source.Width <= 0 || source.Height <= 0 || image.ActualWidth <= 0 || image.ActualHeight <= 0 || surface.ActualWidth <= 0 || surface.ActualHeight <= 0)
        {
            return false;
        }

        var imageOrigin = image.TranslatePoint(new System.Windows.Point(0, 0), surface);
        var scale = image.Stretch == Stretch.None ? 1d : Math.Min(image.ActualWidth / source.Width, image.ActualHeight / source.Height);
        var displayWidth = source.Width * scale;
        var displayHeight = source.Height * scale;
        var offsetX = imageOrigin.X + (image.ActualWidth - displayWidth) / 2d;
        var offsetY = imageOrigin.Y + (image.ActualHeight - displayHeight) / 2d;
        if (!allowOutside && (position.X < offsetX || position.X > offsetX + displayWidth || position.Y < offsetY || position.Y > offsetY + displayHeight))
        {
            return false;
        }

        x = Math.Clamp((position.X - offsetX) / displayWidth, 0d, 1d);
        y = Math.Clamp((position.Y - offsetY) / displayHeight, 0d, 1d);
        return true;
    }

    private void StartPointerMovePump()
    {
        if (Interlocked.CompareExchange(ref _pointerMovePumpRunning, 1, 0) == 0)
        {
            _ = PumpPointerMovesAsync();
        }
    }

    private async Task PumpPointerMovesAsync()
    {
        try
        {
            while (_viewer.IsConnected)
            {
                var command = Interlocked.Exchange(ref _pendingPointerMove, null);
                if (command is null)
                {
                    break;
                }
                await SendPointerSafeAsync(command);
                await Task.Delay(12);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _pointerMovePumpRunning, 0);
            if (_pendingPointerMove is not null && _viewer.IsConnected)
            {
                StartPointerMovePump();
            }
        }
    }

    private async Task SendPointerSafeAsync(PointerCommand command)
    {
        try
        {
            await _viewer.SendPointerAsync(command);
            if (_workspaceOwner is not null) await _workspaceOwner.MirrorPointerAsync(this, command);
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"No se pudo enviar el puntero: {exception.Message}";
        }
    }

    private async Task SendKeySafeAsync(KeyCommand command)
    {
        try
        {
            await _viewer.SendKeyAsync(command);
            if (_workspaceOwner is not null) await _workspaceOwner.MirrorKeyAsync(this, command);
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"No se pudo enviar la tecla: {exception.Message}";
        }
    }

    private async Task ReleasePressedKeysAsync()
    {
        var keys = _pressedKeys.ToArray();
        _pressedKeys.Clear();
        foreach (var virtualKey in keys)
        {
            await SendKeySafeAsync(new KeyCommand(virtualKey, false));
        }
    }

    private ConnectionCredentials ReadViewerCredentials()
    {
        var invitation = string.IsNullOrWhiteSpace(ViewerInvitationTextBox.Text) ? null : ViewerInvitationTextBox.Text.Trim();
        var password = string.IsNullOrEmpty(ViewerUnattendedPasswordBox.Password) ? null : ViewerUnattendedPasswordBox.Password;
        if (password is not null) invitation = null;
        string? totp = null;
        return new ConnectionCredentials(invitation, password, totp, SessionPermissions.All);
    }

    private SessionPermissions ReadPermissionSettings() => new(
        PermissionScreenCheckBox.IsChecked == true,
        PermissionControlCheckBox.IsChecked == true,
        PermissionAudioCheckBox.IsChecked == true,
        PermissionClipboardCheckBox.IsChecked == true,
        PermissionFilesCheckBox.IsChecked == true,
        PermissionChatCheckBox.IsChecked == true,
        PermissionRestartCheckBox.IsChecked == true);

    private void ApplyStoredSettings()
    {
        RelayUrlTextBox.Text = _settings.RelayUrl;
        HostPortTextBox.Text = _settings.LocalPort.ToString();
        ShareAudioCheckBox.IsChecked = _settings.ShareAudio;
        var permissions = _settings.DefaultPermissions ?? SessionPermissions.All;
        PermissionScreenCheckBox.IsChecked = permissions.ViewScreen;
        PermissionControlCheckBox.IsChecked = permissions.ControlInput;
        PermissionAudioCheckBox.IsChecked = permissions.Audio;
        PermissionClipboardCheckBox.IsChecked = permissions.Clipboard;
        PermissionFilesCheckBox.IsChecked = permissions.Files;
        PermissionChatCheckBox.IsChecked = permissions.Chat;
        PermissionRestartCheckBox.IsChecked = permissions.Restart;
        StartWithWindowsCheckBox.IsChecked = StartupManager.IsEnabled;
        AutoStartLocalHostCheckBox.IsChecked = _settings.AvailableOnOpen;
        UpdateManifestTextBox.Text = _settings.UpdateManifestUrl;
        AutomaticUpdatesCheckBox.IsChecked = _settings.AutomaticUpdates;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_autoStartProcessed)
        {
            return;
        }
        _autoStartProcessed = true;
        if (_sessionWindow) return;
        var homeVerificationIndex = Array.IndexOf(Environment.GetCommandLineArgs(), "--home-verify");
        if (homeVerificationIndex >= 0)
        {
            await VerifyHomeDashboardAsync(Environment.GetCommandLineArgs().ElementAtOrDefault(homeVerificationIndex + 1) ?? "analysis-demo/home");
            return;
        }
        var displayVerificationIndex = Array.IndexOf(Environment.GetCommandLineArgs(), "--display-verify");
        if (displayVerificationIndex >= 0)
        {
            await VerifyDisplayPanelAsync(Environment.GetCommandLineArgs().ElementAtOrDefault(displayVerificationIndex + 1) ?? "analysis-demo/display");
            return;
        }
        var localVerificationIndex = Array.IndexOf(Environment.GetCommandLineArgs(), "--local-verify");
        if (localVerificationIndex >= 0)
        {
            await VerifyLocalUiAsync(Environment.GetCommandLineArgs().ElementAtOrDefault(localVerificationIndex + 1) ?? "analysis-local");
            return;
        }
        var verificationIndex = Array.IndexOf(Environment.GetCommandLineArgs(), "--demo-verify");
        if (verificationIndex >= 0)
        {
            await VerifyDemoUiAsync(Environment.GetCommandLineArgs().ElementAtOrDefault(verificationIndex + 1) ?? "analysis-demo");
            return;
        }
        if (DemoBuildInfo.AutoStart || Environment.GetCommandLineArgs().Contains("--demo", StringComparer.OrdinalIgnoreCase))
        {
            await StartDemoAsync();
            return;
        }
        if (_settings.AvailableOnOpen) await SetAvailabilityAsync(true, persist: false);
        else { AvailabilityTextBlock.Text = "Acceso pausado. Pulsa Reanudar acceso para estar disponible."; ToggleAvailabilityButton.Content = "Reanudar acceso"; }
        InitializeUpdates();
        if (UpdateService.IsInstalled && !_settings.BackgroundStartupConfigured)
        {
            try
            {
                StartupManager.SetEnabled(true);
                _settings.AutoStartWithWindows = true;
                _settings.BackgroundStartupConfigured = true;
                StartWithWindowsCheckBox.IsChecked = true;
                SettingsStore.Save(_settings);
            }
            catch (Exception error) { StatusTextBlock.Text = "No se pudo activar el inicio en segundo plano: " + error.Message; }
        }
        if (Environment.GetCommandLineArgs().Contains("--autostart")) Hide();
    }

    private void SavePermissionsButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.DefaultPermissions = ReadPermissionSettings();
        SettingsStore.Save(_settings);
        if (_host is not null)
        {
            _host.DefaultPermissions = _settings.DefaultPermissions;
        }
        StatusTextBlock.Text = $"Permisos Pro guardados: {_settings.DefaultPermissions.ToDisplayText()}.";
    }

    private void RefreshDeviceBook()
    {
        DeviceBookListBox.ItemsSource = DeviceBookStore.Load();
        RefreshSavedCards();
    }

    private void DeviceBookListBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        _selectedDevice = DeviceBookListBox.SelectedItem as DeviceBookEntry;
        if (_selectedDevice is null)
        {
            return;
        }
        DeviceAliasTextBox.Text = _selectedDevice.Alias;
        DeviceCodeTextBox.Text = _selectedDevice.Code;
        DeviceHostTextBox.Text = _selectedDevice.LocalHost;
        DevicePortTextBox.Text = _selectedDevice.LocalPort.ToString();
        DeviceRelayTextBox.Text = _selectedDevice.RelayUrl;
        DeviceFavoriteCheckBox.IsChecked = _selectedDevice.Favorite;
        DeviceGroupTextBox.Text = _selectedDevice.Group;
        DeviceMacTextBox.Text = _selectedDevice.MacAddress;
    }

    private void SaveDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsValidDeviceCode(DeviceCodeTextBox.Text) || !TryReadPort(DevicePortTextBox.Text, out var port))
        {
            ShowError("La libreta necesita un código de 9 dígitos y un puerto válido.");
            return;
        }
        var entry = _selectedDevice ?? new DeviceBookEntry();
        entry.Alias = DeviceAliasTextBox.Text.Trim();
        entry.Code = DeviceCodeTextBox.Text.Trim();
        entry.LocalHost = string.IsNullOrWhiteSpace(DeviceHostTextBox.Text) ? "127.0.0.1" : DeviceHostTextBox.Text.Trim();
        entry.LocalPort = port;
        entry.RelayUrl = DeviceRelayTextBox.Text.Trim();
        entry.Favorite = DeviceFavoriteCheckBox.IsChecked == true;
        entry.Group = string.IsNullOrWhiteSpace(DeviceGroupTextBox.Text) ? "General" : DeviceGroupTextBox.Text.Trim();
        entry.MacAddress = DeviceMacTextBox.Text.Trim();
        DeviceBookStore.Upsert(entry);
        _selectedDevice = entry;
        RefreshDeviceBook();
        StatusTextBlock.Text = "Equipo guardado en la libreta.";
    }

    private void UseDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        var entry = DeviceBookListBox.SelectedItem as DeviceBookEntry ?? _selectedDevice;
        if (entry is null)
        {
            ShowError("Selecciona primero un equipo de la libreta.");
            return;
        }
        ViewerCodeTextBox.Text = entry.Code;
        ViewerHostTextBox.Text = entry.LocalHost;
        ViewerPortTextBox.Text = entry.LocalPort.ToString();
        if (!string.IsNullOrWhiteSpace(entry.RelayUrl))
        {
            RelayUrlTextBox.Text = entry.RelayUrl;
        }
        StatusTextBlock.Text = $"Datos de {entry.Alias} cargados. Abre Conectar para iniciar la sesión.";
    }

    private void RemoveDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceBookListBox.SelectedItem is not DeviceBookEntry entry)
        {
            return;
        }
        if (System.Windows.MessageBox.Show(DialogOwner, $"¿Eliminar {entry.Alias} de la libreta?", "GallineroDesk", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        DeviceBookStore.Remove(entry.Id);
        _selectedDevice = null;
        RefreshDeviceBook();
        StatusTextBlock.Text = "Equipo eliminado de la libreta.";
    }

    private void RefreshHistory()
    {
        ConnectionHistoryListBox.ItemsSource = ConnectionHistoryStore.Load();
    }

    private void RecordOutgoingHistory(string peer, string route, string result, SessionPermissions? permissions)
    {
        ConnectionHistoryStore.Append(new ConnectionHistoryEntry(
            DateTimeOffset.UtcNow,
            "Saliente",
            string.IsNullOrWhiteSpace(peer) ? "Equipo desconocido" : peer,
            route,
            result,
            permissions?.ToDisplayText() ?? string.Empty));
        RefreshHistory();
    }

    private void RefreshHistoryButton_Click(object sender, RoutedEventArgs e) => RefreshHistory();

    private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show(DialogOwner, "¿Borrar todo el historial local de conexiones?", "GallineroDesk", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }
        ConnectionHistoryStore.Clear();
        RefreshHistory();
        StatusTextBlock.Text = "Historial local eliminado.";
    }

    private void CreateInvitationButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(InvitationMinutesTextBox.Text, out var minutes) || minutes is < 1 or > 10080)
        {
            ShowError("La invitación debe durar entre 1 y 10.080 minutos.");
            return;
        }
        var invitation = InvitationStore.Create(TimeSpan.FromMinutes(minutes));
        InvitationTokenTextBox.Text = invitation.Token;
        InvitationStatusTextBlock.Text = $"Válida para una conexión hasta {invitation.ExpiresAt.LocalDateTime:g}.";
        StatusTextBlock.Text = "Invitación temporal creada.";
    }

    private void CopyInvitationButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(InvitationTokenTextBox.Text))
        {
            System.Windows.Clipboard.SetText($"GallineroDesk\nCódigo: {PersistentDeviceIdentity.Code}\nInvitación: {InvitationTokenTextBox.Text}");
            StatusTextBlock.Text = "Invitación copiada. Compártela por un canal confiable.";
        }
    }

    private void RevokeInvitationsButton_Click(object sender, RoutedEventArgs e)
    {
        InvitationStore.RevokeAll();
        InvitationTokenTextBox.Clear();
        InvitationStatusTextBlock.Text = "No hay invitaciones activas.";
        StatusTextBlock.Text = "Todas las invitaciones fueron revocadas.";
    }

    private void RefreshUnattendedStatus()
    {
        UnattendedStatusTextBlock.Text = UnattendedAccessStore.IsEnabled ? UnattendedAccessStore.RequiresTotp ? "Activado · contraseña y código 2FA" : "Activado · acceso con contraseña, sin confirmación" : "Desactivado";
    }

    private void EnableUnattendedButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var requireTotp = false;
            var enrollment = UnattendedAccessStore.Enable(UnattendedPasswordBox.Password, requireTotp);
            UnattendedPasswordBox.Clear();
            UnattendedEnrollmentTextBox.Text = requireTotp ? $"Secreto: {enrollment.Secret}\nURI: {enrollment.OtpAuthUri}" : "Usa esta contraseña junto con el código del equipo. Los permisos definidos arriba siguen aplicándose.";
            RefreshUnattendedStatus();
            StatusTextBlock.Text = requireTotp ? "Acceso activado. Añade el secreto a tu autenticador." : "Contraseña guardada. Ya puedes entrar sin pedir aceptación.";
        }
        catch (Exception exception)
        {
            ShowError($"No se pudo activar el acceso desatendido: {exception.Message}");
        }
    }

    private void DisableUnattendedButton_Click(object sender, RoutedEventArgs e)
    {
        UnattendedAccessStore.Disable();
        UnattendedEnrollmentTextBox.Clear();
        RefreshUnattendedStatus();
        StatusTextBlock.Text = "Acceso desatendido desactivado.";
    }

    private void SaveStartupButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StartupManager.SetEnabled(StartWithWindowsCheckBox.IsChecked == true);
            _settings.AutoStartWithWindows = StartWithWindowsCheckBox.IsChecked == true;
            _settings.AutoStartLocalHost = AutoStartLocalHostCheckBox.IsChecked == true;
            _settings.AvailableOnOpen = AutoStartLocalHostCheckBox.IsChecked == true;
            _settings.LocalPort = TryReadPort(HostPortTextBox.Text, out var port) ? port : 49152;
            _settings.RelayUrl = RelayUrlTextBox.Text.Trim();
            _settings.ShareAudio = ShareAudioCheckBox.IsChecked == true;
            SettingsStore.Save(_settings);
            StatusTextBlock.Text = "Preferencias de inicio automático guardadas.";
        }
        catch (Exception exception)
        {
            ShowError($"No se pudo configurar el inicio automático: {exception.Message}");
        }
    }

    private async void RestartRemoteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewer.IsDemo)
        {
            RestartRemoteButton.IsEnabled = false;
            try { await _viewer.RestartDemoAsync(); }
            finally { RestartRemoteButton.IsEnabled = _viewer.IsConnected; }
            return;
        }
        if (_lastConnectionPlan is null || !_viewer.IsConnected)
        {
            return;
        }
        if (System.Windows.MessageBox.Show(DialogOwner,
                "Windows se reiniciará en el equipo remoto. GallineroDesk intentará reconectar durante 10 minutos cuando el usuario vuelva a iniciar sesión. ¿Continuar?",
                "Reiniciar equipo remoto", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            var response = await _viewer.SendSystemCommandAsync(RemoteSystemAction.Restart);
            if (!response.Accepted || string.IsNullOrWhiteSpace(response.ReconnectToken))
            {
                ShowError(response.Message);
                return;
            }
            var permissions = _lastConnectionPlan.Credentials.RequestedPermissions;
            var reconnectPlan = _lastConnectionPlan with
            {
                Credentials = new ConnectionCredentials(response.ReconnectToken, RequestedPermissions: permissions)
            };
            await _viewer.DisconnectAsync();
            _reconnectCancellation?.Cancel();
            _reconnectCancellation = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            _ = ReconnectLoopAsync(reconnectPlan, _reconnectCancellation.Token);
        }
        catch (Exception exception)
        {
            ShowError($"No se pudo programar el reinicio: {exception.Message}");
        }
    }

    private async Task ReconnectLoopAsync(ViewerConnectionPlan plan, CancellationToken cancellationToken)
    {
        SetViewerConnectButtons(false);
        RestartRemoteButton.IsEnabled = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                StatusTextBlock.Text = "Esperando que el equipo remoto vuelva a estar disponible…";
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                var response = plan.Relay
                    ? await _viewer.ConnectRelayAsync(plan.RelayUri!, null, plan.Code, plan.Credentials)
                    : plan.Discovered is not null
                        ? await _viewer.ConnectDiscoveredAsync(await LocalDiscovery.FindAsync(plan.Code, cancellationToken) ?? plan.Discovered, plan.Code, plan.Credentials, cancellationToken)
                        : await _viewer.ConnectAsync(plan.Host, plan.Port, plan.Code, plan.Credentials);
                if (!response.Accepted)
                {
                    continue;
                }
                _lastConnectionPlan = plan;
                ApplyConnectedViewer(response, plan.Relay ? "relay de Internet · reconectado" : "red local · reconectado");
                RecordOutgoingHistory(plan.Code, plan.Relay ? plan.RelayUri!.ToString() : $"{plan.Host}:{plan.Port}", "Reconectado tras reinicio", response.GrantedPermissions);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                await _viewer.DisconnectAsync();
            }
        }
        SetViewerConnectButtons(true);
        StatusTextBlock.Text = "No fue posible reconectar durante el tiempo establecido.";
    }

    private static bool TryReadPort(string text, out int port)
    {
        return int.TryParse(text, out port) && port is >= 1024 and <= 65535;
    }

    private static bool IsValidDeviceCode(string? code)
    {
        code = code?.Trim();
        return code is { Length: 9 } && code.All(char.IsDigit);
    }

    private static string FormatFingerprint(string fingerprint)
    {
        return string.Join(":", Enumerable.Range(0, fingerprint.Length / 2).Select(index => fingerprint.Substring(index * 2, 2)));
    }

    private void ShowError(string message)
    {
        StatusTextBlock.Text = message;
        System.Windows.MessageBox.Show(DialogOwner, message, "GallineroDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    protected override void OnClosed(EventArgs e)
    {
        _windowClosed = true;
        if (!_shutdownPrepared) _ = PrepareShutdownAsync();
        base.OnClosed(e);
    }
}
