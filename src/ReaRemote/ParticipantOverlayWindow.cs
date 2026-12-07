using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;

namespace ReaRemote;

internal sealed class ParticipantOverlayWindow : Window
{
    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Dictionary<string, (FrameworkElement Element, DateTimeOffset Updated)> _cursors = new();
    private readonly DispatcherTimer _cleanup;
    public ParticipantOverlayWindow()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        IsHitTestVisible = false; Focusable = false; ShowActivated = false; ShowInTaskbar = false; Topmost = true;
        ResizeMode = ResizeMode.NoResize; Content = _canvas;
        Left = SystemParameters.VirtualScreenLeft; Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth; Height = SystemParameters.VirtualScreenHeight;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLongPtr(handle, -20, GetWindowLongPtr(handle, -20) | 0x08000020L | 0x80L);
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || !SetWindowDisplayAffinity(handle, 0x11))
                _canvas.Visibility = Visibility.Hidden;
        };
        _cleanup = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) =>
        {
            foreach (var id in _cursors.Where(p => DateTimeOffset.UtcNow - p.Value.Updated > TimeSpan.FromSeconds(12)).Select(p => p.Key).ToArray()) { _canvas.Children.Remove(_cursors[id].Element); _cursors.Remove(id); }
        }, Dispatcher);
        Closed += (_, _) => _cleanup.Stop();
    }
    public void Retain(ISet<string> ids)
    {
        foreach (var id in _cursors.Keys.Where(id => !ids.Contains(id)).ToArray()) { _canvas.Children.Remove(_cursors[id].Element); _cursors.Remove(id); }
    }
    public void UpdateCursor(CursorPresenceMessage cursor)
    {
        if (!double.IsFinite(cursor.X) || !double.IsFinite(cursor.Y)) return;
        if (!_cursors.TryGetValue(cursor.Id, out var item))
        {
            if (_cursors.Count >= 17) return;
            var marker = CursorVisual.Create(cursor.Name, cursor.Color);
            _canvas.Children.Add(marker); item = (marker, DateTimeOffset.UtcNow);
        }
        Canvas.SetLeft(item.Element, Math.Clamp(cursor.X, 0, 1) * ActualWidth);
        Canvas.SetTop(item.Element, Math.Clamp(cursor.Y, 0, 1) * ActualHeight);
        _cursors[cursor.Id] = (item.Element, DateTimeOffset.UtcNow);
    }
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern long GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern long SetWindowLongPtr(IntPtr hwnd, int index, long value);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
}
internal static class CursorVisual
{
    public static FrameworkElement Create(string name, string color)
    {
        if (color.Length != 7 || color[0] != '#' || !color.Skip(1).All(Uri.IsHexDigit)) color = "#2563EB";
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
        var stack = new StackPanel { IsHitTestVisible = false };
        stack.Children.Add(new TextBlock { Text = "➤", Foreground = brush, FontSize = 21, FontWeight = FontWeights.Bold });
        stack.Children.Add(new Border { Background = brush, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(12, -4, 0, 0), Child = new TextBlock { Text = name, Foreground = Brushes.White, FontSize = 11, MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis } });
        return stack;
    }
}

internal sealed class LocalPointerTracker : IDisposable
{
    private readonly HookCallback _callback;
    private readonly IntPtr _hook;
    private readonly DispatcherTimer _timer;
    private PointData _position;
    private bool _dirty = true;
    public LocalPointerTracker(Action<CursorPresenceMessage> changed)
    {
        GetCursorPos(out _position);
        _callback = (code, message, data) =>
        {
            if (code >= 0 && message == (IntPtr)0x200)
            {
                var mouse = Marshal.PtrToStructure<MouseData>(data);
                if ((mouse.Flags & 1) == 0) { _position = mouse.Position; _dirty = true; }
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        };
        _hook = SetWindowsHookEx(14, _callback, GetModuleHandle(null), 0);
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) =>
        {
            if (!_dirty) return; _dirty = false;
            var bounds = DesktopFrameSource.GetVirtualBounds();
            changed(new("host", string.Empty, CursorColors.For("host"), (_position.X - bounds.Left) / (double)Math.Max(1, bounds.Width), (_position.Y - bounds.Top) / (double)Math.Max(1, bounds.Height)));
        }, Dispatcher.CurrentDispatcher);
    }
    public void Dispose() { _timer.Stop(); if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook); GC.KeepAlive(_callback); }
    private delegate IntPtr HookCallback(int code, IntPtr message, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] private struct PointData { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseData { public PointData Position; public uint Data, Flags, Time; public UIntPtr Extra; }
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int type, HookCallback callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PointData point);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
