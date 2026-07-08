using CallSentry.App.Common;
using CallSentry.App.Models;

namespace CallSentry.App.Services;

/// <summary>
/// Central observable hub the whole app (tray icon, Dashboard, title bar) binds to.
/// Populated by WebSocketClient.StateChanged, SipGatewayService.RegistrationStateChanged /
/// CallStateChanged, and OfflineQueueService's sync counters. Single instance, registered
/// as a singleton in the DI container.
/// </summary>
public class AppState : ObservableObject
{
    private ConnectionState _wsState = ConnectionState.Disconnected;
    public ConnectionState WsState
    {
        get => _wsState;
        set => SetField(ref _wsState, value);
    }

    private SipRegistrationState _sipState = SipRegistrationState.Unregistered;
    public SipRegistrationState SipState
    {
        get => _sipState;
        set => SetField(ref _sipState, value);
    }

    private ServiceRunState _serviceState = ServiceRunState.Stopped;
    public ServiceRunState ServiceState
    {
        get => _serviceState;
        set => SetField(ref _serviceState, value);
    }

    private CallRecord? _currentCall;
    public CallRecord? CurrentCall
    {
        get => _currentCall;
        set => SetField(ref _currentCall, value);
    }

    private DateTimeOffset? _lastSyncAt;
    public DateTimeOffset? LastSyncAt
    {
        get => _lastSyncAt;
        set => SetField(ref _lastSyncAt, value);
    }

    private int _pendingSyncCount;
    public int PendingSyncCount
    {
        get => _pendingSyncCount;
        set => SetField(ref _pendingSyncCount, value);
    }

    private int _totalCallsToday;
    public int TotalCallsToday
    {
        get => _totalCallsToday;
        set => SetField(ref _totalCallsToday, value);
    }

    private bool _isLoggedIn;
    public bool IsLoggedIn
    {
        get => _isLoggedIn;
        set => SetField(ref _isLoggedIn, value);
    }

    private string _agentDisplayName = "";
    public string AgentDisplayName
    {
        get => _agentDisplayName;
        set => SetField(ref _agentDisplayName, value);
    }

    /// <summary>Overall glance-able health used to color the tray icon: green/yellow/red.</summary>
    public string OverallHealth
    {
        get
        {
            if (!IsLoggedIn) return "Gray";
            if (WsState == ConnectionState.Connected && SipState == SipRegistrationState.Registered) return "Green";
            if (WsState == ConnectionState.Connecting || SipState == SipRegistrationState.Registering) return "Yellow";
            return "Red";
        }
    }

    public void RaiseHealthChanged() => OnPropertyChanged(nameof(OverallHealth));

    /// <summary>Rolling list of recent WS/SIP diagnostic events, shown in Settings &gt; Diagnostika.</summary>
    public System.Collections.ObjectModel.ObservableCollection<string> RecentDiagnostics { get; } = new();
}
