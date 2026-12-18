using System.Numerics;

namespace RaceEngineer.Core.Laps;

/// <summary>
/// Splits the frame stream into laps on lap-number change and judges whether each lap is usable.
/// FM8 doesn't flag track-limit invalidation, so validity is heuristic (time, distance, continuity).
/// </summary>
public sealed class LapRecorder
{
    private readonly Func<ComboKey, float?> _trackLength;
    private readonly List<TelemetryFrame> _frames = new(8000);
    private readonly List<string> _problems = [];
    private TelemetryFrame? _last;

    /// <param name="trackLength">Known lap length for a combo (e.g. from the stored PB), or null if unknown.</param>
    public LapRecorder(Func<ComboKey, float?>? trackLength = null)
    {
        _trackLength = trackLength ?? (_ => null);
    }

    public event Action<CompletedLap>? LapCompleted;

    /// <summary>Feed one frame. Returns the completed lap when this frame starts a new lap.</summary>
    public CompletedLap? Add(TelemetryFrame f)
    {
        CompletedLap? completed = null;
        var last = _last;
        if (last is not null)
        {
            if (f.Combo != last.Combo)
            {
                Reset();
            }
            else if (f.LapNumber != last.LapNumber)
            {
                if (f.LapNumber == last.LapNumber + 1)
                    completed = Finish(f);
                Reset();
            }
            else
            {
                CheckContinuity(last, f);
            }
        }

        _frames.Add(f);
        _last = f;
        if (completed is not null)
            LapCompleted?.Invoke(completed);
        return completed;
    }

    private void CheckContinuity(TelemetryFrame prev, TelemetryFrame f)
    {
        if (prev.CurrentLapTime is { } pt && f.CurrentLapTime is { } t && t < pt - 0.2f)
            AddProblem("rewind");
        if (f.TimestampMs - prev.TimestampMs > 1000)
            AddProblem("gap");
        if (Vector3.Distance(prev.Position, f.Position) > 50f)
            AddProblem("teleport");
    }

    private void AddProblem(string p)
    {
        if (!_problems.Contains(p))
            _problems.Add(p);
    }

    private void Reset()
    {
        _frames.Clear();
        _problems.Clear();
    }

    private CompletedLap? Finish(TelemetryFrame nextLapFirst)
    {
        if (_frames.Count < 10)
            return null;

        var first = _frames[0];
        var lastF = _frames[^1];
        var problems = new List<string>(_problems);

        var lapTime = nextLapFirst.LastLapTime ?? lastF.CurrentLapTime ?? (lastF.TimestampMs - first.TimestampMs) / 1000f;
        if (lapTime <= 0)
            problems.Add("no-time");

        var startedAtLine = first.LapDistance < 30f && (first.CurrentLapTime ?? 0f) < 1.5f;
        var kind = !startedAtLine ? LapKind.Partial
            : first.SpeedKmh > 30f ? LapKind.Flying
            : first.LapNumber == 0 ? LapKind.StandingStart
            : LapKind.Flying;

        var trace = new LapTrace
        {
            Combo = first.Combo,
            LapNumber = first.LapNumber,
            LapTime = lapTime,
            Points = Resample(_frames, lapTime, LapTrace.DefaultStep),
        };

        var known = _trackLength(first.Combo);
        if (known is { } len)
        {
            if (trace.Length < len * 0.9f || trace.Length > len * 1.1f)
                problems.Add("distance");
        }
        else if (trace.Length < 500f)
        {
            problems.Add("distance");
        }

        return new CompletedLap
        {
            Trace = trace,
            Kind = kind,
            Problems = problems,
            FuelAtStart = first.Fuel,
            FuelAtEnd = lastF.Fuel,
            TireWearAtEnd = lastF.TireWear,
        };
    }

    /// <summary>Resample frames at a fixed lap-distance step, linearly interpolating every channel.</summary>
    public static List<TracePoint> Resample(IReadOnlyList<TelemetryFrame> frames, float lapTime, float step)
    {
        // Monotonic subset: drop frames that didn't advance (stationary, or tiny backwards jitter).
        var raw = new List<TracePoint>(frames.Count + 1);
        var t0 = frames[0].TimestampMs;
        foreach (var f in frames)
        {
            var p = new TracePoint(f.LapDistance, f.CurrentLapTime ?? (f.TimestampMs - t0) / 1000f,
                f.Position, f.SpeedKmh, f.Throttle, f.Brake, f.Gear);
            if (raw.Count == 0 || p.Distance > raw[^1].Distance + 0.01f)
                raw.Add(p);
        }

        // Extrapolate the line crossing: the last frame is just short of the line.
        var end = raw[^1];
        var remaining = lapTime - end.Time;
        if (remaining > 0 && remaining < 1f)
        {
            var dist = end.Distance + end.SpeedKmh / 3.6f * remaining;
            raw.Add(end with { Distance = dist, Time = lapTime });
        }

        var result = new List<TracePoint>((int)(raw[^1].Distance / step) + 2);
        var j = 0;
        for (var d = MathF.Max(0f, MathF.Ceiling(raw[0].Distance / step) * step); d <= raw[^1].Distance; d += step)
        {
            while (j < raw.Count - 2 && raw[j + 1].Distance < d)
                j++;
            result.Add(Lerp(raw[j], raw[j + 1 < raw.Count ? j + 1 : j], d));
        }
        return result;
    }

    private static TracePoint Lerp(TracePoint a, TracePoint b, float d)
    {
        var span = b.Distance - a.Distance;
        var k = span <= 0 ? 0f : Math.Clamp((d - a.Distance) / span, 0f, 1f);
        return new TracePoint(
            d,
            a.Time + (b.Time - a.Time) * k,
            Vector3.Lerp(a.Position, b.Position, k),
            a.SpeedKmh + (b.SpeedKmh - a.SpeedKmh) * k,
            a.Throttle + (b.Throttle - a.Throttle) * k,
            a.Brake + (b.Brake - a.Brake) * k,
            k < 0.5f ? a.Gear : b.Gear);
    }
}
