using System.Net;
using RaceEngineer.Core;
using RaceEngineer.Core.Recording;
using RaceEngineer.Forza;

namespace RaceEngineer.Cli;

internal static class Program
{
    private const string Usage = """
        RaceEngineer CLI

          listen  [--port 5300] [--forward host:port]
              Show live FM8 telemetry status.
          record  [--port 5300] [--out file.rerc] [--forward host:port]
              Record raw FM8 Data Out packets (default folder %LOCALAPPDATA%\RaceEngineer\recordings).
          replay  <file.rerc> [--speed 0]
              Replay a recording and print completed laps. speed 0 = as fast as possible, 1 = realtime.

        FM8 setup: Settings > Gameplay & HUD > UDP Race Telemetry: Data Out ON, IP 127.0.0.1, port 5300, format Dash.
        """;

    private static async Task<int> Main(string[] args)
    {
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
                "replay" => await Replay(opts, cts.Token),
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
        var source = ForzaMotorsportSource.FromUdp(port, forward, recorder);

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

    private static string Fmt(float? seconds) =>
        seconds is { } s ? TimeSpan.FromSeconds(s).ToString(@"m\:ss\.fff") : "-";

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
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
                o._named[key] = e.MoveNext() ? e.Current : throw new ArgumentException($"--{key} needs a value");
            }
            else
            {
                o.Positional.Add(e.Current);
            }
        }
        return o;
    }

    public string? Get(string key) => _named.GetValueOrDefault(key);
    public int Int(string key, int fallback) => Get(key) is { } v ? int.Parse(v) : fallback;
    public double Double(string key, double fallback) =>
        Get(key) is { } v ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : fallback;
}
