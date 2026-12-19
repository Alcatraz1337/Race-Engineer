using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using RaceEngineer.Core;
using RaceEngineer.Core.Speech;

namespace RaceEngineer.Tests;

public class GatewaySpeechTests
{
    private sealed class FakeHandler(HttpStatusCode status, string reply) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }

    [Theory]
    [InlineData("", "https://ai-gateway.vercel.sh/v4/ai/speech-model")]
    [InlineData("https://ai-gateway.vercel.sh", "https://ai-gateway.vercel.sh/v4/ai/speech-model")]
    [InlineData("https://ai-gateway.vercel.sh/v1/", "https://ai-gateway.vercel.sh/v4/ai/speech-model")]
    public void Endpoint_from_base_url(string baseUrl, string expected) => Assert.Equal(expected, GatewaySpeechClient.Endpoint(baseUrl));

    [Fact]
    public async Task Sends_gateway_speech_request_and_decodes_audio()
    {
        var audio = new byte[] { 1, 2, 3, 4 };
        var h = new FakeHandler(HttpStatusCode.OK, $$"""{"audio":"{{Convert.ToBase64String(audio)}}","warnings":[]}""");
        var client = new GatewaySpeechClient(new HttpClient(h), "", "vck-test");

        var bytes = await client.SynthesizeAsync("openai/tts-1", "Box this lap.", "onyx", "", 1.1, "mp3", default);

        Assert.Equal(audio, bytes);
        var req = h.Request!;
        Assert.Equal("https://ai-gateway.vercel.sh/v4/ai/speech-model", req.RequestUri!.ToString());
        Assert.Equal("Bearer vck-test", req.Headers.Authorization!.ToString());
        Assert.Equal("openai/tts-1", req.Headers.GetValues("ai-model-id").Single());
        Assert.Equal("4", req.Headers.GetValues("ai-speech-model-specification-version").Single());
        var j = JsonNode.Parse(h.Body)!;
        Assert.Equal("Box this lap.", (string?)j["text"]);
        Assert.Equal("onyx", (string?)j["voice"]);
        Assert.Equal("mp3", (string?)j["outputFormat"]);
        Assert.Equal(1.1, (double)j["speed"]!);
        Assert.Null(j["instructions"]);
    }

    [Fact]
    public async Task Error_status_throws_with_body()
    {
        var h = new FakeHandler(HttpStatusCode.Unauthorized, """{"error":"bad key"}""");
        var client = new GatewaySpeechClient(new HttpClient(h), "", "x");
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.SynthesizeAsync("openai/tts-1", "hi", null, null, 1, "mp3", default));
        Assert.Contains("401", ex.Message);
        Assert.Contains("bad key", ex.Message);
    }

    [Fact]
    public void Speech_key_uses_saved_key_only_for_the_same_host()
    {
        if (EngineerConfig.ApiKeyFromEnvironment) return; // the env var wins on this machine
        Assert.Equal("k", EngineerConfig.ResolveSpeechApiKey("k", "https://ai-gateway.vercel.sh/v1", "https://ai-gateway.vercel.sh"));
        Assert.Null(EngineerConfig.ResolveSpeechApiKey("k", "https://api.openai.com/v1", "https://ai-gateway.vercel.sh"));
        Assert.Null(EngineerConfig.ResolveSpeechApiKey(null, "https://ai-gateway.vercel.sh/v1", ""));
    }
}
