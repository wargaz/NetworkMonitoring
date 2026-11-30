using System.Windows;
using System.Windows.Media;
using NetworkMonitoring.Services;

namespace NetworkMonitoring.Controls;

// A horizontal bar over a time span ending now: green where the device was online, red where it
// was offline while the app was watching, and a neutral tone where the app was not running.
public sealed class Timeline : FrameworkElement
{
    static FrameworkPropertyMetadata Render(object value) => new(value, FrameworkPropertyMetadataOptions.AffectsRender);

    public static readonly DependencyProperty SessionsProperty = DependencyProperty.Register(
        nameof(Sessions), typeof(IReadOnlyList<Session>), typeof(Timeline), Render(null!));
    public static readonly DependencyProperty CoverageProperty = DependencyProperty.Register(
        nameof(Coverage), typeof(IReadOnlyList<Session>), typeof(Timeline), Render(null!));
    public static readonly DependencyProperty SpanProperty = DependencyProperty.Register(
        nameof(Span), typeof(TimeSpan), typeof(Timeline), Render(TimeSpan.FromHours(24)));
    public static readonly DependencyProperty VersionProperty = DependencyProperty.Register(
        nameof(Version), typeof(int), typeof(Timeline), Render(0));
    public static readonly DependencyProperty OnlineBrushProperty = DependencyProperty.Register(
        nameof(OnlineBrush), typeof(Brush), typeof(Timeline), Render(Brushes.SeaGreen));
    public static readonly DependencyProperty OfflineBrushProperty = DependencyProperty.Register(
        nameof(OfflineBrush), typeof(Brush), typeof(Timeline), Render(Brushes.IndianRed));
    public static readonly DependencyProperty EmptyBrushProperty = DependencyProperty.Register(
        nameof(EmptyBrush), typeof(Brush), typeof(Timeline), Render(Brushes.LightGray));

    public IReadOnlyList<Session>? Sessions { get => (IReadOnlyList<Session>?)GetValue(SessionsProperty); set => SetValue(SessionsProperty, value); }
    public IReadOnlyList<Session>? Coverage { get => (IReadOnlyList<Session>?)GetValue(CoverageProperty); set => SetValue(CoverageProperty, value); }
    public TimeSpan Span { get => (TimeSpan)GetValue(SpanProperty); set => SetValue(SpanProperty, value); }
    // Bumped whenever the history changes, to redraw.
    public int Version { get => (int)GetValue(VersionProperty); set => SetValue(VersionProperty, value); }
    public Brush OnlineBrush { get => (Brush)GetValue(OnlineBrushProperty); set => SetValue(OnlineBrushProperty, value); }
    public Brush OfflineBrush { get => (Brush)GetValue(OfflineBrushProperty); set => SetValue(OfflineBrushProperty, value); }
    public Brush EmptyBrush { get => (Brush)GetValue(EmptyBrushProperty); set => SetValue(EmptyBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var to = DateTime.Now;
        var from = to - Span;
        double X(DateTime t) => (t - from).TotalSeconds / Span.TotalSeconds * w;

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 3, 3));
        dc.DrawRectangle(EmptyBrush, null, new Rect(0, 0, w, h));

        void Draw(IReadOnlyList<Session>? sessions, Brush brush)
        {
            if (sessions == null) return;
            foreach (var s in sessions)
            {
                if (s.End < from || s.Start > to) continue;
                double a = X(s.Start < from ? from : s.Start);
                double b = X(s.End > to ? to : s.End);
                // Keep very short spans visible.
                dc.DrawRectangle(brush, null, new Rect(a, 0, Math.Max(b - a, 1), h));
            }
        }

        Draw(Coverage, OfflineBrush);
        Draw(Sessions, OnlineBrush);
        dc.Pop();
    }
}
