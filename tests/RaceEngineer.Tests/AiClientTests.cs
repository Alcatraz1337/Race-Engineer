using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RaceEngineer.Core;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Settings;

namespace RaceEngineer.Tests;

public class AiClientTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, string, (HttpStatusCode, string)> reply) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request, body));
            var (status, json) = reply(request, body);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static (AiClient client, FakeHandler handler) Make(AiApiFormat format, string reply, string baseUrl = "https://api.example.com/v1", string? key = "sk-test")
    {
        var h = new FakeHandler((_, _) => (HttpStatusCode.OK, reply));
        return (new AiClient(new HttpClient(h), format, baseUrl, key), h);
    }

    [Fact]
    public async Task Chat_completions_request_and_reply()
    {
        var (c, h) = Make(AiApiFormat.ChatCompletions, """{"choices":[{"message":{"role":"assistant","content":"Brake later into T3."}}]}""");
        var text = await c.CompleteAsync("m1", "sys", "usr", 150, 0.4, default);
        Assert.Equal("Brake later into T3.", text);
        var (req, body) = h.Calls.Single();
        Assert.Equal("https://api.example.com/v1/chat/completions", req.RequestUri!.ToString());
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        var j = JsonNode.Parse(body)!;
        Assert.Equal("m1", (string?)j["model"]);
        Assert.Equal("system", (string?)j["messages"]![0]!["role"]);
        Assert.Equal(150, (int)j["max_tokens"]!);
        Assert.Equal(0.4, (double)j["temperature"]!);
    }

    [Fact]
    public async Task Responses_request_and_reply()
    {
        var (c, h) = Make(AiApiFormat.Responses, """
            {"output":[{"type":"reasoning","summary":[]},{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Carry more speed through T2."}]}]}
            """);
        var text = await c.CompleteAsync("gpt-x", "sys", "usr", 200, null, default);
        Assert.Equal("Carry more speed through T2.", text);
        var (req, body) = h.Calls.Single();
        Assert.EndsWith("/v1/responses", req.RequestUri!.ToString());
        var j = JsonNode.Parse(body)!;
        Assert.Equal("sys", (string?)j["instructions"]);
        Assert.Equal("usr", (string?)j["input"]);
        Assert.Equal(200, (int)j["max_output_tokens"]!);
        Assert.Null(j["temperature"]);
    }

    [Fact]
    public async Task Anthropic_messages_request_and_reply()
    {
        var (c, h) = Make(AiApiFormat.AnthropicMessages, """{"content":[{"type":"text","text":"T4: brake later."}],"stop_reason":"end_turn"}""",
            "https://api.anthropic.com/v1");
        var text = await c.CompleteAsync("claude-x", "sys", "usr", 100, 0.2, default);
        Assert.Equal("T4: brake later.", text);
        var (req, body) = h.Calls.Single();
        Assert.Equal("https://api.anthropic.com/v1/messages", req.RequestUri!.ToString());
        Assert.Equal("sk-test", req.Headers.GetValues("x-api-key").Single());
        Assert.Equal(AiClient.AnthropicVersion, req.Headers.GetValues("anthropic-version").Single());
        Assert.Null(req.Headers.Authorization);
        Assert.Equal("sys", (string?)JsonNode.Parse(body)!["system"]);
    }

    [Fact]
    public async Task Error_reply_carries_server_message()
    {
        var h = new FakeHandler((_, _) => (HttpStatusCode.Unauthorized, """{"error":{"message":"Invalid API key","type":"auth"}}"""));
        var c = new AiClient(new HttpClient(h), AiApiFormat.ChatCompletions, "https://x/v1", "bad");
        var ex = await Assert.ThrowsAsync<AiApiException>(() => c.ListModelsAsync(default));
        Assert.Contains("401", ex.Message);
        Assert.Contains("Invalid API key", ex.Message);
    }

    [Fact]
    public async Task Lists_openai_style_models_sorted()
    {
        var (c, h) = Make(AiApiFormat.ChatCompletions, """{"object":"list","data":[{"id":"zeta","owned_by":"a"},{"id":"Alpha"},{"id":"beta"}]}""");
        var models = await c.ListModelsAsync(default);
        Assert.Equal(["Alpha", "beta", "zeta"], models.Select(m => m.Id));
        Assert.Equal("https://api.example.com/v1/models", h.Calls.Single().Request.RequestUri!.ToString());
    }

    [Fact]
    public async Task Lists_anthropic_models_across_pages()
    {
        var h = new FakeHandler((req, _) => req.RequestUri!.Query.Contains("after_id=b")
            ? (HttpStatusCode.OK, """{"data":[{"id":"c","display_name":"C"}],"has_more":false,"last_id":"c"}""")
            : (HttpStatusCode.OK, """{"data":[{"id":"a","display_name":"Model A"},{"id":"b","display_name":"B"}],"has_more":true,"last_id":"b"}"""));
        var c = new AiClient(new HttpClient(h), AiApiFormat.AnthropicMessages, "https://api.anthropic.com/v1", "k");
        var models = await c.ListModelsAsync(default);
        Assert.Equal(["a", "b", "c"], models.Select(m => m.Id));
        Assert.Equal("Model A", models[0].DisplayName);
        Assert.Equal(2, h.Calls.Count);
    }

    [Fact]
    public void Parses_gemini_and_bare_model_lists()
    {
        using var g = JsonDocument.Parse("""{"models":[{"name":"models/gemini-x","displayName":"Gemini X"}]}""");
        var m = AiClient.ParseModels(g.RootElement).Single();
        Assert.Equal("gemini-x", m.Id);
        Assert.Equal("Gemini X", m.DisplayName);
        using var bare = JsonDocument.Parse("""["a","b"]""");
        Assert.Equal(["a", "b"], AiClient.ParseModels(bare.RootElement).Select(x => x.Id));
    }

    [Theory]
    [InlineData("https://api.openai.com/v1/", "https://api.openai.com/v1")]
    [InlineData("https://api.openai.com/v1/chat/completions", "https://api.openai.com/v1")]
    [InlineData(" https://api.openai.com/v1/responses ", "https://api.openai.com/v1")]
    [InlineData("https://api.anthropic.com/v1/messages", "https://api.anthropic.com/v1")]
    public void Normalizes_pasted_endpoints(string input, string expected) => Assert.Equal(expected, AiClient.NormalizeBaseUrl(input));

    [Fact]
    public void Local_servers_need_no_key()
    {
        Assert.True(AiClient.IsLocal("http://localhost:11434/v1"));
        Assert.True(AiClient.IsLocal("http://127.0.0.1:1234/v1"));
        Assert.False(AiClient.IsLocal("https://api.openai.com/v1"));
    }

    [Fact]
    public async Task Coach_skips_network_when_disabled()
    {
        var h = new FakeHandler((_, _) => (HttpStatusCode.OK, "{}"));
        var coach = new AiCoach(new HttpClient(h), new AiSettings { Enabled = false }, () => "key");
        Assert.Null(await coach.AdviseAsync(null!, default));
        Assert.Empty(h.Calls);
    }
}

public class SettingsSchemaTests
{
    private static IEnumerable<SettingField> AllFields => SettingsSchema.Pages.SelectMany(p => p.Groups).SelectMany(g => g.Fields);

    [Fact]
    public void Every_config_key_is_in_the_menu()
    {
        var shown = AllFields.Select(f => f.Path).ToHashSet();
        var missing = SettingsSchema.AllPaths().Where(p => !shown.Contains(p)).ToList();
        Assert.Empty(missing);
        Assert.DoesNotContain("AiApiKeyProtected", shown);
    }

    [Fact]
    public void Every_declared_path_exists_and_is_unique()
    {
        var all = SettingsSchema.AllPaths().ToHashSet();
        var paths = AllFields.Select(f => f.Path).ToList();
        Assert.All(paths, p => Assert.Contains(p, all));
        Assert.Equal(paths.Count, paths.Distinct().Count());
    }

    [Fact]
    public void Undeclared_keys_land_under_more()
    {
        // Every key is declared today; the fallback group must not appear.
        Assert.DoesNotContain(SettingsSchema.Pages.SelectMany(p => p.Groups), g => g.Title == "More");
    }

    [Fact]
    public void Defaults_are_within_declared_ranges()
    {
        var root = new EngineerConfig().ToJsonObject();
        foreach (var f in AllFields.Where(f => f.Kind is FieldKind.Integer or FieldKind.Number or FieldKind.Slider or FieldKind.OptionalNumber or FieldKind.NumberList))
        {
            var text = SettingsSchema.Format(f, SettingsSchema.Get(root, f.Path));
            Assert.True(SettingsSchema.Parse(f, text, out _) is null, $"{f.Path} default '{text}' fails its own validation");
        }
    }

    [Fact]
    public void Edited_tree_round_trips_into_config()
    {
        var root = new EngineerConfig().ToJsonObject();
        var fields = AllFields.ToDictionary(f => f.Path);
        Assert.Null(SettingsSchema.Parse(fields["Speech.Volume"], "0.5", out var vol));
        SettingsSchema.Set(root, "Speech.Volume", vol);
        Assert.Null(SettingsSchema.Parse(fields["Speech.KokoroSpeakerId"], "2", out var spk));
        SettingsSchema.Set(root, "Speech.KokoroSpeakerId", spk);
        Assert.Null(SettingsSchema.Parse(fields["Strategy.TireWearWarnings"], "0.6, 0.9", out var wear));
        SettingsSchema.Set(root, "Strategy.TireWearWarnings", wear);
        SettingsSchema.Parse(fields["Hud.Left"], "", out var left);
        SettingsSchema.Set(root, "Hud.Left", left);
        SettingsSchema.Set(root, "Ai.Format", "Responses");
        SettingsSchema.Parse(fields["Ai.Temperature"], "", out var temp);
        SettingsSchema.Set(root, "Ai.Temperature", temp);

        var c = EngineerConfig.FromJson(root);
        Assert.Equal(0.5f, c.Speech.Volume);
        Assert.Equal(2, c.Speech.KokoroSpeakerId);
        Assert.Equal([0.6f, 0.9f], c.Strategy.TireWearWarnings);
        Assert.Null(c.Hud.Left);
        Assert.Equal(AiApiFormat.Responses, c.Ai.Format);
        Assert.Null(c.Ai.Temperature);
    }

    [Theory]
    [InlineData("UdpPort", "80")]
    [InlineData("UdpPort", "abc")]
    [InlineData("ForwardTo", "localhost")]
    [InlineData("Strategy.TireWearWarnings", "0.5, 2")]
    public void Rejects_bad_values(string path, string text) =>
        Assert.NotNull(SettingsSchema.Parse(AllFields.Single(f => f.Path == path), text, out _));

    [Fact]
    public void Format_is_saved_as_text()
    {
        var path = Path.Combine(Path.GetTempPath(), $"re-cfg-{Guid.NewGuid():N}.json");
        new EngineerConfig { Ai = new AiSettings { Format = AiApiFormat.AnthropicMessages } }.Save(path);
        Assert.Contains("\"Format\": \"AnthropicMessages\"", File.ReadAllText(path));
        Assert.Equal(AiApiFormat.AnthropicMessages, EngineerConfig.Load(path).Ai.Format);
        File.Delete(path);
    }
}
