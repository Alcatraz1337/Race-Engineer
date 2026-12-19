using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RaceEngineer.Core.Coaching;

/// <summary>Wire format of the AI endpoint.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AiApiFormat>))]
public enum AiApiFormat
{
    /// <summary>OpenAI-compatible <c>POST /chat/completions</c>: OpenAI, Vercel AI Gateway, OpenRouter, Groq, DeepSeek, Mistral, xAI, Gemini, Ollama, LM Studio, vLLM…</summary>
    ChatCompletions,
    /// <summary>OpenAI Responses API <c>POST /responses</c> (OpenAI, Azure OpenAI v1, OpenRouter, Vercel AI Gateway and other Responses-compatible servers).</summary>
    Responses,
    /// <summary>Anthropic Messages API <c>POST /messages</c> with <c>x-api-key</c>.</summary>
    AnthropicMessages,
}

public sealed record AiProviderPreset(string Id, string Name, string BaseUrl, AiApiFormat Format, bool NeedsKey = true, string? DefaultModel = null);

public static class AiProviders
{
    public const string Custom = "custom";

    public static readonly IReadOnlyList<AiProviderPreset> All =
    [
        new("vercel", "Vercel AI Gateway", "https://ai-gateway.vercel.sh/v1", AiApiFormat.ChatCompletions, DefaultModel: "anthropic/claude-haiku-5.5"),
        new("openai", "OpenAI", "https://api.openai.com/v1", AiApiFormat.Responses),
        new("anthropic", "Anthropic", "https://api.anthropic.com/v1", AiApiFormat.AnthropicMessages),
        new("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", AiApiFormat.ChatCompletions),
        new("gemini", "Google Gemini (OpenAI-compatible)", "https://generativelanguage.googleapis.com/v1beta/openai", AiApiFormat.ChatCompletions),
        new("groq", "Groq", "https://api.groq.com/openai/v1", AiApiFormat.ChatCompletions),
        new("deepseek", "DeepSeek", "https://api.deepseek.com/v1", AiApiFormat.ChatCompletions),
        new("mistral", "Mistral", "https://api.mistral.ai/v1", AiApiFormat.ChatCompletions),
        new("xai", "xAI", "https://api.x.ai/v1", AiApiFormat.ChatCompletions),
        new("ollama", "Ollama (local)", "http://localhost:11434/v1", AiApiFormat.ChatCompletions, NeedsKey: false),
        new("lmstudio", "LM Studio (local)", "http://localhost:1234/v1", AiApiFormat.ChatCompletions, NeedsKey: false),
        new(Custom, "Custom endpoint", "", AiApiFormat.ChatCompletions),
    ];

    public static AiProviderPreset? Find(string? id) => All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}

public sealed record AiModelInfo(string Id, string? DisplayName = null, string? OwnedBy = null)
{
    public override string ToString() => DisplayName is null || DisplayName == Id ? Id : $"{Id}  ({DisplayName})";
}

/// <summary>An endpoint error with the server's own message, for the settings UI and the log.</summary>
public sealed class AiApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>One text completion and model listing over any of the supported <see cref="AiApiFormat"/>s.</summary>
public sealed class AiClient(HttpClient http, AiApiFormat format, string baseUrl, string? apiKey)
{
    public const string AnthropicVersion = "2023-06-01";

    public static AiClient From(HttpClient http, AiSettings s, string? apiKey) => new(http, s.Format, s.BaseUrl, apiKey);

    /// <summary>Base URL without a trailing slash or a pasted endpoint path ("…/v1/chat/completions" → "…/v1").</summary>
    public static string NormalizeBaseUrl(string url)
    {
        var u = (url ?? "").Trim().TrimEnd('/');
        foreach (var suffix in new[] { "/chat/completions", "/responses", "/messages", "/models", "/completions" })
            if (u.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return u[..^suffix.Length];
        return u;
    }

    /// <summary>Local servers (Ollama, LM Studio) usually need no key.</summary>
    public static bool IsLocal(string url) =>
        Uri.TryCreate(NormalizeBaseUrl(url), UriKind.Absolute, out var u) && (u.IsLoopback || u.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase));

    public string Endpoint(string path) => NormalizeBaseUrl(baseUrl) + path;

    public async Task<string> CompleteAsync(string model, string system, string user, int maxTokens, double? temperature, CancellationToken ct)
    {
        var (path, body) = format switch
        {
            AiApiFormat.Responses => ("/responses", new JsonObject
            {
                ["model"] = model,
                ["instructions"] = system,
                ["input"] = user,
                ["max_output_tokens"] = maxTokens,
                ["store"] = false,
            }),
            AiApiFormat.AnthropicMessages => ("/messages", new JsonObject
            {
                ["model"] = model,
                ["system"] = system,
                ["max_tokens"] = maxTokens,
                ["messages"] = new JsonArray { new JsonObject { ["role"] = "user", ["content"] = user } },
            }),
            _ => ("/chat/completions", new JsonObject
            {
                ["model"] = model,
                ["max_tokens"] = maxTokens,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "system", ["content"] = system },
                    new JsonObject { ["role"] = "user", ["content"] = user },
                },
            }),
        };
        if (temperature is { } t) body["temperature"] = t;

        using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint(path))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        Authorize(req);
        using var doc = await SendAsync(req, ct);
        return ExtractText(format, doc.RootElement)
               ?? throw new AiApiException("The reply contained no text.");
    }

    public async Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken ct)
    {
        var models = new Dictionary<string, AiModelInfo>(StringComparer.Ordinal);
        string? after = null;
        for (var page = 0; page < 20; page++)
        {
            var url = Endpoint("/models");
            if (format == AiApiFormat.AnthropicMessages)
                url += after is null ? "?limit=1000" : $"?limit=1000&after_id={Uri.EscapeDataString(after)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            Authorize(req);
            using var doc = await SendAsync(req, ct);
            foreach (var m in ParseModels(doc.RootElement))
                models.TryAdd(m.Id, m);
            var root = doc.RootElement;
            if (format != AiApiFormat.AnthropicMessages || root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("has_more", out var more) || more.ValueKind != JsonValueKind.True
                || !root.TryGetProperty("last_id", out var last) || last.GetString() is not { } lastId)
                break;
            after = lastId;
        }
        return models.Values.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void Authorize(HttpRequestMessage req)
    {
        if (format == AiApiFormat.AnthropicMessages)
        {
            req.Headers.Add("anthropic-version", AnthropicVersion);
            if (!string.IsNullOrWhiteSpace(apiKey)) req.Headers.Add("x-api-key", apiKey.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(apiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        if (!Uri.TryCreate(req.RequestUri?.ToString(), UriKind.Absolute, out _))
            throw new AiApiException("Base URL is not a valid absolute URL.");
        using var resp = await http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new AiApiException($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}: {ErrorMessage(text)}", resp.StatusCode);
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new AiApiException($"Not a JSON reply (wrong base URL?): {Shorten(text)}");
        }
    }

    /// <summary>The text of a completion in any of the three formats; null when there is none.</summary>
    public static string? ExtractText(AiApiFormat format, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        switch (format)
        {
            case AiApiFormat.Responses:
                if (root.TryGetProperty("output_text", out var ot) && ot.ValueKind == JsonValueKind.String) return ot.GetString();
                if (root.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array)
                {
                    var sb = new StringBuilder();
                    foreach (var item in output.EnumerateArray())
                        if (Str(item, "type") == "message" && item.TryGetProperty("content", out var parts) && parts.ValueKind == JsonValueKind.Array)
                            foreach (var p in parts.EnumerateArray())
                                if (Str(p, "type") is "output_text" or "text" && Str(p, "text") is { } t) sb.Append(t);
                    if (sb.Length > 0) return sb.ToString();
                }
                break;
            case AiApiFormat.AnthropicMessages:
                if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                {
                    var sb = new StringBuilder();
                    foreach (var p in content.EnumerateArray())
                        if (Str(p, "type") == "text" && Str(p, "text") is { } t) sb.Append(t);
                    if (sb.Length > 0) return sb.ToString();
                }
                break;
            default:
                if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0
                    && choices[0].TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var c))
                {
                    if (c.ValueKind == JsonValueKind.String) return c.GetString();
                    if (c.ValueKind == JsonValueKind.Array)
                        return string.Concat(c.EnumerateArray().Select(p => Str(p, "text") ?? ""));
                }
                break;
        }
        return null;
    }

    /// <summary>Model lists: OpenAI/Anthropic <c>{"data":[{"id"}]}</c>, Gemini/Ollama-style <c>{"models":[{"name"}]}</c>, or a bare array.</summary>
    public static IEnumerable<AiModelInfo> ParseModels(JsonElement root)
    {
        var list = root.ValueKind switch
        {
            JsonValueKind.Array => root,
            JsonValueKind.Object when root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array => d,
            JsonValueKind.Object when root.TryGetProperty("models", out var m) && m.ValueKind == JsonValueKind.Array => m,
            _ => default,
        };
        if (list.ValueKind != JsonValueKind.Array) yield break;
        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } s)
            {
                yield return new AiModelInfo(s);
                continue;
            }
            var id = Str(e, "id") ?? Str(e, "name") ?? Str(e, "model");
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (id.StartsWith("models/", StringComparison.Ordinal)) id = id["models/".Length..];
            var name = Str(e, "display_name") ?? Str(e, "displayName") ?? Str(e, "name");
            if (name is not null && (name == id || name == "models/" + id)) name = null;
            yield return new AiModelInfo(id, name, Str(e, "owned_by"));
        }
    }

    private static string ErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String) return err.GetString() ?? "";
                if (err.ValueKind == JsonValueKind.Object && Str(err, "message") is { } m) return m;
            }
            if (r.ValueKind == JsonValueKind.Object && Str(r, "message") is { } m2) return m2;
            if (r.ValueKind == JsonValueKind.Array && r.GetArrayLength() > 0) return ErrorMessage(r[0].GetRawText());
        }
        catch (JsonException) { }
        return Shorten(body);
    }

    private static string Shorten(string s)
    {
        s = s.ReplaceLineEndings(" ").Trim();
        return s.Length <= 200 ? s : s[..200] + "…";
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
