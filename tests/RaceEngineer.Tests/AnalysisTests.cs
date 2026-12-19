using RaceEngineer.Core;
using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Laps;
using RaceEngineer.Core.Simulation;
using Style = RaceEngineer.Core.Simulation.SyntheticTrack.CornerStyle;

namespace RaceEngineer.Tests;

public class AnalysisTests
{
    private static readonly SyntheticTrack Track = SyntheticTrack.Default();
    private static readonly CarIdentity Car = new(100, 3, 800);

    // Sim corner indices on the default track: 0 T1, 1 chicane, 2 fast right, 3 kink (lift), 4 hairpin.
    private static Style[] Styles(int corner, Style style)
    {
        var s = Enumerable.Range(0, Track.CornerCount).Select(_ => new Style()).ToArray();
        s[corner] = style;
        return s;
    }

    /// <summary>Drives the given laps through the real lap recorder (plus one trailing lap to close the last).</summary>
    internal static List<CompletedLap> Record(float lateralOffset, params SyntheticTrack.Profile[] laps)
    {
        var all = laps.Append(Track.DriveLap()).ToList();
        var recorder = new LapRecorder();
        var done = new List<CompletedLap>();
        foreach (var f in Track.GenerateFrames(all, Car, 7, lateralOffset))
            if (recorder.Add(f) is { } lap) done.Add(lap);
        return done;
    }

    [Fact]
    public void Recorder_produces_clean_flying_laps_with_game_lap_time()
    {
        var p = Track.DriveLap();
        var laps = Record(0, p, p);
        Assert.Equal(2, laps.Count);
        Assert.All(laps, l => Assert.True(l.IsReferenceEligible, string.Join(",", l.Problems)));
        Assert.Equal(p.Time[^1], laps[0].Trace.LapTime, 3);
        Assert.InRange(laps[0].Trace.Length, Track.Length - 5, Track.Length + 5);
        Assert.Equal(0.04f, laps[0].FuelUsed!.Value, 2);
    }

    [Fact]
    public void Detects_every_corner_including_lift_kink()
    {
        var lap = Record(0, Track.DriveLap())[0];
        var corners = CornerDetector.Detect(lap.Trace);
        Assert.Equal(Track.CornerCount, corners.Count);
        Assert.Equal([true, true, true, false, true], corners.Select(c => c.IsBraking));
        Assert.Equal([1, 2, 3, 4, 5], corners.Select(c => c.Number));
    }

    [Fact]
    public void Identical_laps_compare_to_zero()
    {
        var laps = Record(0, Track.DriveLap(), Track.DriveLap());
        var map = new CornerMap(laps[0].Trace.Combo, CornerDetector.Detect(laps[0].Trace));
        var cmp = new LapAnalyzer().Compare(laps[1].Trace, laps[0].Trace, map);
        Assert.InRange(cmp.Delta, -0.01f, 0.01f);
        Assert.All(cmp.Corners, c =>
        {
            Assert.InRange(c.TimeDelta, -0.03f, 0.03f);
            Assert.InRange(c.BrakePointDelta ?? 0, -3f, 3f);
            Assert.InRange(c.MinSpeedDelta, -1f, 1f);
        });
    }

    [Fact]
    public void Early_braking_at_T1_is_reported_at_T1()
    {
        var ideal = Track.DriveLap();
        var early = Track.DriveLap(Styles(0, new Style(BrakeDecel: 10f)));
        var expectedBrakeDelta = early.BrakeStarts[0] - ideal.BrakeStarts[0]; // negative: braked earlier

        var laps = Record(0, ideal, early);
        var map = new CornerMap(laps[0].Trace.Combo, CornerDetector.Detect(laps[0].Trace));
        var cmp = new LapAnalyzer().Compare(laps[1].Trace, laps[0].Trace, map);

        var t1 = cmp.Corners[0];
        Assert.True(expectedBrakeDelta < -20, $"setup: {expectedBrakeDelta}");
        Assert.InRange(t1.BrakePointDelta!.Value, expectedBrakeDelta - 6, expectedBrakeDelta + 6);
        Assert.Equal(1, cmp.WorstFirst.First().Number);
        Assert.True(t1.TimeDelta > 0.1f, $"T1 delta {t1.TimeDelta}");
        Assert.Equal(cmp.Delta, cmp.Corners.Sum(c => c.TimeDelta), 2);
        Assert.Equal(early.Time[^1] - ideal.Time[^1], cmp.Delta, 2);
    }

    [Fact]
    public void Slow_hairpin_shows_min_speed_loss()
    {
        var ideal = Track.DriveLap();
        var slow = Track.DriveLap(Styles(4, new Style(MinSpeedFactor: 0.9f)));
        var laps = Record(0, ideal, slow);
        var map = new CornerMap(laps[0].Trace.Combo, CornerDetector.Detect(laps[0].Trace));
        var cmp = new LapAnalyzer().Compare(laps[1].Trace, laps[0].Trace, map);

        var hairpin = cmp.Corners[4];
        Assert.InRange(hairpin.MinSpeedDelta, -0.12f * hairpin.ReferenceMinSpeed, -0.08f * hairpin.ReferenceMinSpeed);
        Assert.Equal(5, cmp.WorstFirst.First().Number);
    }

    [Fact]
    public void Late_throttle_is_measured()
    {
        var ideal = Track.DriveLap();
        var late = Track.DriveLap(Styles(2, new Style(ThrottleDelay: 40f)));
        var laps = Record(0, ideal, late);
        var map = new CornerMap(laps[0].Trace.Combo, CornerDetector.Detect(laps[0].Trace));
        var cmp = new LapAnalyzer().Compare(laps[1].Trace, laps[0].Trace, map);

        Assert.InRange(cmp.Corners[2].ThrottlePointDelta!.Value, 30f, 50f);
        Assert.Equal(3, cmp.WorstFirst.First().Number);
    }

    [Fact]
    public void Different_driving_line_still_aligns_by_position()
    {
        var p = Track.DriveLap();
        var reference = Record(0, p)[0];
        var offsetLap = Record(1.5f, p)[0];
        var map = new CornerMap(reference.Trace.Combo, CornerDetector.Detect(reference.Trace));
        var cmp = new LapAnalyzer().Compare(offsetLap.Trace, reference.Trace, map);
        Assert.All(cmp.Corners, c => Assert.InRange(c.TimeDelta, -0.05f, 0.05f));
        Assert.All(cmp.Corners, c => Assert.InRange(c.BrakePointDelta ?? 0, -4f, 4f));
    }

    [Fact]
    public void Locator_switches_to_each_turn_before_its_braking_point_and_wraps_at_the_line()
    {
        var reference = Record(0, Track.DriveLap())[0].Trace;
        var corners = CornerDetector.Detect(reference);
        var map = new CornerMap(reference.Combo, corners);
        var settings = new AnalysisSettings();
        var locator = new TrackLocator(reference, map, settings);

        var seen = new List<int>();
        var flips = new List<(int Corner, float ToEntry)>();
        foreach (var p in reference.Points)
        {
            var at = locator.Locate(p.Position, 1);
            var c = at.Corner!.Value;
            if (seen.Count == 0 || seen[^1] != c)
            {
                if (seen.Count > 0) flips.Add((c, at.ToNextEntry!.Value));
                seen.Add(c);
            }
        }

        // Starts in the last corner's segment (run to the line), then 1..N in order, never back.
        Assert.Equal(new[] { corners.Count }.Concat(corners.Select(c => c.Number)), seen);
        // Each flip happens about one lead-in before that corner's entry.
        Assert.All(flips, f => Assert.InRange(f.ToEntry, settings.SegmentLeadInM - 5, settings.SegmentLeadInM + 1));
    }

    [Fact]
    public void Locator_without_map_reports_no_turn()
    {
        var reference = Record(0, Track.DriveLap())[0].Trace;
        var at = new TrackLocator(reference, null).Locate(reference.Points[10].Position, 1);
        Assert.Null(at.Corner);
        Assert.Null(at.ToNextEntry);
    }
}
