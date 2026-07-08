using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using CallSentry.App.Models;

namespace CallSentry.App.Services;

/// <summary>
/// Owns the system tray icon (NotifyIcon, via UseWindowsForms). The icon is generated
/// programmatically (a solid color dot) rather than shipping a static .ico asset, and its
/// color reflects AppState.OverallHealth. The context menu exposes: open the Shell window,
/// toggle the background service (placeholder), and exit the app.
/// </summary>
public class TrayService : IDisposable
{
    private readonly AppState _appState;
    private readonly Window _shellWindow;
    private readonly Action _onExit;
    private readonly NotifyIcon _notifyIcon;
    private string _lastHealth = "";

    public TrayService(AppState appState, Window shellWindow, Action onExit)
    {
        _appState = appState;
        _shellWindow = shellWindow;
        _onExit = onExit;

        var contextMenu = new ContextMenuStrip();
        contextMenu.Items.Add("Oynani ochish", null, (_, _) => ShowShell());
        contextMenu.Items.Add("Xizmatni to'xtatish/yoqish", null, (_, _) => ToggleService());
        contextMenu.Items.Add(new ToolStripSeparator());
        contextMenu.Items.Add("Chiqish", null, (_, _) => _onExit());

        _notifyIcon = new NotifyIcon
        {
            Icon = BuildIcon(ColorForHealth(_appState.OverallHealth)),
            Text = "CallSentry Desktop",
            Visible = true,
            ContextMenuStrip = contextMenu,
        };
        _notifyIcon.DoubleClick += (_, _) => ShowShell();

        _lastHealth = _appState.OverallHealth;
        _appState.PropertyChanged += OnAppStatePropertyChanged;
    }

    private void OnAppStatePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var health = _appState.OverallHealth;
        if (health == _lastHealth) return;
        _lastHealth = health;

        var oldIcon = _notifyIcon.Icon;
        _notifyIcon.Icon = BuildIcon(ColorForHealth(health));
        oldIcon?.Dispose();
    }

    private void ShowShell()
    {
        _shellWindow.Show();
        if (_shellWindow.WindowState == WindowState.Minimized)
        {
            _shellWindow.WindowState = WindowState.Normal;
        }
        _shellWindow.Activate();
    }

    private void ToggleService()
    {
        // TODO: wire to the real hosted service start/stop once available — placeholder
        // toggling of the observable state only, matching DashboardViewModel's stub.
        _appState.ServiceState = _appState.ServiceState == ServiceRunState.Running
            ? ServiceRunState.Stopped
            : ServiceRunState.Running;
    }

    private static Color ColorForHealth(string health) => health switch
    {
        "Green" => Color.MediumSeaGreen,
        "Yellow" => Color.Goldenrod,
        "Red" => Color.IndianRed,
        _ => Color.Gray,
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

    private static Icon BuildIcon(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(color);
            g.FillEllipse(brush, 2, 2, 28, 28);
        }

        // Icon.FromHandle wraps (but doesn't own) the raw HICON, so Dispose() on it alone
        // would leak the handle. Clone it into an independent Icon, then destroy the raw
        // handle immediately — the clone keeps working after that.
        var rawHandle = bitmap.GetHicon();
        try
        {
            using var wrapped = Icon.FromHandle(rawHandle);
            return (Icon)wrapped.Clone();
        }
        finally
        {
            DestroyIcon(rawHandle);
        }
    }

    public void Dispose()
    {
        _appState.PropertyChanged -= OnAppStatePropertyChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
