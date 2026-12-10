using System.Drawing.Drawing2D;
using System.Globalization;

namespace Sentinelle24.App;

/// <summary>
/// Graphique de prix « mode rapide » : ticks regroupés par intervalle (1 s, 5 s, 1 min, 5 min),
/// avec lignes du prix d'entrée, du stop loss et du take profit de la position ouverte.
/// </summary>
public sealed class TickChart : Control
{
    private const int MaximumTicks = 20_000;
    private readonly List<(DateTimeOffset At, double Price)> _ticks = new();
    private readonly Font _font = new("Segoe UI", 8f);
    private TimeSpan _interval = TimeSpan.FromSeconds(1);

    public TickChart()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(5, 18, 30);
    }

    public string Product { get; private set; } = "";
    public double EntryPrice { get; set; }
    public double StopPrice { get; set; }
    public double TargetPrice { get; set; }

    public TimeSpan Interval
    {
        get => _interval;
        set
        {
            _interval = value <= TimeSpan.Zero ? TimeSpan.FromSeconds(1) : value;
            Invalidate();
        }
    }

    public void Reset(string product)
    {
        Product = product;
        _ticks.Clear();
        EntryPrice = StopPrice = TargetPrice = 0;
        Invalidate();
    }

    public void AddTick(DateTimeOffset at, double price)
    {
        if (!double.IsFinite(price) || price <= 0) return;
        if (_ticks.Count > 0 && at <= _ticks[^1].At) return;
        _ticks.Add((at, price));
        if (_ticks.Count > MaximumTicks) _ticks.RemoveRange(0, _ticks.Count - MaximumTicks);
        Invalidate();
    }

    public void Seed(IEnumerable<(DateTimeOffset At, double Price)> history)
    {
        foreach (var point in history.OrderBy(point => point.At)) AddTick(point.At, point.Price);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _font.Dispose();
        base.Dispose(disposing);
    }

    private List<(DateTimeOffset At, double Price)> Buckets()
    {
        var buckets = new List<(DateTimeOffset At, double Price)>();
        var ticks = _interval.Ticks;
        foreach (var tick in _ticks)
        {
            var bucket = new DateTimeOffset(tick.At.UtcTicks - tick.At.UtcTicks % ticks, TimeSpan.Zero);
            if (buckets.Count > 0 && buckets[^1].At == bucket) buckets[^1] = (bucket, tick.Price);
            else buckets.Add((bucket, tick.Price));
        }
        return buckets.Count > 120 ? buckets.GetRange(buckets.Count - 120, 120) : buckets;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var plot = new Rectangle(10, 12, Math.Max(10, Width - 100), Math.Max(10, Height - 40));
        var points = Buckets();
        if (points.Count < 2)
        {
            TextRenderer.DrawText(g, "Réception des premiers cours Coinbase…", _font, new Point(16, 16),
                Color.FromArgb(150, 165, 170));
            return;
        }

        var prices = points.Select(point => point.Price).ToList();
        foreach (var level in new[] { EntryPrice, StopPrice, TargetPrice })
            if (level > 0) prices.Add(level);
        var min = prices.Min();
        var max = prices.Max();
        if (max - min < max * 0.0002)
        {
            var pad = max * 0.0002;
            min -= pad;
            max += pad;
        }

        float X(int index) => plot.Left + plot.Width * index / (float)Math.Max(1, points.Count - 1);
        float Y(double price) => (float)(plot.Bottom - (price - min) / (max - min) * plot.Height);

        using (var grid = new Pen(Color.FromArgb(22, 48, 66)))
        {
            for (var line = 0; line <= 4; line++)
            {
                var y = plot.Top + plot.Height * line / 4f;
                g.DrawLine(grid, plot.Left, y, plot.Right, y);
                var value = max - (max - min) * line / 4;
                TextRenderer.DrawText(g, MarketListControl.FormatPrice(value), _font,
                    new Point(plot.Right + 6, (int)y - 7), Color.FromArgb(150, 165, 170));
            }
        }

        var rising = points[^1].Price >= points[0].Price;
        var lineColor = rising ? Color.FromArgb(46, 196, 112) : Color.FromArgb(236, 72, 84);
        var path = points.Select((point, index) => new PointF(X(index), Y(point.Price))).ToArray();
        using (var area = new GraphicsPath())
        {
            area.AddLines(path);
            area.AddLine(path[^1], new PointF(path[^1].X, plot.Bottom));
            area.AddLine(new PointF(path[^1].X, plot.Bottom), new PointF(path[0].X, plot.Bottom));
            area.CloseFigure();
            using var fill = new LinearGradientBrush(plot, Color.FromArgb(70, lineColor), Color.FromArgb(0, lineColor), 90f);
            g.FillPath(fill, area);
        }
        using (var pen = new Pen(lineColor, 2f))
            g.DrawLines(pen, path);

        DrawLevel(g, plot, Y, EntryPrice, "Entrée", Color.FromArgb(244, 178, 42));
        DrawLevel(g, plot, Y, StopPrice, "Stop loss", Color.FromArgb(236, 72, 84));
        DrawLevel(g, plot, Y, TargetPrice, "Take profit", Color.FromArgb(46, 196, 112));

        var lastPoint = path[^1];
        using (var dot = new SolidBrush(lineColor))
            g.FillEllipse(dot, lastPoint.X - 4, lastPoint.Y - 4, 8, 8);
        TextRenderer.DrawText(g, points[0].At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), _font,
            new Point(plot.Left, plot.Bottom + 6), Color.FromArgb(150, 165, 170));
        TextRenderer.DrawText(g, points[^1].At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), _font,
            new Point(plot.Right - 50, plot.Bottom + 6), Color.FromArgb(150, 165, 170));
    }

    private void DrawLevel(Graphics g, Rectangle plot, Func<double, float> y, double price, string label, Color color)
    {
        if (price <= 0) return;
        var position = y(price);
        if (position < plot.Top - 1 || position > plot.Bottom + 1) return;
        using var pen = new Pen(color, 1.2f) { DashStyle = DashStyle.Dash };
        g.DrawLine(pen, plot.Left, position, plot.Right, position);
        TextRenderer.DrawText(g, label, _font, new Point(plot.Left + 4, (int)position - 16), color);
    }
}
