using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ReaRemote;
public partial class MainWindow
{
    private DecodedVideoFrame? _pendingNativeFrame;
    private int _nativeFrameQueued;
    private WriteableBitmap? _nativeBitmap;
    private DispatcherTimer? _videoStatisticsTimer;
    private long _lastRecordingFrame;
    private int _videoDirty;
    private VideoSettingsWindow? _sessionVideoSettings;
    private string _sessionView = "Fit";
    private bool _sessionShowCursor = true;
    private void CountPresentedFrame(object? sender, EventArgs e)
    { if (Interlocked.Exchange(ref _videoDirty, 0) == 1) _viewer.FramePresented(); }
    private void InitializeVideoExperience()
    {
        _viewer.PreferredVideoSettings = _settings.Video;
        Loaded += async (_, _) =>
        {
            if (!UpdateService.IsInstalled || _sessionWindow || Environment.GetCommandLineArgs().Any(a => a.EndsWith("-verify", StringComparison.Ordinal))) return;
            try
            {
                if (await NativeVideoRuntime.EnsureAsync(_localConnectionCancellation.Token) is not null) return;
                StatusTextBlock.Text = "Preparando vídeo acelerado · descarga oficial de 79 MB. Puedes seguir usando el programa.";
                await NativeVideoRuntime.InstallAsync(new Progress<int>(percent => StatusTextBlock.Text = $"Preparando vídeo acelerado · {percent}%"), _localConnectionCancellation.Token);
                ToastWindow.Notify("Vídeo acelerado preparado", "H.264, H.265 y AV1 se activan según la gráfica del equipo. No necesitas iniciar sesión.");
            }
            catch (OperationCanceledException) { }
            catch (Exception) { StatusTextBlock.Text = "Vídeo compatible disponible. Puedes preparar el motor acelerado desde Calidad de vídeo cuando haya Internet."; }
        };
        _viewer.VideoFrameReceived += PresentNativeFrame;
        CompositionTarget.Rendering += CountPresentedFrame;
        _videoStatisticsTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            if (!_viewer.IsConnected) return;
            var stats = _viewer.ReadStatistics();
            var video = _viewer.ActiveVideo;
            var codec = video is null ? "JPEG" : $"{video.Codec} · {video.Encoder}";
            var target = video?.FramesPerSecond.ToString() ?? "adaptativo";
            var frame = (_isFullscreen ? FullscreenRemoteImage : RemoteImage).Source as System.Windows.Media.Imaging.BitmapSource;
            var resolution = frame is null ? "" : $" · {frame.PixelWidth} × {frame.PixelHeight}";
            var text = $"{codec}{resolution} · {stats.PresentedFrames:0} FPS mostrados · objetivo {target} · {stats.ReceiveMegabits:0.0} Mbit/s · {stats.RoundTripMilliseconds:0} ms";
            PerformanceStatusTextBlock.Text = text; FullscreenPerformanceTextBlock.Text = text;
        }, Dispatcher);
        Closed += (_, _) => { CompositionTarget.Rendering -= CountPresentedFrame; _videoStatisticsTimer.Stop(); Interlocked.Exchange(ref _pendingNativeFrame, null)?.Dispose(); };
        if (ViewerSendFileButton.Parent is System.Windows.Controls.Panel toolbar)
        {
            var quality = new System.Windows.Controls.Button { Content = "Pantalla y rendimiento", Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource("SecondaryButton") };
            quality.Click += (_, _) => {
              if (_sessionVideoSettings is not null) { _sessionVideoSettings.Activate(); return; }
              _sessionVideoSettings = new VideoSettingsWindow(_viewer, _viewer.PreferredVideoSettings ?? _settings.Video, settings =>
            {
                var primary = _workspaceOwner ?? this; primary._settings.Video = settings; _settings.Video = settings;
                SettingsStore.Save(primary._settings);
            }, DisplayComboBox.ItemsSource as IEnumerable<DisplayInfo>, (DisplayComboBox.SelectedItem as DisplayInfo)?.Id,
            id => DisplayComboBox.SelectedItem = DisplayComboBox.Items.OfType<DisplayInfo>().FirstOrDefault(d => d.Id == id),
            ToggleFullscreen, ApplySessionPresentation, _sessionView, _sessionShowCursor, MuteAudioCheckBox.IsChecked == true,
            () => PerformanceStatusTextBlock.Text) { Owner = DialogOwner };
              _sessionVideoSettings.Closed += (_, _) => _sessionVideoSettings = null;
              _sessionVideoSettings.Show();
            }; toolbar.Children.Add(quality);
            Closed += (_, _) => _sessionVideoSettings?.Close();
        }
    }
    private void ApplySessionPresentation(string view, bool showCursor, bool muted)
    {
        _sessionView = view; _sessionShowCursor = showCursor;
        foreach (var image in new[] { RemoteImage, FullscreenRemoteImage })
        {
            image.Stretch = view == "Original" ? Stretch.None : Stretch.Uniform;
            image.MaxWidth = view == "Reduced" ? 960 : double.PositiveInfinity;
            image.MaxHeight = view == "Reduced" ? 540 : double.PositiveInfinity;
        }
        RemoteSurface.Cursor = FullscreenRemoteSurface.Cursor = showCursor ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.None;
        MuteAudioCheckBox.IsChecked = muted;
    }
    private void PresentNativeFrame(DecodedVideoFrame frame)
    {
        RecordNativeFrame(frame);
        Interlocked.Exchange(ref _pendingNativeFrame, frame)?.Dispose();
        QueueNativeFrame();
    }
    private void QueueNativeFrame()
    {
        if (Interlocked.Exchange(ref _nativeFrameQueued, 1) != 0) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            var pending = Interlocked.Exchange(ref _pendingNativeFrame, null);
            try
            {
                if (pending is null || !_viewer.IsConnected) return;
                if (_nativeBitmap is null || _nativeBitmap.PixelWidth != pending.Width || _nativeBitmap.PixelHeight != pending.Height)
                {
                    _nativeBitmap = new WriteableBitmap(pending.Width, pending.Height, 96, 96, PixelFormats.Bgra32, null);
                    RemoteImage.Source = _nativeBitmap; FullscreenRemoteImage.Source = _nativeBitmap;
                }
                _nativeBitmap.WritePixels(new Int32Rect(0, 0, pending.Width, pending.Height), pending.Bytes, pending.Width * 4, 0);
                if (!ReferenceEquals(RemoteImage.Source, _nativeBitmap)) RemoteImage.Source = _nativeBitmap;
                if (!ReferenceEquals(FullscreenRemoteImage.Source, _nativeBitmap)) FullscreenRemoteImage.Source = _nativeBitmap;
                RemotePlaceholder.Visibility = Visibility.Collapsed;
                Interlocked.Exchange(ref _videoDirty, 1); FramePresented?.Invoke(_nativeBitmap);
            }
            catch (Exception error) { StatusTextBlock.Text = "No se pudo mostrar el vídeo: " + error.Message; }
            finally
            {
                pending?.Dispose(); Interlocked.Exchange(ref _nativeFrameQueued, 0);
                if (Volatile.Read(ref _pendingNativeFrame) is not null) QueueNativeFrame();
            }
        });
    }
    private void RecordNativeFrame(DecodedVideoFrame frame)
    {
        lock (_recordingGate)
        {
            if (_recording is null || Environment.TickCount64 - _lastRecordingFrame < 100) return;
            _lastRecordingFrame = Environment.TickCount64;
            var pin = GCHandle.Alloc(frame.Bytes, GCHandleType.Pinned);
            try
            {
                using var image = new System.Drawing.Bitmap(frame.Width, frame.Height, frame.Width * 4, System.Drawing.Imaging.PixelFormat.Format32bppArgb, pin.AddrOfPinnedObject());
                using var output = new MemoryStream(); image.Save(output, System.Drawing.Imaging.ImageFormat.Jpeg);
                _recording.AddFrame(output.ToArray());
            }
            catch (Exception error) { Dispatcher.BeginInvoke(() => { StopRecording(); StatusTextBlock.Text = "La grabación terminó: " + error.Message; }); }
            finally { pin.Free(); }
        }
    }
}
