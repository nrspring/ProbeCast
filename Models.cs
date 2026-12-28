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

public sealed record PollInterval(int Seconds, string Label)
{
    public TimeSpan Duration => TimeSpan.FromSeconds(Seconds);
}

public sealed record Cook(long Id, string Title, DateTimeOffset StartedAt, DateTimeOffset? EndedAt)
{
    public string LocalStart => StartedAt.ToLocalTime().ToString("MMM d, yyyy  h:mm tt");
}
