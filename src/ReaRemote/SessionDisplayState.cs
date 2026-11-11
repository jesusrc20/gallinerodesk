using System.Drawing;

namespace ReaRemote;

internal sealed class SessionDisplayState
{
    private readonly object _gate = new();
    private IReadOnlyList<DisplayInfo> _displays = DesktopFrameSource.GetDisplays();
    private string _selectedId = "all";

    public IReadOnlyList<DisplayInfo> Displays
    {
        get
        {
            lock (_gate)
            {
                return _displays.ToArray();
            }
        }
    }

    public string SelectedId
    {
        get
        {
            lock (_gate)
            {
                return _selectedId;
            }
        }
    }

    public Rectangle Bounds
    {
        get
        {
            lock (_gate)
            {
                var display = _displays.FirstOrDefault(item => string.Equals(item.Id, _selectedId, StringComparison.Ordinal)) ?? _displays[0];
                return new Rectangle(display.Left, display.Top, display.Width, display.Height);
            }
        }
    }

    public bool Select(string displayId)
    {
        lock (_gate)
        {
            if (!_displays.Any(item => string.Equals(item.Id, displayId, StringComparison.Ordinal)))
            {
                return false;
            }
            _selectedId = displayId;
            return true;
        }
    }

    public void Refresh()
    {
        lock (_gate)
        {
            _displays = DesktopFrameSource.GetDisplays();
            if (!_displays.Any(item => string.Equals(item.Id, _selectedId, StringComparison.Ordinal)))
            {
                _selectedId = "all";
            }
        }
    }
}
