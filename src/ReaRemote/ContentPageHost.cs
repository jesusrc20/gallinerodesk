using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using TabControl = System.Windows.Controls.TabControl;
namespace ReaRemote;

// These pages are implementation details behind the toolbar actions. Expose the
// visible content as a group, without inaccessible or fictitious navigation tabs.
public sealed class ContentPageHost : TabControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ContentPagePeer(this);
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e); UIElementAutomationPeer.FromElement(this)?.InvalidatePeer();
    }
    private sealed class ContentPagePeer(ContentPageHost owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(ContentPageHost);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override List<AutomationPeer> GetChildrenCore()
        {
            var peers = new List<AutomationPeer>();
            void Add(DependencyObject visual)
            {
                if (visual is UIElement element)
                {
                    if (!element.IsVisible) return;
                    if (UIElementAutomationPeer.CreatePeerForElement(element) is { } peer) { peers.Add(peer); return; }
                }
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++) Add(VisualTreeHelper.GetChild(visual, i));
            }
            if (((ContentPageHost)Owner).SelectedContent is DependencyObject content) Add(content);
            return peers;
        }
    }
}
