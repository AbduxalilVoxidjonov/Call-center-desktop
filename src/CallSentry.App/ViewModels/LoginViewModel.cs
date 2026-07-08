using CallSentry.App.Common;
using CallSentry.App.Models;
using CallSentry.App.Services.Contracts;

namespace CallSentry.App.ViewModels;

/// <summary>
/// Backs LoginWindow. PasswordBox.Password can't be data-bound in vanilla WPF, so the
/// View calls SetPassword(...) from code-behind right before invoking LoginCommand.
/// </summary>
public class LoginViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly ISecureStore _secureStore;
    private string _password = "";

    public LoginViewModel(IApiClient apiClient, ISecureStore secureStore)
    {
        _apiClient = apiClient;
        _secureStore = secureStore;

        // Pre-fill from any previously saved config, if present.
        var existing = _secureStore.LoadConfig();
        if (existing != null)
        {
            _serverUrl = existing.ServerUrl;
            _login = existing.Login;
        }

        LoginCommand = new RelayCommand(async () => await DoLoginAsync(), () => !IsBusy);
    }

    private string _serverUrl = "";
    public string ServerUrl
    {
        get => _serverUrl;
        set => SetField(ref _serverUrl, value);
    }

    private string _login = "";
    public string Login
    {
        get => _login;
        set => SetField(ref _login, value);
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetField(ref _isBusy, value))
            {
                LoginCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private string _errorMessage = "";
    public string ErrorMessage
    {
        get => _errorMessage;
        set => SetField(ref _errorMessage, value);
    }

    public RelayCommand LoginCommand { get; }

    /// <summary>Raised once login succeeds and secrets/config are persisted — the View closes itself and shows the Shell.</summary>
    public event Action? LoginSucceeded;

    /// <summary>Called from LoginWindow code-behind (PasswordBox isn't bindable) before invoking LoginCommand.</summary>
    public void SetPassword(string password) => _password = password;

    private async Task DoLoginAsync()
    {
        if (string.IsNullOrWhiteSpace(ServerUrl) || string.IsNullOrWhiteSpace(Login))
        {
            ErrorMessage = "Server manzili va login kiritilishi shart.";
            return;
        }

        IsBusy = true;
        ErrorMessage = "";
        try
        {
            var result = await _apiClient.LoginAsync(ServerUrl, Login, _password);

            _secureStore.SaveSecret(SecretKeys.AuthToken, result.Token);
            _secureStore.SaveConfig(new AppConfig
            {
                ServerUrl = ServerUrl,
                Login = Login,
                AgentId = result.AgentId,
                WsUrl = result.WsUrl,
            });

            LoginSucceeded?.Invoke();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Ulanib bo'lmadi: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
