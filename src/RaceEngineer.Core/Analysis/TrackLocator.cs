using System.Numerics;
using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Analysis;

/// <summary>
/// Live position on a reference lap: where the car is and how far it is to the next corner's braking point.
/// Position-only (no steering), 60 Hz-cheap thanks to the windowed follower.
/// </summary>
public sealed class TrackLocator
{
    private readonly TrackProjector _projector;
    private readonly TrackProjector.Follower _follower;
    private readonly float[] _entries;
    private int _lap = -1;

    public TrackLocator(LapTrace reference, CornerMap? map)
    {
        _projector = new TrackProjector(reference.Points);
        _follower = new TrackProjector.Follower(_projector);
        var entries = new List<float>();
        var cursor = 0;
        foreach (var c in map?.Corners ?? [])
        {
            var p = _projector.Project(c.Entry, cursor);
            entries.Add(p.Distance);
            cursor = p.Index;
        }
        _entries = entries.ToArray();
    }

    public float Length => _projector.Length;

    /// <summary>Returns (distance along reference, meters to next corner entry or null if no corners).</summary>
    public (float Distance, float? ToNextEntry) Locate(Vector3 position, int lapNumber)
    {
        if (lapNumber != _lap)
        {
            _follower.Reset();
            _lap = lapNumber;
        }
        var d = _follower.Next(position).Distance;
        if (_entries.Length == 0)
            return (d, null);
        foreach (var e in _entries)
            if (e > d)
                return (d, e - d);
        return (d, Length - d + _entries[0]); // next corner is on the next lap
    }
}
