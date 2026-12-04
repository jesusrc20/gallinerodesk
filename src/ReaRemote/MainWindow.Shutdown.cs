using System.Windows;

namespace ReaRemote;

public partial class MainWindow
{
    private Task? _shutdownResources;
    private bool _shutdownPrepared;
    private bool _windowClosed;
    private bool _exitingApplication;

    private Task PrepareShutdownAsync() => _shutdownResources ??= PrepareShutdownCoreAsync();

    private void SaveSettingsForExit()
    {
        if (_sessionWindow || Environment.GetCommandLineArgs().Any(a => a.EndsWith("-verify", StringComparison.Ordinal))) return;
        _settings.RelayUrl = RelayUrlTextBox.Text.Trim();
        _settings.LocalPort = TryReadPort(HostPortTextBox.Text, out var port) ? port : _settings.LocalPort;
        _settings.ShareAudio = ShareAudioCheckBox.IsChecked == true;
        _settings.DefaultPermissions = ReadPermissionSettings();
        _settings.UpdateManifestUrl = UpdateManifestTextBox.Text.Trim();
        SettingsStore.Save(_settings);
    }

    private async Task PrepareShutdownCoreAsync()
    {
        // Leave the dispatcher running while readers and their UI callbacks
        // finish. Waiting synchronously from OnClosed deadlocks active sessions.
        _changingAvailability = true;
        _updatesCancellation.Cancel(); _updatesTimer?.Stop();
        _localConnectionCancellation.Cancel(); _reconnectCancellation?.Cancel(); _clipboardTimer.Stop();
        try { SaveSettingsForExit(); } catch (Exception) { }
        foreach (var child in _sessionWindows.ToArray())
        {
            child._exitApplication = true;
            await child.PrepareShutdownAsync();
        }
        try { StopRecording(); } catch (Exception) { }
        var discovery = _localDiscovery; _localDiscovery = null;
        var host = _host; _host = null;
        try { if (discovery is not null) await discovery.DisposeAsync(); } catch (Exception) { }
        try { await _viewer.DisposeAsync(); } catch (Exception) { }
        try { if (host is not null) await host.DisposeAsync(); } catch (Exception) { }
        _shutdownPrepared = true;
    }
}
