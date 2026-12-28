using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ProbeCast;

public sealed partial class MainWindowViewModel
{
    // Faster than once a second so the display never skips a second.
    private readonly DispatcherTimer _stopwatchTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private CookStopwatch _stopwatch = new();

    [ObservableProperty] private string _stopwatchText = CookStopwatch.Format(TimeSpan.Zero);

    public bool StopwatchRunning => _stopwatch.IsRunning;
    public string StopwatchAction => StopwatchRunning ? "Pause" : _stopwatch.Accumulated > TimeSpan.Zero ? "Resume" : "Start";
    public string StopwatchActionName => $"{StopwatchAction} stopwatch";

    private void LoadStopwatch()
    {
        _stopwatchTimer.Tick += (_, _) => ShowStopwatch();
        _stopwatch = _settings.Stopwatch ?? new();
        StopwatchChanged();
    }

    [RelayCommand]
    private void ToggleStopwatch() => SetStopwatch(_stopwatch.Toggle(DateTimeOffset.UtcNow));

    // Only available while paused, so one stray click cannot lose the time on a long cook.
    private bool CanResetStopwatch() => !_stopwatch.IsRunning && _stopwatch.Accumulated > TimeSpan.Zero;

    [RelayCommand(CanExecute = nameof(CanResetStopwatch))]
    private void ResetStopwatch() => SetStopwatch(new());

    private void SetStopwatch(CookStopwatch stopwatch)
    {
        _stopwatch = stopwatch;
        StopwatchChanged();
        try
        {
            SaveSettings(_settings with { Stopwatch = stopwatch });
        }
        catch (Exception exception)
        {
            StorageStatus = $"The stopwatch works, but its time could not be saved. {exception.Message}";
        }
    }

    private void StopwatchChanged()
    {
        _stopwatchTimer.IsEnabled = _stopwatch.IsRunning;
        ShowStopwatch();
        OnPropertyChanged(nameof(StopwatchRunning));
        OnPropertyChanged(nameof(StopwatchAction));
        OnPropertyChanged(nameof(StopwatchActionName));
        ResetStopwatchCommand.NotifyCanExecuteChanged();
    }

    private void ShowStopwatch() => StopwatchText = CookStopwatch.Format(_stopwatch.Elapsed(DateTimeOffset.UtcNow));
}
