using System.Numerics;
using System.Runtime.CompilerServices;
using RaceEngineer.Core;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Laps;
using RaceEngineer.Core.Simulation;
using RaceEngineer.Core.Speech;
using RaceEngineer.Core.Storage;
using RaceEngineer.Core.Strategy;
using Style = RaceEngineer.Core.Simulation.SyntheticTrack.CornerStyle;

namespace RaceEngineer.Tests;

internal sealed class RecordingSpeaker : ISpeaker
{
    public List<string> Said { get; } = [];
    public Task SpeakAsync(string text, CancellationToken ct)
    {
        lock (Said) Said.Add(text);
        return Task.CompletedTask;
    }
}

public class SchedulerTests
{
    private static TelemetryFrame Frame(long ts, float speed, float throttle = 1f, float brake = 0f) => new()
    {
        Game = "t", TimestampMs = ts, LapDistance = 0, Position = Vector3.Zero, SpeedKmh = speed, Throttle = throttle,
        Brake = brake, Steer = 0, Gear = 4, Rpm = 0, TireTempC = default, LapNumber = 1, Car = default, TrackId = 0,
    };

    private static Utterance U(string text, SpeechPriority p, string kind) =>
        new(text, p, kind, DateTime.UtcNow, TimeSpan.FromMinutes(1));

    [Fact]
    public async Task Waits_for_straight_with_room_before_braking()
    {
        var speaker = new RecordingSpeaker();
        var s = new AnnouncementScheduler(speaker);
        s.Enqueue(U("1:48.3, 4 tenths off your best. Lost it into T4.", SpeechPriority.Coach, "coach"));

        s.OnFrame(Frame(0, 150, throttle: 0.2f, brake: 0.8f), 500);   // braking
        s.OnFrame(Frame(16, 150, throttle: 1f), 100);                  // straight but too close to next corner
        await Task.Delay(50);
        Assert.Empty(speaker.Said);

        s.OnFrame(Frame(32, 151, throttle: 1f), 800);                  // plenty of room
        await Task.Delay(50);
        Assert.Single(speaker.Said);
    }

    [Fact]
    public async Task Without_corner_map_needs_sustained_straight()
    {
        var speaker = new RecordingSpeaker();
        var s = new AnnouncementScheduler(speaker);
        s.Enqueue(U("x", SpeechPriority.Coach, "coach"));
        for (var t = 0; t < 900; t += 16) s.OnFrame(Frame(t, 100 + t / 100f), null);
        await Task.Delay(30);
        Assert.Empty(speaker.Said);
        for (var t = 900; t < 1200; t += 16) s.OnFrame(Frame(t, 100 + t / 100f), null);
        await Task.Delay(30);
        Assert.Single(speaker.Said);
    }

    [Fact]
    public async Task Parked_only_waits_for_stop_even_without_map()
    {
        var speaker = new RecordingSpeaker();
        var s = new AnnouncementScheduler(speaker);
        s.Enqueue(new Utterance("debrief", SpeechPriority.Strategy, "debrief", DateTime.UtcNow, TimeSpan.FromMinutes(1), ParkedOnly: true));
        for (var t = 0; t < 2000; t += 16) s.OnFrame(Frame(t, 100 + t / 100f), null);
        await Task.Delay(30);
        Assert.Empty(speaker.Said);

        s.OnFrame(Frame(2016, 2, throttle: 0), null);
        await Task.Delay(30);
        Assert.Equal(["debrief"], speaker.Said);
    }

    [Fact]
    public async Task Parked_only_does_not_block_other_calls()
    {
        var speaker = new RecordingSpeaker();
        var s = new AnnouncementScheduler(speaker);
        s.Enqueue(new Utterance("debrief", SpeechPriority.Strategy, "debrief", DateTime.UtcNow, TimeSpan.FromMinutes(1), ParkedOnly: true));
        s.Enqueue(U("coach", SpeechPriority.Coach, "coach"));
        s.OnFrame(Frame(0, 150), 2000);
        await Task.Delay(30);
        Assert.Equal(["coach"], speaker.Said);
        Assert.Equal(1, s.PendingCount);
    }

    [Fact]
    public async Task Priority_replacement_and_staleness()
    {
        var now = DateTime.UtcNow;
        var speaker = new RecordingSpeaker();
        var s = new AnnouncementScheduler(speaker, clock: () => now);
        s.Enqueue(new Utterance("old coach", SpeechPriority.Coach, "coach", now, TimeSpan.FromSeconds(90)));
        s.Enqueue(new Utterance("new coach", SpeechPriority.Coach, "coach", now, TimeSpan.FromSeconds(90)));
        s.Enqueue(new Utterance("fuel", SpeechPriority.Warning, "fuel", now, TimeSpan.FromSeconds(90)));
        s.Enqueue(new Utterance("stale", SpeechPriority.Info, "info", now.AddMinutes(-5), TimeSpan.FromSeconds(10)));
        Assert.Equal(3, s.PendingCount);

        s.OnFrame(Frame(0, 2, throttle: 0), null); // parked: anything goes
        await Task.Delay(30);
        s.OnFrame(Frame(16, 2, throttle: 0), null);
        await Task.Delay(30);
        s.OnFrame(Frame(32, 2, throttle: 0), null);
        await Task.Delay(30);
        Assert.Equal(["fuel", "new coach"], speaker.Said);
    }
}

public class PreparingSchedulerTests
{
    private sealed class SlowSynth : IPreparingSpeaker
    {
        public readonly TaskCompletionSource Ready = new();
        public bool Prepared => Ready.Task.IsCompleted;
        public List<string> Said { get; } = [];
        public Task PrepareAsync(string text) => Ready.Task;
        public TimeSpan? PreparedDuration(string text) => Prepared ? TimeSpan.FromSeconds(20) : null;
        public Task SpeakAsync(string text, CancellationToken ct) { Said.Add(text); return Task.CompletedTask; }
    }

    private static TelemetryFrame Frame(long ts, float speed) => new()
    {
        Game = "t", TimestampMs = ts, LapDistance = 0, Position = Vector3.Zero, SpeedKmh = speed, Throttle = 1,
        Brake = 0, Steer = 0, Gear = 4, Rpm = 0, TireTempC = default, LapNumber = 1, Car = default, TrackId = 0,
    };

    [Fact]
    public async Task Waits_for_synthesis_and_uses_real_duration()
    {
        var speaker = new SlowSynth();
        var s = new AnnouncementScheduler(speaker);
        s.Enqueue(new Utterance("Short line", SpeechPriority.Coach, "coach", DateTime.UtcNow, TimeSpan.FromMinutes(1)));
        s.OnFrame(Frame(0, 180), 2000);  // room for the estimate (~0.7 s) but audio not ready
        await Task.Delay(20);
        Assert.Empty(speaker.Said);

        speaker.Ready.SetResult();
        s.OnFrame(Frame(16, 180), 600);  // 20 s of real audio at 50 m/s needs 1060 m: wait
        await Task.Delay(20);
        Assert.Empty(speaker.Said);
        s.OnFrame(Frame(32, 181), 1500);
        await Task.Delay(20);
        Assert.Single(speaker.Said);
    }
}

public class StrategyTests
{
    private static CompletedLap Lap(float fuelStart, float fuelEnd, float wear = 0.1f) => new()
    {
        Trace = new LapTrace { Combo = default, LapNumber = 1, LapTime = 100, Points = [] },
        Kind = LapKind.Flying, Problems = [], FuelAtStart = fuelStart, FuelAtEnd = fuelEnd,
        TireWearAtEnd = new TireQuad(wear, wear / 2, wear / 2, wear / 2),
    };

    [Fact]
    public void Warns_once_per_fuel_level()
    {
        var m = new StrategyMonitor();
        Assert.Empty(m.OnLapCompleted(Lap(1.0f, 0.8f)));    // 4 laps left
        Assert.Empty(m.OnLapCompleted(Lap(0.8f, 0.6f)));    // 3
        Assert.Equal(["Fuel for 1 more lap."], m.OnLapCompleted(Lap(0.6f, 0.39f)));  // 1.9
        Assert.Empty(m.OnLapCompleted(Lap(0.39f, 0.35f, wear: 0.2f))); // still 1.x after a slow lap: no repeat
        Assert.Contains("Not enough fuel to finish this lap.", m.OnLapCompleted(Lap(0.35f, 0.12f)));
        Assert.Empty(m.OnLapCompleted(Lap(0.12f, 0.12f, wear: 0.72f)));
    }

    [Fact]
    public void No_fuel_warning_when_consumption_off() =>
        Assert.Empty(new StrategyMonitor().OnLapCompleted(Lap(1f, 1f)));
}

public class StoreTests
{
    [Fact]
    public void Sqlite_round_trips_pb_and_corner_map()
    {
        var path = Path.Combine(Path.GetTempPath(), $"re-{Guid.NewGuid():N}.db");
        var combo = new ComboKey("fm8", new CarIdentity(1, 2, 3), 4);
        var lap = new LapTrace
        {
            Combo = combo, LapNumber = 3, LapTime = 101.5f,
            Points = [new TracePoint(0, 0, new Vector3(1, 2, 3), 100, 1, 0, 3), new TracePoint(2, 0.1f, new Vector3(3, 2, 3), 101, 1, 0, 3)],
        };
        try
        {
            using (var store = new SqliteReferenceStore(path))
            {
                store.SavePersonalBest(lap);
                store.SaveCornerMap(new Core.Analysis.CornerMap(combo, [new(1, Vector3.One, Vector3.UnitX, Vector3.UnitZ, true)]));
            }
            using (var store = new SqliteReferenceStore(path))
            {
                var pb = store.GetPersonalBest(combo)!;
                Assert.Equal(101.5f, pb.LapTime);
                Assert.Equal(lap.Points, pb.Points);
                Assert.Equal(2f, store.GetTrackLength(combo with { Car = new CarIdentity(9, 9, 9) }));
                Assert.Equal(Vector3.UnitX, store.GetCornerMap(combo)!.Corners[0].Apex);
                Assert.True(store.DeletePersonalBest(combo));
                Assert.Null(store.GetPersonalBest(combo));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(f);
        }
    }
}

public class SessionTests
{
    private static readonly SyntheticTrack Track = SyntheticTrack.Default();

    private sealed class ListSource(IEnumerable<TelemetryFrame> frames) : IDataSource
    {
        public string GameId => "sim";
        public async IAsyncEnumerable<TelemetryFrame> ReadFramesAsync([EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (var f in frames)
            {
                yield return f;
                if (f.TimestampMs % 1600 == 0) await Task.Yield();
            }
        }
    }

    [Fact]
    public async Task End_to_end_session_coaches_each_lap_once_and_tracks_pb()
    {
        var ideal = Track.DriveLap();
        var earlyT1 = Track.DriveLap(Enumerable.Range(0, Track.CornerCount)
            .Select(i => i == 0 ? new Style(BrakeDecel: 9f) : new Style()).ToArray());
        var laps = new[] { ideal, earlyT1, ideal, ideal };
        var frames = Track.GenerateFrames(laps, new CarIdentity(1, 1, 700), 3).ToList();

        var store = new InMemoryReferenceStore();
        var speaker = new RecordingSpeaker();
        var session = new EngineerSession(new ListSource(frames), store, new RuleCoach(), speaker, new EngineerConfig());
        var reports = new List<Core.Analysis.LapReport>();
        var advice = new List<string>();
        session.LapAnalyzed += reports.Add;
        session.AdviceReady += (a, _) => { lock (advice) advice.Add(a.Text); };

        await session.RunAsync(default);
        await Task.WhenAll(session.PendingCoaching);

        Assert.Equal(3, reports.Count); // the 4th lap never finishes
        Assert.True(reports[0].IsFirstReference);
        Assert.Contains("saved as reference", advice[0]);
        Assert.Equal(1, reports[1].VsBest!.WorstFirst.First().Number);
        Assert.Contains("T1", advice[1]);
        Assert.Contains("early", advice[1]);
        Assert.True(reports[2].TiedPersonalBest);
        Assert.NotNull(store.GetCornerMap(reports[0].Combo));
        Assert.Equal(ideal.Time[^1], store.GetPersonalBest(reports[0].Combo)!.LapTime, 3);
        Assert.Equal(reports[2].LapTime, session.State.LastLapTime);
    }

    private sealed class CountingCoach : ICoach
    {
        public int Calls;
        public Task<CoachAdvice?> AdviseAsync(Core.Analysis.LapReport report, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult<CoachAdvice?>(new CoachAdvice("Test advice.", "test"));
        }
    }

    private static async Task<(CountingCoach Coach, EngineerSession Session, int CoachUtterances)> RunCoachMode(string mode, bool smallLoss)
    {
        var ideal = Track.DriveLap();
        var sloppy = Track.DriveLap(Enumerable.Range(0, Track.CornerCount)
            .Select(i => i == 0 ? new Style(BrakeDecel: 9f) : new Style()).ToArray());
        // Lap 1 becomes the reference; lap 2 repeats it (small loss) or is clearly slower (big loss).
        var frames = Track.GenerateFrames([ideal, smallLoss ? ideal : sloppy, ideal], new CarIdentity(1, 1, 700), 3).ToList();
        var coach = new CountingCoach();
        var config = new EngineerConfig { Coach = new CoachSettings { Mode = mode, BigLossSeconds = 0.25f } };
        var session = new EngineerSession(new ListSource(frames), new InMemoryReferenceStore(), coach, new RecordingSpeaker(), config);
        var coachUtterances = 0;
        session.Scheduler.Spoken += u => { if (u.Kind == "coach") Interlocked.Increment(ref coachUtterances); };
        await session.RunAsync(default);
        await Task.WhenAll(session.PendingCoaching);
        return (coach, session, coachUtterances + session.Scheduler.PendingCount);
    }

    [Fact]
    public async Task Coach_off_requests_no_advice()
    {
        var (coach, session, spoken) = await RunCoachMode("off", smallLoss: false);
        Assert.Equal(0, coach.Calls);
        Assert.Equal(0, spoken);
        Assert.Null(session.State.Advice);
    }

    [Fact]
    public async Task Coach_mode_change_applies_without_restart()
    {
        var ideal = Track.DriveLap();
        var frames = Track.GenerateFrames([ideal, ideal, ideal], new CarIdentity(1, 1, 700), 3).ToList();
        var coach = new CountingCoach();
        var session = new EngineerSession(new ListSource(frames), new InMemoryReferenceStore(), coach, new RecordingSpeaker(),
            new EngineerConfig { Coach = new CoachSettings { Mode = "on" } });
        session.SetCoachSettings(new CoachSettings { Mode = "off" });
        await session.RunAsync(default);
        await Task.WhenAll(session.PendingCoaching);
        Assert.Equal(0, coach.Calls);
        Assert.Null(session.State.Advice);
    }

    [Fact]
    public async Task Coach_big_speaks_only_big_losses()
    {
        var (coach, session, spoken) = await RunCoachMode("big", smallLoss: true);
        Assert.True(coach.Calls >= 2);
        // Only the first reference lap is spoken; the repeat lap's advice is shown but not spoken.
        Assert.Equal(1, spoken);
        Assert.Equal("Test advice.", session.State.Advice);

        var (_, _, bigSpoken) = await RunCoachMode("big", smallLoss: false);
        Assert.Equal(2, bigSpoken);
    }

    // ---- strategist integration ----

    private sealed class Clock { public DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc); }

    private static (EngineerSession Session, Clock Clock, List<Utterance> Calls, List<Debrief> Debriefs) NewSession(EngineerConfig? config = null)
    {
        var clock = new Clock();
        var session = new EngineerSession(new ListSource([]), new InMemoryReferenceStore(), new RuleCoach(), new RecordingSpeaker(),
            config ?? new EngineerConfig(), () => clock.Now);
        var calls = new List<Utterance>();
        var debriefs = new List<Debrief>();
        session.StrategyCalled += u => { lock (calls) calls.Add(u); };
        session.DebriefReady += d => { lock (debriefs) debriefs.Add(d); };
        return (session, clock, calls, debriefs);
    }

    private static List<TelemetryFrame> Laps(int count, Func<int, Style[]?>? styles = null, float fuelPerLap = 0.04f,
        SimExtras? extras = null, int trackId = 5)
    {
        var profiles = Enumerable.Range(0, count).Select(i => Track.DriveLap(styles?.Invoke(i))).ToList();
        return Track.GenerateFrames(profiles, new CarIdentity(1, 1, 700), trackId, fuelPerLap: fuelPerLap, extras: extras).ToList();
    }

    private static void Feed(EngineerSession session, IEnumerable<TelemetryFrame> frames)
    {
        foreach (var f in frames) session.OnFrame(f);
    }

    private static Task AllDebriefs(EngineerSession session)
    {
        Task[] tasks;
        lock (session.PendingDebriefs) tasks = [.. session.PendingDebriefs];
        return Task.WhenAll(tasks);
    }

    [Fact]
    public void Fading_stint_produces_pace_call()
    {
        var (session, _, calls, _) = NewSession();
        // Corner speed drops ~1.5% a lap: the lap time creeps up well beyond 0.25 s a lap.
        var frames = Laps(9, i => Enumerable.Range(0, Track.CornerCount).Select(_ => new Style(MinSpeedFactor: 1f - 0.015f * i)).ToArray());
        Feed(session, frames);
        Assert.Contains(calls, c => c.Text.StartsWith("Pace down"));
        Assert.All(calls, c => Assert.Equal(SpeechPriority.Strategy, c.Priority));
    }

    [Fact]
    public void Live_wear_call_is_spoken_mid_lap()
    {
        var (session, _, calls, _) = NewSession();
        // Front wear climbs 0.12 a lap: it passes 0.5 early in the 5th lap, which never completes.
        var profiles = Enumerable.Range(0, 5).Select(_ => Track.DriveLap()).ToList();
        Feed(session, Track.GenerateFrames(profiles, new CarIdentity(1, 1, 700), 5, wearPerLap: 0.12f));
        var live = Assert.Single(calls, c => c.Kind.StartsWith("strategy-live:"));
        Assert.Matches(@"^Fronts at \d+ percent\.$", live.Text);
    }

    [Fact]
    public void Race_length_fuel_short_produces_box_call()
    {
        var (session, _, calls, _) = NewSession();
        session.RaceLaps = 12;
        Feed(session, Laps(6, fuelPerLap: 0.12f));
        Assert.Contains(calls, c => c.Text.Contains("Box") && c.Text.Contains("fuel"));
    }

    [Fact]
    public void Position_loss_produces_call()
    {
        var (session, _, calls, _) = NewSession();
        var extras = new SimExtras(Position: (lap, frac) => lap < 3 || (lap == 3 && frac < 0.5f) ? 3 : 4);
        Feed(session, Laps(6, extras: extras));
        Assert.Contains(calls, c => c.Text.Contains("P4") || c.Text.Contains("P3"));
    }

    [Fact]
    public async Task Two_minutes_idle_fires_rule_debrief_once()
    {
        var (session, clock, _, debriefs) = NewSession();
        Feed(session, Laps(5));
        clock.Now = clock.Now.AddSeconds(121);
        session.Tick();
        session.Tick();
        await AllDebriefs(session);
        Assert.Single(debriefs);
        Assert.Equal("rules", debriefs[0].Source);
        Assert.Equal(debriefs[0].Text, session.State.Debrief);
    }

    [Fact]
    public async Task Short_pause_does_not_debrief()
    {
        var (session, clock, _, debriefs) = NewSession();
        var frames = Laps(6);
        Feed(session, frames.Where(f => f.LapNumber <= 5));   // 4 laps completed, lap 5 under way
        clock.Now = clock.Now.AddSeconds(90);
        session.Tick();
        await AllDebriefs(session);
        Assert.Empty(debriefs);

        Feed(session, frames.Where(f => f.LapNumber > 5));    // lap 5 completes: history continues
        await AllDebriefs(session);
        Assert.Empty(debriefs);
        var debrief = await session.RequestDebriefAsync(false);
        Assert.StartsWith("5 laps", debrief!.Text);
    }

    [Fact]
    public async Task Race_clock_reset_debriefs_previous_session()
    {
        var (session, _, _, debriefs) = NewSession();
        Feed(session, Laps(5, extras: new SimExtras(RaceTimeStart: 0f)));
        Feed(session, Laps(2, extras: new SimExtras(RaceTimeStart: 0f)).Take(120));
        await AllDebriefs(session);
        Assert.Single(debriefs);
        Assert.StartsWith("4 laps", debriefs[0].Text);
    }

    [Fact]
    public async Task Race_clock_reset_debrief_is_shown_not_spoken()
    {
        var (session, clock, _, debriefs) = NewSession();
        var spoken = new List<Utterance>();
        session.Scheduler.Spoken += u => { lock (spoken) spoken.Add(u); };
        Feed(session, Laps(5, extras: new SimExtras(RaceTimeStart: 0f)));
        Feed(session, Laps(2, extras: new SimExtras(RaceTimeStart: 0f)).Take(120));
        await AllDebriefs(session);
        Assert.Single(debriefs);
        Assert.Equal(debriefs[0].Text, session.State.Debrief);
        clock.Now = clock.Now.AddSeconds(5);
        for (var i = 0; i < 20; i++) session.Tick();
        lock (spoken) Assert.DoesNotContain(spoken, u => u.Kind == "debrief");

        // An idle (Tick) debrief is still spoken once parked.
        var (idle, idleClock, _, _) = NewSession();
        var idleSpoken = new List<Utterance>();
        idle.Scheduler.Spoken += u => { lock (idleSpoken) idleSpoken.Add(u); };
        Feed(idle, Laps(5));
        idleClock.Now = idleClock.Now.AddSeconds(121);
        idle.Tick();
        await AllDebriefs(idle);
        for (var i = 0; i < 20; i++) idle.Tick();
        lock (idleSpoken) Assert.Contains(idleSpoken, u => u.Kind == "debrief");
    }

    [Fact]
    public void Strategy_calls_expire_after_a_lap_but_pit_calls_keep_three_minutes()
    {
        var (session, _, calls, _) = NewSession();
        var lapTimes = new List<float>();
        session.LapCompleted += l => lapTimes.Add(l.Trace.LapTime);
        var frames = Laps(9, i => Enumerable.Range(0, Track.CornerCount).Select(_ => new Style(MinSpeedFactor: 1f - 0.015f * i)).ToArray());
        Feed(session, frames);
        var pace = calls.First(c => c.Text.StartsWith("Pace down"));
        Assert.Contains(lapTimes, t => TimeSpan.FromSeconds(t) == pace.MaxAge);
        Assert.True(pace.MaxAge < TimeSpan.FromMinutes(3));

        var (box, _, boxCalls, _) = NewSession();
        box.RaceLaps = 12;
        Feed(box, Laps(6, fuelPerLap: 0.12f));
        Assert.All(boxCalls.Where(c => c.Text.StartsWith("Box")), c => Assert.Equal(TimeSpan.FromMinutes(3), c.MaxAge));
        Assert.Contains(boxCalls, c => c.Text.StartsWith("Box"));
    }

    [Fact]
    public void Set_race_laps_confirms_on_radio()
    {
        var (session, _, calls, _) = NewSession();
        session.SetRaceLaps(15);
        var c = Assert.Single(calls);
        Assert.Equal("Race length 15 laps.", c.Text);
        Assert.Equal("race-length", c.Kind);
        Assert.Equal(TimeSpan.FromSeconds(20), c.MaxAge);
        Assert.Equal(15, session.RaceLaps);
        session.SetRaceLaps(1);
        Assert.Equal("Race length 1 lap.", calls[1].Text);
        session.SetRaceLaps(null);
        Assert.Equal("Race length cleared.", calls[2].Text);
        Assert.Null(session.RaceLaps);
    }

    [Fact]
    public async Task Race_start_confirms_and_shows_old_debrief_unspoken()
    {
        var (session, clock, calls, debriefs) = NewSession();
        var spoken = new List<Utterance>();
        session.Scheduler.Spoken += u => { lock (spoken) spoken.Add(u); };
        session.RaceLaps = 15;
        Feed(session, Laps(5));
        session.MarkRaceStart();
        await AllDebriefs(session);
        Assert.Single(debriefs);
        Assert.Equal(debriefs[0].Text, session.State.Debrief);
        var start = Assert.Single(calls, c => c.Kind == "race-start");
        Assert.Equal("Race start, 15 laps.", start.Text);
        clock.Now = clock.Now.AddSeconds(5);
        for (var i = 0; i < 20; i++) session.Tick();
        lock (spoken) Assert.DoesNotContain(spoken, u => u.Kind == "debrief");
    }

    [Fact]
    public void Radio_check_is_enqueued()
    {
        var (session, _, calls, _) = NewSession();
        Feed(session, Laps(4));
        session.RadioCheck();
        Assert.True(session.Scheduler.PendingCount > 0);
        var check = Assert.Single(calls, c => c.Kind == "radio-check");
        Assert.Equal(SpeechPriority.Strategy, check.Priority);
        Assert.Equal(TimeSpan.FromSeconds(session.State.LastLapTime!.Value), check.MaxAge);
    }

    [Fact]
    public async Task Debrief_written_to_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"re-debrief-{Guid.NewGuid():N}");
        try
        {
            var (session, _, _, _) = NewSession();
            session.DebriefFolder = dir;
            Feed(session, Laps(5));
            var debrief = await session.RequestDebriefAsync(false);
            var file = Assert.Single(Directory.GetFiles(dir, "*.txt"));
            Assert.Equal(debrief!.Text, File.ReadAllText(file).Trim());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Manual_debrief_after_auto_debrief_still_works()
    {
        var (session, clock, _, debriefs) = NewSession();
        Feed(session, Laps(5));
        clock.Now = clock.Now.AddSeconds(121);
        session.Tick();
        await AllDebriefs(session);
        Assert.Single(debriefs);

        Assert.NotNull(await session.RequestDebriefAsync(false));
        Assert.Equal(2, debriefs.Count);
        Assert.Null(await session.RequestDebriefAsync(true));
    }

    [Fact]
    public async Task Too_few_laps_gives_no_debrief()
    {
        var (session, _, _, debriefs) = NewSession();
        Feed(session, Laps(1));
        Assert.Null(await session.RequestDebriefAsync(false));
        Assert.Empty(debriefs);
    }

    [Fact]
    public async Task Disabled_strategy_gives_no_automatic_debrief_or_calls()
    {
        var (session, clock, calls, debriefs) = NewSession(new EngineerConfig { Strategy = new StrategySettings { Enabled = false } });
        Feed(session, Laps(5));
        clock.Now = clock.Now.AddSeconds(200);
        session.Tick();
        await AllDebriefs(session);
        Assert.Empty(debriefs);
        Assert.Empty(calls);
        Assert.Null(session.State.Strategy);
    }

    [Fact]
    public void Two_live_calls_due_together_are_both_kept()
    {
        var (session, _, calls, _) = NewSession(new EngineerConfig { Speech = new SpeechSettings { Enabled = false } });
        var hotFronts = new TireQuad(115f, 115f, 80f, 80f);
        // Fronts hot for 25 s; wear crosses 0.5 at the same 5 s check that finds the heat sustained.
        for (var ms = 0L; ms <= 27_000; ms += 1000)
            session.OnFrame(StrategyTestData.Frame(ms, wear: ms < 25_000 ? 0.3f : 0.52f) with { TireTempC = hotFronts });
        var live = calls.Where(c => c.Kind.StartsWith("strategy-live")).ToList();
        Assert.Equal(2, live.Count);
        Assert.Equal(["strategy-live:heat-front", "strategy-live:wear-0"], live.Select(c => c.Kind).Order());
        Assert.Equal(2, session.Scheduler.PendingCount); // neither replaced the other
    }

    [Fact]
    public void Set_race_laps_updates_the_overlay_at_once()
    {
        var (session, _, _, _) = NewSession();
        session.SetRaceLaps(15);
        Assert.Equal(15, session.State.Strategy?.RaceLaps);
        Assert.Equal(1, session.State.Strategy?.RaceLap);
        session.SetRaceLaps(null);
        Assert.Null(session.State.Strategy?.RaceLaps);
    }
}
