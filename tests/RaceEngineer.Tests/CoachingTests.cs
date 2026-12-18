using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using RaceEngineer.Core;
using RaceEngineer.Core.Analysis;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Laps;

namespace RaceEngineer.Tests;

public class SpeechTextTests
{
    [Theory]
    [InlineData(108.31f, "1:48.3")]
    [InlineData(59.96f, "1:00.0")]
    [InlineData(45.04f, "45.0秒")]
    public void Lap_time(float s, string expected) => Assert.Equal(expected, SpeechText.LapTime(s));

    [Theory]
    [InlineData(0.41f, "4成")]
    [InlineData(-0.2f, "2成")]
    [InlineData(0.02f, "不到1成")]
    [InlineData(1.26f, "1.3秒")]
    public void Gap(float s, string expected) => Assert.Equal(expected, SpeechText.Gap(s));

    [Theory]
    [InlineData(0, "零")]
    [InlineData(10, "十")]
    [InlineData(15, "十五")]
    [InlineData(48, "四十八")]
    [InlineData(105, "一百零五")]
    [InlineData(110, "一百一十")]
    [InlineData(2010, "二千零一十")]
    public void Integers(long n, string expected) => Assert.Equal(expected, SpeechText.Integer(n));

    [Fact]
    public void Speech_normalization()
    {
        Assert.Equal("一分四十八秒三，比最佳慢四成，主要丢在四号弯，刹车早了十五米。",
            SpeechText.ForSpeech("1:48.3，比最佳慢4成，主要丢在T4，刹车早了15米。"));
        Assert.Equal("燃油还能跑两圈。", SpeechText.ForSpeech("燃油还能跑2圈。"));
        Assert.Equal("慢零点四秒，弯心慢五公里", SpeechText.ForSpeech("慢0.4s，弯心慢5km/h"));
    }
}

public class CoachTests
{
    private static readonly ComboKey Combo = new("fm8", new CarIdentity(1, 2, 3), 4);

    private static LapReport Report(float lapTime, LapComparison? best = null, LapComparison? prev = null, bool newPb = false) => new()
    {
        Combo = Combo, LapNumber = 5, LapTime = lapTime, Kind = LapKind.Flying,
        VsBest = best, VsPrevious = prev, IsNewPersonalBest = newPb,
    };

    private static LapComparison Cmp(float delta, params CornerComparison[] corners) => new(100f, 2, delta, corners);

    [Fact]
    public void Rule_coach_names_worst_corner_and_fix()
    {
        var r = Report(108.31f, Cmp(0.41f,
            new CornerComparison(2, 0.05f, 0, 0, 0, 100, 100),
            new CornerComparison(4, 0.3f, -14f, -1f, 2f, 80, 81)));
        Assert.Equal("1:48.3，比最佳慢4成，主要丢在T4，刹车早了十几米，晚点刹。", RuleCoach.Advise(r));
    }

    [Fact]
    public void Rule_coach_min_speed_and_throttle()
    {
        Assert.Contains("弯心慢了6公里",
            RuleCoach.Advise(Report(100, Cmp(0.2f, new CornerComparison(3, 0.2f, 2f, -6f, 3f, 70, 76)))));
        Assert.Contains("给油晚了25米",
            RuleCoach.Advise(Report(100, Cmp(0.2f, new CornerComparison(3, 0.2f, 0f, 0f, 24f, 70, 70)))));
    }

    [Fact]
    public void Rule_coach_picks_the_biggest_cause()
    {
        // 8 m early braking is real, but 34 m late on the throttle is the bigger story.
        Assert.Contains("给油晚了35米",
            RuleCoach.Advise(Report(100, Cmp(1f, new CornerComparison(5, 1f, -8f, 1f, 34f, 70, 69)))));
    }

    [Fact]
    public void Rule_coach_praises_new_pb_and_falls_back_to_previous()
    {
        Assert.StartsWith("新最佳，1:39.8，快了2成", RuleCoach.Advise(Report(99.8f, Cmp(-0.2f), newPb: true)));
        Assert.Contains("比上圈快3成", RuleCoach.Advise(Report(99.7f, prev: Cmp(-0.3f))));
        // A marginal corner without a clear cause isn't worth a tip on a PB lap.
        Assert.Equal("新最佳，1:39.8，快了1成，保持这个节奏。",
            RuleCoach.Advise(Report(99.8f, Cmp(-0.1f, new CornerComparison(4, 0.04f, 0, -1f, 0, 200, 201)), newPb: true)));
        Assert.Equal("新最佳，1:39.8，快了1成。T2还能再晚点刹。",
            RuleCoach.Advise(Report(99.8f, Cmp(-0.1f, new CornerComparison(2, 0.08f, -12f, 0, 0, 90, 90)), newPb: true)));
    }

    [Fact]
    public void Rule_coach_stays_short()
    {
        var r = Report(128.88f, Cmp(1.87f, new CornerComparison(12, 0.9f, 3f, -12f, 30f, 60, 72)));
        Assert.True(RuleCoach.Advise(r).Length <= 45, RuleCoach.Advise(r));
    }

    private static JsonObject Input() => CoachInput.Build(Report(108.31f, Cmp(0.41f,
        new CornerComparison(4, 0.3f, -14f, -1f, 2f, 80, 81),
        new CornerComparison(7, 0.12f, 1f, -5f, 12f, 90, 95))));

    [Theory]
    [InlineData("1:48.3，慢4成。T4晚点刹，刹车早了14米。")]
    [InlineData("T7弯心慢了5公里，多带点速度。")]
    [InlineData("T4早刹十几米，晚点刹车。")]
    public void Validator_accepts_grounded_replies(string reply) =>
        Assert.Null(AiCoach.Validate(reply, Input(), 60));

    [Theory]
    [InlineData("T5刹车晚了，下圈早点刹。", "unknown corner T5")]
    [InlineData("T4刹车早了40米。", "unsupported number 40")]
    [InlineData("", "empty")]
    [InlineData("Brake later into turn 4.", "not chinese")]
    public void Validator_rejects_made_up_facts(string reply, string reason) =>
        Assert.Equal(reason, AiCoach.Validate(reply, Input(), 60));

    [Fact]
    public async Task Ai_coach_parses_openai_reply_and_sends_key()
    {
        string? auth = null;
        var http = new HttpClient(new StubHandler(req =>
        {
            auth = req.Headers.Authorization?.ToString();
            return Json("""{"choices":[{"message":{"content":"T4刹车早了14米，晚点刹。"}}]}""");
        }));
        var coach = new AiCoach(http, new AiSettings(), () => "k123");
        var advice = await coach.AdviseAsync(Report(108.31f, Cmp(0.41f, new CornerComparison(4, 0.3f, -14f, -1f, 2f, 80, 81))), default);
        Assert.Equal("T4刹车早了14米，晚点刹。", advice!.Text);
        Assert.Equal("ai", advice.Source);
        Assert.Equal("Bearer k123", auth);
    }

    [Fact]
    public async Task Fallback_used_on_timeout_error_hallucination_and_missing_key()
    {
        var report = Report(108.31f, Cmp(0.41f, new CornerComparison(4, 0.3f, -14f, -1f, 2f, 80, 81)));
        var slow = new AiCoach(new HttpClient(new StubHandler(_ => { Thread.Sleep(3000); return Json("{}"); })), new AiSettings(), () => "k");
        var broken = new AiCoach(new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway))), new AiSettings(), () => "k");
        var liar = new AiCoach(new HttpClient(new StubHandler(_ => Json("""{"choices":[{"message":{"content":"T9刹车晚了。"}}]}"""))), new AiSettings(), () => "k");
        var noKey = new AiCoach(new HttpClient(new StubHandler(_ => throw new InvalidOperationException())), new AiSettings(), () => null);

        foreach (var ai in new[] { slow, broken, liar, noKey })
        {
            var coach = new FallbackCoach(ai, new RuleCoach(), TimeSpan.FromMilliseconds(300));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var advice = await coach.AdviseAsync(report, default);
            Assert.Equal("rule", advice!.Source);
            Assert.True(sw.ElapsedMilliseconds < 2500);
        }
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.Run(() => respond(request), ct);
    }
}
