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

    private const int DebriefMaxChars = 360;
    private const int HotkeyToggle = 1, HotkeyInteract = 2, HotkeyRadioCheck = 3, HotkeyRaceStart = 4;
    private readonly OverlaySettings _settings;
    private readonly string? _radioCheckHotkey, _raceStartHotkey;
    private readonly TurnIndicator _turns;
    private IntPtr _hwnd;
    private bool _interactive;
    private double? _dockedBottom;

    public event Action? DeletePersonalBestRequested;
    public event Action<double, double>? Moved;
    public event Action<string>? HotkeyFailed;
    /// <summary>Hotkeys are registered here but act on every overlay window, so the app decides what they do.</summary>
    public event Action? ToggleHotkeyPressed;
    public event Action? InteractHotkeyPressed;
    public event Action? RadioCheckHotkeyPressed;
    public event Action? RaceStartHotkeyPressed;

    /// <param name="radioCheckHotkey">Registered only when not null (the strategist is off otherwise).</param>
    /// <param name="raceStartHotkey">Same: registered only when not null.</param>
    public OverlayWindow(OverlaySettings settings, string? radioCheckHotkey = null, string? raceStartHotkey = null)
    {
        _settings = settings;
        _radioCheckHotkey = radioCheckHotkey;
        _raceStartHotkey = raceStartHotkey;
        InitializeComponent();
        Left = settings.Left;
        Top = settings.Top;
        // Only the panel is translucent; text stays fully opaque so it reads over any scenery.
        var alpha = (byte)(255 * Math.Clamp(settings.Opacity, 0.2, 1.0));
        Frame.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x0E, 0x1A, 0x24));
        Scale.ScaleX = Scale.ScaleY = Math.Clamp(settings.Scale, 0.6, 2.5);
        IsHorizontal = string.Equals(settings.Layout, "horizontal", StringComparison.OrdinalIgnoreCase);
        if (IsHorizontal) ArrangeHorizontal();
        _turns = new TurnIndicator(TurnPanel, IsHorizontal);
        SourceInitialized += OnSourceInitialized;
        SizeChanged += OnSizeChanged;
        MouseLeftButtonDown += (_, e) =>
        {
            if (_interactive && e.ButtonState == MouseButtonState.Pressed)
            {
                _dockedBottom = null; // the driver moved it: stop pinning the bottom edge
                DragMove();
            }
        };
        // Hotkeys register in SourceInitialized, which otherwise only fires on first Show: do it now so the
        // radio-check hotkey works with Overlay.Enabled = false. It fires once; a later Show() doesn't repeat it.
        new WindowInteropHelper(this).EnsureHandle();
    }

    public bool IsInteractive => _interactive;
    public bool IsHorizontal { get; }

    /// <summary>Centres the overlay just above <paramref name="hud"/> (horizontal strip default spot).</summary>
    public void DockAbove(Window hud)
    {
        if (!IsVisible || !hud.IsVisible) return;
        Left = Math.Round(hud.Left + (hud.ActualWidth - ActualWidth) / 2);
        _dockedBottom = hud.Top + 4;
        Top = Math.Round(_dockedBottom.Value - ActualHeight);
        Moved?.Invoke(Left, Top);
    }

    /// <summary>Docked above the HUD, content growth (a debrief appearing) extends upwards so the bottom edge stays put.</summary>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_dockedBottom is { } bottom && IsHorizontal && e.HeightChanged)
            Top = Math.Round(bottom - ActualHeight);
    }

    /// <summary>
    /// One wide strip: lap time and deltas | turn ticker | corner insights | fuel, with the radio line and status
    /// underneath. Reuses the vertical layout's elements so <see cref="Apply"/> is shared.
    /// </summary>
    private void ArrangeHorizontal()
    {
        Frame.Width = 840;
        foreach (var e in new FrameworkElement[] { LapSection, CornerSection, RadioSection, DebriefPanel, StrategyRow, FuelSection, TurnPanel, Status, InteractPanel })
            ((Panel)e.Parent).Children.Remove(e);
        Body.Children.Clear();
        Body.Margin = new Thickness(12, 8, 12, 8);

        var top = new Grid();
        foreach (var width in new[] { new GridLength(250), GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        Place(top, LapSection, 0);
        Place(top, VerticalRule(), 1);
        TurnPanel.Orientation = Orientation.Vertical;
        TurnPanel.HorizontalAlignment = HorizontalAlignment.Center;
        Place(top, TurnPanel, 2);
        Place(top, VerticalRule(), 3);
        CornerSection.VerticalAlignment = VerticalAlignment.Center;
        Place(top, CornerSection, 4);
        Place(top, VerticalRule(), 5);
        FuelSection.MinWidth = 52;
        Place(top, FuelSection, 6);
        Body.Children.Add(top);
        // Strategy parts ride in the strip, one compact line under the fuel/corner columns.
        StrategyRow.Margin = new Thickness(0, 6, 0, 0);
        Body.Children.Add(StrategyRow);

        Body.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Rule"), Margin = new Thickness(0, 7, 0, 6) });
        Advice.LineHeight = 18;
        Body.Children.Add(RadioSection);
        Body.Children.Add(DebriefPanel);
        Status.Margin = new Thickness(0, 5, 0, 0);
        Body.Children.Add(Status);
        InteractPanel.Orientation = Orientation.Horizontal;
        InteractPanel.Margin = new Thickness(0, 6, 0, 0);
        if (InteractPanel.Children[0] is TextBlock hint)
        {
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(0, 0, 12, 0);
        }
        DeletePb.Margin = new Thickness(0);
        Body.Children.Add(InteractPanel);
    }

    private static void Place(Grid grid, UIElement e, int column)
    {
        Grid.SetColumn(e, column);
        grid.Children.Add(e);
    }

    private Border VerticalRule() => new()
    {
        Width = 1, Margin = new Thickness(14, 2, 14, 2), Background = (Brush)FindResource("Rule"),
    };

    public void ToggleVisible()
    {
        if (IsVisible) Hide();
        else Show();
    }

    public void SetInteractive(bool on)
    {
        _interactive = on;
        ClickThrough.SetInteractive(_hwnd, on);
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
            NoCorners.Text = s.DeltaBest is null && s.DeltaPrevious is null ? "Corner comparison starts next lap" : "Nothing big lost in the corners";

        Advice.Text = s.Advice ?? "—";
        Advice.Foreground = s.Advice is null ? Dim : Ink;
        Fuel.Text = s.FuelLaps is { } f ? f.ToString(f < 10 ? "0.0" : "0") : "—";
        Fuel.Foreground = s.FuelLaps is < 2f ? Amber : Ink;

        var strategy = StrategyText(s.Strategy);
        StrategyRow.Text = strategy;
        StrategyRow.Visibility = strategy.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        DebriefText.Text = s.Debrief is { Length: > DebriefMaxChars } d ? d[..DebriefMaxChars].TrimEnd() + "…" : s.Debrief ?? "";
        DebriefLabel.Text = s.DebriefSource is { Length: > 0 } src ? $"DEBRIEF · {src.ToUpperInvariant()}" : "DEBRIEF";
        DebriefPanel.Visibility = s.Debrief is null ? Visibility.Collapsed : Visibility.Visible;

        _turns.Set(s.CurrentCorner, s.CornerCount, s.CornerDeltas);

        Status.Text = s.Combo is null ? s.Status : $"{s.Status} · {s.Combo}";
    }

    /// <summary>"lap 4/15 · P3 · fuel 8.5 laps · FL 12 laps · pace +0.12 s/lap · box L14"; known parts only, empty when there is no snapshot.</summary>
    internal static string StrategyText(RaceEngineer.Core.Strategy.StrategySnapshot? s)
    {
        if (s is null) return "";
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var parts = new List<string>();
        if (s.RaceLap is { } rl && s.RaceLaps is { } rt) parts.Add($"lap {rl}/{rt}");
        if (s.Position is { } p) parts.Add($"P{p}");
        if (s.FuelLaps is { } f) parts.Add(string.Create(inv, $"fuel {f:0.#} laps"));
        if (s.TyreLapsToLimit is { } t) parts.Add(string.Create(inv, $"{(s.WorstTyre is { Length: > 0 } w ? w + " " : "tyre ")}{t:0.#} laps"));
        if (s.PaceSlope is { } d) parts.Add(string.Create(inv, $"pace {d:+0.00;-0.00;+0.00} s/lap"));
        if (s.BoxLap is { } b) parts.Add($"box L{b}");
        return string.Join(" · ", parts);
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
        if (MessageBox.Show(this, "Delete the personal best for this car + track? The next valid lap becomes the new reference.", "RaceEngineer",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            DeletePersonalBestRequested?.Invoke();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        ClickThrough.Apply(_hwnd);
        HwndSource.FromHwnd(_hwnd)!.AddHook(WndProc);
        Register(HotkeyToggle, _settings.ToggleHotkey);
        Register(HotkeyInteract, _settings.InteractHotkey);
        if (!string.IsNullOrWhiteSpace(_radioCheckHotkey)) Register(HotkeyRadioCheck, _radioCheckHotkey);
        if (!string.IsNullOrWhiteSpace(_raceStartHotkey)) Register(HotkeyRaceStart, _raceStartHotkey);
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
                case HotkeyToggle: ToggleHotkeyPressed?.Invoke(); break;
                case HotkeyInteract: InteractHotkeyPressed?.Invoke(); break;
                case HotkeyRadioCheck: RadioCheckHotkeyPressed?.Invoke(); break;
                case HotkeyRaceStart: RaceStartHotkeyPressed?.Invoke(); break;
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        UnregisterHotKey(_hwnd, HotkeyToggle);
        UnregisterHotKey(_hwnd, HotkeyInteract);
        UnregisterHotKey(_hwnd, HotkeyRadioCheck);
        UnregisterHotKey(_hwnd, HotkeyRaceStart);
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

    private const uint ModNoRepeat = 0x4000;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
