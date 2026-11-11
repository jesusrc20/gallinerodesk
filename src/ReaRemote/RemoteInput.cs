using System.Runtime.InteropServices;
using System.Drawing;

namespace ReaRemote;

internal static class RemoteInput
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseMove = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint MouseMiddleDown = 0x0020;
    private const uint MouseMiddleUp = 0x0040;
    private const uint MouseWheel = 0x0800;
    private const uint MouseVirtualDesk = 0x4000;
    private const uint MouseAbsolute = 0x8000;
    private const uint KeyUp = 0x0002;

    public static void Apply(PointerCommand command)
    {
        Apply(command, DesktopFrameSource.GetVirtualBounds());
    }

    public static void Apply(PointerCommand command, Rectangle targetBounds)
    {
        if (!double.IsFinite(command.X) || !double.IsFinite(command.Y))
        {
            return;
        }

        var flags = MouseMove | MouseAbsolute | MouseVirtualDesk;
        uint data = 0;
        flags |= command.Action switch
        {
            PointerAction.LeftDown => MouseLeftDown,
            PointerAction.LeftUp => MouseLeftUp,
            PointerAction.RightDown => MouseRightDown,
            PointerAction.RightUp => MouseRightUp,
            PointerAction.MiddleDown => MouseMiddleDown,
            PointerAction.MiddleUp => MouseMiddleUp,
            PointerAction.Wheel => MouseWheel,
            _ => 0
        };
        if (command.Action == PointerAction.Wheel)
        {
            data = unchecked((uint)command.WheelDelta);
        }

        var virtualBounds = DesktopFrameSource.GetVirtualBounds();
        var physicalX = targetBounds.Left + Math.Clamp(command.X, 0d, 1d) * Math.Max(1, targetBounds.Width - 1);
        var physicalY = targetBounds.Top + Math.Clamp(command.Y, 0d, 1d) * Math.Max(1, targetBounds.Height - 1);
        var normalizedX = (physicalX - virtualBounds.Left) / Math.Max(1d, virtualBounds.Width - 1d);
        var normalizedY = (physicalY - virtualBounds.Top) / Math.Max(1d, virtualBounds.Height - 1d);

        var input = new Input
        {
            Type = InputMouse,
            Union = new InputUnion
            {
                Mouse = new MouseInput
                {
                    X = (int)Math.Round(Math.Clamp(normalizedX, 0d, 1d) * 65535d),
                    Y = (int)Math.Round(Math.Clamp(normalizedY, 0d, 1d) * 65535d),
                    MouseData = data,
                    Flags = flags
                }
            }
        };
        SendInput(1, [input], Marshal.SizeOf<Input>());
    }

    public static void Apply(KeyCommand command)
    {
        if (command.VirtualKey is < 1 or > 255)
        {
            return;
        }

        var input = new Input
        {
            Type = InputKeyboard,
            Union = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = (ushort)command.VirtualKey,
                    Flags = command.IsDown ? 0u : KeyUp
                }
            }
        };
        SendInput(1, [input], Marshal.SizeOf<Input>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint numberOfInputs, Input[] inputs, int sizeOfInput);
}
