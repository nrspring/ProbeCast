using Avalonia.Media;

namespace ProbeCast;

/// <summary>Gives each probe one color for the whole session, shared by the cards, graph and phone dashboard.</summary>
public static class ProbeColors
{
    private static readonly Color[] Palette =
    [
        Color.Parse("#FFC078"), Color.Parse("#77DACA"), Color.Parse("#A9BAFF"),
        Color.Parse("#F6A8D2"), Color.Parse("#D2DE88"), Color.Parse("#8AC4FF")
    ];
    private static readonly Dictionary<string, int> Assigned = [];

    public static int IndexFor(string address)
    {
        if (!Assigned.TryGetValue(address, out int index))
            Assigned[address] = index = Assigned.Count % Palette.Length;
        return index;
    }

    public static Color For(string address) => Palette[IndexFor(address)];
}

public sealed record ProbeSeries(string Name, IBrush Brush, IReadOnlyList<ProbeSample> Samples);

public sealed record PlotTarget(Color Color, TargetBand Band, bool Ambient);

public sealed record PlotModel(DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<ProbeSeries> Series)
{
    public static PlotModel Empty { get; } = new(DateTimeOffset.Now, DateTimeOffset.Now, []);

    private static readonly Color SharedTargetColor = Color.Parse("#AAB6C8");

    public IReadOnlyList<PlotTarget> Targets { get; init; } = [];

    public static PlotModel Create(IEnumerable<ProbeSample> samples, DateTimeOffset start, DateTimeOffset end,
        TargetSettings? targets = null)
    {
        var series = samples.GroupBy(sample => sample.Address).OrderBy(group => group.Key)
            .Select(group =>
            {
                var points = group.ToArray();
                return new ProbeSeries(points[^1].ProbeName, new SolidColorBrush(ProbeColors.For(group.Key)), points);
            })
            .ToArray();

        return new PlotModel(start, end > start.AddMinutes(1) ? end : start.AddMinutes(1), series)
        {
            Targets = targets is null ? [] : CreateTargets(targets, series)
        };
    }

    private static PlotTarget[] CreateTargets(TargetSettings targets, ProbeSeries[] series)
    {
        var bands = targets.PerProbe
            ? series.Select(item => (Color: ProbeColors.For(item.Samples[0].Address),
                Targets: targets.For(item.Samples[0].Address)))
            : [(SharedTargetColor, targets.Shared)];
        return bands.SelectMany(item => new[]
            {
                new PlotTarget(item.Color, item.Targets.Internal, false),
                new PlotTarget(item.Color, item.Targets.Ambient, true)
            })
            .Where(target => target.Band.IsSet).ToArray();
    }
}

public sealed record ProbeTip(string Label, string Temperature);

public sealed record ProbeCard(ProbeSample Sample, bool IsStale, ProbeTargets Targets,
    int SignalDbm, bool IsWeak)
{
    public string Name => Sample.ProbeName;
    public string AddressLabel => $"CQ60 · {Sample.Address[^4..]}";
    // An old reading says nothing about the current temperature, so stale probes have no status.
    public string? FoodStatus => IsStale ? null : Targets.Internal.Check(Sample.Temperatures.Food);
    public string? AmbientStatus => IsStale ? null : Targets.Ambient.Check(Sample.Temperatures.Ambient);
    public string? FoodTarget => TargetLabel(Targets.Internal, FoodStatus);
    public string? AmbientTarget => TargetLabel(Targets.Ambient, AmbientStatus);
    public IBrush FoodTargetBrush => StatusBrush(FoodStatus);
    public IBrush AmbientTargetBrush => StatusBrush(AmbientStatus);
    public IBrush Brush => new SolidColorBrush(ProbeColors.For(Sample.Address));
    public double ReadingOpacity => IsStale ? 0.55 : 1;
    public string Food => FormatTemperature(Sample.Temperatures.Food);
    public string Ambient => FormatTemperature(Sample.Temperatures.Ambient);
    // Shown from the point toward the handle. The sensor order is not documented; tip 4 reads warmest in
    // use, which fits the end nearest the hot air.
    public IReadOnlyList<ProbeTip> Tips =>
    [
        new("Tip 1, nearest the point", FormatTemperature(Sample.Temperatures.Tip1)),
        new("Tip 2", FormatTemperature(Sample.Temperatures.Tip2)),
        new("Tip 3", FormatTemperature(Sample.Temperatures.Tip3)),
        new("Tip 4, nearest the handle", FormatTemperature(Sample.Temperatures.Tip4))
    ];
    public bool HasTips => Sample.Temperatures is not { Tip1: null, Tip2: null, Tip3: null, Tip4: null };
    public string Electronics => $"Electronics {FormatTemperature(Sample.ElectronicsCelsius)}";
    public string BatterySummary => Sample.Battery is { } battery ? $"Battery {battery}%" : "Battery —";
    public string Signal => $"Signal {SignalDbm} dBm";
    public string State => IsStale
        ? $"Last reading {Sample.Timestamp.ToLocalTime():h:mm:ss tt}"
        : IsWeak ? "Weak signal" : "Receiving";
    public IBrush SignalBrush => new SolidColorBrush(Color.Parse(IsWeak ? WarningColor : "#AAB6C8"));
    public IBrush BorderBrush => new SolidColorBrush(Color.Parse(IsWeak ? WarningColor : "#263143"));
    private const string WarningColor = "#FFE066";
    public IBrush StateBrush => new SolidColorBrush(Color.Parse(IsStale ? "#A7B1C1" : IsWeak ? WarningColor : "#77DACA"));

    private static string? TargetLabel(TargetBand band, string? status)
    {
        if (!band.IsSet)
            return null;

        string range = band switch
        {
            { Low: { } low, High: { } high } => $"target {low:0.#}–{high:0.#}°",
            { Low: { } low } => $"target {low:0.#}° or more",
            _ => $"target {band.High:0.#}° or less"
        };
        return status switch
        {
            "low" => "Low · " + range,
            "high" => "High · " + range,
            "OK" => "OK · " + range,
            _ => "T" + range[1..]
        };
    }

    private static IBrush StatusBrush(string? status) => new SolidColorBrush(Color.Parse(status switch
    {
        "low" => "#8AC4FF",
        "high" => "#FF9A9A",
        "OK" => "#77DACA",
        _ => "#AAB6C8"
    }));

    private static string FormatTemperature(double? celsius) =>
        celsius is { } value ? $"{ProbeTemperatures.ToFahrenheit(value):F1}°" : "—";
}
