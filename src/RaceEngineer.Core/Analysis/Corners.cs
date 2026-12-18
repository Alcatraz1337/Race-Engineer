using System.Numerics;
using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Analysis;

/// <summary>A corner located by coordinates, so it can be matched on any later lap without re-detection.</summary>
public sealed record Corner(int Number, Vector3 Entry, Vector3 Apex, Vector3 Exit, bool IsBraking)
{
    public string Name => $"T{Number}";
}

public sealed record CornerMap(ComboKey Combo, IReadOnlyList<Corner> Corners);

/// <summary>Tunable thresholds for corner detection and per-corner metrics.</summary>
public sealed record AnalysisSettings
{
    /// <summary>Minimum speed dip (km/h) for a corner where the driver lifted or braked.</summary>
    public float MinCornerProminenceKmh { get; init; } = 8f;
    /// <summary>Local-minimum half window (m).</summary>
    public float MinimumWindowM { get; init; } = 40f;
    /// <summary>Minima closer than this are one corner (chicanes).</summary>
    public float MergeDistanceM { get; init; } = 80f;
    /// <summary>How far before the apex braking/lifting is searched.</summary>
    public float MaxBrakeSearchM { get; init; } = 300f;
    public float BrakeOnThreshold { get; init; } = 0.1f;
    public float LiftThreshold { get; init; } = 0.9f;
    public float FullThrottleThreshold { get; init; } = 0.95f;
    /// <summary>Corner time segments start this far before the entry.</summary>
    public float SegmentLeadInM { get; init; } = 100f;
}

/// <summary>Finds corners as "braking/lifting zone + following speed minimum". Uses no steering input.</summary>
public static class CornerDetector
{
    public static List<Corner> Detect(LapTrace lap, AnalysisSettings? settings = null)
    {
        var s = settings ?? new AnalysisSettings();
        var pts = lap.Points;
        var n = pts.Count;
        if (n < 50)
            return [];
        var step = pts[1].Distance - pts[0].Distance;
        var speed = Smooth(pts.Select(p => p.SpeedKmh).ToArray(), 3);
        var window = Math.Max(1, (int)(s.MinimumWindowM / step));

        var apexes = new List<int>();
        for (var i = 1; i < n - 1; i++)
        {
            if (!IsLocalMin(speed, i, window))
                continue;
            if (Prominence(speed, i) < s.MinCornerProminenceKmh)
                continue;
            var entry = TraceOps.FindEntry(pts, i, s, out _);
            if (entry < 0)
                continue; // speed dip without driver action (bump, gearshift): not a corner
            if (apexes.Count > 0 && pts[i].Distance - pts[apexes[^1]].Distance < s.MergeDistanceM)
            {
                if (speed[i] < speed[apexes[^1]]) apexes[^1] = i;
                continue;
            }
            apexes.Add(i);
        }

        var corners = new List<Corner>();
        for (var k = 0; k < apexes.Count; k++)
        {
            var apex = apexes[k];
            var entry = TraceOps.FindEntry(pts, apex, s, out var braking);
            var limit = k + 1 < apexes.Count ? apexes[k + 1] : n - 1;
            var exit = TraceOps.FindFullThrottle(pts, apex, limit, s);
            if (exit < 0) exit = Math.Min(limit, apex + (int)(100 / step));
            corners.Add(new Corner(k + 1, pts[entry].Position, pts[apex].Position, pts[exit].Position, braking));
        }
        return corners;
    }

    private static bool IsLocalMin(float[] v, int i, int w)
    {
        var lo = Math.Max(0, i - w);
        var hi = Math.Min(v.Length - 1, i + w);
        for (var j = lo; j <= hi; j++)
        {
            if (v[j] < v[i]) return false;
            if (v[j] == v[i] && j < i) return false; // first index of a plateau wins
        }
        return true;
    }

    /// <summary>Topographic prominence of a minimum: how far speed recovers on the weaker side.</summary>
    private static float Prominence(float[] v, int i)
    {
        float leftMax = v[i], rightMax = v[i];
        for (var j = i - 1; j >= 0 && v[j] >= v[i]; j--) leftMax = MathF.Max(leftMax, v[j]);
        for (var j = i + 1; j < v.Length && v[j] >= v[i]; j++) rightMax = MathF.Max(rightMax, v[j]);
        return MathF.Min(leftMax, rightMax) - v[i];
    }

    private static float[] Smooth(float[] v, int radius)
    {
        var r = new float[v.Length];
        for (var i = 0; i < v.Length; i++)
        {
            float sum = 0; var c = 0;
            for (var j = Math.Max(0, i - radius); j <= Math.Min(v.Length - 1, i + radius); j++) { sum += v[j]; c++; }
            r[i] = sum / c;
        }
        return r;
    }
}

internal static class TraceOps
{
    /// <summary>
    /// Corner entry index searching back from the apex: start of the braking zone, or, if the driver
    /// didn't brake, the start of the lift. Returns -1 if neither happened.
    /// </summary>
    public static int FindEntry(IReadOnlyList<TracePoint> pts, int apex, AnalysisSettings s, out bool braking, int minIndex = 0)
    {
        var step = pts.Count > 1 ? pts[1].Distance - pts[0].Distance : 2f;
        var lo = Math.Max(minIndex, apex - (int)(s.MaxBrakeSearchM / step));
        var gapAllowed = Math.Max(1, (int)(10 / step));

        braking = true;
        var found = ScanBack(pts, apex, lo, gapAllowed, p => p.Brake > s.BrakeOnThreshold);
        if (found >= 0)
            return found;
        braking = false;
        return ScanBack(pts, apex, lo, gapAllowed, p => p.Throttle < s.LiftThreshold && p.Brake <= s.BrakeOnThreshold);
    }

    /// <summary>Nearest active region at/before apex, then extend back to its start (tolerating short gaps).</summary>
    private static int ScanBack(IReadOnlyList<TracePoint> pts, int apex, int lo, int gapAllowed, Func<TracePoint, bool> active)
    {
        var j = apex;
        while (j >= lo && !active(pts[j])) j--;
        if (j < lo) return -1;
        var start = j;
        var gap = 0;
        for (j--; j >= lo; j--)
        {
            if (active(pts[j])) { start = j; gap = 0; }
            else if (++gap > gapAllowed) break;
        }
        return start;
    }

    /// <summary>First index after apex (exclusive limit) with full throttle, or -1.</summary>
    public static int FindFullThrottle(IReadOnlyList<TracePoint> pts, int apex, int limit, AnalysisSettings s)
    {
        for (var j = apex; j <= Math.Min(limit, pts.Count - 1); j++)
            if (pts[j].Throttle >= s.FullThrottleThreshold)
                return j;
        return -1;
    }

    /// <summary>Index of minimum speed in [from, to].</summary>
    public static int MinSpeedIndex(IReadOnlyList<TracePoint> pts, int from, int to)
    {
        from = Math.Clamp(from, 0, pts.Count - 1);
        to = Math.Clamp(to, from, pts.Count - 1);
        var best = from;
        for (var j = from; j <= to; j++)
            if (pts[j].SpeedKmh < pts[best].SpeedKmh) best = j;
        return best;
    }
}
