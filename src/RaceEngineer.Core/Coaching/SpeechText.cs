using System.Globalization;
using System.Text.RegularExpressions;

namespace RaceEngineer.Core.Coaching;

/// <summary>
/// Display text uses digits ("1:48.3, 4 tenths off your best. Lost it into T4, braked 15m early.");
/// the TTS front-end gets words ("one forty-eight point three, four tenths off … turn four, braked fifteen metres early.").
/// </summary>
public static partial class SpeechText
{
    public static string LapTime(float seconds)
    {
        var tenths = (int)MathF.Round(seconds * 10);
        int min = tenths / 600, sec = tenths % 600 / 10, tenth = tenths % 10;
        return min > 0 ? $"{min}:{sec:00}.{tenth}" : $"{sec}.{tenth}s";
    }

    /// <summary>Gap in racing shorthand: 0.4 s → "4 tenths", 1.23 s → "1.2s".</summary>
    public static string Gap(float seconds)
    {
        var s = MathF.Abs(seconds);
        if (s < 0.05f) return "under a tenth";
        if (s < 0.95f)
        {
            var n = (int)MathF.Round(s * 10, MidpointRounding.AwayFromZero);
            return n == 1 ? "1 tenth" : $"{n} tenths";
        }
        return $"{s.ToString("0.0", CultureInfo.InvariantCulture)}s";
    }

    /// <summary>Approximate metres the way an engineer would say them: 7 → "7m", 14 → "15m", 23 → "25m".</summary>
    public static string Meters(float m)
    {
        var a = MathF.Abs(m);
        return a < 10 ? $"{MathF.Round(a)}m" : $"{MathF.Round(a / 5) * 5}m";
    }

    public static string Kmh(float v) => $"{MathF.Round(MathF.Abs(v))} km/h";

    /// <summary>Converts display text to words an English TTS reads correctly.</summary>
    public static string ForSpeech(string text)
    {
        var s = text;
        s = LapTimeRegex().Replace(s, m =>
        {
            var sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var secWords = sec == 0 ? "oh oh" : sec < 10 ? "oh " + NumberWords.Integer(sec) : NumberWords.Integer(sec);
            return $"{NumberWords.Integer(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))} {secWords} point {NumberWords.Integer(m.Groups[3].Value[0] - '0')}";
        });
        s = CornerRegex().Replace(s, m => $"turn {m.Groups[1].Value}");
        s = PositionRegex().Replace(s, m => $"P {NumberWords.Integer(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))}");
        s = KmhRegex().Replace(s, "$1 k p h"); // Kokoro's lexicon has no "kilometres"
        s = MeterUnitRegex().Replace(s, m => $"{m.Groups[1].Value} {(m.Groups[1].Value == "1" ? "metre" : "metres")}");
        s = SecondUnitRegex().Replace(s, m => $"{m.Groups[1].Value} {(m.Groups[1].Value == "1" ? "second" : "seconds")}");
        s = PercentRegex().Replace(s, "$1 percent");
        s = DecimalRegex().Replace(s, m => NumberWords.Decimal(m.Value));
        s = IntegerRegex().Replace(s, m => NumberWords.Integer(long.Parse(m.Value, CultureInfo.InvariantCulture)));
        return s;
    }

    [GeneratedRegex(@"(\d+):(\d{2})\.(\d)")] private static partial Regex LapTimeRegex();
    [GeneratedRegex(@"(?<![A-Za-z])T\s?(\d{1,2})(?!\d)")] private static partial Regex CornerRegex();
    [GeneratedRegex(@"(?<![A-Za-z])P(\d{1,2})(?!\d)")] private static partial Regex PositionRegex();
    [GeneratedRegex(@"(\d)\s?km/h", RegexOptions.IgnoreCase)] private static partial Regex KmhRegex();
    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s?m(?![a-zA-Z/])")] private static partial Regex MeterUnitRegex();
    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s?s(?![a-zA-Z])")] private static partial Regex SecondUnitRegex();
    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s?%")] private static partial Regex PercentRegex();
    [GeneratedRegex(@"\d+\.\d+")] private static partial Regex DecimalRegex();
    [GeneratedRegex(@"\d+")] private static partial Regex IntegerRegex();
}
