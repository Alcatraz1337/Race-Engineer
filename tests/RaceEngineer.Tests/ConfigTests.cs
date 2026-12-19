using RaceEngineer.Core;

namespace RaceEngineer.Tests;

public class ConfigTests
{
    private static string TempPath() => Path.Combine(Path.GetTempPath(), $"re-cfg-{Guid.NewGuid():N}.json");

    [Fact]
    public void Strategy_page_declares_every_strategy_setting()
    {
        var page = RaceEngineer.Core.Settings.SettingsSchema.Pages.Single(p => p.Id == "strategy");
        var fields = page.Groups.SelectMany(g => g.Fields).ToDictionary(f => f.Path);
        foreach (var prop in typeof(RaceEngineer.Core.Strategy.StrategySettings).GetProperties())
            Assert.True(fields.ContainsKey("Strategy." + prop.Name), $"Strategy.{prop.Name} has no field on the strategy page");

        var hotkey = fields["Strategy.RadioCheckHotkey"];
        Assert.Equal(RaceEngineer.Core.Settings.FieldKind.Hotkey, hotkey.Kind);
        Assert.True(hotkey.NeedsWindowRebuild);
        Assert.Equal(RaceEngineer.Core.Settings.FieldKind.Toggle, fields["Strategy.Enabled"].Kind);
        Assert.Equal("Race strategist, fuel and tyre warnings", page.Subtitle);
    }

    [Fact]
    public void Race_start_hotkey_declared()
    {
        var fields = RaceEngineer.Core.Settings.SettingsSchema.Pages.SelectMany(p => p.Groups).SelectMany(g => g.Fields).ToDictionary(f => f.Path);
        var hotkey = fields["Strategy.RaceStartHotkey"];
        Assert.Equal(RaceEngineer.Core.Settings.FieldKind.Hotkey, hotkey.Kind);
        Assert.True(hotkey.NeedsWindowRebuild);
        Assert.Equal("Ctrl+Shift+F12", new EngineerConfig().Strategy.RaceStartHotkey);
    }

    [Fact]
    public void Coach_settings_declared()
    {
        var fields = RaceEngineer.Core.Settings.SettingsSchema.Pages.SelectMany(p => p.Groups).SelectMany(g => g.Fields).ToDictionary(f => f.Path);
        var mode = fields["Coach.Mode"];
        Assert.Equal(RaceEngineer.Core.Settings.FieldKind.Choice, mode.Kind);
        Assert.Equal([("on", "On"), ("big", "Big mistakes only"), ("off", "Off")], mode.Choices!.Select(c => (c.Value, c.Label)).ToArray());
        var loss = fields["Coach.BigLossSeconds"];
        Assert.Equal("s", loss.Unit);
        Assert.Equal(0.1, loss.Min);
        Assert.Equal(3, loss.Max);
        Assert.Equal("on", new EngineerConfig().Coach.Mode);
        Assert.Equal(0.5f, new EngineerConfig().Coach.BigLossSeconds);
    }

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
    public void Load_migrates_old_default_wear_warnings()
    {
        var path = TempPath();
        new EngineerConfig { Strategy = new RaceEngineer.Core.Strategy.StrategySettings { TireWearWarnings = [0.7f, 0.85f] } }.Save(path);
        Assert.Equal([0.5f, 0.7f], EngineerConfig.Load(path).Strategy.TireWearWarnings);
        Assert.Equal([0.5f, 0.7f], EngineerConfig.Load(path).Strategy.TireWearWarnings); // saved
        File.Delete(path);
    }

    [Fact]
    public void Load_keeps_custom_wear_warnings()
    {
        var path = TempPath();
        new EngineerConfig { Strategy = new RaceEngineer.Core.Strategy.StrategySettings { TireWearWarnings = [0.7f, 0.8f] } }.Save(path);
        Assert.Equal([0.7f, 0.8f], EngineerConfig.Load(path).Strategy.TireWearWarnings);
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
