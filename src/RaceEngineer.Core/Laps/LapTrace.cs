using System.Numerics;

namespace RaceEngineer.Core.Laps;

/// <summary>One resampled point of a lap. Distance is the game's lap distance; Time is seconds since lap start.</summary>
public readonly record struct TracePoint(
    float Distance, float Time, Vector3 Position, float SpeedKmh, float Throttle, float Brake, int Gear);

/// <summary>A complete lap resampled at a fixed distance step.</summary>
public sealed class LapTrace
{
    public const float DefaultStep = 2f;

    public required ComboKey Combo { get; init; }
    public required int LapNumber { get; init; }
    /// <summary>Seconds.</summary>
    public required float LapTime { get; init; }
    public required IReadOnlyList<TracePoint> Points { get; init; }
    public DateTime RecordedAt { get; init; } = DateTime.Now;

    public float Length => Points.Count == 0 ? 0 : Points[^1].Distance;
}

public enum LapKind
{
    /// <summary>Started at speed on the line: a normal timed lap.</summary>
    Flying,
    /// <summary>Lap 0 started from standstill: race start (or pit out-lap).</summary>
    StandingStart,
    /// <summary>We didn't see the start of this lap (joined mid-lap).</summary>
    Partial,
}

public sealed class CompletedLap
{
    public required LapTrace Trace { get; init; }
    public required LapKind Kind { get; init; }
    /// <summary>Why the lap isn't usable (rewind, pause, short distance...). Empty when clean.</summary>
    public required IReadOnlyList<string> Problems { get; init; }
    public float? FuelAtStart { get; init; }
    public float? FuelAtEnd { get; init; }
    public TireQuad? TireWearAtEnd { get; init; }

    public bool IsClean => Problems.Count == 0;
    /// <summary>May become the personal best or the "previous lap" reference.</summary>
    public bool IsReferenceEligible => IsClean && Kind == LapKind.Flying;
    /// <summary>Worth coaching (race start laps are coached but never become references).</summary>
    public bool IsCoachable => IsClean && Kind != LapKind.Partial;
    public float? FuelUsed => FuelAtStart is { } s && FuelAtEnd is { } e && s >= e ? s - e : null;
}
