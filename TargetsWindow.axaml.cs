using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ProbeCast;

public partial class TargetsWindow : Window
{
    private readonly MainWindowViewModel? _owner;
    private readonly TargetRow _shared = new("", "All probes", ProbeTargets.None);
    private readonly TargetRow[] _probes = [];

    public TargetsWindow() => InitializeComponent();

    internal TargetsWindow(MainWindowViewModel owner) : this()
    {
        _owner = owner;
        var targets = owner.Targets;
        _shared = new TargetRow("", "All probes", targets.Shared);

        // Include saved probes that are out of range so their targets can still be edited.
        var names = targets.Probes.Keys.ToDictionary(address => address, address => $"Probe {address[^4..]}");
        foreach (var card in owner.ProbesOnScreen)
            names[card.Sample.Address] = card.Name;
        _probes = names.OrderBy(probe => probe.Key)
            .Select(probe => new TargetRow(probe.Key, probe.Value,
                targets.Probes.GetValueOrDefault(probe.Key, ProbeTargets.None)))
            .ToArray();

        SharedRows.ItemsSource = new[] { _shared };
        ProbeRows.ItemsSource = _probes;
        NoProbes.IsVisible = _probes.Length == 0;
        SharedMode.IsChecked = !targets.PerProbe;
        ProbeMode.IsChecked = targets.PerProbe;
    }

    private void Save(object? sender, RoutedEventArgs args)
    {
        try
        {
            var probes = _probes.Select(row => (row.Address, Targets: row.ToTargets()))
                .Where(probe => probe.Targets.IsSet)
                .ToDictionary(probe => probe.Address, probe => probe.Targets);
            _owner?.SaveTargets(new TargetSettings(ProbeMode.IsChecked == true, _shared.ToTargets(), probes));
            Close();
        }
        catch (Exception exception)
        {
            ErrorText.Text = exception.Message;
            ErrorText.IsVisible = true;
        }
    }

    private void Cancel(object? sender, RoutedEventArgs args) => Close();
}

public sealed partial class TargetRow(string address, string name, ProbeTargets targets) : ObservableObject
{
    [ObservableProperty] private decimal? _internalLow = (decimal?)targets.Internal.Low;
    [ObservableProperty] private decimal? _internalHigh = (decimal?)targets.Internal.High;
    [ObservableProperty] private decimal? _ambientLow = (decimal?)targets.Ambient.Low;
    [ObservableProperty] private decimal? _ambientHigh = (decimal?)targets.Ambient.High;

    public string Address { get; } = address;
    public string Name { get; } = name;

    public ProbeTargets ToTargets() => new(
        Band("internal", InternalLow, InternalHigh), Band("ambient", AmbientLow, AmbientHigh));

    private TargetBand Band(string label, decimal? low, decimal? high) => low >= high
        ? throw new InvalidOperationException($"{Name}: the {label} low must be below the high.")
        : new TargetBand((double?)low, (double?)high);
}
