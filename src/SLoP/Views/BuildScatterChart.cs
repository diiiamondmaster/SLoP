using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SLoP.Core;

namespace SLoP.Views;

/// <summary>One point on the performance map: a complete build at a landed cost
/// and a system performance score. <see cref="IsPareto"/> marks the cheapest
/// build at its performance level.</summary>
public sealed class ScatterPoint
{
    public double Cost { get; set; }
    public double Score { get; set; }
    public string Label { get; set; } = "";
    public string Detail { get; set; } = "";
    public BuildCandidate? Build { get; set; }
    public bool IsPareto { get; set; }
}

/// <summary>
/// v7.3: the Pro-mode performance map. X = landed cost, Y = system performance
/// score. Pareto points are connected by a stepped line so the "cheapest build
/// at every performance level" reads at a glance; hovering shows the build and
/// clicking selects it for the component breakdown below.
/// </summary>
public sealed class BuildScatterChart : Control
{
    private static readonly Typeface ChartFont = new(
        FontFamily.Parse("avares://Avalonia.Fonts.Inter/Assets#Inter"), FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface ChartFontBold = new(
        FontFamily.Parse("avares://Avalonia.Fonts.Inter/Assets#Inter"), FontStyle.Normal, FontWeight.SemiBold);

    private readonly List<ScatterPoint> _points = new();
    private ScatterPoint? _hover;
    private ScatterPoint? _selected;
    private double _maxCost = 1000;
    private double _maxScore = 100;
    private const double ML = 54, MR = 16, MT = 18, MB = 34;

    public event Action<ScatterPoint?>? SelectedChanged;

    public void SetPoints(IEnumerable<ScatterPoint> points)
    {
        _points.Clear();
        _points.AddRange(points.Where(p => p.Cost > 0 && p.Score > 0));
        AutoRange();
        InvalidateVisual();
    }

    public ScatterPoint? Find(BuildCandidate build) =>
        _points.FirstOrDefault(p => ReferenceEquals(p.Build, build));

    public void Select(ScatterPoint? point)
    {
        _selected = point;
        InvalidateVisual();
    }

    private void AutoRange()
    {
        _maxCost = Math.Max(100, _points.Select(p => p.Cost).DefaultIfEmpty(100).Max() * 1.08);
        _maxScore = Math.Max(20, _points.Select(p => p.Score).DefaultIfEmpty(20).Max() * 1.08);
    }

    private Rect PlotRect(Size size) => new(ML, MT, Math.Max(10, size.Width - ML - MR), Math.Max(10, size.Height - MT - MB));

    private double X(double cost, Rect plot) => plot.X + cost / _maxCost * plot.Width;
    private double Y(double score, Rect plot) => plot.Bottom - score / _maxScore * plot.Height;

    public override void Render(DrawingContext ctx)
    {
        var size = Bounds.Size;
        ctx.DrawRectangle(BrushToken("App.Inset", "#FF11141A"), null, new Rect(0, 0, size.Width, size.Height));
        var plot = PlotRect(size);
        if (_points.Count == 0)
        {
            DrawCentered(ctx, size.Width, size.Height, "No builds yet - solve the map first.", "#FF7D8494");
            return;
        }

        var axis = BrushToken("App.BorderSoft", "#FF262B36");
        var dim = BrushToken("App.Dim", "#FF7D8494");
        var faint = BrushToken("App.Faint", "#FF5B6270");
        var gridPen = new Pen(axis, 1);
        var axisPen = new Pen(axis, 1);

        // 5 horizontal grid lines + score labels; 5 vertical + cost labels.
        for (int i = 0; i <= 5; i++)
        {
            var y = plot.Top + plot.Height * i / 5;
            ctx.DrawLine(gridPen, new Point(plot.X, y), new Point(plot.Right, y));
            var score = _maxScore * (5 - i) / 5;
            DrawText(ctx, $"{score:0}", new Point(plot.X - 7, y), 10.5, faint, alignRight: true);
        }
        for (int i = 0; i <= 5; i++)
        {
            var x = plot.X + plot.Width * i / 5;
            ctx.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var cost = _maxCost * i / 5;
            DrawText(ctx, $"${cost:0}", new Point(x, plot.Bottom + 16), 10.5, faint, alignCenter: true);
        }
        ctx.DrawLine(axisPen, new Point(plot.X, plot.Top), new Point(plot.X, plot.Bottom));
        ctx.DrawLine(axisPen, new Point(plot.X, plot.Bottom), new Point(plot.Right, plot.Bottom));

        // Pareto step line.
        var pareto = _points.Where(p => p.IsPareto).OrderBy(p => p.Cost).ToList();
        if (pareto.Count > 1)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                var first = true;
                foreach (var p in pareto)
                {
                    var pt = new Point(X(p.Cost, plot), Y(p.Score, plot));
                    if (first) { g.BeginFigure(pt, false); first = false; }
                    else g.LineTo(pt);
                }
            }
            ctx.DrawGeometry(null, new Pen(BrushToken("App.Accent", "#FF5B9DFF"), 1.6) { DashStyle = DashStyle.Dash }, geo);
        }

        // Points: dim for the full candidate cloud, accent for Pareto.
        foreach (var p in _points.Where(p => !p.IsPareto))
            ctx.DrawEllipse(new SolidColorBrush(Color.Parse("#663A4150")), null,
                new Point(X(p.Cost, plot), Y(p.Score, plot)), 2.4, 2.4);
        foreach (var p in pareto)
        {
            var pt = new Point(X(p.Cost, plot), Y(p.Score, plot));
            var selected = ReferenceEquals(p, _selected) || ReferenceEquals(p, _hover);
            ctx.DrawEllipse(selected ? BrushToken("App.Warn", "#FFF59E0B") : BrushToken("App.Accent", "#FF5B9DFF"),
                null, pt, selected ? 5.2 : 3.8, selected ? 5.2 : 3.8);
            if (selected)
                ctx.DrawEllipse(null, new Pen(BrushToken("App.Warn", "#FFF59E0B"), 1.4), pt, 8, 8);
        }

        // Hover / selected label.
        var focus = _hover ?? _selected;
        if (focus != null)
        {
            var pt = new Point(X(focus.Cost, plot), Y(focus.Score, plot));
            var text = $"{focus.Label}  ${focus.Cost:0}  score {focus.Score:0}";
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                ChartFontBold, 11.5, BrushToken("App.Text", "#FFE6E9EF"));
            var box = new Rect(pt.X + 10, pt.Y - 30, ft.Width + 12, 22);
            if (box.Right > plot.Right) box = box.WithX(plot.Right - box.Width - 4);
            if (box.Top < plot.Top) box = box.WithY(plot.Top + 2);
            ctx.DrawRectangle(BrushToken("App.Panel", "#FF151A22"),
                new Pen(BrushToken("App.BorderSoft", "#FF262B36")), box, 4, 4);
            ctx.DrawText(ft, new Point(box.X + 6, box.Y + 4));
        }

        DrawText(ctx, "landed cost", new Point(plot.Right, plot.Bottom + 28), 10, faint, alignRight: true);
        DrawText(ctx, "performance", new Point(plot.X - 7, plot.Top - 4), 10, faint, alignRight: true);
    }

    private IBrush BrushToken(string key, string fallback)
    {
        try
        {
            if (Application.Current?.Resources is { } res && res.TryGetValue(key, out var value) && value is IBrush brush)
                return brush;
        }
        catch { }
        return new SolidColorBrush(Color.Parse(fallback));
    }

    private void DrawCentered(DrawingContext ctx, double w, double h, string text, string color)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            ChartFont, 12, new SolidColorBrush(Color.Parse(color)));
        ctx.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
    }

    private void DrawText(DrawingContext ctx, string text, Point point, double size, IBrush brush,
        bool alignRight = false, bool alignCenter = false, bool bold = false)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            bold ? ChartFontBold : ChartFont, size, brush);
        var x = alignRight ? point.X - ft.Width : alignCenter ? point.X - ft.Width / 2 : point.X;
        var y = point.Y - ft.Height / 2;
        ctx.DrawText(ft, new Point(x, y));
    }

    private ScatterPoint? Nearest(Point position)
    {
        var plot = PlotRect(Bounds.Size);
        ScatterPoint? best = null;
        var bestDist = 16.0;
        foreach (var p in _points)
        {
            var pt = new Point(X(p.Cost, plot), Y(p.Score, plot));
            var dx = pt.X - position.X;
            var dy = pt.Y - position.Y;
            var d = Math.Sqrt(dx * dx + dy * dy);
            if (d < bestDist) { bestDist = d; best = p; }
        }
        return best;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = Nearest(e.GetPosition(this));
        if (!ReferenceEquals(p, _hover))
        {
            _hover = p;
            InvalidateVisual();
        }
        Cursor = p == null ? null : new Cursor(StandardCursorType.Hand);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = Nearest(e.GetPosition(this));
        if (p != null)
        {
            _selected = p;
            SelectedChanged?.Invoke(p);
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover != null) { _hover = null; InvalidateVisual(); }
    }
}
