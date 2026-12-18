using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using RaceEngineer.Core;
using RaceEngineer.Core.Coaching;

namespace RaceEngineer.App;

/// <summary>
/// Transparent, top-most, click-through HUD. Two global hotkeys: show/hide, and interactive mode
/// (drag to move, delete the personal best). Needs the game in borderless-window mode.
/// </summary>
public partial class OverlayWindow : Window
{
    private static readonly Brush Purple = Frozen(0xB3, 0x6B, 0xFF);
    private static readonly Brush Green = Frozen(0x3D, 0xDC, 0x84);
    private static readonly Brush Amber = Frozen(0xFF, 0xC2, 0x3D);
    private static readonly Brush Dim = Frozen(0x7C, 0x8C, 0x99);
    private static readonly Brush Ink = Frozen(0xE8, 0xEE, 0xF2);
    private static readonly Brush Idle = Frozen(0x33, 0x44, 0x52);
    private static readonly Brush Cold = Frozen(0x5A, 0xB0, 0xFF);
    private static readonly Brush Hot = Frozen(0xFF, 0x6B, 0x4A);

    private const int HotkeyToggle = 1, HotkeyInteract = 2;
    private readonly OverlaySettings _settings;
    private readonly TireCell[] _tires = [new("FL"), new("FR"), new("RL"), new("RR")];
    private IntPtr _hwnd;
    private bool _interactive;

    public event Action? DeletePersonalBestRequested;
    public event Action<double, double>? Moved;
    public event Action<string>? HotkeyFailed;

    public OverlayWindow(OverlaySettings settings)
    {
        _settings = settings;
        InitializeComponent();
        Left = settings.Left;
        Top = settings.Top;
        // Only the panel is translucent; text stays fully opaque so it reads over any scenery.
        var alpha = (byte)(255 * Math.Clamp(settings.Opacity, 0.2, 1.0));
        Frame.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x0E, 0x1A, 0x24));
        Scale.ScaleX = Scale.ScaleY = Math.Clamp(settings.Scale, 0.6, 2.5);
        foreach (var t in _tires) Tires.Children.Add(t.Element);
        SourceInitialized += OnSourceInitialized;
        MouseLeftButtonDown += (_, e) =>
        {
            if (_interactive && e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
    }

    public bool IsInteractive => _interactive;

    public void ToggleVisible()
    {
        if (IsVisible) Hide();
        else Show();
    }

    public void SetInteractive(bool on)
    {
        _interactive = on;
        var ex = GetWindowLong(_hwnd, GwlExStyle);
        ex = on ? ex & ~(WsExTransparent | WsExNoActivate) : ex | WsExTransparent | WsExNoActivate;
        SetWindowLong(_hwnd, GwlExStyle, ex);
        InteractPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Frame.BorderThickness = new Thickness(on ? 1 : 0);
        if (!on) Moved?.Invoke(Left, Top);
    }

    public void Apply(OverlayState s)
    {
        LapLabel.Text = s.LapNumber is { } n ? $"LAP {n}" : "LAP —";
        LapTime.Text = s.LastLapTime is { } t ? FormatLap(t) : "-:--.---";
        PbTime.Text = s.PersonalBest is { } pb ? FormatLap(pb) : "—";
        SetDelta(DeltaBest, s.DeltaBest);
        SetDelta(DeltaPrev, s.DeltaPrevious);

        Stripe.Background = s.LastLapTime is null ? Idle
            : s.LastLapWasPersonalBest ? Purple
            : s.DeltaBest is { } db ? (db <= 0 ? Green : Amber)
            : s.DeltaPrevious is { } dp ? (dp <= 0 ? Green : Amber)
            : Idle;

        Corners.ItemsSource = s.TopCorners.Select(c => new
        {
            c.Name,
            Delta = $"+{c.TimeDelta:0.00}",
            c.Note,
        }).ToList();
        NoCorners.Visibility = s.TopCorners.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (s.TopCorners.Count == 0 && s.LastLapTime is not null)
            NoCorners.Text = s.DeltaBest is null && s.DeltaPrevious is null ? "下一圈开始逐弯对比" : "没有明显丢时间的弯";

        Advice.Text = s.Advice ?? "—";
        Advice.Foreground = s.Advice is null ? Dim : Ink;
        Fuel.Text = s.FuelLaps is { } f ? f.ToString(f < 10 ? "0.0" : "0") : "—";
        Fuel.Foreground = s.FuelLaps is < 2f ? Amber : Ink;

        if (s.TireTempC is { } temps)
        {
            float[] tc = [temps.FL, temps.FR, temps.RL, temps.RR];
            float?[] wear = s.TireWear is { } w ? [w.FL, w.FR, w.RL, w.RR] : [null, null, null, null];
            for (var i = 0; i < 4; i++) _tires[i].Set(tc[i], wear[i]);
        }

        Status.Text = s.Combo is null ? s.Status : $"{s.Status} · {s.Combo}";
    }

    private static void SetDelta(TextBlock tb, float? delta)
    {
        if (delta is not { } d)
        {
            tb.Text = "—";
            tb.Foreground = Dim;
            return;
        }
        tb.Text = d.ToString("+0.000;-0.000");
        tb.Foreground = d <= 0 ? Green : Amber;
    }

    private static string FormatLap(float seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds:000}";
    }

    private void DeletePb_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "删除当前车+赛道组合的个人最佳圈？下一条有效圈会成为新的参考。", "RaceEngineer",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            DeletePersonalBestRequested?.Invoke();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        SetWindowLong(_hwnd, GwlExStyle, GetWindowLong(_hwnd, GwlExStyle) | WsExTransparent | WsExLayered | WsExToolWindow | WsExNoActivate);
        HwndSource.FromHwnd(_hwnd)!.AddHook(WndProc);
        Register(HotkeyToggle, _settings.ToggleHotkey);
        Register(HotkeyInteract, _settings.InteractHotkey);
    }

    private void Register(int id, string spec)
    {
        if (!TryParseHotkey(spec, out var mods, out var vk) || !RegisterHotKey(_hwnd, id, mods | ModNoRepeat, vk))
            HotkeyFailed?.Invoke(spec);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmHotkey = 0x0312;
        if (msg == WmHotkey)
        {
            switch (wParam.ToInt32())
            {
                case HotkeyToggle: ToggleVisible(); break;
                case HotkeyInteract:
                    if (!IsVisible) Show();
                    SetInteractive(!_interactive);
                    break;
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        UnregisterHotKey(_hwnd, HotkeyToggle);
        UnregisterHotKey(_hwnd, HotkeyInteract);
        base.OnClosed(e);
    }

    internal static bool TryParseHotkey(string spec, out uint mods, out uint vk)
    {
        mods = 0;
        vk = 0;
        foreach (var raw in spec.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= 0x2; break;
                case "alt": mods |= 0x1; break;
                case "shift": mods |= 0x4; break;
                case "win": mods |= 0x8; break;
                default:
                    if (!Enum.TryParse<Key>(raw, true, out var key)) return false;
                    vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                    break;
            }
        }
        return vk != 0;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>One tire: temperature number tinted cold/ok/hot, wear as a thin bar.</summary>
    private sealed class TireCell
    {
        private readonly TextBlock _temp;
        private readonly Border _wearFill;
        private readonly Border _wearTrack;

        public FrameworkElement Element { get; }

        public TireCell(string name)
        {
            _temp = new TextBlock
            {
                FontFamily = new FontFamily("Bahnschrift SemiCondensed, Bahnschrift"),
                FontSize = 13,
                Foreground = Dim,
                Text = "—",
                HorizontalAlignment = HorizontalAlignment.Center,
                ToolTip = name,
            };
            _wearFill = new Border { Background = Ink, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            _wearTrack = new Border { Height = 2, Width = 34, Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), Child = _wearFill };
            var stack = new StackPanel { Margin = new Thickness(3, 1, 3, 2) };
            stack.Children.Add(_temp);
            stack.Children.Add(_wearTrack);
            Element = new Border
            {
                Width = 42,
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)),
                Child = stack,
            };
        }

        public void Set(float tempC, float? wear)
        {
            _temp.Text = $"{tempC:0}°";
            // Rough window for road-racing tires; display only (never spoken).
            _temp.Foreground = tempC < 65 ? Cold : tempC > 105 ? Hot : Ink;
            _wearTrack.Visibility = wear is null ? Visibility.Collapsed : Visibility.Visible;
            if (wear is { } w)
            {
                // Bar shows remaining tread: full = new.
                _wearFill.Width = 34 * Math.Clamp(1 - w, 0, 1);
                _wearFill.Background = w > 0.7 ? Amber : Ink;
            }
        }
    }

    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExLayered = 0x80000, WsExNoActivate = 0x08000000;
    private const uint ModNoRepeat = 0x4000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);
    private static long GetWindowLong(IntPtr hWnd, int nIndex) => GetWindowLongPtr(hWnd, nIndex).ToInt64();
    private static void SetWindowLong(IntPtr hWnd, int nIndex, long value) => SetWindowLongPtr(hWnd, nIndex, new IntPtr(value));
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
