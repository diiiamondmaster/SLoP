using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace GPUScout.Views;

public sealed class ChartSeries
{
    public string Name { get; set; } = "";
    public IBrush Brush { get; set; } = Brushes.White;
    public List<(DateTime Time, double Value)> Points { get; } = new();
    public bool Visible { get; set; } = true;
    public double Latest => Points.Count == 0 ? 0 : Points[^1].Value;
}

/// <summary>Custom multi-series time/price line chart with zoom, pan and hover tooltip.</summary>
public sealed class PriceChart : Control
{
    // Hand-ordered for maximum adjacent-pair contrast: blue -> orange -> green -> pink
    // cycles through hue and lightness so up to 12 lines stay tellable apart.
    public static readonly string[] Palette =
    {
        "#5B9DFF", "#FF8A4C", "#4ADE80", "#F472B6", "#FBBF24", "#A78BFA",
        "#38BDF8", "#2DD4BF", "#FB7185", "#A3E635", "#C084FC", "#F97316",
    };

    private static readonly Typeface ChartFont = new(
        FontFamily.Parse("avares://Avalonia.Fonts.Inter/Assets#Inter"), FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface ChartFontBold = new(
        FontFamily.Parse("avares://Avalonia.Fonts.Inter/Assets#Inter"), FontStyle.Normal, FontWeight.SemiBold);

    private readonly List<ChartSeries> _series = new();
    private DateTime _xMin = DateTime.UtcNow.AddDays(-30);
    private DateTime _xMax = DateTime.UtcNow;
    private bool _auto = true;
    private Point? _hover;
    private bool _dragging;
    private Point _dragStart;
    private DateTime _dragXMin, _dragXMax;

    private const double ML = 68, MR = 18, MT = 24, MB = 36;

    /// <summary>Reads a theme brush token, falling back to the hex literal when the
    /// resource is unavailable (the chart is also used by the demo/test harness).</summary>
    private IBrush BrushToken(string key, string fallback)
    {
        try
        {
            if (Application.Current?.Resources is { } res && res.TryGetValue(key, out var value) && value is IBrush brush)
                return brush;
        }
        catch (Exception) { /* resource host not attached yet */ }
        return new SolidColorBrush(Color.Parse(fallback));
    }

    public PriceChart()
    {
        ClipToBounds = true;
        Focusable = true;
        AddHandler(DoubleTappedEvent, (_, _) => ResetView(), Avalonia.Interactivity.RoutingStrategies.Bubble);
    }

    public void SetSeries(IEnumerable<ChartSeries> series)
    {
        _series.Clear();
        _series.AddRange(series);
        if (_auto) AutoRange();
        InvalidateVisual();
    }

    public void SeriesChanged()
    {
        if (_auto) AutoRange();
        InvalidateVisual();
    }

    public void ResetView()
    {
        _auto = true;
        AutoRange();
        InvalidateVisual();
    }

    private void AutoRange()
    {
        var pts = _series.Where(s => s.Visible).SelectMany(s => s.Points).ToList();
        if (pts.Count == 0)
        {
            var n = DateTime.Now;
            _xMin = n.AddDays(-7);
            _xMax = n;
            return;
        }
        _xMin = pts.Min(p => p.Time).AddHours(-6);
        _xMax = pts.Max(p => p.Time).AddHours(6);
        if (_xMax - _xMin < TimeSpan.FromDays(1)) _xMin = _xMax.AddDays(-1);
    }

    private Rect Plot => new(ML, MT, Math.Max(10, Bounds.Width - ML - MR), Math.Max(10, Bounds.Height - MT - MB));

    private DateTime XToDate(double x)
    {
        var f = (x - Plot.X) / Plot.Width;
        return _xMin + TimeSpan.FromSeconds((_xMax - _xMin).TotalSeconds * Math.Clamp(f, -0.2, 1.2));
    }

    private double DateToX(DateTime t) => Plot.X + (t - _xMin).TotalSeconds / (_xMax - _xMin).TotalSeconds * Plot.Width;

    // ---------------- interaction ----------------

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (!Plot.Contains(pos)) return;
        _dragging = true;
        _dragStart = pos;
        _dragXMin = _xMin;
        _dragXMax = _xMax;
        _auto = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (_dragging)
        {
            var span = _dragXMax - _dragXMin;
            var dt = -((pos.X - _dragStart.X) / Plot.Width) * span;
            _xMin = _dragXMin + dt;
            _xMax = _dragXMax + dt;
        }
        _hover = Plot.Contains(pos) ? pos : null;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _dragging = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (!Plot.Contains(pos)) return;
        var anchor = XToDate(pos.X);
        var span = _xMax - _xMin;
        var factor = e.Delta.Y > 0 ? 0.78 : 1.28;
        var newSpan = TimeSpan.FromSeconds(Math.Clamp(span.TotalSeconds * factor,
            TimeSpan.FromHours(2).TotalSeconds, TimeSpan.FromDays(1825).TotalSeconds));
        var frac = span.TotalSeconds == 0 ? 0.5 : (anchor - _xMin).TotalSeconds / span.TotalSeconds;
        _xMin = anchor - TimeSpan.FromSeconds(newSpan.TotalSeconds * frac);
        _xMax = _xMin + newSpan;
        _auto = false;
        InvalidateVisual();
        e.Handled = true;
    }

    // ---------------- rendering ----------------

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (double.IsNaN(w) || w < 40 || h < 40) return;
        ctx.DrawRectangle(BrushToken("App.Inset", "#FF11141A"), null, new Rect(0, 0, w, h));

        var plot = Plot;
        var visible = _series.Where(s => s.Visible && s.Points.Count > 0).ToList();
        if (visible.Count == 0)
        {
            DrawCentered(ctx, w, h, "No data yet - select series and run a scan.", "#FF7D8494");
            return;
        }

        var vals = visible.SelectMany(s => s.Points).Where(p => p.Time >= _xMin && p.Time <= _xMax)
            .Select(p => p.Value).ToList();
        double yMin = 0, yMax = 1;
        if (vals.Count > 0)
        {
            yMin = vals.Min(); yMax = vals.Max();
            // proportional padding: an absolute pad would dwarf sub-$1 series ($/GB)
            var pad = Math.Max((yMax - yMin) * 0.15, Math.Abs(yMax) * 0.02);
            yMin -= pad; yMax += pad;
            // prices never go below zero - don't draw a "-$20" gridline just because
            // the 15% pad dipped below it on cheap series
            if (yMin < 0 && vals.Min() >= 0) yMin = 0;
        }
        var yStep = NiceStep((yMax - yMin) / 5);
        yMin = Math.Floor(yMin / yStep) * yStep;
        yMax = Math.Ceiling(yMax / yStep) * yStep;
        if (yMax <= yMin) yMax = yMin + yStep;

        double Y(double v) => plot.Bottom - (v - yMin) / (yMax - yMin) * plot.Height;

        // horizontal grid + Y labels
        var gridPen = new Pen(BrushToken("App.Border", "#FF262B36"), 1);
        var axisBrush = BrushToken("App.Faint", "#FF7D8494");
        var yFmt = yStep < 0.99 ? "0.00" : "N0";   // cents only for sub-$1 series
        for (var v = yMin; v <= yMax + yStep * 0.01; v += yStep)
        {
            var y = Math.Floor(Y(v)) + 0.5;   // snap to the pixel centre: 1px lines on half-pixels render crisply
            if (y < plot.Top - 1 || y > plot.Bottom + 1) continue;
            ctx.DrawLine(gridPen, new Point(plot.X, y), new Point(plot.Right, y));
            DrawText(ctx, $"${v.ToString(yFmt, CultureInfo.InvariantCulture)}", new Point(plot.X - 8, y), 11, axisBrush, alignRight: true);
        }

        // vertical grid + X labels
        var span = _xMax - _xMin;
        var tick = PickTick(span);
        var t = CeilTo(_xMin, tick);
        var labelFmt = span.TotalDays > 220 ? "MMM yy" : (span.TotalDays <= 2 ? "d MMM HH:mm" : "d MMM");
        while (t <= _xMax)
        {
            var x = DateToX(t);
            if (x >= plot.X && x <= plot.Right)
            {
                DrawText(ctx, t.ToString(labelFmt, CultureInfo.InvariantCulture), new Point(x, plot.Bottom + 18), 10.5, axisBrush, alignCenter: true);
            }
            t += tick;
        }

        // axes
        var axisPen = new Pen(BrushToken("App.Border", "#FF262B36"), 1);
        ctx.DrawLine(axisPen, new Point(plot.X, plot.Top), new Point(plot.X, plot.Bottom));
        ctx.DrawLine(axisPen, new Point(plot.X, plot.Bottom), new Point(plot.Right, plot.Bottom));

        // series lines (clipped)
        using (ctx.PushClip(plot))
        {
            foreach (var s in visible)
            {
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    bool started = false;
                    foreach (var p in s.Points)
                    {
                        var pt = new Point(DateToX(p.Time), Y(p.Value));
                        if (!started) { g.BeginFigure(pt, false); started = true; }
                        else g.LineTo(pt);
                    }
                    g.EndFigure(false);
                }
                ctx.DrawGeometry(null, new Pen(s.Brush, 2.2, null, PenLineCap.Round, PenLineJoin.Round), geo);
            }

            // end dots + decluttered value tags: every series gets a dot, but a tag
            // only when vertically clear of the previous tag, so labels never collide.
            if (visible.Count <= 6)
            {
                var tagged = visible
                    .Select(s => (s, pt: new Point(Math.Min(DateToX(s.Points[^1].Time), plot.Right - 4), Y(s.Points[^1].Value))))
                    .OrderBy(t => t.pt.Y)
                    .ToList();
                double lastTagY = double.MinValue;
                int tagCount = 0;
                foreach (var (s, lp) in tagged)
                {
                    ctx.DrawEllipse(s.Brush, null, lp, 3.5, 3.5);
                    if (tagCount >= 5) continue;                                   // too many tags already
                    if (lp.Y - lastTagY < 17) continue;   // too close to the previous tag - dot only
                    lastTagY = lp.Y;
                    tagCount++;
                    var tag = $"${s.Points[^1].Value:N0}";
                    var tagW = Measure(ctx, tag, 10.5);
                    var tx = lp.X + 8;
                    if (tx + tagW > plot.Right) tx = lp.X - 8 - tagW;
                    DrawText(ctx, tag, new Point(tx, lp.Y - 7), 10.5, s.Brush, bold: true);
                }
            }
            else
            {
                foreach (var s in visible)
                {
                    var lp = new Point(Math.Min(DateToX(s.Points[^1].Time), plot.Right - 4), Y(s.Points[^1].Value));
                    ctx.DrawEllipse(s.Brush, null, lp, 3.5, 3.5);
                }
            }
        }

        // hover crosshair + tooltip
        if (_hover is { } hv && plot.Contains(hv))
        {
            var hoverPen = new Pen(new SolidColorBrush(Color.Parse("#FF4A4E58")), 1) { DashStyle = DashStyle.Dash };
            ctx.DrawLine(hoverPen, new Point(hv.X, plot.Top), new Point(hv.X, plot.Bottom));
            var ht = XToDate(hv.X);
            var rows = new List<(string name, string val, IBrush brush)>();
            foreach (var s in visible)
            {
                var best = s.Points.Aggregate((a, b) => Math.Abs((a.Time - ht).TotalSeconds) < Math.Abs((b.Time - ht).TotalSeconds) ? a : b);
                if (Math.Abs((best.Time - ht).TotalDays) > 2) continue;
                var bp = new Point(DateToX(best.Time), Y(best.Value));
                ctx.DrawEllipse(s.Brush, null, bp, 4.5, 4.5);
                rows.Add((s.Name, $"${best.Value:F2}  ({best.Time:MMM d HH:mm})", s.Brush));
            }
            if (rows.Count > 0)
            {
                rows.Insert(0, (ht.ToString("ddd, d MMM yyyy HH:mm", CultureInfo.InvariantCulture), "", axisBrush));
                DrawTooltip(ctx, hv, plot, rows);
            }
        }

        // hint (kept fully inside the top margin so it never crosses the first gridline)
        DrawText(ctx, "scroll = zoom    drag = pan    double-click = reset", new Point(plot.Right, 9), 10,
            new SolidColorBrush(Color.Parse("#FF7A7F8E")), alignRight: true);
    }

    private static void DrawTooltip(DrawingContext ctx, Point hv, Rect plot, List<(string name, string val, IBrush brush)> rows)
    {
        // Measure name and value separately: the name is drawn after a fixed 24px color
        // swatch gutter, the value is right-aligned with a 10px right pad. The old math
        // measured name+value as one string, which was always ~14px too narrow and made
        // the two collide ("text overlapping itself").
        var nameW = 0.0;
        var valW = 0.0;
        foreach (var (name, val, _) in rows)
        {
            nameW = Math.Max(nameW, Measure(ctx, name, 11.5));
            if (val.Length > 0) valW = Math.Max(valW, Measure(ctx, val, 11.5));
        }
        var width = Math.Max(150, 24 + nameW + 14 + valW + 10);   // gutter + name + gap + value + pad
        var height = rows.Count * 17 + 12;
        var x = hv.X + 14;
        if (x + width > plot.Right) x = hv.X - width - 14;
        if (x < plot.X) x = plot.X + 2;
        var y = Math.Clamp(hv.Y - height / 2, plot.Top + 2, plot.Bottom - height - 2);
        var rect = new Rect(x, y, width, height);
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#F2171922")), new Pen(new SolidColorBrush(Color.Parse("#FF333743"))), rect, 6);
        double ty = y + 8;
        foreach (var (name, val, brush) in rows)
        {
            if (val.Length == 0)
            {
                DrawText(ctx, name, new Point(x + 10, ty), 11, brush, bold: true);
            }
            else
            {
                ctx.DrawRectangle(brush, null, new Rect(x + 10, ty + 4, 8, 8), 2);
                DrawText(ctx, name, new Point(x + 24, ty), 11.5, new SolidColorBrush(Color.Parse("#FFEDEEF2")));
                DrawText(ctx, val, new Point(x + width - 10, ty), 11.5, new SolidColorBrush(Color.Parse("#FFEDEEF2")), alignRight: true);
            }
            ty += 17;
        }
    }

    private static double Measure(DrawingContext ctx, string text, double size) =>
        new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ChartFont, size, Brushes.Black).Width;

    private static void DrawText(DrawingContext ctx, string text, Point pos, double size, IBrush brush,
        bool alignRight = false, bool alignCenter = false, bool bold = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            bold ? ChartFontBold : ChartFont, size, brush);
        var p = pos;
        if (alignRight) p = new Point(pos.X - ft.Width, pos.Y - ft.Height / 2);
        else if (alignCenter) p = new Point(pos.X - ft.Width / 2, pos.Y - ft.Height / 2);
        else p = new Point(pos.X, pos.Y - ft.Height / 2);
        ctx.DrawText(ft, p);
    }

    private void DrawCentered(DrawingContext ctx, double w, double h, string text, string color)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ChartFont, 13,
            new SolidColorBrush(Color.Parse(color)));
        ctx.DrawText(ft, new Point(w / 2 - ft.Width / 2, h / 2 - ft.Height / 2));
    }

    private static double NiceStep(double raw)
    {
        if (raw <= 0 || double.IsNaN(raw) || double.IsInfinity(raw)) return 1;
        var pow = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 })
            if (raw <= m * pow) return m * pow;
        return 10 * pow;
    }

    private static TimeSpan PickTick(TimeSpan span)
    {
        if (span.TotalHours <= 12) return TimeSpan.FromHours(2);
        if (span.TotalDays <= 1) return TimeSpan.FromHours(6);
        if (span.TotalDays <= 3) return TimeSpan.FromHours(12);
        if (span.TotalDays <= 8) return TimeSpan.FromDays(1);
        if (span.TotalDays <= 20) return TimeSpan.FromDays(2);
        if (span.TotalDays <= 45) return TimeSpan.FromDays(7);
        if (span.TotalDays <= 120) return TimeSpan.FromDays(14);
        if (span.TotalDays <= 365) return TimeSpan.FromDays(30);
        return TimeSpan.FromDays(90);
    }

    private static DateTime CeilTo(DateTime t, TimeSpan step)
    {
        var ticks = (long)Math.Ceiling((double)t.Ticks / step.Ticks) * step.Ticks;
        return new DateTime(ticks, t.Kind);
    }
}
