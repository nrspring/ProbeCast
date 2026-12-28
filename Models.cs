namespace ProbeCast;

public readonly record struct ProbeTemperatures(double? Food, double? Ambient,
    double? Tip1 = null, double? Tip2 = null, double? Tip3 = null, double? Tip4 = null)
{
    public bool HasReading => Food is not null || Ambient is not null || Tip1 is not null
        || Tip2 is not null || Tip3 is not null || Tip4 is not null;

    public static double ToFahrenheit(double celsius) => celsius * 1.8 + 32;
}

internal sealed record ProbePacket(string Address, DateTimeOffset Timestamp, short Rssi,
    string? Name = null, ProbeTemperatures? Temperatures = null,
    int? Battery = null, double? ElectronicsCelsius = null);

public sealed record ProbeSample(string Address, string ProbeName, DateTimeOffset Timestamp,
    ProbeTemperatures Temperatures, int? Battery, double? ElectronicsCelsius, short Rssi,
    int PollIntervalSeconds = 5);

/// <summary>Smooths noisy Bluetooth signal readings and decides when a probe is close to dropping out.</summary>
internal sealed class SignalMonitor
{
    public const int WeakBelow = -85;
    // The warning clears a little higher than it starts, so it does not flicker around the limit.
    public const int RecoversAbove = -80;
    private const double Smoothing = 0.25;
    private double? _average;

    public bool IsWeak { get; private set; }
    public int Average => (int)Math.Round(_average ?? 0);

    public void Add(short rssi)
    {
        _average = _average is { } average ? average + (rssi - average) * Smoothing : rssi;
        IsWeak = IsWeak ? _average <= RecoversAbove : _average < WeakBelow;
    }
}

public sealed record PollInterval(int Seconds, string Label)
{
    public TimeSpan Duration => TimeSpan.FromSeconds(Seconds);
}

public sealed record Cook(long Id, string Title, DateTimeOffset StartedAt, DateTimeOffset? EndedAt)
{
    public string LocalStart => StartedAt.ToLocalTime().ToString("MMM d, yyyy  h:mm tt");
}
