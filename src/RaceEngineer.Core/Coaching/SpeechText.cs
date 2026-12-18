using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RaceEngineer.Core.Coaching;

/// <summary>
/// Display text uses Arabic digits ("1:48.3，比最佳慢4成，T4 刹车早了15米"); the TTS front-end
/// gets a fully Chinese version ("一分四十八秒三，比最佳慢四成，四号弯刹车早了十五米").
/// </summary>
public static partial class SpeechText
{
    private const string Digits = "零一二三四五六七八九";

    public static string LapTime(float seconds)
    {
        var tenths = (int)MathF.Round(seconds * 10);
        int min = tenths / 600, sec = tenths % 600 / 10, tenth = tenths % 10;
        return min > 0 ? $"{min}:{sec:00}.{tenth}" : $"{sec}.{tenth}秒";
    }

    /// <summary>Gap in racing shorthand: 0.4 s → "4成", 1.23 s → "1.2秒".</summary>
    public static string Gap(float seconds)
    {
        var s = MathF.Abs(seconds);
        if (s < 0.05f) return "不到1成";
        if (s < 0.95f) return $"{MathF.Round(s * 10, MidpointRounding.AwayFromZero)}成";
        return $"{s.ToString("0.0", CultureInfo.InvariantCulture)}秒";
    }

    /// <summary>Approximate meters the way an engineer would say them: 7 → "7米", 14 → "十几米", 23 → "25米".</summary>
    public static string Meters(float m)
    {
        var a = MathF.Abs(m);
        if (a < 10) return $"{MathF.Round(a)}米";
        if (a < 20) return "十几米";
        return $"{MathF.Round(a / 5) * 5}米";
    }

    public static string Kmh(float v) => $"{MathF.Round(MathF.Abs(v))}公里";

    /// <summary>Converts display text to something a Chinese TTS reads correctly.</summary>
    public static string ForSpeech(string text)
    {
        var s = text;
        s = CornerRegex().Replace(s, m => $"{m.Groups[1].Value}号弯");
        s = s.Replace("km/h", "公里").Replace("KM/H", "公里");
        s = LapTimeRegex().Replace(s, m => $"{m.Groups[1].Value}分{m.Groups[2].Value}秒{m.Groups[3].Value}");
        s = MeterUnitRegex().Replace(s, "$1米");
        s = SecondUnitRegex().Replace(s, "$1秒");
        s = DecimalRegex().Replace(s, m => Decimal(m.Value));
        s = IntegerRegex().Replace(s, m =>
        {
            var n = long.Parse(m.Value, CultureInfo.InvariantCulture);
            var next = m.Index + m.Length < s.Length ? s[m.Index + m.Length] : '\0';
            return n == 2 && "圈个成号".Contains(next) ? "两" : Integer(n);
        });
        return s;
    }

    public static string Integer(long n)
    {
        if (n < 0) return "负" + Integer(-n);
        if (n < 10) return Digits[(int)n].ToString();
        if (n >= 100000) return string.Concat(n.ToString(CultureInfo.InvariantCulture).Select(c => Digits[c - '0']));
        var units = new[] { "", "十", "百", "千", "万" };
        var digits = n.ToString(CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        var zero = false;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[i] - '0';
            var unit = digits.Length - 1 - i;
            if (d == 0) { zero = true; continue; }
            if (zero && sb.Length > 0) sb.Append('零');
            zero = false;
            if (!(d == 1 && unit == 1 && sb.Length == 0)) sb.Append(Digits[d]); // 10–19 → 十X
            sb.Append(units[unit]);
        }
        return sb.ToString();
    }

    private static string Decimal(string value)
    {
        var parts = value.Split('.');
        return Integer(long.Parse(parts[0], CultureInfo.InvariantCulture)) + "点" + string.Concat(parts[1].Select(c => Digits[c - '0']));
    }

    [GeneratedRegex(@"(?<![A-Za-z])T\s?(\d{1,2})(?!\d)")] private static partial Regex CornerRegex();
    [GeneratedRegex(@"(\d+):(\d{2})\.(\d)")] private static partial Regex LapTimeRegex();
    [GeneratedRegex(@"(\d)\s?m(?![a-zA-Z])")] private static partial Regex MeterUnitRegex();
    [GeneratedRegex(@"(\d)\s?s(?![a-zA-Z])")] private static partial Regex SecondUnitRegex();
    [GeneratedRegex(@"\d+\.\d+")] private static partial Regex DecimalRegex();
    [GeneratedRegex(@"\d+")] private static partial Regex IntegerRegex();
}
