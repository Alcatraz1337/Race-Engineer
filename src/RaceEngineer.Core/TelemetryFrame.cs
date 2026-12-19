using System.Numerics;

namespace RaceEngineer.Core;

public readonly record struct TireQuad(float FL, float FR, float RL, float RR)
{
    public float Max => MathF.Max(MathF.Max(FL, FR), MathF.Max(RL, RR));
}

/// <summary>Identifies a car build. Same car upgraded to a different class/PI is a different combination.</summary>
public readonly record struct CarIdentity(int Ordinal, int Class, int PerformanceIndex);

/// <summary>Identifies a "game + car + track" combination for reference laps and corner maps.</summary>
public readonly record struct ComboKey(string Game, CarIdentity Car, int TrackId)
{
    public override string ToString() => $"{Game}:car{Car.Ordinal}-c{Car.Class}-pi{Car.PerformanceIndex}:track{TrackId}";
}

/// <summary>
/// Game-agnostic telemetry sample (~60 Hz). Fields a game doesn't provide are null;
/// rules depending on them disable themselves.
/// </summary>
public sealed record TelemetryFrame
{
    public required string Game { get; init; }
    /// <summary>Game clock, milliseconds. Monotonic within a session.</summary>
    public required long TimestampMs { get; init; }
    /// <summary>Meters driven since this lap started, as reported by the game.</summary>
    public required float LapDistance { get; init; }
    public required Vector3 Position { get; init; }
    public required float SpeedKmh { get; init; }
    /// <summary>0–1</summary>
    public required float Throttle { get; init; }
    /// <summary>0–1</summary>
    public required float Brake { get; init; }
    /// <summary>-1–1. Never use for track logic (pad input is noisy).</summary>
    public required float Steer { get; init; }
    /// <summary>-1 reverse, 0 neutral, 1..n forward.</summary>
    public required int Gear { get; init; }
    public required float Rpm { get; init; }
    /// <summary>Top of the tach. The rev limiter sits a few percent below it (FM8: ~95%).</summary>
    public float? EngineMaxRpm { get; init; }
    /// <summary>Car-local acceleration, m/s²: X right, Y up, Z forward. Display only.</summary>
    public Vector3? LocalAcceleration { get; init; }
    /// <summary>Normalized suspension travel per wheel: 0 = fully extended, 1 = fully compressed.</summary>
    public TireQuad? Suspension { get; init; }
    public required TireQuad TireTempC { get; init; }
    /// <summary>0 = new, 1 = worn out.</summary>
    public TireQuad? TireWear { get; init; }
    /// <summary>0–1 of tank.</summary>
    public float? Fuel { get; init; }
    public required int LapNumber { get; init; }
    public int? RacePosition { get; init; }
    public float? CurrentLapTime { get; init; }
    public float? LastLapTime { get; init; }
    public float? BestLapTime { get; init; }
    public required CarIdentity Car { get; init; }
    public required int TrackId { get; init; }

    // Extended physics. Null when the game/adapter doesn't provide them.
    /// <summary>World-space velocity, m/s.</summary>
    public Vector3? Velocity { get; init; }
    /// <summary>rad/s</summary>
    public Vector3? AngularVelocity { get; init; }
    /// <summary>X = yaw, Y = pitch, Z = roll (rad).</summary>
    public Vector3? Orientation { get; init; }
    public TireQuad? TireSlipRatio { get; init; }
    public TireQuad? TireSlipAngle { get; init; }
    public TireQuad? TireCombinedSlip { get; init; }
    /// <summary>1 = wheel on a kerb, 0 = off.</summary>
    public TireQuad? RumbleStrip { get; init; }
    /// <summary>Standing water depth under each wheel.</summary>
    public TireQuad? PuddleDepth { get; init; }
    public float? PowerW { get; init; }
    public float? TorqueNm { get; init; }
    public float? Boost { get; init; }
    /// <summary>Seconds since the race started.</summary>
    public float? RaceTime { get; init; }
    /// <summary>0–1</summary>
    public float? Clutch { get; init; }
    /// <summary>0–1</summary>
    public float? HandBrake { get; init; }

    // Only some games (ACC) provide these.
    public float? GapAheadSeconds { get; init; }
    public float? GapBehindSeconds { get; init; }
    public bool? InPit { get; init; }

    public ComboKey Combo => new(Game, Car, TrackId);
}
