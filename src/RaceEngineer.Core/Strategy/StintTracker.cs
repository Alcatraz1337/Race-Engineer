using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Strategy;

/// <summary>Mean slip and kerb use while the car was in one corner during a lap.</summary>
public sealed record CornerFrameStats(float MeanFrontSlip, float MeanRearSlip, int KerbFrames, int Frames);

public sealed record StintLap(int LapNumber, float LapTime, LapKind Kind, bool Clean, int Stint, bool PitLap,
    float? FuelAtEnd, TireQuad? WearAtEnd, TireQuad? MaxTyreTempC, TireQuad? MeanTyreTempC, float? FrontSlip, float? RearSlip,
    int? PositionAtStart, int? PositionAtEnd, LapReport? Report,
    IReadOnlyDictionary<int, CornerFrameStats> Corners, IReadOnlyList<int?> BigMomentCorners);

/// <summary>Collects per-lap stats from frames, and detects pit stops (refuel or fresh tyres) to split stints.</summary>
public sealed class StintTracker
{
    private const float BigMomentYawRate = 1.5f;
    private const float BigMomentMinKmh = 50f;
    private const long BigMomentSpacingMs = 2000;

    private sealed class CornerAcc
    {
        public double Front, Rear; public int Kerb, Frames, SlipFrames;
    }

    private readonly List<StintLap> _laps = [];
    private readonly List<int> _pitStopLaps = [];

    private double _frontSum, _rearSum;
    private int _slipFrames;
    private TireQuad? _maxTemp;
    private double _tFL, _tFR, _tRL, _tRR;
    private int _tempFrames;
    private int? _posStart, _posEnd;
    private bool _pitThisLap;
    private float _lastFuel = -1, _lastMaxWear = -1;
    private long _lastMomentMs = long.MinValue;
    private readonly List<int?> _moments = [];
    private readonly Dictionary<int, CornerAcc> _corners = [];

    public int Stint { get; private set; } = 1;
    public IReadOnlyList<StintLap> Laps => _laps;
    public IReadOnlyList<StintLap> CurrentStint => _laps.Where(l => l.Stint == Stint).ToList();
    public IReadOnlyList<int> PitStopLaps => _pitStopLaps;

    public void OnFrame(TelemetryFrame f, int? corner)
    {
        if (f.TireCombinedSlip is { } slip)
        {
            var front = (slip.FL + slip.FR) / 2;
            var rear = (slip.RL + slip.RR) / 2;
            _frontSum += front; _rearSum += rear; _slipFrames++;
            if (corner is { } c)
            {
                var acc = Corner(c);
                acc.Front += front; acc.Rear += rear; acc.SlipFrames++;
            }
        }
        if (corner is { } ck)
        {
            var acc = Corner(ck);
            acc.Frames++;
            if (f.RumbleStrip is { } r && r.Max > 0.5f) acc.Kerb++;
        }

        var t = f.TireTempC;
        _maxTemp = _maxTemp is { } m
            ? new TireQuad(MathF.Max(m.FL, t.FL), MathF.Max(m.FR, t.FR), MathF.Max(m.RL, t.RL), MathF.Max(m.RR, t.RR))
            : t;

        _tFL += t.FL; _tFR += t.FR; _tRL += t.RL; _tRR += t.RR; _tempFrames++;

        if (f.RacePosition is { } pos)
        {
            _posStart ??= pos;
            _posEnd = pos;
        }

        if (f.Fuel is { } fuel)
        {
            if (_lastFuel >= 0 && fuel > _lastFuel + 0.05f) _pitThisLap = true;
            _lastFuel = fuel;
        }
        if (f.TireWear is { } wear)
        {
            if (_lastMaxWear >= 0 && wear.Max < _lastMaxWear - 0.1f) _pitThisLap = true;
            _lastMaxWear = wear.Max;
        }

        if (f.AngularVelocity is { } av && MathF.Abs(av.Y) > BigMomentYawRate && f.SpeedKmh > BigMomentMinKmh)
        {
            if (_lastMomentMs == long.MinValue || f.TimestampMs - _lastMomentMs > BigMomentSpacingMs)
                _moments.Add(corner);
            _lastMomentMs = f.TimestampMs;
        }
    }

    public StintLap Complete(CompletedLap lap, LapReport? report)
    {
        var corners = _corners.ToDictionary(kv => kv.Key, kv =>
        {
            var a = kv.Value;
            return new CornerFrameStats(
                a.SlipFrames > 0 ? (float)(a.Front / a.SlipFrames) : 0f,
                a.SlipFrames > 0 ? (float)(a.Rear / a.SlipFrames) : 0f,
                a.Kerb, a.Frames);
        });
        // A rewind restores fuel and wear, which would look like a pit stop; so would a teleport.
        if (lap.Problems.Contains("rewind") || lap.Problems.Contains("teleport")) _pitThisLap = false;
        var stintLap = new StintLap(
            lap.Trace.LapNumber, lap.Trace.LapTime, lap.Kind,
            lap.IsClean && lap.Kind != LapKind.Partial,
            Stint, _pitThisLap, lap.FuelAtEnd, lap.TireWearAtEnd, _maxTemp, MeanTemp(),
            _slipFrames > 0 ? (float)(_frontSum / _slipFrames) : null,
            _slipFrames > 0 ? (float)(_rearSum / _slipFrames) : null,
            _posStart, _posEnd, report, corners, _moments.ToList());
        _laps.Add(stintLap);
        if (_pitThisLap)
        {
            _pitStopLaps.Add(lap.Trace.LapNumber);
            Stint++;
        }
        ResetLap();
        return stintLap;
    }

    public void Reset()
    {
        _laps.Clear();
        _pitStopLaps.Clear();
        Stint = 1;
        _lastFuel = -1;
        _lastMaxWear = -1;
        _lastMomentMs = long.MinValue;
        ResetLap();
    }

    private TireQuad? MeanTemp() => _tempFrames == 0 ? null
        : new TireQuad((float)(_tFL / _tempFrames), (float)(_tFR / _tempFrames), (float)(_tRL / _tempFrames), (float)(_tRR / _tempFrames));

    private CornerAcc Corner(int c) => _corners.TryGetValue(c, out var a) ? a : _corners[c] = new CornerAcc();

    private void ResetLap()
    {
        _frontSum = _rearSum = 0;
        _slipFrames = 0;
        _maxTemp = null;
        _tFL = _tFR = _tRL = _tRR = 0;
        _tempFrames = 0;
        _posStart = _posEnd = null;
        _pitThisLap = false;
        _moments.Clear();
        _corners.Clear();
    }
}
