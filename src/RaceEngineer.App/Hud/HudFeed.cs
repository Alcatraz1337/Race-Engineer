using System.Diagnostics;
using RaceEngineer.Core;

namespace RaceEngineer.App.Hud;

/// <summary>What the live gauges need from one frame. Lateral/longitudinal are car-local, in g.</summary>
public readonly record struct HudSample(
    long TimestampMs, float SpeedKmh, float Rpm, float? MaxRpm, int Gear,
    float Throttle, float Brake, float Steer,
    float? LateralG, float? LongitudinalG,
    TireQuad TireTempC, TireQuad? Suspension)
{
    private const float G = 9.80665f;

    public static HudSample From(TelemetryFrame f) => new(
        f.TimestampMs, f.SpeedKmh, f.Rpm, f.EngineMaxRpm, f.Gear,
        f.Throttle, f.Brake, f.Steer,
        f.LocalAcceleration?.X / G, f.LocalAcceleration?.Z / G,
        f.TireTempC, f.Suspension);
}

/// <summary>
/// Hands frames from the receive thread to the UI thread. The receiver pushes (~60 Hz); the HUD drains
/// once per rendered frame, so the UI never queues dispatcher work per packet.
/// </summary>
public sealed class HudFeed
{
    private readonly Lock _gate = new();
    private List<HudSample> _pending = new(16);
    private List<HudSample> _spare = new(16);
    private long _lastPushTicks;

    public void Push(TelemetryFrame f)
    {
        var s = HudSample.From(f);
        lock (_gate)
        {
            // A stalled UI (window hidden) must not grow this forever; the HUD only needs recent history.
            if (_pending.Count > 1024) _pending.RemoveRange(0, 512);
            _pending.Add(s);
            _lastPushTicks = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>Returns the samples received since the last call. The list is reused; don't keep it.</summary>
    public List<HudSample> Drain()
    {
        lock (_gate)
        {
            (_pending, _spare) = (_spare, _pending);
            _pending.Clear();
            return _spare;
        }
    }

    public TimeSpan SinceLastSample
    {
        get
        {
            long t;
            lock (_gate) t = _lastPushTicks;
            return t == 0 ? TimeSpan.MaxValue : Stopwatch.GetElapsedTime(t);
        }
    }
}
