using System.Net;
using System.Net.Http;
using RaceEngineer.Core;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Recording;
using RaceEngineer.Core.Speech;
using RaceEngineer.Core.Storage;
using RaceEngineer.Core.Strategy;
using RaceEngineer.Forza;
using RaceEngineer.Speech;

namespace RaceEngineer.App;

/// <summary>Builds and runs one <see cref="EngineerSession"/>; can be restarted after a config change.</summary>
public sealed class EngineHost : IDisposable
{
    private readonly SqliteReferenceStore _store = new(AppPaths.Database);
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private CancellationTokenSource? _cts;
    private Task? _run;
    private SessionRecorder? _recorder;
    private DeferredSpeaker? _speaker;

    public EngineerConfig Config { get; private set; } = EngineerConfig.Load();
    /// <summary>Shared client (the settings window lists models and tests the connection with it).</summary>
    public HttpClient Http => _http;
    public EngineerSession? Session { get; private set; }

    public event Action<OverlayState>? StateChanged;
    public event Action<TelemetryFrame>? FrameReceived;

    public void Start()
    {
        Config = EngineerConfig.Load();
        _speaker = new DeferredSpeaker(Config.Speech, Config.Scheduler.SecondsPerChar, Config.GetSpeechApiKey());
        var coach = new FallbackCoach(new AiCoach(_http, Config.Ai, Config.GetApiKey), new RuleCoach(),
            TimeSpan.FromSeconds(Config.Ai.TimeoutSeconds), Log.Warn);

        _recorder = Config.AutoRecord ? new SessionRecorder("fm8") : null;
        IPEndPoint? forward = string.IsNullOrWhiteSpace(Config.ForwardTo) ? null : IPEndPoint.Parse(Config.ForwardTo);
        var source = ForzaMotorsportSource.FromUdp(Config.UdpPort, forward, _recorder is null ? null : _recorder.Write);

        var debriefer = new FallbackDebriefer(new AiDebriefer(_http, Config.Ai, Config.Strategy, Config.GetApiKey),
            new RuleDebriefer(Config.Strategy), TimeSpan.FromSeconds(Config.Strategy.DebriefTimeoutSeconds), Log.Warn);
        Session = new EngineerSession(source, _store, coach, _speaker, Config, debriefer: debriefer) { DebriefFolder = AppPaths.Debriefs };
        Session.StateChanged += s => StateChanged?.Invoke(s);
        Session.FrameReceived += f => FrameReceived?.Invoke(f);
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var session = Session;
        _run = Task.Run(async () =>
        {
            try
            {
                await session.RunAsync(token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Error("Engine stopped", ex);
                StateChanged?.Invoke(session.State with { Status = $"Engine error: {ex.Message} (is port {Config.UdpPort} in use?)" });
            }
        });
        Log.Info($"Engine started: UDP {Config.UdpPort}, AI {(!Config.Ai.Enabled ? "off (rule templates)" : Config.GetApiKey() is null && !AiClient.IsLocal(Config.Ai.BaseUrl) ? "no key (rule templates)" : $"{Config.Ai.Model} via {Config.Ai.Format} {Config.Ai.BaseUrl}")}, " +
                 $"recording {(Config.AutoRecord ? "on" : "off")}, forward {Config.ForwardTo ?? "off"}");
    }

    public void Restart()
    {
        // The race length belongs to the race, not the engine: keep it across a settings reload.
        var raceLaps = Session?.RaceLaps;
        Stop();
        Start();
        if (Session is not null) Session.RaceLaps = raceLaps;
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _run?.Wait(TimeSpan.FromSeconds(3)); } catch (AggregateException) { }
        _cts?.Dispose();
        _cts = null;
        _recorder?.Dispose();
        _recorder = null;
        _speaker?.Dispose();
        _speaker = null;
        Session = null;
    }

    public bool SpeechEnabled
    {
        get => Session?.Scheduler.Enabled ?? Config.Speech.Enabled;
        set
        {
            if (Session is not null) Session.Scheduler.Enabled = value;
            Config = Config with { Speech = Config.Speech with { Enabled = value } };
            Config.Save();
        }
    }

    public void SaveConfig(Func<EngineerConfig, EngineerConfig> change)
    {
        Config = change(EngineerConfig.Load());
        Config.Save();
    }

    public void Dispose()
    {
        Stop();
        _store.Dispose();
        _http.Dispose();
    }
}

/// <summary>
/// Loads the TTS engine in the background (Kokoro takes ~1–2 s) so the app starts instantly.
/// Speech requested before it's ready waits for it.
/// </summary>
public sealed class DeferredSpeaker : IPreparingSpeaker, IDisposable
{
    private readonly Task<ISpeaker> _inner;
    private readonly float _secondsPerChar;

    public DeferredSpeaker(SpeechSettings settings, float secondsPerChar, string? speechApiKey = null)
    {
        _secondsPerChar = secondsPerChar;
        _inner = Task.Run(() => SpeakerFactory.Create(settings, Log.Info, speechApiKey));
    }

    public async Task SpeakAsync(string text, CancellationToken ct) => await (await _inner).SpeakAsync(text, ct);

    public async Task PrepareAsync(string text)
    {
        if (await _inner is IPreparingSpeaker p) await p.PrepareAsync(text);
    }

    public TimeSpan? PreparedDuration(string text)
    {
        if (!_inner.IsCompletedSuccessfully) return null;
        // Non-preparing engines (Windows voice) synthesize fast; let the scheduler estimate.
        return _inner.Result is IPreparingSpeaker p ? p.PreparedDuration(text) : TimeSpan.FromSeconds(AnnouncementScheduler.EstimateSeconds(text, _secondsPerChar));
    }

    public void Dispose()
    {
        if (_inner.IsCompletedSuccessfully) (_inner.Result as IDisposable)?.Dispose();
        else _inner.ContinueWith(t => (t.Result as IDisposable)?.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
    }
}
