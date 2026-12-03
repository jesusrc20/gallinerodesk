using System.Diagnostics;
using System.IO;

namespace ReaRemote;

internal sealed class BackgroundSupervisor : IDisposable
{
    private readonly EventWaitHandle _normalExit;
    private BackgroundSupervisor(EventWaitHandle normalExit) => _normalExit = normalExit;
    public static BackgroundSupervisor? Start()
    {
        try
        {
            var name = "Local\\GallineroDesk.Exit-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N");
            var signal = new EventWaitHandle(false, EventResetMode.ManualReset, name);
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            info.ArgumentList.Add("--watchdog"); info.ArgumentList.Add(Environment.ProcessId.ToString()); info.ArgumentList.Add(name);
            using var process = Process.Start(info);
            return new BackgroundSupervisor(signal);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { return null; }
    }
    public static bool TryRunWorker(string[] args)
    {
        if (args.FirstOrDefault() != "--watchdog") return false;
        if (args.Length != 3 || !int.TryParse(args[1], out var parentId) || !args[2].StartsWith("Local\\GallineroDesk.Exit-" + parentId + "-", StringComparison.Ordinal)) return true;
        try
        {
            using var normal = EventWaitHandle.OpenExisting(args[2]);
            using var parent = Process.GetProcessById(parentId);
            if (!string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return true;
            parent.WaitForExit();
            if (normal.WaitOne(0)) return true;
            // Give Windows shutdown and the update helper time to signal a
            // normal exit. Never supervise another executable or run commands.
            if (normal.WaitOne(TimeSpan.FromSeconds(3))) return true;
            var crashFile = Path.Combine(AppDataPaths.LocalData, "last-crash-restart.txt");
            if (File.Exists(crashFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(crashFile) < TimeSpan.FromMinutes(1)) return true;
            Directory.CreateDirectory(AppDataPaths.LocalData); File.WriteAllText(crashFile, DateTimeOffset.UtcNow.ToString("O"));
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            info.ArgumentList.Add("--autostart");
            using var restarted = Process.Start(info);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or WaitHandleCannotBeOpenedException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or IOException) { }
        return true;
    }
    public void Dispose() { _normalExit.Set(); _normalExit.Dispose(); }
}
