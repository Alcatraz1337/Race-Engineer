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
    [InlineData(45.04f, "45.0s")]
    public void Lap_time_format(float s, string expected) => Assert.Equal(expected, SpeechText.LapTime(s));

    [Theory]
    [InlineData(0.41f, "4 tenths")]
    [InlineData(-0.2f, "2 tenths")]
    [InlineData(0.12f, "1 tenth")]
    [InlineData(0.02f, "under a tenth")]
    [InlineData(1.26f, "1.3s")]
    public void Gap_format(float s, string expected) => Assert.Equal(expected, SpeechText.Gap(s));

    [Theory]
    [InlineData(7f, "7m")]
    [InlineData(-14f, "15m")]
    [InlineData(23f, "25m")]
    public void Meters_format(float m, string expected) => Assert.Equal(expected, SpeechText.Meters(m));

    [Theory]
    [InlineData(0, "zero")]
    [InlineData(15, "fifteen")]
    [InlineData(48, "forty-eight")]
    [InlineData(105, "one hundred and five")]
    [InlineData(2010, "two thousand and ten")]
    [InlineData(-5, "minus five")]
    public void Number_words(long n, string expected) => Assert.Equal(expected, NumberWords.Integer(n));

    [Fact]
    public void For_speech_reads_positions_as_words()
    {
        var text = SpeechText.ForSpeech("P4, fuel for 11 laps");
        Assert.Contains("P four", text);
        Assert.Contains("eleven", text);
        Assert.Equal("Lost P four at turn three", SpeechText.ForSpeech("Lost P4 at T3"));
        Assert.Equal("Up to P twelve.", SpeechText.ForSpeech("Up to P12."));
    }

    [Fact]
    public void For_speech_reads_english()
    {
        Assert.Equal("one forty-eight point three, four tenths off your best. Lost it into turn four, braked fifteen metres early.",
            SpeechText.ForSpeech("1:48.3, 4 tenths off your best. Lost it into T4, braked 15m early."));
        Assert.Equal("one oh five point two", SpeechText.ForSpeech("1:05.2"));
        Assert.Equal("forty-five point zero seconds", SpeechText.ForSpeech("45.0s"));
        Assert.Equal("one point three seconds, five k p h slow", SpeechText.ForSpeech("1.3s, 5 km/h slow"));
        Assert.Equal("one metre", SpeechText.ForSpeech("1m"));
        Assert.Equal("Front-left at seventy percent wear.", SpeechText.ForSpeech("Front-left at 70% wear."));
        Assert.Equal("Fuel for two more laps.", SpeechText.ForSpeech("Fuel for 2 more laps."));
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
        Assert.Equal("1:48.3, 4 tenths off your best. Lost it into T4, braked 15m early, brake later.", RuleCoach.Advise(r));
    }

    [Fact]
    public void Rule_coach_min_speed_and_throttle()
    {
        Assert.Contains("6 km/h slow at the apex",
            RuleCoach.Advise(Report(100, Cmp(0.2f, new CornerComparison(3, 0.2f, 2f, -6f, 3f, 70, 76)))));
        Assert.Contains("throttle 25m late",
            RuleCoach.Advise(Report(100, Cmp(0.2f, new CornerComparison(3, 0.2f, 0f, 0f, 24f, 70, 70)))));
    }

    [Fact]
    public void Rule_coach_picks_the_biggest_cause()
    {
        // 8 m early braking is real, but 34 m late on the throttle is the bigger story.
        Assert.Contains("throttle 35m late",
            RuleCoach.Advise(Report(100, Cmp(1f, new CornerComparison(5, 1f, -8f, 1f, 34f, 70, 69)))));
    }

    [Fact]
    public void Rule_coach_praises_new_pb_and_falls_back_to_previous()
    {
        Assert.StartsWith("New best, 1:39.8, 2 tenths quicker", RuleCoach.Advise(Report(99.8f, Cmp(-0.2f), newPb: true)));
        Assert.Contains("3 tenths quicker than last lap", RuleCoach.Advise(Report(99.7f, prev: Cmp(-0.3f))));
        // A marginal corner without a clear cause isn't worth a tip on a PB lap.
        Assert.Equal("New best, 1:39.8, 1 tenth quicker. Keep that rhythm.",
            RuleCoach.Advise(Report(99.8f, Cmp(-0.1f, new CornerComparison(4, 0.04f, 0, -1f, 0, 200, 201)), newPb: true)));
        Assert.Equal("New best, 1:39.8, 1 tenth quicker. T2: brake a bit later.",
            RuleCoach.Advise(Report(99.8f, Cmp(-0.1f, new CornerComparison(2, 0.08f, -12f, 0, 0, 90, 90)), newPb: true)));
    }

    [Fact]
    public void Rule_coach_stays_short()
    {
        var r = Report(128.88f, Cmp(1.87f, new CornerComparison(12, 0.9f, 3f, -12f, 30f, 60, 72)));
        Assert.True(RuleCoach.Advise(r).Length <= 110, RuleCoach.Advise(r));
    }

    [Fact]
    public void Should_speak_rules()
    {
        var big = Report(100, Cmp(0.6f, new CornerComparison(3, 0.6f, 0, 0, 0, 70, 70)));
        var small = Report(100, Cmp(0.3f, new CornerComparison(3, 0.3f, 0, 0, 0, 70, 70)));
        var pb = Report(99, Cmp(-0.2f), newPb: true);
        var first = small with { IsFirstReference = true };
        CoachSettings On = new(), Big = new() { Mode = "big" }, Off = new() { Mode = "off" };
        Assert.True(CoachSettings.ShouldSpeak(On, small));
        Assert.False(CoachSettings.ShouldSpeak(Off, big));
        Assert.True(CoachSettings.ShouldSpeak(Big, big));
        Assert.False(CoachSettings.ShouldSpeak(Big, small));
        Assert.True(CoachSettings.ShouldSpeak(Big, pb));
        Assert.True(CoachSettings.ShouldSpeak(Big, first));
        Assert.False(CoachSettings.ShouldSpeak(Big, Report(100)));
        Assert.True(CoachSettings.ShouldSpeak(new CoachSettings { Mode = "weird" }, small));
    }

    private static JsonObject Input() => CoachInput.Build(Report(108.31f, Cmp(0.41f,
        new CornerComparison(4, 0.3f, -14f, -1f, 2f, 80, 81),
        new CornerComparison(7, 0.12f, 1f, -5f, 12f, 90, 95))));

    [Theory]
    [InlineData("1:48.3, 4 tenths off. T4: braked 14m early, brake later.")]
    [InlineData("T7: 5 km/h slow at the apex, carry more speed.")]
    [InlineData("Two corners to fix. Brake later into T4.")]
    public void Validator_accepts_grounded_replies(string reply) =>
        Assert.Null(AiCoach.Validate(reply, Input(), 140));

    [Theory]
    [InlineData("T5: braked late, brake earlier.", "unknown corner T5")]
    [InlineData("T4: braked 40m early.", "unsupported number 40")]
    [InlineData("", "empty")]
    [InlineData("T4刹车早了14米。", "not english")]
    public void Validator_rejects_made_up_facts(string reply, string reason) =>
        Assert.Equal(reason, AiCoach.Validate(reply, Input(), 140));

    [Fact]
    public void Ai_reply_limit_fits_english() => Assert.Equal(140, new AiSettings().MaxChars);

    [Fact]
    public async Task Ai_coach_parses_openai_reply_and_sends_key()
    {
        string? auth = null;
        var http = new HttpClient(new StubHandler(req =>
        {
            auth = req.Headers.Authorization?.ToString();
            return Json("""{"choices":[{"message":{"content":"T4: braked 14m early, brake later."}}]}""");
        }));
        var coach = new AiCoach(http, new AiSettings(), () => "k123");
        var advice = await coach.AdviseAsync(Report(108.31f, Cmp(0.41f, new CornerComparison(4, 0.3f, -14f, -1f, 2f, 80, 81))), default);
        Assert.Equal("T4: braked 14m early, brake later.", advice!.Text);
        Assert.Equal("ai", advice.Source);
        Assert.Equal("Bearer k123", auth);
    }

    [Fact]
    public async Task Fallback_used_on_timeout_error_hallucination_and_missing_key()
    {
        var report = Report(108.31f, Cmp(0.41f, new CornerComparison(4, 0.3f, -14f, -1f, 2f, 80, 81)));
        var slow = new AiCoach(new HttpClient(new StubHandler(_ => { Thread.Sleep(3000); return Json("{}"); })), new AiSettings(), () => "k");
        var broken = new AiCoach(new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway))), new AiSettings(), () => "k");
        var liar = new AiCoach(new HttpClient(new StubHandler(_ => Json("""{"choices":[{"message":{"content":"T9: braked late."}}]}"""))), new AiSettings(), () => "k");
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
