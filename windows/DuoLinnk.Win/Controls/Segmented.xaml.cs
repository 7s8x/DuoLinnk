using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace DuoLinnk.Controls;

/// <summary>macOS 风格分段控件：圆角灰底 + 白色选中滑块。</summary>
public partial class Segmented : UserControl
{
    private string[] _items = Array.Empty<string>();
    private int _selected;
    private readonly List<Border> _cells = new();
    private readonly List<TextBlock> _labels = new();

    public event Action<int>? SelectionChanged;

    public Segmented()
    {
        InitializeComponent();
    }

    public int SelectedIndex => _selected;

    public string SelectedText => _selected >= 0 && _selected < _items.Length ? _items[_selected] : "";

    public bool IsEnabledVisual
    {
        get => Track.Opacity > 0.9;
        set
        {
            Track.Opacity = value ? 1 : 0.45;
            Track.IsHitTestVisible = value;
        }
    }

    public void SetItems(params string[] items)
    {
        _items = items;
        _selected = 0;
        Host.Children.Clear();
        _cells.Clear();
        _labels.Clear();
        Host.Columns = Math.Max(1, items.Length);
        for (var i = 0; i < items.Length; i++)
        {
            var index = i;
            var label = new TextBlock
            {
                Text = items[i],
                FontFamily = (FontFamily)FindResource("UiFont"),
                FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var cell = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 8, 4),
                MinHeight = 24,
                Child = label,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Margin = new Thickness(1, 0, 1, 0)
            };
            cell.MouseLeftButtonDown += (_, _) => Click(index);
            cell.MouseEnter += (_, _) => { if (index != _selected) cell.Background = new SolidColorBrush(Color.FromRgb(0xDA, 0xDF, 0xE6)); };
            cell.MouseLeave += (_, _) => { if (index != _selected) cell.Background = Brushes.Transparent; };
            _cells.Add(cell);
            _labels.Add(label);
            Host.Children.Add(cell);
        }
        Apply();
    }

    public void Select(int index, bool raise = false)
    {
        if (index < 0 || index >= _items.Length) return;
        if (_selected == index) { Apply(); return; }
        _selected = index;
        Apply();
        if (raise) SelectionChanged?.Invoke(index);
    }

    public void SetLabel(int index, string text)
    {
        if (index >= 0 && index < _labels.Count) _labels[index].Text = text;
    }

    private void Click(int index)
    {
        if (index == _selected) return;
        _selected = index;
        Apply();
        SelectionChanged?.Invoke(index);
    }

    private void Apply()
    {
        var accent = (Brush)FindResource("TextPrimaryBrush");
        var secondary = (Brush)FindResource("TextSecondaryBrush");
        for (var i = 0; i < _cells.Count; i++)
        {
            var on = i == _selected;
            _cells[i].Background = on ? Brushes.White : Brushes.Transparent;
            _cells[i].Effect = on
                ? new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.16, Direction = 270, Color = Colors.Black }
                : null;
            _labels[i].Foreground = on ? accent : secondary;
            _labels[i].FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
