using CallSentry.App.Common;

namespace CallSentry.App.ViewModels;

/// <summary>Which of the Shell's three sections is currently displayed.</summary>
public enum ShellTab
{
    Dashboard,
    History,
    Settings
}

/// <summary>Trivial holder for ShellWindow's currently-active nav section.</summary>
public class ShellViewModel : ObservableObject
{
    private ShellTab _selectedTab = ShellTab.Dashboard;
    public ShellTab SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (SetField(ref _selectedTab, value))
            {
                OnPropertyChanged(nameof(IsDashboardSelected));
                OnPropertyChanged(nameof(IsHistorySelected));
                OnPropertyChanged(nameof(IsSettingsSelected));
            }
        }
    }

    public bool IsDashboardSelected
    {
        get => SelectedTab == ShellTab.Dashboard;
        set { if (value) SelectedTab = ShellTab.Dashboard; }
    }

    public bool IsHistorySelected
    {
        get => SelectedTab == ShellTab.History;
        set { if (value) SelectedTab = ShellTab.History; }
    }

    public bool IsSettingsSelected
    {
        get => SelectedTab == ShellTab.Settings;
        set { if (value) SelectedTab = ShellTab.Settings; }
    }
}
