using System.Text.Json.Serialization;

namespace ProbeCast;

/// <summary>A target range in Fahrenheit. Either end can be left open.</summary>
public sealed record TargetBand(double? Low = null, double? High = null)
{
    [JsonIgnore] public bool IsSet => Low is not null || High is not null;

    // Compares at the displayed precision so the status always agrees with the number on screen.
    public string? Check(double? celsius)
    {
        if (!IsSet || celsius is not { } value)
            return null;

        double shown = Math.Round(ProbeTemperatures.ToFahrenheit(value), 1);
        return shown < Low ? "low" : shown > High ? "high" : "OK";
    }
}

public sealed record ProbeTargets(TargetBand Internal, TargetBand Ambient)
{
    public static ProbeTargets None { get; } = new(new TargetBand(), new TargetBand());

    [JsonIgnore] public bool IsSet => Internal.IsSet || Ambient.IsSet;
}

public sealed record TargetSettings(bool PerProbe, ProbeTargets Shared, Dictionary<string, ProbeTargets> Probes)
{
    public static TargetSettings None { get; } = new(false, ProbeTargets.None, []);

    public ProbeTargets For(string address) => !PerProbe ? Shared
        : Probes.TryGetValue(address, out var targets) ? targets : ProbeTargets.None;
}
