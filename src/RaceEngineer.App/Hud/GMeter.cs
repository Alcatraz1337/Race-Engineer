using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace RaceEngineer.App.Hud;

/// <summary>
/// Friction circle. The dot shows the force the driver feels: braking pushes it up, a right-hander pushes
/// it left. A blue comet trail of the last ~1.2 s fades out behind it.
/// </summary>
public sealed class GMeter : FrameworkElement
{
    private const double W = 132, Radius = 44, FullScaleG = 2.0, TrailSeconds = 1.2;
    // FM8 can send ~200 packets/s; this covers the trail length with room to spare.
    private const int TrailCapacity = 512;
    private static readonly Point Center = new(W / 2, 56);

    /// <summary>Pre-built fade steps: index 0 = about to vanish, last = newest.</summary>
    private static readonly Pen[] TrailPens = Enumerable.Range(1, 24).Select(k =>
    {
        var life = k / 24.0;
        var c = HudPalette.ShiftColor;
        return HudPalette.Pen(HudPalette.Frozen(Color.FromArgb((byte)(230 * life * life), c.R, c.G, c.B)), 0.6 + 2.8 * life);
    }).ToArray();

    private readonly PanelStyle _panel;
    private readonly Brush _disc = HudPalette.Frozen(Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF));
    private readonly Pen _ring = HudPalette.Pen(HudPalette.Hairline, 1);
    private readonly Pen _outerRing = HudPalette.Pen(HudPalette.Unlit, 1.25);
    private readonly Pen _cross;
    private readonly (double X, double Y, long Ticks)[] _trail = new (double, double, long)[TrailCapacity];
    private int _head, _count;
    private double _x, _y; // smoothed, in g; x = felt lateral, y = felt longitudinal (forward = negative = up)
    private bool _hasData;
    private FormattedText? _readout;
    private double _readoutValue = double.NaN;

    public GMeter(double panelOpacity)
    {
        _panel = new PanelStyle(panelOpacity);
        Width = W;
        Height = HudPalette.PanelHeight + 4;
        var cross = new Pen(HudPalette.Faint, 1) { DashStyle = new DashStyle([2, 3], 0) };
        cross.Freeze();
        _cross = cross;
    }

    public void Push(in HudSample s)
    {
        if (s.LateralG is not { } lat || s.LongitudinalG is not { } lon) return;
        // Light smoothing: raw accelerometer data carries kerb and bump spikes.
        const double a = 0.35;
        var fx = -lat; // felt force is opposite to acceleration
        var fy = lon;  // braking (lon < 0) → dot moves up
        _x = _hasData ? _x + (fx - _x) * a : fx;
        _y = _hasData ? _y + (fy - _y) * a : fy;
        _hasData = true;
        _trail[_head] = (_x, _y, Stopwatch.GetTimestamp());
        _head = (_head + 1) % TrailCapacity;
        _count = Math.Min(_count + 1, TrailCapacity);
    }

    public void Reset()
    {
        _hasData = false;
        _count = 0;
    }

    /// <summary>True while the trail is still fading, so the HUD keeps redrawing during pauses.</summary>
    public bool Animating => _count > 0 && Stopwatch.GetElapsedTime(Newest.Ticks).TotalSeconds < TrailSeconds;

    private (double X, double Y, long Ticks) Newest => _trail[(_head - 1 + TrailCapacity) % TrailCapacity];

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _panel.Draw(dc, new Rect(1, 0, W - 2, HudPalette.PanelHeight));

        var c = Center;
        dc.DrawEllipse(_disc, _outerRing, c, Radius, Radius);
        dc.DrawEllipse(null, _ring, c, Radius / FullScaleG, Radius / FullScaleG);
        dc.DrawLine(_cross, new Point(c.X - Radius + 4, c.Y), new Point(c.X + Radius - 4, c.Y));
        dc.DrawLine(_cross, new Point(c.X, c.Y - Radius + 4), new Point(c.X, c.Y + Radius - 4));
        // Ring values on the vertical axis, just inside each ring.
        HudPalette.Label(dc, "1", c.X + 3, c.Y - Radius / FullScaleG + 9, dpi, size: 8);
        HudPalette.Label(dc, "2", c.X + 3, c.Y - Radius + 9, dpi, size: 8);

        if (_hasData)
        {
            // Trail: oldest first, each segment fainter and thinner the older it is.
            Point? prev = null;
            for (var i = _count - 1; i >= 0; i--)
            {
                var e = _trail[(_head - 1 - i + TrailCapacity * 2) % TrailCapacity];
                var age = Stopwatch.GetElapsedTime(e.Ticks).TotalSeconds;
                var p = ToScreen(c, e.X, e.Y);
                if (age < TrailSeconds && prev is { } q)
                {
                    var life = 1 - age / TrailSeconds;
                    dc.DrawLine(TrailPens[Math.Min(TrailPens.Length - 1, (int)(life * TrailPens.Length))], q, p);
                }
                prev = p;
            }
            var dot = ToScreen(c, _x, _y);
            dc.DrawEllipse(HudPalette.ShiftGlow, null, dot, 8, 8);
            dc.DrawEllipse(HudPalette.Ink, null, dot, 4, 4);
        }

        // Readout, centred under the circle.
        var g = _hasData ? Math.Round(Math.Sqrt(_x * _x + _y * _y), 2) : -1;
        if (_readout is null || g != _readoutValue)
        {
            _readoutValue = g;
            _readout = HudPalette.Text(g < 0 ? "—" : g.ToString("0.00"), HudPalette.Numbers, 16, g < 0 ? HudPalette.Dim : HudPalette.Ink, dpi);
        }
        const double baseline = HudPalette.PanelHeight - 11;
        const double unitW = 9.0;
        var x0 = W / 2 - (_readout.Width + 3 + unitW) / 2;
        dc.DrawText(_readout, new Point(x0, baseline - _readout.Baseline));
        HudPalette.Label(dc, "G", x0 + _readout.Width + 3, baseline, dpi);
    }

    private static Point ToScreen(Point c, double gx, double gy)
    {
        // Beyond full scale the dot rides the rim instead of leaving the gauge.
        var r = Math.Sqrt(gx * gx + gy * gy);
        var limit = FullScaleG * 1.04;
        if (r > limit)
        {
            gx *= limit / r;
            gy *= limit / r;
        }
        return new Point(c.X + gx / FullScaleG * Radius, c.Y + gy / FullScaleG * Radius);
    }
}
