using System.Text.Json.Serialization;

namespace ProbeCast;

/// <summary>Stopwatch state that can be saved, so a running stopwatch survives closing the app.</summary>
public sealed record CookStopwatch(DateTimeOffset? StartedAt = null, TimeSpan Accumulated = default)
{
    [JsonIgnore] public bool IsRunning => StartedAt is not null;

    public TimeSpan Elapsed(DateTimeOffset now)
    {
        var current = StartedAt is { } started && now > started ? now - started : TimeSpan.Zero;
        return Accumulated + current;
    }

    public CookStopwatch Toggle(DateTimeOffset now) => IsRunning ? new(null, Elapsed(now)) : this with { StartedAt = now };

    public static string Format(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
        : $"{elapsed.Minutes}:{elapsed.Seconds:00}";
}
