using System.Collections.ObjectModel;
using System.Windows.Threading;
using CallSentry.App.Common;
using CallSentry.App.Models;
using CallSentry.App.Services;
using CallSentry.App.Services.Contracts;

namespace CallSentry.App.ViewModels;

/// <summary>
/// Backs DashboardView. Wraps AppState with formatted/derived bindable properties and
/// re-raises change notifications whenever the underlying AppState changes.
/// </summary>
public class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly AppState _appState;
    private readonly ISipGatewayService? _sip;
    private readonly ICallDatabase? _db;
    private readonly DispatcherTimer _durationTimer;

    public DashboardViewModel(AppState appState, ISipGatewayService? sip = null, ICallDatabase? db = null)
    {
        _appState = appState;
        _sip = sip;
        _db = db;

        _appState.PropertyChanged += OnAppStatePropertyChanged;

        _durationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _durationTimer.Tick += (_, _) => OnPropertyChanged(nameof(ActiveCallDurationDisplay));

        ToggleServiceCommand = new RelayCommand(ToggleService);
        SyncNowCommand = new RelayCommand(SyncNow);
        OpenHistoryCommand = new RelayCommand(() => NavigateToHistoryRequested?.Invoke());
        OpenSettingsCommand = new RelayCommand(() => NavigateToSettingsRequested?.Invoke());
        ExitCommand = new RelayCommand(() => ExitRequested?.Invoke());
        DialCommand = new RelayCommand(async () => await DialAsync(), () => !IsDialing && !HasActiveCall && !string.IsNullOrWhiteSpace(DialNumber));
        KeypadPressCommand = new RelayCommand<string>(digit => DialNumber += digit);
        BackspaceCommand = new RelayCommand(() =>
        {
            if (DialNumber.Length > 0) DialNumber = DialNumber[..^1];
        });
        SelectRecentNumberCommand = new RelayCommand<string>(number =>
        {
            if (!string.IsNullOrEmpty(number)) DialNumber = number;
        });

        UpdateTimerState();
        _ = LoadRecentNumbersAsync();
    }

    /// <summary>Distinct remote numbers from local call history, most recent first — click one to fill DialNumber (redial).</summary>
    public ObservableCollection<string> RecentNumbers { get; } = new();

    public RelayCommand<string> KeypadPressCommand { get; }
    public RelayCommand BackspaceCommand { get; }
    public RelayCommand<string> SelectRecentNumberCommand { get; }

    private async Task LoadRecentNumbersAsync()
    {
        if (_db == null) return;

        try
        {
            var calls = await _db.GetHistoryAsync(limit: 200);
            var distinctNumbers = calls
                .Select(c => c.RemoteNumber)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct()
                .Take(15)
                .ToList();

            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                RecentNumbers.Clear();
                foreach (var number in distinctNumbers)
                {
                    RecentNumbers.Add(number);
                }
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "DashboardViewModel: failed to load recent numbers");
        }
    }

    private string _dialNumber = "";
    public string DialNumber
    {
        get => _dialNumber;
        set
        {
            if (SetField(ref _dialNumber, value))
            {
                DialCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private bool _isDialing;
    public bool IsDialing
    {
        get => _isDialing;
        set
        {
            if (SetField(ref _isDialing, value))
            {
                DialCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private string _dialResultMessage = "";
    public string DialResultMessage
    {
        get => _dialResultMessage;
        set => SetField(ref _dialResultMessage, value);
    }

    public RelayCommand DialCommand { get; }

    private async Task DialAsync()
    {
        if (_sip == null)
        {
            DialResultMessage = "✗ SIP xizmati mavjud emas.";
            return;
        }

        IsDialing = true;
        DialResultMessage = "";
        try
        {
            var number = DialNumber.Trim();
            var success = await _sip.DialAsync(number);
            DialResultMessage = success
                ? $"Qo'ng'iroq boshlandi: {number}"
                : "✗ Qo'ng'iroq qila olmadi (shlyuz ro'yxatdan o'tmagan yoki band).";
            if (success)
            {
                if (RecentNumbers.Contains(number)) RecentNumbers.Remove(number);
                RecentNumbers.Insert(0, number);
                DialNumber = "";
            }
        }
        catch (Exception ex)
        {
            DialResultMessage = $"✗ Xatolik: {ex.Message}";
        }
        finally
        {
            IsDialing = false;
        }
    }

    /// <summary>Raised when the "Tarixni ochish" button is clicked — the Shell/host wires this to switch the active tab.</summary>
    public event Action? NavigateToHistoryRequested;

    /// <summary>Raised when the "Sozlamalarni ochish" button is clicked — the Shell/host wires this to switch the active tab.</summary>
    public event Action? NavigateToSettingsRequested;

    /// <summary>Raised when the "Chiqish" button is clicked — the integrator wires this to the same exit path as the tray's "Chiqish" menu item.</summary>
    public event Action? ExitRequested;

    public RelayCommand ToggleServiceCommand { get; }
    public RelayCommand SyncNowCommand { get; }
    public RelayCommand OpenHistoryCommand { get; }
    public RelayCommand OpenSettingsCommand { get; }
    public RelayCommand ExitCommand { get; }

    public bool HasActiveCall => _appState.CurrentCall != null;

    public CallRecord? CurrentCall => _appState.CurrentCall;

    public string ActiveCallDurationDisplay
    {
        get
        {
            var call = _appState.CurrentCall;
            if (call == null) return "00:00";
            var start = call.AnsweredAt ?? call.StartedAt;
            var elapsed = DateTimeOffset.UtcNow - start;
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            return elapsed.TotalHours >= 1
                ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}"
                : $"{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        }
    }

    public bool IsLoggedIn => _appState.IsLoggedIn;
    public string AgentDisplayName => _appState.AgentDisplayName;

    public ConnectionState WsState => _appState.WsState;
    public SipRegistrationState SipState => _appState.SipState;
    public ServiceRunState ServiceState => _appState.ServiceState;

    public DateTimeOffset? LastSyncAt => _appState.LastSyncAt;
    public int PendingSyncCount => _appState.PendingSyncCount;
    public string OverallHealth => _appState.OverallHealth;

    // ---- Display-formatted strings for the status cards (Uzbek UI text) ----

    public string SessionStatusDisplay => IsLoggedIn ? "Onlayn" : "Oflayn";

    public string WsStateDisplay => WsState switch
    {
        ConnectionState.Connected => "Ulangan",
        ConnectionState.Connecting => "Ulanmoqda",
        _ => "Uzilgan",
    };

    public string SipStateDisplay => SipState switch
    {
        SipRegistrationState.Registered => "Ro'yxatdan o'tgan",
        SipRegistrationState.Registering => "Kutilmoqda",
        _ => "Uzilgan",
    };

    public string ServiceStateDisplay => ServiceState switch
    {
        ServiceRunState.Running => "Ishlamoqda",
        ServiceRunState.Starting => "Ishga tushirilmoqda",
        ServiceRunState.Stopping => "To'xtatilmoqda",
        _ => "To'xtatilgan",
    };

    public string ToggleServiceButtonText => ServiceState == ServiceRunState.Running
        ? "Xizmatni o'chirish"
        : "Xizmatni yoqish";

    public string LastSyncDisplay => LastSyncAt.HasValue
        ? LastSyncAt.Value.LocalDateTime.ToString("g")
        : "Hech qachon";

    private void OnAppStatePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.CurrentCall):
                OnPropertyChanged(nameof(HasActiveCall));
                OnPropertyChanged(nameof(CurrentCall));
                OnPropertyChanged(nameof(ActiveCallDurationDisplay));
                UpdateTimerState();
                DialCommand.RaiseCanExecuteChanged();
                break;
            case nameof(AppState.IsLoggedIn):
                OnPropertyChanged(nameof(IsLoggedIn));
                OnPropertyChanged(nameof(SessionStatusDisplay));
                break;
            case nameof(AppState.AgentDisplayName):
                OnPropertyChanged(nameof(AgentDisplayName));
                break;
            case nameof(AppState.WsState):
                OnPropertyChanged(nameof(WsState));
                OnPropertyChanged(nameof(WsStateDisplay));
                break;
            case nameof(AppState.SipState):
                OnPropertyChanged(nameof(SipState));
                OnPropertyChanged(nameof(SipStateDisplay));
                break;
            case nameof(AppState.ServiceState):
                OnPropertyChanged(nameof(ServiceState));
                OnPropertyChanged(nameof(ServiceStateDisplay));
                OnPropertyChanged(nameof(ToggleServiceButtonText));
                break;
            case nameof(AppState.LastSyncAt):
                OnPropertyChanged(nameof(LastSyncAt));
                OnPropertyChanged(nameof(LastSyncDisplay));
                break;
            case nameof(AppState.PendingSyncCount):
                OnPropertyChanged(nameof(PendingSyncCount));
                break;
            case nameof(AppState.OverallHealth):
                OnPropertyChanged(nameof(OverallHealth));
                break;
        }
    }

    private void UpdateTimerState()
    {
        if (HasActiveCall) _durationTimer.Start();
        else _durationTimer.Stop();
    }

    private void ToggleService()
    {
        // TODO: wire to the real background service start/stop once the hosting
        // integration (Microsoft.Extensions.Hosting IHostedService) is available —
        // for now this only flips the observable state so the UI reflects intent.
        _appState.ServiceState = _appState.ServiceState == ServiceRunState.Running
            ? ServiceRunState.Stopped
            : ServiceRunState.Running;
    }

    private void SyncNow()
    {
        // TODO: wire to OfflineQueueService.SyncNow() (or equivalent) once available.
    }

    public void Dispose()
    {
        _appState.PropertyChanged -= OnAppStatePropertyChanged;
        _durationTimer.Stop();
    }
}
