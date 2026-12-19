using NAudio.Wave;
using RaceEngineer.Core;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Speech;
using SherpaOnnx;

namespace RaceEngineer.Speech;

/// <summary>Plays mono float PCM on the default output device.</summary>
public static class AudioPlayer
{
    public static Task PlayAsync(float[] samples, int sampleRate, float volume, CancellationToken ct)
    {
        var bytes = new byte[samples.Length * 4];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        var stream = new RawSourceWaveStream(new MemoryStream(bytes), WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1));
        return PlayAsync(stream, volume, ct);
    }

    public static Task PlayAsync(WaveStream stream, float volume, CancellationToken ct)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new WaveOut();
        output.Init(stream);
        output.Volume = Math.Clamp(volume, 0f, 1f);
        var reg = ct.Register(() => output.Stop());
        output.PlaybackStopped += (_, e) =>
        {
            reg.Dispose();
            output.Dispose();
            stream.Dispose();
            if (e.Exception is not null) done.TrySetException(e.Exception);
            else done.TrySetResult();
        };
        output.Play();
        return done.Task;
    }
}

/// <summary>
/// Kokoro (sherpa-onnx) on CPU, English voices. Model: kokoro-int8-multi-lang-v1_1 (~170 MB on disk).
/// Recent phrases are cached, so repeated warnings play instantly.
/// </summary>
public sealed class KokoroSpeaker : IPreparingSpeaker, IDisposable
{
    public const string DefaultModelFolder = "kokoro-int8-multi-lang-v1_1";
    private const int CacheSize = 32;

    private readonly OfflineTtsConfig _config;
    private readonly Lock _ttsLock = new();
    private readonly Timer _unloadTimer;
    private OfflineTts? _tts;
    private readonly SpeechSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Task<float[]>> _cache = [];
    private readonly LinkedList<string> _lru = new();

    public KokoroSpeaker(SpeechSettings settings)
    {
        _settings = settings;
        var dir = ResolveModelDir(settings);
        var model = new[] { "model.int8.onnx", "model.onnx" }.Select(f => Path.Combine(dir, f)).FirstOrDefault(File.Exists)
                    ?? throw new FileNotFoundException($"Kokoro model not found in {dir}. Run: RaceEngineer.Cli download-tts");
        string P(string f) => Path.Combine(dir, f);
        // Both English lexicons, the voice's accent first (British for vale, id 2): each lacks words the other has
        // (GB has no "seconds"), and sherpa-onnx 2.x skips out-of-lexicon words instead of falling back to espeak.
        var english = settings.KokoroSpeakerId == 2 ? new[] { "lexicon-gb-en.txt", "lexicon-us-en.txt" } : ["lexicon-us-en.txt", "lexicon-gb-en.txt"];
        var lexicons = english.Append("lexicon-zh.txt").Select(P).Where(File.Exists);
        var fsts = new[] { "date-zh.fst", "number-zh.fst" }.Select(P).Where(File.Exists);

        var config = new OfflineTtsConfig();
        config.Model.Kokoro.Model = model;
        config.Model.Kokoro.Voices = P("voices.bin");
        config.Model.Kokoro.Tokens = P("tokens.txt");
        config.Model.Kokoro.DictDir = Directory.Exists(P("dict")) ? P("dict") : "";
        config.Model.Kokoro.Lexicon = string.Join(",", lexicons);
        config.Model.Kokoro.LengthScale = 1.0f;
        config.Model.NumThreads = Math.Max(1, settings.CpuThreads);
        config.Model.Provider = "cpu";
        config.RuleFsts = string.Join(",", fsts);
        _config = config;
        _unloadTimer = new Timer(_ => Unload());

        var tts = Load();
        if (settings.KokoroSpeakerId < 0 || settings.KokoroSpeakerId >= tts.NumSpeakers)
            throw new ArgumentOutOfRangeException(nameof(settings), $"Speaker id must be 0..{tts.NumSpeakers - 1}");
        ScheduleUnload();
    }

    /// <summary>The model costs ~300 MB while loaded; we only need it for a few seconds per lap.</summary>
    private OfflineTts Load()
    {
        lock (_ttsLock)
        {
            if (_tts is null)
            {
                _tts = new OfflineTts(_config);
                SampleRate = _tts.SampleRate;
            }
            return _tts;
        }
    }

    private void ScheduleUnload()
    {
        if (_settings.KokoroUnloadAfterSeconds > 0)
            _unloadTimer.Change(TimeSpan.FromSeconds(_settings.KokoroUnloadAfterSeconds), Timeout.InfiniteTimeSpan);
    }

    private void Unload()
    {
        lock (_ttsLock)
        {
            _tts?.Dispose();
            _tts = null;
        }
    }

    public static string ResolveModelDir(SpeechSettings s) =>
        string.IsNullOrWhiteSpace(s.KokoroModelDir) ? Path.Combine(AppPaths.Models, DefaultModelFolder) : s.KokoroModelDir;

    public int SampleRate { get; private set; } = 24000;

    /// <summary>Synthesize synchronously (cached).</summary>
    public float[] Synthesize(string displayText) => Prepare(displayText).GetAwaiter().GetResult();

    /// <summary>
    /// Starts (or reuses) synthesis of a phrase. One phrase at a time on a background thread,
    /// so the CPU cost stays at <see cref="SpeechSettings.CpuThreads"/> cores.
    /// </summary>
    public Task<float[]> Prepare(string displayText)
    {
        var text = SpeechText.ForSpeech(displayText);
        lock (_cache)
        {
            if (_cache.TryGetValue(text, out var hit))
            {
                _lru.Remove(text);
                _lru.AddFirst(text);
                return hit;
            }
            var task = Task.Factory.StartNew(() =>
            {
                lock (_ttsLock)
                {
                    var audio = Load().Generate(text, _settings.Speed, _settings.KokoroSpeakerId);
                    var samples = RadioEffect.Apply(audio.Samples, SampleRate, _settings.RadioEffect, _settings.RadioBeep);
                    audio.Dispose(); // has Dispose() but doesn't implement IDisposable
                    ScheduleUnload();
                    return samples;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _cache[text] = task;
            _lru.AddFirst(text);
            while (_lru.Count > CacheSize)
            {
                _cache.Remove(_lru.Last!.Value);
                _lru.RemoveLast();
            }
            task.ContinueWith(_ => { lock (_cache) { _cache.Remove(text); _lru.Remove(text); } },
                TaskContinuationOptions.OnlyOnFaulted);
            return task;
        }
    }

    Task IPreparingSpeaker.PrepareAsync(string text) => Prepare(text);

    public TimeSpan? PreparedDuration(string text)
    {
        lock (_cache)
        {
            return _cache.TryGetValue(SpeechText.ForSpeech(text), out var t) && t.IsCompletedSuccessfully
                ? TimeSpan.FromSeconds(t.Result.Length / (double)SampleRate)
                : null;
        }
    }

    /// <summary>Synthesize fixed phrases ahead of time (e.g. fuel warnings).</summary>
    public Task PrewarmAsync(IEnumerable<string> phrases) => Task.WhenAll(phrases.Select(Prepare));

    public async Task SpeakAsync(string text, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var samples = await Prepare(text).WaitAsync(ct);
            await AudioPlayer.PlayAsync(samples, SampleRate, _settings.Volume, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _unloadTimer.Dispose();
        Unload();
    }
}

/// <summary>
/// Cloud voices through the Vercel AI Gateway (OpenAI, ElevenLabs, Gemini, MAI-Voice, Grok… speech models).
/// Audio is fetched ahead of time and cached like Kokoro's. Any failure (no key, no network, timeout) falls back to the
/// local voice, and the gateway is skipped for a minute after a failure so offline driving doesn't wait on timeouts.
/// </summary>
public sealed class OnlineSpeaker : IPreparingSpeaker, IDisposable
{
    private const int CacheSize = 32;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(60);

    private readonly SpeechSettings _settings;
    private readonly HttpClient _http;
    private readonly GatewaySpeechClient _client;
    private readonly Lazy<ISpeaker> _fallback;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Task<(float[] Samples, int Rate)>> _cache = [];
    private readonly LinkedList<string> _lru = new();
    private DateTime _offlineUntil = DateTime.MinValue;

    public OnlineSpeaker(SpeechSettings settings, string? apiKey, Action<string>? log = null)
    {
        _settings = settings;
        _log = log;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.OnlineTimeoutSeconds, 1, 60)) };
        _client = new GatewaySpeechClient(_http, settings.OnlineBaseUrl, apiKey);
        _fallback = new Lazy<ISpeaker>(() => SpeakerFactory.CreateLocal(settings with { Engine = "kokoro" }, log));
        if (string.IsNullOrWhiteSpace(apiKey)) _offlineUntil = DateTime.MaxValue; // nothing to send: local voice only
    }

    public string Description => $"{_settings.OnlineModel}{(string.IsNullOrWhiteSpace(_settings.OnlineVoice) ? "" : $" ({_settings.OnlineVoice})")}";
    public bool HasKey => _offlineUntil != DateTime.MaxValue;

    /// <summary>Fetch (or reuse) a phrase's audio, radio effect applied.</summary>
    public Task<(float[] Samples, int Rate)> Prepare(string displayText)
    {
        var text = SpeechText.ForSpeech(displayText);
        lock (_cache)
        {
            if (_cache.TryGetValue(text, out var hit))
            {
                _lru.Remove(text);
                _lru.AddFirst(text);
                return hit;
            }
            var task = FetchAsync(text);
            _cache[text] = task;
            _lru.AddFirst(text);
            while (_lru.Count > CacheSize)
            {
                _cache.Remove(_lru.Last!.Value);
                _lru.RemoveLast();
            }
            task.ContinueWith(_ => { lock (_cache) { _cache.Remove(text); _lru.Remove(text); } },
                TaskContinuationOptions.OnlyOnFaulted);
            return task;
        }
    }

    private async Task<(float[], int)> FetchAsync(string text)
    {
        if (DateTime.UtcNow < _offlineUntil) throw new InvalidOperationException("Online voice unavailable");
        try
        {
            var bytes = await _client.SynthesizeAsync(_settings.OnlineModel, text, _settings.OnlineVoice, _settings.OnlineInstructions,
                _settings.Speed, "mp3", CancellationToken.None).ConfigureAwait(false);
            var (samples, rate) = AudioDecoder.DecodeMono(bytes);
            return (RadioEffect.Apply(samples, rate, _settings.RadioEffect, _settings.RadioBeep), rate);
        }
        catch (Exception ex)
        {
            _offlineUntil = DateTime.UtcNow + RetryAfter;
            _log?.Invoke($"Online voice failed, using the local voice for {RetryAfter.TotalSeconds:0} s: {ex.Message}");
            throw;
        }
    }

    async Task IPreparingSpeaker.PrepareAsync(string text)
    {
        try { await Prepare(text); }
        catch
        {
            // Warm the local voice instead, so the call still plays on time.
            if (_fallback.Value is IPreparingSpeaker p) await p.PrepareAsync(text);
        }
    }

    public TimeSpan? PreparedDuration(string text)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(SpeechText.ForSpeech(text), out var t) && t.IsCompletedSuccessfully)
                return TimeSpan.FromSeconds(t.Result.Samples.Length / (double)t.Result.Rate);
        }
        return _fallback.IsValueCreated && _fallback.Value is IPreparingSpeaker p ? p.PreparedDuration(text) : null;
    }

    public async Task SpeakAsync(string text, CancellationToken ct)
    {
        (float[] Samples, int Rate) audio;
        try
        {
            audio = await Prepare(text).WaitAsync(ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            await _fallback.Value.SpeakAsync(text, ct);
            return;
        }
        await _gate.WaitAsync(ct);
        try
        {
            await AudioPlayer.PlayAsync(audio.Samples, audio.Rate, _settings.Volume, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        if (_fallback.IsValueCreated) (_fallback.Value as IDisposable)?.Dispose();
    }
}

/// <summary>Decodes WAV or MP3 bytes to mono float samples.</summary>
public static class AudioDecoder
{
    public static (float[] Samples, int Rate) DecodeMono(byte[] bytes)
    {
        var ms = new MemoryStream(bytes);
        using WaveStream reader = bytes.Length > 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F'
            ? new WaveFileReader(ms)
            : new Mp3FileReaderBase(ms, wf => new AcmMp3FrameDecompressor(wf));
        return ReadMono(reader.ToSampleProvider());
    }

    /// <summary>Reads a provider to the end as mono (averaging channels).</summary>
    public static (float[] Samples, int Rate) ReadMono(ISampleProvider provider)
    {
        var channels = provider.WaveFormat.Channels;
        var all = new List<float>();
        var buffer = new float[provider.WaveFormat.SampleRate * channels];
        int n;
        while ((n = provider.Read(buffer.AsSpan())) > 0)
            for (var i = 0; i + channels <= n; i += channels)
            {
                float sum = 0;
                for (var c = 0; c < channels; c++) sum += buffer[i + c];
                all.Add(sum / channels);
            }
        return (all.ToArray(), provider.WaveFormat.SampleRate);
    }
}

/// <summary>Windows built-in voices (OneCore). Fallback when Kokoro can't load.</summary>
public sealed class WindowsSpeaker : ISpeaker, IDisposable
{
    private readonly Windows.Media.SpeechSynthesis.SpeechSynthesizer _synth = new();
    private readonly SpeechSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WindowsSpeaker(SpeechSettings settings)
    {
        _settings = settings;
        var voices = Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices;
        var en = new[] { "en-GB", "en-US", "en" }
            .Select(lang => voices.FirstOrDefault(v => v.Language.StartsWith(lang, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(v => v is not null);
        if (en is not null) _synth.Voice = en;
        _synth.Options.SpeakingRate = Math.Clamp(settings.Speed, 0.5, 3.0);
        VoiceName = _synth.Voice.DisplayName;
    }

    public string VoiceName { get; }

    public async Task SpeakAsync(string text, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var ras = await _synth.SynthesizeTextToStreamAsync(SpeechText.ForSpeech(text));
            var ms = new MemoryStream();
            await ras.AsStreamForRead().CopyToAsync(ms, ct);
            ms.Position = 0;
            using var reader = new WaveFileReader(ms);
            var (samples, rate) = AudioDecoder.ReadMono(reader.ToSampleProvider());
            samples = RadioEffect.Apply(samples, rate, _settings.RadioEffect, _settings.RadioBeep);
            await AudioPlayer.PlayAsync(samples, rate, _settings.Volume, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _synth.Dispose();
}

/// <summary>Builds the configured speech engine, falling back to the Windows voice.</summary>
public static class SpeakerFactory
{
    /// <param name="apiKey">AI Gateway key for the "online" engine (see <see cref="EngineerConfig.GetSpeechApiKey"/>).</param>
    public static ISpeaker Create(SpeechSettings settings, Action<string>? log = null, string? apiKey = null)
    {
        if (settings.Engine.Equals("online", StringComparison.OrdinalIgnoreCase))
        {
            var o = new OnlineSpeaker(settings, apiKey, log);
            log?.Invoke(o.HasKey
                ? $"Online TTS: {o.Description} via {GatewaySpeechClient.Endpoint(settings.OnlineBaseUrl)}"
                : "Online TTS has no AI Gateway key (set AI_GATEWAY_API_KEY or save a Vercel key on the AI page); using the local voice");
            return o;
        }
        return CreateLocal(settings, log);
    }

    public static ISpeaker CreateLocal(SpeechSettings settings, Action<string>? log = null)
    {
        if (settings.Engine.Equals("kokoro", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var k = new KokoroSpeaker(settings);
                log?.Invoke($"Kokoro TTS loaded in {sw.ElapsedMilliseconds} ms (speaker {settings.KokoroSpeakerId})");
                return k;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Kokoro TTS unavailable, using Windows voice: {ex.Message}");
            }
        }
        var w = new WindowsSpeaker(settings);
        log?.Invoke($"Windows TTS voice: {w.VoiceName}");
        return w;
    }
}
