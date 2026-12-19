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
    public void Radio_settings_default_on()
    {
        var s = new SpeechSettings();
        Assert.True(s.RadioEffect);
        Assert.True(s.RadioBeep);
    }
}
