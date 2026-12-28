namespace ProbeCast.Web;

internal sealed record DashboardFrame(string? CookTitle, int PollIntervalSeconds, long Time,
    DashboardProbe[] Probes, DashboardSample[] Samples, bool SharedTargets = true,
    CookStopwatch? Stopwatch = null)
{
    public static DashboardFrame Empty { get; } = new(null, 10, 0, [], []);

    public static DashboardFrame Create(string? cookTitle, int pollIntervalSeconds, DateTimeOffset now,
        IReadOnlyList<ProbeCard> cards, IEnumerable<ProbeSample> preview, bool sharedTargets,
        CookStopwatch stopwatch) =>
        new(cookTitle, pollIntervalSeconds, now.ToUnixTimeMilliseconds(),
            cards.Select(card => DashboardProbe.From(card)).ToArray(),
            preview.Select(DashboardSample.From).ToArray(), sharedTargets, stopwatch);
}

internal sealed record DashboardProbe(string Id, string Name, long Time, double? Food, double? Ambient,
    int? Battery, double?[] Tips, double? Electronics, int Signal, bool Weak, bool Stale,
    ProbeTargets Targets, string? FoodStatus, string? AmbientStatus, string? FoodTarget, string? AmbientTarget, int Color)
{
    public static DashboardProbe From(ProbeCard card)
    {
        var sample = card.Sample;
        var temperatures = sample.Temperatures;
        return new(sample.Address, sample.ProbeName, sample.Timestamp.ToUnixTimeMilliseconds(),
            Fahrenheit(temperatures.Food), Fahrenheit(temperatures.Ambient), sample.Battery,
            [Fahrenheit(temperatures.Tip1), Fahrenheit(temperatures.Tip2), Fahrenheit(temperatures.Tip3),
                Fahrenheit(temperatures.Tip4)],
            Fahrenheit(sample.ElectronicsCelsius), card.SignalDbm, card.IsWeak, card.IsStale,
            card.Targets, card.FoodStatus, card.AmbientStatus, card.FoodTarget, card.AmbientTarget,
            ProbeColors.IndexFor(sample.Address));
    }

    internal static double? Fahrenheit(double? celsius) => celsius is { } value
        ? Math.Round(ProbeTemperatures.ToFahrenheit(value), 1)
        : null;
}

internal sealed record DashboardSample(string Id, long Time, double? Food, double? Ambient, int Interval)
{
    public static DashboardSample From(ProbeSample sample) => new(sample.Address,
        sample.Timestamp.ToUnixTimeMilliseconds(), DashboardProbe.Fahrenheit(sample.Temperatures.Food),
        DashboardProbe.Fahrenheit(sample.Temperatures.Ambient), sample.PollIntervalSeconds);
}
