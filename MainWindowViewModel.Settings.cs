using CommunityToolkit.Mvvm.ComponentModel;
using ProbeCast.Data;

namespace ProbeCast;

public sealed partial class MainWindowViewModel
{
    private AppSettings _settings = new();
    private readonly List<Cook> _allCooks = [];

    [ObservableProperty] private string _databasePath = "";
    [ObservableProperty] private string _historyQuery = "";
    [ObservableProperty] private string _historyEmptyMessage = "Choose a database to see your cooks.";
    [ObservableProperty] private string _historyStatus = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeleteCook))]
    [NotifyPropertyChangedFor(nameof(CanChangeDatabase))]
    private bool _isDeleting;

    public bool CanChangeDatabase => !IsBusy && !IsRecording && !IsDeleting;
    public bool CanDeleteCook => SelectedCook is not null && !IsBusy && !IsDeleting;
    public bool WifiEnabled => _settings.WifiEnabled;
    public int WifiPort => _settings.WifiPort;
    public TargetSettings Targets => _settings.Targets ?? TargetSettings.None;

    public void SaveTargets(TargetSettings targets)
    {
        SaveSettings(_settings with { Targets = targets });
        UpdateLiveReadings();
    }

    private void LoadSettings()
    {
        try
        {
            _settings = SettingsStore.Load();
            DatabasePath = _settings.DatabasePath ?? "";
        }
        catch (Exception exception)
        {
            StorageStatus = $"Could not read ProbeCast settings. {exception.Message}";
        }

        OnPropertyChanged(nameof(WifiEnabled));
        DashboardStatus = WifiEnabled ? "Starting Wi-Fi dashboard" : "Wi-Fi casting is off.";
    }

    public async Task<bool> OpenDatabaseAsync(string path, bool create)
    {
        if (!CanChangeDatabase)
            return false;

        IsBusy = true;
        try
        {

            var store = new CookStore(path);
            var cooks = await Task.Run(() =>
            {
                store.Initialize(create);
                return store.GetCooks();
            });

            SaveSettings(_settings with { DatabasePath = store.DatabasePath });
            _store = store;
            DatabasePath = store.DatabasePath;
            SelectedCook = null;
            _allCooks.Clear();
            _allCooks.AddRange(cooks);
            HistoryQuery = "";
            RefreshCookList();
            HistoryStatus = "";
            DatabaseReady = true;
            StorageStatus = "Enter a title to save a cook.";
            return true;
        }
        catch (Exception exception)
        {
            StorageStatus = $"Could not open cook database. {exception.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task DeleteCookAsync(Cook cook)
    {
        if (!CanDeleteCook || SelectedCook != cook || _store is not { } store)
            return;

        IsDeleting = true;
        try
        {
            await Task.Run(() => store.DeleteCook(cook.Id));
            if (SelectedCook?.Id == cook.Id)
                SelectedCook = null;

            _allCooks.RemoveAll(item => item.Id == cook.Id);
            RefreshCookList();
            HistoryStatus = "Cook deleted.";
        }
        catch (Exception exception)
        {
            HistoryStatus = $"Could not delete the cook. {exception.Message}";
        }
        finally
        {
            IsDeleting = false;
        }
    }

    partial void OnHistoryQueryChanged(string value) => RefreshCookList();

    private void RefreshCookList()
    {
        var selected = SelectedCook;
        string query = HistoryQuery.Trim();
        Cooks.Clear();
        foreach (var cook in _allCooks.Where(cook => cook.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            Cooks.Add(cook);

        SelectedCook = selected is not null && Cooks.Contains(selected) ? selected : null;
        HasNoCooks = Cooks.Count == 0;
        HistoryEmptyMessage = !DatabaseReady && _store is null ? "Choose a database to see your cooks."
            : query.Length > 0 ? "No cooks match your search." : "No saved cooks yet.";
    }

    private void SaveSettings(AppSettings settings)
    {
        SettingsStore.Save(settings);
        _settings = settings;
        OnPropertyChanged(nameof(WifiEnabled));
    }

    public async Task ApplyWifiSettingsAsync(bool enabled, int port)
    {
        if (!Web.WindowsFirewall.ValidPort(port))
            throw new ArgumentOutOfRangeException(nameof(port), "Enter a port between 1 and 65535.");

        SaveSettings(_settings with { WifiEnabled = enabled, WifiPort = port });
        await _dashboardUpdate;
        if (!enabled)
        {
            _dashboardUpdate = _dashboard.DisposeAsync().AsTask();
            await _dashboardUpdate;
            SetDashboardAddress(null);
            DashboardStatus = "Wi-Fi casting is off.";
            return;
        }

        _nextDashboardCheck = DateTimeOffset.MinValue;
        MaintainDashboard(DateTimeOffset.UtcNow);
        await _dashboardUpdate;
    }
}
