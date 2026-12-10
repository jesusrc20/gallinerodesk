using System.Windows.Threading;
using System.Windows;

namespace ReaRemote;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    private Mutex? _instance;
    private bool _ownsInstance;
    private EventWaitHandle? _activationEvent;
    private RegisteredWaitHandle? _activationWait;
    private BackgroundSupervisor? _supervisor;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (NetworkReadiness.TryRunConfiguration(e.Args)) { Shutdown(Environment.ExitCode); return; }
        if (UpdateService.TryRunUpdateHelper(e.Args))
        {
            Shutdown();
            return;
        }
        if (BackgroundSupervisor.TryRunWorker(e.Args)) { Shutdown(); return; }
        if (UpdateService.IsInstalled)
        {
            _instance = new Mutex(true, "Local\\GallineroDesk-" + Environment.UserName, out var created);
            _ownsInstance = created;
            if (!created)
            {
                try { using var signal = EventWaitHandle.OpenExisting("Local\\GallineroDesk.Activate-" + Environment.UserName); signal.Set(); }
                catch (WaitHandleCannotBeOpenedException) { }
                foreach (var process in System.Diagnostics.Process.GetProcessesByName("GallineroDesk"))
                {
                    try
                    {
                        if (process.Id != Environment.ProcessId && process.MainWindowHandle != IntPtr.Zero && process.MainModule?.FileName == Environment.ProcessPath)
                        {
                            ShowWindow(process.MainWindowHandle, 9);
                            SetForegroundWindow(process.MainWindowHandle);
                            break;
                        }
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                    finally { process.Dispose(); }
                }
                Shutdown();
                return;
            }
        }
        StartupWindow? splash = null;
        if (!e.Args.Any(argument => argument.EndsWith("-verify", StringComparison.Ordinal)))
        {
            splash = new StartupWindow(SettingsStore.Load().Appearance);
            splash.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        var window = new MainWindow();
        MainWindow = window;
        if (UpdateService.IsInstalled)
        {
            _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\GallineroDesk.Activate-" + Environment.UserName);
            _activationWait = ThreadPool.RegisterWaitForSingleObject(_activationEvent, (_, _) => Dispatcher.BeginInvoke(window.RestoreMainWindow), null, Timeout.Infinite, false);
            if (SettingsStore.Load().RecoverAfterCrash) _supervisor = BackgroundSupervisor.Start();
        }
        window.Show();
        splash?.Close();
        if (UpdateService.IsInstalled)
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            _ = Task.Run(() =>
            {
                try { DesktopShortcut.Refresh(desktop, UpdateService.InstalledExecutable, System.IO.Path.Combine(AppDataPaths.LocalData, "icons")); }
                catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or
                    System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                    System.Diagnostics.Trace.TraceWarning("No se pudo actualizar el acceso directo de Remoto: {0}", error.Message);
                }
            });
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);
    protected override void OnExit(ExitEventArgs e)
    {
        _supervisor?.Dispose();
        _activationWait?.Unregister(null);
        _activationEvent?.Dispose();
        if (_ownsInstance) _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
