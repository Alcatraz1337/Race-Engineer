using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RaceEngineer.Core;
using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Recording;
using RaceEngineer.Core.Simulation;
using RaceEngineer.Core.Speech;
using RaceEngineer.Core.Storage;
using RaceEngineer.Core.Strategy;
using RaceEngineer.Forza;
using RaceEngineer.Speech;

namespace RaceEngineer.Cli;

internal static class Program
{
    private const string Usage = """
        RaceEngineer CLI (re.exe)

          listen    [--port 5300] [--forward host:port]
              Show live FM8 telemetry status.
          record    [--port 5300] [--out file.rerc] [--forward host:port]
              Record raw FM8 Data Out packets (default folder %LOCALAPPDATA%\RaceEngineer\recordings).
          replay    <file.rerc> [--speed 0] [--coach] [--strategy] [--race-laps N] [--ai] [--tts] [--db]
              Replay a recording. Without --coach/--strategy: list laps. With --coach: run the full engineer
              (lap analysis + coaching) and print each lap's corner table and advice.
              --strategy also runs the race strategist (implies --coach): prints its calls and a final debrief.
              --race-laps N sets the race length for pit-window calls.
              --ai uses the AI Gateway (else rule templates), --tts speaks (implies realtime unless --speed),
              --db uses the real personal-best database instead of a throwaway one.
          simulate  [--port 5300] [--laps 8] [--speed 1] [--seed 1]
              Send a synthetic FM8 stint over UDP, to test the tray app without the game.
          say       <text>        Speak a sentence with the configured TTS.
          set-key   <key>         Store the Vercel AI Gateway key (DPAPI-encrypted for this Windows user).
          test-ai                 Send a sample lap to the AI Gateway and show the reply and latency.
          download-tts            Download the Kokoro Chinese TTS model (~150 MB).

        FM8 setup: Settings > Gameplay & HUD > UDP Race Telemetry: Data Out ON, IP 127.0.0.1, port 5300.
        """;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var opts = Options.Parse(args.Skip(1));
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        try
        {
            return args[0] switch
            {
                "listen" => await Listen(opts, record: false, cts.Token),
                "record" => await Listen(opts, record: true, cts.Token),
                "replay" when opts.Flag("coach") || opts.Flag("strategy") => await ReplayCoach(opts, cts.Token),
                "replay" => await Replay(opts, cts.Token),
                "simulate" => await Simulate(opts, cts.Token),
                "say" => await Say(string.Join(' ', opts.Positional)),
                "set-key" => SetKey(opts.Positional.FirstOrDefault()),
                "test-ai" => await TestAi(),
                "download-tts" => await DownloadTts(cts.Token),
                _ => Fail($"Unknown command '{args[0]}'.\n\n{Usage}"),
            };
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
    }

    private static async Task<int> Listen(Options opts, bool record, CancellationToken ct)
    {
        var port = opts.Int("port", 5300);
        var forward = opts.Get("forward") is { } f ? IPEndPoint.Parse(f) : null;
        using var recorder = record ? new PacketRecordingWriter(opts.Get("out") ?? AppPaths.NewRecordingPath("fm8"), "fm8") : null;
        var source = ForzaMotorsportSource.FromUdp(port, forward, recorder is null ? null : recorder.Write);

        Console.WriteLine($"Listening on UDP {port}{(forward is null ? "" : $", forwarding to {forward}")}. Ctrl+C to stop.");
        if (recorder is not null)
            Console.WriteLine($"Recording to {recorder.Path}");

        var status = new StatusPrinter(source, recorder);
        using var timer = new Timer(_ => status.Print(), null, 1000, 1000);
        await foreach (var frame in source.ReadFramesAsync(ct))
            status.Latest = frame;
        return 0;
    }

    private static async Task<int> Replay(Options opts, CancellationToken ct)
    {
        var path = opts.Positional.FirstOrDefault() ?? throw new ArgumentException("replay needs a file");
        var source = ForzaMotorsportSource.FromRecording(path, opts.Double("speed", 0));
        int frames = 0, lap = -1, lapFrames = 0;
        TelemetryFrame? prev = null;
        await foreach (var f in source.ReadFramesAsync(ct))
        {
            frames++;
            if (f.LapNumber != lap)
            {
                if (prev is not null)
                    Console.WriteLine($"lap {lap,3}: {lapFrames,6} frames, {prev.LapDistance,8:F0} m, game last lap {Fmt(f.LastLapTime)}");
                lap = f.LapNumber;
                lapFrames = 0;
            }
            lapFrames++;
            prev = f;
        }
        Console.WriteLine($"{frames} race-on frames, {source.ReceivedPackets} packets, {source.RejectedPackets} rejected. Combo: {prev?.Combo}");
        return 0;
    }

    private static async Task<int> ReplayCoach(Options opts, CancellationToken ct)
    {
        var path = opts.Positional.FirstOrDefault() ?? throw new ArgumentException("replay needs a file");
        var config = EngineerConfig.Load();
        var tts = opts.Flag("tts");
        var speed = opts.Double("speed", tts ? 1 : 0);
        IReferenceStore store = opts.Flag("db") ? new SqliteReferenceStore(AppPaths.Database) : new InMemoryReferenceStore();
        ISpeaker speaker = tts ? SpeakerFactory.Create(config.Speech, Console.WriteLine, config.GetSpeechApiKey()) : new ConsoleSpeaker();
        var coach = BuildCoach(config, opts.Flag("ai"));

        var debriefer = BuildDebriefer(config, opts.Flag("ai"));

        var session = new EngineerSession(ForzaMotorsportSource.FromRecording(path, speed), store, coach, speaker, config, debriefer: debriefer);
        if (opts.Get("race-laps") is not null)
            session.RaceLaps = opts.Int("race-laps", 0);
        session.LapCompleted += lap =>
        {
            if (!lap.IsCoachable)
                Console.WriteLine($"\n== Lap {lap.Trace.LapNumber}: {SpeechText.LapTime(lap.Trace.LapTime)} ({lap.Kind}, {string.Join(",", lap.Problems)}) — not coached");
        };
        session.LapAnalyzed += PrintReport;
        session.AdviceReady += (a, r) => Console.WriteLine($"   >> lap {r.LapNumber} advice [{a.Source}]: {a.Text}");
        session.StrategyCalled += u => Console.WriteLine($"   >> strategy [{u.Kind}]: {u.Text}");
        // Automatic session-end debriefs and the final manual one all arrive here, each printed once.
        session.DebriefReady += d => Console.WriteLine($"\n== Debrief [{d.Source}]: {d.Text}");
        await session.RunAsync(ct);
        await Task.WhenAll(session.PendingCoaching);
        await Task.WhenAll(session.PendingDebriefs);
        await session.RequestDebriefAsync(false);
        if (tts)
        {
            // Let queued speech play out.
            while (session.Scheduler.PendingCount > 0 || session.Scheduler.IsSpeaking)
            {
                session.Scheduler.Tick();
                await Task.Delay(250, ct);
            }
        }
        (store as IDisposable)?.Dispose();
        return 0;
    }

    private static void PrintReport(LapReport r)
    {
        Console.WriteLine();
        Console.WriteLine($"== Lap {r.LapNumber}: {SpeechText.LapTime(r.LapTime)} ({r.Kind}){(r.IsNewPersonalBest ? " NEW PB" : "")}{(r.IsFirstReference ? " first reference" : "")}");
        if (r.CornerMap is { } map)
            Console.WriteLine($"   corners: {string.Join(" ", map.Corners.Select(c => c.Name + (c.IsBraking ? "" : "(lift)")))}");
        foreach (var (name, cmp) in new[] { ("vs best", r.VsBest), ("vs prev", r.VsPrevious) })
        {
            if (cmp is null) continue;
            if (name == "vs prev" && r.VsBest is { } vb && vb.ReferenceLapNumber == cmp.ReferenceLapNumber && vb.ReferenceLapTime == cmp.ReferenceLapTime) continue;
            Console.WriteLine($"   {name} (lap {cmp.ReferenceLapNumber}, {SpeechText.LapTime(cmp.ReferenceLapTime)}): {cmp.Delta:+0.000;-0.000}s");
            Console.WriteLine("     corner   time    brake(m)  minSpd(km/h)  fullThr(m)");
            foreach (var c in cmp.Corners)
                Console.WriteLine($"     {c.Name,-6} {c.TimeDelta,7:+0.000;-0.000} {Num(c.BrakePointDelta),9} {c.MinSpeedDelta,11:+0.0;-0.0} {Num(c.ThrottlePointDelta),11}");
        }
    }

    private static string Num(float? v) => v is { } x ? MathF.Round(x).ToString("+0;-0;0") : "-";

    private static ICoach BuildCoach(EngineerConfig config, bool ai)
    {
        if (!ai) return new RuleCoach();
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        return new FallbackCoach(new AiCoach(http, config.Ai, config.GetApiKey), new RuleCoach(),
            TimeSpan.FromSeconds(config.Ai.TimeoutSeconds), m => Console.WriteLine("   !! " + m));
    }

    private static IDebriefer BuildDebriefer(EngineerConfig config, bool ai)
    {
        var rules = new RuleDebriefer(config.Strategy);
        if (!ai) return rules;
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        return new FallbackDebriefer(new AiDebriefer(http, config.Ai, config.Strategy, config.GetApiKey), rules,
            TimeSpan.FromSeconds(config.Strategy.DebriefTimeoutSeconds), m => Console.WriteLine("   !! " + m));
    }

    private static async Task<int> Simulate(Options opts, CancellationToken ct)
    {
        var port = opts.Int("port", 5300);
        var speed = opts.Double("speed", 1);
        var laps = opts.Int("laps", 8);
        using var udp = new UdpClient();
        var target = new IPEndPoint(IPAddress.Loopback, port);
        var track = SyntheticTrack.Default();
        Console.WriteLine($"Sending a {laps}-lap synthetic stint ({track.Length:F0} m track) to {target} at {speed}x. Ctrl+C to stop.");

        var clock = Stopwatch.StartNew();
        long? t0 = null;
        int lap = -1;
        float distanceBase = 0, lastLapDistance = 0;
        foreach (var f in SimulatedStint.Frames(laps, opts.Int("seed", 1)))
        {
            ct.ThrowIfCancellationRequested();
            t0 ??= f.TimestampMs;
            if (f.LapNumber != lap)
            {
                if (lap >= 0) distanceBase += lastLapDistance;
                lap = f.LapNumber;
                Console.WriteLine($"lap {lap}");
            }
            lastLapDistance = f.LapDistance;
            if (speed > 0)
            {
                var due = (f.TimestampMs - t0.Value) / speed;
                var wait = due - clock.Elapsed.TotalMilliseconds;
                if (wait > 1) await Task.Delay(TimeSpan.FromMilliseconds(wait), ct);
            }
            var bytes = ForzaPacketWriter.Write(f, distanceBase + f.LapDistance);
            await udp.SendAsync(bytes, target, ct);
        }
        Console.WriteLine("Done.");
        return 0;
    }

    private static async Task<int> Say(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) text = "1:48.3, 4 tenths off your best. Lost it into T4, braked 15m early, brake later.";
        var config = EngineerConfig.Load();
        var speaker = SpeakerFactory.Create(config.Speech, Console.WriteLine, config.GetSpeechApiKey());
        Console.WriteLine($"Display: {text}\nSpoken:  {SpeechText.ForSpeech(text)}");
        var sw = Stopwatch.StartNew();
        if (speaker is KokoroSpeaker k)
        {
            var samples = k.Synthesize(text + " ");
            Console.WriteLine($"Synthesis {sw.ElapsedMilliseconds} ms for {samples.Length / (double)k.SampleRate:F1} s of audio ({config.Speech.CpuThreads} threads).");
            sw.Restart();
        }
        await speaker.SpeakAsync(text, CancellationToken.None);
        Console.WriteLine($"Done in {sw.ElapsedMilliseconds} ms (synthesis + playback).");
        (speaker as IDisposable)?.Dispose();
        return 0;
    }

    private static int SetKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Fail("Usage: re set-key <vercel-ai-gateway-key>");
        EngineerConfig.Load().WithApiKey(key).Save();
        Console.WriteLine($"Key stored (encrypted for this Windows user) in {AppPaths.Config}.");
        return 0;
    }

    private static async Task<int> TestAi()
    {
        var config = EngineerConfig.Load();
        if (config.GetApiKey() is null)
            return Fail("No AI key. Run: re set-key <key>   (or set env AI_GATEWAY_API_KEY)");
        var report = new LapReport
        {
            Combo = new ComboKey("fm8", new CarIdentity(1, 1, 800), 1), LapNumber = 5, LapTime = 108.31f, Kind = Core.Laps.LapKind.Flying,
            VsBest = new LapComparison(107.9f, 3, 0.41f,
            [
                new CornerComparison(4, 0.28f, -14f, -1f, 3f, 82, 83),
                new CornerComparison(7, 0.11f, 2f, -5f, 12f, 95, 100),
                new CornerComparison(2, -0.05f, 3f, 1f, -4f, 120, 119),
            ]),
        };
        Console.WriteLine($"Model {config.Ai.Model} via {config.Ai.BaseUrl}");
        Console.WriteLine($"Input: {CoachInput.Build(report).ToJsonString()}");
        var coach = new AiCoach(new HttpClient(), config.Ai, config.GetApiKey);
        var sw = Stopwatch.StartNew();
        try
        {
            var advice = await coach.AdviseAsync(report, CancellationToken.None);
            Console.WriteLine($"Reply ({sw.ElapsedMilliseconds} ms): {advice?.Text}");
            if (sw.Elapsed.TotalSeconds > config.Ai.TimeoutSeconds)
                Console.WriteLine($"Warning: slower than the {config.Ai.TimeoutSeconds}s timeout; in the car the rule template would be used.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed after {sw.ElapsedMilliseconds} ms: {ex.Message}");
            Console.WriteLine($"Rule fallback would say: {RuleCoach.Advise(report)}");
            return 1;
        }
        return 0;
    }

    private static async Task<int> DownloadTts(CancellationToken ct)
    {
        var settings = EngineerConfig.Load().Speech;
        if (ModelDownloader.KokoroInstalled(settings))
        {
            Console.WriteLine($"Already installed: {KokoroSpeaker.ResolveModelDir(settings)}");
            return 0;
        }
        await ModelDownloader.DownloadKokoroAsync(Console.WriteLine, ct);
        return 0;
    }

    private static string Fmt(float? seconds) =>
        seconds is { } s ? TimeSpan.FromSeconds(s).ToString(@"m\:ss\.fff") : "-";

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private sealed class ConsoleSpeaker : ISpeaker
    {
        public Task SpeakAsync(string text, CancellationToken ct)
        {
            Console.WriteLine($"   (radio) {text}");
            return Task.CompletedTask;
        }
    }

    private sealed class StatusPrinter(ForzaMotorsportSource source, PacketRecordingWriter? recorder)
    {
        private long _lastCount;
        public volatile TelemetryFrame? Latest;

        public void Print()
        {
            var count = source.ReceivedPackets;
            var rate = count - _lastCount;
            _lastCount = count;
            var f = Latest;
            var line = $"{rate,3} pkt/s, rejected {source.RejectedPackets}";
            if (recorder is not null)
                line += $", recorded {recorder.PacketCount}";
            if (f is not null)
                line += $" | lap {f.LapNumber} {f.LapDistance,6:F0} m {f.SpeedKmh,5:F0} km/h gear {f.Gear} thr {f.Throttle:P0} brk {f.Brake:P0} fuel {f.Fuel:P0} | {f.Combo}";
            else if (rate > 0)
                line += " | race not on (menu/paused)";
            Console.WriteLine(line);
        }
    }
}

internal sealed class Options
{
    private static readonly HashSet<string> Flags = ["coach", "strategy", "ai", "tts", "db"];
    private readonly Dictionary<string, string> _named = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Positional { get; } = [];

    public static Options Parse(IEnumerable<string> args)
    {
        var o = new Options();
        using var e = args.GetEnumerator();
        while (e.MoveNext())
        {
            if (e.Current.StartsWith("--"))
            {
                var key = e.Current[2..];
                if (Flags.Contains(key)) o._named[key] = "true";
                else o._named[key] = e.MoveNext() ? e.Current : throw new ArgumentException($"--{key} needs a value");
            }
            else
            {
                o.Positional.Add(e.Current);
            }
        }
        return o;
    }

    public string? Get(string key) => _named.GetValueOrDefault(key);
    public bool Flag(string key) => _named.ContainsKey(key);
    public int Int(string key, int fallback) => Get(key) is { } v ? int.Parse(v) : fallback;
    public double Double(string key, double fallback) =>
        Get(key) is { } v ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : fallback;
}
