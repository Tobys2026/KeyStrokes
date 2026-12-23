using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using KeyStrokes.Interop;
using KeyStrokes.ViewModels;

namespace KeyStrokes;

public partial class MainWindow : Window
{
    // The pages are laid out for about this much room. Bigger windows are scaled up
    // (to a limit) so a maximised window on a large screen is not mostly empty.
    private const double DesignWidth = 1500;
    private const double DesignHeight = 830;
    private const double MaxScale = 1.4;
    private const double TitleBarHeight = 64;

    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int WM_NCLBUTTONUP = 0x00A2;
    private const int WM_NCMOUSELEAVE = 0x02A2;
    private const int HTMAXBUTTON = 9;
    private const uint SWP_NOSIZE = 0x0001;
    private const int MinimizedPosition = -32000;

    private static readonly Brush CaptionHoverBrush = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));

    public MainWindow()
    {
        InitializeComponent();
        StateChanged += (_, __) =>
        {
            UpdateMaxButtonGlyph();
            ReportVisibility();
        };
        IsVisibleChanged += (_, __) => ReportVisibility();
    }

    private void ReportVisibility()
    {
        bool shown = IsVisible && WindowState != WindowState.Minimized;
        Helpers.GradientMotion.SetActive(shown);
        (DataContext as MainViewModel)?.SetWindowVisible(shown);
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double fit = Math.Min(e.NewSize.Width / DesignWidth, (e.NewSize.Height - TitleBarHeight) / DesignHeight);
        BodyScale.ScaleX = BodyScale.ScaleY = Math.Clamp(fit, 1.0, MaxScale);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        ApplyModernWindowStyle(hwnd);

        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);
    }

    private static void ApplyModernWindowStyle(IntPtr hwnd)
    {
        // Dark titlebar
        int dark = 1;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        // Rounded corners
        int round = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case NativeMethods.WM_GETMINMAXINFO:
                ApplySizeLimits(hwnd, lParam);
                handled = true;
                break;

            case WM_WINDOWPOSCHANGING:
                KeepMaximizedInsideWorkArea(hwnd, lParam);
                break;

            // Reporting the custom button as the real maximise button is what makes
            // Windows 11 show its Snap Layouts flyout on hover. Windows then treats it
            // as non-client, so hover and click have to be handled here.
            case WM_NCHITTEST:
                if (IsOverMaxButton(lParam))
                {
                    MaxButton.Background = CaptionHoverBrush;
                    handled = true;
                    return HTMAXBUTTON;
                }
                MaxButton.ClearValue(Control.BackgroundProperty);
                break;

            case WM_NCMOUSELEAVE:
                MaxButton.ClearValue(Control.BackgroundProperty);
                break;

            case WM_NCLBUTTONDOWN:
                if (wParam.ToInt64() == HTMAXBUTTON) handled = true;
                break;

            case WM_NCLBUTTONUP:
                if (wParam.ToInt64() == HTMAXBUTTON)
                {
                    handled = true;
                    MaxButton.ClearValue(Control.BackgroundProperty);
                    OnMaximizeRestore(this, new RoutedEventArgs());
                }
                break;
        }
        return IntPtr.Zero;
    }

    private bool IsOverMaxButton(IntPtr lParam)
    {
        if (!MaxButton.IsVisible || PresentationSource.FromVisual(MaxButton) == null) return false;

        // lParam packs signed physical screen coordinates.
        long packed = lParam.ToInt64();
        var point = MaxButton.PointFromScreen(new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF)));
        return point.X >= 0 && point.Y >= 0 && point.X < MaxButton.ActualWidth && point.Y < MaxButton.ActualHeight;
    }

    // Constrain a maximized borderless window to the monitor work area so it neither
    // overshoots the screen edges nor covers the taskbar.
    private void ApplySizeLimits(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<NativeMethods.MINMAXINFO>(lParam);
        IntPtr monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return;

        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref mi)) return;

        var work = mi.rcWork;
        var bounds = mi.rcMonitor;
        mmi.ptMaxPosition.X = work.Left - bounds.Left;
        mmi.ptMaxPosition.Y = work.Top - bounds.Top;
        mmi.ptMaxSize.X = work.Right - work.Left;
        mmi.ptMaxSize.Y = work.Bottom - work.Top;

        // These are physical pixels; MinWidth and MinHeight are device-independent units.
        var dpi = VisualTreeHelper.GetDpi(this);
        mmi.ptMinTrackSize.X = (int)Math.Ceiling(MinWidth * dpi.DpiScaleX);
        mmi.ptMinTrackSize.Y = (int)Math.Ceiling(MinHeight * dpi.DpiScaleY);
        Marshal.StructureToPtr(mmi, lParam, true);
    }

    // The sizes above are interpreted relative to the primary monitor, so on a
    // secondary monitor larger than the primary Windows can inflate them past the
    // screen. Only an oversized maximised window is touched.
    private static void KeepMaximizedInsideWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        if (!IsZoomed(hwnd)) return;

        var pos = Marshal.PtrToStructure<WindowPos>(lParam);
        if ((pos.Flags & SWP_NOSIZE) != 0 || pos.X <= MinimizedPosition) return;

        var target = new NativeMethods.RECT
        {
            Left = pos.X, Top = pos.Y, Right = pos.X + pos.Width, Bottom = pos.Y + pos.Height,
        };
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        IntPtr monitor = MonitorFromRect(ref target, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (!NativeMethods.GetMonitorInfo(monitor, ref mi)) return;

        int width = mi.rcWork.Right - mi.rcWork.Left;
        int height = mi.rcWork.Bottom - mi.rcWork.Top;
        if (pos.Width <= width && pos.Height <= height) return;

        pos.X = mi.rcWork.Left;
        pos.Y = mi.rcWork.Top;
        pos.Width = width;
        pos.Height = height;
        Marshal.StructureToPtr(pos, lParam, false);
    }

    private void UpdateMaxButtonGlyph()
    {
        // E922 = maximize, E923 = restore
        bool maximized = WindowState == WindowState.Maximized;
        MaxButton.Content = maximized ? "\uE923" : "\uE922";
        System.Windows.Automation.AutomationProperties.SetName(MaxButton, maximized ? "Restore" : "Maximize");
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestore(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr Hwnd;
        public IntPtr InsertAfter;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref NativeMethods.RECT rect, uint flags);
}
