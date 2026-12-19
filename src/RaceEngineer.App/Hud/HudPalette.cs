using System.Windows;
using System.Windows.Media;

namespace RaceEngineer.App.Hud;

/// <summary>
/// Dark graphite panels, neutral greys, with the timing-screen colours (green/amber/red), plus the shift-light blue
/// that doubles as the HUD's accent (G trail, dot halo). All three panels share one height, radius and finish.
/// </summary>
internal static class HudPalette
{
    public const double PanelHeight = 132, PanelRadius = 14;

    public static readonly Color PanelTop = Color.FromRgb(0x16, 0x17, 0x1A);
    public static readonly Color PanelBottom = Color.FromRgb(0x07, 0x07, 0x09);
    public static readonly Color InkColor = Color.FromRgb(0xEE, 0xF3, 0xF6);
    public static readonly Color GreenColor = Color.FromRgb(0x3D, 0xDC, 0x84);
    public static readonly Color AmberColor = Color.FromRgb(0xFF, 0xB8, 0x30);
    public static readonly Color RedColor = Color.FromRgb(0xFF, 0x4D, 0x5E);
    public static readonly Color ShiftColor = Color.FromRgb(0x38, 0xA8, 0xFF);
    public static readonly Color ColdColor = Color.FromRgb(0x5A, 0xB0, 0xFF);

    public static readonly Brush Ink = Frozen(InkColor);
    public static readonly Brush Soft = Frozen(Color.FromArgb(0xB8, 0xEE, 0xF3, 0xF6));
    public static readonly Brush Dim = Frozen(Color.FromRgb(0x78, 0x7C, 0x84));
    public static readonly Brush Well = Frozen(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Faint = Frozen(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Hairline = Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Unlit = Frozen(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
    public static readonly Brush Throttle = Frozen(GreenColor);
    public static readonly Brush Brake = Frozen(RedColor);
    public static readonly Brush Amber = Frozen(AmberColor);
    public static readonly Brush Shift = Frozen(ShiftColor);
    public static readonly Brush ShiftGlow = Frozen(Color.FromArgb(0x50, ShiftColor.R, ShiftColor.G, ShiftColor.B));
    public static readonly Brush ThrottleFill = FadeDown(GreenColor, 0x48);
    public static readonly Brush BrakeFill = FadeDown(RedColor, 0x50);

    public static readonly Typeface Digits = new(new FontFamily("Bahnschrift"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Condensed);
    public static readonly Typeface Numbers = new(new FontFamily("Bahnschrift"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.SemiCondensed);
    public static readonly Typeface Labels = new(new FontFamily("Bahnschrift"), FontStyles.Normal, FontWeights.Normal, FontStretches.SemiCondensed);

    public static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static Pen Pen(Brush b, double thickness)
    {
        var p = new Pen(b, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }

    /// <summary>Vertical fade from <paramref name="alpha"/> at the top of the shape to clear at the bottom.</summary>
    public static Brush FadeDown(Color c, byte alpha)
    {
        var b = new LinearGradientBrush(Color.FromArgb(alpha, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 90);
        b.Freeze();
        return b;
    }

    public static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    public static FormattedText Text(string s, Typeface face, double size, Brush brush, double pixelsPerDip) =>
        new(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, pixelsPerDip);

    /// <summary>Small caps-style label with letter spacing. <paramref name="x"/> is the left edge, or the right edge when <paramref name="alignRight"/>.</summary>
    public static void Label(DrawingContext dc, string s, double x, double baseline, double pixelsPerDip, bool alignRight = false, Brush? brush = null, double size = 9)
    {
        const double tracking = 1.2;
        var glyphs = s.Select(ch => Text(ch.ToString(), Labels, size, brush ?? Dim, pixelsPerDip)).ToArray();
        var width = glyphs.Sum(g => g.WidthIncludingTrailingWhitespace) + tracking * (glyphs.Length - 1);
        var cx = alignRight ? x - width : x;
        foreach (var g in glyphs)
        {
            dc.DrawText(g, new Point(cx, baseline - g.Baseline));
            cx += g.WidthIncludingTrailingWhitespace + tracking;
        }
    }
}

/// <summary>The shared glass panel: soft drop shadow, top-lit gradient, hairline rim brighter at the top.</summary>
internal sealed class PanelStyle
{
    private readonly Brush _fill, _shadow;
    private readonly Pen _rim;

    public PanelStyle(double opacity)
    {
        var a = (byte)(255 * Math.Clamp(opacity, 0.2, 1.0));
        var t = HudPalette.PanelTop;
        var b = HudPalette.PanelBottom;
        var fill = new LinearGradientBrush(Color.FromArgb(a, t.R, t.G, t.B), Color.FromArgb(a, b.R, b.G, b.B), 90);
        fill.Freeze();
        _fill = fill;
        _shadow = HudPalette.Frozen(Color.FromArgb((byte)(a * 0.30), 0, 0, 0));
        var rim = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF), 0),
            new(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 0.35),
            new(Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF), 1),
        }, 90);
        rim.Freeze();
        _rim = new Pen(rim, 1);
        _rim.Freeze();
    }

    public void Draw(DrawingContext dc, Rect r)
    {
        const double rad = HudPalette.PanelRadius;
        dc.DrawRoundedRectangle(_shadow, null, new Rect(r.X - 0.5, r.Y + 1.5, r.Width + 1, r.Height + 1), rad + 0.5, rad + 0.5);
        dc.DrawRoundedRectangle(_fill, null, r, rad, rad);
        dc.DrawRoundedRectangle(null, _rim, new Rect(r.X + 0.5, r.Y + 0.5, r.Width - 1, r.Height - 1), rad - 0.5, rad - 0.5);
    }
}
