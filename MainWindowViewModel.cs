using System.Collections.ObjectModel;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProbeCast.Bluetooth;
using ProbeCast.Data;
using ProbeCast.Web;
using QRCoder;

namespace ProbeCast;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private static readonly PollInterval[] PollOptions =
    [
        new(10, "10 seconds"),
        new(20, "20 seconds"),
        new(30, "30 seconds"),
        new(60, "1 minute")
    ];

    private static readonly TimeSpan WriteInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PreviewLength = TimeSpan.FromMinutes(30);

    private static readonly IBrush LiveBrush = new SolidColorBrush(Color.Parse("#77DACA"));
    private static readonly IBrush SearchingBrush = new SolidColorBrush(Color.Parse("#FFC078"));

    private CookStore? _store;
    private readonly ProbeScanner _scanner = new();
    private readonly DashboardServer _dashboard = new();
    private readonly Dictionary<string, ProbeState> _probes = new();
    private readonly List<ProbeSample> _preview = [];
    private readonly List<ProbeSample> _recorded = [];
    private readonly List<ProbeSample> _pending = [];
    private readonly DispatcherTimer _timer;
    private Task<bool> _write = Task.FromResult(true);
    private Task _dashboardUpdate = Task.CompletedTask;
    private DateTimeOffset _nextDashboardCheck;
    private DateTimeOffset _nextWriteAt;
    private DateTimeOffset _startedPreviewAt;
    private Cook? _activeCook;
    private int _historyRequest;
    private bool _disposed;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartRecordingCommand))]
    private string _cookTitle = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartRecordingCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopRecordingCommand))]
    [NotifyPropertyChangedFor(nameof(CanEditTitle))]
    [NotifyPropertyChangedFor(nameof(CanChangeDatabase))]
    private bool _isRecording;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartRecordingCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopRecordingCommand))]
    [NotifyPropertyChangedFor(nameof(CanEditTitle))]
    [NotifyPropertyChangedFor(nameof(CanChangeDatabase))]
    [NotifyPropertyChangedFor(nameof(CanDeleteCook))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartRecordingCommand))]
    private bool _databaseReady;

    [ObservableProperty] private bool _needsBluetoothRetry;

    [ObservableProperty] private bool _showAmbient = true;
    [ObservableProperty] private string _dashboardUrl = "";
    [ObservableProperty] private string _dashboardStatus = "Wi-Fi casting is off.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDashboard))]
    private Bitmap? _dashboardQr;
    [ObservableProperty] private PollInterval _selectedPollInterval = PollOptions[0];
    [ObservableProperty] private bool _hasNoCooks = true;
    [ObservableProperty] private bool _hasNoProbes = true;
    [ObservableProperty] private string _bluetoothStatus = "Starting Bluetooth";
    [ObservableProperty] private string _storageStatus = "Choose a database location to record cooks.";
    [ObservableProperty] private string _timelineTitle = "Live preview";
    [ObservableProperty] private string _timelineDetail = "Last 30 minutes · local time";
    [ObservableProperty] private string _plotEmptyText = "Waiting for probe readings";
    [ObservableProperty] private string _probeCount = "Looking for probes";
    // Up to three cards share the available width. More than that scroll.
    [ObservableProperty] private ScrollBarVisibility _probeScroll = ScrollBarVisibility.Disabled;
    [ObservableProperty] private IBrush _probeCountBrush = SearchingBrush;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeleteCook))]
    [NotifyPropertyChangedFor(nameof(IsViewingCook))]
    private Cook? _selectedCook;
    [ObservableProperty] private PlotModel _plot = PlotModel.Empty;
    [ObservableProperty] private IReadOnlyList<ProbeCard> _probesOnScreen = [];

    public ObservableCollection<Cook> Cooks { get; } = [];
    public IReadOnlyList<PollInterval> PollIntervals => PollOptions;
    public bool CanEditTitle => !IsRecording && !IsBusy;
    public bool IsViewingCook => SelectedCook is not null;
    public bool HasDashboard => DashboardQr is not null;

    public MainWindowViewModel()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateLiveReadings();
    }

    public async Task InitializeAsync()
    {
        LoadSettings();
        LoadStopwatch();
        _startedPreviewAt = DateTimeOffset.UtcNow;
        RetryBluetooth();
        _timer.Start();
        MaintainDashboard(_startedPreviewAt);
        if (!string.IsNullOrWhiteSpace(DatabasePath))
            await OpenDatabaseAsync(DatabasePath, create: false);
    }

    [RelayCommand]
    private void RetryBluetooth()
    {
        _scanner.Start();
        UpdateBluetoothStatus();
    }

    private bool CanStart() => DatabaseReady && !IsRecording && !IsBusy
        && CookTitle.Trim().Length is >= 1 and <= CookStore.MaxTitleLength;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartRecordingAsync()
    {
        if (!CanStart() || _store is not { } store)
            return;

        IsBusy = true;
        try
        {
            string title = CookTitle.Trim();
            _activeCook = await Task.Run(() => store.StartCook(title));
            _recorded.Clear();
            foreach (var state in _probes.Values)
                state.LastRecordedAt = default;

            _nextWriteAt = DateTimeOffset.UtcNow;
            IsRecording = true;
            SelectedCook = null;
            StorageStatus = "Recording · waiting for fresh probe readings.";
            UpdateLivePlot(DateTimeOffset.UtcNow);
        }
        catch (Exception exception)
        {
            StorageStatus = $"Could not start the cook. {exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanStop() => IsRecording && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopRecordingAsync()
    {
        var cook = _activeCook;
        if (cook is null || IsBusy || _store is not { } store)
            return;

        IsBusy = true;
        try
        {
            await _write;
            if (_pending.Count > 0 && !await WritePendingAsync(cook.Id))
                return;

            var saved = await Task.Run(() => store.EndCook(cook));
            _activeCook = null;
            IsRecording = false;
            _allCooks.Insert(0, saved);
            HistoryQuery = "";
            RefreshCookList();
            CookTitle = "";
            SelectedCook = saved;
            StorageStatus = $"Saved {_recorded.Count:N0} readings.";
        }
        catch (Exception exception)
        {
            StorageStatus = $"Could not finish the cook. {exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> FinishBeforeCloseAsync()
    {
        if (IsBusy || IsDeleting)
            return false;

        if (IsRecording)
            await StopRecordingAsync();

        if (IsRecording)
            return false;

        _timer.Stop();
        await _dashboardUpdate;
        await _dashboard.DisposeAsync();
        return true;
    }

    [RelayCommand]
    private void ShowLive() => SelectedCook = null;

    partial void OnSelectedCookChanged(Cook? value)
    {
        int request = ++_historyRequest;
        if (value is null)
        {
            UpdateLivePlot(DateTimeOffset.UtcNow);
            return;
        }

        TimelineTitle = value.Title;
        TimelineDetail = value.LocalStart;
        PlotEmptyText = "Loading saved readings";
        Plot = PlotModel.Empty;
        if (_store is { } store)
            _ = LoadCookAsync(store, value, request);
    }

    private async Task LoadCookAsync(CookStore store, Cook cook, int request)
    {
        try
        {
            var samples = await Task.Run(() => store.GetSamples(cook.Id));
            if (request != _historyRequest || _disposed)
                return;

            var end = cook.EndedAt ?? (samples.Count > 0 ? samples[^1].Timestamp : cook.StartedAt);
            Plot = PlotModel.Create(samples, cook.StartedAt, end);
            PlotEmptyText = "This cook has no recorded readings";
            TimelineDetail = $"{cook.LocalStart} · {samples.Count:N0} readings";
            if (cook.EndedAt is null)
                TimelineDetail += " · recording interrupted";
        }
        catch (Exception exception)
        {
            if (request == _historyRequest && !_disposed)
                PlotEmptyText = $"Could not read this cook. {exception.Message}";
        }
    }

    private void UpdateLiveReadings()
    {
        var now = DateTimeOffset.UtcNow;
        while (_scanner.TryRead(out var packet) && packet is not null)
        {
            if (!_probes.TryGetValue(packet.Address, out var state))
            {
                state = new ProbeState(packet.Address);
                _probes.Add(packet.Address, state);
            }

            state.Update(packet);
        }

        var cards = new List<ProbeCard>();
        var poll = SelectedPollInterval;
        var targets = Targets;
        int receiving = 0;
        foreach (var state in _probes.Values.OrderBy(probe => probe.Address))
        {
            if (state.Snapshot() is not { } sample)
                continue;

            bool stale = now - sample.Timestamp > StaleAfter;
            cards.Add(new ProbeCard(sample, stale, targets.For(sample.Address),
                state.Signal.Average, state.Signal.IsWeak && !stale));
            if (stale)
                continue;

            receiving++;
            sample = sample with { PollIntervalSeconds = poll.Seconds };
            if (sample.Timestamp - state.LastPlottedAt >= poll.Duration)
            {
                state.LastPlottedAt = sample.Timestamp;
                _preview.Add(sample);
            }

            if (_activeCook is { } cook && !IsBusy && sample.Timestamp >= cook.StartedAt
                && sample.Timestamp - state.LastRecordedAt >= poll.Duration)
            {
                state.LastRecordedAt = sample.Timestamp;
                _recorded.Add(sample);
                _pending.Add(sample);
            }
        }

        ProbeScroll = cards.Count > 3 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        ProbesOnScreen = cards;
        ProbeCount = receiving switch
        {
            0 => "Looking for probes",
            1 => "1 probe live",
            _ => $"{receiving} probes live"
        };
        ProbeCountBrush = receiving > 0 ? LiveBrush : SearchingBrush;
        HasNoProbes = cards.Count == 0;
        UpdateBluetoothStatus();

        var oldest = now - PreviewLength;
        _preview.RemoveAll(sample => sample.Timestamp < oldest);
        MaintainDashboard(now);
        if (WifiEnabled)
            _dashboard.Publish(DashboardFrame.Create(_activeCook?.Title, poll.Seconds, now, cards, _preview, !targets.PerProbe, _stopwatch));
        if (SelectedCook is null)
            UpdateLivePlot(now);

        if (_activeCook is { } active && !IsBusy && _pending.Count > 0
            && _write.IsCompleted && now >= _nextWriteAt)
        {
            _nextWriteAt = now + WriteInterval;
            _write = WritePendingAsync(active.Id);
        }
    }

    private void MaintainDashboard(DateTimeOffset now)
    {
        if (!WifiEnabled || now < _nextDashboardCheck || !_dashboardUpdate.IsCompleted)
            return;

        _nextDashboardCheck = now.AddSeconds(5);
        _dashboardUpdate = RefreshDashboardAsync();
    }

    private async Task RefreshDashboardAsync()
    {
        try
        {
            int port = WifiPort;
            var (address, status) = await Task.Run(() => _dashboard.RefreshAsync(port));
            DashboardStatus = status;
            SetDashboardAddress(address);
        }
        catch (Exception exception)
        {
            DashboardStatus = $"Wi-Fi dashboard unavailable. {exception.Message}";
        }
    }

    private void SetDashboardAddress(Uri? address)
    {
        var url = address?.AbsoluteUri ?? "";
        if (DashboardUrl == url)
            return;

        var oldQr = DashboardQr;
        DashboardQr = address is null ? null : CreateDashboardQr(url);
        DashboardUrl = url;
        oldQr?.Dispose();
    }

    private static Bitmap CreateDashboardQr(string address)
    {
        using var data = QRCodeGenerator.GenerateQrCode(address, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        using var image = new MemoryStream(qr.GetGraphic(8));
        return new Bitmap(image);
    }

    private void UpdateBluetoothStatus()
    {
        BluetoothStatus = _scanner.Status;
        NeedsBluetoothRetry = BluetoothStatus.StartsWith("Bluetooth stopped", StringComparison.Ordinal)
            || BluetoothStatus.StartsWith("Bluetooth unavailable", StringComparison.Ordinal);
    }

    private async Task<bool> WritePendingAsync(long cookId)
    {
        var batch = _pending.ToArray();
        if (batch.Length == 0)
            return true;
        if (_store is not { } store)
            return false;

        try
        {
            await Task.Run(() => store.SaveSamples(cookId, batch));
            _pending.RemoveRange(0, batch.Length);
            StorageStatus = $"Recording · {_recorded.Count - _pending.Count:N0} readings saved.";
            return true;
        }
        catch (Exception exception)
        {
            StorageStatus = $"Readings are waiting to be saved. {exception.Message}";
            return false;
        }
    }

    private void UpdateLivePlot(DateTimeOffset now)
    {
        if (_activeCook is { } cook)
        {
            TimelineTitle = cook.Title;
            TimelineDetail = $"Recording · {cook.StartedAt.ToLocalTime():h:mm tt} start · local time";
            Plot = PlotModel.Create(_recorded, cook.StartedAt, now, Targets);
        }
        else
        {
            TimelineTitle = "Live preview";
            TimelineDetail = "Last 30 minutes · local time";
            var windowStart = now - PreviewLength;
            Plot = PlotModel.Create(_preview, _startedPreviewAt > windowStart ? _startedPreviewAt : windowStart, now, Targets);
        }

        PlotEmptyText = "Waiting for probe readings";
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _stopwatchTimer.Stop();
        _scanner.Dispose();
        DashboardQr?.Dispose();
    }

    private sealed class ProbeState(string address)
    {
        private ProbePacket? _measurement;
        private string? _name;
        private int? _battery;
        private double? _electronics;

        public string Address { get; } = address;
        public SignalMonitor Signal { get; } = new();
        public DateTimeOffset LastPlottedAt { get; set; }
        public DateTimeOffset LastRecordedAt { get; set; }

        public void Update(ProbePacket packet)
        {
            Signal.Add(packet.Rssi);
            _name = packet.Name ?? _name;
            _battery = packet.Battery ?? _battery;
            _electronics = packet.ElectronicsCelsius ?? _electronics;
            if (packet.Temperatures is not null && (_measurement is null || packet.Timestamp >= _measurement.Timestamp))
                _measurement = packet;
        }

        public ProbeSample? Snapshot() => _measurement is { Temperatures: { } temperatures } packet
            ? new ProbeSample(Address, _name ?? $"Probe {Address[^4..]}", packet.Timestamp, temperatures,
                _battery, _electronics, packet.Rssi)
            : null;
    }
}
