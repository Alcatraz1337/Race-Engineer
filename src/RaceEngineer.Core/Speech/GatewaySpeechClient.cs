using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace RaceEngineer.Core.Speech;

/// <summary>
/// Vercel AI Gateway speech endpoint (<c>POST /v4/ai/speech-model</c>, model in the <c>ai-model-id</c> header).
/// Returns the encoded audio bytes (MP3 or WAV, whatever the model sends back).
/// </summary>
public sealed class GatewaySpeechClient(HttpClient http, string baseUrl, string? apiKey)
{
    public const string DefaultBaseUrl = "https://ai-gateway.vercel.sh";

    public static string Endpoint(string baseUrl)
    {
        var b = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl).Trim().TrimEnd('/');
        // Accept the chat base URL ("…/v1") too.
        if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) b = b[..^3];
        return b + "/v4/ai/speech-model";
    }

    public async Task<byte[]> SynthesizeAsync(string model, string text, string? voice, string? instructions, double speed,
        string outputFormat, CancellationToken ct)
    {
        var body = new JsonObject { ["text"] = text, ["outputFormat"] = outputFormat };
        if (!string.IsNullOrWhiteSpace(voice)) body["voice"] = voice.Trim();
        if (!string.IsNullOrWhiteSpace(instructions)) body["instructions"] = instructions.Trim();
        if (Math.Abs(speed - 1) > 0.001) body["speed"] = Math.Round(speed, 2);

        using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint(baseUrl))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(apiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Headers.Add("ai-gateway-protocol-version", "0.0.1");
        req.Headers.Add("ai-speech-model-specification-version", "4");
        req.Headers.Add("ai-model-id", model.Trim());

        using var resp = await http.SendAsync(req, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Speech request failed ({(int)resp.StatusCode}): {Trim(json)}", null, resp.StatusCode);
        var audio = (string?)JsonNode.Parse(json)?["audio"];
        if (string.IsNullOrEmpty(audio)) throw new InvalidDataException($"Speech reply had no audio: {Trim(json)}");
        return Convert.FromBase64String(audio);
    }

    private static string Trim(string s) => s.Length > 300 ? s[..300] + "…" : s;
}
