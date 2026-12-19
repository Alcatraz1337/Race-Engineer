using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Strategy;

/// <summary>A settled change of race position; <paramref name="Corner"/> is where the raw change first appeared.</summary>
public sealed record PositionChange(int LapNumber, int From, int To, int? Corner);

/// <summary>
/// Tracks race position from frames. A new position only counts once it has held for
/// <see cref="StrategySettings.PositionHoldSeconds"/>, so brief swaps in a corner are ignored.
/// Never says anything about rivals or gaps.
/// </summary>
public sealed class PositionWatch(StrategySettings s)
{
    private readonly List<PositionChange> _history = [];
    private readonly List<PositionChange> _lap = [];
    private int? _raw;
    private long _rawSinceMs;
    private int? _rawCorner;

    /// <summary>Settled position.</summary>
    public int? Position { get; private set; }
    /// <summary>First settled position of the session.</summary>
    public int? StartPosition { get; private set; }
    /// <summary>Every settled change this session.</summary>
    public IReadOnlyList<PositionChange> History => _history;

    public void OnFrame(TelemetryFrame f, int? corner)
    {
        if (f.RacePosition is not { } pos) return;

        if (Position is null)
        {
            Position = StartPosition = _raw = pos;
            _rawSinceMs = f.TimestampMs;
            return;
        }

        if (pos != _raw || f.TimestampMs < _rawSinceMs)
        {
            _raw = pos;
            _rawSinceMs = f.TimestampMs;
            _rawCorner = corner;
        }

        if (pos == Position || f.TimestampMs - _rawSinceMs < s.PositionHoldSeconds * 1000f) return;

        var change = new PositionChange(f.LapNumber, Position.Value, pos, _rawCorner);
        _history.Add(change);
        _lap.Add(change);
        Position = pos;
    }

    /// <summary>One line about this lap's net position change, or null when there is nothing to say.</summary>
    public string? OnLapCompleted(CompletedLap lap, LapReport? report)
    {
        var changes = _lap.ToArray();
        _lap.Clear();
        if (Position is not { } now) return null;

        int from = changes.Length > 0 ? changes[0].From : now;
        int to = changes.Length > 0 ? changes[^1].To : now;
        int net = from - to; // positive = places gained

        if (lap.Kind == LapKind.StandingStart)
            return net > 0 ? $"P{to} after lap one, gained {net}."
                : net < 0 ? $"P{to} after lap one, lost {-net}."
                : $"P{to} after lap one.";

        if (net > 0) return net >= 2 ? $"Up {net}, P{to}." : $"Up to P{to}.";
        if (net == 0) return null;

        var cmp = report?.VsPrevious;
        if (cmp is not null)
        {
            var costly = changes.Where(c => c.To > c.From && c.Corner is not null)
                .Select(c => cmp.Corners.FirstOrDefault(k => k.Number == c.Corner))
                .Where(k => k is not null && k.TimeDelta >= s.MistakeLossSeconds)
                .OrderByDescending(k => k!.TimeDelta)
                .FirstOrDefault();
            if (costly is not null) return $"Lost P{from} at T{costly.Number}, that cost you.";
            if (lap.IsClean && cmp.Delta <= 0.5f) return $"P{to}, clean lap, they're just quicker.";
        }
        return $"Down to P{to}.";
    }

    public void Reset()
    {
        _history.Clear();
        _lap.Clear();
        Position = StartPosition = _raw = _rawCorner = null;
        _rawSinceMs = 0;
    }
}
