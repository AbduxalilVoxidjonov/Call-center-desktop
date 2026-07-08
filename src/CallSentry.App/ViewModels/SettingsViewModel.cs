using System.Diagnostics;
using System.Net.Sockets;
using CallSentry.App.Common;
using CallSentry.App.Models;
using CallSentry.App.Services;
using CallSentry.App.Services.Contracts;

namespace CallSentry.App.ViewModels;

/// <summary>
/// Backs SettingsView's four tabs (Hisob / GSM shlyuz / Xizmat / Diagnostika).
/// Note: the constructor takes an additional AppState parameter (beyond the two
/// interfaces named in the original spec) because the Diagnostika tab must bind to
/// AppState.RecentDiagnostics and the Hisob tab displays live agent/login state —
/// flagged for the integrator, see final task report.
/// </summary>
public class SettingsViewModel : ObservableObject
{
    private readonly ISecureStore _secureStore;
    private readonly AppState _appState;

    // Reserved for a future dedicated gateway "test connection" API; TestConnectionAsync
    // currently only does a TCP reachability probe since ISmsGatewayClient exposes no
    // non-destructive test/health method (only SendSmsAsync, which would send a real SMS).
    private readonly ISmsGatewayClient? _smsClient;

    private string _gatewaySmsPassword = "";

    public SettingsViewModel(ISecureStore secureStore, AppState appState, ISmsGatewayClient? smsClient = null)
    {
        _secureStore = secureStore;
        _appState = appState;
        _smsClient = smsClient;

        var config = _secureStore.LoadConfig() ?? new AppConfig();
        _serverUrl = config.ServerUrl;
        _login = config.Login;
        _agentId = config.AgentId;
        _sipListenPort = config.SipListenPort;
        _gatewayHost = config.GatewayHost;
        _gatewayHttpPort = config.GatewayHttpPort;
        _gatewaySmsUsername = config.GatewaySmsUsername;
        _autoStartWithWindows = StartupService.IsAutoStartEnabled();

        SaveCommand = new RelayCommand(Save);
        TestConnectionCommand = new RelayCommand(async () => await TestConnectionAsync());
        RestartServiceCommand = new RelayCommand(RestartService);
        LogoutCommand = new RelayCommand(Logout);
        OpenLogsFolderCommand = new RelayCommand(OpenLogsFolder);
    }

    public event Action? LogoutRequested;

    public RelayCommand SaveCommand { get; }
    public RelayCommand TestConnectionCommand { get; }
    public RelayCommand RestartServiceCommand { get; }
    public RelayCommand LogoutCommand { get; }
    public RelayCommand OpenLogsFolderCommand { get; }

    // ---- Hisob ----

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

    private string _agentId = "";
    public string AgentId
    {
        get => _agentId;
        set => SetField(ref _agentId, value);
    }

    // ---- GSM shlyuz ----

    private string _gatewayHost = "";
    public string GatewayHost
    {
        get => _gatewayHost;
        set => SetField(ref _gatewayHost, value);
    }

    private int _gatewayHttpPort = 80;
    public int GatewayHttpPort
    {
        get => _gatewayHttpPort;
        set => SetField(ref _gatewayHttpPort, value);
    }

    private int _sipListenPort = 5060;
    public int SipListenPort
    {
        get => _sipListenPort;
        set => SetField(ref _sipListenPort, value);
    }

    private string _gatewaySmsUsername = "";
    public string GatewaySmsUsername
    {
        get => _gatewaySmsUsername;
        set => SetField(ref _gatewaySmsUsername, value);
    }

    private string _testConnectionResult = "";
    public string TestConnectionResult
    {
        get => _testConnectionResult;
        set => SetField(ref _testConnectionResult, value);
    }

    /// <summary>Called from SettingsView code-behind (PasswordBox isn't bindable) whenever the field changes.</summary>
    public void SetGatewaySmsPassword(string password) => _gatewaySmsPassword = password;

    // ---- Xizmat ----

    private bool _autoStartWithWindows;
    public bool AutoStartWithWindows
    {
        get => _autoStartWithWindows;
        set
        {
            if (SetField(ref _autoStartWithWindows, value))
            {
                StartupService.SetAutoStart(value);
            }
        }
    }

    // ---- Diagnostika ----

    public System.Collections.ObjectModel.ObservableCollection<string> Diagnostics => _appState.RecentDiagnostics;

    private void Save()
    {
        _secureStore.SaveConfig(new AppConfig
        {
            ServerUrl = ServerUrl,
            Login = Login,
            AgentId = AgentId,
            SipListenPort = SipListenPort,
            GatewayHost = GatewayHost,
            GatewayHttpPort = GatewayHttpPort,
            GatewaySmsUsername = GatewaySmsUsername,
            AutoStartWithWindows = AutoStartWithWindows,
        });

        if (!string.IsNullOrEmpty(_gatewaySmsPassword))
        {
            _secureStore.SaveSecret(SecretKeys.GatewaySmsPassword, _gatewaySmsPassword);
        }
    }

    private async Task TestConnectionAsync()
    {
        TestConnectionResult = "Tekshirilmoqda...";
        try
        {
            if (string.IsNullOrWhiteSpace(GatewayHost))
            {
                TestConnectionResult = "✗ Host manzili kiritilmagan.";
                return;
            }

            // Lightweight TCP reachability probe — no gateway-specific "test connection"
            // API is exposed by ISmsGatewayClient (it only sends SMS), so this checks the
            // configured host/port pair is at least reachable on the network.
            using var client = new TcpClient();
            var connectTask = client.ConnectAsync(GatewayHost, GatewayHttpPort);
            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(5));
            var completed = await Task.WhenAny(connectTask, timeoutTask);

            if (completed == connectTask && client.Connected)
            {
                TestConnectionResult = "✓ Shlyuzga ulanish muvaffaqiyatli.";
            }
            else
            {
                TestConnectionResult = "✗ Shlyuzga ulanib bo'lmadi (vaqt tugadi).";
            }
        }
        catch (Exception ex)
        {
            TestConnectionResult = $"✗ Xatolik: {ex.Message}";
        }
    }

    /// <summary>
    /// Settings > Hisob's "Chiqish" — like Dashboard's "Chiqish", this exits the whole app
    /// (ShellWindow wires LogoutRequested to the same full-shutdown path as ExitRequested).
    /// The difference is this also clears the saved session first, so the app shows the
    /// Login screen instead of auto-reconnecting the next time it's launched.
    /// </summary>
    private void Logout()
    {
        _secureStore.ClearSecret(SecretKeys.AuthToken);
        _secureStore.SaveConfig(new AppConfig
        {
            ServerUrl = ServerUrl,
            GatewayHost = GatewayHost,
            GatewayHttpPort = GatewayHttpPort,
            GatewaySmsUsername = GatewaySmsUsername,
            SipListenPort = SipListenPort,
            AutoStartWithWindows = AutoStartWithWindows,
            // Login/AgentId/WsUrl intentionally cleared so IsLoggedIn is false on next launch.
        });
        LogoutRequested?.Invoke();
    }

    private void RestartService()
    {
        // TODO: wire to the real hosted service's Stop/Start once Program.cs exposes it —
        // for now this just cycles the observable ServiceState so the UI reflects intent.
        _appState.ServiceState = ServiceRunState.Stopping;
        _appState.ServiceState = ServiceRunState.Starting;
        _appState.ServiceState = ServiceRunState.Running;
    }

    private void OpenLogsFolder()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CallSentry", "logs");
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to open logs folder");
        }
    }
}
