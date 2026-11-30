using System.Windows;
using System.Windows.Media;

namespace NetworkMonitoring.Controls;

// A small latency graph. Values are milliseconds, oldest first; NaN is a lost ping and is drawn
// as a short mark along the bottom edge.
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LossBrushProperty = DependencyProperty.Register(
        nameof(LossBrush), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.IndianRed, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(
        nameof(Capacity), typeof(int), typeof(Sparkline),
        new FrameworkPropertyMetadata(60, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowFillProperty = DependencyProperty.Register(
        nameof(ShowFill), typeof(bool), typeof(Sparkline),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values { get => (IReadOnlyList<double>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush LossBrush { get => (Brush)GetValue(LossBrushProperty); set => SetValue(LossBrushProperty, value); }
    public int Capacity { get => (int)GetValue(CapacityProperty); set => SetValue(CapacityProperty, value); }
    public bool ShowFill { get => (bool)GetValue(ShowFillProperty); set => SetValue(ShowFillProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        var values = Values;
        if (values == null || values.Count == 0) return;

        int cap = Math.Max(Capacity, 2);
        double step = w / (cap - 1);
        double x0 = w - (values.Count - 1) * step; // newest sample sits at the right edge

        var valid = values.Where(v => !double.IsNaN(v)).ToList();
        // Scale to the highest value but never tighter than 10 ms, so a steady 2 ms line stays flat.
        double max = Math.Max(10, valid.Count > 0 ? valid.Max() * 1.15 : 10);
        double top = 2, bottom = h - 2;
        double Y(double v) => bottom - (Math.Min(v, max) / max) * (bottom - top);

        var pen = new Pen(Stroke, 1.5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (pen.CanFreeze) pen.Freeze();

        // Draw each unbroken run of replies as its own line.
        var run = new List<Point>();
        void Flush()
        {
            if (run.Count == 0) return;
            if (run.Count == 1)
            {
                dc.DrawEllipse(Stroke, null, run[0], 1.5, 1.5);
            }
            else
            {
                if (ShowFill)
                {
                    var fill = new StreamGeometry();
                    using (var g = fill.Open())
                    {
                        g.BeginFigure(new Point(run[0].X, h), true, true);
                        foreach (var p in run) g.LineTo(p, false, false);
                        g.LineTo(new Point(run[^1].X, h), false, false);
                    }
                    fill.Freeze();
                    var brush = Stroke.CloneCurrentValue();
                    brush.Opacity = 0.15;
                    if (brush.CanFreeze) brush.Freeze();
                    dc.DrawGeometry(brush, null, fill);
                }
                var line = new StreamGeometry();
                using (var g = line.Open())
                {
                    g.BeginFigure(run[0], false, false);
                    g.PolyLineTo(run.Skip(1).ToList(), true, true);
                }
                line.Freeze();
                dc.DrawGeometry(null, pen, line);
            }
            run.Clear();
        }

        for (int i = 0; i < values.Count; i++)
        {
            double x = x0 + i * step;
            if (double.IsNaN(values[i]))
            {
                Flush();
                dc.DrawRectangle(LossBrush, null, new Rect(x - 1, h - 3, 2, 3));
            }
            else
            {
                run.Add(new Point(x, Y(values[i])));
            }
        }
        Flush();
    }
}
