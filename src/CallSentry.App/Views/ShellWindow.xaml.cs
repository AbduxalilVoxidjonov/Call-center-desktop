using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using CallSentry.App.ViewModels;

namespace CallSentry.App.Views;

/// <summary>
/// Main app window: custom-chrome title bar + sidebar nav + one of three pre-instantiated
/// content UserControls shown at a time. Closing this window (title bar X, Alt+F4, etc.)
/// minimizes to tray instead of exiting — only the tray icon's "Chiqish" menu item (owned by
/// the integrator, wired to Application.Current.Shutdown()) truly closes the app. Call
/// ShellWindow.AllowRealExit() from that handler before shutdown so OnClosing doesn't re-cancel it.
/// </summary>
public partial class ShellWindow : Window
{
    private readonly ShellViewModel _shellViewModel;
    private bool _exitRequested;

    /// <summary>Parameterless constructor kept for XAML/design-time tooling; use the full constructor in real wiring.</summary>
    public ShellWindow()
    {
        InitializeComponent();
        _shellViewModel = new ShellViewModel();
        DataContext = _shellViewModel;

        SourceInitialized += ShellWindow_SourceInitialized;
        StateChanged += (_, _) => UpdateMaximizeGlyph();
        UpdateMaximizeGlyph();
    }

    public ShellWindow(
        ShellViewModel shellViewModel,
        DashboardViewModel dashboardViewModel,
        HistoryViewModel historyViewModel,
        SettingsViewModel settingsViewModel) : this()
    {
        _shellViewModel = shellViewModel;
        DataContext = _shellViewModel;

        DashboardViewInstance.DataContext = dashboardViewModel;
        HistoryViewInstance.DataContext = historyViewModel;
        SettingsViewInstance.DataContext = settingsViewModel;

        dashboardViewModel.NavigateToHistoryRequested += () => _shellViewModel.SelectedTab = ShellTab.History;
        dashboardViewModel.NavigateToSettingsRequested += () => _shellViewModel.SelectedTab = ShellTab.Settings;

        // "Chiqish" in either the Dashboard button row or the Settings > Hisob tab exits the
        // whole app — the integrator should point both at the same shutdown path used by the
        // tray icon's "Chiqish" menu item (see TrayService's onExit callback).
        dashboardViewModel.ExitRequested += () => ExitRequested?.Invoke();
        settingsViewModel.LogoutRequested += () => ExitRequested?.Invoke();
    }

    /// <summary>Raised when the user asks to exit from within the Shell (Dashboard "Chiqish" or Settings "Chiqish"). The integrator wires this to the same shutdown path as the tray icon's "Chiqish" menu item.</summary>
    public event Action? ExitRequested;

    /// <summary>Call before Application.Current.Shutdown() so OnClosing lets the window actually close instead of hiding it.</summary>
    public void AllowRealExit() => _exitRequested = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exitRequested)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void UpdateMaximizeGlyph()
    {
        // Segoe MDL2 Assets: E922 = ChromeMaximize (rendered when Normal, offering to maximize),
        // E923 = ChromeRestore (rendered when Maximized, offering to restore back down).
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "" : "";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// WPF's WindowChrome, combined with WindowState=Maximized, has a long-standing bug: the
    /// maximized window is sized to the full monitor bounds instead of the monitor's work area,
    /// so content is pushed under the taskbar and past screen edges (looks "clipped/scattered").
    /// The standard fix is to intercept WM_GETMINMAXINFO and compute the correct maximized
    /// bounds/position from the work area ourselves.
    /// </summary>
    private void ShellWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
    }

    private static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024;
        if (msg == WM_GETMINMAXINFO)
        {
            ApplyWorkAreaMinMaxInfo(hwnd, lParam);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private static void ApplyWorkAreaMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);

        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var monitorInfo = new MONITORINFO();
            monitorInfo.cbSize = Marshal.SizeOf<MONITORINFO>();
            GetMonitorInfo(monitor, ref monitorInfo);

            var workArea = monitorInfo.rcWork;
            var monitorArea = monitorInfo.rcMonitor;

            mmi.ptMaxPosition.X = Math.Abs(workArea.Left - monitorArea.Left);
            mmi.ptMaxPosition.Y = Math.Abs(workArea.Top - monitorArea.Top);
            mmi.ptMaxSize.X = Math.Abs(workArea.Right - workArea.Left);
            mmi.ptMaxSize.Y = Math.Abs(workArea.Bottom - workArea.Top);
        }

        Marshal.StructureToPtr(mmi, lParam, true);
    }

    private const int MONITOR_DEFAULTTONEAREST = 0x00000002;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }
}
