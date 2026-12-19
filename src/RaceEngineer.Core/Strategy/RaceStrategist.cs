using System.Text.Json.Nodes;
using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Laps;

namespace RaceEngineer.Core.Strategy;

public sealed record StrategySnapshot(int? Position, float? FuelLaps, string? WorstTyre, float? TyreLapsToLimit,
    float? PaceSlope, int? BoxLap, int? RaceLap = null, int? RaceLaps = null);

public sealed record LapCalls(IReadOnlyList<string> Warnings, string? StrategyCall);

/// <summary>
/// What one frame produced: an ended session (its debrief input), warnings, and at most one strategy call;
/// <see cref="StrategyKey"/> names the rule behind that call (e.g. <c>wear-0</c>, <c>position</c>).
/// </summary>
public sealed record FrameCalls(JsonObject? EndedSession, IReadOnlyList<string> Warnings, string? StrategyCall,
    string? StrategyKey = null);

/// <summary>
/// Composes the stint tracker and the pace, projection, position and wet analysers, and wraps the fuel/wear
/// <see cref="StrategyMonitor"/>. Rules decide every call; at most <see cref="MaxStrategyCallsPerLap"/> strategy calls are spoken per lap, mid-lap and end-of-lap together
/// (the lap-end pit window / box call and warnings are not counted).
/// </summary>
public sealed class RaceStrategist(StrategySettings s, float tyreHotC)
{
    private static readonly string[] TyreNames = ["Front-left", "Front-right", "Rear-left", "Rear-right"];
    /// <summary>Strategy calls allowed per lap, live and lap-end combined. Warnings and the lap-end pit call are not counted.</summary>
    public const int MaxStrategyCallsPerLap = 2;
    private const int ConsistencyLaps = 4;
    private const float FadeRepeatStep = 0.1f;
    private const float SteadySlope = 0.1f;
    private const float SlideRatioOverMean = 1.25f;
    private const float KerbFramesPerLap = 10f;
    // FM8 rewinds wind the race clock back by up to ~17 s; restarts drop to ~0 or by tens of seconds.
    private const float RaceClockBigDropSeconds = 30f;
    private const float RaceClockRestartAtSeconds = 5f;

    /// <summary>A possible call for this lap; <c>Commit</c> records it as spoken.</summary>
    private sealed record Candidate(string Key, int Rank, string Text, Action Commit);

    private StrategyMonitor _monitor = new(s);
    private readonly StintTracker _stint = new();
    private readonly PositionWatch _position = new(s);
    private readonly WetWatch _wet = new(s);
    private readonly LiveWatch _live = new(s, tyreHotC);
    // Live calls waiting for budget or for a better turn: (rank, text, key).
    private readonly List<(int Rank, string Text, string Key)> _liveDue = [];
    private int _callsThisLap;
    private static readonly FrameCalls NoCalls = new(null, [], null);
    private List<Candidate> _carried = [];
    private ComboKey? _combo;
    private float? _raceTime;
    private int _cleanSinceDebrief;
    private int _stintId = 1;
    private float? _lastFadeSlope;
    private bool _consistencySaid, _tyreProjectionSaid;
    private bool? _pitGood;
    private int? _pitBoxLap;
    private int? _boxLap;
    private bool _boxThisLapSaid;
    private int? _raceLaps;
    private int? _raceLapsCompleted;
    // Race laps are counted from the game lap number: race laps done = LapNumber + 1 - anchor. _markLap is the game
    // lap in progress at the mark (the anchor, or one before it when marked moving); a lap number below it re-anchors.
    private int? _raceAnchor, _markLap;
    private bool? _pendingMarkMoving; // marked before any frame: anchored at the next frame or lap
    private int? _frameLap;
    private int _lapsCompleted;
    private const int BoxMovedEarlierLaps = 2;

    /// <summary>
    /// Race length in laps. Only the setter changes it (a combo change or race-clock reset keeps it);
    /// clearing it drops the box call state.
    /// </summary>
    public int? RaceLaps
    {
        get => _raceLaps;
        set
        {
            _raceLaps = value;
            if (value is null or <= 0)
            {
                _boxLap = _pitBoxLap = null;
                _pitGood = null;
                _boxThisLapSaid = false;
            }
        }
    }

    /// <summary>Laps completed since <see cref="MarkRaceStart"/>; null when no mark was made.</summary>
    public int? RaceLapsCompleted => _raceLapsCompleted;

    /// <summary>
    /// The driver marks the race start: ends the session (its debrief input under the same rule as a session end,
    /// else null) and starts counting race laps. On the grid the lap in progress is race lap 1; while moving it is
    /// not counted and counting starts at the next line crossing.
    /// </summary>
    public JsonObject? MarkRaceStart(bool moving)
    {
        var debrief = ResetSession();
        _raceLapsCompleted = 0;
        _raceAnchor = _markLap = null;
        _pendingMarkMoving = moving;
        if (_frameLap is { } lap) Anchor(lap);
        return debrief;
    }

    private void Anchor(int lapInProgress)
    {
        var moving = _pendingMarkMoving ?? false;
        _pendingMarkMoving = null;
        _markLap = lapInProgress;
        _raceAnchor = lapInProgress + (moving ? 1 : 0);
    }

    /// <summary>A restart: the grid lap (game lap 0) is race lap 1.</summary>
    private void ReanchorToZero(int lapsDone)
    {
        _pendingMarkMoving = null;
        _raceAnchor = _markLap = 0;
        _raceLapsCompleted = Math.Max(0, lapsDone);
    }

    public float? FuelLapsRemaining => _monitor.FuelLapsRemaining;
    /// <summary>Clean laps added since the last <see cref="MarkDebriefed"/> or session reset.</summary>
    public int CleanLapsSinceDebrief => _cleanSinceDebrief;
    /// <summary>Clean laps in the current session history, regardless of earlier debriefs.</summary>
    public int CleanLapsInSession => _stint.Laps.Count(l => l.Clean);

    /// <summary>
    /// <see cref="FrameCalls.EndedSession"/> is non-null when this frame ended a session (combo change, or the race clock
    /// restarted: dropped by more than 30 s, or to under 5 s) that has at least <see cref="StrategySettings.DebriefMinLaps"/>
    /// clean laps since the last debrief: that session's debrief input. Live calls (tyre wear, heat, fuel) come from
    /// <see cref="LiveWatch"/>; warnings are uncapped, other calls spend the per-lap budget one at a time, best rank first.
    /// </summary>
    public FrameCalls OnFrame(TelemetryFrame f, int? corner)
    {
        JsonObject? debrief = null;
        float? raceTime = f.RaceTime is > 0 ? f.RaceTime : null; // FM sends 0 outside races
        var comboChanged = _combo is { } c && c != f.Combo;
        var clockReset = _raceTime is { } prev && raceTime is { } cur
            && (prev - cur > RaceClockBigDropSeconds || (cur < RaceClockRestartAtSeconds && prev - cur > RaceClockRestartAtSeconds));
        if (comboChanged || clockReset)
        {
            debrief = ResetSession();
            _lapsCompleted = 0;
            if (comboChanged)
            {
                // A new car/track is a new race: the race-start mark goes.
                _raceLapsCompleted = _raceAnchor = _markLap = null;
                _pendingMarkMoving = null;
            }
            // A clock reset after race laps were counted is a restart; right after the press (none counted) the mark stays.
            else if (_raceLapsCompleted is > 0) ReanchorToZero(0);
            _raceTime = null;
        }
        _combo = f.Combo;
        if (raceTime is not null) _raceTime = raceTime;
        _frameLap = f.LapNumber;
        if (_raceLapsCompleted is not null)
        {
            if (_pendingMarkMoving is not null) Anchor(f.LapNumber);
            else if (_markLap is { } mark && f.LapNumber < mark) ReanchorToZero(f.LapNumber);
        }

        _monitor.OnFrame(f);
        _stint.OnFrame(f, corner);
        _position.OnFrame(f, corner);
        _wet.OnFrame(f, corner);
        if (!s.Enabled) return debrief is null ? NoCalls : new FrameCalls(debrief, [], null);

        List<string>? warnings = null;
        foreach (var call in _live.OnFrame(f, _monitor.FuelLapsRemaining, RaceLapsLeft()))
        {
            if (call.Warning) (warnings ??= []).Add(call.Text);
            else
            {
                // Not said yet: queued, with the latest wording, until it is taken or the lap ends.
                _liveDue.RemoveAll(d => d.Key == call.Key);
                _liveDue.Add((0, call.Text, call.Key));
            }
        }
        // A big position move is a rank-1 candidate; recomputed each frame so a stale or dropped one never lingers.
        _liveDue.RemoveAll(d => d.Key == "position");
        if (_position.TakeImmediate() is { } moved) _liveDue.Add((1, moved, "position"));
        var live = TakeLiveCall();
        return debrief is null && warnings is null && live is null
            ? NoCalls
            : new FrameCalls(debrief, warnings ?? [], live?.Text, live?.Key);
    }

    /// <summary>Race laps still to run (race-lap count since the mark, else laps completed); null without a race length.</summary>
    private int? RaceLapsLeft() =>
        RaceLaps is > 0 and var total ? Math.Max(0, total - (_raceLapsCompleted ?? _lapsCompleted)) : null;

    /// <summary>
    /// Takes the best-ranked waiting live call if the lap still has budget; the rest wait for the next check.
    /// Another source (mid-lap position) adds its own entries to <c>_liveDue</c> before this runs.
    /// </summary>
    private (string Text, string Key)? TakeLiveCall()
    {
        if (_callsThisLap >= MaxStrategyCallsPerLap || _liveDue.Count == 0) return null;
        var best = _liveDue.MinBy(c => c.Rank);
        _liveDue.Remove(best);
        if (best.Key == "position") _position.MarkAnnounced();
        else _live.MarkSpoken(best.Key);
        _liveDue.RemoveAll(d => _live.IsSpoken(d.Key)); // a lower threshold of the same kind is now moot
        _callsThisLap++;
        return (best.Text, best.Key);
    }

    public LapCalls OnLapCompleted(CompletedLap lap, LapReport? report)
    {
        // Every lap goes through every tracker so per-lap state never carries into the next lap.
        var stintLap = _stint.Complete(lap, report);
        var warnings = _monitor.OnLapCompleted(lap);
        var positionLine = _position.OnLapCompleted(lap, report);
        var wetLine = _wet.OnLapCompleted(lap.Trace.LapNumber);
        if (stintLap.Clean) _cleanSinceDebrief++;
        _lapsCompleted = lap.Trace.LapNumber + 1;
        if (_raceLapsCompleted is not null)
        {
            if (_pendingMarkMoving is not null) Anchor(lap.Trace.LapNumber);
            // From the lap number, not a count of emitted laps: a lap emitted twice (rewind across the line) counts once.
            _raceLapsCompleted = Math.Max(0, lap.Trace.LapNumber + 1 - _raceAnchor!.Value);
        }
        _live.OnLapCompleted();
        _liveDue.Clear(); // an unspoken live call is stale now; its threshold is re-checked with current values
        if (_stint.Stint != _stintId) NewStint();
        var budget = MaxStrategyCallsPerLap - _callsThisLap;
        _callsThisLap = 0;
        if (!s.Enabled) return new LapCalls(warnings, null);

        var fresh = new List<Candidate>();
        if (positionLine is not null) fresh.Add(new Candidate("position", 1, positionLine, _position.MarkAnnounced));
        if (wetLine is not null) fresh.Add(new Candidate("wet", 2, wetLine, () => { }));
        if (stintLap.Clean && !stintLap.PitLap) fresh.AddRange(PaceAndProjectionCandidates(lap));

        // The pit window / box call is exempt from the budget, like warnings.
        var pick = budget > 0
            ? fresh.Concat(_carried.Where(c => fresh.All(n => n.Key != c.Key))).MinBy(c => c.Rank)
            : fresh.FirstOrDefault(c => c.Key == "pit");
        // A pit line is never carried: it is recomputed from the current lap count every lap.
        _carried = fresh.Where(c => c != pick && c.Key is not ("position" or "pit")).ToList();
        pick?.Commit();
        return new LapCalls(warnings, pick?.Text);
    }

    /// <summary>A short status line for the driver on demand; null when disabled or nothing is known.</summary>
    public string? RadioCheck()
    {
        if (!s.Enabled) return null;
        var (projection, pace) = Read();
        var parts = new List<string>();
        if (_position.Position is { } p) parts.Add($"P{p}");
        if (FuelLapsRemaining is { } fuel) parts.Add($"fuel for {Laps((int)MathF.Floor(fuel))}");
        if (projection.WorstTyre is { } t && projection.TyreLapsToLimit is { } left
            && _stint.CurrentStint.LastOrDefault(l => l.WearAtEnd is not null)?.WearAtEnd is { } wear)
            parts.Add($"{TyreNames[t].ToLowerInvariant()} at {MathF.Round(Wear(wear, t) * 100)} percent, about {Laps((int)MathF.Round(left))} left in them");
        if (pace.Slope is { } slope)
            parts.Add(MathF.Abs(slope) < SteadySlope ? "pace steady"
                : slope > 0 ? $"pace down {SpeechText.Gap(slope)} a lap" : $"pace up {SpeechText.Gap(slope)} a lap");
        if (parts.Count == 0) return null;
        return char.ToUpperInvariant(parts[0][0]) + string.Join(", ", parts)[1..] + ".";
    }

    public StrategySnapshot? Snapshot()
    {
        if (!s.Enabled) return null;
        var (projection, pace) = Read();
        int? raceLap = null;
        if (RaceLaps is > 0 || _raceLapsCompleted is not null)
        {
            raceLap = (_raceLapsCompleted ?? _lapsCompleted) + 1;
            if (RaceLaps is > 0 and var total) raceLap = Math.Min(raceLap.Value, total);
        }
        return new StrategySnapshot(_position.Position, FuelLapsRemaining,
            projection.WorstTyre is { } t ? TyreNames[t] : null, projection.TyreLapsToLimit, pace.Slope, _boxLap,
            raceLap, RaceLaps is > 0 ? RaceLaps : null);
    }

    public void MarkDebriefed() => _cleanSinceDebrief = 0;

    /// <summary>Everything the debrief needs about the session so far; shape is read by the rule and AI debriefers.</summary>
    public JsonObject BuildDebriefInput()
    {
        var all = _stint.Laps;
        var clean = all.Where(l => l.Clean).ToList();
        var (_, pace) = Read();
        var best = clean.Count == 0 ? null : clean.MinBy(l => l.LapTime);

        var lost = clean.SelectMany(l => l.Report?.Primary?.Corners ?? [])
            .GroupBy(c => c.Number).Select(g => (Corner: g.Key, Loss: g.Sum(c => c.TimeDelta)))
            .Where(x => x.Loss > 0).OrderByDescending(x => x.Loss).Take(3).ToList();
        var (rear, front) = SlidingCorners(clean);

        return new JsonObject
        {
            ["laps"] = all.Count,
            ["cleanLaps"] = clean.Count,
            ["bestLap"] = best is null ? null : new JsonObject { ["lap"] = best.LapNumber + 1, ["time"] = SpeechText.LapTime(best.LapTime) },
            ["lapTimes"] = Array(clean.Select(l => SpeechText.LapTime(l.LapTime))),
            ["paceSlope"] = pace.Slope is { } slope ? MathF.Round(slope, 2) : null,
            ["fadeSinceLap"] = pace.FadeSinceLap + 1,
            ["pitStops"] = Array(_stint.PitStopLaps.Select(l => l + 1)),
            ["position"] = _position.StartPosition is { } start
                ? new JsonObject { ["start"] = start, ["end"] = _position.Position } : null,
            ["positionChanges"] = new JsonArray(_position.History.Select(c => (JsonNode)new JsonObject
            {
                ["lap"] = c.LapNumber + 1, ["from"] = c.From, ["to"] = c.To, ["corner"] = c.Corner is { } n ? $"T{n}" : null,
            }).ToArray()),
            ["mostTimeLost"] = new JsonArray(lost.Select(x => (JsonNode)new JsonObject
            {
                ["corner"] = $"T{x.Corner}", ["timeLost"] = MathF.Round(x.Loss, 1),
            }).ToArray()),
            ["rearSliding"] = Array(rear),
            ["frontSliding"] = Array(front),
            ["kerbs"] = Array(KerbCorners(clean)),
            ["wet"] = Array(_wet.WetCorners.Select(c => $"T{c}")),
            ["bigMoments"] = new JsonArray(all.SelectMany(l => l.BigMomentCorners.Select(c => (JsonNode)new JsonObject
            {
                ["lap"] = l.LapNumber + 1, ["corner"] = c is { } n ? $"T{n}" : null,
            })).ToArray()),
            ["fuelPerLap"] = _monitor.FuelPerLap is { } per ? MathF.Round(per, 2) : null,
            ["raceLaps"] = RaceLaps,
        };
    }

    private JsonObject? ResetSession()
    {
        var input = s.Enabled && _cleanSinceDebrief >= s.DebriefMinLaps ? BuildDebriefInput() : null;
        _monitor = new StrategyMonitor(s);
        _stint.Reset();
        _position.Reset();
        _wet.Reset();
        _carried = [];
        _cleanSinceDebrief = 0;
        _live.Reset();
        _liveDue.Clear();
        _callsThisLap = 0;
        NewStint();
        return input;
    }

    private void NewStint()
    {
        _stintId = _stint.Stint;
        _lastFadeSlope = null;
        _consistencySaid = _tyreProjectionSaid = false;
        _pitGood = null;
        _pitBoxLap = _boxLap = null;
        _boxThisLapSaid = false;
        _carried = [];
        _live.NewStint();
        _liveDue.Clear();
    }

    private (Projection Projection, PaceReading Pace) Read()
    {
        var stint = _stint.CurrentStint;
        return (Projections.Project(stint, _monitor.FuelPerLap, null, s), PaceTrend.Analyze(stint, s, tyreHotC));
    }

    private List<Candidate> PaceAndProjectionCandidates(CompletedLap lap)
    {
        var list = new List<Candidate>();
        var stint = _stint.CurrentStint;
        var projection = Projections.Project(stint, _monitor.FuelPerLap, lap.FuelAtEnd, s);
        var pace = PaceTrend.Analyze(stint, s, tyreHotC);

        if (RaceLaps is > 0 and var raceLaps)
        {
            var done = _raceLapsCompleted ?? lap.Trace.LapNumber + 1;
            var call = Projections.PitWindow(projection, done, raceLaps);
            _boxLap = call?.BoxLap;
            if (call is not null && PitCallChanged(call, done))
                list.Add(new Candidate("pit", 0, PitText(call, done), () =>
                {
                    _pitGood = call.GoodToEnd;
                    _pitBoxLap = call.BoxLap;
                    if (!call.GoodToEnd && call.BoxLap!.Value - done <= 0) _boxThisLapSaid = true;
                }));
        }
        else
        {
            if (projection is { WorstTyre: { } t, TyreLapsToLimit: { } laps } && laps <= s.ProjectionWarnLaps && !_tyreProjectionSaid)
            {
                var n = (int)MathF.Round(laps);
                list.Add(new Candidate("tyre", 0, $"{TyreNames[t]} reaches the limit in about {n} {(n == 1 ? "lap" : "laps")}.",
                    () => _tyreProjectionSaid = true));
            }
        }

        if (pace is { Fading: true, Slope: { } slope } && (_lastFadeSlope is not { } last || slope >= last + FadeRepeatStep))
            list.Add(new Candidate("fade", 3, FadeText(pace, slope), () => _lastFadeSlope = slope));
        else if (pace.Consistent && !pace.Fading && !_consistencySaid)
            list.Add(new Candidate("consistency", 4,
                $"{ConsistencyLaps} laps within {SpeechText.Gap(Spread(stint))}, good rhythm.", () => _consistencySaid = true));
        return list;
    }

    /// <summary>
    /// A box call is spoken the first time in a stint, or when the box lap moves at least two laps earlier than the
    /// last one spoken. A later box lap or ±1 jitter is not repeated, and "Box this lap" is said once per stint.
    /// </summary>
    private bool PitCallChanged(PitCall call, int lapsCompleted)
    {
        if (call.GoodToEnd) return _pitGood != true;
        if (call.BoxLap!.Value - lapsCompleted <= 0 && _boxThisLapSaid) return false;
        return _pitGood != false || _pitBoxLap is not { } last || call.BoxLap.Value <= last - BoxMovedEarlierLaps;
    }

    private static string PitText(PitCall call, int lapsCompleted)
    {
        if (call.GoodToEnd)
            return call.Reason switch
            {
                "fuel" => "Fuel's good to the end.",
                "tyres" => "Tyres are good to the end.",
                _ => "Fuel and tyres good to the end.",
            };
        var n = call.BoxLap!.Value - lapsCompleted;
        return $"{(n <= 0 ? "Box this lap" : n == 1 ? "Box in 1 lap" : $"Box in {n} laps")}, {call.Reason} won't make the end.";
    }

    private static string FadeText(PaceReading pace, float slope)
    {
        var axle = pace.RearAxle ? "rears" : "fronts";
        var head = $"Pace down {SpeechText.Gap(slope)} a lap since lap {pace.FadeSinceLap + 1}";
        return pace.Cause switch
        {
            FadeCause.Overheating => $"{head}, {axle} overheating.",
            FadeCause.Sliding or FadeCause.Wear => $"{head}, {axle} are going off.",
            _ => $"{head}.",
        };
    }

    /// <summary>Lap-time spread of the last few flying laps of the stint (the same laps the consistency check uses).</summary>
    private static float Spread(IReadOnlyList<StintLap> stint)
    {
        var times = stint.Where((l, i) => l.Clean && l.Kind == LapKind.Flying && !l.PitLap && !(i == 0 && l.Stint > 1))
            .TakeLast(ConsistencyLaps).Select(l => l.LapTime).ToList();
        return times.Count == 0 ? 0f : times.Max() - times.Min();
    }

    private static string Laps(int n) => n == 1 ? "1 lap" : $"{n} laps";

    private static float Wear(TireQuad w, int tyre) => tyre switch { 0 => w.FL, 1 => w.FR, 2 => w.RL, _ => w.RR };

    private static (List<string> Rear, List<string> Front) SlidingCorners(List<StintLap> clean)
    {
        List<string> Over(Func<StintLap, float?> session, Func<CornerFrameStats, float> axle)
        {
            var sessionMean = clean.Select(session).Where(v => v is not null).Select(v => v!.Value).DefaultIfEmpty(0f).Average();
            if (sessionMean <= 0) return [];
            return clean.SelectMany(l => l.Corners).GroupBy(kv => kv.Key)
                .Select(g => (Corner: g.Key, Mean: g.Average(kv => axle(kv.Value))))
                .Where(x => x.Mean >= sessionMean * SlideRatioOverMean)
                .OrderByDescending(x => x.Mean).Take(3).Select(x => $"T{x.Corner}").ToList();
        }
        return (Over(l => l.RearSlip, c => c.MeanRearSlip), Over(l => l.FrontSlip, c => c.MeanFrontSlip));
    }

    private static List<string> KerbCorners(List<StintLap> clean) =>
        clean.SelectMany(l => l.Corners).GroupBy(kv => kv.Key)
            .Select(g => (Corner: g.Key, PerLap: (float)g.Sum(kv => kv.Value.KerbFrames) / g.Count()))
            .Where(x => x.PerLap >= KerbFramesPerLap)
            .OrderByDescending(x => x.PerLap).Take(3).Select(x => $"T{x.Corner}").ToList();

    private static JsonArray Array<T>(IEnumerable<T> items) => new(items.Select(i => JsonValue.Create(i)).ToArray<JsonNode?>());
}
