using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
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
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
