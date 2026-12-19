using System.Numerics;
using RaceEngineer.Core;
using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Laps;
using RaceEngineer.Core.Strategy;
using Projection = RaceEngineer.Core.Strategy.Projection; // Analysis also has a Projection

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

internal static class PaceData
{
    public static StintLap L(int n, float time, int stint = 1, bool clean = true, LapKind kind = LapKind.Flying,
        bool pit = false, float? front = null, float? rear = null, float? tempC = null, float? wear = null) =>
        new(n, time, kind, clean, stint, pit, null,
            wear is { } w ? new TireQuad(w, w, w, w) : null,
            tempC is { } t ? new TireQuad(t, t, t, t) : null,
            front, rear, null, null, null,
            new Dictionary<int, CornerFrameStats>(), []);
}

public class PaceTrendTests
{
    private static readonly StrategySettings S = new();

    [Fact] public void Slope_of_rising_lap_times() => Assert.Equal(0.3f, PaceTrend.Slope([100f, 100.3f, 100.6f, 100.9f])!.Value, 3);
    [Fact] public void Slope_needs_two_laps() => Assert.Null(PaceTrend.Slope([100f]));

    [Fact]
    public void Fade_detected_with_cause_sliding_rear()
    {
        var stint = Enumerable.Range(0, 5)
            .Select(i => PaceData.L(i + 1, 100f + 0.3f * i, front: 1.0f, rear: 1.0f + 0.075f * i)).ToList();
        var r = PaceTrend.Analyze(stint, S, 105f);
        Assert.True(r.Fading);
        Assert.Equal(1, r.FadeSinceLap);
        Assert.Equal(FadeCause.Sliding, r.Cause);
        Assert.True(r.RearAxle);
    }

    [Fact]
    public void Small_slope_is_not_fade()
    {
        var stint = Enumerable.Range(0, 5).Select(i => PaceData.L(i + 1, 100f + 0.1f * i)).ToList();
        Assert.False(PaceTrend.Analyze(stint, S, 105f).Fading);
    }

    [Fact]
    public void Needs_min_laps()
    {
        var stint = Enumerable.Range(0, 3).Select(i => PaceData.L(i + 1, 100f + 0.5f * i)).ToList();
        Assert.False(PaceTrend.Analyze(stint, S, 105f).Fading);
    }

    [Fact]
    public void Consistent_when_four_laps_within_window()
    {
        var stint = new[] { 100.0f, 100.2f, 100.1f, 100.15f }.Select((t, i) => PaceData.L(i + 1, t)).ToList();
        Assert.True(PaceTrend.Analyze(stint, S, 105f).Consistent);
    }

    [Fact]
    public void Unclean_laps_are_ignored_by_trend()
    {
        var stint = new List<StintLap>
        {
            PaceData.L(1, 100f), PaceData.L(2, 100f), PaceData.L(3, 110f, clean: false),
            PaceData.L(4, 100f), PaceData.L(5, 100f),
        };
        var r = PaceTrend.Analyze(stint, S, 105f);
        Assert.False(r.Fading);
        Assert.True(r.Consistent);
    }

    [Fact]
    public void Overheating_beats_sliding()
    {
        var stint = Enumerable.Range(0, 5)
            .Select(i => PaceData.L(i + 1, 100f + 0.3f * i, front: 1.0f, rear: 1.0f + 0.075f * i,
                tempC: 80f)).ToList();
        var last = stint[^1];
        stint[^1] = last with { MaxTyreTempC = new TireQuad(90, 90, 112, 90) };
        var r = PaceTrend.Analyze(stint, S, 105f);
        Assert.Equal(FadeCause.Overheating, r.Cause);
        Assert.True(r.RearAxle);
    }

    [Fact]
    public void Out_lap_and_pit_lap_are_excluded()
    {
        var stint = new List<StintLap>
        {
            PaceData.L(1, 100f, stint: 1), PaceData.L(2, 130f, stint: 1, pit: true),
            PaceData.L(3, 110f, stint: 2), // out-lap
            PaceData.L(4, 100f, stint: 2), PaceData.L(5, 100f, stint: 2),
        };
        var r = PaceTrend.Analyze(stint, S, 105f);
        Assert.False(r.Fading);
        Assert.Equal(0f, PaceTrend.Slope([100f, 100f])!.Value, 3);
    }

    [Fact]
    public void Wear_rise_is_the_cause_when_nothing_else()
    {
        var stint = Enumerable.Range(0, 5)
            .Select(i => PaceData.L(i + 1, 100f + 0.3f * i, wear: 0.2f + 0.05f * i)).ToList();
        var r = PaceTrend.Analyze(stint, S, 105f);
        Assert.True(r.Fading);
        Assert.Equal(FadeCause.Wear, r.Cause);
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

    [Fact]
    public void Rewind_does_not_fake_pit_stop()
    {
        var t = new StintTracker();
        t.OnFrame(StrategyTestData.Frame(0, fuel: 0.4f, wear: 0.5f), null);
        t.OnFrame(StrategyTestData.Frame(16, fuel: 0.9f, wear: 0.1f), null); // rewind restored fuel and wear
        var l = t.Complete(StrategyTestData.Lap(1, problems: ["rewind"]), null);
        Assert.False(l.PitLap);
        Assert.Empty(t.PitStopLaps);
        Assert.Equal(1, t.Stint);

        t.OnFrame(StrategyTestData.Frame(32, fuel: 0.4f), null);
        t.OnFrame(StrategyTestData.Frame(48, fuel: 0.9f), null);
        Assert.False(t.Complete(StrategyTestData.Lap(2, problems: ["teleport"]), null).PitLap);
        Assert.Equal(1, t.Stint);
    }
}

public class ProjectionTests
{
    private static readonly StrategySettings S = new();

    private static StintLap Wear(int n, float rl, bool clean = true) =>
        PaceData.L(n, 90f, clean: clean) with { WearAtEnd = new TireQuad(rl / 2, rl / 2, rl, rl / 2) };

    private static Projection Tyres(float rl1, float rl2, float rl3) =>
        Projections.Project([Wear(1, rl1), Wear(2, rl2), Wear(3, rl3)], null, null, S);

    private static Projection Known(float? fuelLaps, float? tyreLaps) => new(fuelLaps, 0, tyreLaps, null);

    [Fact]
    public void Tyre_laps_to_limit_from_wear_rate()
    {
        var p = Tyres(0.10f, 0.15f, 0.20f);
        Assert.Equal(2, p.WorstTyre);
        Assert.Equal(13f, p.TyreLapsToLimit!.Value, 0.01f);
        Assert.Equal(0.05f, p.WearPerLap!.Value.RL, 0.001f);
    }

    [Fact]
    public void Tyre_at_limit_gives_zero_laps()
    {
        var p = Tyres(0.70f, 0.80f, 0.90f);
        Assert.Equal(0f, p.TyreLapsToLimit);
    }

    [Fact]
    public void Fuel_laps()
    {
        var p = Projections.Project([], 0.05f, 0.4f, S);
        Assert.Equal(8f, p.FuelLaps!.Value, 0.001f);
    }

    [Fact]
    public void Good_to_end()
    {
        var call = Projections.PitWindow(Known(8, 13), 15, 20);
        Assert.NotNull(call);
        Assert.True(call!.GoodToEnd);
    }

    [Fact]
    public void Box_lap_when_fuel_short()
    {
        var call = Projections.PitWindow(Known(6.5f, 13), 10, 20)!;
        Assert.False(call.GoodToEnd);
        Assert.Equal(16, call.BoxLap);
        Assert.Equal("fuel", call.Reason);
    }

    [Fact]
    public void Both_short()
    {
        var call = Projections.PitWindow(Known(4, 3), 10, 20)!;
        Assert.Equal(13, call.BoxLap);
        Assert.Equal("fuel and tyres", call.Reason);
    }

    [Fact]
    public void Unknown_without_two_clean_laps()
    {
        var p = Projections.Project([Wear(1, 0.2f)], null, null, S);
        Assert.Null(p.TyreLapsToLimit);
        Assert.Null(p.WorstTyre);
        Assert.Null(Projections.PitWindow(p, 1, 20));
    }

    [Fact]
    public void Unclean_laps_do_not_count_for_wear_rate()
    {
        var p = Projections.Project([Wear(1, 0.10f), Wear(2, 0.90f, clean: false), Wear(3, 0.20f)], null, null, S);
        Assert.Equal(0.05f, p.WearPerLap!.Value.RL, 0.001f);
    }
}

public class PositionWatchTests
{
    private static readonly StrategySettings S = new();

    private static TelemetryFrame F(long ms, int? pos, int lap = 1) => StrategyTestData.Frame(ms, position: pos, lap: lap);

    private static LapReport Report(float delta, params (int Corner, float Loss)[] corners) => new()
    {
        Combo = new ComboKey("test", StrategyTestData.Car, 1), LapNumber = 1, LapTime = 90f, Kind = LapKind.Flying,
        VsPrevious = new LapComparison(90f, 0, delta,
            corners.Select(c => new CornerComparison(c.Corner, c.Loss, null, 0f, null, 100f, 100f)).ToList()),
    };

    [Fact]
    public void Brief_swap_is_ignored()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 4), null);
        w.OnFrame(F(1000, 3), 2);
        w.OnFrame(F(2000, 4), 2);
        w.OnFrame(F(6000, 4), null);
        Assert.Equal(4, w.Position);
        Assert.Empty(w.History);
        Assert.Null(w.OnLapCompleted(StrategyTestData.Lap(1), null));
    }

    [Fact]
    public void Gain_after_hold()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 4), null);
        w.OnFrame(F(1000, 3), 2);
        w.OnFrame(F(3000, 3), 2);
        Assert.Equal(4, w.Position); // not held long enough yet
        w.OnFrame(F(5000, 3), 2);
        Assert.Equal(3, w.Position);
        Assert.Equal(4, w.StartPosition);
        var c = Assert.Single(w.History);
        Assert.Equal(new PositionChange(1, 4, 3, 2), c);
        Assert.Equal("Up to P3.", w.OnLapCompleted(StrategyTestData.Lap(1), null));
        Assert.Null(w.OnLapCompleted(StrategyTestData.Lap(2), null)); // cleared
        Assert.Single(w.History);
    }

    [Fact]
    public void Gain_of_two_is_counted()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 5), null);
        w.OnFrame(F(1000, 3), 1);
        w.OnFrame(F(5000, 3), 1);
        Assert.Equal("Up 2, P3.", w.OnLapCompleted(StrategyTestData.Lap(1), null));
    }

    [Fact]
    public void Loss_at_costly_corner_names_it()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 4), null);
        w.OnFrame(F(1000, 5), 3);
        w.OnFrame(F(5000, 5), 6);
        Assert.Equal("Lost P4 at T3, that cost you.",
            w.OnLapCompleted(StrategyTestData.Lap(1), Report(1.0f, (2, 0.1f), (3, 0.5f))));
    }

    [Fact]
    public void Loss_on_clean_normal_lap()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 4), null);
        w.OnFrame(F(1000, 5), 3);
        w.OnFrame(F(5000, 5), 3);
        var call = w.OnLapCompleted(StrategyTestData.Lap(1), Report(0.2f, (2, 0.1f), (3, 0.1f)));
        Assert.Contains("just quicker", call);
        Assert.Equal("P5, clean lap, he's just quicker.", call);
    }

    [Fact]
    public void Loss_otherwise_is_plain()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 4), null);
        w.OnFrame(F(1000, 5), 3);
        w.OnFrame(F(5000, 5), 3);
        Assert.Equal("Down to P5.", w.OnLapCompleted(StrategyTestData.Lap(1), null));
    }

    [Fact]
    public void Standing_start_summary()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 6, lap: 0), null);
        w.OnFrame(F(1000, 4, lap: 0), 1);
        w.OnFrame(F(5000, 4, lap: 0), 1);
        Assert.Equal("P4 after lap one, gained 2.",
            w.OnLapCompleted(StrategyTestData.Lap(0, kind: LapKind.StandingStart), null));
    }

    [Fact]
    public void Standing_start_loss_and_unchanged()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 4, lap: 0), null);
        w.OnFrame(F(1000, 6, lap: 0), 1);
        w.OnFrame(F(5000, 6, lap: 0), 1);
        Assert.Equal("P6 after lap one, lost 2.",
            w.OnLapCompleted(StrategyTestData.Lap(0, kind: LapKind.StandingStart), null));

        var w2 = new PositionWatch(S);
        w2.OnFrame(F(0, 4, lap: 0), null);
        Assert.Equal("P4 after lap one.", w2.OnLapCompleted(StrategyTestData.Lap(0, kind: LapKind.StandingStart), null));
    }

    [Fact]
    public void No_position_data_no_calls()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, null), null);
        w.OnFrame(F(10000, null), null);
        Assert.Null(w.Position);
        Assert.Empty(w.History);
        Assert.Null(w.OnLapCompleted(StrategyTestData.Lap(1), null));
        Assert.Null(w.OnLapCompleted(StrategyTestData.Lap(0, kind: LapKind.StandingStart), null));
    }

    [Fact]
    public void Reset_clears_everything()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 4), null);
        w.OnFrame(F(1000, 3), 2);
        w.OnFrame(F(5000, 3), 2);
        w.Reset();
        Assert.Null(w.Position);
        Assert.Null(w.StartPosition);
        Assert.Empty(w.History);
        Assert.Null(w.OnLapCompleted(StrategyTestData.Lap(1), null));
    }
}

public class WetWatchTests
{
    private static readonly StrategySettings S = new();

    private static TelemetryFrame Wet(long ms, int lap) => StrategyTestData.Frame(ms, lap: lap, puddle: 0.5f);
    private static TelemetryFrame Dry(long ms, int lap) => StrategyTestData.Frame(ms, lap: lap, puddle: 0f);

    [Fact]
    public void Single_wheel_is_not_wet()
    {
        var w = new WetWatch(S);
        w.OnFrame(Dry(0, 1) with { PuddleDepth = new TireQuad(0.9f, 0f, 0f, 0f) }, 5);
        Assert.Empty(w.WetCorners);
        Assert.Null(w.OnLapCompleted(1));

        w.OnFrame(Dry(100, 2) with { PuddleDepth = new TireQuad(0.9f, 0f, 0.9f, 0f) }, 5);
        Assert.Equal([5], w.WetCorners);
        Assert.Equal("Standing water at T5.", w.OnLapCompleted(2));
    }

    [Fact]
    public void No_puddle_data_is_dry()
    {
        var w = new WetWatch(S);
        w.OnFrame(StrategyTestData.Frame(0, lap: 1), 5);
        Assert.Empty(w.WetCorners);
        Assert.Null(w.OnLapCompleted(1));
    }

    [Fact]
    public void Announces_new_wet_corner()
    {
        var w = new WetWatch(S);
        w.OnFrame(Wet(0, 1), 5);
        Assert.Equal([5], w.WetCorners);
        Assert.Equal("Standing water at T5.", w.OnLapCompleted(1));
        Assert.Null(w.OnLapCompleted(2));
    }

    [Fact]
    public void Does_not_repeat_until_dry_for_repeat_laps()
    {
        var w = new WetWatch(S);
        var said = new List<int>();
        for (int lap = 1; lap <= 9; lap++)
        {
            bool wet = lap <= 3 || lap == 9;
            w.OnFrame(wet ? Wet(lap * 1000, lap) : Dry(lap * 1000, lap), 5);
            if (w.OnLapCompleted(lap) is { } line)
            {
                Assert.Equal("Standing water at T5.", line);
                said.Add(lap);
            }
        }
        Assert.Equal([1, 9], said);
    }

    [Fact]
    public void Two_corners_one_call()
    {
        var w = new WetWatch(S);
        w.OnFrame(Wet(0, 1), 9);
        w.OnFrame(Wet(100, 1), 5);
        Assert.Equal("Standing water at T5 and T9.", w.OnLapCompleted(1));
    }

    [Fact]
    public void Three_corners_name_two()
    {
        var w = new WetWatch(S);
        foreach (var c in new[] { 9, 2, 5 }) w.OnFrame(Wet(c, 1), c);
        Assert.Equal("Standing water at T2 and T5.", w.OnLapCompleted(1));
        Assert.Equal([2, 5, 9], w.WetCorners.Order());
    }

    [Fact]
    public void No_corner_map_says_on_track()
    {
        var w = new WetWatch(S);
        w.OnFrame(Wet(0, 1), null);
        w.OnFrame(Wet(100, 1), null);
        Assert.Empty(w.WetCorners);
        Assert.Equal("Standing water on track.", w.OnLapCompleted(1));
        Assert.Null(w.OnLapCompleted(2));
        w.OnFrame(Wet(200, 3), null);
        Assert.Equal("Standing water on track.", w.OnLapCompleted(3));
    }

    [Fact]
    public void Reset_clears_everything()
    {
        var w = new WetWatch(S);
        w.OnFrame(Wet(0, 1), 5);
        w.Reset();
        Assert.Empty(w.WetCorners);
        Assert.Null(w.OnLapCompleted(1));
        w.OnFrame(Wet(0, 1), 5);
        Assert.Equal("Standing water at T5.", w.OnLapCompleted(1));
    }
}
