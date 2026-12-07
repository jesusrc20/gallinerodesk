using System.IO;
using System.Windows;
using System.Windows.Input;

namespace ReaRemote;
public partial class FileBrowserWindow : Window
{
    private readonly RemoteViewer _viewer;
    private readonly CancellationTokenSource _stop = new();
    private string? _remoteParent;
    private string? _remoteDirectory;
    private int _remoteRevision;
    private bool _transferring;
    private string _localDirectory;
    private string[] _copiedRemote = [];
    private System.Windows.Point _dragStart;
    internal FileBrowserWindow(RemoteViewer viewer, string receiveDirectory)
    {
        InitializeComponent(); _viewer = viewer; _localDirectory = receiveDirectory;
        LocalPathTextBox.Text = receiveDirectory; Directory.CreateDirectory(receiveDirectory);
        RemoteTitleTextBlock.Text = viewer.HostName ?? "Computadora remota";
        Loaded += async (_, _) => { LoadLocal(LocalPathTextBox.Text); await LoadRemoteAsync(null); };
        Closed += (_, _) => _stop.Cancel();
        InitializeBrowserShortcuts();
    }
    private void LoadLocal(string? path)
    {
        var listing = RemoteFiles.List(new(Guid.NewGuid(), path));
        if (listing.Error is not null) { TransferStatusTextBlock.Text = listing.Error; return; }
        LocalPathTextBox.Text = listing.Path; _localDirectory = listing.Path; LocalFilesGrid.ItemsSource = listing.Entries;
    }
    private async Task LoadRemoteAsync(string? path)
    {
        var revision = ++_remoteRevision;
        try
        {
            var listing = await _viewer.ListDirectoryAsync(path, _stop.Token);
            if (revision != _remoteRevision || _stop.IsCancellationRequested) return;
            if (listing.Error is not null) { TransferStatusTextBlock.Text = listing.Error; return; }
            _remoteParent = listing.Parent; _remoteDirectory = listing.Path; RemotePathTextBox.Text = listing.Path; RemoteFilesGrid.ItemsSource = listing.Entries;
            TransferStatusTextBlock.Text = "Carpeta remota actualizada.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { TransferStatusTextBlock.Text = error.Message; }
    }
    private void LocalGo_Click(object sender, RoutedEventArgs e) => LoadLocal(LocalPathTextBox.Text);
    private async void RemoteGo_Click(object sender, RoutedEventArgs e) => await LoadRemoteAsync(RemotePathTextBox.Text);
    private void LocalUp_Click(object sender, RoutedEventArgs e) => LoadLocal(string.IsNullOrWhiteSpace(LocalPathTextBox.Text) ? null : Directory.GetParent(LocalPathTextBox.Text)?.FullName);
    private async void RemoteUp_Click(object sender, RoutedEventArgs e) => await LoadRemoteAsync(_remoteParent);
    private void LocalPath_KeyDown(object sender, System.Windows.Input.KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; LoadLocal(LocalPathTextBox.Text); } }
    private async void RemotePath_KeyDown(object sender, System.Windows.Input.KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; await LoadRemoteAsync(RemotePathTextBox.Text); } }
    private void LocalFiles_DoubleClick(object sender, MouseButtonEventArgs e) { if (LocalFilesGrid.SelectedItem is RemoteFileEntry { IsDirectory: true } directory) LoadLocal(directory.Path); }
    private async void RemoteFiles_DoubleClick(object sender, MouseButtonEventArgs e) { if (RemoteFilesGrid.SelectedItem is RemoteFileEntry { IsDirectory: true } directory) await LoadRemoteAsync(directory.Path); }
    private async void Upload_Click(object sender, RoutedEventArgs e) => await UploadPathsAsync(LocalFilesGrid.SelectedItems.Cast<RemoteFileEntry>().Select(f => f.Path).ToArray());
    private async Task UploadPathsAsync(string[] paths)
    {
        if (_transferring) return;
        var destination = _remoteDirectory;
        if (string.IsNullOrWhiteSpace(destination)) { TransferStatusTextBlock.Text = "Abre primero la carpeta remota de destino."; return; }
        _transferring = true; TransferProgressBar.Visibility = Visibility.Visible;
        try
        {
            foreach (var path in paths)
            {
                _stop.Token.ThrowIfCancellationRequested();
                TransferStatusTextBlock.Text = "Enviando " + Path.GetFileName(path) + "…";
                await _viewer.UploadAsync(path, destination);
            }
            if (_remoteDirectory == destination) await LoadRemoteAsync(destination);
            TransferStatusTextBlock.Text = $"Se enviaron {paths.Length} elemento(s).";
        }
        catch (Exception error) { TransferStatusTextBlock.Text = error.Message; }
        finally { _transferring = false; TransferProgressBar.Visibility = Visibility.Collapsed; }
    }
    internal void OfferDroppedFiles(string[] paths)
    {
        TransferStatusTextBlock.Text = "Abre la carpeta remota de destino y pulsa «Copiar aquí».";
        var copy = new System.Windows.Controls.Button { Content = "Copiar aquí", Margin = new Thickness(0, 8, 0, 0) };
        if (TransferStatusTextBlock.Parent is not System.Windows.Controls.Panel panel) return;
        panel.Children.Add(copy);
        copy.Click += async (_, _) =>
        {
            if (_transferring || string.IsNullOrWhiteSpace(_remoteDirectory)) return;
            panel.Children.Remove(copy);
            await UploadPathsAsync(paths);
        };
    }
    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_localDirectory)) { TransferStatusTextBlock.Text = "Abre primero una carpeta local de destino."; return; }
        try
        {
            var files = RemoteFilesGrid.SelectedItems.Cast<RemoteFileEntry>().ToArray();
            foreach (var file in files) await _viewer.RequestDownloadAsync(file.Path, _localDirectory);
            TransferStatusTextBlock.Text = $"Recepción solicitada de {files.Length} elemento(s). El progreso aparece en la sesión.";
        }
        catch (Exception error) { TransferStatusTextBlock.Text = error.Message; }
    }
    private void Files_DragOver(object sender, System.Windows.DragEventArgs e) { e.Effects = (ReferenceEquals(sender, RemoteFilesGrid) ? e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) : e.Data.GetDataPresent("GallineroDesk.RemoteFiles")) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None; e.Handled = true; }
    private async void RemoteFiles_Drop(object sender, System.Windows.DragEventArgs e) { if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths) await UploadPathsAsync(paths); }
    private async void LocalFiles_Drop(object sender, System.Windows.DragEventArgs e) { if (e.Data.GetData("GallineroDesk.RemoteFiles") is string[] paths) await DownloadPathsAsync(paths); }
    private async Task DownloadPathsAsync(string[] paths)
    {
        if (string.IsNullOrWhiteSpace(_localDirectory)) { TransferStatusTextBlock.Text = "Abre una carpeta local de destino."; return; }
        try { foreach (var path in paths) await _viewer.RequestDownloadAsync(path, _localDirectory); TransferStatusTextBlock.Text = $"Recepción solicitada de {paths.Length} elemento(s)."; }
        catch (Exception error) { TransferStatusTextBlock.Text = error.Message; }
    }
    private void InitializeBrowserShortcuts()
    {
        var filters = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 8) };
        filters.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); filters.ColumnDefinitions.Add(new() { Width = new GridLength(20) }); filters.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var (grid, column, label) in new[] { (LocalFilesGrid, 0, "Filtrar archivos locales"), (RemoteFilesGrid, 2, "Filtrar archivos remotos") })
        {
            var box = new System.Windows.Controls.TextBox { ToolTip = label }; System.Windows.Automation.AutomationProperties.SetName(box, label);
            var panel = new System.Windows.Controls.StackPanel(); panel.Children.Add(new System.Windows.Controls.TextBlock { Text = label }); panel.Children.Add(box);
            System.Windows.Controls.Grid.SetColumn(panel, column); filters.Children.Add(panel);
            void Filter() { if (grid.ItemsSource is not null) System.Windows.Data.CollectionViewSource.GetDefaultView(grid.ItemsSource).Filter = item => item is RemoteFileEntry file && file.Name.Contains(box.Text.Trim(), StringComparison.OrdinalIgnoreCase); }
            box.TextChanged += (_, _) => Filter(); grid.TargetUpdated += (_, _) => Filter();
            grid.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(grid);
            grid.PreviewMouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || grid.SelectedItems.Count == 0 || e.OriginalSource is not System.Windows.DependencyObject source || System.Windows.Controls.ItemsControl.ContainerFromElement(grid, source) is not System.Windows.Controls.DataGridRow) return;
                var at = e.GetPosition(grid); if (Math.Abs(at.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(at.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                var paths = grid.SelectedItems.Cast<RemoteFileEntry>().Select(f => f.Path).ToArray();
                var data = new System.Windows.DataObject(ReferenceEquals(grid, RemoteFilesGrid) ? "GallineroDesk.RemoteFiles" : System.Windows.DataFormats.FileDrop, paths);
                System.Windows.DragDrop.DoDragDrop(grid, data, System.Windows.DragDropEffects.Copy);
            };
            grid.PreviewKeyDown += async (_, e) =>
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
                try
                {
                    if (e.Key == Key.C)
                    {
                        var paths = grid.SelectedItems.Cast<RemoteFileEntry>().Select(f => f.Path).ToArray(); if (paths.Length == 0) return;
                        if (ReferenceEquals(grid, RemoteFilesGrid)) _copiedRemote = paths;
                        else { _copiedRemote = []; var files = new System.Collections.Specialized.StringCollection(); files.AddRange(paths); System.Windows.Clipboard.SetFileDropList(files); }
                        TransferStatusTextBlock.Text = $"{paths.Length} elemento(s) copiados. Pulsa Ctrl+V en el panel de destino."; e.Handled = true;
                    }
                    else if (e.Key == Key.V)
                    {
                        e.Handled = true;
                        if (ReferenceEquals(grid, RemoteFilesGrid) && System.Windows.Clipboard.ContainsFileDropList()) await UploadPathsAsync(System.Windows.Clipboard.GetFileDropList().Cast<string>().ToArray());
                        else if (ReferenceEquals(grid, LocalFilesGrid) && _copiedRemote.Length > 0) await DownloadPathsAsync(_copiedRemote);
                    }
                }
                catch (Exception error) { TransferStatusTextBlock.Text = error.Message; }
            };
        }
        if (TransferStatusTextBlock.Parent is System.Windows.Controls.StackPanel status) status.Children.Insert(0, filters);
        _viewer.FileSaved += OnFileSaved;
        Closed += (_, _) => _viewer.FileSaved -= OnFileSaved;
    }
    private void OnFileSaved(string path) => Dispatcher.BeginInvoke(() => { if (!_stop.IsCancellationRequested) LoadLocal(_localDirectory); });
}
