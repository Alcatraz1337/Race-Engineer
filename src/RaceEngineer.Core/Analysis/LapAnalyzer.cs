using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Analysis;

/// <summary>One corner of a lap compared with the same corner of a reference lap.</summary>
public sealed record CornerComparison(
    int Number,
    /// <summary>Seconds lost (+) or gained (−) in this corner's segment.</summary>
    float TimeDelta,
    /// <summary>Meters; + = braked later than reference, − = earlier. Null if either lap didn't brake.</summary>
    float? BrakePointDelta,
    /// <summary>km/h; + = carried more minimum speed.</summary>
    float MinSpeedDelta,
    /// <summary>Meters; + = reached full throttle later than reference.</summary>
    float? ThrottlePointDelta,
    float LapMinSpeed,
    float ReferenceMinSpeed)
{
    public string Name => $"T{Number}";
}

public sealed record LapComparison(
    float ReferenceLapTime,
    int ReferenceLapNumber,
    /// <summary>Lap time minus reference lap time (s).</summary>
    float Delta,
    IReadOnlyList<CornerComparison> Corners)
{
    /// <summary>Corners ordered by time lost, worst first.</summary>
    public IEnumerable<CornerComparison> WorstFirst => Corners.OrderByDescending(c => c.TimeDelta);
}

/// <summary>Compares a lap to a reference corner by corner. Laps are aligned by position, not lap distance.</summary>
public sealed class LapAnalyzer(AnalysisSettings? settings = null)
{
    private readonly AnalysisSettings _s = settings ?? new AnalysisSettings();

    public LapComparison Compare(LapTrace lap, LapTrace reference, CornerMap map)
    {
        var refPts = reference.Points;
        var lapPts = lap.Points;
        var projector = new TrackProjector(refPts);
        var step = refPts[1].Distance - refPts[0].Distance;

        // Every lap point expressed in reference distance (monotonic).
        var follower = new TrackProjector.Follower(projector);
        var lapRefDist = new float[lapPts.Count];
        for (var i = 0; i < lapPts.Count; i++)
        {
            var d = follower.Next(lapPts[i].Position).Distance;
            lapRefDist[i] = i > 0 ? MathF.Max(d, lapRefDist[i - 1]) : d;
        }

        // Corner landmarks in reference distance, in order.
        var marks = new List<(Corner c, int entry, int apex, int exit)>();
        var cursor = 0;
        foreach (var c in map.Corners)
        {
            var e = projector.Project(c.Entry, cursor).Index;
            var a = projector.Project(c.Apex, e).Index;
            var x = projector.Project(c.Exit, a).Index;
            marks.Add((c, e, a, x));
            cursor = e;
        }

        var totalDelta = lap.LapTime - reference.LapTime;
        float DeltaAt(float refDist)
        {
            if (refDist >= projector.Length) return totalDelta;
            if (refDist <= 0) return 0;
            var tRef = TimeAt(refPts, refDist);
            var tLap = TimeAtMapped(lapPts, lapRefDist, refDist);
            return tLap - tRef;
        }

        var starts = marks.Select(m => MathF.Max(0f, refPts[m.entry].Distance - _s.SegmentLeadInM)).ToArray();
        for (var k = 1; k < starts.Length; k++)
            starts[k] = MathF.Max(starts[k], starts[k - 1]);

        var result = new List<CornerComparison>(marks.Count);
        for (var k = 0; k < marks.Count; k++)
        {
            var (c, entry, apex, exit) = marks[k];
            float segDelta;
            if (k + 1 < marks.Count)
                segDelta = DeltaAt(starts[k + 1]) - DeltaAt(starts[k]);
            else // last corner owns the run to the line and the stretch from the line to the first segment
                segDelta = totalDelta - DeltaAt(starts[k]) + (starts.Length > 0 ? DeltaAt(starts[0]) : 0);

            // Reference metrics.
            var refWinFrom = entry;
            var refWinTo = Math.Min(refPts.Count - 1, exit + (int)(20 / step));
            var refApex = TraceOps.MinSpeedIndex(refPts, refWinFrom, refWinTo);
            var refEntry = TraceOps.FindEntry(refPts, refApex, _s, out var refBraked);
            var nextApexLimit = k + 1 < marks.Count ? marks[k + 1].apex : refPts.Count - 1;
            var refFull = TraceOps.FindFullThrottle(refPts, refApex, nextApexLimit, _s);

            // Same corner on this lap, located through reference distance.
            var lapFrom = IndexAtOrAfter(lapRefDist, refPts[entry].Distance - 30f);
            var lapTo = IndexAtOrAfter(lapRefDist, refPts[refWinTo].Distance + 30f);
            var lapApex = TraceOps.MinSpeedIndex(lapPts, lapFrom, lapTo);
            var lapEntry = TraceOps.FindEntry(lapPts, lapApex, _s, out var lapBraked,
                minIndex: IndexAtOrAfter(lapRefDist, refPts[entry].Distance - _s.MaxBrakeSearchM));
            var lapNextLimit = IndexAtOrAfter(lapRefDist, refPts[nextApexLimit].Distance);
            var lapFull = TraceOps.FindFullThrottle(lapPts, lapApex, lapNextLimit, _s);

            float? brakeDelta = refBraked && lapBraked && refEntry >= 0 && lapEntry >= 0
                ? lapRefDist[lapEntry] - refPts[refEntry].Distance
                : null;
            float? throttleDelta = refFull >= 0 && lapFull >= 0
                ? lapRefDist[lapFull] - refPts[refFull].Distance
                : null;

            result.Add(new CornerComparison(
                c.Number,
                segDelta,
                brakeDelta,
                lapPts[lapApex].SpeedKmh - refPts[refApex].SpeedKmh,
                throttleDelta,
                lapPts[lapApex].SpeedKmh,
                refPts[refApex].SpeedKmh));
        }

        return new LapComparison(reference.LapTime, reference.LapNumber, totalDelta, result);
    }

    private static float TimeAt(IReadOnlyList<TracePoint> pts, float d)
    {
        var i = LowerIndex(pts.Count, j => pts[j].Distance, d);
        var a = pts[i];
        var b = pts[Math.Min(i + 1, pts.Count - 1)];
        var span = b.Distance - a.Distance;
        return span <= 0 ? a.Time : a.Time + (b.Time - a.Time) * Math.Clamp((d - a.Distance) / span, 0f, 1f);
    }

    private static float TimeAtMapped(IReadOnlyList<TracePoint> pts, float[] mapped, float d)
    {
        var i = LowerIndex(mapped.Length, j => mapped[j], d);
        var j2 = Math.Min(i + 1, mapped.Length - 1);
        var span = mapped[j2] - mapped[i];
        return span <= 0 ? pts[i].Time : pts[i].Time + (pts[j2].Time - pts[i].Time) * Math.Clamp((d - mapped[i]) / span, 0f, 1f);
    }

    /// <summary>Largest index whose key ≤ d (keys ascending).</summary>
    private static int LowerIndex(int count, Func<int, float> key, float d)
    {
        int lo = 0, hi = count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (key(mid) <= d) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    private static int IndexAtOrAfter(float[] mapped, float d)
    {
        var i = LowerIndex(mapped.Length, j => mapped[j], d);
        return mapped[i] < d && i < mapped.Length - 1 ? i + 1 : i;
    }
}
