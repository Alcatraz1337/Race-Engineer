using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using RaceEngineer.Core.Analysis;

namespace RaceEngineer.Core.Coaching;

public sealed record CoachAdvice(string Text, string Source);

public interface ICoach
{
    Task<CoachAdvice?> AdviseAsync(LapReport report, CancellationToken ct);
}

/// <summary>Compact JSON of a lap for the AI: only the costliest corners, rounded numbers.</summary>
public static class CoachInput
{
    public const int MaxCorners = 3;

    public static JsonObject Build(LapReport r)
    {
        var o = new JsonObject
        {
            ["lap"] = r.LapNumber,
            ["lapTime"] = SpeechText.LapTime(r.LapTime),
            ["newPersonalBest"] = r.IsNewPersonalBest,
            ["tiedPersonalBest"] = r.TiedPersonalBest,
            ["raceStartLap"] = r.Kind == Laps.LapKind.StandingStart,
        };
        if (r.VsBest is { } b) o["vsBest"] = Comparison(b);
        // When the previous lap is the PB, the two comparisons are identical: send one.
        if (r.VsPrevious is { } p && !(r.VsBest is { } b2 && b2.ReferenceLapNumber == p.ReferenceLapNumber && b2.ReferenceLapTime == p.ReferenceLapTime))
            o["vsPrevious"] = Comparison(p);
        return o;
    }

    public static IEnumerable<CornerComparison> TopLosses(LapComparison c) =>
        c.WorstFirst.Where(x => x.TimeDelta >= 0.03f).Take(MaxCorners);

    private static JsonObject Comparison(LapComparison c)
    {
        var corners = new JsonArray();
        foreach (var x in TopLosses(c))
        {
            var j = new JsonObject
            {
                ["corner"] = x.Name,
                ["timeLost"] = Math.Round(x.TimeDelta, 2),
                ["minSpeedKmh"] = Math.Round(x.MinSpeedDelta, 0),
            };
            if (x.BrakePointDelta is { } bp) j["brakePointM"] = Math.Round(bp, 0);
            if (x.ThrottlePointDelta is { } tp) j["fullThrottleM"] = Math.Round(tp, 0);
            corners.Add(j);
        }
        return new JsonObject { ["delta"] = Math.Round(c.Delta, 2), ["corners"] = corners };
    }
}

/// <summary>Deterministic template coach: the fallback when the AI is slow, offline or makes things up.</summary>
public sealed class RuleCoach : ICoach
{
    public Task<CoachAdvice?> AdviseAsync(LapReport r, CancellationToken ct) =>
        Task.FromResult<CoachAdvice?>(new CoachAdvice(Advise(r), "rule"));

    public static string Advise(LapReport r)
    {
        var t = SpeechText.LapTime(r.LapTime);
        if (r.IsNewPersonalBest && r.VsBest is { } vb)
        {
            var tip = CoachInput.TopLosses(vb).FirstOrDefault(c => Diagnose(c) != Cause.None);
            return tip is null
                ? $"New best, {t}, {SpeechText.Gap(vb.Delta)} quicker. Keep that rhythm."
                : $"New best, {t}, {SpeechText.Gap(vb.Delta)} quicker. {tip.Name}: {Action(tip)}.";
        }
        if (r.TiedPersonalBest)
            return $"{t}, matched your best. Hold that.";
        if (r.IsFirstReference)
            return $"{t}, saved as reference. Comparing from next lap.";

        var cmp = r.Primary;
        if (cmp is null)
            return $"{t}. Comparing from next lap.";

        var refName = r.VsBest is not null ? "your best" : "last lap";
        var delta = cmp.Delta >= 0 ? $"{SpeechText.Gap(cmp.Delta)} off {refName}" : $"{SpeechText.Gap(cmp.Delta)} quicker than {refName}";
        var worst = CoachInput.TopLosses(cmp).FirstOrDefault(c => c.TimeDelta >= 0.05f);
        if (worst is null)
            return $"{t}, {delta}, nothing big in the corners.";
        return $"{t}, {delta}. Lost it into {worst.Name}, {Problem(worst)}.";
    }

    private enum Cause { None, EarlyBrake, LateBrakeSlowApex, SlowApex, LateThrottle }

    /// <summary>The biggest of the measurable mistakes, scaled so ~1.0 means "clearly worth mentioning".</summary>
    private static Cause Diagnose(CornerComparison c)
    {
        var scores = new List<(Cause cause, float score)>
        {
            (Cause.EarlyBrake, MathF.Max(0, -(c.BrakePointDelta ?? 0)) / 8f),
            (Cause.LateBrakeSlowApex, c.BrakePointDelta is >= 5f ? MathF.Max(0, -c.MinSpeedDelta) / 3f : 0),
            (Cause.SlowApex, MathF.Max(0, -c.MinSpeedDelta) / 3.5f),
            (Cause.LateThrottle, MathF.Max(0, c.ThrottlePointDelta ?? 0) / 12f),
        };
        var best = scores.MaxBy(x => x.score);
        return best.score >= 0.6f ? best.cause : Cause.None;
    }

    /// <summary>What went wrong, with the fix.</summary>
    private static string Problem(CornerComparison c) => Diagnose(c) switch
    {
        Cause.EarlyBrake => $"braked {SpeechText.Meters(c.BrakePointDelta!.Value)} early, brake later",
        Cause.LateBrakeSlowApex => $"braked late, {SpeechText.Kmh(c.MinSpeedDelta)} slow at the apex, brake earlier",
        Cause.SlowApex => $"{SpeechText.Kmh(c.MinSpeedDelta)} slow at the apex, carry more speed",
        Cause.LateThrottle => $"throttle {SpeechText.Meters(c.ThrottlePointDelta!.Value)} late, get on it earlier",
        _ => $"lost {SpeechText.Gap(c.TimeDelta)}",
    };

    /// <summary>Just the fix, for "T3: ...".</summary>
    private static string Action(CornerComparison c) => Diagnose(c) switch
    {
        Cause.EarlyBrake => "brake a bit later",
        Cause.LateBrakeSlowApex => "brake earlier, carry more speed",
        Cause.SlowApex => "carry more apex speed",
        Cause.LateThrottle => "get on the throttle earlier",
        _ => "find a bit more",
    };
}

public sealed record AiSettings
{
    /// <summary>Off = rule-based lines only, no network.</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>Preset id from <see cref="AiProviders"/> (only used to prefill the settings window).</summary>
    public string Provider { get; init; } = "vercel";
    public AiApiFormat Format { get; init; } = AiApiFormat.ChatCompletions;
    public string BaseUrl { get; init; } = "https://ai-gateway.vercel.sh/v1";
    public string Model { get; init; } = "anthropic/claude-haiku-5.5";
    public double TimeoutSeconds { get; init; } = 4;
    public int MaxChars { get; init; } = 140;
    /// <summary>Reasoning models spend part of this on thinking: raise it if replies come back empty.</summary>
    public int MaxOutputTokens { get; init; } = 150;
    /// <summary>Null = don't send (some reasoning models reject a temperature).</summary>
    public double? Temperature { get; init; } = 0.4;
}

/// <summary>Asks the configured AI endpoint (any <see cref="AiApiFormat"/>) and validates the reply against the data.</summary>
public sealed partial class AiCoach(HttpClient http, AiSettings settings, Func<string?> apiKey) : ICoach
{
    public const string SystemPrompt = """
        You are a race team's radio engineer. The driver just finished a lap; give one short line of feedback in English. It will be spoken over the radio.
        Rules:
        - One or two sentences, 20 words at most.
        - Only mention corner ids and numbers that appear in the input JSON. Never invent anything that isn't in the data.
        - Pick the one or two most valuable fixes and give a concrete action, e.g. "brake later", "get on the throttle earlier", "carry more apex speed".
        - Say gaps as "4 tenths", "2 tenths quicker", "1.2s"; copy lapTime exactly; write numbers as digits; write corners as T4.
        - When newPersonalBest is true, praise briefly, then one keep-or-improve tip. When raceStartLap is true it's the start lap; go easy.
        - No filler like "keep it up" or "good job", no pleasantries, don't explain the fields.
        Field meanings: delta = this lap minus the reference lap in seconds (positive = slower); timeLost = seconds lost in that corner; brakePointM = brake point difference, negative = braked earlier than reference;
        minSpeedKmh = apex minimum speed difference, negative = slower than reference; fullThrottleM = full-throttle point difference, positive = later on the throttle than reference.
        vsBest compares with the personal best, vsPrevious with the previous lap; prefer vsBest when present.
        Output only the line to be spoken.
        """;

    public async Task<CoachAdvice?> AdviseAsync(LapReport report, CancellationToken ct)
    {
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.Model))
            return null;
        var key = apiKey();
        if (string.IsNullOrWhiteSpace(key) && !AiClient.IsLocal(settings.BaseUrl))
            return null;
        // Nothing to compare against (first lap on this combo): no facts to ground the AI, the template is enough.
        if (report.Primary is null || report.IsFirstReference)
            return null;

        var input = CoachInput.Build(report);
        var text = await AiClient.From(http, settings, key)
            .CompleteAsync(settings.Model, SystemPrompt, input.ToJsonString(), settings.MaxOutputTokens, settings.Temperature, ct);
        var cleaned = Clean(text);
        var problem = Validate(cleaned, input, settings.MaxChars);
        if (problem is not null)
            throw new InvalidDataException($"AI reply rejected ({problem}): {text}");
        return new CoachAdvice(cleaned!, "ai");
    }

    private static string? Clean(string? text) =>
        text?.Trim().Trim('"', '“', '”').Replace("\n", "").Trim();

    /// <summary>Returns why a reply is unacceptable, or null if it's fine.</summary>
    public static string? Validate(string? text, JsonObject input, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return "empty";
        if (text.Length > maxChars) return "too long";
        if (CjkRegex().IsMatch(text) || !LatinRegex().IsMatch(text)) return "not english";

        var json = input.ToJsonString();
        var corners = CornerRegex().Matches(json).Select(m => m.Value).ToHashSet();
        foreach (Match m in CornerRegex().Matches(text))
            if (!corners.Contains(m.Value))
                return $"unknown corner {m.Value}";

        var allowed = AllowedNumbers(input).ToList();
        var lapTimeDigits = LapTimeDigits(input);
        // Sub-minute times ("52.3s") have no colon but the coach's own lapTime is always copied verbatim.
        foreach (Match m in NumberRegex().Matches(input["lapTime"]?.GetValue<string>() ?? ""))
            lapTimeDigits.Add(m.Value);
        var withoutCorners = CornerRegex().Replace(text, "");
        foreach (Match m in NumberRegex().Matches(withoutCorners))
        {
            if (lapTimeDigits.Contains(m.Value)) continue;
            var x = double.Parse(m.Value, CultureInfo.InvariantCulture);
            if (x <= 3 && x == Math.Floor(x)) continue; // "2 corners", "1 more lap"
            if (!allowed.Any(y => Math.Abs(x - y) <= Math.Max(0.06, 0.15 * y)))
                return $"unsupported number {m.Value}";
        }
        return null;
    }

    /// <summary>Digit groups of every "m:ss.f" string anywhere in the input, plus their 1-decimal and whole-second roundings.</summary>
    private static HashSet<string> LapTimeDigits(JsonNode? node)
    {
        var set = new HashSet<string>();
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o: foreach (var kv in o) Walk(kv.Value); break;
                case JsonArray a: foreach (var item in a) Walk(item); break;
                case JsonValue v when v.TryGetValue<string>(out var s) && LapTimeRegex().IsMatch(s):
                    foreach (Match m in LapTimeRegex().Matches(s))
                        foreach (Match d in NumberRegex().Matches(m.Value))
                        {
                            set.Add(d.Value);
                            if (!d.Value.Contains('.')) continue;
                            var x = double.Parse(d.Value, CultureInfo.InvariantCulture);
                            set.Add(Math.Round(x, 1).ToString("0.0", CultureInfo.InvariantCulture));
                            set.Add(Math.Round(x, 0).ToString("0", CultureInfo.InvariantCulture));
                        }
                    break;
            }
        }
        Walk(node);
        return set;
    }

    private static IEnumerable<double> AllowedNumbers(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var kv in o)
                    foreach (var v in AllowedNumbers(kv.Value)) yield return v;
                break;
            case JsonArray a:
                foreach (var item in a)
                    foreach (var v in AllowedNumbers(item)) yield return v;
                break;
            case JsonValue v when (v.TryGetValue<double>(out var d) || v.TryGetValue<int>(out var i) && (d = i) == i
                                   || v.TryGetValue<long>(out var l) && (d = l) == l):
                var abs = Math.Abs(d);
                yield return abs;
                if (abs < 1) yield return Math.Round(abs * 10); // "4 tenths"
                break;
        }
    }

    [GeneratedRegex(@"T\d{1,2}")] private static partial Regex CornerRegex();
    [GeneratedRegex(@"\d+(\.\d+)?")] private static partial Regex NumberRegex();
    [GeneratedRegex(@"\d+:\d{2}(\.\d+)?|\d+\.\d+s\b")] private static partial Regex LapTimeRegex();
    [GeneratedRegex(@"\p{IsCJKUnifiedIdeographs}")] private static partial Regex CjkRegex();
    [GeneratedRegex(@"[A-Za-z]")] private static partial Regex LatinRegex();
}

/// <summary>AI first with a hard timeout; rule template whenever the AI fails, times out or is rejected.</summary>
public sealed class FallbackCoach(ICoach primary, ICoach fallback, TimeSpan timeout, Action<string>? log = null) : ICoach
{
    public async Task<CoachAdvice?> AdviseAsync(LapReport report, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var attempt = primary.AdviseAsync(report, cts.Token);
        // WhenAny so even a primary that ignores cancellation can't hold up the fallback.
        var finished = await Task.WhenAny(attempt, Task.Delay(timeout, ct));
        if (finished != attempt)
        {
            cts.Cancel();
            ObserveLater(attempt);
            log?.Invoke($"AI coach timed out after {timeout.TotalSeconds:0.#}s");
        }
        else
        {
            try
            {
                var advice = await attempt;
                if (advice is not null)
                    return advice;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log?.Invoke($"AI coach failed: {ex.Message}");
            }
        }
        ct.ThrowIfCancellationRequested();
        return await fallback.AdviseAsync(report, ct);
    }

    private static void ObserveLater(Task t) =>
        t.ContinueWith(x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);
}
