namespace RaceEngineer.Core.Speech;

public interface ISpeaker
{
    /// <summary>Speak and complete when playback has finished.</summary>
    Task SpeakAsync(string text, CancellationToken ct);
}

/// <summary>A speaker that can synthesize ahead of time, so playback starts instantly on the next straight.</summary>
public interface IPreparingSpeaker : ISpeaker
{
    Task PrepareAsync(string text);
    /// <summary>Exact audio length once prepared; null while still synthesizing.</summary>
    TimeSpan? PreparedDuration(string text);
}

public enum SpeechPriority
{
    Info = 0,
    Coach = 1,
    Strategy = 2,
    Warning = 3,
}

/// <param name="Kind">Only one pending message per kind (a newer coach message replaces an older one).</param>
/// <param name="ParkedOnly">Long lines (the debrief) that may only play when the car is parked or telemetry is idle.</param>
public sealed record Utterance(string Text, SpeechPriority Priority, string Kind, DateTime CreatedAt, TimeSpan MaxAge,
    bool ParkedOnly = false)
{
    public bool IsStale(DateTime now) => now - CreatedAt > MaxAge;
}

public sealed record SchedulerSettings
{
    public float MinThrottle { get; init; } = 0.9f;
    public float MaxBrake { get; init; } = 0.05f;
    /// <summary>Seconds of speech per character of English display text (TTS speaking rate).</summary>
    public float SecondsPerChar { get; init; } = 0.07f;
    /// <summary>Extra distance kept free before the next braking point (m).</summary>
    public float SafetyMarginM { get; init; } = 60f;
    /// <summary>Without a corner map: how long the straight conditions must hold first (s).</summary>
    public float SustainWithoutMapS { get; init; } = 1.0f;
    /// <summary>No telemetry for this long = menu/pause: safe to talk.</summary>
    public float IdleAfterS { get; init; } = 2.0f;
    public float ParkedBelowKmh { get; init; } = 5f;
}

/// <summary>
/// Serializes everything the engineer says. One message at a time, highest priority first, stale messages
/// dropped, and only when the driver is on a straight with enough room before the next braking point.
/// Steering is never consulted.
/// </summary>
public sealed class AnnouncementScheduler(ISpeaker speaker, SchedulerSettings? settings = null, Func<DateTime>? clock = null)
{
    private readonly SchedulerSettings _s = settings ?? new SchedulerSettings();
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private readonly List<Utterance> _queue = [];
    private readonly Lock _lock = new();
    private readonly Queue<(long ts, float speed)> _speedHistory = new();
    private DateTime _lastFrameAt = DateTime.MinValue;
    private long _straightSinceMs = -1;
    private bool _speaking;

    public bool Enabled { get; set; } = true;
    public bool IsSpeaking { get { lock (_lock) return _speaking; } }
    public int PendingCount { get { lock (_lock) return _queue.Count; } }

    public event Action<Utterance>? Spoken;
    public event Action<string>? Log;

    public void Enqueue(Utterance u)
    {
        lock (_lock)
        {
            _queue.RemoveAll(x => x.Kind == u.Kind);
            _queue.Add(u);
        }
        if (speaker is IPreparingSpeaker p)
        {
            p.PrepareAsync(u.Text).ContinueWith(t => Log?.Invoke($"Speech synthesis failed: {t.Exception?.GetBaseException().Message}"),
                TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    /// <summary>
    /// Call for every frame. distanceToNextBrake is meters to the next corner entry on the reference lap,
    /// or null when no corner map exists yet.
    /// </summary>
    public void OnFrame(TelemetryFrame f, float? distanceToNextBrake)
    {
        _lastFrameAt = _now();
        _speedHistory.Enqueue((f.TimestampMs, f.SpeedKmh));
        while (_speedHistory.Count > 0 && f.TimestampMs - _speedHistory.Peek().ts > 500)
            _speedHistory.Dequeue();

        var straight = f.Throttle >= _s.MinThrottle && f.Brake <= _s.MaxBrake
                       && f.SpeedKmh >= _speedHistory.Peek().speed - 0.5f; // rising (or flat out at top speed)
        if (!straight)
        {
            _straightSinceMs = -1;
            if (f.SpeedKmh < _s.ParkedBelowKmh)
                TrySpeak(_ => true, parked: true); // stopped (pits, after the flag): any length is fine
            return;
        }
        if (_straightSinceMs < 0) _straightSinceMs = f.TimestampMs;

        var speedMps = f.SpeedKmh / 3.6f;
        TrySpeak(u =>
        {
            if (distanceToNextBrake is { } room)
                return room >= speedMps * Duration(u) + _s.SafetyMarginM;
            return (f.TimestampMs - _straightSinceMs) / 1000f >= _s.SustainWithoutMapS;
        });
    }

    /// <summary>Call periodically (e.g. 4 Hz) so messages still go out when the game is paused or in menus.</summary>
    public void Tick()
    {
        if ((_now() - _lastFrameAt).TotalSeconds >= _s.IdleAfterS)
            TrySpeak(_ => true, parked: true);
    }

    /// <summary>Real audio length when the speaker has prepared it, otherwise an estimate.</summary>
    public float Duration(Utterance u) =>
        speaker is IPreparingSpeaker p && p.PreparedDuration(u.Text) is { } d
            ? (float)d.TotalSeconds
            : (float)EstimateSeconds(u.Text, _s.SecondsPerChar);

    /// <summary>Speech length guess before audio exists: text rate + pauses + the radio chirp and click.</summary>
    public static double EstimateSeconds(string text, float secondsPerChar) =>
        text.Length * secondsPerChar + 0.3 + RadioEffect.LeadSeconds + RadioEffect.TailSeconds;

    /// <summary>Not ready while a preparing speaker is still synthesizing (we'd start late and talk into a corner).</summary>
    private bool Ready(Utterance u) => speaker is not IPreparingSpeaker p || p.PreparedDuration(u.Text) is not null;

    private void TrySpeak(Func<Utterance, bool> fits, bool parked = false)
    {
        Utterance? next;
        lock (_lock)
        {
            if (_speaking || !Enabled) return;
            var now = _now();
            _queue.RemoveAll(u => u.IsStale(now));
            next = _queue.Where(u => parked || !u.ParkedOnly)
                .OrderByDescending(u => u.Priority).ThenBy(u => u.CreatedAt).FirstOrDefault();
            if (next is null || !Ready(next) || !fits(next)) return;
            _queue.Remove(next);
            _speaking = true;
        }
        _ = SpeakAsync(next);
    }

    private async Task SpeakAsync(Utterance u)
    {
        try
        {
            Spoken?.Invoke(u);
            await speaker.SpeakAsync(u.Text, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Speech failed: {ex.Message}");
        }
        finally
        {
            lock (_lock) _speaking = false;
        }
    }
}
