using System.Configuration;
using System.Data;
using System.Windows;

namespace ReaRemote;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    private Mutex? _instance;
    private bool _ownsInstance;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (UpdateService.TryRunUpdateHelper(e.Args))
        {
            Shutdown();
            return;
        }
        if (UpdateService.IsInstalled)
        {
            _instance = new Mutex(true, "Local\\GallineroDesk-" + Environment.UserName, out var created);
            _ownsInstance = created;
            if (!created)
            {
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
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);
    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsInstance) _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}

