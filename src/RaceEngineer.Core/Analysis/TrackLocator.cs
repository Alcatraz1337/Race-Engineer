using System.Numerics;
using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Analysis;

/// <summary>Where the car is on the reference lap.</summary>
/// <param name="Distance">Distance along the reference lap (m).</param>
/// <param name="ToNextEntry">Meters to the next corner's braking/lift point; null without a corner map.</param>
/// <param name="Corner">
/// Number of the corner the car is in or about to enter, null without a corner map. Switches to the next corner
/// <see cref="AnalysisSettings.SegmentLeadInM"/> before its entry: the same boundary the per-corner time deltas use,
/// so the corner shown is the one whose time is being measured.
/// </param>
public readonly record struct TrackLocation(float Distance, float? ToNextEntry, int? Corner);

/// <summary>
/// Live position on a reference lap: where the car is, which corner it is in, and how far it is to the next
/// corner's braking point. Position-only (no steering), 60 Hz-cheap thanks to the windowed follower.
/// </summary>
public sealed class TrackLocator
{
    private readonly TrackProjector _projector;
    private readonly TrackProjector.Follower _follower;
    private readonly float[] _entries;
    private readonly float[] _starts;
    private readonly int[] _numbers;
    private int _lap = -1;

    public TrackLocator(LapTrace reference, CornerMap? map, AnalysisSettings? settings = null)
    {
        var leadIn = (settings ?? new AnalysisSettings()).SegmentLeadInM;
        _projector = new TrackProjector(reference.Points);
        _follower = new TrackProjector.Follower(_projector);
        var entries = new List<float>();
        var numbers = new List<int>();
        var cursor = 0;
        foreach (var c in map?.Corners ?? [])
        {
            var p = _projector.Project(c.Entry, cursor);
            entries.Add(p.Distance);
            numbers.Add(c.Number);
            cursor = p.Index;
        }
        _entries = entries.ToArray();
        _numbers = numbers.ToArray();
        _starts = new float[_entries.Length];
        for (var k = 0; k < _starts.Length; k++)
            _starts[k] = MathF.Max(k > 0 ? _starts[k - 1] : 0f, _entries[k] - leadIn);
    }

    public float Length => _projector.Length;

    public TrackLocation Locate(Vector3 position, int lapNumber)
    {
        if (lapNumber != _lap)
        {
            _follower.Reset();
            _lap = lapNumber;
        }
        var d = _follower.Next(position).Distance;
        if (_entries.Length == 0)
            return new TrackLocation(d, null, null);
        return new TrackLocation(d, ToNextEntry(d), CornerAt(d));
    }

    private float ToNextEntry(float d)
    {
        foreach (var e in _entries)
            if (e > d)
                return e - d;
        return Length - d + _entries[0]; // next corner is on the next lap
    }

    /// <summary>Last corner whose segment has started; before the first one the car is still in the last corner's.</summary>
    private int CornerAt(float d)
    {
        var k = _starts.Length - 1;
        for (var i = 0; i < _starts.Length; i++)
            if (_starts[i] <= d) k = i;
            else break;
        return _numbers[k];
    }
}
