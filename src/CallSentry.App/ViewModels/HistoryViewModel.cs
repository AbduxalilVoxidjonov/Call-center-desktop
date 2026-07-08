using System.Collections.ObjectModel;
using System.Windows;
using CallSentry.App.Common;
using CallSentry.App.Models;
using CallSentry.App.Services.Contracts;

namespace CallSentry.App.ViewModels;

/// <summary>Backs HistoryView — the master list + detail panel of past calls.</summary>
public class HistoryViewModel : ObservableObject
{
    private readonly ICallDatabase _db;

    public HistoryViewModel(ICallDatabase db)
    {
        _db = db;

        LoadCommand = new RelayCommand(async () => await LoadAsync());
        ResendCommand = new RelayCommand(async () => await ResendSelectedAsync(), () => SelectedCall != null && SelectedCall.SyncStatus != SyncStatus.Synced);

        Load();
    }

    public ObservableCollection<CallRecord> Calls { get; } = new();

    private CallRecord? _selectedCall;
    public CallRecord? SelectedCall
    {
        get => _selectedCall;
        set
        {
            if (SetField(ref _selectedCall, value))
            {
                OnPropertyChanged(nameof(HasSelectedCall));
                OnPropertyChanged(nameof(ShowResendButton));
                ResendCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>True when a row is selected — used to show/hide the right-side detail panel.</summary>
    public bool HasSelectedCall => SelectedCall != null;

    /// <summary>"Qayta yuborish" is only relevant while the selected call hasn't finished syncing.</summary>
    public bool ShowResendButton => SelectedCall != null && SelectedCall.SyncStatus != SyncStatus.Synced;

    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set => SetField(ref _searchText, value);
    }

    private DateTime? _fromDate;
    public DateTime? FromDate
    {
        get => _fromDate;
        set => SetField(ref _fromDate, value);
    }

    private DateTime? _toDate;
    public DateTime? ToDate
    {
        get => _toDate;
        set => SetField(ref _toDate, value);
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set => SetField(ref _isBusy, value);
    }

    /// <summary>Reloads Calls from the local SQLite history using the current search/date filters.</summary>
    public RelayCommand LoadCommand { get; }

    /// <summary>"Qayta yuborish" — re-enqueues the selected call's outbound sync. Wired up by the integrator once OfflineQueueService exposes a retry hook.</summary>
    public RelayCommand ResendCommand { get; }

    private async void Load() => await LoadAsync();

    private async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            DateTimeOffset? from = FromDate.HasValue ? new DateTimeOffset(FromDate.Value) : null;
            DateTimeOffset? to = ToDate.HasValue ? new DateTimeOffset(ToDate.Value.Date.AddDays(1).AddTicks(-1)) : null;
            var search = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText;

            var results = await _db.GetHistoryAsync(from, to, search);

            void Apply()
            {
                Calls.Clear();
                foreach (var call in results)
                {
                    Calls.Add(call);
                }
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(Apply);
            }
            else
            {
                Apply();
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ResendSelectedAsync()
    {
        var call = SelectedCall;
        if (call == null) return;

        call.SyncStatus = SyncStatus.Pending;
        await _db.UpdateCallAsync(call);
        await _db.EnqueueOutboxAsync(new OutboxItem
        {
            Type = "call_sync",
            CallLocalId = call.LocalId,
            PayloadJson = "{}",
            NextAttemptAt = DateTimeOffset.UtcNow
        });

        OnPropertyChanged(nameof(ShowResendButton));
    }
}
