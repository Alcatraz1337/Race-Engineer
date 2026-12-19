namespace RaceEngineer.Core.Strategy;

/// <param name="Text">What to say.</param>
/// <param name="Warning">A warning (uncapped) rather than a budgeted strategy call.</param>
/// <param name="Key">Identifies the rule that fired, e.g. <c>wear-0</c>, <c>heat-front</c>, <c>fuel-5</c>.</param>
public sealed record LiveCall(string Text, bool Warning, string Key);

/// <summary>
/// Checks tyre wear, sustained tyre heat and fuel about every 5 s of frame time and says each threshold once per
/// stint. A threshold counts as said only once <see cref="MarkSpoken"/> is called for its key, so a call that
/// was dropped unspoken (no budget left) is re-evaluated at the next check with current values. A value that moves
/// back up (rewind) never re-fires a threshold already said. Wear thresholds re-arm only when wear dropped by more
/// than 0.1 (a tyre change); a new stint re-arms fuel and heat. Wear levels at or above the tyre limit and fuel
/// thresholds at or below the lap-end fuel warning are skipped: those warnings cover them.
/// </summary>
public sealed class LiveWatch(StrategySettings s, float tyreHotC)
{
    private const long CheckEveryMs = 5000;
    private const float SustainedHotSeconds = 20f;
    private const float HotLapResetSeconds = 5f;
    private const float MaxFrameGapSeconds = 1f;
    private const float MovingKmh = 5f;
    private static readonly string[] TyreNames = ["Front-left", "Front-right", "Rear-left", "Rear-right"];
    private static readonly int[] AllFuelCalls = [5, 2];
    private readonly int[] _fuelCalls = AllFuelCalls.Where(t => t > s.FuelLapsWarning).ToArray();
    // Ascending; key wear-i is _wearLevels[i].
    private readonly float[] _wearLevels = s.TireWearWarnings.Where(l => l < s.TyreLimit).Order().ToArray();

    private long? _nextCheckMs;
    private long? _lastMs;
    private const float TyreChangeDrop = 0.1f;
    private readonly HashSet<string> _fired = [];
    private readonly HashSet<string> _wearFired = [];
    private float _peakWear;
    // Seconds spent hot on [front, rear] in the current lap.
    private readonly float[] _hotSeconds = new float[2];
    private readonly bool[] _heatFired = new bool[2];

    /// <summary>The call with this key was spoken: its threshold (and any lower one of the same kind) is done for the stint.</summary>
    public void MarkSpoken(string key)
    {
        if (key.StartsWith("heat-")) _heatFired[key == "heat-front" ? 0 : 1] = true;
        else if (key.StartsWith("wear-") && int.TryParse(key[5..], out var level))
            for (var j = 0; j <= level; j++) _wearFired.Add($"wear-{j}");
        else if (key.StartsWith("fuel-") && int.TryParse(key[5..], out var laps))
            foreach (var threshold in _fuelCalls.Where(t => t >= laps)) _fired.Add($"fuel-{threshold}");
    }

    /// <summary>True when the call with this key has been said this stint (or its threshold was passed by a later call).</summary>
    public bool IsSpoken(string key) => key switch
    {
        "heat-front" => _heatFired[0],
        "heat-rear" => _heatFired[1],
        _ => _fired.Contains(key) || _wearFired.Contains(key),
    };

    public IReadOnlyList<LiveCall> OnFrame(TelemetryFrame f, float? fuelLapsRemaining, int? raceLapsLeft = null)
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
        if (fuelLapsRemaining is { } fuel) Fuel(fuel, raceLapsLeft, calls);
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

    /// <summary>A new stint re-arms fuel and heat. Wear re-arms by itself when the frames show a tyre change.</summary>
    public void NewStint()
    {
        _fired.Clear();
        Array.Clear(_heatFired);
        Array.Clear(_hotSeconds);
    }

    public void Reset()
    {
        NewStint();
        _wearFired.Clear();
        _peakWear = 0;
        _nextCheckMs = _lastMs = null;
    }

    private void Wear(TireQuad wear, List<LiveCall> calls)
    {
        float[] w = [wear.FL, wear.FR, wear.RL, wear.RR];
        var worst = Array.IndexOf(w, w.Max());
        if (w[worst] < _peakWear - TyreChangeDrop) _wearFired.Clear(); // fresh tyres
        _peakWear = w[worst] < _peakWear - TyreChangeDrop ? w[worst] : MathF.Max(_peakWear, w[worst]);

        var axle = worst / 2 * 2; // first tyre of the axle holding the worst tyre
        var lowerOfAxle = Math.Min(w[axle], w[axle + 1]);

        // Several thresholds crossed at once: speak the highest, with the actual value.
        for (var i = _wearLevels.Length - 1; i >= 0; i--)
        {
            var threshold = _wearLevels[i];
            if (w[worst] < threshold) continue;
            var key = $"wear-{i}";
            if (_wearFired.Contains(key)) break;
            var both = lowerOfAxle >= threshold;
            var who = both ? (axle == 0 ? "Fronts" : "Rears") : TyreNames[worst];
            var percent = MathF.Round((both ? MathF.Max(w[axle], w[axle + 1]) : w[worst]) * 100);
            calls.Add(new LiveCall($"{who} at {percent} percent.", false, key));
            break;
        }
        if (w[worst] >= s.TyreLimit && _wearFired.Add("wear-limit"))
            calls.Add(new LiveCall($"{TyreNames[worst]} at the limit, box soon.", true, "wear-limit"));
    }

    private void Heat(List<LiveCall> calls)
    {
        for (var axle = 0; axle < 2; axle++)
        {
            if (_heatFired[axle] || _hotSeconds[axle] < SustainedHotSeconds) continue;
            calls.Add(axle == 0
                ? new LiveCall("Fronts running hot.", false, "heat-front")
                : new LiveCall("Rears running hot.", false, "heat-rear"));
        }
    }

    /// <param name="raceLapsLeft">Race laps still to run when a race length is set: silent while the fuel lasts.</param>
    private void Fuel(float laps, int? raceLapsLeft, List<LiveCall> calls)
    {
        // The lowest threshold passed that hasn't been said; the text states the actual laps left.
        var crossed = _fuelCalls.Where(t => laps < t && !_fired.Contains($"fuel-{t}")).ToList();
        if (crossed.Count == 0) return;
        if (raceLapsLeft is { } left && laps >= left) return; // enough to the end: stays armed
        var whole = (int)MathF.Floor(laps);
        var text = whole <= 0 ? "Not enough fuel to finish this lap."
            : $"Fuel for {(whole == 1 ? "1 lap" : $"{whole} laps")}{(raceLapsLeft is { } togo ? $", {togo} to go" : "")}.";
        calls.Add(new LiveCall(text, false, $"fuel-{crossed.Min()}"));
    }
}
