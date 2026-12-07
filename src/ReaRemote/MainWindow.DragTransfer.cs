using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using DataFormats = System.Windows.DataFormats;

namespace ReaRemote;

public partial class MainWindow
{
    private TransferAdorner? _transferPreview;
    private AdornerLayer? _transferLayer;
    private string? _dragSummary;
    private string? _dragSize;
    private bool _processingDesktopDrop;

    private void ShowDesktopDrag(object sender, DragEventArgs e)
    {
        var (surface, image) = GetRemoteInputContext(sender);
        var position = e.GetPosition(surface);
        var allowed = !_processingDesktopDrop && _viewer.IsConnected && _viewer.GrantedPermissions.Files &&
            TryMapRemotePoint(position, surface, image, false, out _, out _);
        e.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
        if (_transferPreview is null || !ReferenceEquals(_transferPreview.AdornedElement, surface))
        {
            ClearTransferPreview();
            _transferLayer = AdornerLayer.GetAdornerLayer(surface);
            if (_transferLayer is null) return;
            _transferPreview = new TransferAdorner(surface);
            _transferLayer.Add(_transferPreview);
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
            {
                _dragSummary = paths.Length == 1 ? Path.GetFileName(paths[0]) : $"{Path.GetFileName(paths[0])} y {paths.Length - 1} más";
                _dragSize = $"{paths.Length} elemento(s) · Copiar";
            }
        }
        _transferPreview.Move(position, new TransferPreviewModel(_dragSummary ?? "Archivos", _dragSize ?? "Copiar", _viewer.HostName ?? "Equipo remoto",
            allowed ? "Suelta para comprobar la carpeta de destino" : "Destino no disponible", allowed ? "#FFB900" : "#F87171"));
    }

    private void RemoteTransfer_DragLeave(object sender, DragEventArgs e) => ClearTransferPreview();

    private void ClearTransferPreview()
    {
        if (_transferPreview is not null) _transferLayer?.Remove(_transferPreview);
        _transferLayer = null;
        _transferPreview = null;
        _dragSummary = null;
        _dragSize = null;
    }

    private async Task DropOnRemoteDesktopAsync(object sender, DragEventArgs e)
    {
        ClearTransferPreview();
        e.Handled = true;
        if (_processingDesktopDrop || !_viewer.IsConnected || !_viewer.GrantedPermissions.Files ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;
        var (surface, image) = GetRemoteInputContext(sender);
        if (!TryMapRemotePoint(e.GetPosition(surface), surface, image, false, out var x, out var y)) return;
        var selected = (DisplayComboBox.SelectedItem as DisplayInfo)?.Id ?? "all";
        var token = _localConnectionCancellation.Token;
        _processingDesktopDrop = true;
        try
        {
            string? directory = null;
            try { directory = await _viewer.ResolveDropFolderAsync(new ExplorerDropPoint(selected, x, y), token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            if (!_viewer.IsConnected || token.IsCancellationRequested) return;
            if (directory is null)
            {
                if (_isFullscreen) ExitFullscreen();
                OpenFileBrowser_Click(this, new RoutedEventArgs());
                _fileBrowser?.OfferDroppedFiles(paths);
                return;
            }
            StatusTextBlock.Text = $"Copiando a {directory}…";
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                await _viewer.UploadAsync(path, directory);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { ShowError("No se completó la copia: " + error.Message); }
        finally { _processingDesktopDrop = false; }
    }

    private sealed record TransferPreviewModel(string Name, string Summary, string Destination, string Status, string Accent);

    private sealed class TransferAdorner(FrameworkElement surface) : Adorner(surface)
    {
        private readonly DragTransferPreview _card = new();
        private System.Windows.Point _pointer;
        private bool _attached;
        protected override int VisualChildrenCount => _attached ? 1 : 0;
        protected override Visual GetVisualChild(int index) => index == 0 && _attached ? _card : throw new ArgumentOutOfRangeException(nameof(index));

        public void Move(System.Windows.Point pointer, TransferPreviewModel model)
        {
            if (!_attached)
            {
                IsHitTestVisible = false;
                AddVisualChild(_card);
                _attached = true;
                if (SystemParameters.ClientAreaAnimation)
                    _card.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            }
            _pointer = pointer;
            if (!Equals(_card.DataContext, model)) _card.DataContext = model;
            InvalidateArrange();
        }

        protected override System.Windows.Size ArrangeOverride(System.Windows.Size size)
        {
            _card.Measure(size);
            var card = _card.DesiredSize;
            var dpi = VisualTreeHelper.GetDpi(this);
            var x = Math.Clamp(_pointer.X + 16 / dpi.DpiScaleX, 0, Math.Max(0, size.Width - card.Width));
            var y = Math.Clamp(_pointer.Y + 16 / dpi.DpiScaleY, 0, Math.Max(0, size.Height - card.Height));
            _card.Arrange(new Rect(new System.Windows.Point(x, y), card));
            return size;
        }
    }
}
