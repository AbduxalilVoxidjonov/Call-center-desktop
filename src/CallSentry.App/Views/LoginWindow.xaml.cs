using System.Windows;
using System.Windows.Input;
using CallSentry.App.ViewModels;

namespace CallSentry.App.Views;

/// <summary>
/// Code-behind for LoginWindow. The integrator assigns DataContext to a LoginViewModel
/// instance (constructed via DI) after creating this window. Subscribe to the
/// LoginSucceeded event to close this window and show the ShellWindow.
/// </summary>
public partial class LoginWindow : Window
{
    /// <summary>Parameterless constructor kept for XAML/design-time tooling; DataContext must still be set by the caller.</summary>
    public LoginWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>Preferred constructor — the integrator passes the DI-resolved LoginViewModel directly.</summary>
    public LoginWindow(LoginViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    /// <summary>Raised after LoginViewModel.LoginSucceeded fires — the integrator wires this to show ShellWindow and close/dispose this window.</summary>
    public event EventHandler? LoginSucceeded;

    private LoginViewModel? ViewModel => DataContext as LoginViewModel;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is LoginViewModel oldVm) oldVm.LoginSucceeded -= OnViewModelLoginSucceeded;
        if (e.NewValue is LoginViewModel newVm) newVm.LoginSucceeded += OnViewModelLoginSucceeded;
    }

    private void OnViewModelLoginSucceeded()
    {
        LoginSucceeded?.Invoke(this, EventArgs.Empty);
    }

    private void UlanishButton_Click(object sender, RoutedEventArgs e)
    {
        TryLogin();
    }

    private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            TryLogin();
        }
    }

    private void TryLogin()
    {
        var vm = ViewModel;
        if (vm == null) return;

        vm.SetPassword(PasswordBox.Password);
        if (vm.LoginCommand.CanExecute(null))
        {
            vm.LoginCommand.Execute(null);
        }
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
