using System.Windows;
using System.Windows.Media;

namespace RaceEngineer.App.Hud;

/// <summary>
/// The car from above: a faint body with four tyres tinted by temperature, each with its damper on the
/// outside. Damper fill = compression; amber near the bump stop, red when bottomed out.
/// </summary>
public sealed class TyreBlock : FrameworkElement
{
    private const double W = 172, PanelH = HudPalette.PanelHeight;
    private const double TyreW = 34, TyreH = 44, DamperW = 6, DamperGap = 7, Track = 40;
    private const double RowTop = 18, RowGap = 8;

    private readonly PanelStyle _panel;
    private readonly double _cold, _hot;
    private readonly Brush _body = HudPalette.Frozen(Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF));
    private readonly Pen _bodyEdge = HudPalette.Pen(HudPalette.Well, 1);
    private readonly Pen _axle = HudPalette.Pen(HudPalette.Well, 2);
    private readonly Pen _tick = HudPalette.Pen(HudPalette.Hairline, 1);
    private readonly Dictionary<Color, (Brush Fill, Pen Edge)> _tints = [];
    private HudSample? _last;

    public TyreBlock(double panelOpacity, double coldC, double hotC)
    {
        _panel = new PanelStyle(panelOpacity);
        _cold = coldC;
        _hot = hotC;
        Width = W;
        Height = PanelH + 4;
    }

    public void Push(in HudSample s) => _last = s;
    public void Reset() => _last = null;

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _panel.Draw(dc, new Rect(1, 0, W - 2, PanelH));

        var cx = W / 2;
        var leftTyre = cx - Track / 2 - TyreW;
        var rightTyre = cx + Track / 2;
        var frontY = RowTop;
        var rearY = RowTop + TyreH + RowGap;

        // Body and axles sit behind the tyres.
        dc.DrawRoundedRectangle(_body, _bodyEdge, new Rect(cx - Track / 2 - 4, frontY - 6, Track + 8, TyreH * 2 + RowGap + 12), 14, 14);
        dc.DrawLine(_axle, new Point(leftTyre + TyreW, frontY + TyreH / 2), new Point(rightTyre, frontY + TyreH / 2));
        dc.DrawLine(_axle, new Point(leftTyre + TyreW, rearY + TyreH / 2), new Point(rightTyre, rearY + TyreH / 2));

        float?[] temps = _last is { } s ? [s.TireTempC.FL, s.TireTempC.FR, s.TireTempC.RL, s.TireTempC.RR] : [null, null, null, null];
        float?[] susp = _last?.Suspension is { } q ? [q.FL, q.FR, q.RL, q.RR] : [null, null, null, null];

        for (var row = 0; row < 2; row++)
        {
            var y = row == 0 ? frontY : rearY;
            DrawTyre(dc, leftTyre, y, temps[row * 2], dpi);
            DrawTyre(dc, rightTyre, y, temps[row * 2 + 1], dpi);
            DrawDamper(dc, leftTyre - DamperGap - DamperW, y, susp[row * 2]);
            DrawDamper(dc, rightTyre + TyreW + DamperGap, y, susp[row * 2 + 1]);
        }

        HudPalette.Label(dc, "°C", W - 12, PanelH - 9, dpi, alignRight: true, size: 8);
    }

    private void DrawTyre(DrawingContext dc, double x, double y, float? tempC, double dpi)
    {
        var rect = new Rect(x, y, TyreW, TyreH);
        if (tempC is not { } t)
        {
            dc.DrawRoundedRectangle(HudPalette.Well, _tick, rect, 9, 9);
            var dash = HudPalette.Text("—", HudPalette.Numbers, 15, HudPalette.Dim, dpi);
            dc.DrawText(dash, new Point(rect.X + (rect.Width - dash.Width) / 2, rect.Y + (rect.Height - dash.Height) / 2));
            return;
        }
        var (fill, edge) = Tint(TempColor(t));
        dc.DrawRoundedRectangle(fill, edge, rect, 9, 9);
        var value = HudPalette.Text($"{t:0}", HudPalette.Numbers, 17, HudPalette.Ink, dpi);
        var baseline = rect.Y + rect.Height / 2 + value.Baseline * 0.36;
        dc.DrawText(value, new Point(rect.X + (rect.Width - value.Width) / 2, baseline - value.Baseline));
    }

    private void DrawDamper(DrawingContext dc, double x, double y, float? travel)
    {
        var body = new Rect(x, y + 2, DamperW, TyreH - 4);
        dc.DrawRoundedRectangle(HudPalette.Well, null, body, 3, 3);
        var midY = body.Y + body.Height / 2;
        dc.DrawLine(_tick, new Point(x - 2, midY), new Point(x + DamperW + 2, midY));
        if (travel is not { } v) return;

        v = Math.Clamp(v, 0f, 1f);
        var brush = v >= 0.98f ? HudPalette.Brake : v >= 0.85f ? HudPalette.Amber : HudPalette.Soft;
        var h = body.Height * v;
        if (h > 1) dc.DrawRoundedRectangle(brush, null, new Rect(body.X, body.Bottom - h, DamperW, h), 3, 3);
    }

    private Color TempColor(float t) =>
        t < _cold ? HudPalette.ColdColor
        : t <= _hot ? HudPalette.GreenColor
        : t <= _hot + 15 ? HudPalette.AmberColor
        : HudPalette.RedColor;

    private (Brush Fill, Pen Edge) Tint(Color c)
    {
        if (!_tints.TryGetValue(c, out var t))
        {
            var fill = new LinearGradientBrush(Color.FromArgb(0x58, c.R, c.G, c.B), Color.FromArgb(0x22, c.R, c.G, c.B), 90);
            fill.Freeze();
            t = (fill, HudPalette.Pen(HudPalette.Frozen(Color.FromArgb(0xD0, c.R, c.G, c.B)), 1.25));
            _tints[c] = t;
        }
        return t;
    }
}
