using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

namespace RaceEngineer.Core.Settings;

public enum FieldKind
{
    Toggle,
    Integer,
    Number,
    /// <summary>Number in [Min, Max] shown as a slider.</summary>
    Slider,
    /// <summary>Number or empty (= automatic).</summary>
    OptionalNumber,
    Text,
    /// <summary>"host:port" or empty.</summary>
    Endpoint,
    Choice,
    Hotkey,
    /// <summary>Comma-separated numbers.</summary>
    NumberList,
    Folder,
    /// <summary>Drawn by the page itself (the AI connection block).</summary>
    Custom,
}

public sealed record Choice(string Value, string Label);

/// <summary>One config value, addressed by its JSON path ("Speech.Volume").</summary>
public sealed record SettingField(string Path, string Label, FieldKind Kind, string? Help = null)
{
    public double Min { get; init; } = double.NegativeInfinity;
    public double Max { get; init; } = double.PositiveInfinity;
    public string? Unit { get; init; }
    /// <summary>Slider display format, e.g. "0%" or "0.00".</summary>
    public string Format { get; init; } = "0.##";
    public IReadOnlyList<Choice>? Choices { get; init; }
    /// <summary>Changing it needs the overlay/HUD windows rebuilt (they read settings once).</summary>
    public bool NeedsWindowRebuild { get; init; }
}

public sealed record SettingsGroup(string Title, IReadOnlyList<SettingField> Fields, string? Help = null);

public sealed record SettingsPage(string Id, string Title, string Subtitle, IReadOnlyList<SettingsGroup> Groups);

/// <summary>
/// The settings menu, declared once. <see cref="Pages"/> covers every config key: anything added to a settings record
/// later and not declared here still shows up under "More" on its section's page (see <see cref="WithUndeclared"/>).
/// </summary>
public static class SettingsSchema
{
    /// <summary>Config keys that are state, not settings.</summary>
    public static readonly IReadOnlySet<string> Hidden = new HashSet<string> { "AiApiKeyProtected", "FirstRunShown" };

    /// <summary>Section name → page id for keys nobody declared yet.</summary>
    private static readonly Dictionary<string, string> SectionPage = new()
    {
        [""] = "general", ["Ai"] = "ai", ["Speech"] = "voice", ["Overlay"] = "overlay", ["Hud"] = "hud",
        ["Strategy"] = "strategy", ["Coach"] = "ai", ["Analysis"] = "analysis", ["Scheduler"] = "timing",
    };

    private static SettingField F(string path, string label, FieldKind kind, string? help = null) => new(path, label, kind, help);

    public static IReadOnlyList<SettingsPage> Pages { get; } = WithUndeclared(
    [
        new("general", "General", "Telemetry input and recording",
        [
            new("Telemetry", [
                F("UdpPort", "UDP port", FieldKind.Integer, "Must match \"Data Out IP Port\" in Forza Motorsport's UDP Race Telemetry settings.") with { Min = 1024, Max = 65535 },
                F("ForwardTo", "Forward packets to", FieldKind.Endpoint, "host:port to pass raw packets on to another tool (e.g. SimHub). Empty = off."),
            ]),
            new("Recording", [
                F("AutoRecord", "Record every session", FieldKind.Toggle, "Keeps raw packets in the recordings folder for replay and tuning (pruned after 30 days / 5 GB)."),
            ]),
        ]),
        new("ai", "AI coach", "Provider, model and how replies are checked",
        [
            new("Connection", [
                F("Ai.Enabled", "Use the AI coach", FieldKind.Toggle, "Off = rule-based lines only, no network."),
                F("Ai.Provider", "Provider", FieldKind.Custom),
                F("Ai.Format", "API format", FieldKind.Custom),
                F("Ai.BaseUrl", "Base URL", FieldKind.Custom),
                F("Ai.Model", "Model", FieldKind.Custom),
            ]),
            new("Replies", [
                F("Ai.TimeoutSeconds", "Timeout", FieldKind.Number, "Slower replies are dropped and the rule-based line is spoken instead.") with { Min = 0.5, Max = 30, Unit = "s" },
                F("Ai.MaxChars", "Max length", FieldKind.Integer, "Longer replies are rejected.") with { Min = 40, Max = 400, Unit = "chars" },
                F("Ai.MaxOutputTokens", "Max output tokens", FieldKind.Integer, "Reasoning models spend part of this thinking: raise it if replies come back empty.") with { Min = 16, Max = 8192 },
                F("Ai.Temperature", "Temperature", FieldKind.OptionalNumber, "Empty = don't send one (some reasoning models reject it).") with { Min = 0, Max = 2 },
            ]),
            new("Coach", [
                F("Coach.Mode", "Coach calls", FieldKind.Choice, "Big mistakes only speaks on a new best, the first reference lap or a big loss in one corner. Off asks for no advice at all (no AI call).") with
                {
                    Choices = [new("on", "On"), new("big", "Big mistakes only"), new("off", "Off")],
                },
                F("Coach.BigLossSeconds", "Big mistake is at least", FieldKind.Number, "Time lost in a single corner, for \"Big mistakes only\".") with { Min = 0.1, Max = 3, Unit = "s" },
            ]),
        ]),
        new("voice", "Voice", "Text-to-speech and the radio sound",
        [
            new("Voice", [
                F("Speech.Enabled", "Speak calls", FieldKind.Toggle),
                F("Speech.Engine", "Engine", FieldKind.Choice, "Kokoro sounds natural and runs on the CPU; the Windows voice needs no download; online voices come from the Vercel AI Gateway and fall back to the local voice when offline.") with
                {
                    Choices = [new("kokoro", "Kokoro (neural, CPU)"), new("windows", "Windows built-in voice"), new("online", "Online (Vercel AI Gateway)")],
                },
                F("Speech.KokoroSpeakerId", "Kokoro voice", FieldKind.Choice) with
                {
                    Choices = [new("0", "Maple (US, female)"), new("1", "Sol (US, female)"), new("2", "Vale (GB, female)")],
                },
                F("Speech.Volume", "Volume", FieldKind.Slider) with { Min = 0, Max = 1, Format = "0%" },
                F("Speech.Speed", "Speaking speed", FieldKind.Slider) with { Min = 0.6, Max = 1.6, Format = "0.00×" },
            ]),
            new("Radio", [
                F("Speech.RadioEffect", "Radio effect", FieldKind.Toggle, "Band-limited, slightly crunchy team-radio sound."),
                F("Speech.RadioBeep", "Radio beeps", FieldKind.Toggle, "Chirp before each call and a click after."),
            ]),
            new("Online voice", [
                F("Speech.OnlineModel", "Model", FieldKind.Choice, "Any AI Gateway speech model id works; edit config.json for one not listed. Uses AI_GATEWAY_API_KEY, or the key saved on the AI page when it points at the gateway.") with
                {
                    Choices =
                    [
                        new("openai/tts-1", "OpenAI TTS-1"),
                        new("openai/tts-1-hd", "OpenAI TTS-1 HD"),
                        new("elevenlabs/eleven-flash-v2.5", "ElevenLabs Flash v2.5 (low latency)"),
                        new("elevenlabs/eleven-v3", "ElevenLabs v3"),
                        new("google/gemini-3.8-flash-tts", "Gemini 3.8 Flash TTS"),
                        new("google/gemini-3.8-flash-lite-tts", "Gemini 3.8 Flash-Lite TTS"),
                        new("microsoft/mai-voice-2.1-flash", "MAI-Voice-2.1 Flash"),
                        new("inworld/inworld-tts-2-flash", "Inworld TTS-2 Flash"),
                        new("mistral/voxtral-mini-tts-3", "Voxtral TTS 3"),
                        new("spacexai/grok-tts", "Grok TTS"),
                        new("fish-audio/s2.1-pro", "Fish Audio S2.1 Pro"),
                    ],
                },
                F("Speech.OnlineVoice", "Voice", FieldKind.Text, "Depends on the model. OpenAI: alloy, ash, echo, fable, nova, onyx, sage, shimmer. Empty = the model's default."),
                F("Speech.OnlineInstructions", "Speaking style", FieldKind.Text, "Optional, for models that take directions, e.g. \"calm, clipped race engineer on team radio\"."),
                F("Speech.OnlineTimeoutSeconds", "Timeout", FieldKind.Number, "Slower replies use the local voice instead.") with { Min = 1, Max = 60, Unit = "s" },
                F("Speech.OnlineBaseUrl", "Gateway URL", FieldKind.Text),
            ]),
            new("Kokoro model", [
                F("Speech.KokoroModelDir", "Model folder", FieldKind.Folder, "Empty = the default folder in the data directory."),
                F("Speech.CpuThreads", "CPU threads", FieldKind.Integer) with { Min = 1, Max = 16 },
                F("Speech.KokoroUnloadAfterSeconds", "Unload when idle after", FieldKind.Integer, "Frees ~300 MB; reloading takes about a second. 0 = keep loaded.") with { Min = 0, Max = 3600, Unit = "s" },
            ]),
        ]),
        new("overlay", "Overlay", "Post-lap summary panel and hotkeys",
        [
            new("Panel", [
                F("Overlay.Enabled", "Show the overlay", FieldKind.Toggle),
                F("Overlay.Layout", "Layout", FieldKind.Choice, "Horizontal is one wide strip; switching to it moves the overlay just above the HUD.") with
                {
                    Choices = [new("vertical", "Vertical panel"), new("horizontal", "Horizontal strip (above the HUD)")],
                    NeedsWindowRebuild = true,
                },
                F("Overlay.Opacity", "Background opacity", FieldKind.Slider, "Text always stays opaque.") with { Min = 0.2, Max = 1, Format = "0%", NeedsWindowRebuild = true },
                F("Overlay.Scale", "Size", FieldKind.Slider) with { Min = 0.6, Max = 2.5, Format = "0.00×", NeedsWindowRebuild = true },
                F("Overlay.Left", "Left", FieldKind.Number, "Easier: switch to interactive mode and drag it.") with { Unit = "px", NeedsWindowRebuild = true },
                F("Overlay.Top", "Top", FieldKind.Number) with { Unit = "px", NeedsWindowRebuild = true },
            ]),
            new("Hotkeys", [
                F("Overlay.ToggleHotkey", "Show / hide overlays", FieldKind.Hotkey, "Click the box and press the new combination.") with { NeedsWindowRebuild = true },
                F("Overlay.InteractHotkey", "Interactive mode", FieldKind.Hotkey, "Drag the overlays, delete the personal best.") with { NeedsWindowRebuild = true },
            ]),
        ]),
        new("hud", "HUD", "Live G meter, shift lights, inputs and tyres",
        [
            new("Window", [
                F("Hud.Enabled", "Show the HUD", FieldKind.Toggle),
                F("Hud.Opacity", "Opacity", FieldKind.Slider) with { Min = 0.2, Max = 1, Format = "0%", NeedsWindowRebuild = true },
                F("Hud.Scale", "Size", FieldKind.Slider) with { Min = 0.5, Max = 2.5, Format = "0.00×", NeedsWindowRebuild = true },
                F("Hud.Left", "Left", FieldKind.OptionalNumber, "Empty = centred near the bottom of the main screen.") with { Unit = "px", NeedsWindowRebuild = true },
                F("Hud.Top", "Top", FieldKind.OptionalNumber) with { Unit = "px", NeedsWindowRebuild = true },
            ]),
            new("Gauges", [
                F("Hud.ShiftAt", "Shift lights flash at", FieldKind.Slider, "Fraction of the rev limit. FM8's limiter is about 95.5%.") with { Min = 0.7, Max = 1, Format = "0.0%", NeedsWindowRebuild = true },
                F("Hud.TraceSeconds", "Input trace length", FieldKind.Number) with { Min = 1, Max = 30, Unit = "s", NeedsWindowRebuild = true },
                F("Hud.TyreCold", "Tyres cold below", FieldKind.Number) with { Min = 0, Max = 200, Unit = "°C", NeedsWindowRebuild = true },
                F("Hud.TyreHot", "Tyres hot above", FieldKind.Number) with { Min = 0, Max = 200, Unit = "°C", NeedsWindowRebuild = true },
            ]),
        ]),
        new("strategy", "Strategy", "Race strategist, fuel and tyre warnings",
        [
            new("Warnings", [
                F("Strategy.FuelLapsWarning", "Fuel warning below", FieldKind.Number) with { Min = 0, Max = 20, Unit = "laps" },
                F("Strategy.FuelAverageLaps", "Fuel average over", FieldKind.Integer, "Laps used to estimate consumption.") with { Min = 1, Max = 10, Unit = "laps" },
                F("Strategy.TireWearWarnings", "Tyre wear warnings at", FieldKind.NumberList, "Comma-separated, 0 = new, 1 = gone. E.g. 0.5, 0.7") with { Min = 0, Max = 1 },
            ]),
            new("Race strategist", [
                F("Strategy.Enabled", "Race strategist", FieldKind.Toggle, "Live strategy calls, radio check, session debrief and the overlay strategy row. Only the lap-end low-fuel warning stays on."),
                F("Strategy.PaceFadeSecondsPerLap", "Pace fade call at", FieldKind.Number) with { Min = 0.05, Max = 2, Unit = "s/lap" },
                F("Strategy.PaceMinLaps", "Laps needed for a pace trend", FieldKind.Integer) with { Min = 3, Max = 20, Unit = "laps" },
                F("Strategy.ConsistencyWindowSeconds", "Consistent when laps within", FieldKind.Number) with { Min = 0.05, Max = 2, Unit = "s" },
                F("Strategy.TyreLimit", "Tyre wear limit", FieldKind.Slider, "Wear level the pit window is planned around.") with { Min = 0.3, Max = 1, Format = "0%" },
                F("Strategy.ProjectionWarnLaps", "Warn when fuel or tyres end within", FieldKind.Integer) with { Min = 1, Max = 20, Unit = "laps" },
                F("Strategy.MistakeLossSeconds", "Mistake counts above", FieldKind.Number) with { Min = 0.05, Max = 5, Unit = "s" },
                F("Strategy.PositionHoldSeconds", "Position change must hold for", FieldKind.Number) with { Min = 0, Max = 30, Unit = "s" },
                F("Strategy.PuddleDepth", "Puddle depth that counts as wet", FieldKind.Number) with { Min = 0, Max = 1 },
                F("Strategy.WetRepeatLaps", "Repeat a wet warning after", FieldKind.Integer) with { Min = 1, Max = 50, Unit = "laps" },
                F("Strategy.RadioCheckHotkey", "Radio check hotkey", FieldKind.Hotkey, "Click the box and press the new combination.") with { NeedsWindowRebuild = true },
                F("Strategy.RaceStartHotkey", "Race start hotkey", FieldKind.Hotkey, "Marks the race start and counts race laps from there.") with { NeedsWindowRebuild = true },
            ]),
            new("Debrief", [
                F("Strategy.DebriefAfterSeconds", "Debrief after a pause of", FieldKind.Integer) with { Min = 30, Max = 3600, Unit = "s" },
                F("Strategy.DebriefMinLaps", "Minimum laps for a debrief", FieldKind.Integer) with { Min = 1, Max = 50, Unit = "laps" },
                F("Strategy.DebriefMaxChars", "Debrief length limit", FieldKind.Integer) with { Min = 100, Max = 2000, Unit = "chars" },
                F("Strategy.DebriefTimeoutSeconds", "AI debrief timeout", FieldKind.Integer) with { Min = 3, Max = 120, Unit = "s" },
            ]),
        ]),
        new("analysis", "Analysis", "Corner detection thresholds (advanced)",
        [
            new("Corner detection", [
                F("Analysis.MinCornerProminenceKmh", "Minimum speed dip", FieldKind.Number, "A corner needs at least this much speed loss with a lift or brake.") with { Min = 1, Max = 50, Unit = "km/h" },
                F("Analysis.MinimumWindowM", "Local-minimum window", FieldKind.Number) with { Min = 5, Max = 200, Unit = "m" },
                F("Analysis.MergeDistanceM", "Merge corners closer than", FieldKind.Number, "Chicanes become one corner.") with { Min = 0, Max = 400, Unit = "m" },
                F("Analysis.MaxBrakeSearchM", "Brake search distance", FieldKind.Number, "How far before the apex braking or lifting is searched.") with { Min = 50, Max = 1000, Unit = "m" },
                F("Analysis.SegmentLeadInM", "Segment lead-in", FieldKind.Number, "Corner time segments start this far before the entry.") with { Min = 0, Max = 400, Unit = "m" },
            ]),
            new("Pedal thresholds", [
                F("Analysis.BrakeOnThreshold", "Brake counts from", FieldKind.Slider) with { Min = 0, Max = 1, Format = "0%" },
                F("Analysis.LiftThreshold", "Lift below", FieldKind.Slider) with { Min = 0, Max = 1, Format = "0%" },
                F("Analysis.FullThrottleThreshold", "Full throttle from", FieldKind.Slider) with { Min = 0, Max = 1, Format = "0%" },
            ]),
        ]),
        new("timing", "Call timing", "When the engineer is allowed to talk (advanced)",
        [
            new("Straights", [
                F("Scheduler.MinThrottle", "Minimum throttle", FieldKind.Slider) with { Min = 0, Max = 1, Format = "0%" },
                F("Scheduler.MaxBrake", "Maximum brake", FieldKind.Slider) with { Min = 0, Max = 1, Format = "0%" },
                F("Scheduler.SafetyMarginM", "Room before next braking point", FieldKind.Number) with { Min = 0, Max = 500, Unit = "m" },
                F("Scheduler.SustainWithoutMapS", "Hold time without a corner map", FieldKind.Number) with { Min = 0, Max = 10, Unit = "s" },
            ]),
            new("Speech length and pauses", [
                F("Scheduler.SecondsPerChar", "Speech per character", FieldKind.Number, "Used to estimate how long a call takes to say.") with { Min = 0.01, Max = 0.3, Unit = "s" },
                F("Scheduler.IdleAfterS", "Paused after no telemetry for", FieldKind.Number, "In menus or paused it is always safe to talk.") with { Min = 0.5, Max = 30, Unit = "s" },
                F("Scheduler.ParkedBelowKmh", "Parked below", FieldKind.Number) with { Min = 0, Max = 50, Unit = "km/h" },
            ]),
        ]),
    ]);

    /// <summary>Every leaf config key, as a JSON path, from the config record types.</summary>
    public static IEnumerable<string> AllPaths()
    {
        foreach (var p in typeof(EngineerConfig).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (Hidden.Contains(p.Name)) continue;
            if (IsSection(p.PropertyType))
                foreach (var c in p.PropertyType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    yield return $"{p.Name}.{c.Name}";
            else
                yield return p.Name;
        }
    }

    private static bool IsSection(Type t) => t.IsClass && t != typeof(string) && !t.IsArray;

    private static IReadOnlyList<SettingsPage> WithUndeclared(List<SettingsPage> pages)
    {
        var declared = pages.SelectMany(p => p.Groups).SelectMany(g => g.Fields).Select(f => f.Path).ToHashSet();
        var extra = AllPaths().Where(p => !declared.Contains(p))
            .GroupBy(p => p.Contains('.') ? p[..p.IndexOf('.')] : "");
        foreach (var section in extra)
        {
            var pageId = SectionPage.GetValueOrDefault(section.Key, "general");
            var fields = section.Select(path => F(path, Humanize(path[(path.LastIndexOf('.') + 1)..]), GuessKind(path))).ToList();
            var i = pages.FindIndex(p => p.Id == pageId);
            if (i < 0) continue;
            pages[i] = pages[i] with { Groups = [.. pages[i].Groups, new SettingsGroup("More", fields)] };
        }
        return pages;
    }

    private static FieldKind GuessKind(string path)
    {
        var t = PropertyType(path);
        var u = t is null ? null : Nullable.GetUnderlyingType(t);
        return (u ?? t) switch
        {
            { } x when x == typeof(bool) => FieldKind.Toggle,
            { } x when x == typeof(int) || x == typeof(long) => FieldKind.Integer,
            { } x when x == typeof(float) || x == typeof(double) => u is null ? FieldKind.Number : FieldKind.OptionalNumber,
            { IsArray: true } => FieldKind.NumberList,
            { IsEnum: true } => FieldKind.Text,
            _ => FieldKind.Text,
        };
    }

    public static Type? PropertyType(string path)
    {
        Type? t = typeof(EngineerConfig);
        foreach (var part in path.Split('.'))
            t = t?.GetProperty(part)?.PropertyType;
        return t;
    }

    private static string Humanize(string name)
    {
        var chars = new List<char>();
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1])) chars.Add(' ');
            chars.Add(i == 0 ? name[i] : char.ToLowerInvariant(name[i]));
        }
        return new string([.. chars]);
    }

    // ---- Reading and writing values in a config JSON tree ----

    public static JsonNode? Get(JsonObject root, string path)
    {
        JsonNode? n = root;
        foreach (var part in path.Split('.'))
            n = n is JsonObject o ? o[part] : null;
        return n;
    }

    public static void Set(JsonObject root, string path, JsonNode? value)
    {
        var parts = path.Split('.');
        var o = root;
        foreach (var part in parts[..^1])
        {
            if (o[part] is not JsonObject child)
                o[part] = child = new JsonObject();
            o = child;
        }
        o[parts[^1]] = value;
    }

    /// <summary>Why a typed value is invalid for the field, or null when it's fine. Turns text into the JSON value to store.</summary>
    public static string? Parse(SettingField f, string text, out JsonNode? value)
    {
        value = null;
        text = text.Trim();
        var inv = CultureInfo.InvariantCulture;
        switch (f.Kind)
        {
            case FieldKind.Integer:
                if (!int.TryParse(text, NumberStyles.Integer, inv, out var i)) return "Whole number needed";
                if (i < f.Min || i > f.Max) return $"Between {f.Min} and {f.Max}";
                value = i;
                return null;
            case FieldKind.Number or FieldKind.Slider or FieldKind.OptionalNumber:
                if (f.Kind == FieldKind.OptionalNumber && text.Length == 0) return null;
                if (!double.TryParse(text, NumberStyles.Float, inv, out var d)) return "Number needed";
                if (d < f.Min || d > f.Max) return $"Between {f.Min} and {f.Max}";
                value = d;
                return null;
            case FieldKind.NumberList:
                var list = new JsonArray();
                foreach (var part in text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!double.TryParse(part, NumberStyles.Float, inv, out var x)) return $"\"{part}\" is not a number";
                    if (x < f.Min || x > f.Max) return $"Each between {f.Min} and {f.Max}";
                    list.Add(x);
                }
                value = list;
                return null;
            case FieldKind.Endpoint:
                if (text.Length == 0) return null;
                if (!IPEndPoint.TryParse(text, out var ep) || ep.Port == 0) return "Use IP:port, e.g. 127.0.0.1:5301";
                value = text;
                return null;
            case FieldKind.Choice when PropertyType(f.Path) == typeof(int):
                if (!int.TryParse(text, NumberStyles.Integer, inv, out var ci)) return "Pick a value";
                value = ci;
                return null;
            default:
                value = text;
                return null;
        }
    }

    /// <summary>A stored value as editable text.</summary>
    public static string Format(SettingField f, JsonNode? node) => node switch
    {
        null => "",
        JsonArray a => string.Join(", ", a.Select(x => x is JsonValue v && v.TryGetValue<double>(out var d) ? d.ToString("0.###", CultureInfo.InvariantCulture) : x?.ToString())),
        JsonValue v when v.TryGetValue<double>(out var d) && f.Kind != FieldKind.Text => d.ToString(f.Kind == FieldKind.Integer ? "0" : "0.####", CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => node.ToJsonString(),
    };
}
