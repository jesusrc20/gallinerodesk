using System.Windows;
namespace ReaRemote;
public partial class VideoSettingsWindow : Window
{
    private readonly RemoteViewer _viewer;
    private readonly Action<VideoSettings>? _save;
    private readonly Action? _fullscreen;
    private readonly Action<string>? _monitor;
    private readonly Action<string, bool, bool>? _presentation;
    private readonly System.Windows.Threading.DispatcherTimer _statistics;
    private bool _ready;
    private PerformanceMode _mode;
    private sealed record CodecOption(string Name, VideoCodec Value);
    private sealed record SizeOption(string Name, int Width, int Height);
    internal VideoSettingsWindow(RemoteViewer viewer, VideoSettings settings, Action<VideoSettings>? save = null,
        IEnumerable<DisplayInfo>? monitors = null, string? selectedMonitor = null, Action<string>? monitor = null,
        Action? fullscreen = null, Action<string, bool, bool>? presentation = null, string view = "Fit", bool showCursor = true, bool muted = false, Func<string>? statistics = null)
    {
        InitializeComponent(); _viewer = viewer; _save = save;
        _fullscreen = fullscreen; _monitor = monitor; _presentation = presentation; _mode = viewer.PreferredPerformanceMode;
        var codecs = new[] { new CodecOption("Automático, preferir aceleración gráfica", VideoCodec.Auto), new("H.264", VideoCodec.H264), new("H.265 / HEVC", VideoCodec.H265), new("AV1, requiere codificador compatible", VideoCodec.AV1), new("JPEG, máxima compatibilidad", VideoCodec.Jpeg) };
        CodecComboBox.ItemsSource = codecs; CodecComboBox.SelectedItem = codecs.FirstOrDefault(c => c.Value == settings.Codec) ?? codecs[0];
        FpsComboBox.ItemsSource = new[] { 15, 30, 60, 120, 144 }; FpsComboBox.SelectedItem = settings.FramesPerSecond;
        var sizes = new[] { new SizeOption("720p · 1280 × 720",1280,720), new("1080p · 1920 × 1080",1920,1080), new("1440p · 2560 × 1440",2560,1440), new("4K · 3840 × 2160",3840,2160) };
        SizeComboBox.ItemsSource = sizes; SizeComboBox.SelectedItem = sizes.FirstOrDefault(s => s.Width == settings.MaximumWidth) ?? sizes[1];
        BitrateComboBox.ItemsSource = new[] { 1, 2, 5, 8, 12, 20, 30, 50 }; BitrateComboBox.SelectedItem = settings.Bitrate / 1_000_000;
        var displays = monitors?.ToArray() ?? [];
        MonitorComboBox.ItemsSource = displays; MonitorComboBox.SelectedItem = displays.FirstOrDefault(d => d.Id == selectedMonitor);
        MonitorComboBox.IsEnabled = displays.Length > 1;
        (view == "Original" ? OriginalView : view == "Reduced" ? ReducedView : FitView).IsChecked = true;
        ShowLocalCursorCheckBox.IsChecked = showCursor; MuteCheckBox.IsChecked = muted; MuteCheckBox.IsEnabled = viewer.GrantedPermissions.Audio;
        (_mode == PerformanceMode.Efficiency ? EfficiencyMode : _mode == PerformanceMode.Responsive ? ResponsiveMode : BalancedMode).IsChecked = true;
        StatisticsTextBlock.Text = statistics?.Invoke() ?? "Las estadísticas aparecen durante la sesión.";
        _statistics = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(1), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => StatisticsTextBlock.Text = statistics?.Invoke() ?? "Sin sesión activa", Dispatcher);
        Closed += (_, _) => _statistics.Stop();
        _ready = true;
    }
    private void Preset_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not System.Windows.Controls.RadioButton radio) return;
        _mode = radio.Tag?.ToString() switch { "Efficiency" => PerformanceMode.Efficiency, "Responsive" => PerformanceMode.Responsive, _ => PerformanceMode.Balanced };
        FpsComboBox.SelectedItem = _mode == PerformanceMode.Efficiency ? 15 : _mode == PerformanceMode.Responsive ? 60 : 30;
        SizeComboBox.SelectedIndex = _mode == PerformanceMode.Efficiency ? 0 : 1;
        BitrateComboBox.SelectedItem = _mode == PerformanceMode.Efficiency ? 2 : _mode == PerformanceMode.Responsive ? 8 : 5;
        VideoStatusTextBlock.Text = "Perfil preparado. Pulsa Aplicar para enviarlo a la sesión.";
    }
    private void Quality_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not System.Windows.Controls.RadioButton radio) return;
        BitrateComboBox.SelectedItem = radio.Tag?.ToString() switch { "Detail" => 12, "Fast" => 2, _ => 5 };
        _mode = radio.Tag?.ToString() switch { "Detail" => PerformanceMode.Balanced, "Fast" => PerformanceMode.Responsive, _ => _mode };
        VideoStatusTextBlock.Text = "Calidad preparada. Los valores avanzados muestran el bitrate que se aplicará.";
    }
    private void Fullscreen_Click(object sender, RoutedEventArgs e) { _fullscreen?.Invoke(); Close(); }
    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (CodecComboBox.SelectedItem is not CodecOption codec || SizeComboBox.SelectedItem is not SizeOption size || FpsComboBox.SelectedItem is not int fps || BitrateComboBox.SelectedItem is not int bitrate) return;
        ApplyVideoButton.IsEnabled = false;
        try {
            if (!_viewer.IsConnected) { VideoStatusTextBlock.Text = "La sesión terminó. Conecta de nuevo antes de aplicar."; return; }
            var settings = new VideoSettings(codec.Value, fps, size.Width, size.Height, bitrate * 1_000_000);
            await _viewer.SetPerformanceModeAsync(_mode); await _viewer.SetVideoSettingsAsync(settings);
            if (MonitorComboBox.SelectedItem is DisplayInfo display) _monitor?.Invoke(display.Id);
            _presentation?.Invoke(OriginalView.IsChecked == true ? "Original" : ReducedView.IsChecked == true ? "Reduced" : "Fit", ShowLocalCursorCheckBox.IsChecked == true, MuteCheckBox.IsChecked == true);
            _viewer.SetMuted(MuteCheckBox.IsChecked == true);
            _save?.Invoke(settings); VideoStatusTextBlock.Text = "Ajustes aplicados. Consulta los FPS mostrados y el caudal real en la barra.";
        }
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
