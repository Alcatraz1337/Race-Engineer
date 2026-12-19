using RaceEngineer.Core.Analysis;

namespace RaceEngineer.Core.Coaching;

/// <summary>How often the lap coach speaks: "on" (every lap), "big" (new bests and big losses only) or "off".</summary>
public sealed record CoachSettings
{
    public string Mode { get; init; } = "on";
    /// <summary>In "big" mode, a corner losing at least this many seconds makes the lap worth a call.</summary>
    public float BigLossSeconds { get; init; } = 0.5f;

    public bool IsOff() => string.Equals(Mode, "off", StringComparison.OrdinalIgnoreCase);

    /// <summary>Unknown modes behave as "on".</summary>
    public static bool ShouldSpeak(CoachSettings c, LapReport r)
    {
        if (c.IsOff()) return false;
        if (!string.Equals(c.Mode, "big", StringComparison.OrdinalIgnoreCase)) return true;
        if (r.IsNewPersonalBest || r.IsFirstReference) return true;
        var corners = r.Primary?.Corners;
        return corners is { Count: > 0 } && corners.Max(x => x.TimeDelta) >= c.BigLossSeconds;
    }
}
