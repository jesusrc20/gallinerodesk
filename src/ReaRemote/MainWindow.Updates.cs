using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace ReaRemote;

public partial class MainWindow
{
    private readonly CancellationTokenSource _updatesCancellation = new();
    private DispatcherTimer? _updatesTimer;
    private DateTimeOffset _nextUpdateCheck;
    private bool _updatesInitialized;
    private bool _checkingUpdates;
    private bool _applyingUpdate;
    private bool _pendingUpdateIsAutomatic;
    private (UpdateManifest Manifest, string Path)? _pendingUpdate;

    private void InitializeUpdates()
    {
        _updatesInitialized = true;
        UpdateStatusTextBlock.Text = UpdateService.IsInstalled
            ? $"Versión instalada {UpdateService.DisplayVersion}. Las actualizaciones se aplican cuando el equipo está libre."
            : $"Versión {UpdateService.DisplayVersion}. La búsqueda automática se activa en la aplicación instalada.";
        if (!UpdateService.IsInstalled) return;
        _nextUpdateCheck = DateTimeOffset.UtcNow.AddSeconds(3);
        _updatesTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _updatesTimer.Tick += async (_, _) =>
        {
            if (_applyingUpdate || _checkingUpdates) return;
            try
            {
                if (_pendingUpdate is not null && (!_pendingUpdateIsAutomatic || _settings.AutomaticUpdates))
                    await TryApplyPendingUpdateAsync();
                else if (_settings.AutomaticUpdates && DateTimeOffset.UtcNow >= _nextUpdateCheck)
                    await CheckForUpdatesAsync(automatic: true);
            }
            catch (OperationCanceledException) when (_updatesCancellation.IsCancellationRequested) { }
            catch (Exception exception) { UpdateStatusTextBlock.Text = exception.Message; }
        };
        _updatesTimer.Start();
        if (_settings.AutomaticUpdates) _ = CheckForUpdatesAsync(automatic: true);
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(automatic: false);

    private async Task CheckForUpdatesAsync(bool automatic)
    {
        if (_checkingUpdates || _applyingUpdate || _updatesCancellation.IsCancellationRequested) return;
        _checkingUpdates = true;
        CheckUpdatesButton.IsEnabled = false;
        _nextUpdateCheck = DateTimeOffset.UtcNow.AddHours(6);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_updatesCancellation.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(8));
        try
        {
            _settings.UpdateManifestUrl = UpdateManifestTextBox.Text.Trim();
            SettingsStore.Save(_settings);
            UpdateStatusTextBlock.Text = "Buscando nuevas versiones en GitHub…";
            var result = await UpdateService.CheckAsync(_settings.UpdateManifestUrl, timeout.Token);
            UpdateStatusTextBlock.Text = result.Message;
            if (!result.UpdateAvailable || result.Manifest is null) return;
            if (automatic && !_settings.AutomaticUpdates) return;
            var progress = new Progress<int>(percent =>
            {
                if (!_updatesCancellation.IsCancellationRequested)
                    UpdateStatusTextBlock.Text = $"Descargando GallineroDesk {result.AvailableVersion!.ToString(3)}… {percent}%";
            });
            var package = await UpdateService.DownloadAsync(result.Manifest, timeout.Token, progress);
            if (_updatesCancellation.IsCancellationRequested) return;
            _pendingUpdate = (result.Manifest, package);
            _pendingUpdateIsAutomatic = automatic;
            UpdateStatusTextBlock.Text = "Actualización descargada y verificada. Se aplicará cuando no estés compartiendo ni conectado a otro equipo.";
            if (!automatic) await TryApplyPendingUpdateAsync();
        }
        catch (OperationCanceledException) when (_updatesCancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _nextUpdateCheck = DateTimeOffset.UtcNow.AddMinutes(15);
            UpdateStatusTextBlock.Text = exception is OperationCanceledException
                ? "No se completó la consulta. Se volverá a intentar automáticamente."
                : exception.Message;
            if (!automatic && exception is not OperationCanceledException) ShowError("No se pudo actualizar: " + exception.Message);
        }
        finally
        {
            _checkingUpdates = false;
            if (!_updatesCancellation.IsCancellationRequested) CheckUpdatesButton.IsEnabled = true;
        }
    }

    private Task TryApplyPendingUpdateAsync()
    {
        if (_pendingUpdate is not { } pending || _applyingUpdate || _updatesCancellation.IsCancellationRequested) return Task.CompletedTask;
        if (!UpdateService.CanApply(_viewer.IsConnected || _startingDemo, _host is not null, _recording is not null,
                _reconnectCancellation is { IsCancellationRequested: false })) return Task.CompletedTask;
        _applyingUpdate = true;
        try
        {
            UpdateService.VerifyHash(pending.Path, pending.Manifest.Sha256);
            var target = Environment.ProcessPath ?? throw new IOException("No se encontró la aplicación instalada.");
            UpdateStatusTextBlock.Text = "Aplicando actualización. GallineroDesk se abrirá de nuevo en unos segundos…";
            UpdateService.StartInstaller(pending.Path, target, pending.Manifest.Sha256);
            System.Windows.Application.Current.Shutdown();
        }
        catch
        {
            _applyingUpdate = false;
            _pendingUpdate = null;
            throw;
        }
        return Task.CompletedTask;
    }

    private void AutomaticUpdatesCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_updatesInitialized) return;
        _settings.AutomaticUpdates = AutomaticUpdatesCheckBox.IsChecked == true;
        SettingsStore.Save(_settings);
        if (_settings.AutomaticUpdates) _nextUpdateCheck = DateTimeOffset.MinValue;
        UpdateStatusTextBlock.Text = _settings.AutomaticUpdates
            ? "Actualizaciones automáticas activadas. Se comprobarán al abrir y cada seis horas."
            : "Actualizaciones automáticas desactivadas. Puedes buscarlas manualmente.";
    }

    private async void ReconnectGitHubButton_Click(object sender, RoutedEventArgs e)
    {
        ReconnectGitHubButton.IsEnabled = false;
        try
        {
            UpdateStatusTextBlock.Text = "Buscando la sesión de GitHub de esta PC…";
            if (!await GitHubUpdateCredentials.ImportAsync(_updatesCancellation.Token))
            {
                UpdateStatusTextBlock.Text = "Inicia sesión con Git Credential Manager o GitHub CLI en esta PC y vuelve a intentarlo.";
                return;
            }
            await CheckForUpdatesAsync(automatic: false);
        }
        catch (OperationCanceledException) when (_updatesCancellation.IsCancellationRequested) { }
        catch (Exception exception) { UpdateStatusTextBlock.Text = exception.Message; }
        finally { if (!_updatesCancellation.IsCancellationRequested) ReconnectGitHubButton.IsEnabled = true; }
    }
}
