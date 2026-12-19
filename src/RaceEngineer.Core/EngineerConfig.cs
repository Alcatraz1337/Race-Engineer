using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Speech;
using RaceEngineer.Core.Strategy;

namespace RaceEngineer.Core;

public sealed record SpeechSettings
{
    public bool Enabled { get; init; } = true;
    /// <summary>"kokoro" (sherpa-onnx, CPU), "windows" (built-in voices) or "online" (Vercel AI Gateway speech models).</summary>
    public string Engine { get; init; } = "kokoro";
    /// <summary>AI Gateway speech model, e.g. openai/tts-1, elevenlabs/eleven-flash-v2.5, google/gemini-3.8-flash-tts.</summary>
    public string OnlineModel { get; init; } = "openai/tts-1";
    /// <summary>Voice name; depends on the model (OpenAI: alloy, ash, echo, fable, nova, onyx, sage, shimmer). Empty = model default.</summary>
    public string OnlineVoice { get; init; } = "onyx";
    /// <summary>Optional speaking-style directions for models that take them (tone, pacing).</summary>
    public string OnlineInstructions { get; init; } = "";
    /// <summary>Gateway root; the chat URL ("…/v1") is accepted too.</summary>
    public string OnlineBaseUrl { get; init; } = GatewaySpeechClient.DefaultBaseUrl;
    /// <summary>Slower replies fall back to the local voice.</summary>
    public double OnlineTimeoutSeconds { get; init; } = 8;
    /// <summary>0–1.</summary>
    public float Volume { get; init; } = 0.9f;
    /// <summary>Kokoro v1.1 English voices: 0 maple (US female), 1 sol (US female), 2 vale (GB female).</summary>
    public int KokoroSpeakerId { get; init; } = 0;
    public float Speed { get; init; } = 1.1f;
    /// <summary>Band-limited, slightly crunchy radio sound.</summary>
    public bool RadioEffect { get; init; } = true;
    /// <summary>Chirp before each call and a click after.</summary>
    public bool RadioBeep { get; init; } = true;
    /// <summary>Model folder; empty = %LOCALAPPDATA%\RaceEngineer\models\kokoro-int8-multi-lang-v1_1.</summary>
    public string KokoroModelDir { get; init; } = "";
    public int CpuThreads { get; init; } = 2;
    /// <summary>Free the Kokoro model (~300 MB) after this many idle seconds; 0 = keep loaded. Reloading takes ~1 s.</summary>
    public int KokoroUnloadAfterSeconds { get; init; } = 30;
}

public sealed record OverlaySettings
{
    public bool Enabled { get; init; } = true;
    public double Left { get; init; } = 24;
    public double Top { get; init; } = 120;
    /// <summary>Panel background opacity (text always stays opaque).</summary>
    public double Opacity { get; init; } = 0.92;
    public double Scale { get; init; } = 1.0;
    /// <summary>"vertical" (tall panel) or "horizontal" (wide strip that sits above the HUD).</summary>
    public string Layout { get; init; } = "vertical";
    /// <summary>Show/hide overlay.</summary>
    public string ToggleHotkey { get; init; } = "Ctrl+Shift+F9";
    /// <summary>Switch between click-through and interactive (to drag it or delete the PB).</summary>
    public string InteractHotkey { get; init; } = "Ctrl+Shift+F10";
}

/// <summary>Live gauges strip (G meter, shift lights, speed, inputs, tyres, suspension).</summary>
public sealed record HudSettings
{
    public bool Enabled { get; init; } = true;
    /// <summary>Screen position; null = centered near the bottom of the primary screen.</summary>
    public double? Left { get; init; }
    public double? Top { get; init; }
    public double Opacity { get; init; } = 0.92;
    public double Scale { get; init; } = 1.0;
    /// <summary>Shift lights flash blue from this fraction of the tach maximum. FM8's limiter is ~0.955.</summary>
    public double ShiftAt { get; init; } = 0.93;
    /// <summary>How much input history the trace shows.</summary>
    public double TraceSeconds { get; init; } = 6;
    /// <summary>Tyre colour bands, °C: below Cold = blue, Cold–Hot = green, above Hot amber then red (+15).</summary>
    public double TyreCold { get; init; } = 65;
    public double TyreHot { get; init; } = 105;
}

public sealed record EngineerConfig
{
    public int UdpPort { get; init; } = 5300;
    /// <summary>"host:port" to forward raw packets to (e.g. SimHub). Null = off.</summary>
    public string? ForwardTo { get; init; }
    /// <summary>Record every session's raw packets for later replay/tuning.</summary>
    public bool AutoRecord { get; init; } = true;
    public AiSettings Ai { get; init; } = new();
    /// <summary>DPAPI-encrypted (current Windows user) AI API key. Env var AI_GATEWAY_API_KEY overrides.</summary>
    public string? AiApiKeyProtected { get; init; }
    public SpeechSettings Speech { get; init; } = new();
    public OverlaySettings Overlay { get; init; } = new();
    public HudSettings Hud { get; init; } = new();
    public StrategySettings Strategy { get; init; } = new();
    public CoachSettings Coach { get; init; } = new();
    public AnalysisSettings Analysis { get; init; } = new();
    public SchedulerSettings Scheduler { get; init; } = new();
    public bool FirstRunShown { get; init; }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep "Ctrl+Shift+F9" readable
    };

    public static EngineerConfig Load(string? path = null)
    {
        path ??= AppPaths.Config;
        if (!File.Exists(path))
        {
            var fresh = new EngineerConfig();
            fresh.Save(path);
            return fresh;
        }
        var config = JsonSerializer.Deserialize<EngineerConfig>(File.ReadAllText(path), Json) ?? new EngineerConfig();
        // The engineer speaks English now; ids 3+ are Kokoro's Chinese voices.
        if (config.Speech.KokoroSpeakerId is < 0 or > 2)
        {
            config = config with { Speech = config.Speech with { KokoroSpeakerId = 0 } };
            config.Save(path);
        }
        // 0.22 s/char was the Chinese speaking rate; English text is ~3x denser per second of speech.
        if (config.Scheduler.SecondsPerChar > 0.15f)
        {
            config = config with { Scheduler = config.Scheduler with { SecondsPerChar = 0.07f } };
            config.Save(path);
        }
        // [0.7, 0.85] was the old default; the second level now equals the tyre limit, so move to the new default.
        if (config.Strategy.TireWearWarnings is [0.7f, 0.85f])
        {
            config = config with { Strategy = config.Strategy with { TireWearWarnings = [0.5f, 0.7f] } };
            config.Save(path);
        }
        return config;
    }

    /// <summary>Editable JSON tree of the config (the settings window edits this, then <see cref="FromJson"/>).</summary>
    public JsonObject ToJsonObject() => JsonSerializer.SerializeToNode(this, Json)!.AsObject();

    public static EngineerConfig FromJson(JsonNode node) => node.Deserialize<EngineerConfig>(Json) ?? new EngineerConfig();

    public void Save(string? path = null) => File.WriteAllText(path ?? AppPaths.Config, JsonSerializer.Serialize(this, Json));

    public string? GetApiKey() => ResolveApiKey(GetSavedApiKey(), Ai.BaseUrl);

    /// <summary>
    /// The env var AI_GATEWAY_API_KEY wins for the Vercel AI Gateway, and stands in when no key is saved;
    /// a key saved for another provider is not overridden by it.
    /// </summary>
    public static string? ResolveApiKey(string? savedKey, string baseUrl)
    {
        var env = Environment.GetEnvironmentVariable("AI_GATEWAY_API_KEY");
        if (!string.IsNullOrWhiteSpace(env) && (string.IsNullOrWhiteSpace(savedKey) || baseUrl.Contains("ai-gateway.vercel.sh", StringComparison.OrdinalIgnoreCase)))
            return env;
        return string.IsNullOrWhiteSpace(savedKey) ? null : savedKey;
    }

    /// <summary>
    /// Key for the online voice (AI Gateway speech): AI_GATEWAY_API_KEY, else the saved AI key when the coach uses the same host.
    /// </summary>
    public string? GetSpeechApiKey() => ResolveSpeechApiKey(GetSavedApiKey(), Ai.BaseUrl, Speech.OnlineBaseUrl);

    public static string? ResolveSpeechApiKey(string? savedKey, string aiBaseUrl, string speechBaseUrl)
    {
        var env = Environment.GetEnvironmentVariable("AI_GATEWAY_API_KEY");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        return !string.IsNullOrWhiteSpace(savedKey) && SameHost(aiBaseUrl, speechBaseUrl) ? savedKey : null;
    }

    private static bool SameHost(string a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var ua) && Uri.TryCreate(string.IsNullOrWhiteSpace(b) ? GatewaySpeechClient.DefaultBaseUrl : b, UriKind.Absolute, out var ub)
        && string.Equals(ua.Host, ub.Host, StringComparison.OrdinalIgnoreCase);

    public static bool ApiKeyFromEnvironment => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AI_GATEWAY_API_KEY"));

    /// <summary>The saved (DPAPI) key only, ignoring the environment override.</summary>
    public string? GetSavedApiKey()
    {
        if (string.IsNullOrEmpty(AiApiKeyProtected) || !OperatingSystem.IsWindows()) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(AiApiKeyProtected), null, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public EngineerConfig WithApiKey(string key)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI needs Windows.");
        var blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, DataProtectionScope.CurrentUser);
        return this with { AiApiKeyProtected = Convert.ToBase64String(blob) };
    }
}

/// <summary>Tiny append-only daily log file in %LOCALAPPDATA%\RaceEngineer\logs.</summary>
public static class Log
{
    private static readonly Lock Gate = new();
    public static event Action<string>? Written;
    /// <summary>Tests turn this off so they don't write into the real log.</summary>
    public static bool WriteToFile { get; set; } = true;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {message}";
        Written?.Invoke(line);
        if (!WriteToFile) return;
        try
        {
            lock (Gate)
                File.AppendAllText(Path.Combine(AppPaths.Logs, $"{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
        }
        catch (IOException) { }
    }
}
