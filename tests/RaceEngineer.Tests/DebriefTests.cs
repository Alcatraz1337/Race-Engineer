using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Strategy;

namespace RaceEngineer.Tests;

public class DebriefTests
{
    private sealed class StubDebriefer(Func<Task<Debrief?>> run) : IDebriefer
    {
        public Task<Debrief?> WriteAsync(JsonObject input, CancellationToken ct) => run();
    }

    private sealed class FakeHandler(string reply) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") });
        }
    }

    private static JsonObject FullInput() => new()
    {
        ["laps"] = 12,
        ["cleanLaps"] = 10,
        ["bestLap"] = new JsonObject { ["lap"] = 7, ["time"] = "1:48.312" },
        ["lapTimes"] = new JsonArray("1:49.9", "1:48.312"),
        ["paceSlope"] = 0.31,
        ["fadeSinceLap"] = 6,
        ["pitStops"] = new JsonArray(),
        ["position"] = new JsonObject { ["start"] = 6, ["end"] = 4 },
        ["positionChanges"] = new JsonArray(),
        ["mostTimeLost"] = new JsonArray(
            new JsonObject { ["corner"] = "T3", ["timeLost"] = 1.2 },
            new JsonObject { ["corner"] = "T8", ["timeLost"] = 0.7 }),
        ["rearSliding"] = new JsonArray("T8"),
        ["frontSliding"] = new JsonArray(),
        ["kerbs"] = new JsonArray(),
        ["wet"] = new JsonArray(),
        ["bigMoments"] = new JsonArray(),
        ["fuelPerLap"] = 2.1,
        ["raceLaps"] = null,
    };

    [Fact]
    public async Task Rule_debrief_reads_input()
    {
        var input = FullInput();
        input["wet"] = new JsonArray("T5");
        input["bigMoments"] = new JsonArray(
            new JsonObject { ["lap"] = 9, ["corner"] = "T6" },
            new JsonObject { ["lap"] = 10, ["corner"] = "T2" });
        input["pitStops"] = new JsonArray(12, 25);

        var d = await new RuleDebriefer(new StrategySettings()).WriteAsync(input, default);

        Assert.NotNull(d);
        Assert.Equal("rules", d.Source);
        Assert.Contains("12 laps, best 1:48.312 on lap 7.", d.Text);
        Assert.Contains("Pace faded 3 tenths a lap from lap 6.", d.Text);
        Assert.Contains("Started P6, finished P4, gained 2.", d.Text);
        Assert.Contains("Most time lost at T3 and T8.", d.Text);
        Assert.Contains("Rears sliding at T8.", d.Text);
        Assert.Contains("Standing water at T5.", d.Text);
        Assert.Contains("Big moment at T6 on lap 9 and 1 more.", d.Text);
        Assert.Contains("Pitted on laps 12 and 25.", d.Text);
        Assert.True(d.Text.Length <= 400);
    }

    [Fact]
    public async Task Rule_debrief_skips_missing_parts()
    {
        var input = FullInput();
        input["position"] = null;
        input["rearSliding"] = new JsonArray();
        input["paceSlope"] = 0.02;

        var d = await new RuleDebriefer(new StrategySettings()).WriteAsync(input, default);

        Assert.NotNull(d);
        Assert.DoesNotContain("Started", d.Text);
        Assert.DoesNotContain("water", d.Text);
        Assert.DoesNotContain("sliding", d.Text);
        Assert.DoesNotContain("Pitted", d.Text);
        Assert.Contains("Pace held steady.", d.Text);
    }

    [Fact]
    public async Task Rule_debrief_phrases_position_loss_and_unchanged()
    {
        var input = FullInput();
        input["position"] = new JsonObject { ["start"] = 3, ["end"] = 5 };
        var lost = await new RuleDebriefer(new StrategySettings()).WriteAsync(input, default);
        Assert.Contains("Started P3, finished P5, lost 2.", lost!.Text);

        input["position"] = new JsonObject { ["start"] = 3, ["end"] = 3 };
        var same = await new RuleDebriefer(new StrategySettings()).WriteAsync(input, default);
        Assert.Contains("Started P3, finished P3.", same!.Text);
    }

    [Fact]
    public async Task Rule_debrief_respects_max_chars()
    {
        var input = FullInput();
        var d = await new RuleDebriefer(new StrategySettings { DebriefMaxChars = 60 }).WriteAsync(input, default);
        Assert.True(d!.Text.Length <= 60);
    }

    [Fact]
    public void Validate_accepts_lap_time_strings_from_any_field()
    {
        var input = FullInput();
        Assert.Null(AiCoach.Validate("Best 1:48.3 on lap 7.", input, 400));
        Assert.Equal("unsupported number 59.9", AiCoach.Validate("Best 1:59.9.", input, 400));
    }

    [Fact]
    public void Validate_accepts_sub_minute_time_strings()
    {
        var input = FullInput();
        input["bestLap"] = new JsonObject { ["lap"] = 4, ["time"] = "52.3s" };
        Assert.Null(AiCoach.Validate("Best 52.3s on lap 4.", input, 400));
    }

    [Fact]
    public async Task Rule_debrief_skips_pace_when_slope_unknown()
    {
        var input = FullInput();
        input["paceSlope"] = null;
        var d = await new RuleDebriefer(new StrategySettings()).WriteAsync(input, default);
        Assert.DoesNotContain("Pace", d!.Text);
    }

    [Fact]
    public async Task Ai_reply_with_unknown_corner_falls_back()
    {
        var logs = new List<string>();
        var primary = new StubDebriefer(() => throw new InvalidDataException("unknown corner T12"));
        var fb = new FallbackDebriefer(primary, new RuleDebriefer(new StrategySettings()), TimeSpan.FromSeconds(5), logs.Add);

        var d = await fb.WriteAsync(FullInput(), default);

        Assert.Equal("rules", d!.Source);
        Assert.Contains(logs, l => l.Contains("unknown corner T12"));
    }

    [Fact]
    public async Task Timeout_falls_back()
    {
        var primary = new StubDebriefer(async () => { await Task.Delay(Timeout.Infinite); return null; });
        var fb = new FallbackDebriefer(primary, new RuleDebriefer(new StrategySettings()), TimeSpan.FromMilliseconds(100));
        var d = await fb.WriteAsync(FullInput(), default);
        Assert.Equal("rules", d!.Source);
    }

    [Fact]
    public async Task No_key_uses_rules()
    {
        var h = new FakeHandler("{}");
        var ai = new AiDebriefer(new HttpClient(h), new AiSettings(), new StrategySettings(), () => null);
        Assert.Null(await ai.WriteAsync(FullInput(), default));
        Assert.Equal(0, h.Calls);

        var fb = new FallbackDebriefer(ai, new RuleDebriefer(new StrategySettings()), TimeSpan.FromSeconds(5));
        Assert.Equal("rules", (await fb.WriteAsync(FullInput(), default))!.Source);
    }

    [Fact]
    public async Task Ai_debrief_accepts_grounded_reply_and_rejects_invented_corner()
    {
        var good = new FakeHandler("""{"choices":[{"message":{"content":"Lost most at T3 and T8.\nBest 1:48.3 on lap 7."}}]}""");
        var d = await new AiDebriefer(new HttpClient(good), new AiSettings(), new StrategySettings(), () => "k").WriteAsync(FullInput(), default);
        Assert.Equal("ai", d!.Source);
        Assert.Equal("Lost most at T3 and T8. Best 1:48.3 on lap 7.", d.Text);

        var bad = new FakeHandler("""{"choices":[{"message":{"content":"Lost most at T12."}}]}""");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new AiDebriefer(new HttpClient(bad), new AiSettings(), new StrategySettings(), () => "k").WriteAsync(FullInput(), default));
    }
}
