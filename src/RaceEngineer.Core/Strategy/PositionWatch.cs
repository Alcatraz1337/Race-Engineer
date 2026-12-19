using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Strategy;

/// <summary>A settled change of race position; <paramref name="Corner"/> is where the raw change first appeared.</summary>
public sealed record PositionChange(int LapNumber, int From, int To, int? Corner);

/// <summary>
/// Tracks race position from frames. A new position only counts once it has held for
/// <see cref="StrategySettings.PositionHoldSeconds"/>, so brief swaps in a corner are ignored.
/// Calls take turns: a move of 2+ places is offered at once (<see cref="TakeImmediate"/>), smaller net moves wait until
/// 2 laps have completed since the last position call. A position counts as announced only once
/// <see cref="MarkAnnounced"/> is called, so a call dropped unspoken is offered again with fresh numbers.
/// Never says anything about rivals or gaps.
/// </summary>
public sealed class PositionWatch(StrategySettings s)
{
    private readonly List<PositionChange> _history = [];
    private readonly List<PositionChange> _lap = [];
    private int? _raw;
    private long _rawSinceMs;
    private int? _rawCorner;
    private int _lapsSinceCall;
    private long _nowMs;
    private long _settledAtMs;

    /// <summary>A big move is called only after the settled position has stayed put this long, so a pit stop or a multi-car pass is said once.</summary>
    public const float ImmediateStableSeconds = 8f;

    /// <summary>Settled position.</summary>
    public int? Position { get; private set; }
    /// <summary>The last position spoken (or the first settled one, until something is said).</summary>
    public int? Announced { get; private set; }
    /// <summary>First settled position of the session.</summary>
    public int? StartPosition { get; private set; }
    /// <summary>Every settled change this session.</summary>
    public IReadOnlyList<PositionChange> History => _history;

    public void OnFrame(TelemetryFrame f, int? corner)
    {
        if (f.RacePosition is not { } pos) return;
        _nowMs = f.TimestampMs;

        if (Position is null)
        {
            Position = StartPosition = Announced = _raw = pos;
            _rawSinceMs = _settledAtMs = f.TimestampMs;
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
        _settledAtMs = f.TimestampMs;
    }

    /// <summary>
    /// A line for a settled move of 2+ places since the last position call that has been stable for <see cref="ImmediateStableSeconds"/>, or null. Does not change
    /// <see cref="Announced"/>: call <see cref="MarkAnnounced"/> when the line is actually spoken.
    /// </summary>
    public string? TakeImmediate()
    {
        if (Position is not { } now || Announced is not { } was) return null;
        var net = was - now; // positive = places gained
        if (Math.Abs(net) < 2 || _nowMs - _settledAtMs < ImmediateStableSeconds * 1000f) return null;
        return net > 0 ? $"Up {net}, P{now}." : $"Down {-net}, P{now}.";
    }

    /// <summary>The current position has been spoken: the next call counts from here, after 2 more laps.</summary>
    public void MarkAnnounced()
    {
        Announced = Position;
        _lapsSinceCall = 0;
    }

    /// <summary>
    /// One line about the net change since <see cref="Announced"/>, or null when there is nothing to say or fewer than
    /// 2 laps have completed since the last position call (the standing-start line is always allowed). Does not change
    /// <see cref="Announced"/>: call <see cref="MarkAnnounced"/> when the line is actually spoken.
    /// </summary>
    public string? OnLapCompleted(CompletedLap lap, LapReport? report)
    {
        var changes = _lap.ToArray();
        _lap.Clear();
        _lapsSinceCall++;
        if (Position is not { } to || Announced is not { } from) return null;
        int net = from - to; // positive = places gained

        if (lap.Kind == LapKind.StandingStart)
            return net > 0 ? $"P{to} after lap one, gained {net}."
                : net < 0 ? $"P{to} after lap one, lost {-net}."
                : $"P{to} after lap one.";

        if (net == 0 || _lapsSinceCall < 2) return null;
        if (net > 0) return $"Up {net}, P{to}.";

        var cmp = report?.VsPrevious;
        if (cmp is not null)
        {
            var (costlyChange, costly) = changes.Where(c => c.To > c.From && c.Corner is not null)
                .Select(c => (Change: c, Corner: cmp.Corners.FirstOrDefault(k => k.Number == c.Corner)))
                .Where(x => x.Corner is not null && x.Corner.TimeDelta >= s.MistakeLossSeconds)
                .OrderByDescending(x => x.Corner!.TimeDelta)
                .FirstOrDefault();
            if (costly is not null) return $"Lost P{costlyChange.From} at T{costly.Number}, that cost you.";
            if (lap.IsClean && cmp.Delta <= 0.5f) return $"P{to}, clean lap, they're just quicker.";
        }
        return $"Down {-net}, P{to}.";
    }

    public void Reset()
    {
        _history.Clear();
        _lap.Clear();
        Position = StartPosition = Announced = _raw = _rawCorner = null;
        _rawSinceMs = _nowMs = _settledAtMs = 0;
        _lapsSinceCall = 0;
    }
}
