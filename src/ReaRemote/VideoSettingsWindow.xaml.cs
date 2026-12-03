using System.Windows;
namespace ReaRemote;
public partial class VideoSettingsWindow : Window
{
    private readonly RemoteViewer _viewer;
    private readonly Action<VideoSettings>? _save;
    private sealed record CodecOption(string Name, VideoCodec Value);
    private sealed record SizeOption(string Name, int Width, int Height);
    internal VideoSettingsWindow(RemoteViewer viewer, VideoSettings settings, Action<VideoSettings>? save = null)
    {
        InitializeComponent(); _viewer = viewer; _save = save;
        var codecs = new[] { new CodecOption("Automático, preferir aceleración gráfica", VideoCodec.Auto), new("H.264", VideoCodec.H264), new("H.265 / HEVC", VideoCodec.H265), new("AV1, requiere codificador compatible", VideoCodec.AV1), new("JPEG, máxima compatibilidad", VideoCodec.Jpeg) };
        CodecComboBox.ItemsSource = codecs; CodecComboBox.SelectedItem = codecs.FirstOrDefault(c => c.Value == settings.Codec) ?? codecs[0];
        FpsComboBox.ItemsSource = new[] { 15, 30, 60, 120, 144 }; FpsComboBox.SelectedItem = settings.FramesPerSecond;
        var sizes = new[] { new SizeOption("720p · 1280 × 720",1280,720), new("1080p · 1920 × 1080",1920,1080), new("1440p · 2560 × 1440",2560,1440), new("4K · 3840 × 2160",3840,2160) };
        SizeComboBox.ItemsSource = sizes; SizeComboBox.SelectedItem = sizes.FirstOrDefault(s => s.Width == settings.MaximumWidth) ?? sizes[1];
        BitrateComboBox.ItemsSource = new[] { 1, 2, 5, 8, 12, 20, 30, 50 }; BitrateComboBox.SelectedItem = settings.Bitrate / 1_000_000;
    }
    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (CodecComboBox.SelectedItem is not CodecOption codec || SizeComboBox.SelectedItem is not SizeOption size || FpsComboBox.SelectedItem is not int fps || BitrateComboBox.SelectedItem is not int bitrate) return;
        ApplyVideoButton.IsEnabled = false;
        try { var settings = new VideoSettings(codec.Value, fps, size.Width, size.Height, bitrate * 1_000_000); await _viewer.SetVideoSettingsAsync(settings); _save?.Invoke(settings); VideoStatusTextBlock.Text = "Ajustes guardados y enviados. La barra muestra el códec y los FPS reales."; }
        catch (Exception error) { VideoStatusTextBlock.Text = error.Message; }
        finally { ApplyVideoButton.IsEnabled = true; }
    }
    private async void Prepare_Click(object sender, RoutedEventArgs e)
    {
        PrepareVideoButton.IsEnabled = false;
        try { await NativeVideoRuntime.InstallAsync(new Progress<int>(percent => VideoStatusTextBlock.Text = $"Preparando motor de vídeo · {percent}%")); VideoStatusTextBlock.Text = "Motor verificado. Prepara también el otro equipo y aplica el códec deseado."; }
        catch (Exception error) { VideoStatusTextBlock.Text = "No se pudo preparar: " + error.Message; }
        finally { PrepareVideoButton.IsEnabled = true; }
    }
}
