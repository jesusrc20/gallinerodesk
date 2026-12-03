namespace ReaRemote;

internal sealed class SharedInputState
{
    private readonly object _gate = new();
    private readonly Dictionary<string, HashSet<int>> _keys = new();
    private readonly Dictionary<string, Dictionary<PointerAction, (PointerCommand Command, System.Drawing.Rectangle Bounds)>> _buttons = new();
    private readonly Action<KeyCommand> _apply;
    public SharedInputState(Action<KeyCommand>? apply = null) => _apply = apply ?? RemoteInput.Apply;
    public void Apply(string peer, KeyCommand command)
    {
        if (command.VirtualKey is < 1 or > 255) return;
        lock (_gate)
        {
            if (!_keys.TryGetValue(peer, out var held)) _keys[peer] = held = [];
            if (command.IsDown)
            {
                var alreadyPressed = _keys.Values.Any(keys => keys.Contains(command.VirtualKey));
                var firstForPeer = held.Add(command.VirtualKey);
                if (!firstForPeer || !alreadyPressed) _apply(command);
            }
            else if (held.Remove(command.VirtualKey) && !_keys.Values.Any(keys => keys.Contains(command.VirtualKey))) _apply(command);
        }
    }
    public void Release(string peer)
    {
        lock (_gate)
        {
            if (_keys.Remove(peer, out var held)) foreach (var key in held) if (!_keys.Values.Any(keys => keys.Contains(key))) _apply(new(key, false));
            if (_buttons.Remove(peer, out var buttons)) foreach (var item in buttons)
                if (!_buttons.Values.Any(b => b.ContainsKey(item.Key))) RemoteInput.Apply(item.Value.Command with { Action = Up(item.Key) }, item.Value.Bounds);
        }
    }
    private static PointerAction Up(PointerAction action) => action switch { PointerAction.LeftDown => PointerAction.LeftUp, PointerAction.RightDown => PointerAction.RightUp, _ => PointerAction.MiddleUp };
    public void Apply(string peer, PointerCommand command, System.Drawing.Rectangle bounds)
    {
        lock (_gate)
        {
            if (!_buttons.TryGetValue(peer, out var held)) _buttons[peer] = held = [];
            if (command.Action is PointerAction.LeftDown or PointerAction.RightDown or PointerAction.MiddleDown)
            {
                var already = _buttons.Values.Any(b => b.ContainsKey(command.Action)); held[command.Action] = (command, bounds);
                if (already) command = command with { Action = PointerAction.Move };
            }
            else if (command.Action is PointerAction.LeftUp or PointerAction.RightUp or PointerAction.MiddleUp)
            {
                var down = command.Action switch { PointerAction.LeftUp => PointerAction.LeftDown, PointerAction.RightUp => PointerAction.RightDown, _ => PointerAction.MiddleDown };
                var owned = held.Remove(down);
                if (!owned || _buttons.Values.Any(b => b.ContainsKey(down))) command = command with { Action = PointerAction.Move };
            }
            RemoteInput.Apply(command, bounds);
        }
    }
}
