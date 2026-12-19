namespace RaceEngineer.Core.Speech;

/// <summary>
/// Team-radio sound, synthesized: a two-tone chirp and key-up before the call, the voice band-limited to a
/// radio speaker with some crunch and hiss, and a short squelch click after. Pure function on mono float PCM.
/// </summary>
public static class RadioEffect
{
    /// <summary>Chirp 60 ms + gap 30 ms + chirp 60 ms + key-up 120 ms.</summary>
    public const double LeadSeconds = 0.27;

    /// <summary>Squelch click after the voice.</summary>
    public const double TailSeconds = 0.03;

    private const double LowCutHz = 300, HighCutHz = 3400;
    private const double Drive = 2.5;
    private const float HissLevel = 0.01f;
    private const double ChirpHz1 = 1600, ChirpHz2 = 2200;
    private const float ChirpLevel = 0.35f, ClickLevel = 0.2f;

    public static float[] Apply(float[] voice, int sampleRate, bool filter, bool beep, int seed = 1)
    {
        if (!filter && !beep) return voice;
        var rng = new Random(seed);

        var body = filter ? Radio(voice, sampleRate, rng) : voice;
        if (!beep) return body;

        var lead = Lead(sampleRate, rng);
        var tail = Tail(sampleRate, rng);
        var output = new float[lead.Length + body.Length + tail.Length];
        lead.CopyTo(output, 0);
        body.CopyTo(output, lead.Length);
        tail.CopyTo(output, lead.Length + body.Length);
        return output;
    }

    private static float[] Radio(float[] voice, int sr, Random rng)
    {
        var band = BandPass(sr);
        var norm = Math.Tanh(Drive);
        var output = new float[voice.Length];
        for (var i = 0; i < voice.Length; i++)
        {
            var x = band.Process(voice[i]);
            var y = Math.Tanh(Drive * x) / norm + Hiss(rng);
            output[i] = Clamp(y);
        }
        return output;
    }

    private static float[] Lead(int sr, Random rng)
    {
        var lead = new float[(int)(LeadSeconds * sr)];
        var band = BandPass(sr);
        int toneLen = (int)(0.06 * sr), secondStart = (int)(0.09 * sr), fade = Math.Max(1, (int)(0.005 * sr));
        for (var i = 0; i < lead.Length; i++)
        {
            double tone = 0;
            if (i < toneLen) tone = Tone(ChirpHz1, i, toneLen, fade, sr);
            else if (i >= secondStart && i < secondStart + toneLen) tone = Tone(ChirpHz2, i - secondStart, toneLen, fade, sr);
            lead[i] = Clamp(band.Process(tone) + Hiss(rng));
        }
        return lead;
    }

    private static float[] Tail(int sr, Random rng)
    {
        var tail = new float[(int)(TailSeconds * sr)];
        var band = BandPass(sr);
        for (var i = 0; i < tail.Length; i++)
        {
            var decay = 1.0 - (double)i / tail.Length;
            var noise = (rng.NextDouble() * 2 - 1) * ClickLevel * decay;
            tail[i] = Clamp(band.Process(noise) + Hiss(rng));
        }
        return tail;
    }

    private static double Tone(double hz, int i, int length, int fade, int sr)
    {
        var envelope = Math.Min(1.0, Math.Min((double)i / fade, (double)(length - 1 - i) / fade));
        return ChirpLevel * envelope * Math.Sin(2 * Math.PI * hz * i / sr);
    }

    private static double Hiss(Random rng) => (rng.NextDouble() * 2 - 1) * HissLevel;

    private static float Clamp(double v) => (float)Math.Clamp(v, -1.0, 1.0);

    /// <summary>4th-order band-pass: two Butterworth high-passes and two low-passes.</summary>
    private static Chain BandPass(int sr)
    {
        var high = Math.Min(HighCutHz, 0.45 * sr);
        return new Chain(Biquad.HighPass(LowCutHz, sr), Biquad.HighPass(LowCutHz, sr), Biquad.LowPass(high, sr), Biquad.LowPass(high, sr));
    }

    private sealed class Chain(params Biquad[] stages)
    {
        public double Process(double x)
        {
            foreach (var s in stages) x = s.Process(x);
            return x;
        }
    }

    /// <summary>RBJ cookbook biquad, Q = 1/√2.</summary>
    private sealed class Biquad
    {
        private readonly double _b0, _b1, _b2, _a1, _a2;
        private double _x1, _x2, _y1, _y2;

        private Biquad(double b0, double b1, double b2, double a0, double a1, double a2)
        {
            _b0 = b0 / a0; _b1 = b1 / a0; _b2 = b2 / a0; _a1 = a1 / a0; _a2 = a2 / a0;
        }

        private static (double cos, double alpha) Coeffs(double hz, int sr)
        {
            var w0 = 2 * Math.PI * hz / sr;
            return (Math.Cos(w0), Math.Sin(w0) / (2 * Math.Sqrt(0.5)));
        }

        public static Biquad LowPass(double hz, int sr)
        {
            var (c, a) = Coeffs(hz, sr);
            return new Biquad((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + a, -2 * c, 1 - a);
        }

        public static Biquad HighPass(double hz, int sr)
        {
            var (c, a) = Coeffs(hz, sr);
            return new Biquad((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + a, -2 * c, 1 - a);
        }

        public double Process(double x)
        {
            var y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1; _x1 = x; _y2 = _y1; _y1 = y;
            return y;
        }
    }
}
