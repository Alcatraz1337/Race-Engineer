namespace RaceEngineer.Core.Strategy;

/// <summary>
/// Notices standing water (puddles under at least two wheels) and which corner it was in.
/// Says only where the water is, never anything about weather.
/// </summary>
public sealed class WetWatch(StrategySettings s)
{
    private readonly SortedSet<int> _wetCorners = [];
    private readonly Dictionary<int, int> _lastSeenLap = [];   // corner -> last lap completed with water there
    private readonly SortedSet<int> _lapCorners = [];
    private bool _lapOffTrack;

    /// <summary>Corners where water was seen this session.</summary>
    public IReadOnlyCollection<int> WetCorners => _wetCorners;

    public void OnFrame(TelemetryFrame f, int? corner)
    {
        if (f.PuddleDepth is not { } p || !IsWet(p)) return;
        if (corner is { } c)
        {
            _wetCorners.Add(c);
            _lapCorners.Add(c);
        }
        else _lapOffTrack = true;
    }

    /// <summary>One line about water seen this lap, or null.</summary>
    public string? OnLapCompleted(int lapNumber)
    {
        var fresh = new List<int>();
        foreach (var c in _lapCorners)
        {
            // Dry laps between the last sighting and this one.
            if (!_lastSeenLap.TryGetValue(c, out int last) || lapNumber - last - 1 >= s.WetRepeatLaps)
                fresh.Add(c);
            _lastSeenLap[c] = lapNumber;
        }
        bool offTrack = _lapOffTrack;
        _lapCorners.Clear();
        _lapOffTrack = false;

        if (fresh.Count > 0)
            return fresh.Count == 1 ? $"Standing water at T{fresh[0]}." : $"Standing water at T{fresh[0]} and T{fresh[1]}.";
        return offTrack ? "Standing water on track." : null;
    }

    public void Reset()
    {
        _wetCorners.Clear();
        _lastSeenLap.Clear();
        _lapCorners.Clear();
        _lapOffTrack = false;
    }

    private bool IsWet(TireQuad p)
    {
        int n = 0;
        if (p.FL > s.PuddleDepth) n++;
        if (p.FR > s.PuddleDepth) n++;
        if (p.RL > s.PuddleDepth) n++;
        if (p.RR > s.PuddleDepth) n++;
        return n >= 2;
    }
}
