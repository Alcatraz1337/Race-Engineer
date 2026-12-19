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
            var (samples, rate) = ReadMono(reader);
            samples = RadioEffect.Apply(samples, rate, _settings.RadioEffect, _settings.RadioBeep);
            await AudioPlayer.PlayAsync(samples, rate, _settings.Volume, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Decodes the synthesized WAV to mono float samples (averaging channels).</summary>
    private static (float[] Samples, int Rate) ReadMono(WaveFileReader reader)
    {
        var provider = reader.ToSampleProvider();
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

    public void Dispose() => _synth.Dispose();
}

/// <summary>Speaker that changes volume/engine without recreating the session.</summary>
public static class SpeakerFactory
{
    public static ISpeaker Create(SpeechSettings settings, Action<string>? log = null)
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
