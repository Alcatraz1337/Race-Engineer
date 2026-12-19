using System.Numerics;
using RaceEngineer.Core;
using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Laps;
using RaceEngineer.Core.Strategy;

namespace RaceEngineer.Tests;

/// <summary>Builds frames and completed laps directly, for the strategist tests.</summary>
internal static class StrategyTestData
{
    public static readonly CarIdentity Car = new(1, 3, 700);

    public static TelemetryFrame Frame(long ms = 0, float speedKmh = 150f, int lap = 0, float? fuel = null,
        float? wear = null, float? tempC = null, float? combinedSlip = null, int? position = null,
        float? yawRate = null, float? kerb = null, float? puddle = null, float? raceTime = null, int track = 1)
    {
        TireQuad? Q(float? v) => v is { } x ? new TireQuad(x, x, x, x) : null;
        return new TelemetryFrame
        {
            Game = "test", TimestampMs = ms, LapDistance = 0, Position = Vector3.Zero, SpeedKmh = speedKmh,
            Throttle = 1, Brake = 0, Steer = 0, Gear = 4, Rpm = 6000,
            TireTempC = new TireQuad(tempC ?? 80f, tempC ?? 80f, tempC ?? 80f, tempC ?? 80f),
            TireWear = Q(wear), Fuel = fuel, LapNumber = lap, RacePosition = position,
            Car = Car, TrackId = track,
            TireCombinedSlip = Q(combinedSlip), RumbleStrip = Q(kerb), PuddleDepth = Q(puddle),
            AngularVelocity = yawRate is { } y ? new Vector3(0, y, 0) : null,
            RaceTime = raceTime,
        };
    }

    /// <summary>Frame with explicit per-wheel combined slip (front pair, rear pair).</summary>
    public static TelemetryFrame SlipFrame(long ms, float front, float rear, int? position = null, float? tempC = null) =>
        Frame(ms, position: position, tempC: tempC) with { TireCombinedSlip = new TireQuad(front, front, rear, rear) };

    public static CompletedLap Lap(int lapNumber, float lapTime = 90f, LapKind kind = LapKind.Flying,
        string[]? problems = null, float? fuelStart = null, float? fuelEnd = null, float? wear = null)
    {
        var trace = new LapTrace
        {
            Combo = new ComboKey("test", Car, 1), LapNumber = lapNumber, LapTime = lapTime, Points = [],
        };
        return new CompletedLap
        {
            Trace = trace, Kind = kind, Problems = problems ?? [],
            FuelAtStart = fuelStart, FuelAtEnd = fuelEnd,
            TireWearAtEnd = wear is { } w ? new TireQuad(w, w, w, w) : null,
        };
    }
}

public class StintTrackerTests
{
    [Fact]
    public void Records_lap_stats_and_axle_slip()
    {
        var t = new StintTracker();
        for (var i = 0; i < 10; i++)
            t.OnFrame(StrategyTestData.SlipFrame(i * 16, 1f, 3f, position: i < 5 ? 5 : 4, tempC: 80 + i), null);
        var l = t.Complete(StrategyTestData.Lap(0), null);

        Assert.Equal(1f, l.FrontSlip!.Value, 3);
        Assert.Equal(3f, l.RearSlip!.Value, 3);
        Assert.Equal(89f, l.MaxTyreTempC!.Value.FL);
        Assert.Equal(5, l.PositionAtStart);
        Assert.Equal(4, l.PositionAtEnd);
        Assert.True(l.Clean);
        Assert.Equal(1, l.Stint);
    }

    [Fact]
    public void Fuel_rise_marks_pit_lap_and_starts_new_stint()
    {
        var t = new StintTracker();
        t.OnFrame(StrategyTestData.Frame(0, fuel: 0.5f), null);
        t.OnFrame(StrategyTestData.Frame(16, fuel: 0.4f), null);
        t.Complete(StrategyTestData.Lap(1), null);
        t.OnFrame(StrategyTestData.Frame(32, fuel: 0.2f), null);
        t.OnFrame(StrategyTestData.Frame(48, fuel: 0.9f), null);
        t.Complete(StrategyTestData.Lap(2), null);
        t.OnFrame(StrategyTestData.Frame(64, fuel: 0.85f), null);
        var l3 = t.Complete(StrategyTestData.Lap(3), null);

        Assert.False(t.Laps[0].PitLap);
        Assert.True(t.Laps[1].PitLap);
        Assert.Equal([2], t.PitStopLaps);
        Assert.Equal(1, t.Laps[1].Stint);
        Assert.Equal(2, l3.Stint);
        Assert.Single(t.CurrentStint);
    }

    [Fact]
    public void Wear_drop_marks_pit_lap()
    {
        var t = new StintTracker();
        t.OnFrame(StrategyTestData.Frame(0, wear: 0.5f), null);
        t.OnFrame(StrategyTestData.Frame(16, wear: 0.0f), null);
        var l = t.Complete(StrategyTestData.Lap(1), null);
        Assert.True(l.PitLap);
        Assert.Equal(2, t.Stint);
    }

    [Fact]
    public void Big_moment_recorded_once_with_corner()
    {
        var t = new StintTracker();
        for (var i = 0; i < 60; i++) // 1 s at 60 Hz
            t.OnFrame(StrategyTestData.Frame(i * 16, speedKmh: 80, yawRate: 2.0f), 6);
        var l = t.Complete(StrategyTestData.Lap(1), null);
        Assert.Equal(new int?[] { 6 }, l.BigMomentCorners);
    }

    [Fact]
    public void No_angular_data_gives_no_moments()
    {
        var t = new StintTracker();
        t.OnFrame(StrategyTestData.Frame(0, speedKmh: 80), 2);
        Assert.Empty(t.Complete(StrategyTestData.Lap(1), null).BigMomentCorners);
    }

    [Fact]
    public void Corner_stats_count_kerb_frames()
    {
        var t = new StintTracker();
        for (var i = 0; i < 5; i++)
            t.OnFrame(StrategyTestData.Frame(i * 16, kerb: i < 3 ? 1f : 0f, combinedSlip: 2f), 3);
        var l = t.Complete(StrategyTestData.Lap(1), null);
        Assert.Equal(3, l.Corners[3].KerbFrames);
        Assert.Equal(5, l.Corners[3].Frames);
        Assert.Equal(2f, l.Corners[3].MeanFrontSlip, 3);
    }

    [Fact]
    public void Unclean_and_partial_laps_are_not_clean()
    {
        var t = new StintTracker();
        t.OnFrame(StrategyTestData.Frame(0), null);
        Assert.False(t.Complete(StrategyTestData.Lap(1, problems: ["rewind"]), null).Clean);
        Assert.False(t.Complete(StrategyTestData.Lap(2, kind: LapKind.Partial), null).Clean);
    }
}
