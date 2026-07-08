using System.Windows.Controls;
using CallSentry.App.ViewModels;

namespace CallSentry.App.Views;

/// <summary>DataContext is a SettingsViewModel, assigned by ShellWindow's constructor.</summary>
public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private void GatewaySmsPasswordBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
        {
            vm.SetGatewaySmsPassword(GatewaySmsPasswordBox.Password);
        }
    }
}
