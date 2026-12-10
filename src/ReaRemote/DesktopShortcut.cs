using System.IO;
using System.Runtime.InteropServices;

namespace ReaRemote;

internal static class DesktopShortcut
{
    internal static void Refresh(string desktop, string executable)
    {
        if (!Directory.Exists(desktop)) return;
        var legacy = Path.Combine(desktop, "GallineroDesk.lnk");
        var current = Path.Combine(desktop, "Remoto.lnk");
        if (!File.Exists(legacy) && !File.Exists(current)) return;

        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null || Activator.CreateInstance(shellType) is not { } shell) return;

        try
        {
            dynamic wsh = shell;
            var legacyMatches = File.Exists(legacy) && PointsTo(wsh.CreateShortcut(legacy), executable);
            if (File.Exists(current))
            {
                object shortcut = wsh.CreateShortcut(current);
                if (!PointsTo(shortcut, executable, release: false))
                {
                    Marshal.ReleaseComObject(shortcut);
                    return;
                }
                try { SaveIcon(shortcut, executable); }
                finally { Marshal.ReleaseComObject(shortcut); }
            }
            else if (legacyMatches)
            {
                object shortcut = wsh.CreateShortcut(legacy);
                object renamed = wsh.CreateShortcut(current);
                try
                {
                    dynamic original = shortcut;
                    dynamic updated = renamed;
                    updated.TargetPath = original.TargetPath;
                    updated.Arguments = original.Arguments;
                    updated.WorkingDirectory = original.WorkingDirectory;
                    updated.WindowStyle = original.WindowStyle;
                    updated.Hotkey = original.Hotkey;
                    SaveIcon(renamed, executable);
                }
                finally
                {
                    Marshal.ReleaseComObject(renamed);
                    Marshal.ReleaseComObject(shortcut);
                }
            }
            if (legacyMatches && File.Exists(current)) File.Delete(legacy);
        }
        finally { Marshal.ReleaseComObject(shell); }
    }

    private static bool PointsTo(object shortcut, string executable, bool release = true)
    {
        try { return string.Equals((string)((dynamic)shortcut).TargetPath, executable, StringComparison.OrdinalIgnoreCase); }
        finally { if (release) Marshal.ReleaseComObject(shortcut); }
    }

    private static void SaveIcon(object shortcut, string executable)
    {
        dynamic link = shortcut;
        var iconLocation = executable + ",0";
        if (string.Equals((string)link.IconLocation, iconLocation, StringComparison.OrdinalIgnoreCase) &&
            (string)link.Description == "Remoto") return;
        link.IconLocation = iconLocation;
        link.Description = "Remoto";
        link.Save();
    }
}
