using System.Text.Json.Nodes;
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
    /// <summary>Strategist read-out (position, fuel, tyres, pace, box lap); null when strategy is off or nothing is known.</summary>
    public StrategySnapshot? Strategy { get; init; }
    /// <summary>Latest session debrief; cleared when the next lap completes.</summary>
    public string? Debrief { get; init; }
    public string? DebriefSource { get; init; }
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
    private volatile CoachSettings _coachSettings;
    private readonly RaceStrategist _strategist;
    private readonly StrategySettings _strategySettings;
    private readonly IDebriefer _debriefer;
    private readonly Func<DateTime> _clock;
    private readonly Lock _strategyLock = new();
    private bool _idleDebriefFired;
    private volatile float _lastSpeedKmh;
    private const float ParkedKmh = 5f;
    private float? _lastLapSeconds;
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
    /// <summary>Every strategy call and radio check enqueued for speech.</summary>
    public event Action<Utterance>? StrategyCalled;
    public event Action<Debrief>? DebriefReady;

    public EngineerSession(IDataSource source, IReferenceStore store, ICoach coach, ISpeaker speaker, EngineerConfig config,
        Func<DateTime>? clock = null, IDebriefer? debriefer = null)
    {
        _clock = clock ?? (() => DateTime.UtcNow);
        _source = source;
        _analysis = config.Analysis;
        _coordinator = new LapCoordinator(store, config.Analysis);
        _laps = new LapRecorder(_coordinator.TrackLength);
        _coach = coach;
        _coachSettings = config.Coach;
        _strategySettings = config.Strategy;
        _strategist = new RaceStrategist(config.Strategy, (float)config.Hud.TyreHot);
        _debriefer = debriefer ?? new RuleDebriefer(config.Strategy);
        Scheduler = new AnnouncementScheduler(speaker, config.Scheduler, clock) { Enabled = config.Speech.Enabled };
        Scheduler.Log += Log.Warn;
        Scheduler.Spoken += u => Log.Info($"Speaking [{u.Kind}]: {u.Text}");
        _coordinator.ReferenceChanged += _ => _locatorDirty = true;
    }

    public OverlayState State { get { lock (_stateLock) return _state; } }

    /// <summary>Wait for coaching tasks in flight (used by offline replay).</summary>
    public List<Task> PendingCoaching { get; } = [];

    /// <summary>Automatic debriefs in flight (session end, idle); awaited by tests and the CLI.</summary>
    public List<Task> PendingDebriefs { get; } = [];

    /// <summary>Applies a new coach mode from the next lap on, without restarting the session (the race state stays).</summary>
    public void SetCoachSettings(CoachSettings settings) => _coachSettings = settings;

    /// <summary>Race length in laps, for pit-window calls; kept across combo changes. Setting it is silent; see <see cref="SetRaceLaps"/>.</summary>
    public int? RaceLaps
    {
        get { lock (_strategyLock) return _strategist.RaceLaps; }
        set { lock (_strategyLock) _strategist.RaceLaps = value; }
    }

    /// <summary>Set (or clear, with null) the race length and confirm it on the radio when strategy is on.</summary>
    public void SetRaceLaps(int? laps)
    {
        lock (_strategyLock)
        {
            _strategist.RaceLaps = laps;
            if (_strategySettings.Enabled) SetStrategyStateLocked(s => s with { Strategy = _strategist.Snapshot() });
        }
        if (!_strategySettings.Enabled) return;
        StateChanged?.Invoke(State);
        var text = laps is > 0 ? $"Race length {LapsText(laps.Value)}." : "Race length cleared.";
        EnqueueStrategy(text, "race-length", TimeSpan.FromSeconds(20));
    }

    /// <summary>
    /// The driver marks the race start: the session so far is debriefed (shown, not spoken) and race laps are counted
    /// from here. Pressed parked (under 5 km/h) the lap in progress is race lap 1; while moving, counting starts at
    /// the next line crossing.
    /// </summary>
    public void MarkRaceStart()
    {
        JsonObject? ended;
        int? laps;
        lock (_strategyLock)
        {
            ended = _strategist.MarkRaceStart(_lastSpeedKmh >= ParkedKmh);
            laps = _strategist.RaceLaps;
            if (_strategySettings.Enabled) SetStrategyStateLocked(s => s with { Strategy = _strategist.Snapshot() });
        }
        if (ended is not null)
        {
            var combo = _currentCombo;
            Track(Task.Run(() => PublishDebriefAsync(ended, combo, speak: false)));
        }
        if (!_strategySettings.Enabled) return;
        StateChanged?.Invoke(State);
        var text = laps is > 0 ? $"Race start, {LapsText(laps.Value)}." : "Race start, race length not set.";
        EnqueueStrategy(text, "race-start", TimeSpan.FromSeconds(20));
    }

    private static string LapsText(int n) => n == 1 ? "1 lap" : $"{n} laps";

    /// <summary>Where debrief text files are written; null = don't write files.</summary>
    public string? DebriefFolder { get; set; }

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
            Tick();
        }
    }

    /// <summary>One step of the 250 ms loop: speech scheduler, receiving check, and the idle debrief.</summary>
    public void Tick()
    {
        Scheduler.Tick();
        var idle = (_clock() - _lastFrameAt).TotalSeconds;
        if (State.Receiving && idle > 2)
            Update(s => s with { Receiving = false, Status = "No telemetry (menu/paused, or Data Out is off)" });
        if (!_idleDebriefFired && _lastFrameAt != DateTime.MinValue && idle >= _strategySettings.DebriefAfterSeconds)
        {
            _idleDebriefFired = true;
            Track(Task.Run(() => RequestDebriefAsync(automatic: true)));
        }
    }

    public void OnFrame(TelemetryFrame f)
    {
        _lastFrameAt = _clock();
        _idleDebriefFired = false;
        _lastSpeedKmh = f.SpeedKmh;
        FrameReceived?.Invoke(f);
        var previousCombo = _currentCombo;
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

        // The strategist needs the corner, so locate the car before feeding it.
        var where = Locate(f);
        FrameCalls frameCalls;
        lock (_strategyLock) frameCalls = _strategist.OnFrame(f, where?.Corner);
        if (frameCalls.EndedSession is { } sessionEnded)
        {
            var combo = previousCombo ?? f.Combo;
            // Shown and saved, but not spoken: the driver is already in the next session.
            Track(Task.Run(() => PublishDebriefAsync(sessionEnded, combo, speak: false)));
        }
        foreach (var w in frameCalls.Warnings) EnqueueWarning(w);
        // Each live rule has its own kind, so a second call never replaces a pending first one.
        if (frameCalls.StrategyCall is { } live) EnqueueStrategy(live, "strategy-live:" + frameCalls.StrategyKey, LapMaxAge());

        if (_laps.Add(f) is { } lap)
        {
            OnLap(lap);
            if (_locatorDirty) where = Locate(f); // the lap may have produced a new reference
        }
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
            float? fuelLaps;
            lock (_strategyLock) fuelLaps = _strategist.FuelLapsRemaining;
            Update(s => s with
            {
                Receiving = true,
                Status = s.Receiving ? s.Status : "Receiving",
                LapNumber = f.LapNumber,
                FuelLaps = fuelLaps,
            });
        }
    }

    private TrackLocation? Locate(TelemetryFrame f)
    {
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
        return _locator?.Locate(f.Position, f.LapNumber);
    }

    private void OnLap(CompletedLap lap)
    {
        LapCompleted?.Invoke(lap);
        _lastLapSeconds = lap.Trace.LapTime;
        Log.Info($"Lap {lap.Trace.LapNumber} {lap.Trace.LapTime:F3}s {lap.Kind} len {lap.Trace.Length:F0}m problems [{string.Join(",", lap.Problems)}]");

        LapReport? report;
        try
        {
            report = _coordinator.OnLapCompleted(lap);
        }
        catch (Exception ex)
        {
            Log.Error("Lap analysis failed", ex);
            StrategyLap(lap, null);
            return;
        }
        StrategyLap(lap, report);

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

        var coachSettings = _coachSettings; // one read: a live change must not split this lap's decision
        if (coachSettings.IsOff())
        {
            Update(s => s with { Advice = null, AdviceSource = null });
            return;
        }

        var task = Task.Run(async () =>
        {
            try
            {
                var advice = await _coach.AdviseAsync(report, CancellationToken.None);
                if (advice is null) return;
                Log.Info($"Advice ({advice.Source}): {advice.Text}");
                if (CoachSettings.ShouldSpeak(coachSettings, report))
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

    private void StrategyLap(CompletedLap lap, LapReport? report)
    {
        LapCalls calls;
        try
        {
            lock (_strategyLock)
            {
                calls = _strategist.OnLapCompleted(lap, report);
                var snapshot = _strategist.Snapshot();
                SetStrategyStateLocked(s => s with { Strategy = snapshot, Debrief = null, DebriefSource = null });
            }
        }
        catch (Exception ex)
        {
            Log.Error("Strategy failed", ex);
            return;
        }

        foreach (var w in calls.Warnings) EnqueueWarning(w);
        if (calls.StrategyCall is { } call)
        {
            var pit = call.StartsWith("Box") || call.Contains("good to the end");
            EnqueueStrategy(call, "strategy", pit ? TimeSpan.FromMinutes(3) : LapMaxAge());
        }
        StateChanged?.Invoke(State);
    }

    /// <summary>A call about a lap is stale once the next lap is over: last completed lap time, else 2 minutes.</summary>
    private TimeSpan LapMaxAge() => TimeSpan.FromSeconds(_lastLapSeconds is > 0 ? _lastLapSeconds.Value : 120);

    private void EnqueueWarning(string text) =>
        Scheduler.Enqueue(new Utterance(text, SpeechPriority.Warning, "strategy:" + text, _clock(), TimeSpan.FromMinutes(3)));

    private void EnqueueStrategy(string text, string kind, TimeSpan maxAge)
    {
        var u = new Utterance(text, SpeechPriority.Strategy, kind, _clock(), maxAge);
        Scheduler.Enqueue(u);
        StrategyCalled?.Invoke(u);
    }

    /// <summary>Speak a short status line (position, fuel, tyres, pace) on demand.</summary>
    public void RadioCheck()
    {
        string? text;
        lock (_strategyLock) text = _strategist.RadioCheck();
        if (text is not null) EnqueueStrategy(text, "radio-check", LapMaxAge());
    }

    /// <summary>
    /// Write a debrief of the session so far. Null when there is nothing to debrief: an automatic request with strategy
    /// turned off or too few clean laps since the last debrief; a manual one needs at least one clean lap in the session.
    /// </summary>
    public async Task<Debrief?> RequestDebriefAsync(bool automatic)
    {
        if (automatic && !_strategySettings.Enabled) return null;
        JsonObject input;
        lock (_strategyLock)
        {
            var enough = automatic
                ? _strategist.CleanLapsSinceDebrief >= _strategySettings.DebriefMinLaps
                : _strategist.CleanLapsInSession >= 1;
            if (!enough) return null;
            input = _strategist.BuildDebriefInput();
        }
        var debrief = await PublishDebriefAsync(input, _currentCombo);
        if (debrief is not null)
            lock (_strategyLock) _strategist.MarkDebriefed();
        return debrief;
    }

    private async Task<Debrief?> PublishDebriefAsync(JsonObject input, ComboKey? combo, bool speak = true)
    {
        Debrief? debrief;
        try
        {
            debrief = await _debriefer.WriteAsync(input, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Error("Debrief failed", ex);
            return null;
        }
        if (debrief is null) return null;

        Log.Info($"Debrief ({debrief.Source}): {debrief.Text}");
        Update(s => s with { Debrief = debrief.Text, DebriefSource = debrief.Source });
        if (speak)
            Scheduler.Enqueue(new Utterance(debrief.Text, SpeechPriority.Strategy, "debrief", _clock(), TimeSpan.FromMinutes(10), ParkedOnly: true));
        WriteDebrief(debrief, combo);
        DebriefReady?.Invoke(debrief);
        return debrief;
    }

    private void WriteDebrief(Debrief debrief, ComboKey? combo)
    {
        if (DebriefFolder is not { } folder) return;
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, AppPaths.DebriefFileName(combo ?? default, DateTime.Now)), debrief.Text);
        }
        catch (Exception ex)
        {
            Log.Error("Could not write debrief file", ex);
        }
    }

    private void Track(Task task)
    {
        lock (PendingDebriefs) PendingDebriefs.Add(task);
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

    /// <summary>
    /// Changes the state without raising <see cref="StateChanged"/>; called under the strategy lock so an older
    /// strategy snapshot never overwrites a newer one. Raise <c>StateChanged(State)</c> after leaving the lock.
    /// </summary>
    private void SetStrategyStateLocked(Func<OverlayState, OverlayState> change)
    {
        lock (_stateLock) _state = change(_state);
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
