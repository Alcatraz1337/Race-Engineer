namespace RaceEngineer.Core.Strategy;

public sealed record StrategySettings
{
    /// <summary>Warn when estimated fuel laps drop below this.</summary>
    public float FuelLapsWarning { get; init; } = 2f;
    /// <summary>Warn when any tire's wear passes these levels (0 = new, 1 = gone).</summary>
    public float[] TireWearWarnings { get; init; } = [0.7f, 0.85f];
    public int FuelAverageLaps { get; init; } = 3;

    /// <summary>Master switch for live strategy calls, radio check, automatic debrief and the overlay row.</summary>
    public bool Enabled { get; init; } = true;
    public float PaceFadeSecondsPerLap { get; init; } = 0.25f;
    public int PaceMinLaps { get; init; } = 4;
    public float ConsistencyWindowSeconds { get; init; } = 0.25f;
    public float TyreLimit { get; init; } = 0.85f;
    public int ProjectionWarnLaps { get; init; } = 3;
    public float MistakeLossSeconds { get; init; } = 0.3f;
    public float PositionHoldSeconds { get; init; } = 3f;
    public float PuddleDepth { get; init; } = 0.2f;
    public int WetRepeatLaps { get; init; } = 5;
    public int DebriefAfterSeconds { get; init; } = 120;
    public int DebriefMinLaps { get; init; } = 3;
    public int DebriefMaxChars { get; init; } = 400;
    public int DebriefTimeoutSeconds { get; init; } = 15;
    public string RadioCheckHotkey { get; init; } = "Ctrl+Shift+F11";
    public string RaceStartHotkey { get; init; } = "Ctrl+Shift+F12";
}
