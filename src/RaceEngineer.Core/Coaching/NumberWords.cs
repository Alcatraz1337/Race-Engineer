using System.Globalization;
using System.Text;

namespace RaceEngineer.Core.Coaching;

/// <summary>English number words, so the TTS never has to guess how to read digits.</summary>
public static class NumberWords
{
    private static readonly string[] Ones =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
    ];

    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    /// <summary>48 → "forty-eight", 105 → "one hundred and five", -5 → "minus five".</summary>
    public static string Integer(long n)
    {
        if (n < 0) return "minus " + Integer(-n);
        if (n < 20) return Ones[n];
        if (n < 100) return Tens[n / 10] + (n % 10 == 0 ? "" : "-" + Ones[n % 10]);

        var sb = new StringBuilder();
        foreach (var (scale, name) in new (long, string)[] { (1_000_000_000, "billion"), (1_000_000, "million"), (1_000, "thousand"), (100, "hundred") })
        {
            if (n < scale) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(Integer(n / scale)).Append(' ').Append(name);
            n %= scale;
        }
        if (n > 0) sb.Append(" and ").Append(Integer(n));
        return sb.ToString();
    }

    /// <summary>"0.4" → "zero point four", "12.05" → "twelve point zero five".</summary>
    public static string Decimal(string digits)
    {
        var parts = digits.Split('.');
        var whole = Integer(long.Parse(parts[0], CultureInfo.InvariantCulture));
        if (parts.Length < 2 || parts[1].Length == 0) return whole;
        return whole + " point " + string.Join(' ', parts[1].Select(c => Ones[c - '0']));
    }
}
