using System.Net.Sockets;
using System.Windows;
using System.Windows.Input;

namespace ReaRemote;

public partial class MainWindow
{
    private LocalDiscoveryResponder? _localDiscovery;
    private readonly CancellationTokenSource _localConnectionCancellation = new();
    private bool _changingAvailability;
    private bool _connectingByCode;
    private bool _localVerification;
    private LocalDeviceEndpoint? _selectedDiscoveredEndpoint;

    private async Task SetAvailabilityAsync(bool available, bool persist = true)
    {
        if (_changingAvailability || _applyingUpdate) return;
        _changingAvailability = true;
        ToggleAvailabilityButton.IsEnabled = false;
        try
        {
            if (available)
            {
                if (_host?.IsRunning != true)
                {
                    var preferredPort = _localVerification ? 0 : TryReadPort(HostPortTextBox.Text, out var configured) ? configured : 49152;
                    for (var attempt = 0; attempt < 12; attempt++)
                    {
                        var host = CreateHost(_localVerification ? System.Net.IPAddress.Loopback : null);
                        try
                        {
                            await host.StartAsync(attempt < 11 && preferredPort + attempt <= 65535 ? preferredPort + attempt : 0);
                            _host = host;
                            break;
                        }
                        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.AddressAlreadyInUse)
                        {
                            await host.DisposeAsync();
                            if (attempt == 11) throw;
                        }
                        catch { await host.DisposeAsync(); throw; }
                    }
                    var active = _host ?? throw new InvalidOperationException("No se pudo iniciar la conexión local.");
                    StartLocalDiscovery(active);
                    HostPortTextBox.Text = active.Port.ToString();
                    ApplyStartedHost(string.Join("   ·   ", SessionIdentity.GetLocalIpv4Addresses().Select(address => $"{address}:{active.Port}")));
                    SetHostStartButtons(false);
                    SetHostBanner(false, "Disponible en esta red", "Comparte tu código. La contraseña configurada o tu aceptación autorizan el acceso.");
                }
                AvailabilityTextBlock.Text = "Disponible en la red local. Nadie puede ver tu pantalla sin tu autorización.";
                StatusTextBlock.Text = "Disponible en la red local por código.";
                ToggleAvailabilityButton.Content = "Pausar acceso";
            }
            else
            {
                _lastExternalProbe = null;
                await StopHostAsync();
                AvailabilityTextBlock.Text = "Acceso pausado. Puedes conectarte a otro equipo o reanudar cuando quieras.";
                ToggleAvailabilityButton.Content = "Reanudar acceso";
            }
            _settings.AvailableOnOpen = available;
            AutoStartLocalHostCheckBox.IsChecked = available;
            if (persist) SettingsStore.Save(_settings);
            UpdateReadiness();
        }
        catch (Exception exception)
        {
            await StopHostAsync();
            ToggleAvailabilityButton.Content = "Reintentar acceso";
            AvailabilityTextBlock.Text = "No se pudo activar el acceso local: " + exception.Message;
            StatusTextBlock.Text = AvailabilityTextBlock.Text;
        }
        finally
        {
            _changingAvailability = false;
            ToggleAvailabilityButton.IsEnabled = true;
        }
    }

    private void StartLocalDiscovery(RemoteHost active)
    {
        _localDiscovery = new LocalDiscoveryResponder(active.SessionCode, active.Port, active.Fingerprint,
            _localVerification ? new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0) : null,
            () => _settings.DisplayName, () => UnattendedAccessStore.IsEnabled, () => active.Participants.Count);
        active.LocalDirectoryProvider = _localDiscovery.GetNeighborsAsync;
        active.LocalBridgeResolver = _localDiscovery.ResolveBridgeTargetAsync;
    }

    private async Task RepairLocalDiscoveryAsync()
    {
        if (_changingAvailability || _applyingUpdate || _sessionWindow || _localVerification || _host is not { IsRunning: true } active || _localDiscovery?.IsRunning == true) return;
        _changingAvailability = true;
        try
        {
            var stopped = _localDiscovery; _localDiscovery = null;
            if (stopped is not null) { try { await stopped.DisposeAsync(); } catch (Exception) { /* Observe the failed receiver before replacing it. */ } }
            if (ReferenceEquals(_host, active) && active.IsRunning) StartLocalDiscovery(active);
        }
        catch (Exception error) { StatusTextBlock.Text = "No se pudo reanudar el descubrimiento: " + error.Message; }
        finally { _changingAvailability = false; UpdateReadiness(); }
    }

    private async void ToggleAvailabilityButton_Click(object sender, RoutedEventArgs e) => await SetAvailabilityAsync(_host is null);

    private async void QuickConnectButton_Click(object sender, RoutedEventArgs e) => await ConnectByCodeAsync(QuickConnectCodeTextBox.Text);

    private async void QuickConnectCodeTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await ConnectByCodeAsync(QuickConnectCodeTextBox.Text);
    }

    private async Task ConnectByCodeAsync(string value)
    {
        if (_connectingByCode || _viewer.IsConnected || _applyingUpdate) return;
        var code = string.Concat(value.Where(character => character is not (' ' or '-')));
        if (!LocalDiscovery.ValidCode(code)) { ShowConnectionStatus("Escribe el código de nueve dígitos del otro equipo."); return; }
        if (code == PersistentDeviceIdentity.Code) { ShowConnectionStatus("Ese es tu código. Escribe el código de la otra computadora."); return; }
        if (!_sessionWindow && !Environment.GetCommandLineArgs().Contains("--local-verify")) { await OpenSessionWindowAsync(code, promptForCredentials: true); return; }
        _connectingByCode = true;
        _identityConflict = null;
        SetViewerConnectButtons(false);
        try
        {
            ViewerCodeTextBox.Text = code;
            QuickConnectCodeTextBox.Text = code;
            ShowConnectionStatus("Buscando el equipo en la red local…");
            var endpoint = _selectedDiscoveredEndpoint is { } selected && selected.Code == code ? selected : await LocalDiscovery.FindAsync(code, _localConnectionCancellation.Token);
            if (endpoint is null && DeviceBookStore.Load().FirstOrDefault(d => d.Code == code) is { } saved && System.Net.IPAddress.TryParse(saved.LocalHost, out var savedAddress) && (LocalDiscovery.IsLocalAddress(savedAddress) || LocalDiscovery.IsPrivateAddress(savedAddress)) && TrustedDeviceStore.GetFingerprint(code) is { } pinned)
            {
                endpoint = new(code, savedAddress, saved.LocalPort, pinned, saved.Alias);
                ShowConnectionStatus("La búsqueda no respondió. Intentando la última dirección local con la identidad verificada…");
            }
            if (endpoint is null)
            {
                ShowConnectionStatus("No se encontró el equipo. Comprueba que esté activo y actualizado. Si usas Wi-Fi compartido, actualiza también GallineroDesk en la PC que comparte la conexión. Usa Revisar disponibilidad de red para comprobar acceso y firewall.");
                return;
            }
            ShowConnectionStatus("Equipo encontrado. Verificando contraseña o solicitando autorización…");
            _viewer.PreferredPerformanceMode = SelectedPerformanceMode;
            var credentials = !string.IsNullOrEmpty(QuickConnectionPasswordBox.Password)
                ? new ConnectionCredentials(UnattendedPassword: QuickConnectionPasswordBox.Password, RequestedPermissions: SessionPermissions.All)
                : ReadViewerCredentials();
            var response = await _viewer.ConnectDiscoveredAsync(endpoint, code, credentials, _localConnectionCancellation.Token);
            if (!response.Accepted) { ShowConnectionStatus(response.Message); return; }
            if (_rememberConnection.IsChecked == true && !string.IsNullOrEmpty(credentials.UnattendedPassword)) ConnectionSecretStore.Save(code, credentials.UnattendedPassword);
            if (WakeTargetStore.ValidMac(_viewer.MacAddress)) WakeTargetStore.Default.Remember(endpoint with { MacAddress = _viewer.MacAddress, Fingerprint = _viewer.HostTrust.GetFingerprint(code) ?? endpoint.Fingerprint }, authenticated: true);
            ViewerHostTextBox.Text = endpoint.Address.ToString();
            ViewerPortTextBox.Text = endpoint.Port.ToString();
            RememberConnectedDevice(code);
            _lastConnectionPlan = new ViewerConnectionPlan(false, null, endpoint.Address.ToString(), endpoint.Port, code, credentials, endpoint);
            RecordOutgoingHistory(code, "Red local · por código", "Conectado", response.GrantedPermissions);
            NavigationTabs.SelectedItem = ConnectTab;
            ApplyConnectedViewer(response, "red local · código único");
            ShowConnectionStatus("Conectado al equipo " + code + (_viewer.UsingLocalBridge ? " mediante enlace local cifrado." : "."));
            ViewerUnattendedPasswordBox.Clear(); QuickConnectionPasswordBox.Clear();
            if (_workspaceOwner is { } owner) await owner.SyncSessionVisibilityAsync();
        }
        catch (OperationCanceledException) when (_localConnectionCancellation.IsCancellationRequested) { }
        catch (HostIdentityChangedException conflict)
        {
            _identityConflict = conflict;
            ShowConnectionStatus(conflict.Message);
        }
        catch (Exception exception) { ShowConnectionStatus("No se pudo conectar: " + exception.Message); }
        finally
        {
            _connectingByCode = false;
            if (!_localConnectionCancellation.IsCancellationRequested) SetViewerConnectButtons(!_viewer.IsConnected);
        }
    }

    private void ShowConnectionStatus(string message)
    {
        QuickConnectionStatusTextBlock.Text = message;
        if (_homeDashboard is not null) QuickConnectionStatusTextBlock.Visibility = string.IsNullOrWhiteSpace(message) ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
        StatusTextBlock.Text = message;
    }
}
