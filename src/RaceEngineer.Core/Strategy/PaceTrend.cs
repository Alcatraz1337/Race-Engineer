namespace RaceEngineer.Core.Strategy;

public enum FadeCause { None, Overheating, Sliding, Wear }

public sealed record PaceReading(float? Slope, bool Fading, int? FadeSinceLap, bool Consistent, FadeCause Cause, bool RearAxle);

/// <summary>Pace slope, fade and consistency over the clean flying laps of a stint, with a likely cause for a fade.</summary>
public static class PaceTrend
{
    private const int WindowLaps = 8;
    private const int ConsistencyLaps = 4;
    private const float SlideRatio = 1.15f;
    /// <summary>A lap this much slower than the median eligible lap is a mistake, not tyre fade.</summary>
    private const float MistakeSeconds = 1.5f;

    /// <summary>Least-squares slope in seconds per lap; null with fewer than two laps.</summary>
    public static float? Slope(IReadOnlyList<float> lapTimes)
    {
        var n = lapTimes.Count;
        if (n < 2) return null;
        double meanX = (n - 1) / 2.0, meanY = lapTimes.Average(t => (double)t);
        double num = 0, den = 0;
        for (var i = 0; i < n; i++)
        {
            num += (i - meanX) * (lapTimes[i] - meanY);
            den += (i - meanX) * (i - meanX);
        }
        return (float)(num / den);
    }

    public static PaceReading Analyze(IReadOnlyList<StintLap> stint, StrategySettings s, float tyreHotC)
    {
        var eligible = new List<StintLap>();
        for (var i = 0; i < stint.Count; i++)
        {
            var l = stint[i];
            var outLap = i == 0 ? l.Stint > 1 : stint[i - 1].PitLap || stint[i - 1].Stint != l.Stint;
            if (l.Clean && l.Kind == Laps.LapKind.Flying && !l.PitLap && !outLap) eligible.Add(l);
        }

        var sorted = eligible.Select(l => l.LapTime).Order().ToList();
        var median = sorted.Count == 0 ? 0f
            : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2f;
        // Only isolated slow laps are mistakes; consecutive slow laps are a real fade and stay in the window.
        bool Slow(int i) => i >= 0 && i < eligible.Count && eligible[i].LapTime > median + MistakeSeconds;
        var steady = eligible.Where((_, i) => !(Slow(i) && !Slow(i - 1) && !Slow(i + 1))).ToList();
        var window = steady.Count > WindowLaps ? steady.GetRange(steady.Count - WindowLaps, WindowLaps) : steady;
        var slope = Slope(window.Select(l => l.LapTime).ToList());
        var fading = window.Count >= s.PaceMinLaps && slope >= s.PaceFadeSecondsPerLap;

        var tail = eligible.Count >= ConsistencyLaps ? eligible.GetRange(eligible.Count - ConsistencyLaps, ConsistencyLaps) : null;
        var consistent = tail is not null && tail.Max(l => l.LapTime) - tail.Min(l => l.LapTime) <= s.ConsistencyWindowSeconds;

        if (!fading)
            return new PaceReading(slope, false, null, consistent, FadeCause.None, false);

        var (cause, rear) = Cause(window, tyreHotC);
        return new PaceReading(slope, true, window[0].LapNumber, consistent, cause, rear);
    }

    private static (FadeCause, bool) Cause(List<StintLap> window, float tyreHotC)
    {
        if (window[^1].MeanTyreTempC is { } t && t.Max > tyreHotC)
            return (FadeCause.Overheating, MathF.Max(t.RL, t.RR) >= MathF.Max(t.FL, t.FR));

        if (window.Count >= 4)
        {
            var front = Growth(window, l => l.FrontSlip);
            var rear = Growth(window, l => l.RearSlip);
            if (front >= SlideRatio || rear >= SlideRatio)
                return (FadeCause.Sliding, rear >= front);
        }

        if (window[0].WearAtEnd is { } w0 && window[^1].WearAtEnd is { } w1 && w1.Max > w0.Max)
            return (FadeCause.Wear, false);
        return (FadeCause.None, false);
    }

    /// <summary>Ratio of the mean over the last 2 laps to the mean over the first 2; 0 when slip is missing.</summary>
    private static float Growth(List<StintLap> window, Func<StintLap, float?> slip)
    {
        var first = new[] { slip(window[0]), slip(window[1]) };
        var last = new[] { slip(window[^2]), slip(window[^1]) };
        if (first.Any(v => v is null) || last.Any(v => v is null)) return 0f;
        var a = first.Average(v => v!.Value);
        return a <= 0 ? 0f : last.Average(v => v!.Value) / a;
    }
}
