using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Automation;
using Button = System.Windows.Controls.Button;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Image = System.Windows.Controls.Image;

namespace ReaRemote;

internal sealed class ToastWindow : Window
{
    private static readonly List<ToastWindow> VisibleToasts = [];
    private readonly DispatcherTimer _timer;
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly bool _consent;
    private double _remaining;
    public Task<bool> Answer => _answer.Task;

    public ToastWindow(string title, string description, string? actionText = null, Action? action = null, bool consent = false, bool error = false)
    {
        _consent = consent;
        _remaining = consent ? 60 : 6;
        Width = 420; SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false;
        Title = title;
        var surface = new Border { Background = new SolidColorBrush(Color.FromRgb(29, 29, 31)), BorderBrush = new SolidColorBrush(Color.FromRgb(54, 54, 57)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 12, 16, 14) };
        var stack = new StackPanel(); surface.Child = stack; Content = surface;
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var close = SmallButton("×", "Cerrar aviso"); close.Click += (_, _) => Close(); DockPanel.SetDock(close, Dock.Right); header.Children.Add(close);
        header.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/GallineroDeskLogo.png")), Width = 20, Height = 20, Margin = new Thickness(0, 0, 7, 0), HorizontalAlignment = HorizontalAlignment.Left });
        header.Children.Add(new TextBlock { Text = "GallineroDesk", Foreground = Brushes.WhiteSmoke, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
        stack.Children.Add(header);
        stack.Children.Add(new TextBlock { Text = title, Foreground = error ? Brushes.LightPink : Brushes.WhiteSmoke, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new TextBlock { Text = description, Foreground = new SolidColorBrush(Color.FromRgb(228, 228, 234)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), FontSize = 13, MaxHeight = 180 });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        if (consent)
        {
            var accept = SmallButton("Aceptar conexión", "Aceptar conexión solicitada");
            accept.Click += (_, _) => { _answer.TrySetResult(true); Close(); };
            var reject = SmallButton("Rechazar", "Rechazar conexión solicitada"); reject.Margin = new Thickness(10, 0, 0, 0); reject.Click += (_, _) => Close();
            actions.Children.Add(accept); actions.Children.Add(reject);
        }
        else if (actionText is not null)
        {
            var button = SmallButton(actionText + "  →", actionText);
            button.Click += (_, _) => { action?.Invoke(); Close(); }; actions.Children.Add(button);
        }
        if (actions.Children.Count > 0) stack.Children.Add(actions);
        AutomationProperties.SetName(this, title + ". " + description);
        AutomationProperties.SetLiveSetting(stack, error || consent ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => { if (!IsMouseOver && !IsKeyboardFocusWithin) _remaining -= .25; if (_remaining <= 0) Close(); };
        Loaded += (_, _) =>
        {
            VisibleToasts.Add(this);
            var maximum = Math.Max(1, Math.Min(4, (int)(SystemParameters.WorkArea.Height / Math.Max(170, ActualHeight + 10))));
            foreach (var older in VisibleToasts.Take(Math.Max(0, VisibleToasts.Count - maximum)).ToArray()) older.Close();
            Reposition(); _timer.Start();
        };
        SizeChanged += (_, _) => Reposition();
        Closed += (_, _) => { _timer.Stop(); _answer.TrySetResult(false); VisibleToasts.Remove(this); Reposition(); };
    }
    private static Button SmallButton(string text, string label)
    {
        var button = new Button { Content = text, Foreground = Brushes.WhiteSmoke, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 5, 4, 5), MinHeight = 28, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(button, label); return button;
    }
    private static void Reposition()
    {
        var work = SystemParameters.WorkArea;
        var top = work.Top + 18;
        foreach (var toast in VisibleToasts.AsEnumerable().Reverse())
        {
            toast.Left = Math.Max(work.Left, work.Right - toast.Width - 18); toast.Top = top;
            top += toast.ActualHeight + 10;
        }
    }
    public static void Notify(string title, string description, string? actionText = null, Action? action = null, bool error = false)
    {
        foreach (var old in VisibleToasts.Where(t => !t._consent).Take(Math.Max(0, VisibleToasts.Count(t => !t._consent) - 2)).ToArray()) old.Close();
        new ToastWindow(title, description, actionText, action, error: error).Show();
    }
}
