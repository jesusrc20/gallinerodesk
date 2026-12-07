using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ReaRemote;
public partial class MainWindow
{
    private async Task VerifyWindowsExperienceAsync(string directory)
    {
        RequireDemo(GuideTab.Visibility == Visibility.Collapsed && MainRoot.ColumnDefinitions[0].Width.Value == 0 && SessionTabs.Items.Count == 1 && OverviewTab.IsSelected, "La guía o el sidebar siguen visibles, o Inicio no permanece como pestaña fija.");
        var book = new NetworkAddressBookWindow([], _ => Task.CompletedTask) { Owner = this };
        book.Show(); await Task.Delay(100); SaveVerificationWindow(book, Path.Combine(directory, "GallineroDesk-AddressBook.png")); book.Close();
        var permissionsDialog = new DevicePermissionsWindow(_settings.DefaultPermissions) { Owner = this };
        permissionsDialog.Show(); await Task.Delay(100); SaveVerificationWindow(permissionsDialog, Path.Combine(directory, "GallineroDesk-Permissions.png")); permissionsDialog.Close();
        OpenActionPanel("Preferencias", SectionOf(DisplayNameTextBox)); await Task.Delay(100);
        RequireDemo(Window.GetWindow(DisplayNameTextBox) == _actionWindows["Preferencias"], "La acción no abrió su panel independiente.");
        SaveVerificationWindow(_actionWindows["Preferencias"], Path.Combine(directory, "GallineroDesk-Preferences.png")); _actionWindows["Preferencias"].Close();
        ShowNetworkDiagnostics(); await Task.Delay(100); SaveVerificationWindow(_actionWindows["Red"], Path.Combine(directory, "GallineroDesk-NetworkStatus.png")); _actionWindows["Red"].Close();
        _networkDevices["123456789"] = (new("123456789", IPAddress.Parse("192.168.1.20"), 49152, new string('A', 64), "PC de Marcos", 3, true), Environment.TickCount64);
        _networkDevices["234567890"] = (new("234567890", IPAddress.Parse("192.168.1.21"), 49152, new string('B', 64), "PC de Andrés", 3, true, 2), Environment.TickCount64);
        _networkScanStatus = "2 equipos detectados · Selecciona uno para conectar · Se actualiza cada 15 segundos";
        foreach (var code in _networkDevices.Keys) _reachableDevices[code] = true;
        RefreshSavedCards(); NavigationTabs.SelectedItem = HomeTab; UpdateLayout();
        RequireDemo(_homeNetworkCards.Children.OfType<System.Windows.Controls.WrapPanel>().Any(panel => panel.Children.Count == 2), "Inicio no muestra las PCs desconocidas encontradas en la red.");
        SaveDemoView(Path.Combine(directory, "GallineroDesk-NetworkDevices.png"));
        _networkDevices.Clear(); _reachableDevices.Clear(); RefreshSavedCards();
        var identityTestPath = Path.Combine(directory, "verification-trust-" + Guid.NewGuid().ToString("N") + ".json");
        var identityTestStore = new HostTrustStore(identityTestPath); var previousFingerprint = new string('0', 64); var newFingerprint = new string('A', 64);
        identityTestStore.VerifyOrTrust("123456789", previousFingerprint);
        var recovery = new IdentityRecoveryWindow(new("123456789", previousFingerprint, newFingerprint), identityTestStore) { Owner = this };
        Exception? recoveryError = null;
        recovery.Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var confirm = (System.Windows.Controls.Button)recovery.FindName("ConfirmButton"); var proof = (System.Windows.Controls.TextBox)recovery.FindName("ProofText");
                RequireDemo(!confirm.IsEnabled, "La recuperación no exige verificar la identificación.");
                proof.Text = HostIdentityProof.Create("987654321", newFingerprint); RequireDemo(!confirm.IsEnabled, "La recuperación permite usar la identificación de otro código.");
                proof.Text = HostIdentityProof.Create("123456789", newFingerprint); RequireDemo(confirm.IsEnabled, "La identificación correcta no habilitó la recuperación.");
                SaveVerificationWindow(recovery, Path.Combine(directory, "GallineroDesk-IdentityRecovery.png"));
                confirm.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            }
            catch (Exception error) { recoveryError = error; recovery.Close(); }
        });
        var identityRecovered = recovery.ShowDialog() == true;
        if (recoveryError is not null) throw recoveryError;
        RequireDemo(identityRecovered && identityTestStore.GetFingerprint("123456789") == newFingerprint, "La ventana no actualizó la identidad verificada.");
        var requestWindow = CreateConnectionWindow(new("127.0.0.1", "Marcos", SessionPermissions.All, Code: "123456789", Fingerprint: new string('A', 64), PeerId: "verification"));
        requestWindow.Show(); await Task.Delay(100); SaveVerificationWindow(requestWindow, Path.Combine(directory, "GallineroDesk-ConnectionRequest.png"));
        RequireDemo(!((System.Windows.Controls.Button)requestWindow.FindName("SendFileButton")).IsEnabled && !((System.Windows.Controls.Button)requestWindow.FindName("SendChatButton")).IsEnabled, "La solicitud permitió archivos/chat antes de aceptar.");
        ((System.Windows.Controls.ComboBox)requestWindow.FindName("ProfileComboBox")).SelectedIndex = 1;
        ((System.Windows.Controls.Button)requestWindow.FindName("AcceptButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var decision = await requestWindow.Answer; RequireDemo(decision.Accepted && decision.Permissions.ViewScreen && !decision.Permissions.ControlInput && !decision.Permissions.Files, "El perfil solo visualizar concedió control o archivos.");
        requestWindow.SetActive(new("verification", "Marcos", "#2563EB", false, decision.Permissions, "123456789"));
        SaveVerificationWindow(requestWindow, Path.Combine(directory, "GallineroDesk-ConnectionActive.png")); requestWindow.Close();
        const string verificationPassword = "contraseña-solo-verificacion-local";
        var (verificationConfiguration, _) = UnattendedAccessStore.CreateConfiguration(verificationPassword, false);
        var verificationRegistration = PasswordAuthentication.Create(verificationConfiguration, PersistentDeviceIdentity.Code);
        var verificationCredentials = new ConnectionCredentials(UnattendedPassword: verificationPassword);
        await using var host = new RemoteHost(IPAddress.Loopback, testVideo: true)
        {
            EnableAudio = false, DisplayName = "Equipo de prueba", ClientCertificateAllowed = _ => true,
            ConsentRequested = _ => Task.FromResult(false), PasswordRegistrationProvider = () => verificationRegistration,
            DefaultPermissions = new(true, false, false, false, true, true)
        };
        await host.StartAsync(0);
        _viewer.PreferredVideoSettings = new(VideoCodec.H264, 15, 1280, 720, 2_000_000);
        var response = await _viewer.ConnectDiscoveredAsync(new(host.SessionCode, IPAddress.Loopback, host.Port, host.Fingerprint), host.SessionCode, verificationCredentials, CancellationToken.None);
        RequireDemo(response.Accepted, "No se autorizó la prueba visual de Windows.");
        var firstTabSession = new MainWindow(true) { _workspaceOwner = this, _lastThumbnailTime = Environment.TickCount64 };
        var secondTabSession = new MainWindow(true) { _workspaceOwner = this, _lastThumbnailTime = Environment.TickCount64 };
        try
        {
            AttachSessionTab(firstTabSession, host.SessionCode, "Marcos · prueba local");
            UpdateLayout(); SaveDemoView(Path.Combine(directory, "GallineroDesk-InlineConnect.png"));
            firstTabSession._viewer.PreferredVideoSettings = _viewer.PreferredVideoSettings;
            firstTabSession.ApplyConnectedViewer(await firstTabSession._viewer.ConnectDiscoveredAsync(new(host.SessionCode, IPAddress.Loopback, host.Port, host.Fingerprint), host.SessionCode, verificationCredentials, CancellationToken.None), "Prueba en pestaña");
            AttachSessionTab(secondTabSession, host.SessionCode, "Andrés · prueba local");
            secondTabSession._viewer.PreferredVideoSettings = _viewer.PreferredVideoSettings;
            secondTabSession.ApplyConnectedViewer(await secondTabSession._viewer.ConnectDiscoveredAsync(new(host.SessionCode, IPAddress.Loopback, host.Port, host.Fingerprint), host.SessionCode, verificationCredentials, CancellationToken.None), "Prueba en pestaña");
            await SyncSessionVisibilityAsync();
            for (var i = 0; i < 120 && secondTabSession.RemoteImage.Source is null; i++) await Task.Delay(50);
            RequireDemo(SessionTabs.Items.Count == 3 && !firstTabSession.IsVisible && !secondTabSession.IsVisible && firstTabSession._viewer.IsConnected && secondTabSession._viewer.IsConnected && secondTabSession.RemoteImage.Source is not null, "Las pestañas no mantienen sesiones independientes dentro de la ventana.");
            RequireDemo(ReferenceEquals(SessionTabs.Items[SessionTabs.Items.Count - 1], OverviewTab) &&
                _sessionTabs[firstTabSession].Tag is null && _sessionTabs[secondTabSession].Tag is null,
                "Nueva conexión no quedó después de las sesiones autorizadas.");
            RequireDemo(SidebarSessions.Children.Count == 2, "El panel no muestra las dos sesiones autorizadas.");
            SessionListToggle.IsChecked = false;
            UpdateSidebarNavigation();
            RequireDemo(SidebarSessions.Visibility == Visibility.Collapsed && secondTabSession._viewer.IsConnected, "Plegar el panel afectó la conexión.");
            SessionListToggle.IsChecked = true;
            UpdateSidebarNavigation();
            RequireDemo(Window.GetWindow(secondTabSession.RemoteSurface) == this, "La sesión está en una ventana superpuesta en lugar de la pestaña principal.");
            UpdateLayout(); SaveDemoView(Path.Combine(directory, "GallineroDesk-SessionTabs.png"));
            secondTabSession.ToggleFullscreen(); await Task.Delay(100); RequireDemo(secondTabSession._isFullscreen && ShellRoot.RowDefinitions[0].Height.Value == 0, "La pantalla completa de la pestaña no actúa sobre la ventana principal.");
            secondTabSession.ExitFullscreen();
            SessionTabs.SelectedItem = OverviewTab; await SyncSessionVisibilityAsync();
            RequireDemo(OverviewTab.IsSelected && firstTabSession._viewer.IsConnected && secondTabSession._viewer.IsConnected, "Volver a Inicio cerró conexiones en segundo plano.");
            await firstTabSession.PrepareShutdownAsync().WaitAsync(TimeSpan.FromSeconds(8));
            RequireDemo(firstTabSession._shutdownPrepared && !firstTabSession._viewer.IsConnected && secondTabSession._viewer.IsConnected, "El cierre con una sesión activa bloqueó el dispatcher o cerró otro participante.");
            await CloseSessionTabAsync(firstTabSession); RequireDemo(secondTabSession._viewer.IsConnected && SessionTabs.Items.Count == 2 && SessionTabs.Items.Contains(OverviewTab), "Cerrar una pestaña cerró otra sesión o quitó Inicio.");
        }
        finally { await CloseSessionTabAsync(firstTabSession); await CloseSessionTabAsync(secondTabSession); }
        RequireDemo(SessionTabs.Items.Count == 1 && OverviewTab.IsSelected, "Inicio no permaneció abierto al cerrar las conexiones.");
        ApplyConnectedViewer(response, "Prueba local"); NavigationTabs.SelectedItem = ConnectTab;
        for (var i = 0; i < 150 && _nativeBitmap is null; i++) await Task.Delay(50);
        RequireDemo(_nativeBitmap is not null, "El vídeo nativo no llegó a la interfaz WPF.");
        var previewCode = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000000, 999999999).ToString();
        while (File.Exists(Path.Combine(AppDataPaths.LocalData, "previews", previewCode + ".dat"))) previewCode = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000000, 999999999).ToString();
        try
        {
            var snapshot = _nativeBitmap!.CloneCurrentValue(); snapshot.Freeze(); await RecentPreviewStore.SaveAsync(previewCode, snapshot);
            var preview = RecentPreviewStore.Read(previewCode); RequireDemo(preview is not null && preview.PixelWidth <= 400 && preview.PixelHeight <= 225, "No guardó y recuperó la miniatura cifrada con el tamaño limitado.");
        }
        finally { RecentPreviewStore.Remove(previewCode); }
        UpdateLayout(); SaveDemoView(Path.Combine(directory, "GallineroDesk-Session.png"));
        ToggleFullscreen(); await Task.Delay(100); ShowViewerCursor(new("test", "Jesús", "#2563EB", .4, .3)); UpdateLayout();
        RequireDemo(_viewerCursors.ActualWidth > 600 && _viewerCursorVisuals.Count > 0, "La pantalla completa no mostró los punteros etiquetados.");
        SaveDemoView(Path.Combine(directory, "GallineroDesk-Session-Fullscreen.png")); ExitFullscreen();
        var browser = new FileBrowserWindow(_viewer, Path.Combine(directory, "incoming-test")); browser.Show(); await Task.Delay(250); SaveVerificationWindow(browser, Path.Combine(directory, "GallineroDesk-Files.png")); browser.Close();
        var video = new VideoSettingsWindow(_viewer, _settings.Video); video.Show(); await Task.Delay(100); SaveVerificationWindow(video, Path.Combine(directory, "GallineroDesk-VideoSettings.png")); video.Close();
        PublishFloatingChat(new("Marcos", "Los archivos ya llegaron. Puedes continuar con la instalación.", DateTimeOffset.Now, "test"));
        OpenFloatingChat(); await Task.Delay(100); SaveVerificationWindow(_floatingChat!, Path.Combine(directory, "GallineroDesk-Chat.png")); _floatingChat!.Hide();
        await _viewer.DisconnectAsync(); await Task.Delay(100);
        await _viewer.ConnectDiscoveredAsync(new(host.SessionCode, IPAddress.Loopback, host.Port, host.Fingerprint), host.SessionCode, verificationCredentials, CancellationToken.None);
        for (var i = 0; i < 150 && RemoteImage.Source is null; i++) await Task.Delay(50);
        RequireDemo(RemoteImage.Source is not null, "La reconexión al mismo tamaño dejó la pantalla vacía.");
        await _viewer.DisconnectAsync(); await host.StopAsync();
        NavigationTabs.SelectedItem = WorkspaceTab;
        _connectionCards.Children.Clear();
        var fixtures = new[] { new DeviceBookEntry { Alias = "Marcos", Code = "123456789", Favorite = true, Group = "Soporte", LastConnectedAt = DateTimeOffset.Now }, new DeviceBookEntry { Alias = "Andrés", Code = "234567890", Favorite = true, Group = "Oficina", LastConnectedAt = DateTimeOffset.Now.AddHours(-1) }, new DeviceBookEntry { Alias = "Jesús", Code = "345678901", Group = "Administración", LastConnectedAt = DateTimeOffset.Now.AddDays(-1) } };
        AddCardSection(_connectionCards, "Favoritos", fixtures.Where(d => d.Favorite).ToArray(), ""); AddCardSection(_connectionCards, "Conexiones recientes", fixtures, "");
        UpdateLayout(); SaveDemoView(Path.Combine(directory, "GallineroDesk-Recent-Favorites.png")); RefreshSavedCards();
    }
    private static void SaveVerificationWindow(Window window, string path)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var output = File.Create(path); encoder.Save(output);
    }
}
