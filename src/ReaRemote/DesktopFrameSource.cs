using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace ReaRemote;

internal static class DesktopFrameSource
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);

    public static Rectangle GetVirtualBounds()
    {
        return new Rectangle(
            GetSystemMetrics(SmXVirtualScreen),
            GetSystemMetrics(SmYVirtualScreen),
            Math.Max(1, GetSystemMetrics(SmCxVirtualScreen)),
            Math.Max(1, GetSystemMetrics(SmCyVirtualScreen)));
    }

    public static IReadOnlyList<DisplayInfo> GetDisplays()
    {
        var displays = new List<DisplayInfo>
        {
            new("all", "Todos los monitores", GetVirtualBounds().Left, GetVirtualBounds().Top, GetVirtualBounds().Width, GetVirtualBounds().Height, false, true)
        };
        foreach (var screen in System.Windows.Forms.Screen.AllScreens.OrderByDescending(screen => screen.Primary).ThenBy(screen => screen.DeviceName, StringComparer.Ordinal))
        {
            displays.Add(new DisplayInfo(
                screen.DeviceName,
                screen.Primary ? $"{screen.DeviceName} (principal)" : screen.DeviceName,
                screen.Bounds.Left,
                screen.Bounds.Top,
                screen.Bounds.Width,
                screen.Bounds.Height,
                screen.Primary,
                false));
        }
        return displays;
    }

    public static byte[] CaptureJpeg() => CaptureJpeg(GetVirtualBounds(), 58, 1280, 720);

    public static byte[] CaptureJpeg(Rectangle bounds, int quality, int maximumWidth = 1920, int maximumHeight = 1080)
    {
        using var capture = new ReusableCapture(bounds, maximumWidth, maximumHeight);
        return capture.Capture(quality);
    }

    internal sealed class ReusableCapture : IDisposable
    {
        private readonly Rectangle _bounds;
        private readonly Bitmap _full, _scaled;
        private readonly Graphics _screen, _resize;
        private readonly MemoryStream _output = new(128 * 1024);
        public ReusableCapture(Rectangle bounds, int maximumWidth, int maximumHeight)
        {
            _bounds = bounds;
            var scale = Math.Min(1d, Math.Min(maximumWidth / (double)Math.Max(1, bounds.Width), maximumHeight / (double)Math.Max(1, bounds.Height)));
            _full = new Bitmap(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), PixelFormat.Format24bppRgb);
            _scaled = new Bitmap(Math.Max(1, (int)Math.Round(bounds.Width * scale)), Math.Max(1, (int)Math.Round(bounds.Height * scale)), PixelFormat.Format24bppRgb);
            _screen = Graphics.FromImage(_full); _resize = Graphics.FromImage(_scaled);
            _resize.CompositingMode = CompositingMode.SourceCopy; _resize.CompositingQuality = CompositingQuality.HighSpeed;
            _resize.InterpolationMode = InterpolationMode.Bilinear; _resize.SmoothingMode = SmoothingMode.HighSpeed; _resize.PixelOffsetMode = PixelOffsetMode.HighSpeed;
        }
        public byte[] Capture(int quality)
        {
            _screen.CopyFromScreen(_bounds.Left, _bounds.Top, 0, 0, _bounds.Size, CopyPixelOperation.SourceCopy);
            _resize.DrawImage(_full, 0, 0, _scaled.Width, _scaled.Height);
            _output.SetLength(0);
            using var parameters = new EncoderParameters(1); parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 25, 90));
            _scaled.Save(_output, JpegCodec, parameters); return _output.ToArray();
        }
        public void Dispose() { _screen.Dispose(); _resize.Dispose(); _full.Dispose(); _scaled.Dispose(); _output.Dispose(); }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
