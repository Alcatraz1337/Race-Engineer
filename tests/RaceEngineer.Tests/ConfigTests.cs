using RaceEngineer.Core;

namespace RaceEngineer.Tests;

public class ConfigTests
{
    private static string TempPath() => Path.Combine(Path.GetTempPath(), $"re-cfg-{Guid.NewGuid():N}.json");

    [Theory]
    [InlineData(58)]
    [InlineData(-1)]
    public void Load_migrates_non_english_speaker(int id)
    {
        var path = TempPath();
        new EngineerConfig { Speech = new SpeechSettings { KokoroSpeakerId = id } }.Save(path);
        Assert.Equal(0, EngineerConfig.Load(path).Speech.KokoroSpeakerId);
        Assert.Contains("\"KokoroSpeakerId\": 0", File.ReadAllText(path));
        File.Delete(path);
    }

    [Fact]
    public void Load_keeps_english_speaker()
    {
        var path = TempPath();
        new EngineerConfig { Speech = new SpeechSettings { KokoroSpeakerId = 2 } }.Save(path);
        Assert.Equal(2, EngineerConfig.Load(path).Speech.KokoroSpeakerId);
        File.Delete(path);
    }

    [Fact]
    public void Default_voice_is_english() => Assert.Equal(0, new SpeechSettings().KokoroSpeakerId);

    [Fact]
    public void Speech_estimate_fits_english_and_radio_lead()
    {
        Assert.Equal(0.07f, new RaceEngineer.Core.Speech.SchedulerSettings().SecondsPerChar);
        Assert.Equal(80 * 0.07 + 0.3 + 0.3, RaceEngineer.Core.Speech.AnnouncementScheduler.EstimateSeconds(new string('x', 80), 0.07f), 3);
    }

    [Fact]
    public void Load_migrates_chinese_speaking_rate()
    {
        var path = TempPath();
        new EngineerConfig { Scheduler = new RaceEngineer.Core.Speech.SchedulerSettings { SecondsPerChar = 0.22f } }.Save(path);
        Assert.Equal(0.07f, EngineerConfig.Load(path).Scheduler.SecondsPerChar);
        File.Delete(path);
    }

    [Fact]
    public void Radio_settings_default_on()
    {
        var s = new SpeechSettings();
        Assert.True(s.RadioEffect);
        Assert.True(s.RadioBeep);
    }
}
