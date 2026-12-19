using System.Numerics;
using System.Text.Json.Nodes;
using RaceEngineer.Core;
using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Coaching;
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
        string[]? problems = null, float? fuelStart = null, float? fuelEnd = null, float? wear = null,
        TireQuad? wearQuad = null)
    {
        var trace = new LapTrace
        {
            Combo = new ComboKey("test", Car, 1), LapNumber = lapNumber, LapTime = lapTime, Points = [],
        };
        return new CompletedLap
        {
            Trace = trace, Kind = kind, Problems = problems ?? [],
            FuelAtStart = fuelStart, FuelAtEnd = fuelEnd,
            TireWearAtEnd = wearQuad ?? (wear is { } w ? new TireQuad(w, w, w, w) : null),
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
            tempC is { } m ? new TireQuad(m, m, m, m) : null,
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
        stint[^1] = last with { MeanTyreTempC = new TireQuad(90, 90, 112, 90) };
        var r = PaceTrend.Analyze(stint, S, 105f);
        Assert.Equal(FadeCause.Overheating, r.Cause);
        Assert.True(r.RearAxle);
    }

    [Fact]
    public void Brief_temperature_spike_is_not_overheating()
    {
        var stint = Enumerable.Range(0, 5)
            .Select(i => PaceData.L(i + 1, 100f + 0.3f * i, tempC: 85f)).ToList();
        stint[^1] = stint[^1] with { MaxTyreTempC = new TireQuad(130, 90, 90, 90) };
        var r = PaceTrend.Analyze(stint, S, 105f);
        Assert.True(r.Fading);
        Assert.NotEqual(FadeCause.Overheating, r.Cause);
    }

    [Fact]
    public void Single_mistake_lap_is_not_fade()
    {
        var stint = new[] { 118.1f, 116.1f, 118.2f, 123.6f }.Select((t, i) => PaceData.L(i + 1, t)).ToList();
        Assert.False(PaceTrend.Analyze(stint, S, 105f).Fading);
    }

    [Fact]
    public void Long_gradual_fade_still_detected()
    {
        var stint = Enumerable.Range(0, 8).Select(i => PaceData.L(i + 1, 100f + 0.4f * i)).ToList();
        var r = PaceTrend.Analyze(stint, S, 105f);
        Assert.True(r.Fading);
        Assert.Equal(1, r.FadeSinceLap);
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
        Assert.Equal(84.5f, l.MeanTyreTempC!.Value.FL, 3);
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
    public void Good_to_end_names_what_is_known()
    {
        Assert.Equal("fuel and tyres", Projections.PitWindow(Known(8, 13), 15, 20)!.Reason);
        Assert.Equal("fuel", Projections.PitWindow(Known(8, null), 15, 20)!.Reason);
        Assert.Equal("tyres", Projections.PitWindow(Known(null, 13), 15, 20)!.Reason);
        // Tyres measured and not wearing at all: known, just no laps-to-limit.
        var notWearing = new Projection(8, null, null, new TireQuad(0f, 0f, 0f, 0f));
        Assert.Equal("fuel and tyres", Projections.PitWindow(notWearing, 15, 20)!.Reason);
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
        Assert.Null(w.OnLapCompleted(StrategyTestData.Lap(0), null));
        w.OnFrame(F(1000, 3), 2);
        w.OnFrame(F(3000, 3), 2);
        Assert.Equal(4, w.Position); // not held long enough yet
        w.OnFrame(F(5000, 3), 2);
        Assert.Equal(3, w.Position);
        Assert.Equal(4, w.StartPosition);
        var c = Assert.Single(w.History);
        Assert.Equal(new PositionChange(1, 4, 3, 2), c);
        Assert.Equal("Up 1, P3.", w.OnLapCompleted(StrategyTestData.Lap(1), null));
        w.MarkAnnounced();
        Assert.Null(w.OnLapCompleted(StrategyTestData.Lap(2), null)); // said: nothing new
        Assert.Single(w.History);
    }

    [Fact]
    public void Gain_of_two_is_counted()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 5), null);
        w.OnFrame(F(1000, 3), 1);
        w.OnFrame(F(5000, 3), 1);
        Assert.Null(w.OnLapCompleted(StrategyTestData.Lap(0), null)); // one lap: the mid-lap path owns a 2-place move
        Assert.Equal("Up 2, P3.", w.OnLapCompleted(StrategyTestData.Lap(1), null));
    }

    [Fact]
    public void Loss_at_costly_corner_names_it()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 4), null);
        w.OnLapCompleted(StrategyTestData.Lap(0), null);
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
        w.OnLapCompleted(StrategyTestData.Lap(0), null);
        w.OnFrame(F(1000, 5), 3);
        w.OnFrame(F(5000, 5), 3);
        var call = w.OnLapCompleted(StrategyTestData.Lap(1), Report(0.2f, (2, 0.1f), (3, 0.1f)));
        Assert.Contains("just quicker", call);
        Assert.Equal("P5, clean lap, they're just quicker.", call);
    }

    [Fact]
    public void Loss_otherwise_is_plain()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 4), null);
        w.OnLapCompleted(StrategyTestData.Lap(0), null);
        w.OnFrame(F(1000, 5), 3);
        w.OnFrame(F(5000, 5), 3);
        Assert.Equal("Down 1, P5.", w.OnLapCompleted(StrategyTestData.Lap(1), null));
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
    public void Two_places_called_at_once()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 8), null);
        Assert.Equal(8, w.Announced);
        w.OnFrame(F(1000, 6), 2);
        Assert.Null(w.TakeImmediate()); // not settled yet
        w.OnFrame(F(5000, 6), 2);
        Assert.Null(w.TakeImmediate()); // settled, but not stable yet
        w.OnFrame(F(13_000, 6), 2);
        Assert.Equal("Up 2, P6.", w.TakeImmediate());
        Assert.Equal("Up 2, P6.", w.TakeImmediate()); // offered again until it is actually spoken
        w.MarkAnnounced();
        Assert.Equal(6, w.Announced);
        Assert.Null(w.TakeImmediate());
    }

    [Fact]
    public void Two_places_lost_mid_lap_is_called_down()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 8), null);
        w.OnFrame(F(1000, 10), 2);
        w.OnFrame(F(5000, 10), 2);
        w.OnFrame(F(13_000, 10), 2);
        Assert.Equal("Down 2, P10.", w.TakeImmediate());
    }

    [Fact]
    public void Dropped_immediate_call_is_reoffered_with_fresh_numbers()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 8), null);
        w.OnFrame(F(1000, 6), 2);
        w.OnFrame(F(5000, 6), 2);
        w.OnFrame(F(13_000, 6), 2);
        Assert.Equal("Up 2, P6.", w.TakeImmediate()); // never spoken
        w.OnFrame(F(14_000, 5), 3);
        w.OnFrame(F(18_000, 5), 3);
        w.OnFrame(F(26_000, 5), 3);
        Assert.Equal("Up 3, P5.", w.TakeImmediate());
    }

    [Fact]
    public void Immediate_waits_until_position_is_stable()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 8), null);
        w.OnFrame(F(1000, 6), 2);
        w.OnFrame(F(4000, 6), 2); // settles here
        w.OnFrame(F(9000, 6), 2);
        Assert.Null(w.TakeImmediate()); // +5 s
        w.OnFrame(F(12_000, 6), 2);
        Assert.Equal("Up 2, P6.", w.TakeImmediate()); // +8 s
    }

    [Fact]
    public void Pit_stop_drop_is_called_once_consolidated()
    {
        var w = new PositionWatch(S);
        var lines = new List<string>();
        w.OnFrame(F(0, 1), null);
        long t = 0;
        for (var p = 3; p <= 19; p += 2)
        {
            // each new place holds 4 s (settles after 3 s), then the next car passes
            for (var k = 0; k < 5; k++)
            {
                t += 1000;
                w.OnFrame(F(t, p), null);
                if (w.TakeImmediate() is { } line) lines.Add(line);
            }
        }
        w.OnFrame(F(t + 1000, 19), null); // P18 and P19 passes: finish on 19
        Assert.Empty(lines); // nothing while it is still changing
        for (var k = 0; k < 10; k++)
        {
            t += 1000;
            w.OnFrame(F(t + 1000, 19), null);
            if (w.TakeImmediate() is { } line) { lines.Add(line); w.MarkAnnounced(); }
        }
        Assert.Equal(["Down 18, P19."], lines);
    }

    [Fact]
    public void One_place_is_not_immediate()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 8), null);
        w.OnFrame(F(1000, 7), 2);
        w.OnFrame(F(5000, 7), 2);
        Assert.Null(w.TakeImmediate());
    }

    [Fact]
    public void Single_place_waits_two_laps()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 8), null);
        w.OnFrame(F(1000, 7), 2);
        w.OnFrame(F(5000, 7), 2);
        Assert.Null(w.OnLapCompleted(StrategyTestData.Lap(1), null));
        Assert.Equal("Up 1, P7.", w.OnLapCompleted(StrategyTestData.Lap(2), null));
    }

    [Fact]
    public void Single_places_add_up()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 8), null);
        w.OnFrame(F(1000, 7), 2);
        w.OnFrame(F(5000, 7), 2);
        Assert.Null(w.OnLapCompleted(StrategyTestData.Lap(1), null));
        w.OnFrame(F(100_000, 6, lap: 2), 2);
        w.OnFrame(F(105_000, 6, lap: 2), 2);
        Assert.Equal("Up 2, P6.", w.OnLapCompleted(StrategyTestData.Lap(2), null));
    }

    [Fact]
    public void Battling_for_one_place_is_not_called_every_swap()
    {
        var w = new PositionWatch(S);
        var lines = new List<string>();
        w.OnFrame(F(0, 5), null);
        for (var lap = 1; lap <= 3; lap++)
        {
            // Swap every 4 s, ending the lap back on P5 after lap 2 and on P6 after lap 1 and 3.
            for (var t = 1; t <= 100; t++)
            {
                var swapped = (t / 4) % 2 == 1;
                w.OnFrame(F(lap * 1_000_000L + t * 1000L, swapped ? 6 : 5, lap), 2);
            }
            w.OnFrame(F(lap * 1_000_000L + 101_000L, lap == 2 ? 5 : 6, lap), 2);
            w.OnFrame(F(lap * 1_000_000L + 105_000L, lap == 2 ? 5 : 6, lap), 2);
            var line = w.OnLapCompleted(StrategyTestData.Lap(lap), null);
            if (line is not null) { lines.Add(line); w.MarkAnnounced(); }
            if (lap == 2) Assert.Null(line); // back where it was announced: nothing to say
        }
        Assert.True(lines.Count <= 1, string.Join(" | ", lines));
        Assert.Null(w.TakeImmediate());
    }

    [Fact]
    public void Standing_start_line_unchanged()
    {
        var w = new PositionWatch(S);
        w.OnFrame(F(0, 13, lap: 0), null);
        w.OnFrame(F(1000, 10, lap: 0), 1);
        w.OnFrame(F(5000, 10, lap: 0), 1);
        Assert.Equal("P10 after lap one, gained 3.",
            w.OnLapCompleted(StrategyTestData.Lap(0, kind: LapKind.StandingStart), null));
        w.MarkAnnounced();
        Assert.Equal(10, w.Announced);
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
        Assert.Null(w.TakeImmediate());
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

public class LiveWatchTests
{
    private static TelemetryFrame F(long ms, TireQuad? wear = null, float temp = 80f, TireQuad? temps = null) =>
        StrategyTestData.Frame(ms) with { TireWear = wear, TireTempC = temps ?? new TireQuad(temp, temp, temp, temp) };

    private static TireQuad W(float fl, float fr, float rl, float rr) => new(fl, fr, rl, rr);

    private static LiveWatch Watch() => new(new StrategySettings(), 105f);

    /// <summary>Feeds frames and treats every non-warning call as spoken, like the strategist does.</summary>
    private static List<LiveCall> Run(LiveWatch w, params TelemetryFrame[] frames) =>
        frames.SelectMany(f => Take(w, f, null)).ToList();

    private static List<LiveCall> Take(LiveWatch w, TelemetryFrame f, float? fuel, int? raceLapsLeft = null)
    {
        var calls = w.OnFrame(f, fuel, raceLapsLeft);
        foreach (var c in calls.Where(c => !c.Warning)) w.MarkSpoken(c.Key);
        return [.. calls];
    }

    [Fact]
    public void Wear_threshold_names_the_axle()
    {
        var calls = Run(Watch(), F(0, W(0.3f, 0.3f, 0.48f, 0.48f)), F(5000, W(0.3f, 0.3f, 0.52f, 0.52f)));
        var call = Assert.Single(calls);
        Assert.Equal("Rears at 52 percent.", call.Text);
        Assert.False(call.Warning);
    }

    [Fact]
    public void Wear_threshold_names_one_tyre()
    {
        var calls = Run(Watch(), F(0, W(0.3f, 0.3f, 0.48f, 0.4f)), F(5000, W(0.3f, 0.3f, 0.52f, 0.4f)));
        Assert.Equal("Rear-left at 52 percent.", Assert.Single(calls).Text);
    }

    [Fact]
    public void Wear_levels_are_sorted_and_the_limit_level_is_left_to_the_warning()
    {
        var w = new LiveWatch(new StrategySettings { TireWearWarnings = [0.85f, 0.5f], TyreLimit = 0.85f }, 105f);
        var first = Run(w, F(0, W(0.3f, 0.3f, 0.52f, 0.52f)));
        Assert.Equal("Rears at 52 percent.", Assert.Single(first).Text);
        var atLimit = Run(w, F(5000, W(0.3f, 0.3f, 0.86f, 0.86f)));
        Assert.Equal("Rear-left at the limit, box soon.", Assert.Single(atLimit).Text);
        Assert.True(atLimit[0].Warning);

        var unsorted = new LiveWatch(new StrategySettings { TireWearWarnings = [0.7f, 0.5f], TyreLimit = 0.85f }, 105f);
        Assert.Equal("Rears at 52 percent.", Assert.Single(Run(unsorted, F(0, W(0.3f, 0.3f, 0.52f, 0.52f)))).Text);
        Assert.Equal("Rears at 72 percent.", Assert.Single(Run(unsorted, F(5000, W(0.3f, 0.3f, 0.72f, 0.72f)))).Text);
    }

    [Fact]
    public void Wear_limit_is_a_warning()
    {
        var calls = Run(Watch(), F(0, W(0.3f, 0.3f, 0.8f, 0.6f)), F(5000, W(0.3f, 0.3f, 0.85f, 0.6f)));
        Assert.Contains(calls, c => c.Warning && c.Text == "Rear-left at the limit, box soon.");
    }

    [Fact]
    public void Sustained_heat_calls_once()
    {
        var w = Watch();
        var hotFronts = new TireQuad(110f, 110f, 80f, 80f);
        var calls = new List<LiveCall>();
        for (var ms = 0L; ms <= 25_000; ms += 1000) calls.AddRange(Take(w, F(ms, temps: hotFronts), null));
        Assert.Equal("Fronts running hot.", Assert.Single(calls).Text);
        for (var ms = 26_000L; ms <= 55_000; ms += 1000) calls.AddRange(Take(w, F(ms, temps: hotFronts), null));
        Assert.Single(calls);
    }

    [Fact]
    public void Brief_heat_is_silent()
    {
        var w = Watch();
        var calls = new List<LiveCall>();
        for (var ms = 0L; ms <= 30_000; ms += 1000)
            calls.AddRange(w.OnFrame(F(ms, temps: ms < 10_000 ? new TireQuad(110f, 110f, 80f, 80f) : new TireQuad(80f, 80f, 80f, 80f)), null));
        Assert.Empty(calls);
    }

    [Fact]
    public void Fuel_thresholds_call_five_then_two()
    {
        var w = new LiveWatch(new StrategySettings { FuelLapsWarning = 1f }, 105f);
        var calls = new List<string>();
        var fuel = new float[] { 5.4f, 4.9f, 2.1f, 1.9f };
        for (var i = 0; i < fuel.Length; i++) calls.AddRange(Take(w, F(i * 5000L), fuel[i]).Select(c => c.Text));
        Assert.Equal(["Fuel for 4 laps.", "Fuel for 1 lap."], calls);
    }

    [Fact]
    public void Fuel_threshold_at_or_below_the_lap_end_warning_is_skipped()
    {
        var w = Watch(); // FuelLapsWarning 2: the lap-end warning owns the 2-lap call
        var calls = new List<string>();
        var fuel = new float[] { 5.4f, 4.9f, 2.1f, 1.9f, 0.9f };
        for (var i = 0; i < fuel.Length; i++) calls.AddRange(Take(w, F(i * 5000L), fuel[i]).Select(c => c.Text));
        Assert.Equal(["Fuel for 4 laps."], calls);
    }

    [Fact]
    public void Fuel_call_with_race_length_is_silent_while_fuel_lasts()
    {
        var w = Watch();
        Assert.Empty(Take(w, F(0), 4.4f, raceLapsLeft: 4));
        Assert.Empty(Take(w, F(5000), 4.2f, raceLapsLeft: 3));
        Assert.Equal("Fuel for 4 laps, 5 to go.", Assert.Single(Take(Watch(), F(0), 4.4f, raceLapsLeft: 5)).Text);
    }

    [Fact]
    public void Fuel_call_with_race_length_becomes_due_when_short()
    {
        var w = Watch();
        Assert.Empty(Take(w, F(0), 4.4f, raceLapsLeft: 4));
        Assert.Equal("Fuel for 3 laps, 4 to go.", Assert.Single(Take(w, F(5000), 3.9f, raceLapsLeft: 4)).Text);
    }

    [Fact]
    public void Fuel_call_with_race_length_is_singular()
    {
        var w = new LiveWatch(new StrategySettings { FuelLapsWarning = 0f }, 105f);
        Assert.Equal("Fuel for 1 lap, 2 to go.", Assert.Single(Take(w, F(0), 1.5f, raceLapsLeft: 2)).Text);
        Assert.Equal("Not enough fuel to finish this lap.", Assert.Single(Take(Watch(), F(0), 0.5f, raceLapsLeft: 1)).Text);
    }

    [Fact]
    public void Checks_run_every_five_seconds()
    {
        var w = Watch();
        Assert.Empty(w.OnFrame(F(0, W(0.3f, 0.3f, 0.4f, 0.4f)), null));
        Assert.Empty(w.OnFrame(F(1000, W(0.3f, 0.3f, 0.52f, 0.52f)), null));
        Assert.Empty(w.OnFrame(F(4900, W(0.3f, 0.3f, 0.52f, 0.52f)), null));
        Assert.Single(w.OnFrame(F(5000, W(0.3f, 0.3f, 0.52f, 0.52f)), null));
    }

    [Fact]
    public void Rewind_does_not_repeat_threshold_calls()
    {
        var w = Watch();
        Assert.Single(Run(w, F(0, W(0.3f, 0.3f, 0.52f, 0.52f))));
        Assert.Empty(Run(w, F(5000, W(0.3f, 0.3f, 0.48f, 0.48f)), F(10_000, W(0.3f, 0.3f, 0.52f, 0.52f))));
    }

    [Fact]
    public void New_stint_rearms_thresholds()
    {
        var w = Watch();
        Assert.Single(Run(w, F(0, W(0.3f, 0.3f, 0.52f, 0.52f))));
        w.NewStint();
        Assert.Empty(Run(w, F(5000, W(0.1f, 0.1f, 0.1f, 0.1f))));
        Assert.Single(Run(w, F(10_000, W(0.3f, 0.3f, 0.52f, 0.52f))));
    }

    [Fact]
    public void Fuel_call_states_actual_laps_when_first_seen_below_threshold()
    {
        var calls = Take(Watch(), F(0), 3.2f);
        Assert.Equal("Fuel for 3 laps.", Assert.Single(calls).Text);
    }

    [Fact]
    public void Wear_call_states_actual_percent()
    {
        var calls = Run(Watch(), F(0, W(0.3f, 0.3f, 0.69f, 0.66f)));
        Assert.Equal("Rears at 69 percent.", Assert.Single(calls).Text);
    }

    [Fact]
    public void Unspoken_call_is_offered_again()
    {
        var w = Watch();
        Assert.Single(w.OnFrame(F(0, W(0.3f, 0.3f, 0.52f, 0.52f)), null));
        Assert.Single(w.OnFrame(F(5000, W(0.3f, 0.3f, 0.56f, 0.56f)), null)); // never marked spoken
    }

    [Fact]
    public void Fuel_only_stop_does_not_repeat_wear_call()
    {
        var w = Watch();
        Assert.Single(Take(w, F(0, W(0.3f, 0.3f, 0.52f, 0.52f)), 6f));
        w.NewStint(); // a fuel-only stop: same tyres
        var again = Take(w, F(5000, W(0.3f, 0.3f, 0.53f, 0.53f)), 6f);
        Assert.Empty(again);
        Assert.Equal("Fuel for 4 laps.", Assert.Single(Take(w, F(10_000, W(0.3f, 0.3f, 0.53f, 0.53f)), 4.4f)).Text);
    }

    [Fact]
    public void Frames_without_tyre_or_fuel_data_are_silent()
    {
        var w = Watch();
        Assert.Empty(Run(w, F(0), F(5000), F(10_000)));
    }
}

public class RaceStrategistTests
{
    private static LapReport Report(params (int Corner, float Loss)[] corners) => new()
    {
        Combo = new ComboKey("test", StrategyTestData.Car, 1), LapNumber = 1, LapTime = 90f, Kind = LapKind.Flying,
        VsPrevious = new LapComparison(90f, 0, 0.5f,
            corners.Select(c => new CornerComparison(c.Corner, c.Loss, null, 0f, null, 100f, 100f)).ToList()),
    };

    /// <summary>Feeds one frame (position/fuel/wear as at the lap end) and completes lap n.</summary>
    private static LapCalls Run(RaceStrategist r, int n, float time = 90f, float fuelStep = 0.05f, float wearStep = 0.01f,
        int? position = null, float? raceTime = null, LapReport? report = null, string[]? problems = null,
        long msBase = 0, int track = 1)
    {
        var fuelStart = 1f - fuelStep * n;
        var wear = 0.1f + wearStep * n;
        var ms = msBase + n * 100_000L;
        r.OnFrame(StrategyTestData.Frame(ms, lap: n, fuel: fuelStart - fuelStep, wear: wear, position: position,
            raceTime: raceTime, track: track), null);
        return r.OnLapCompleted(StrategyTestData.Lap(n, time, problems: problems, fuelStart: fuelStart,
            fuelEnd: fuelStart - fuelStep, wear: wear), report);
    }

    [Fact]
    public void One_strategy_call_per_lap_highest_rank_wins()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.OnFrame(StrategyTestData.Frame(0, position: 4), null);
        for (var n = 0; n < 3; n++) Assert.Null(Run(r, n, 100f + 0.3f * n, position: 4).StrategyCall);

        // Lap 3: position loss held for > 3 s, and the fade becomes visible at the same time.
        r.OnFrame(StrategyTestData.Frame(300_000, lap: 3, position: 5), 2);
        r.OnFrame(StrategyTestData.Frame(305_000, lap: 3, position: 5), 2);
        var l3 = Run(r, 3, 100.9f, position: 5, msBase: 10_000);
        Assert.Equal("Down 1, P5.", l3.StrategyCall);

        var l4 = Run(r, 4, 101.2f, position: 5);
        Assert.StartsWith("Pace down 3 tenths a lap since lap 1,", l4.StrategyCall);
    }

    [Fact]
    public void Mid_lap_two_place_move_is_called_once()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        Assert.Null(r.OnFrame(StrategyTestData.Frame(0, position: 8), null).StrategyCall);
        Assert.Null(r.OnFrame(StrategyTestData.Frame(1000, position: 6), 2).StrategyCall);
        Assert.Null(r.OnFrame(StrategyTestData.Frame(5000, position: 6), 2).StrategyCall); // settled, not stable yet
        Assert.Equal("Up 2, P6.", r.OnFrame(StrategyTestData.Frame(13_000, position: 6), 2).StrategyCall);
        Assert.Null(r.OnFrame(StrategyTestData.Frame(18_000, position: 6), 2).StrategyCall);
        Assert.Null(r.OnLapCompleted(StrategyTestData.Lap(0, 100f), null).StrategyCall); // already said
    }

    [Fact]
    public void Tyre_call_outranks_a_waiting_position_call()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.OnFrame(StrategyTestData.Frame(0, wear: 0.4f, position: 8), null);
        r.OnFrame(StrategyTestData.Frame(1000, wear: 0.4f, position: 6), 2);
        var both = r.OnFrame(StrategyTestData.Frame(5000, wear: 0.52f, position: 6), 2);
        Assert.NotEqual("Up 2, P6.", both.StrategyCall);
        Assert.NotNull(both.StrategyCall);
        Assert.Equal("Up 2, P6.", r.OnFrame(StrategyTestData.Frame(13_000, wear: 0.52f, position: 6), 2).StrategyCall);
    }

    [Fact]
    public void Dropped_mid_lap_position_call_is_not_marked_said()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.OnFrame(StrategyTestData.Frame(0, wear: 0.4f, position: 8), null);
        Assert.NotNull(r.OnFrame(StrategyTestData.Frame(5000, wear: 0.52f, position: 8), null).StrategyCall);
        Assert.NotNull(r.OnFrame(StrategyTestData.Frame(10_000, wear: 0.72f, position: 8), null).StrategyCall); // budget spent
        r.OnFrame(StrategyTestData.Frame(11_000, wear: 0.72f, position: 6), 2);
        Assert.Null(r.OnFrame(StrategyTestData.Frame(25_000, wear: 0.72f, position: 6), 2).StrategyCall);
        // Next lap: the move is still unannounced, so the lap-end/next check offers it with the numbers as they are.
        r.OnLapCompleted(StrategyTestData.Lap(0, 100f, wear: 0.72f), null);
        Assert.Equal("Up 2, P6.", r.OnFrame(StrategyTestData.Frame(120_000, lap: 1, wear: 0.72f, position: 6), 2).StrategyCall);
    }

    [Fact]
    public void Two_strategy_calls_per_lap_at_most()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        Assert.Null(r.OnFrame(StrategyTestData.Frame(0, wear: 0.4f, position: 4), null).StrategyCall);
        Assert.NotNull(r.OnFrame(StrategyTestData.Frame(5000, wear: 0.52f, position: 4), null).StrategyCall);
        Assert.NotNull(r.OnFrame(StrategyTestData.Frame(10_000, wear: 0.72f, position: 5), null).StrategyCall);
        r.OnFrame(StrategyTestData.Frame(15_000, wear: 0.72f, position: 5), null);
        // The budget is used up: the lap-end pick is dropped even though a position change is waiting.
        Assert.Null(r.OnLapCompleted(StrategyTestData.Lap(0, 100f, wear: 0.72f), null).StrategyCall);
        // The next lap has its budget back; the 4->6 move is two places since the last call, so it is called mid-lap.
        r.OnFrame(StrategyTestData.Frame(120_000, lap: 1, wear: 0.72f, position: 6), null);
        Assert.Null(r.OnFrame(StrategyTestData.Frame(125_000, lap: 1, wear: 0.72f, position: 6), null).StrategyCall);
        Assert.Equal("Down 2, P6.", r.OnFrame(StrategyTestData.Frame(133_000, lap: 1, wear: 0.72f, position: 6), null).StrategyCall);
    }

    [Fact]
    public void Queued_live_call_is_dropped_at_lap_end_and_rechecked()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.OnFrame(StrategyTestData.Frame(0, fuel: 0.7f, wear: 0.3f), null);
        r.OnLapCompleted(StrategyTestData.Lap(0, 90f, fuelStart: 0.7f, fuelEnd: 0.6f, wear: 0.3f), null); // 0.1 a lap
        Assert.Null(r.OnFrame(StrategyTestData.Frame(100_000, lap: 1, fuel: 0.6f, wear: 0.3f), null).StrategyCall);
        Assert.NotNull(r.OnFrame(StrategyTestData.Frame(105_000, lap: 1, fuel: 0.55f, wear: 0.52f), null).StrategyCall);
        Assert.NotNull(r.OnFrame(StrategyTestData.Frame(110_000, lap: 1, fuel: 0.55f, wear: 0.72f), null).StrategyCall);
        // Fuel crosses 5 laps, but the lap's budget is spent: not spoken.
        Assert.Null(r.OnFrame(StrategyTestData.Frame(115_000, lap: 1, fuel: 0.45f, wear: 0.72f), null).StrategyCall);
        r.OnLapCompleted(StrategyTestData.Lap(1, 90f, fuelStart: 0.55f, fuelEnd: 0.45f, wear: 0.72f), null);
        var next = r.OnFrame(StrategyTestData.Frame(200_000, lap: 2, fuel: 0.34f, wear: 0.72f), null);
        Assert.Equal("Fuel for 3 laps.", next.StrategyCall);
    }

    [Fact]
    public void Lap_end_box_call_is_exempt_from_the_budget()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        r.OnFrame(StrategyTestData.Frame(0, fuel: 0.66f, wear: 0.4f), null);
        Assert.NotNull(r.OnFrame(StrategyTestData.Frame(5000, fuel: 0.64f, wear: 0.52f), null).StrategyCall);
        Assert.NotNull(r.OnFrame(StrategyTestData.Frame(10_000, fuel: 0.62f, wear: 0.72f), null).StrategyCall); // budget spent
        var end = r.OnLapCompleted(StrategyTestData.Lap(0, 90f, fuelStart: 0.66f, fuelEnd: 0.60f, wear: 0.72f), null);
        Assert.Equal("Box in 10 laps, fuel won't make the end.", end.StrategyCall);
    }

    [Fact]
    public void Live_fuel_call_counts_race_laps_left()
    {
        var shortRace = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 3 };
        var longRace = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 10 };
        foreach (var r in new[] { shortRace, longRace })
        {
            r.OnFrame(StrategyTestData.Frame(0, fuel: 0.6f), null);
            r.OnLapCompleted(StrategyTestData.Lap(0, 90f, fuelStart: 0.6f, fuelEnd: 0.5f), null); // 0.1 a lap, 5 laps left
        }
        // 4.4 laps of fuel: 2 to go in the short race (enough), 9 to go in the long one.
        Assert.Null(shortRace.OnFrame(StrategyTestData.Frame(100_000, lap: 1, fuel: 0.44f), null).StrategyCall);
        Assert.Equal("Fuel for 4 laps, 9 to go.", longRace.OnFrame(StrategyTestData.Frame(100_000, lap: 1, fuel: 0.44f), null).StrategyCall);
    }

    [Fact]
    public void Monitor_no_longer_warns_on_wear()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.OnFrame(StrategyTestData.Frame(0, wear: 0.75f), null);
        Assert.DoesNotContain(r.OnLapCompleted(StrategyTestData.Lap(0, 90f, wear: 0.75f), null).Warnings, w => w.Contains("wear"));
    }

    [Fact]
    public void Fade_does_not_repeat_unless_worse()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        var times = new List<float>();
        var fades = new List<string>();
        for (var n = 0; n < 12; n++)
        {
            times.Add(n <= 6 ? 100f + 0.3f * n : 101.8f + 1.2f * (n - 6));
            var call = Run(r, n, times[n]).StrategyCall;
            if (call is not null && call.StartsWith("Pace down")) fades.Add(call);
            if (n == 6) Assert.Single(fades);
        }
        Assert.True(fades.Count >= 2);
        Assert.NotEqual(fades[0], fades[1]);
    }

    [Fact]
    public void Pit_window_repeats_only_when_box_lap_changes()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        var calls = Enumerable.Range(0, 6).Select(n => Run(r, n, fuelStep: 0.06f).StrategyCall).ToList();
        Assert.Equal("Box in 15 laps, fuel won't make the end.", calls[0]);
        Assert.Single(calls, c => c is not null && c.StartsWith("Box"));
    }

    /// <summary>One lap with an explicit fuel level at the lap end and a fixed consumption.</summary>
    private static LapCalls RunFuel(RaceStrategist r, int n, float fuelEnd, float perLap = 0.06f)
    {
        r.OnFrame(StrategyTestData.Frame(n * 100_000L, lap: n, fuel: fuelEnd, wear: 0.1f + 0.01f * n), null);
        return r.OnLapCompleted(StrategyTestData.Lap(n, 90f, fuelStart: fuelEnd + perLap, fuelEnd: fuelEnd,
            wear: 0.1f + 0.01f * n), null);
    }

    private static List<string> BoxCalls(RaceStrategist r, params float[] fuelEnds) =>
        fuelEnds.Select((f, n) => RunFuel(r, n, f).StrategyCall).Where(c => c is not null && c.StartsWith("Box")).ToList()!;

    [Fact]
    public void Box_this_lap_not_repeated_every_lap()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        // Under a lap of fuel from the first lap, and the driver keeps going: the box lap slips later every lap.
        var calls = BoxCalls(r, 0.04f, 0.01f, 0.01f, 0.01f, 0.01f, 0.01f);
        Assert.Equal(["Box this lap, fuel won't make the end."], calls);
    }

    [Fact]
    public void Box_lap_jitter_not_reannounced()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        // Box lap 11, then 10 (one earlier), then 12 (later): only the first is spoken.
        var calls = BoxCalls(r, 0.60f, 0.50f, 0.54f);
        Assert.Equal(["Box in 10 laps, fuel won't make the end."], calls);
        Assert.Equal(12, r.Snapshot()!.BoxLap); // the overlay still follows
    }

    [Fact]
    public void Box_lap_two_earlier_is_reannounced()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        var calls = BoxCalls(r, 0.60f, 0.44f);
        Assert.Equal(["Box in 10 laps, fuel won't make the end.", "Box in 7 laps, fuel won't make the end."], calls);
    }

    [Fact]
    public void Box_in_one_lap_is_singular()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        Assert.Equal("Box in 1 lap, fuel won't make the end.", RunFuel(r, 0, 0.07f).StrategyCall);
    }

    [Fact]
    public void Clearing_race_laps_clears_the_box_lap()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        RunFuel(r, 0, 0.60f);
        Assert.NotNull(r.Snapshot()!.BoxLap);
        r.RaceLaps = null;
        Assert.Null(r.Snapshot()!.BoxLap);
    }

    [Fact]
    public void Good_to_end_with_unknown_tyres_only_claims_fuel()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 5 };
        r.OnFrame(StrategyTestData.Frame(0, fuel: 0.44f), null);
        var call = r.OnLapCompleted(StrategyTestData.Lap(0, 90f, fuelStart: 0.5f, fuelEnd: 0.44f), null);
        Assert.Equal("Fuel's good to the end.", call.StrategyCall);
    }

    [Fact]
    public void Box_this_lap_when_zero_laps_to_box()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        // 0.06 used, 0.04 left: under one lap of fuel with 19 to go.
        r.OnFrame(StrategyTestData.Frame(0, fuel: 0.04f), null);
        var call = r.OnLapCompleted(StrategyTestData.Lap(0, fuelStart: 0.1f, fuelEnd: 0.04f), null);
        Assert.Equal("Box this lap, fuel won't make the end.", call.StrategyCall);
    }

    [Fact]
    public void Race_length_set_mid_race_applies_next_lap()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        for (var n = 0; n < 6; n++) Run(r, n, fuelStep: 0.06f);
        r.RaceLaps = 10;
        var call = Run(r, 6, fuelStep: 0.06f).StrategyCall;
        Assert.Equal("Fuel and tyres good to the end.", call);
    }

    [Fact]
    public void Unclean_laps_make_no_strategy_call_but_position_still_counts()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        var l = Run(r, 0, fuelStep: 0.06f, problems: ["rewind"]);
        Assert.Null(l.StrategyCall);
    }

    [Fact]
    public void Lap_end_has_no_fuel_projection_call()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        // 2.5 laps of fuel left: the live thresholds (5 and 2 laps) own this call, not the lap end.
        r.OnFrame(StrategyTestData.Frame(0, fuel: 0.5f), null);
        var c = r.OnLapCompleted(StrategyTestData.Lap(0, fuelStart: 0.7f, fuelEnd: 0.5f), null);
        Assert.Null(c.StrategyCall);
    }

    [Fact]
    public void Disabled_keeps_monitor_warnings_only()
    {
        var r = new RaceStrategist(new StrategySettings { Enabled = false }, 105f) { RaceLaps = 20 };
        r.OnFrame(StrategyTestData.Frame(0, fuel: 0.04f, position: 4), null);
        var c = r.OnLapCompleted(StrategyTestData.Lap(0, fuelStart: 0.1f, fuelEnd: 0.04f), null);
        Assert.NotEmpty(c.Warnings);
        Assert.Null(c.StrategyCall);
        Assert.Null(r.RadioCheck());
        Assert.Null(r.Snapshot());
    }

    [Fact]
    public void Radio_check_reads_known_parts()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.OnFrame(StrategyTestData.Frame(0, position: 4), null);
        float[] rl = [0.465f, 0.52f];
        float[] fuel = [0.625f, 0.575f];
        for (var n = 0; n < 2; n++)
        {
            r.OnFrame(StrategyTestData.Frame(n * 100_000L, lap: n, fuel: fuel[n], position: 4), null);
            r.OnLapCompleted(StrategyTestData.Lap(n, 90f, fuelStart: fuel[n] + 0.05f, fuelEnd: fuel[n],
                wearQuad: new TireQuad(0.2f + 0.05f * n, 0.2f, rl[n], 0.2f)), null);
        }
        Assert.Equal("P4, fuel for 11 laps, rear-left at 52 percent, about 6 laps left in them, pace steady.",
            r.RadioCheck());
        var snap = r.Snapshot()!;
        Assert.Equal(4, snap.Position);
        Assert.Equal("Rear-left", snap.WorstTyre);
    }

    [Fact]
    public void Radio_check_with_nothing_known_is_null()
    {
        Assert.Null(new RaceStrategist(new StrategySettings(), 105f).RadioCheck());
    }

    [Fact]
    public void Race_clock_reset_returns_previous_session_debrief_input()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        for (var n = 0; n < 4; n++) Run(r, n, raceTime: 150f * (n + 1));
        Assert.Equal(4, r.CleanLapsSinceDebrief);

        var input = r.OnFrame(StrategyTestData.Frame(500_000, raceTime: 2f), null).EndedSession;
        Assert.NotNull(input);
        Assert.Equal(4, input!["laps"]!.GetValue<int>());
        Assert.Equal(20, r.RaceLaps);
        Assert.Equal(0, r.CleanLapsSinceDebrief);
        Assert.Equal(0, r.BuildDebriefInput()["laps"]!.GetValue<int>());
    }

    [Fact]
    public void Race_laps_survive_combo_change()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 15 };
        Run(r, 0);
        r.OnFrame(StrategyTestData.Frame(500_000, track: 2), null);
        Assert.Equal(15, r.RaceLaps);
    }

    [Fact]
    public void Race_start_on_grid_counts_lap_in_progress()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        Assert.Null(r.RaceLapsCompleted);
        r.MarkRaceStart(moving: false);
        Assert.Equal(0, r.RaceLapsCompleted);
        r.OnLapCompleted(StrategyTestData.Lap(0, kind: LapKind.StandingStart), null);
        Assert.Equal(1, r.RaceLapsCompleted);
    }

    [Fact]
    public void Race_start_while_moving_counts_from_next_line()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.MarkRaceStart(moving: true);
        Run(r, 5);
        Assert.Equal(0, r.RaceLapsCompleted);
        Run(r, 6);
        Assert.Equal(1, r.RaceLapsCompleted);
    }

    [Fact]
    public void Pit_window_counts_from_race_start()
    {
        var plain = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        var marked = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        marked.MarkRaceStart(moving: false);
        // The game lap number is offset by 3: only laps since the mark count, so the call is the same.
        Assert.Equal("Box in 10 laps, fuel won't make the end.", RunFuel(plain, 0, 0.60f).StrategyCall);
        Assert.Equal("Box in 10 laps, fuel won't make the end.", RunFuel(marked, 3, 0.60f).StrategyCall);
    }

    [Fact]
    public void Race_start_mark_clears_on_combo_change()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 15 };
        r.OnFrame(StrategyTestData.Frame(0), null);
        r.MarkRaceStart(moving: false);
        Run(r, 0);
        Assert.Equal(1, r.RaceLapsCompleted);
        r.OnFrame(StrategyTestData.Frame(500_000, track: 2), null);
        Assert.Null(r.RaceLapsCompleted);
        Assert.Equal(1, r.Snapshot()!.RaceLap);
        Assert.Equal(15, r.RaceLaps);
    }

    [Fact]
    public void Race_start_mark_survives_race_clock_reset_right_after_the_press()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.OnFrame(StrategyTestData.Frame(0, raceTime: 600f), null);
        r.MarkRaceStart(moving: true);
        r.OnFrame(StrategyTestData.Frame(1000, raceTime: 2f), null); // no race lap counted yet: the mark stays
        r.OnLapCompleted(StrategyTestData.Lap(0), null);
        Assert.Equal(0, r.RaceLapsCompleted);
        r.OnLapCompleted(StrategyTestData.Lap(1), null);
        Assert.Equal(1, r.RaceLapsCompleted);
    }

    [Fact]
    public void Race_restart_counts_race_laps_from_the_restart()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        r.OnFrame(StrategyTestData.Frame(0, raceTime: 10f), null);
        r.MarkRaceStart(moving: false);
        for (var n = 0; n < 6; n++) Run(r, n, raceTime: 150f * (n + 1));
        Assert.Equal(6, r.RaceLapsCompleted);
        Assert.Equal(7, r.Snapshot()!.RaceLap);

        r.OnFrame(StrategyTestData.Frame(900_000, lap: 0, raceTime: 2f), null); // restart: back on the grid
        Assert.Equal(0, r.RaceLapsCompleted);
        Assert.Equal(1, r.Snapshot()!.RaceLap);
        Assert.Equal("Box in 10 laps, fuel won't make the end.", RunFuel(r, 0, 0.60f).StrategyCall);
        Assert.Equal(1, r.RaceLapsCompleted);
        Assert.Equal(2, r.Snapshot()!.RaceLap);
    }

    [Fact]
    public void Lap_emitted_twice_counts_once()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.OnFrame(StrategyTestData.Frame(0), null);
        r.MarkRaceStart(moving: false);
        r.OnLapCompleted(StrategyTestData.Lap(0), null);
        r.OnLapCompleted(StrategyTestData.Lap(0, kind: LapKind.Partial), null); // rewind across the line
        Assert.Equal(1, r.RaceLapsCompleted);
        r.OnLapCompleted(StrategyTestData.Lap(1), null);
        Assert.Equal(2, r.RaceLapsCompleted);
    }

    [Fact]
    public void Lap_number_below_the_mark_reanchors_to_zero()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.OnFrame(StrategyTestData.Frame(0, lap: 4), null);
        r.MarkRaceStart(moving: false);
        r.OnLapCompleted(StrategyTestData.Lap(4), null);
        Assert.Equal(1, r.RaceLapsCompleted);
        r.OnFrame(StrategyTestData.Frame(1000, lap: 0), null);
        Assert.Equal(0, r.RaceLapsCompleted);
        r.OnLapCompleted(StrategyTestData.Lap(0), null);
        Assert.Equal(1, r.RaceLapsCompleted);
    }

    [Fact]
    public void Radio_check_says_one_lap()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        r.OnFrame(StrategyTestData.Frame(0, fuel: 0.15f), null);
        r.OnLapCompleted(StrategyTestData.Lap(0, 90f, fuelStart: 0.25f, fuelEnd: 0.15f), null);
        var text = r.RadioCheck();
        Assert.Equal("Fuel for 1 lap.", text);
    }

    [Fact]
    public void Snapshot_has_race_lap()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 15 };
        for (var n = 0; n < 3; n++) Run(r, n);
        var snap = r.Snapshot()!;
        Assert.Equal(4, snap.RaceLap);
        Assert.Equal(15, snap.RaceLaps);
    }

    [Fact]
    public void Race_laps_survive_first_frame()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        r.OnFrame(StrategyTestData.Frame(0), null);
        r.OnFrame(StrategyTestData.Frame(16), null);
        Assert.Equal(20, r.RaceLaps);
    }

    [Fact]
    public void Race_laps_survive_race_clock_reset()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        r.OnFrame(StrategyTestData.Frame(0, raceTime: 600f), null);
        r.OnFrame(StrategyTestData.Frame(16, raceTime: 2f), null);
        Assert.Equal(20, r.RaceLaps);
        Assert.Equal(0, r.CleanLapsSinceDebrief);
    }

    [Fact]
    public void Clean_laps_in_session_survive_mark_debriefed()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        for (var n = 0; n < 3; n++) Run(r, n, raceTime: 150f * (n + 1));
        r.MarkDebriefed();
        Assert.Equal(0, r.CleanLapsSinceDebrief);
        Assert.Equal(3, r.CleanLapsInSession);
    }

    [Fact]
    public void Rewind_of_seventeen_seconds_does_not_reset()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        for (var n = 0; n < 4; n++) Run(r, n, raceTime: 150f * (n + 1));
        Assert.Null(r.OnFrame(StrategyTestData.Frame(500_000, raceTime: 583f), null).EndedSession);
        Assert.Equal(20, r.RaceLaps);
        Assert.Equal(4, r.BuildDebriefInput()["laps"]!.GetValue<int>());
        Assert.Equal(4, r.CleanLapsSinceDebrief);
    }

    [Fact]
    public void Restart_to_near_zero_resets()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        for (var n = 0; n < 4; n++) Run(r, n, raceTime: 150f * (n + 1));
        Assert.NotNull(r.OnFrame(StrategyTestData.Frame(500_000, raceTime: 2f), null).EndedSession);
    }

    [Fact]
    public void Large_drop_resets()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        for (var n = 0; n < 4; n++) Run(r, n, raceTime: 79f);
        var input = r.OnFrame(StrategyTestData.Frame(500_000, raceTime: 36f), null);
        Assert.NotNull(input);
        Assert.Equal(20, r.RaceLaps);
    }

    [Fact]
    public void Unknown_race_time_does_not_reset_or_debrief()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        for (var n = 0; n < 4; n++) Run(r, n, raceTime: 150f * (n + 1));
        Assert.Null(r.OnFrame(StrategyTestData.Frame(500_000, raceTime: 0f), null).EndedSession);
        Assert.Null(r.OnFrame(StrategyTestData.Frame(500_016), null).EndedSession);
        Assert.Equal(4, r.CleanLapsSinceDebrief);
    }

    [Fact]
    public void Reset_with_too_few_clean_laps_gives_no_debrief_and_marked_debrief_is_not_repeated()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        for (var n = 0; n < 2; n++) Run(r, n, raceTime: 600f);
        Assert.Null(r.OnFrame(StrategyTestData.Frame(500_000, raceTime: 2f), null).EndedSession);

        for (var n = 0; n < 4; n++) Run(r, n, raceTime: 600f);
        r.MarkDebriefed();
        Assert.Equal(0, r.CleanLapsSinceDebrief);
        Assert.Null(r.OnFrame(StrategyTestData.Frame(900_000, raceTime: 2f), null).EndedSession);
    }

    [Fact]
    public void Combo_change_resets()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 20 };
        for (var n = 0; n < 4; n++) Run(r, n);
        var input = r.OnFrame(StrategyTestData.Frame(500_000, track: 2), null).EndedSession;
        Assert.Equal(4, input!["laps"]!.GetValue<int>());
        Assert.Equal(20, r.RaceLaps);
        Assert.Equal(0, r.BuildDebriefInput()["laps"]!.GetValue<int>());
    }

    [Fact]
    public void Frames_without_extended_fields_are_safe()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f);
        for (var n = 0; n < 5; n++)
        {
            r.OnFrame(StrategyTestData.Frame(n * 100_000L, lap: n), 3);
            var c = r.OnLapCompleted(StrategyTestData.Lap(n), null);
            Assert.DoesNotContain("water", c.StrategyCall ?? "");
        }
        var input = r.BuildDebriefInput();
        Assert.Empty(input["rearSliding"]!.AsArray());
        Assert.Empty(input["kerbs"]!.AsArray());
        Assert.Empty(input["wet"]!.AsArray());
        Assert.Null(input["position"]);
    }

    [Fact]
    public void Debrief_input_has_expected_keys()
    {
        var r = new RaceStrategist(new StrategySettings(), 105f) { RaceLaps = 12 };
        for (var n = 0; n < 3; n++)
        {
            long t0 = n * 100_000L;
            for (var i = 0; i < 12; i++)
                r.OnFrame(StrategyTestData.Frame(t0 + i * 16, lap: n, position: 4, combinedSlip: null, kerb: 1f,
                    puddle: n == 0 ? 0.5f : null) with { TireCombinedSlip = new TireQuad(1f, 1f, 3f, 3f) }, 8);
            for (var i = 0; i < 12; i++)
                r.OnFrame(StrategyTestData.Frame(t0 + 500 + i * 16, lap: n, position: 4)
                    with { TireCombinedSlip = new TireQuad(1f, 1f, 1f, 1f) }, 2);
            r.OnLapCompleted(StrategyTestData.Lap(n, 90f + n, fuelStart: 0.9f - 0.05f * n, fuelEnd: 0.85f - 0.05f * n),
                Report((3, 0.4f), (5, 0.1f)));
        }
        var d = r.BuildDebriefInput();
        foreach (var key in new[] { "laps", "cleanLaps", "bestLap", "lapTimes", "paceSlope", "fadeSinceLap", "pitStops",
                     "position", "positionChanges", "mostTimeLost", "rearSliding", "frontSliding", "kerbs", "wet",
                     "bigMoments", "fuelPerLap", "raceLaps" })
            Assert.True(d.ContainsKey(key), key);

        Assert.Equal(3, d["laps"]!.GetValue<int>());
        Assert.Equal(3, d["cleanLaps"]!.GetValue<int>());
        Assert.Equal(12, d["raceLaps"]!.GetValue<int>());
        Assert.Equal(SpeechText.LapTime(90f), d["bestLap"]!["time"]!.GetValue<string>());
        Assert.Equal(3, d["lapTimes"]!.AsArray().Count);
        Assert.Equal("T3", d["mostTimeLost"]![0]!["corner"]!.GetValue<string>());
        Assert.Equal(1.2f, d["mostTimeLost"]![0]!["timeLost"]!.GetValue<float>(), 0.01f);
        Assert.Equal(["T8"], d["rearSliding"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Empty(d["frontSliding"]!.AsArray());
        Assert.Equal(["T8"], d["kerbs"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal(["T8"], d["wet"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal(4, d["position"]!["start"]!.GetValue<int>());
        Assert.Equal(0.05f, d["fuelPerLap"]!.GetValue<float>(), 0.001f);
    }
}
