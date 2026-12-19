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

    private const int HotkeyToggle = 1, HotkeyInteract = 2;
    private readonly OverlaySettings _settings;
    private readonly TurnIndicator _turns;
    private IntPtr _hwnd;
    private bool _interactive;

    public event Action? DeletePersonalBestRequested;
    public event Action<double, double>? Moved;
    public event Action<string>? HotkeyFailed;
    /// <summary>Hotkeys are registered here but act on every overlay window, so the app decides what they do.</summary>
    public event Action? ToggleHotkeyPressed;
    public event Action? InteractHotkeyPressed;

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
        _turns = new TurnIndicator(TurnPanel);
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

        _turns.Set(s.CurrentCorner, s.CornerCount, s.CornerDeltas);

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

    private const uint ModNoRepeat = 0x4000;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
