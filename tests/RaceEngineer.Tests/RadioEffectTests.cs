using RaceEngineer.Core.Speech;

namespace RaceEngineer.Tests;

public class RadioEffectTests
{
    private static float[] Sine(double hz, int sr, double seconds = 0.5, float amp = 0.5f) =>
        Enumerable.Range(0, (int)(sr * seconds)).Select(i => amp * (float)Math.Sin(2 * Math.PI * hz * i / sr)).ToArray();

    private static double Rms(float[] x) => Math.Sqrt(x.Average(v => (double)v * v));

    [Theory]
    [InlineData(24000)]
    [InlineData(16000)]
    public void Beep_adds_lead_and_tail(int sr)
    {
        var input = Sine(1000, sr);
        var output = RadioEffect.Apply(input, sr, filter: true, beep: true);
        Assert.Equal(input.Length + (int)(RadioEffect.LeadSeconds * sr) + (int)(RadioEffect.TailSeconds * sr), output.Length);
        Assert.True(RadioEffect.LeadSeconds + RadioEffect.TailSeconds <= 0.35);
    }

    [Fact]
    public void Filter_cuts_lows_and_highs_keeps_voice_band()
    {
        const int sr = 24000;
        Assert.True(Rms(RadioEffect.Apply(Sine(100, sr), sr, true, false)) < 0.2 * Rms(Sine(100, sr)));
        Assert.True(Rms(RadioEffect.Apply(Sine(8000, sr), sr, true, false)) < 0.2 * Rms(Sine(8000, sr)));
        Assert.True(Rms(RadioEffect.Apply(Sine(1000, sr), sr, true, false)) > 0.5 * Rms(Sine(1000, sr)));
    }

    [Fact]
    public void Output_never_clips()
    {
        var loud = Sine(1000, 24000, amp: 1f);
        Assert.All(RadioEffect.Apply(loud, 24000, true, true), v => Assert.InRange(v, -1f, 1f));
    }

    [Fact]
    public void Off_returns_input_unchanged()
    {
        var input = Sine(440, 24000);
        Assert.Same(input, RadioEffect.Apply(input, 24000, false, false));
    }

    [Fact]
    public void Empty_input_is_fine()
    {
        Assert.Empty(RadioEffect.Apply([], 24000, true, false));
        Assert.Equal((int)(0.27 * 24000) + (int)(0.03 * 24000), RadioEffect.Apply([], 24000, true, true).Length);
    }
}
