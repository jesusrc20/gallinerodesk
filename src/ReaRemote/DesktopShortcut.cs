using System.IO;
using System.Runtime.InteropServices;

namespace ReaRemote;

internal static class DesktopShortcut
{
    internal static void Refresh(string desktop, string executable, string iconDirectory)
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
                try { SaveIcon(shortcut, iconDirectory); }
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
                    SaveIcon(renamed, iconDirectory);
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

    private static void SaveIcon(object shortcut, string iconDirectory)
    {
        dynamic link = shortcut;
        using var icon = typeof(DesktopShortcut).Assembly.GetManifestResourceStream("Remoto.DesktopIcon.ico")
            ?? throw new IOException("No se encontró el icono de Remoto.");
        using var bytes = new MemoryStream();
        icon.CopyTo(bytes);
        var content = bytes.ToArray();
        var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content))[..12];
        var iconPath = Path.Combine(iconDirectory, $"Remoto-{fingerprint}.ico");
        var iconLocation = iconPath + ",0";
        var iconReady = File.Exists(iconPath);
        if (!iconReady)
        {
            Directory.CreateDirectory(iconDirectory);
            File.WriteAllBytes(iconPath, content);
        }
        if (iconReady && string.Equals((string)link.IconLocation, iconLocation, StringComparison.OrdinalIgnoreCase) &&
            (string)link.Description == "Remoto") return;
        link.IconLocation = iconLocation;
        link.Description = "Remoto";
        link.Save();
        NotifyShell(0x00002000, 0x0005, (string)link.FullName, IntPtr.Zero);
    }
    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify", CharSet = CharSet.Unicode)]
    private static extern void NotifyShell(uint eventId, uint flags, string path, IntPtr unused);
}
