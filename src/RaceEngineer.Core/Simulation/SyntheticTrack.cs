using System.Numerics;

namespace RaceEngineer.Core.Simulation;

/// <summary>
/// A made-up closed circuit plus a simple driver model, for tests and the "simulate" command.
/// Not physics — just enough to produce believable speed/brake/throttle traces per corner.
/// </summary>
public sealed class SyntheticTrack
{
    public sealed record Segment(float Length, float Radius = 0f, float AngleDeg = 0f, bool Lift = false)
    {
        public bool IsArc => Radius > 0;
        public float ArcLength => IsArc ? Radius * MathF.Abs(AngleDeg) * MathF.PI / 180f : Length;
    }

    /// <summary>Per-corner driver behaviour relative to the "ideal" model.</summary>
    public sealed record CornerStyle(float BrakeDecel = 14f, float MinSpeedFactor = 1f, float ThrottleDelay = 0f);

    private const float Ds = 1f;
    private readonly List<Vector3> _center = [];
    private readonly List<int> _segmentAt = [];
    private readonly List<int> _cornerIndexAt = [];

    public IReadOnlyList<Segment> Segments { get; }
    public float Length => (_center.Count - 1) * Ds;
    /// <summary>Index into <see cref="Segments"/> for each corner (arc segments, in order).</summary>
    public IReadOnlyList<int> CornerSegments { get; }

    public SyntheticTrack(IReadOnlyList<Segment> segments)
    {
        Segments = segments;
        CornerSegments = segments.Select((s, i) => (s, i)).Where(x => x.s.IsArc).Select(x => x.i).ToList();
        Build();
    }

    /// <summary>Rectangle-ish loop with a hairpin, a chicane and a flat-out-ish kink. ~3.3 km.</summary>
    public static SyntheticTrack Default() => new(
    [
        new(700),
        new(0, 50, 90),          // T1 heavy braking
        new(300),
        new(0, 25, 45),          // T2 chicane left
        new(0, 25, -45),         // T3 chicane right
        new(250),
        new(0, 120, 90),         // T4 fast
        new(500),
        new(0, 200, 25, Lift: true), // T5 kink (lift only)
        new(0, 200, -25, Lift: true),
        new(300),
        new(0, 30, 180),         // hairpin
        new(500),
    ]);

    private void Build()
    {
        var pos = Vector3.Zero;
        var heading = 0f; // radians, 0 = +X, CCW positive in X/Z plane
        _center.Add(pos);
        _segmentAt.Add(0);
        for (var si = 0; si < Segments.Count; si++)
        {
            var seg = Segments[si];
            var n = (int)MathF.Round(seg.ArcLength / Ds);
            var dTheta = seg.IsArc ? MathF.Sign(seg.AngleDeg) * Ds / seg.Radius : 0f;
            for (var i = 0; i < n; i++)
            {
                heading += dTheta;
                pos += new Vector3(MathF.Cos(heading), 0, MathF.Sin(heading)) * Ds;
                _center.Add(pos);
                _segmentAt.Add(si);
            }
        }

        // Close the loop: spread the remaining heading/position error linearly so start == finish.
        var closure = _center[^1] - _center[0];
        var remainingTurn = 2 * MathF.PI - heading;
        var count = _center.Count - 1;
        for (var i = 0; i <= count; i++)
            _center[i] -= closure * (i / (float)count);
        // Close to a full turn by construction; remainingTurn only matters for validation.
        if (MathF.Abs(remainingTurn) > 1.2f * MathF.PI)
            throw new InvalidOperationException("Segments don't form a loop.");

        var corner = -1;
        var prevArc = false;
        foreach (var si in _segmentAt)
        {
            var arc = Segments[si].IsArc;
            if (arc && !prevArc) corner++;
            _cornerIndexAt.Add(arc ? corner : -1);
            prevArc = arc;
        }
    }

    public int CornerCount => _cornerIndexAt.Max() + 1;

    public Vector3 PositionAt(float s, float lateralOffset = 0f)
    {
        s = ((s % Length) + Length) % Length;
        var i = Math.Min((int)(s / Ds), _center.Count - 2);
        var k = s / Ds - i;
        var a = _center[i];
        var b = _center[i + 1];
        var p = Vector3.Lerp(a, b, k);
        if (lateralOffset != 0)
        {
            var dir = Vector3.Normalize(b - a);
            p += new Vector3(-dir.Z, 0, dir.X) * lateralOffset;
        }
        return p;
    }

    /// <summary>A sampled lap profile along the centerline (1 m steps).</summary>
    public sealed record Profile(float[] Speed, float[] Throttle, float[] Brake, float[] Time, float[] BrakeStarts);

    public Profile DriveLap(IReadOnlyList<CornerStyle>? styles = null, float topSpeedKmh = 290f, float entrySpeedKmh = 200f)
    {
        var n = _center.Count;
        var limit = new float[n];
        var isLift = new bool[n];
        var styleAt = new CornerStyle[n];
        for (var i = 0; i < n; i++)
        {
            var seg = Segments[_segmentAt[i]];
            var ci = _cornerIndexAt[i];
            var style = ci >= 0 && styles is not null && ci < styles.Count ? styles[ci] : new CornerStyle();
            styleAt[i] = style;
            limit[i] = topSpeedKmh / 3.6f;
            if (seg.IsArc)
                limit[i] = MathF.Min(limit[i], MathF.Sqrt(16f * seg.Radius) * style.MinSpeedFactor); // ~1.6 g
            isLift[i] = seg.Lift;
        }

        // Throttle delay: hold corner speed for a few extra meters after the arc ends.
        for (var i = 1; i < n; i++)
        {
            var ci = _cornerIndexAt[i - 1];
            if (ci >= 0 && _cornerIndexAt[i] < 0 && styleAt[i - 1].ThrottleDelay > 0)
            {
                var hold = (int)(styleAt[i - 1].ThrottleDelay / Ds);
                for (var j = i; j < Math.Min(n, i + hold); j++)
                {
                    limit[j] = MathF.Min(limit[j], limit[i - 1]);
                    styleAt[j] = styleAt[i - 1];
                }
            }
        }

        // Backward pass (braking), forward pass (acceleration).
        var v = (float[])limit.Clone();
        var braking = new bool[n];
        for (var i = n - 2; i >= 0; i--)
        {
            var next = NextCornerStyle(i, styleAt);
            var liftAhead = IsLiftAhead(i, isLift);
            var decel = liftAhead ? 8f : next.BrakeDecel;
            var vmax = MathF.Sqrt(v[i + 1] * v[i + 1] + 2 * decel * Ds);
            if (vmax < v[i])
            {
                v[i] = vmax;
                braking[i] = !liftAhead;
            }
        }
        v[0] = MathF.Min(v[0], entrySpeedKmh / 3.6f);
        var accelerating = new bool[n];
        for (var i = 1; i < n; i++)
        {
            var accel = MathF.Max(1.5f, 9f - v[i - 1] * 0.08f);
            var vmax = MathF.Sqrt(v[i - 1] * v[i - 1] + 2 * accel * Ds);
            if (vmax < v[i])
            {
                v[i] = vmax;
                braking[i] = false;
                accelerating[i] = true;
            }
        }

        var throttle = new float[n];
        var brake = new float[n];
        var time = new float[n];
        var brakeStarts = new List<float>();
        for (var i = 0; i < n; i++)
        {
            if (braking[i])
            {
                brake[i] = 1f;
                if (i > 0 && !braking[i - 1]) brakeStarts.Add(i * Ds);
            }
            else if (accelerating[i] || v[i] >= topSpeedKmh / 3.6f - 0.1f)
                throttle[i] = 1f;
            else if (i > 0 && v[i] < v[i - 1] - 0.01f)
                throttle[i] = 0f; // lifting
            else
                throttle[i] = 0.4f; // maintaining corner speed
            if (i > 0)
                time[i] = time[i - 1] + 2 * Ds / (v[i] + v[i - 1]);
        }
        return new Profile(v.Select(x => x * 3.6f).ToArray(), throttle, brake, time, brakeStarts.ToArray());
    }

    private readonly record struct Live(float Steer, int Gear, float Rpm, Vector3 Accel, TireQuad Suspension, TireQuad TireTemp);

    /// <summary>Plausible steer/gear/rpm/g/suspension/tyre values for the live gauges. Display only, not physics.</summary>
    private Live Dynamics(float s, float speedKmh, float longAccel, float t)
    {
        var seg = Segments[_segmentAt[Math.Clamp((int)(s / Ds), 0, _segmentAt.Count - 1)]];
        var v = speedKmh / 3.6f;
        // Positive AngleDeg turns the heading counter-clockwise in X/Z; call that a right-hander (Forza: steer > 0 ⇔ accel X > 0).
        var turn = seg.IsArc ? MathF.Sign(seg.AngleDeg) : 0f;
        var lat = seg.IsArc ? turn * v * v / seg.Radius : 0f;
        var steer = seg.IsArc ? Math.Clamp(turn * 18f / seg.Radius + 0.03f * MathF.Sin(t * 9f), -1f, 1f) : 0.02f * MathF.Sin(t * 1.7f);
        // Six gears over ~45 km/h bands; rpm climbs from ~5600 to ~9600 in each.
        // Upshift a touch late so the shift lights get to flash.
        var gear = Math.Clamp(1 + (int)((speedKmh - 22f) / 45f), 1, 6);
        var band = Math.Clamp((speedKmh - 20f - (gear - 1) * 45f) / 45f, 0f, 1.08f);
        var rpm = gear == 1 && speedKmh < 20 ? 3000 + speedKmh * 130 : 5600 + band * 3700;
        var g = 9.81f;
        var latG = lat / g;
        var lonG = longAccel / g;
        float Susp(float side, float axle) => Math.Clamp(0.45f + side * latG * 0.16f - axle * lonG * 0.14f + 0.03f * MathF.Sin(t * 23f + side + axle), 0f, 1f);
        var load = MathF.Abs(latG);
        float Temp(float baseC, float side) => baseC + 6f * MathF.Sin(t * 0.05f) + 9f * load * (1 + 0.4f * side * MathF.Sign(latG));
        return new Live(steer, gear, MathF.Min(rpm, 9600f), new Vector3(lat, 0, longAccel),
            new TireQuad(Susp(1, 1), Susp(-1, 1), Susp(1, -1), Susp(-1, -1)),
            new TireQuad(Temp(84, 1), Temp(84, -1), Temp(79, 1), Temp(79, -1)));
    }

    private bool IsLiftAhead(int i, bool[] isLift)
    {
        // Within 150 m ahead, is the next corner a lift corner?
        for (var j = i + 1; j < Math.Min(isLift.Length, i + 150); j++)
            if (_cornerIndexAt[j] >= 0)
                return isLift[j];
        return false;
    }

    private CornerStyle NextCornerStyle(int i, CornerStyle[] styleAt)
    {
        for (var j = i + 1; j < Math.Min(styleAt.Length, i + 400); j++)
            if (_cornerIndexAt[j] >= 0)
                return styleAt[j];
        return new CornerStyle();
    }

    /// <summary>
    /// Generate ~60 Hz frames for consecutive laps. The game lap distance follows the driven (offset) line,
    /// so it differs slightly from the centerline — like real driving lines do.
    /// </summary>
    public IEnumerable<TelemetryFrame> GenerateFrames(IReadOnlyList<Profile> laps, CarIdentity car, int trackId,
        float lateralOffset = 0f, float fuelPerLap = 0.04f, float wearPerLap = 0.03f, int firstLapNumber = 1,
        SimExtras? extras = null)
    {
        long ts = 100000;
        var raceClock = extras?.RaceTimeStart ?? 0f;
        float fuel = 1f, wear = 0f;
        float? lastLap = null, bestLap = null;
        for (var li = 0; li < laps.Count; li++)
        {
            var p = laps[li];
            var lapTime = p.Time[^1];
            var dt = 1f / 60f;
            for (var t = 0f; t < lapTime; t += dt)
            {
                var i = Array.BinarySearch(p.Time, t);
                if (i < 0) i = ~i - 1;
                i = Math.Clamp(i, 0, p.Time.Length - 2);
                var k = (t - p.Time[i]) / (p.Time[i + 1] - p.Time[i]);
                var s = (i + k) * Ds;
                var frac = s / Length;
                var speed = p.Speed[i] + (p.Speed[i + 1] - p.Speed[i]) * k;
                var live = Dynamics(s, speed, (p.Speed[i + 1] - p.Speed[i]) / 3.6f / (p.Time[i + 1] - p.Time[i]), t);
                var slip = MathF.Min(2f, MathF.Abs(live.Accel.X) / 9.81f * 0.6f);
                float? puddle = extras?.Puddle?.Invoke(li, frac);
                yield return new TelemetryFrame
                {
                    Game = "sim",
                    TimestampMs = ts,
                    LapDistance = s * (1 + lateralOffset * 0.0005f),
                    Position = PositionAt(s, lateralOffset),
                    SpeedKmh = speed,
                    Throttle = p.Throttle[i],
                    Brake = p.Brake[i],
                    Steer = live.Steer,
                    Gear = live.Gear,
                    Rpm = live.Rpm,
                    EngineMaxRpm = 10000,
                    LocalAcceleration = live.Accel,
                    Suspension = live.Suspension,
                    TireTempC = live.TireTemp,
                    TireWear = new TireQuad(wear + wearPerLap * frac, wear + wearPerLap * frac, wear, wear),
                    Fuel = fuel - fuelPerLap * frac,
                    LapNumber = firstLapNumber + li,
                    RacePosition = extras?.Position is { } position ? position(li, frac) : 1,
                    RaceTime = raceClock + t,
                    TireCombinedSlip = new TireQuad(slip, slip, slip * 1.1f, slip * 1.1f),
                    RumbleStrip = default(TireQuad),
                    PuddleDepth = puddle is { } depth ? new TireQuad(depth, depth, depth, depth) : null,
                    CurrentLapTime = t,
                    LastLapTime = lastLap,
                    BestLapTime = bestLap,
                    Car = car,
                    TrackId = trackId,
                };
                ts += 16;
            }
            fuel -= fuelPerLap;
            wear += wearPerLap;
            raceClock += lapTime;
            lastLap = lapTime;
            bestLap = bestLap is null ? lapTime : MathF.Min(bestLap.Value, lapTime);
        }
    }
}

/// <summary>Optional race-like extras for <see cref="SyntheticTrack.GenerateFrames"/>.</summary>
/// <param name="Position">(lap index, lap fraction) → race position.</param>
/// <param name="Puddle">(lap index, lap fraction) → standing-water depth on all four wheels.</param>
/// <param name="RaceTimeStart">Race clock at the first frame, seconds.</param>
public sealed record SimExtras(Func<int, float, int?>? Position = null,
                               Func<int, float, float>? Puddle = null,
                               float RaceTimeStart = 0f);

/// <summary>A believable practice stint: a driver who varies a corner or two each lap.</summary>
public static class SimulatedStint
{
    public static IEnumerable<TelemetryFrame> Frames(int laps, int seed = 1, int trackId = 9001)
    {
        var track = SyntheticTrack.Default();
        var rng = new Random(seed);
        var profiles = new List<SyntheticTrack.Profile>();
        for (var i = 0; i < laps; i++)
        {
            var styles = Enumerable.Range(0, track.CornerCount).Select(_ => new SyntheticTrack.CornerStyle(
                BrakeDecel: 14f - (float)rng.NextDouble() * 1.5f,
                MinSpeedFactor: 1f - (float)rng.NextDouble() * 0.02f)).ToArray();
            // One clear mistake per lap.
            var c = rng.Next(track.CornerCount);
            styles[c] = rng.Next(3) switch
            {
                0 => styles[c] with { BrakeDecel = 9f },
                1 => styles[c] with { MinSpeedFactor = 0.9f },
                _ => styles[c] with { ThrottleDelay = 35f },
            };
            profiles.Add(track.DriveLap(styles));
        }
        return track.GenerateFrames(profiles, new CarIdentity(2024, 4, 800), trackId);
    }
}
