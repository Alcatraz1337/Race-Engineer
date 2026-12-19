using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Laps;
using RaceEngineer.Core.Speech;
using RaceEngineer.Core.Storage;
using RaceEngineer.Core.Strategy;

namespace RaceEngineer.Core;

public sealed record CornerLine(string Name, float TimeDelta, string Note);

/// <summary>Everything the overlay shows. Immutable snapshot.</summary>
public sealed record OverlayState
{
    public string Status { get; init; } = "Waiting for telemetry…";
    public bool Receiving { get; init; }
    public string? Combo { get; init; }
    public int? LapNumber { get; init; }
    public float? LastLapTime { get; init; }
    public float? DeltaPrevious { get; init; }
    public float? DeltaBest { get; init; }
    public float? PersonalBest { get; init; }
    public bool LastLapWasPersonalBest { get; init; }
    public IReadOnlyList<CornerLine> TopCorners { get; init; } = [];
    public string? Advice { get; init; }
    public string? AdviceSource { get; init; }
    public float? FuelLaps { get; init; }
    /// <summary>Corner the car is in or about to enter (switches ahead of the braking point); null without a corner map.</summary>
    public int? CurrentCorner { get; init; }
    /// <summary>Corners in this combo's map, numbered 1..CornerCount; 0 without a map.</summary>
    public int CornerCount { get; init; }
    /// <summary>Seconds lost (+) or gained (−) per corner number on the last analysed lap.</summary>
    public IReadOnlyDictionary<int, float> CornerDeltas { get; init; } = new Dictionary<int, float>();
}

/// <summary>
/// The whole engineer: frames → laps → analysis → coach → scheduler/TTS, plus strategy and overlay state.
/// Front-ends (tray app, CLI) just provide a data source, a speaker and listen to <see cref="StateChanged"/>.
/// </summary>
public sealed class EngineerSession
{
    private readonly IDataSource _source;
    private readonly LapCoordinator _coordinator;
    private readonly LapRecorder _laps;
    private readonly ICoach _coach;
    private readonly StrategyMonitor _strategy;
    private readonly Lock _stateLock = new();
    private OverlayState _state = new();
    private TrackLocator? _locator;
    private ComboKey? _locatorCombo;
    private volatile bool _locatorDirty;
    private ComboKey? _currentCombo;
    private int? _lastCorner;
    private readonly AnalysisSettings _analysis;
    private long _lastUiUpdateMs;
    private DateTime _lastFrameAt = DateTime.MinValue;

    public AnnouncementScheduler Scheduler { get; }

    public event Action<OverlayState>? StateChanged;
    /// <summary>Every frame (~60 Hz), on the receive thread. For live gauges; keep handlers cheap.</summary>
    public event Action<TelemetryFrame>? FrameReceived;
    public event Action<LapReport>? LapAnalyzed;
    public event Action<CompletedLap>? LapCompleted;
    public event Action<CoachAdvice, LapReport>? AdviceReady;

    public EngineerSession(IDataSource source, IReferenceStore store, ICoach coach, ISpeaker speaker, EngineerConfig config,
        Func<DateTime>? clock = null)
    {
        _source = source;
        _analysis = config.Analysis;
        _coordinator = new LapCoordinator(store, config.Analysis);
        _laps = new LapRecorder(_coordinator.TrackLength);
        _coach = coach;
        _strategy = new StrategyMonitor(config.Strategy);
        Scheduler = new AnnouncementScheduler(speaker, config.Scheduler, clock) { Enabled = config.Speech.Enabled };
        Scheduler.Log += Log.Warn;
        Scheduler.Spoken += u => Log.Info($"Speaking [{u.Kind}]: {u.Text}");
        _coordinator.ReferenceChanged += _ => _locatorDirty = true;
    }

    public OverlayState State { get { lock (_stateLock) return _state; } }

    /// <summary>Wait for coaching tasks in flight (used by offline replay).</summary>
    public List<Task> PendingCoaching { get; } = [];

    public bool DeleteCurrentPersonalBest()
    {
        if (_currentCombo is not { } combo) return false;
        var ok = _coordinator.DeletePersonalBest(combo);
        if (ok)
        {
            Log.Info($"Deleted personal best for {combo}");
            Update(s => s with { PersonalBest = null, Status = "Personal best deleted" });
        }
        return ok;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        using var tickCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ticker = TickLoop(tickCts.Token);
        try
        {
            await foreach (var f in _source.ReadFramesAsync(ct))
                OnFrame(f);
        }
        finally
        {
            tickCts.Cancel();
            try { await ticker; } catch (OperationCanceledException) { }
        }
    }

    private async Task TickLoop(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (await timer.WaitForNextTickAsync(ct))
        {
            Scheduler.Tick();
            if (State.Receiving && (DateTime.UtcNow - _lastFrameAt).TotalSeconds > 2)
                Update(s => s with { Receiving = false, Status = "No telemetry (menu/paused, or Data Out is off)" });
        }
    }

    public void OnFrame(TelemetryFrame f)
    {
        _lastFrameAt = DateTime.UtcNow;
        FrameReceived?.Invoke(f);
        if (_currentCombo != f.Combo)
        {
            _currentCombo = f.Combo;
            Log.Info($"Combo {f.Combo}");
            var pb = _coordinator.LiveReference(f.Combo);
            Update(s => s with
            {
                Combo = f.Combo.ToString(), PersonalBest = pb?.LapTime,
                CurrentCorner = null, CornerDeltas = new Dictionary<int, float>(),
            });
        }

        _strategy.OnFrame(f);
        if (_laps.Add(f) is { } lap)
            OnLap(lap);

        if (_locatorDirty || _locatorCombo != f.Combo)
        {
            _locatorDirty = false;
            _locatorCombo = f.Combo;
            var reference = _coordinator.LiveReference(f.Combo);
            var map = _coordinator.CornerMap(f.Combo);
            _locator = reference is null ? null : new TrackLocator(reference, map, _analysis);
            var count = map?.Corners.Count ?? 0;
            Update(s => s with { CornerCount = count });
        }
        var where = _locator?.Locate(f.Position, f.LapNumber);
        Scheduler.OnFrame(f, where?.ToNextEntry);

        var corner = where?.Corner;
        if (corner != _lastCorner)
        {
            // Pushed immediately (not on the 250 ms tick) so the turn indicator flips right at the boundary.
            _lastCorner = corner;
            Update(s => s with { CurrentCorner = corner });
        }

        if (f.TimestampMs - _lastUiUpdateMs >= 250 || f.TimestampMs < _lastUiUpdateMs)
        {
            _lastUiUpdateMs = f.TimestampMs;
            Update(s => s with
            {
                Receiving = true,
                Status = s.Receiving ? s.Status : "Receiving",
                LapNumber = f.LapNumber,
                FuelLaps = _strategy.FuelLapsRemaining,
            });
        }
    }

    private void OnLap(CompletedLap lap)
    {
        LapCompleted?.Invoke(lap);
        Log.Info($"Lap {lap.Trace.LapNumber} {lap.Trace.LapTime:F3}s {lap.Kind} len {lap.Trace.Length:F0}m problems [{string.Join(",", lap.Problems)}]");

        foreach (var w in _strategy.OnLapCompleted(lap))
            Scheduler.Enqueue(new Utterance(w, SpeechPriority.Warning, "strategy:" + w, DateTime.UtcNow, TimeSpan.FromMinutes(3)));

        LapReport? report;
        try
        {
            report = _coordinator.OnLapCompleted(lap);
        }
        catch (Exception ex)
        {
            Log.Error("Lap analysis failed", ex);
            return;
        }

        if (report is null)
        {
            Update(s => s with
            {
                LastLapTime = lap.Trace.LapTime,
                DeltaBest = null, DeltaPrevious = null, TopCorners = [],
                Status = $"Lap {lap.Trace.LapNumber} not counted ({Describe(lap)})",
            });
            return;
        }

        LapAnalyzed?.Invoke(report);
        var primary = report.Primary;
        Update(s => s with
        {
            LastLapTime = report.LapTime,
            DeltaBest = report.VsBest?.Delta,
            DeltaPrevious = report.VsPrevious?.Delta,
            PersonalBest = _coordinator.LiveReference(report.Combo)?.LapTime ?? s.PersonalBest,
            LastLapWasPersonalBest = report.IsNewPersonalBest || report.IsFirstReference,
            TopCorners = primary is null ? [] : CoachInput.TopLosses(primary).Select(ToLine).ToList(),
            CornerDeltas = primary is null ? s.CornerDeltas : primary.Corners.ToDictionary(c => c.Number, c => c.TimeDelta),
            Status = "Receiving",
        });

        var task = Task.Run(async () =>
        {
            try
            {
                var advice = await _coach.AdviseAsync(report, CancellationToken.None);
                if (advice is null) return;
                Log.Info($"Advice ({advice.Source}): {advice.Text}");
                Scheduler.Enqueue(new Utterance(advice.Text, SpeechPriority.Coach, "coach", DateTime.UtcNow, TimeSpan.FromSeconds(90)));
                Update(s => s with { Advice = advice.Text, AdviceSource = advice.Source });
                AdviceReady?.Invoke(advice, report);
            }
            catch (Exception ex)
            {
                Log.Error("Coach failed", ex);
            }
        });
        lock (PendingCoaching) PendingCoaching.Add(task);
    }

    private static string Describe(CompletedLap lap)
    {
        if (lap.Kind == LapKind.Partial) return "incomplete";
        return string.Join(", ", lap.Problems.Select(p => p switch
        {
            "rewind" => "rewind used",
            "gap" => "paused mid-lap",
            "teleport" => "position reset",
            "distance" => "wrong distance",
            "no-time" => "no lap time",
            _ => p,
        }));
    }

    public static CornerLine ToLine(CornerComparison c)
    {
        var notes = new List<string>();
        if (c.BrakePointDelta is { } b && MathF.Abs(b) >= 5) notes.Add(b < 0 ? $"early brake {-b:F0}m" : $"late brake {b:F0}m");
        if (MathF.Abs(c.MinSpeedDelta) >= 2) notes.Add($"apex {c.MinSpeedDelta:+0;-0}");
        if (c.ThrottlePointDelta is { } t && MathF.Abs(t) >= 8) notes.Add(t > 0 ? $"late throttle {t:F0}m" : $"early throttle {-t:F0}m");
        return new CornerLine(c.Name, c.TimeDelta, string.Join(" ", notes));
    }

    private void Update(Func<OverlayState, OverlayState> change)
    {
        OverlayState s;
        lock (_stateLock)
        {
            _state = change(_state);
            s = _state;
        }
        StateChanged?.Invoke(s);
    }
}
