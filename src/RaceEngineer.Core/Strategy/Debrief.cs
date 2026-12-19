using System.Text.Json.Nodes;
using RaceEngineer.Core.Coaching;

namespace RaceEngineer.Core.Strategy;

public sealed record Debrief(string Text, string Source);

public interface IDebriefer
{
    Task<Debrief?> WriteAsync(JsonObject input, CancellationToken ct);
}

/// <summary>Deterministic debrief built from <see cref="RaceStrategist.BuildDebriefInput"/>; the fallback for the AI.</summary>
public sealed class RuleDebriefer(StrategySettings s) : IDebriefer
{
    private const float SteadySlope = 0.1f;

    public Task<Debrief?> WriteAsync(JsonObject input, CancellationToken ct)
    {
        var text = Write(input, s.DebriefMaxChars);
        return Task.FromResult<Debrief?>(string.IsNullOrEmpty(text) ? null : new Debrief(text, "rules"));
    }

    public static string Write(JsonObject input, int maxChars)
    {
        var parts = new List<string>();

        if (Int(input["laps"]) is { } laps && Str(input["bestLap"]?["time"]) is { } time && Int(input["bestLap"]?["lap"]) is { } bestLap)
            parts.Add($"{laps} laps, best {time} on lap {bestLap}.");

        if (Num(input["paceSlope"]) is { } slope && input["paceSlope"] is not null)
        {
            if (Math.Abs(slope) < SteadySlope)
                parts.Add("Pace held steady.");
            else if (slope > 0)
                parts.Add(Int(input["fadeSinceLap"]) is { } from
                    ? $"Pace faded {SpeechText.Gap((float)slope)} a lap from lap {from}."
                    : $"Pace faded {SpeechText.Gap((float)slope)} a lap.");
        }

        if (Int(input["position"]?["start"]) is { } start && Int(input["position"]?["end"]) is { } end)
        {
            var line = $"Started P{start}, finished P{end}";
            if (end < start) line += $", gained {start - end}";
            else if (end > start) line += $", lost {end - start}";
            parts.Add(line + ".");
        }

        var lost = Strings(input["mostTimeLost"], "corner");
        if (lost.Count > 0) parts.Add($"Most time lost at {Join(lost)}.");

        var rear = Strings(input["rearSliding"]);
        if (rear.Count > 0) parts.Add($"Rears sliding at {Join(rear)}.");
        var front = Strings(input["frontSliding"]);
        if (front.Count > 0) parts.Add($"Fronts sliding at {Join(front)}.");

        var wet = Strings(input["wet"]);
        if (wet.Count > 0) parts.Add($"Standing water at {Join(wet)}.");

        if (input["bigMoments"] is JsonArray { Count: > 0 } moments && moments[0] is JsonObject first)
        {
            var more = moments.Count > 1 ? $" and {moments.Count - 1} more" : "";
            var at = Str(first["corner"]) is { } c ? $"{c} on lap {Int(first["lap"])}" : $"lap {Int(first["lap"])}";
            parts.Add($"Big moment at {at}{more}.");
        }

        var pits = (input["pitStops"] as JsonArray)?.Select(n => Int(n)).OfType<int>().ToList() ?? [];
        if (pits.Count > 0)
            parts.Add(pits.Count == 1 ? $"Pitted on lap {pits[0]}." : $"Pitted on laps {Join(pits.Select(p => p.ToString()).ToList())}.");

        return Fit(parts, maxChars);
    }

    /// <summary>Whole sentences up to the limit; a lone over-long sentence is cut hard.</summary>
    private static string Fit(List<string> parts, int maxChars)
    {
        var text = "";
        foreach (var p in parts)
        {
            var next = text.Length == 0 ? p : text + " " + p;
            if (next.Length > maxChars) break;
            text = next;
        }
        return text.Length == 0 && parts.Count > 0 ? parts[0][..Math.Min(parts[0].Length, maxChars)] : text;
    }

    private static string Join(List<string> items) => items.Count switch
    {
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };

    private static List<string> Strings(JsonNode? node, string? key = null) =>
        (node as JsonArray)?.Select(n => Str(key is null ? n : n?[key])).OfType<string>().ToList() ?? [];

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static double? Num(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
        && double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;

    private static int? Int(JsonNode? n) => Num(n) is { } d ? (int)Math.Round(d) : null;
}

/// <summary>Asks the configured AI endpoint for a radio-style session debrief and validates it against the input data.</summary>
public sealed class AiDebriefer(HttpClient http, AiSettings ai, StrategySettings s, Func<string?> apiKey) : IDebriefer
{
    public const string SystemPrompt = """
        You are a race team's radio engineer giving the driver a short debrief after the session. It will be shown on screen and may be spoken.
        Rules:
        - Two to four sentences, in English.
        - Only use numbers and corner ids that appear in the input JSON. Never invent anything that isn't in the data.
        - Cover what cost the most time, how the pace and tyres developed over the session, and the finishing position if position is present.
        - Write corners as T4; write numbers as digits; copy lap times exactly as given.
        - No filler, no pleasantries, don't explain the fields.
        Field meanings: bestLap = fastest clean lap; paceSlope = seconds per lap the pace changed (positive = getting slower); fadeSinceLap = lap where the fade started;
        mostTimeLost = corners where the most time was lost against the reference, in seconds; rearSliding/frontSliding = corners with slip; wet = corners with standing water;
        bigMoments = lap and corner of large slides or impacts; pitStops = laps on which the car pitted; position = start and end position.
        Output only the debrief text.
        """;

    public async Task<Debrief?> WriteAsync(JsonObject input, CancellationToken ct)
    {
        if (!ai.Enabled || string.IsNullOrWhiteSpace(ai.Model))
            return null;
        var key = apiKey();
        if (string.IsNullOrWhiteSpace(key) && !AiClient.IsLocal(ai.BaseUrl))
            return null;

        var text = await AiClient.From(http, ai, key)
            .CompleteAsync(ai.Model, SystemPrompt, input.ToJsonString(), Math.Max(ai.MaxOutputTokens, 300), ai.Temperature, ct);
        var cleaned = Clean(text);
        var problem = AiCoach.Validate(cleaned, input, s.DebriefMaxChars);
        if (problem is not null)
            throw new InvalidDataException($"AI debrief rejected ({problem}): {text}");
        return new Debrief(cleaned!, "ai");
    }

    private static string? Clean(string? text) =>
        text is null ? null : string.Join(' ', text.Trim().Trim('"', '“', '”')
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

/// <summary>AI first with a hard timeout; rule debrief whenever the AI fails, times out, is rejected or is unavailable.</summary>
public sealed class FallbackDebriefer(IDebriefer primary, IDebriefer fallback, TimeSpan timeout, Action<string>? log = null) : IDebriefer
{
    public async Task<Debrief?> WriteAsync(JsonObject input, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Task.Run so a primary that throws synchronously is handled like one that faults.
        var attempt = Task.Run(() => primary.WriteAsync(input, cts.Token), CancellationToken.None);
        var finished = await Task.WhenAny(attempt, Task.Delay(timeout, ct));
        if (finished != attempt)
        {
            cts.Cancel();
            ObserveLater(attempt);
            log?.Invoke($"AI debrief timed out after {timeout.TotalSeconds:0.#}s");
        }
        else
        {
            try
            {
                var debrief = await attempt;
                if (debrief is not null)
                    return debrief;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log?.Invoke($"AI debrief failed: {ex.Message}");
            }
        }
        ct.ThrowIfCancellationRequested();
        return await fallback.WriteAsync(input, ct);
    }

    private static void ObserveLater(Task t) =>
        t.ContinueWith(x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);
}
