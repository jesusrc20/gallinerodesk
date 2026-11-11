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
        using var fullSize = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(fullSize))
        {
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        }

        var scale = Math.Min(1d, Math.Min(maximumWidth / (double)bounds.Width, maximumHeight / (double)bounds.Height));
        var outputWidth = Math.Max(1, (int)Math.Round(bounds.Width * scale));
        var outputHeight = Math.Max(1, (int)Math.Round(bounds.Height * scale));
        using var scaled = new Bitmap(outputWidth, outputHeight, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighSpeed;
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            graphics.SmoothingMode = SmoothingMode.HighSpeed;
            graphics.PixelOffsetMode = PixelOffsetMode.HighSpeed;
            graphics.DrawImage(fullSize, 0, 0, outputWidth, outputHeight);
        }

        using var output = new MemoryStream();
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 25, 90));
        scaled.Save(output, JpegCodec, parameters);
        return output.ToArray();
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
