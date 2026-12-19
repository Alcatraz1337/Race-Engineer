using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace RaceEngineer.App.Hud;

/// <summary>
/// Centre panel. Across the top, a shift-light ramp whose segments grow taller to the right; the lit part
/// warms from green to red with rpm and the whole ramp strobes blue at the shift point. Below: the
/// throttle/brake/steer trace with live pedal bars, then gear, speed and rpm.
/// </summary>
public sealed class InputCluster : FrameworkElement
{
    private const double W = 540, Pad = 14;
    private const double PanelH = HudPalette.PanelHeight;
    private const int Segments = 32;
    private const double SegGap = 4, SegMinH = 4, SegMaxH = 11, RampBottom = 25;
    private const double ContentTop = 36, ContentBottom = PanelH - 14;
    private const double WellLeft = Pad, WellRight = 292;
    private const double PedalX = 302, PedalW = 6, PedalPitch = 12;
    private const double DividerX = 336;
    private const double RpmFloor = 0.40; // ramp starts lighting at 40% of the tach
    private const int FlashMs = 90;       // ~5.5 Hz strobe

    private readonly double _shiftAt;
    private readonly double _traceSeconds;
    private readonly PanelStyle _panel;
    private readonly Rect[] _segments = new Rect[Segments];
    private readonly Rect _rampBounds;
    private readonly Pen _throttlePen = HudPalette.Pen(HudPalette.Throttle, 1.8);
    private readonly Pen _brakePen = HudPalette.Pen(HudPalette.Brake, 1.8);
    private readonly Pen _steerPen = HudPalette.Pen(HudPalette.Soft, 1.4);
    private readonly Pen _gridPen = HudPalette.Pen(HudPalette.Well, 1);
    private readonly Pen _midPen;
    private readonly Pen _dividerPen = HudPalette.Pen(HudPalette.Hairline, 1);
    private readonly Pen _dotRing;

    // Trace history (game clock), ring buffer.
    private readonly long[] _t;
    private readonly float[] _thr, _brk, _str;
    private int _head, _count;

    private HudSample? _last;
    /// <summary>Last real gear; neutral blips during a shift (~0.1–0.2 s) keep showing it instead of flashing "N".</summary>
    private (int Gear, long AtMs) _gearHeld = (0, long.MinValue);
    private const long ShiftBlipMs = 400;
    private float _observedPeakRpm;
    private Color _rpmColor = HudPalette.GreenColor;
    private SolidColorBrush _rpmBrush = HudPalette.Frozen(HudPalette.GreenColor);
    private FormattedText? _speedText, _gearText, _rpmText;
    private int _speedShown = int.MinValue, _gearShown = int.MinValue, _rpmShown = int.MinValue;

    public InputCluster(double panelOpacity, double shiftAt, double traceSeconds)
    {
        _shiftAt = Math.Clamp(shiftAt, 0.6, 1.0);
        _traceSeconds = Math.Clamp(traceSeconds, 2, 20);
        _panel = new PanelStyle(panelOpacity);
        Width = W;
        Height = PanelH + 4;

        var mid = new Pen(HudPalette.Faint, 1) { DashStyle = new DashStyle([3, 4], 0) };
        mid.Freeze();
        _midPen = mid;
        _dotRing = HudPalette.Pen(HudPalette.Frozen(HudPalette.PanelBottom), 1.5);

        var pitch = (W - Pad * 2 + SegGap) / Segments;
        for (var i = 0; i < Segments; i++)
        {
            var h = SegMinH + (SegMaxH - SegMinH) * Math.Pow(i / (double)(Segments - 1), 1.3);
            _segments[i] = new Rect(Pad + i * pitch, RampBottom - h, pitch - SegGap, h);
        }
        _rampBounds = new Rect(Pad, RampBottom - SegMaxH, W - Pad * 2, SegMaxH);

        // At most one stored sample per MinSpacingMs, plus headroom.
        var cap = (int)(_traceSeconds * 1000 / MinSpacingMs) + 64;
        _t = new long[cap];
        _thr = new float[cap];
        _brk = new float[cap];
        _str = new float[cap];
    }

    /// <summary>Stored samples are at least this far apart; closer ones overwrite the newest entry.</summary>
    private const long MinSpacingMs = 8;

    public void Push(in HudSample s)
    {
        var newest = _count > 0 ? _t[(_head - 1 + _t.Length) % _t.Length] : long.MinValue;
        if (_count > 0 && s.TimestampMs < newest)
            _count = 0; // rewind or new session: start the trace over

        // The game can send several packets per tick (FM8: ~200/s, often with the same timestamp).
        // Keep the history time-based so the window always holds the full trace length.
        int slot;
        if (_count > 0 && s.TimestampMs - newest < MinSpacingMs)
            slot = (_head - 1 + _t.Length) % _t.Length;
        else
        {
            slot = _head;
            _head = (_head + 1) % _t.Length;
            _count = Math.Min(_count + 1, _t.Length);
            _t[slot] = s.TimestampMs;
        }
        _thr[slot] = s.Throttle;
        _brk[slot] = s.Brake;
        _str[slot] = s.Steer;
        _observedPeakRpm = Math.Max(_observedPeakRpm, s.Rpm);
        if (s.Gear != 0) _gearHeld = (s.Gear, s.TimestampMs);
        _last = s;
    }

    /// <summary>No telemetry: clear live values so nothing keeps flashing over a pause menu.</summary>
    public void Reset()
    {
        _last = null;
        _count = 0;
        _gearHeld = (0, long.MinValue);
    }

    public bool Animating => _last is { } s && ShiftNow(s);

    private double MaxRpm(in HudSample s) => s.MaxRpm ?? Math.Max(6000, _observedPeakRpm * 1.03);

    /// <summary>0 = ramp empty, 1 = ramp full (the shift point).</summary>
    private double RampFraction(in HudSample s) =>
        Math.Clamp((s.Rpm / MaxRpm(s) - RpmFloor) / (_shiftAt - RpmFloor), 0, 1);

    /// <summary>Only on power: rev-matched downshifts under braking would otherwise set it off.</summary>
    private bool ShiftNow(in HudSample s) => s.Gear > 0 && s.Throttle > 0.5f && s.Rpm >= MaxRpm(s) * _shiftAt;

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _panel.Draw(dc, new Rect(1, 0, W - 2, PanelH));
        DrawRamp(dc);
        DrawTrace(dc);
        DrawPedals(dc, dpi);
        dc.DrawLine(_dividerPen, new Point(DividerX, ContentTop + 4), new Point(DividerX, ContentBottom - 4));
        DrawReadouts(dc, dpi);
    }

    private void DrawRamp(DrawingContext dc)
    {
        if (_last is not { } s)
        {
            foreach (var r in _segments) dc.DrawRoundedRectangle(HudPalette.Unlit, null, r, 1.5, 1.5);
            return;
        }

        if (ShiftNow(s))
        {
            var on = Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency / FlashMs % 2 == 0;
            if (on)
            {
                var glow = _rampBounds;
                glow.Inflate(5, 4);
                dc.DrawRoundedRectangle(HudPalette.ShiftGlow, null, glow, 6, 6);
            }
            foreach (var r in _segments) dc.DrawRoundedRectangle(on ? HudPalette.Shift : HudPalette.Unlit, null, r, 1.5, 1.5);
            return;
        }

        var f = RampFraction(s);
        var color = f < 0.55 ? HudPalette.GreenColor
            : f < 0.8 ? HudPalette.Lerp(HudPalette.GreenColor, HudPalette.AmberColor, (f - 0.55) / 0.25)
            : HudPalette.Lerp(HudPalette.AmberColor, HudPalette.RedColor, (f - 0.8) / 0.2);
        if (color != _rpmColor)
        {
            _rpmColor = color;
            _rpmBrush = HudPalette.Frozen(color);
        }
        var lit = (int)Math.Ceiling(f * Segments);
        for (var i = 0; i < Segments; i++)
            dc.DrawRoundedRectangle(i < lit ? _rpmBrush : HudPalette.Unlit, null, _segments[i], 1.5, 1.5);
    }

    private void DrawTrace(DrawingContext dc)
    {
        var well = new Rect(WellLeft, ContentTop, WellRight - WellLeft, ContentBottom - ContentTop);
        dc.DrawRoundedRectangle(HudPalette.Well, null, well, 8, 8);

        var left = well.Left + 8;
        var right = well.Right - 8;
        var top = well.Top + 7;
        var bottom = well.Bottom - 7;
        var mid = (top + bottom) / 2;
        dc.DrawLine(_gridPen, new Point(left, top + (bottom - top) * 0.25), new Point(right, top + (bottom - top) * 0.25));
        dc.DrawLine(_gridPen, new Point(left, top + (bottom - top) * 0.75), new Point(right, top + (bottom - top) * 0.75));
        dc.DrawLine(_midPen, new Point(left, mid), new Point(right, mid));
        if (_count < 2) return;

        dc.PushClip(new RectangleGeometry(new Rect(left - 1, top - 4, right - left + 6, bottom - top + 8)));
        var newest = _t[(_head - 1 + _t.Length) % _t.Length];
        var spanMs = _traceSeconds * 1000;
        double X(int i) => right - (newest - _t[i]) / spanMs * (right - left);
        double Pedal(float v) => bottom - v * (bottom - top);
        double Steer(float v) => mid - v * (bottom - top) / 2;

        var start = 0;
        for (; start < _count - 1; start++)
            if (newest - _t[Index(start + 1)] < spanMs) break;

        dc.DrawGeometry(HudPalette.ThrottleFill, null, Area(start, i => Pedal(_thr[i]), X, bottom, left));
        dc.DrawGeometry(HudPalette.BrakeFill, null, Area(start, i => Pedal(_brk[i]), X, bottom, left));
        dc.DrawGeometry(null, _steerPen, Line(start, i => Steer(_str[i]), X, left));
        dc.DrawGeometry(null, _throttlePen, Line(start, i => Pedal(_thr[i]), X, left));
        dc.DrawGeometry(null, _brakePen, Line(start, i => Pedal(_brk[i]), X, left));

        var n = Index(_count - 1);
        dc.DrawEllipse(HudPalette.Soft, _dotRing, new Point(right, Steer(_str[n])), 3.2, 3.2);
        dc.DrawEllipse(HudPalette.Throttle, _dotRing, new Point(right, Pedal(_thr[n])), 3.2, 3.2);
        dc.DrawEllipse(HudPalette.Brake, _dotRing, new Point(right, Pedal(_brk[n])), 3.2, 3.2);
        dc.Pop();
    }

    /// <summary>i-th oldest sample → ring index.</summary>
    private int Index(int i) => (_head - _count + i + _t.Length * 2) % _t.Length;

    /// <summary>
    /// When there's less history than the window (session start, after a menu or pause), the oldest value is
    /// held flat back to <paramref name="left"/> so the trace always spans the full chart.
    /// </summary>
    private StreamGeometry Line(int start, Func<int, double> y, Func<int, double> x, double left)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            var i0 = Index(start);
            c.BeginFigure(new Point(Math.Min(left, x(i0)), y(i0)), false, false);
            if (x(i0) > left) c.LineTo(new Point(x(i0), y(i0)), true, true);
            for (var k = start + 1; k < _count; k++)
            {
                var i = Index(k);
                c.LineTo(new Point(x(i), y(i)), true, true);
            }
        }
        g.Freeze();
        return g;
    }

    private StreamGeometry Area(int start, Func<int, double> y, Func<int, double> x, double baseline, double left)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            var i0 = Index(start);
            var x0 = Math.Min(left, x(i0));
            c.BeginFigure(new Point(x0, baseline), true, true);
            c.LineTo(new Point(x0, y(i0)), false, false);
            for (var k = start; k < _count; k++)
            {
                var i = Index(k);
                c.LineTo(new Point(x(i), y(i)), false, false);
            }
            c.LineTo(new Point(x(Index(_count - 1)), baseline), false, false);
        }
        g.Freeze();
        return g;
    }

    /// <summary>Live throttle and brake as two slim bars beside the trace's "now" edge.</summary>
    private void DrawPedals(DrawingContext dc, double dpi)
    {
        var top = ContentTop;
        var bottom = ContentBottom - 13;
        DrawBar(dc, PedalX, top, bottom, _last?.Throttle ?? 0, HudPalette.Throttle);
        DrawBar(dc, PedalX + PedalPitch, top, bottom, _last?.Brake ?? 0, HudPalette.Brake);
        HudPalette.Label(dc, "T", PedalX + PedalW / 2 - 2.5, ContentBottom, dpi);
        HudPalette.Label(dc, "B", PedalX + PedalPitch + PedalW / 2 - 2.5, ContentBottom, dpi);
    }

    private static void DrawBar(DrawingContext dc, double x, double top, double bottom, double v, Brush fill)
    {
        dc.DrawRoundedRectangle(HudPalette.Well, null, new Rect(x, top, PedalW, bottom - top), 3, 3);
        var h = Math.Clamp(v, 0, 1) * (bottom - top);
        if (h > 1) dc.DrawRoundedRectangle(fill, null, new Rect(x, bottom - h, PedalW, h), 3, 3);
    }

    private void DrawReadouts(DrawingContext dc, double dpi)
    {
        var live = _last is not null;
        var speed = _last is { } s ? (int)Math.Round(Math.Max(0, s.SpeedKmh)) : -1;
        if (_speedText is null || speed != _speedShown)
        {
            _speedShown = speed;
            _speedText = HudPalette.Text(speed < 0 ? "—" : speed.ToString(), HudPalette.Digits, 64, live ? HudPalette.Ink : HudPalette.Dim, dpi);
        }
        var gear = _last is not { } ls ? int.MinValue
            : ls.Gear == 0 && ls.TimestampMs - _gearHeld.AtMs < ShiftBlipMs ? _gearHeld.Gear
            : ls.Gear;
        if (_gearText is null || gear != _gearShown)
        {
            _gearShown = gear;
            var label = gear switch { int.MinValue => "–", < 0 => "R", 0 => "N", _ => gear.ToString() };
            _gearText = HudPalette.Text(label, HudPalette.Digits, 44, live ? HudPalette.Soft : HudPalette.Dim, dpi);
        }
        var rpm = _last is { } r ? (int)(Math.Round(r.Rpm / 10) * 10) : -1;
        if (_rpmText is null || rpm != _rpmShown)
        {
            _rpmShown = rpm;
            _rpmText = HudPalette.Text(rpm < 0 ? "—" : rpm.ToString("N0"), HudPalette.Numbers, 13, live ? HudPalette.Soft : HudPalette.Dim, dpi);
        }

        const double labelBase = ContentTop + 8;
        const double numberBase = 96;
        var speedRight = W - Pad - 2;

        // Gear column.
        var gearLeft = DividerX + 16;
        HudPalette.Label(dc, "GEAR", gearLeft, labelBase, dpi);
        dc.DrawText(_gearText, new Point(gearLeft - 1, numberBase - _gearText.Baseline));

        // Speed column — the hero.
        HudPalette.Label(dc, "KM/H", speedRight, labelBase, dpi, alignRight: true);
        dc.DrawText(_speedText, new Point(speedRight - _speedText.Width, numberBase - _speedText.Baseline));

        // Rpm, quiet, under everything; tinted with the ramp so the two read together.
        HudPalette.Label(dc, "RPM", speedRight, ContentBottom, dpi, alignRight: true);
        var rpmRight = speedRight - 26;
        dc.DrawText(_rpmText, new Point(rpmRight - _rpmText.Width, ContentBottom - _rpmText.Baseline));
        if (live) dc.DrawEllipse(_last is { } l && ShiftNow(l) ? HudPalette.Shift : _rpmBrush, null,
            new Point(rpmRight - _rpmText.Width - 7, ContentBottom - 4), 2.5, 2.5);
    }
}
