using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DTranslate.Native;

namespace DTranslate.Views;

/// <summary>
/// The small marquee under the cursor while a translation is being fetched. It follows the
/// cursor, never takes the focus and lets clicks through.
/// </summary>
public partial class LoadingBar : Window
{
    private const int OffsetBelowCursor = 20;

    private readonly DispatcherTimer _follow;
    private readonly DoubleAnimation _sweep = new(-14, 44, TimeSpan.FromMilliseconds(1100))
    {
        RepeatBehavior = RepeatBehavior.Forever,
    };
    private nint _hwnd;

    public LoadingBar()
    {
        InitializeComponent();
        _follow = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => FollowCursor(), Dispatcher);
        _follow.Stop();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Win32.AddExStyle(_hwnd, Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_TOOLWINDOW);
        };
    }

    /// <summary>Creates the window off-screen once, so the first real show costs nothing.</summary>
    public async Task PrewarmAsync()
    {
        Left = -32000;
        Top = -32000;
        Show();
        // The sweep too, off-screen: its first run loads the animation code.
        Segment.BeginAnimation(TranslateTransform.XProperty, _sweep);
        await WindowWarmup.FirstFrameAsync(this);
        Segment.BeginAnimation(TranslateTransform.XProperty, null);
        Hide();
    }

    public void Start()
    {
        if (IsVisible) return;
        Show();
        FollowCursor();
        Segment.BeginAnimation(TranslateTransform.XProperty, _sweep);
        _follow.Start();
    }

    public void Stop()
    {
        if (!IsVisible) return;
        _follow.Stop();
        Segment.BeginAnimation(TranslateTransform.XProperty, null);
        Hide();
        Win32.SetWindowPos(_hwnd, 0, -32000, -32000, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    /// <summary>Sets the moving segment's colour: "#RRGGBB", or empty for the system accent.</summary>
    public void SetColor(string color)
    {
        if (LoadingBarColors.TryParse(color) is { } parsed)
        {
            var brush = new SolidColorBrush(parsed);
            brush.Freeze();
            SegmentBar.Background = brush;
        }
        else
        {
            SegmentBar.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        }
    }

    private void FollowCursor()
    {
        if (_hwnd == 0 || !Win32.GetCursorPos(out var cursor)) return;
        var monitor = Win32.MonitorFromPoint(cursor, Win32.MONITOR_DEFAULTTONEAREST);
        var scale = Win32.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, cursor.X, cursor.Y + (int)(OffsetBelowCursor * scale), 0, 0,
            Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }
}
