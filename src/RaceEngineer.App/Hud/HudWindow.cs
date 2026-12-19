using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using RaceEngineer.Core;

namespace RaceEngineer.App.Hud;

/// <summary>
/// Transparent, click-through strip of live gauges: G meter | shift lights + inputs + speed | tyres and dampers.
/// Redraws on the compositor's frame tick only while visible and only when something changed.
/// </summary>
public sealed class HudWindow : Window
{
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(1.5);

    private readonly HudSettings _settings;
    private readonly GMeter _g;
    private readonly InputCluster _inputs;
    private readonly TyreBlock _tyres;
    private readonly Border _frame;
    private IntPtr _hwnd;
    private bool _interactive, _rendering, _stale = true;

    public HudFeed Feed { get; } = new();
    public event Action<double, double>? Moved;

    public HudWindow(HudSettings settings)
    {
        _settings = settings;
        Title = "RaceEngineer HUD";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;

        _g = new GMeter(settings.Opacity);
        _inputs = new InputCluster(settings.Opacity, settings.ShiftAt, settings.TraceSeconds) { Margin = new Thickness(10, 0, 10, 0) };
        _tyres = new TyreBlock(settings.Opacity, settings.TyreCold, settings.TyreHot);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_g);
        row.Children.Add(_inputs);
        row.Children.Add(_tyres);

        var scale = Math.Clamp(settings.Scale, 0.5, 2.5);
        _frame = new Border
        {
            Child = row,
            Padding = new Thickness(6),
            BorderBrush = HudPalette.Hairline,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            LayoutTransform = new ScaleTransform(scale, scale),
            Opacity = 0.45,
        };
        Content = _frame;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ClickThrough.Apply(_hwnd);
        };
        Loaded += (_, _) => PlaceInitially();
        IsVisibleChanged += (_, _) => SetRendering(IsVisible);
        MouseLeftButtonDown += (_, e) =>
        {
            if (_interactive && e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
    }

    public bool IsInteractive => _interactive;

    public void SetInteractive(bool on)
    {
        if (_hwnd == IntPtr.Zero) return;
        _interactive = on;
        ClickThrough.SetInteractive(_hwnd, on);
        _frame.BorderThickness = new Thickness(on ? 1 : 0);
        // Needs a hit-testable background to be draggable between the gauges.
        _frame.Background = on ? HudPalette.Frozen(Color.FromArgb(0x01, 0, 0, 0)) : Brushes.Transparent;
        if (!on) Moved?.Invoke(Left, Top);
    }

    private void PlaceInitially()
    {
        if (_settings.Left is { } x && _settings.Top is { } y)
        {
            Left = x;
            Top = y;
            return;
        }
        // Default: centred, a little above the bottom of the primary screen's work area.
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Bottom - ActualHeight - 48;
    }

    private void SetRendering(bool on)
    {
        if (on == _rendering) return;
        _rendering = on;
        if (on) CompositionTarget.Rendering += OnFrame;
        else CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var batch = Feed.Drain();
        if (batch.Count > 0)
        {
            foreach (var s in batch)
            {
                _g.Push(s);
                _inputs.Push(s);
            }
            _tyres.Push(batch[^1]);
            if (_stale)
            {
                _stale = false;
                _frame.Opacity = 1;
            }
            Redraw();
            return;
        }

        if (!_stale && Feed.SinceLastSample > StaleAfter)
        {
            // Menu, pause or Data Out off: dim the strip and drop live values.
            _stale = true;
            _frame.Opacity = 0.45;
            _g.Reset();
            _inputs.Reset();
            _tyres.Reset();
            Redraw();
            return;
        }

        // Keep the trail fading and the shift light strobing between packets.
        if (_g.Animating) _g.InvalidateVisual();
        if (_inputs.Animating) _inputs.InvalidateVisual();
    }

    private void Redraw()
    {
        _g.InvalidateVisual();
        _inputs.InvalidateVisual();
        _tyres.InvalidateVisual();
    }

    protected override void OnClosed(EventArgs e)
    {
        SetRendering(false);
        base.OnClosed(e);
    }
}
