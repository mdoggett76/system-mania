using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace SystemMania;

public class ChartSeries
{
    public string Name { get; set; } = "";
    public Color Color { get; set; } = Color.FromRgb(0x3B, 0x82, 0xF6);
    public List<double> Values { get; } = new();
}

/// <summary>
/// A small line chart drawn directly: one or more series against a shared vertical scale,
/// with optional dots, an area fill, and dashed markers at chosen points along the bottom axis.
/// </summary>
public class LineChart : FrameworkElement
{
    public static readonly Color Blue = Color.FromRgb(0x3B, 0x82, 0xF6);
    public static readonly Color Orange = Color.FromRgb(0xF5, 0x9E, 0x0B);
    public static readonly Color Green = Color.FromRgb(0x22, 0xC5, 0x5E);
    public static readonly Color Purple = Color.FromRgb(0xA8, 0x55, 0xF7);

    public List<ChartSeries> Series { get; } = new();
    /// <summary>Point numbers (0-based) that get a dashed vertical marker.</summary>
    public List<int> Markers { get; } = new();
    /// <summary>How many points span the full width; fewer points leave the left side empty.</summary>
    public int? Capacity { get; set; }
    /// <summary>Start the scale at zero (rates) or fit it around the values (scores over time).</summary>
    public bool ZeroBased { get; set; } = true;
    public double? FixedMax { get; set; }
    /// <summary>The scale never zooms in further than this, so an idle line does not fill the chart with noise.</summary>
    public double SmallestTop { get; set; } = 1e-9;
    public bool ShowDots { get; set; }
    public bool Fill { get; set; }
    public string Unit { get; set; } = "";

    public LineChart()
    {
        Action redraw = InvalidateVisual;
        Loaded += (_, _) => Theme.Changed += redraw;
        Unloaded += (_, _) => Theme.Changed -= redraw;
    }

    public void Refresh() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double left = 46, top = 6, bottom = 6;
        double w = ActualWidth - left - 6, h = ActualHeight - top - bottom;
        if (w < 20 || h < 20) return;

        var lineBrush = TryFindResource("Line") as Brush ?? Brushes.Gray;
        var textBrush = TryFindResource("Muted") as Brush ?? Brushes.Gray;
        var gridPen = new Pen(lineBrush, 1);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var all = Series.SelectMany(s => s.Values).ToList();
        double max = all.Count > 0 ? all.Max() : 1, min = 0;
        if (!ZeroBased && all.Count > 0)
        {
            min = all.Min();
            double pad = Math.Max((max - min) * 0.25, max * 0.03);
            min = Math.Max(0, min - pad);
            max += pad;
        }
        else max = FixedMax ?? Math.Max(Nice(Math.Max(max, 1e-9) * 1.15), SmallestTop);
        if (max <= min) max = min + 1;

        for (int i = 0; i <= 2; i++)
        {
            double value = min + (max - min) * i / 2, y = top + h - h * i / 2;
            dc.DrawLine(gridPen, new Point(left, y), new Point(left + w, y));
            var label = new FormattedText(Format(value) + Unit, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10.5, textBrush, dpi);
            dc.DrawText(label, new Point(left - 6 - label.Width, Math.Clamp(y - label.Height / 2, 0, ActualHeight - label.Height)));
        }

        int slots = Math.Max(Capacity ?? Series.Select(s => s.Values.Count).DefaultIfEmpty(0).Max(), 2);
        int longest = Series.Select(s => s.Values.Count).DefaultIfEmpty(0).Max();
        double X(int index, int count) => left + w * (slots - count + index) / (slots - 1);
        double Y(double value) => top + h - h * (value - min) / (max - min);

        var markerPen = new Pen(textBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) };
        foreach (int marker in Markers.Where(m => m >= 0 && m < longest))
            dc.DrawLine(markerPen, new Point(X(marker, longest), top), new Point(X(marker, longest), top + h));

        foreach (var series in Series)
        {
            int n = series.Values.Count;
            if (n == 0) continue;
            var brush = new SolidColorBrush(series.Color);
            if (n > 1)
            {
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    g.BeginFigure(new Point(X(0, n), Y(series.Values[0])), false, false);
                    for (int i = 1; i < n; i++) g.LineTo(new Point(X(i, n), Y(series.Values[i])), true, true);
                }
                if (Fill)
                {
                    var area = new StreamGeometry();
                    using (var g = area.Open())
                    {
                        g.BeginFigure(new Point(X(0, n), top + h), true, true);
                        for (int i = 0; i < n; i++) g.LineTo(new Point(X(i, n), Y(series.Values[i])), false, false);
                        g.LineTo(new Point(X(n - 1, n), top + h), false, false);
                    }
                    dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x30, series.Color.R, series.Color.G, series.Color.B)), null, area);
                }
                dc.DrawGeometry(null, new Pen(brush, 1.8) { LineJoin = PenLineJoin.Round }, geometry);
            }
            if (ShowDots || n == 1)
                for (int i = 0; i < n; i++) dc.DrawEllipse(brush, null, new Point(X(i, n), Y(series.Values[i])), 3, 3);
        }
    }

    private static double Nice(double value)
    {
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (double step in new[] { 1, 2, 2.5, 5, 10 })
            if (value <= step * magnitude) return step * magnitude;
        return 10 * magnitude;
    }

    private static string Format(double value) =>
        value >= 100 ? value.ToString("N0") : value >= 10 ? value.ToString("0.#") : value.ToString("0.##");
}
