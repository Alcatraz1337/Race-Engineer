using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Strategy;

/// <summary>
/// Lap-end fuel watch. Speaks only when fuel is about to become a problem and never repeats a warning unless
/// things get worse. Tyre wear and heat are called during the lap by <see cref="LiveWatch"/>.
/// </summary>
public sealed class StrategyMonitor(StrategySettings? settings = null)
{
    private static readonly string[] TireNames = ["Front-left", "Front-right", "Rear-left", "Rear-right"];
    private readonly StrategySettings _s = settings ?? new StrategySettings();
    private readonly Queue<float> _fuelPerLap = new();
    private ComboKey? _combo;
    private float _lastFuel = -1;
    private int _fuelWarnedAtLaps = int.MaxValue;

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

        return warnings;
    }

    private void ResetAll()
    {
        _fuelPerLap.Clear();
        _lastFuel = -1;
        _fuelWarnedAtLaps = int.MaxValue;
        FuelLapsRemaining = null;
    }
}
