using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ReaRemote;

internal static class ExplorerDropFolder
{
    internal static async Task<string?> ResolveAsync(ExplorerDropPoint point, CancellationToken token)
    {
        var app = System.Windows.Application.Current;
        if (app is null || !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            point.X is < 0 or > 1 || point.Y is < 0 or > 1) return null;
        try
        {
            return await app.Dispatcher.InvokeAsync(() => Resolve(point),
                System.Windows.Threading.DispatcherPriority.Background, token);
        }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        { return null; }
    }

    private static string? Resolve(ExplorerDropPoint point)
    {
        var display = DesktopFrameSource.GetDisplays().FirstOrDefault(item => item.Id == point.DisplayId);
        if (display is null || display.Width < 1 || display.Height < 1) return null;
        var location = new Point(display.Left + Math.Min(display.Width - 1, (int)(point.X * display.Width)),
            display.Top + Math.Min(display.Height - 1, (int)(point.Y * display.Height)));
        var hit = WindowFromPoint(location);
        var root = GetAncestor(hit, 2);
        if (root == IntPtr.Zero || ClassName(root) != "CabinetWClass") return null;
        // Accept only the Explorer file view, not the toolbar or navigation tree.
        var inFileView = false;
        for (var handle = hit; handle != IntPtr.Zero && handle != root; handle = GetParent(handle))
            if (ClassName(handle) == "SHELLDLL_DefView") { inFileView = true; break; }
        if (!inFileView) return null;

        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type is null) return null;
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic windows = shell.Windows();
        string? path = null;
        for (var i = 0; i < (int)windows.Count; i++)
        {
            dynamic window = windows.Item(i);
            if (window is null || new IntPtr((long)window.HWND) != root) continue;
            string candidate = window.Document.Folder.Self.Path;
            if (!Path.IsPathFullyQualified(candidate) || !Directory.Exists(candidate)) return null;
            if (path is not null && !string.Equals(path, candidate, StringComparison.OrdinalIgnoreCase)) return null;
            path = candidate;
        }
        return path;
    }

    private static string ClassName(IntPtr handle)
    {
        var name = new StringBuilder(128);
        GetClassName(handle, name, name.Capacity);
        return name.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Point(int X, int Y);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
}
