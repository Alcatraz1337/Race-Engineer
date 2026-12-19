using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RaceEngineer.App;

/// <summary>
/// Vertical turn ticker: next turn above, current turn large in the middle, previous below, each tinted by the
/// time it lost or gained on the last lap. Slides up one row when the car moves on to the next turn.
/// </summary>
public sealed class TurnIndicator
{
    private const double RowHeight = 24;
    private static readonly Brush Red = Frozen(0xFF, 0x5A, 0x4A);
    private static readonly Brush Amber = Frozen(0xFF, 0xC2, 0x3D);
    private static readonly Brush Green = Frozen(0x3D, 0xDC, 0x84);
    private static readonly Brush Ink = Frozen(0xE8, 0xEE, 0xF2);
    private static readonly Brush Dim = Frozen(0x7C, 0x8C, 0x99);
    private static readonly FontFamily Num = new("Bahnschrift SemiCondensed, Bahnschrift, Consolas");

    // Rows top to bottom: turn +2, +1 (next), 0 (current), −1 (previous), −2. Rows 1..3 are visible.
    private static readonly int[] Offsets = [2, 1, 0, -1, -2];
    private readonly TextBlock[] _rows = new TextBlock[5];
    private readonly TranslateTransform _slide = new(0, -RowHeight);
    private readonly TextBlock _delta;
    private int? _current;
    private int _count;
    private IReadOnlyDictionary<int, float> _deltas = new Dictionary<int, float>();

    public TurnIndicator(Panel host)
    {
        var column = new StackPanel { RenderTransform = _slide };
        for (var i = 0; i < _rows.Length; i++)
        {
            var center = Offsets[i] == 0;
            _rows[i] = new TextBlock
            {
                Height = RowHeight,
                FontFamily = Num,
                FontSize = center ? 22 : 13,
                FontWeight = center ? FontWeights.SemiBold : FontWeights.Normal,
                Opacity = center ? 1 : 0.55,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0, center ? 0 : 5, 0, 0),
            };
            column.Children.Add(_rows[i]);
        }
        var viewport = new Canvas { Width = 40, Height = RowHeight * 3, ClipToBounds = true };
        viewport.Children.Add(column);
        column.Width = viewport.Width;

        _delta = new TextBlock
        {
            FontFamily = Num,
            FontSize = 13,
            MinWidth = 40,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
        };
        host.Children.Add(viewport);
        host.Children.Add(_delta);
        Render();
    }

    public void Set(int? current, int count, IReadOnlyDictionary<int, float> deltas)
    {
        var advanced = _current is { } old && current is { } now && count > 1 && now == Wrap(old + 1, count);
        var changed = current != _current || count != _count || !ReferenceEquals(deltas, _deltas);
        _current = current;
        _count = count;
        _deltas = deltas;
        if (!changed) return;
        Render();
        if (advanced)
        {
            // New layout starts one row lower (looks like the old one) and slides up into place.
            var slide = new DoubleAnimation(-2 * RowHeight, -RowHeight, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            };
            _slide.BeginAnimation(TranslateTransform.YProperty, slide);
        }
    }

    private void Render()
    {
        for (var i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            if (_current is not { } c || _count == 0)
            {
                row.Text = Offsets[i] == 0 ? "T—" : "";
                row.Foreground = Dim;
                continue;
            }
            // With fewer turns than rows, don't repeat the current turn above/below itself.
            var hide = Offsets[i] != 0 && Math.Abs(Offsets[i]) >= _count;
            var n = Wrap(c + Offsets[i], _count);
            row.Text = hide ? "" : $"T{n}";
            row.Foreground = Tint(n, Offsets[i] == 0);
        }

        if (_current is { } cur && _deltas.TryGetValue(cur, out var d))
        {
            _delta.Text = d.ToString("+0.00;-0.00");
            _delta.Foreground = Tint(cur, true);
        }
        else
        {
            _delta.Text = "";
        }
    }

    /// <summary>Red = clear loss, amber = small loss, green = gain, neutral when within a few hundredths.</summary>
    private Brush Tint(int turn, bool isCurrent)
    {
        if (!_deltas.TryGetValue(turn, out var d)) return isCurrent ? Ink : Dim;
        return d >= 0.10f ? Red : d >= 0.03f ? Amber : d <= -0.03f ? Green : Ink;
    }

    private static int Wrap(int n, int count) => ((n - 1) % count + count) % count + 1;

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
