namespace RaceEngineer.Core.Strategy;

/// <param name="Text">What to say.</param>
/// <param name="Warning">A warning (uncapped) rather than a budgeted strategy call.</param>
/// <param name="Key">Identifies the rule that fired, e.g. <c>wear-0</c>, <c>heat-front</c>, <c>fuel-5</c>.</param>
public sealed record LiveCall(string Text, bool Warning, string Key);

/// <summary>
/// Checks tyre wear, sustained tyre heat and fuel about every 5 s of frame time and says each threshold once per
/// stint. A value that moves back up (rewind, pit) never re-fires a threshold already called this stint.
/// </summary>
public sealed class LiveWatch(StrategySettings s, float tyreHotC)
{
    private const long CheckEveryMs = 5000;
    private const float SustainedHotSeconds = 20f;
    private const float HotLapResetSeconds = 5f;
    private const float MaxFrameGapSeconds = 1f;
    private const float MovingKmh = 5f;
    private static readonly string[] TyreNames = ["Front-left", "Front-right", "Rear-left", "Rear-right"];
    private static readonly (int Fuel, string Text)[] FuelCalls = [(5, "Fuel for 5 laps."), (2, "Fuel for 2 laps.")];

    private long? _nextCheckMs;
    private long? _lastMs;
    private readonly HashSet<string> _fired = [];
    // Seconds spent hot on [front, rear] in the current lap.
    private readonly float[] _hotSeconds = new float[2];
    private readonly bool[] _heatFired = new bool[2];

    public IReadOnlyList<LiveCall> OnFrame(TelemetryFrame f, float? fuelLapsRemaining)
    {
        var dt = _lastMs is { } last ? Math.Clamp((f.TimestampMs - last) / 1000f, 0f, MaxFrameGapSeconds) : 0f;
        _lastMs = f.TimestampMs;
        if (f.SpeedKmh > MovingKmh)
        {
            var t = f.TireTempC;
            if ((t.FL + t.FR) / 2 > tyreHotC) _hotSeconds[0] += dt;
            if ((t.RL + t.RR) / 2 > tyreHotC) _hotSeconds[1] += dt;
        }

        // A clock that went backwards (rewind) restarts the cadence rather than waiting for it to catch up.
        if (_nextCheckMs is { } next && f.TimestampMs < next && f.TimestampMs >= next - CheckEveryMs) return [];
        _nextCheckMs = f.TimestampMs + CheckEveryMs;

        var calls = new List<LiveCall>();
        if (f.TireWear is { } wear) Wear(wear, calls);
        Heat(calls);
        if (fuelLapsRemaining is { } fuel) Fuel(fuel, calls);
        return calls;
    }

    /// <summary>A lap is over: the heat time is per lap, and an axle that stayed cool this lap can be called again.</summary>
    public void OnLapCompleted()
    {
        for (var axle = 0; axle < 2; axle++)
        {
            if (_hotSeconds[axle] < HotLapResetSeconds) _heatFired[axle] = false;
            _hotSeconds[axle] = 0;
        }
    }

    /// <summary>Fresh tyres or a new stint: every threshold can be called again.</summary>
    public void NewStint()
    {
        _fired.Clear();
        Array.Clear(_heatFired);
        Array.Clear(_hotSeconds);
    }

    public void Reset()
    {
        NewStint();
        _nextCheckMs = _lastMs = null;
    }

    private void Wear(TireQuad wear, List<LiveCall> calls)
    {
        float[] w = [wear.FL, wear.FR, wear.RL, wear.RR];
        var worst = Array.IndexOf(w, w.Max());
        var axle = worst / 2 * 2; // first tyre of the axle holding the worst tyre
        var bothOnAxle = Math.Min(w[axle], w[axle + 1]);

        // Several thresholds crossed at once: speak the highest, mark the lower ones as said.
        for (var i = s.TireWearWarnings.Length - 1; i >= 0; i--)
        {
            var threshold = s.TireWearWarnings[i];
            if (w[worst] < threshold) continue;
            var key = $"wear-{i}";
            if (_fired.Contains(key)) break;
            for (var j = 0; j <= i; j++) _fired.Add($"wear-{j}");
            var percent = MathF.Round(threshold * 100);
            var who = bothOnAxle >= threshold ? (axle == 0 ? "Fronts" : "Rears") : TyreNames[worst];
            calls.Add(new LiveCall($"{who} at {percent} percent.", false, key));
            break;
        }
        if (w[worst] >= s.TyreLimit && _fired.Add("wear-limit"))
            calls.Add(new LiveCall($"{TyreNames[worst]} at the limit, box soon.", true, "wear-limit"));
    }

    private void Heat(List<LiveCall> calls)
    {
        for (var axle = 0; axle < 2; axle++)
        {
            if (_heatFired[axle] || _hotSeconds[axle] < SustainedHotSeconds) continue;
            _heatFired[axle] = true;
            calls.Add(axle == 0
                ? new LiveCall("Fronts running hot.", false, "heat-front")
                : new LiveCall("Rears running hot.", false, "heat-rear"));
        }
    }

    private void Fuel(float laps, List<LiveCall> calls)
    {
        for (var i = 0; i < FuelCalls.Length; i++)
        {
            var (threshold, text) = FuelCalls[i];
            if (laps >= threshold || _fired.Contains($"fuel-{threshold}")) continue;
            // Falling straight below a lower threshold says only that one.
            for (var j = 0; j <= i; j++) _fired.Add($"fuel-{FuelCalls[j].Fuel}");
            calls.RemoveAll(c => c.Key.StartsWith("fuel-"));
            calls.Add(new LiveCall(text, false, $"fuel-{threshold}"));
        }
    }
}
