using System.Numerics;
using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Analysis;

public readonly record struct Projection(float Distance, int Index, float Offset);

/// <summary>
/// Locates positions on a reference lap by nearest point on its polyline (3D, so bridges/crossovers
/// stay distinct). Never uses steering. Distances are in the reference lap's distance coordinate.
/// </summary>
public sealed class TrackProjector
{
    private readonly IReadOnlyList<TracePoint> _pts;

    public TrackProjector(IReadOnlyList<TracePoint> points)
    {
        if (points.Count < 2)
            throw new ArgumentException("Need at least two points.", nameof(points));
        _pts = points;
    }

    public float Length => _pts[^1].Distance;
    public int Count => _pts.Count;

    /// <summary>Nearest point among segments [from, to).</summary>
    public Projection Project(Vector3 p, int from = 0, int to = int.MaxValue)
    {
        from = Math.Clamp(from, 0, _pts.Count - 2);
        to = Math.Clamp(to, from + 1, _pts.Count - 1);
        var best = new Projection(0, from, float.MaxValue);
        for (var i = from; i < to; i++)
        {
            var a = _pts[i].Position;
            var b = _pts[i + 1].Position;
            var ab = b - a;
            var len2 = ab.LengthSquared();
            var t = len2 > 1e-6f ? Math.Clamp(Vector3.Dot(p - a, ab) / len2, 0f, 1f) : 0f;
            var d = Vector3.Distance(p, a + ab * t);
            if (d < best.Offset)
                best = new Projection(_pts[i].Distance + (_pts[i + 1].Distance - _pts[i].Distance) * t, i, d);
        }
        return best;
    }

    /// <summary>
    /// Follows a moving point along the reference: searches a window ahead of the last match and falls
    /// back to a full search when lost (e.g. after a spin or reset).
    /// </summary>
    public sealed class Follower(TrackProjector projector, int behind = 10, int ahead = 75, float lostOffset = 30f)
    {
        private int _index = -1;

        public Projection Next(Vector3 p)
        {
            Projection r;
            if (_index < 0)
            {
                // Start of a lap: start/finish is near both ends, so begin in the first 10%.
                r = projector.Project(p, 0, Math.Max(2, projector.Count / 10));
                if (r.Offset > lostOffset)
                    r = projector.Project(p);
            }
            else
            {
                r = projector.Project(p, _index - behind, _index + ahead);
                if (r.Offset > lostOffset)
                {
                    var global = projector.Project(p);
                    if (global.Offset < r.Offset) r = global;
                }
            }
            _index = r.Index;
            return r;
        }

        public void Reset() => _index = -1;
    }
}
