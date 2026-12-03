using System.Runtime.InteropServices;
namespace ReaRemote;
internal static class WindowsDesktop
{
    public static bool Lock() => LockWorkStation();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool LockWorkStation();
}
