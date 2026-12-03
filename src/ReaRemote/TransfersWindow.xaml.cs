using System.Collections.ObjectModel;
using System.Windows;

namespace ReaRemote;
public partial class TransfersWindow : Window
{
    private readonly ObservableCollection<TransferProgress> _transfers;
    private readonly Func<Guid, Task> _cancel;
    internal TransfersWindow(ObservableCollection<TransferProgress> transfers, Func<Guid, Task> cancel)
    { InitializeComponent(); _transfers = transfers; _cancel = cancel; TransfersGrid.ItemsSource = transfers; }
    private async void CancelTransfer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TransferProgress transfer }) return;
        try { await _cancel(transfer.Id); TransferStatusTextBlock.Text = "Se solicitó cancelar " + transfer.Name; }
        catch (Exception error) { TransferStatusTextBlock.Text = error.Message; }
    }
    private void ClearCompleted_Click(object sender, RoutedEventArgs e)
    { foreach (var item in _transfers.Where(t => !t.Active).ToArray()) _transfers.Remove(item); }
}
