using System.Diagnostics;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Brush = System.Windows.Media.Brush;
namespace ReaRemote;
public partial class MainWindow
{
    private readonly TextBlock _readinessTitle = new() { FontWeight = FontWeights.SemiBold, FontSize = 16 };
    private readonly TextBlock _readinessDetail = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), Foreground = System.Windows.Media.Brushes.DimGray };
    private readonly System.Windows.Shapes.Ellipse _readinessDot = new() { Width = 10, Height = 10, Margin = new Thickness(0, 5, 14, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly Dictionary<string, (bool Available, string Detail, long Checked)> _networkChecks = new();
    private DateTimeOffset? _lastExternalProbe;
    private FirewallReadiness? _firewall;
    private bool _probingNetwork;
    private FrameworkElement BuildReadinessPanel()
    {
        var root = new DockPanel(); root.Children.Add(_readinessDot);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(actions, Dock.Right); root.Children.Add(actions);
        ToggleAvailabilityButton.Margin = new Thickness(0, 0, 8, 0); actions.Children.Add(ToggleAvailabilityButton);
        var action = new Button { Content = "Revisar red", Style = (Style)FindResource("SecondaryButton") }; action.Click += NetworkStatus_Click; actions.Children.Add(action);
        var text = new StackPanel(); text.Children.Add(_readinessTitle); text.Children.Add(_readinessDetail); root.Children.Add(text);
        return new Border { Background = System.Windows.Media.Brushes.White, BorderBrush = (Brush)FindResource("CardBorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(18), Margin = new Thickness(0, 0, 0, 22), Child = root };
    }
    private void UpdateReadiness()
    {
        if (_sessionWindow || _settings is null) return;
        var ready = _host?.IsRunning == true && _localDiscovery?.IsRunning == true && NetworkReadiness.HasLocalNetwork;
        var verified = ready && (_host?.HasActiveSession == true || _lastExternalProbe > DateTimeOffset.UtcNow.AddMinutes(-2));
        _readinessTitle.Text = !NetworkReadiness.HasLocalNetwork ? "Sin conexión a una red local" : _host?.IsRunning != true ? "Acceso pausado" : _localDiscovery?.IsRunning != true ? "El descubrimiento necesita atención" : verified ? "Activo · recepción comprobada" : "Disponible localmente · red por comprobar";
        _readinessDetail.Text = !ready ? "Reanuda el acceso y comprueba Ethernet o Wi-Fi. Abre Revisar red para ver los detalles." : verified ? "Otra PC ha alcanzado este equipo. El acceso requiere contraseña o tu aceptación." : "El servicio está listo en esta PC. Otra computadora debe confirmar que puede alcanzarlo; un firewall o el aislamiento de red puede impedirlo.";
        if (ready && _firewall is { Profiles: var profiles } && (profiles & 4) != 0 && !verified) _readinessDetail.Text = "Hay un adaptador con perfil público. Comprueba qué red comparten las PCs; las reglas privadas no cubren conexiones por una red pública.";
        if (ready && _host is { BridgeConnections: > 0 } bridging) _readinessDetail.Text = $"Esta PC mantiene {bridging.BridgeConnections} enlace(s) entre equipos de tu red. Mantén GallineroDesk activo para conservar esas conexiones.";
        _readinessDot.Fill = !ready ? System.Windows.Media.Brushes.IndianRed : verified ? (Brush)FindResource("SuccessBrush") : System.Windows.Media.Brushes.DarkOrange;
        if (_homeDashboard is { } dashboard)
        {
            var status = verified ? "Activo" : ready ? "Revisar red" : "Sin acceso";
            dashboard.NetworkStatusButton.ToolTip = status + " · Estado y diagnóstico de recepción";
            System.Windows.Automation.AutomationProperties.SetName(dashboard.NetworkStatusButton, status);
            dashboard.NetworkStatusButton.Foreground = _readinessDot.Fill;
        }
        if (StatusTextBlock.Parent is DockPanel footer && footer.Children.OfType<System.Windows.Shapes.Ellipse>().FirstOrDefault() is { } dot) dot.Fill = _readinessDot.Fill;
    }
    private void ObserveNetworkProbe(string endpoint)
    {
        if (!IPEndPoint.TryParse(endpoint, out var peer) || IPAddress.IsLoopback(peer.Address) || SessionIdentity.GetLocalIpv4Addresses().Contains(peer.Address.ToString())) return;
        _lastExternalProbe = DateTimeOffset.UtcNow; UpdateReadiness();
    }
    private async Task ProbeNetworkDevicesAsync()
    {
        if (_probingNetwork || _sessionWindow || _localConnectionCancellation.IsCancellationRequested) return;
        _probingNetwork = true;
        try
        {
            _firewall ??= await Task.Run(NetworkReadiness.ReadFirewall);
            using var concurrency = new SemaphoreSlim(3);
            await Task.WhenAll(_networkDevices.Values.Select(d => d.Endpoint).Where(d => d.Version >= 4 && !_networkCodeConflicts.Contains(d.Code) && (!_networkChecks.TryGetValue(d.Code, out var check) || Environment.TickCount64 - check.Checked > 45_000)).Take(32).Select(async endpoint =>
            {
                await concurrency.WaitAsync(_localConnectionCancellation.Token);
                try
                {
                    var result = await NetworkReadiness.ProbeAsync(endpoint, _localConnectionCancellation.Token);
                    _networkChecks[endpoint.Code] = (true, "Descubrimiento y conexión TLS comprobados", Environment.TickCount64);
                    WakeTargetStore.Default.Remember(endpoint with { MacAddress = result.MacAddress });
                }
                catch (OperationCanceledException) when (_localConnectionCancellation.IsCancellationRequested) { }
                catch (Exception) { _networkChecks[endpoint.Code] = (false, "Se detectó por UDP, pero no completó la comprobación TLS. Revisa versión, firewall, equipos autorizados y disponibilidad en esa PC.", Environment.TickCount64); }
                finally { concurrency.Release(); }
            }));
            UpdateReadiness(); RefreshSavedCards();
        }
        catch (OperationCanceledException) when (_localConnectionCancellation.IsCancellationRequested) { }
        catch (Exception error) { StatusTextBlock.Text = "No se pudo completar el diagnóstico: " + error.Message; }
        finally { _probingNetwork = false; }
    }
    private void NetworkStatus_Click(object sender, RoutedEventArgs e) => ShowNetworkDiagnostics();
    private void ShowNetworkDiagnostics()
    {
        if (_actionWindows.TryGetValue("Red", out var previous)) { previous.Activate(); return; }
        var panel = new StackPanel { Margin = new Thickness(26) };
        panel.Children.Add(new TextBlock { Text = "Estado de conexión de esta PC", FontSize = 23, FontWeight = FontWeights.SemiBold });
        var report = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 18, 0, 18), LineHeight = 24 }; panel.Children.Add(report);
        var check = new Button { Content = "Volver a comprobar", Margin = new Thickness(0, 0, 0, 10) }; panel.Children.Add(check);
        var configure = new Button { Content = "Permitir GallineroDesk en red privada y dominio", Style = (Style)FindResource("SecondaryButton") }; panel.Children.Add(configure);
        panel.Children.Add(new TextBlock { Text = "La configuración solicita permiso de administrador de Windows. Solo habilita esta aplicación en la subred local, en perfiles privados o de dominio. No desactiva el firewall ni abre el router.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 18), Foreground = System.Windows.Media.Brushes.DimGray });
        panel.Children.Add(new TextBlock { Text = "Ethernet, Wi-Fi y conexión compartida: usa el código o elige un equipo. GallineroDesk selecciona acceso directo o un enlace local cifrado. Mantén actualizada y activa la PC que comunica ambas redes. Debe existir una ruta permitida hasta ella y hasta el destino.", TextWrapping = TextWrapping.Wrap });
        var dialog = new Window { Owner = this, Title = "Diagnóstico de red · GallineroDesk", Width = 700, Height = 580, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        void Render() { UpdateReadiness(); report.Text = $"{_readinessTitle.Text}\nRed local: {(NetworkReadiness.HasLocalNetwork ? "detectada" : "sin adaptador activo")}\nRecepción TCP: {(_host?.IsRunning == true ? "escuchando" : "pausada")}\nDescubrimiento UDP: {(_localDiscovery?.IsRunning == true ? "escuchando" : "detenido")}\nDirección local: {string.Join(", ", SessionIdentity.GetLocalIpv4Addresses())}\nFirewall: {(_firewall?.Error is not null ? "no se pudo consultar" : $"regla TCP {(_firewall?.TcpRule == true ? "detectada" : "sin confirmar")}, UDP {(_firewall?.UdpRule == true ? "detectada" : "sin confirmar")}")}\nPerfil de Windows: {(_firewall is null ? "comprobando" : NetworkReadiness.DescribeProfiles(_firewall.Profiles))}\nAcceso sin aceptación: {(UnattendedAccessStore.IsEnabled ? "contraseña configurada" : "configura una contraseña o acepta las solicitudes")}\nRecepción desde otra PC: {(_lastExternalProbe is { } seen ? seen.ToLocalTime().ToString("HH:mm:ss") : "todavía sin comprobar")}"; }
        check.Click += async (_, _) => { check.IsEnabled = false; try { _firewall = await Task.Run(NetworkReadiness.ReadFirewall); await RefreshDevicePresenceAsync(); Render(); } finally { check.IsEnabled = true; } };
        configure.Click += async (_, _) =>
        {
            configure.IsEnabled = false;
            try { using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--configure-private-network") { UseShellExecute = true, Verb = "runas" }); if (process is not null) { await process.WaitForExitAsync(); report.Text = process.ExitCode == 0 ? "Reglas configuradas. Comprobando…" : "Windows no pudo aplicar las reglas. Consulta al administrador de la red."; } _firewall = await Task.Run(NetworkReadiness.ReadFirewall); Render(); }
            catch (System.ComponentModel.Win32Exception) { report.Text = "Windows no autorizó el cambio. Puedes revisar las reglas con tu administrador."; }
            finally { configure.IsEnabled = true; }
        };
        _actionWindows["Red"] = dialog; dialog.Closed += (_, _) => _actionWindows.Remove("Red"); Render(); dialog.Show();
    }
    private async Task WakeDeviceAsync(string code)
    {
        var mac = WakeTargetStore.Default.FindMac(code) ?? DeviceBookStore.Load().FirstOrDefault(d => d.Code == code)?.MacAddress;
        if (!WakeTargetStore.ValidMac(mac)) { ToastWindow.Notify("Aún no se puede encender", "GallineroDesk debe detectar este equipo encendido una vez para recordar automáticamente los datos de encendido."); return; }
        try { await WakeOnLan.SendAsync(mac!); ToastWindow.Notify("Solicitud de encendido enviada", "No necesitas escribir la MAC. El equipo debe tener Wake-on-LAN habilitado en BIOS/UEFI y adaptador, con alimentación y red compatibles."); }
        catch (Exception error) { ToastWindow.Notify("No se pudo enviar el encendido", error.Message, error: true); }
    }
}
