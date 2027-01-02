using System.Windows;
using System.Windows.Media;

namespace DuoLinnk.Controls;

/// <summary>速度曲线：最近 60 个采样，面积填充 + 折线。</summary>
public sealed class RateGraph : FrameworkElement
{
    private List<double> _samples = new();

    public void SetSamples(List<double> samples)
    {
        _samples = samples;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 1 || h <= 1 || _samples.Count == 0) return;
        var accent = (Brush)FindResource("AccentBrush");
        var fill = new SolidColorBrush(Color.FromArgb(30, 8, 100, 201));
        var peak = Math.Max(1, _samples.Max());
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            var pts = new List<Point>();
            for (var i = 0; i < _samples.Count; i++)
            {
                var x = w * (i + 1) / 60.0;
                var y = h * (1 - 0.9 * _samples[i] / peak);
                pts.Add(new Point(x, y));
            }
            // 面积
            g.BeginFigure(new Point(0, pts[0].Y), true, true);
            foreach (var p in pts) g.LineTo(p, true, true);
            g.LineTo(new Point(w * _samples.Count / 60.0, h), true, false);
            g.LineTo(new Point(0, h), true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(fill, null, geometry);

        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(new Point(0, h * (1 - 0.9 * _samples[0] / peak)), false, false);
            for (var i = 0; i < _samples.Count; i++)
            {
                var x = w * (i + 1) / 60.0;
                var y = h * (1 - 0.9 * _samples[i] / peak);
                g.LineTo(new Point(x, y), true, true);
            }
        }
        line.Freeze();
        var pen = new Pen(accent, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, pen, line);
    }
}
