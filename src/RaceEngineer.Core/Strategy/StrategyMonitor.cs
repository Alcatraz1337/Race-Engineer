using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Strategy;

public sealed record StrategySettings
{
    /// <summary>Warn when estimated fuel laps drop below this.</summary>
    public float FuelLapsWarning { get; init; } = 2f;
    /// <summary>Warn when any tire's wear passes these levels (0 = new, 1 = gone).</summary>
    public float[] TireWearWarnings { get; init; } = [0.7f, 0.85f];
    public int FuelAverageLaps { get; init; } = 3;
}

/// <summary>
/// Low-priority fuel and tire-wear watch. Speaks only when something is about to become a problem,
/// and never repeats a warning unless things get worse. Tire temperatures are overlay-only.
/// </summary>
public sealed class StrategyMonitor(StrategySettings? settings = null)
{
    private static readonly string[] TireNames = ["Front-left", "Front-right", "Rear-left", "Rear-right"];
    private readonly StrategySettings _s = settings ?? new StrategySettings();
    private readonly Queue<float> _fuelPerLap = new();
    private ComboKey? _combo;
    private float _lastFuel = -1;
    private int _fuelWarnedAtLaps = int.MaxValue;
    private int _wearLevelWarned = -1;
    private float _lastMaxWear = -1;

    /// <summary>Estimated laps of fuel left, or null when unknown (no consumption seen, or game has no fuel data).</summary>
    public float? FuelLapsRemaining { get; private set; }

    /// <summary>Feed frames to notice refuels and session changes.</summary>
    public void OnFrame(TelemetryFrame f)
    {
        if (_combo != f.Combo)
        {
            ResetAll();
            _combo = f.Combo;
        }
        if (f.Fuel is { } fuel)
        {
            if (_lastFuel >= 0 && fuel > _lastFuel + 0.05f)
            {
                // Refuelled (or a new session): forget fuel warnings, keep consumption history.
                _fuelWarnedAtLaps = int.MaxValue;
            }
            _lastFuel = fuel;
            if (FuelPerLap is { } per && per > 0)
                FuelLapsRemaining = fuel / per;
        }
        if (f.TireWear is { } wear)
        {
            if (_lastMaxWear >= 0 && wear.Max < _lastMaxWear - 0.1f)
                _wearLevelWarned = -1; // fresh tires
            _lastMaxWear = wear.Max;
        }
    }

    public float? FuelPerLap => _fuelPerLap.Count == 0 ? null : _fuelPerLap.Average();

    /// <summary>Returns warnings to speak (usually none).</summary>
    public IReadOnlyList<string> OnLapCompleted(CompletedLap lap)
    {
        var warnings = new List<string>();

        if (lap.Kind != LapKind.Partial && lap.FuelUsed is { } used && used > 0.0005f && !lap.Problems.Contains("rewind"))
        {
            _fuelPerLap.Enqueue(used);
            while (_fuelPerLap.Count > _s.FuelAverageLaps) _fuelPerLap.Dequeue();
        }
        if (lap.FuelAtEnd is { } fuel && FuelPerLap is { } per && per > 0)
        {
            var laps = fuel / per;
            FuelLapsRemaining = laps;
            var whole = (int)MathF.Floor(laps);
            if (laps < _s.FuelLapsWarning && whole < _fuelWarnedAtLaps)
            {
                _fuelWarnedAtLaps = whole;
                warnings.Add(whole <= 0 ? "Not enough fuel to finish this lap." : (whole == 1 ? "Fuel for 1 more lap." : $"Fuel for {whole} more laps."));
            }
        }

        if (lap.TireWearAtEnd is { } wear)
        {
            float[] w = [wear.FL, wear.FR, wear.RL, wear.RR];
            var worst = Array.IndexOf(w, w.Max());
            var level = -1;
            for (var i = 0; i < _s.TireWearWarnings.Length; i++)
                if (w[worst] >= _s.TireWearWarnings[i]) level = i;
            if (level > _wearLevelWarned)
            {
                _wearLevelWarned = level;
                warnings.Add($"{TireNames[worst]} at {MathF.Round(w[worst] * 100)}% wear, look after it.");
            }
        }
        return warnings;
    }

    private void ResetAll()
    {
        _fuelPerLap.Clear();
        _lastFuel = -1;
        _fuelWarnedAtLaps = int.MaxValue;
        _wearLevelWarned = -1;
        _lastMaxWear = -1;
        FuelLapsRemaining = null;
    }
}
