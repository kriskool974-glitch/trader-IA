using Sentinelle24.Core;

namespace Sentinelle24.App;

internal sealed class MirrorComparisonChart : Control
{
    private readonly Dictionary<string, List<MirrorPoint>> _history =
        new(StringComparer.OrdinalIgnoreCase);
    private string _product = string.Empty;

    public MirrorComparisonChart()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(7, 25, 40);
        ForeColor = Color.FromArgb(238, 241, 238);
        Font = new Font("Segoe UI", 9);
    }

    public void SetProduct(string? product)
    {
        var normalized = product?.Trim() ?? string.Empty;
        if (string.Equals(_product, normalized, StringComparison.OrdinalIgnoreCase)) return;
        _product = normalized;
        Invalidate();
    }

    public void Observe(string product, MarketQuote quote)
    {
        if (string.IsNullOrWhiteSpace(product) || quote.Mid <= 0) return;
        if (!_history.TryGetValue(product, out var points))
        {
            points = new List<MirrorPoint>();
            _history[product] = points;
        }
        if (points.Count == 0 || points[^1].TimestampUtc != quote.TimestampUtc)
            points.Add(new MirrorPoint(
                quote.TimestampUtc,
                quote.Mid,
                quote.MirrorMid,
                quote.SecondaryMirrorMid));
        if (points.Count > 720) points.RemoveRange(0, points.Count - 720);
        if (product.Equals(_product, StringComparison.OrdinalIgnoreCase)) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        e.Graphics.Clear(BackColor);
        var title = string.IsNullOrWhiteSpace(_product)
            ? "Comparatif des cours — en attente d’une priorité"
            : $"{_product} — évolution normalisée depuis l’ouverture";
        using var titleBrush = new SolidBrush(ForeColor);
        using var mutedBrush = new SolidBrush(Color.FromArgb(170, 185, 190));
        using var gridPen = new Pen(Color.FromArgb(28, 56, 76));
        e.Graphics.DrawString(title, new Font(Font, FontStyle.Bold), titleBrush, 12, 10);
        e.Graphics.DrawString(
            "Coinbase = cours principal (argent fictif) • Revolut X et Bitvavo = contrôles en lecture",
            Font,
            mutedBrush,
            12,
            32);

        if (!_history.TryGetValue(_product, out var points) || points.Count == 0)
        {
            e.Graphics.DrawString("Les points apparaîtront avec les prochains cours en temps réel.", Font, mutedBrush, 12, 72);
            return;
        }

        var plot = new RectangleF(54, 64, Math.Max(40, Width - 74), Math.Max(40, Height - 98));
        for (var line = 0; line <= 4; line++)
        {
            var y = plot.Top + plot.Height * line / 4f;
            e.Graphics.DrawLine(gridPen, plot.Left, y, plot.Right, y);
        }

        var bitvavo = Normalize(points.Select(point => (double?)point.Bitvavo).ToArray());
        var revolut = Normalize(points.Select(point => point.Revolut).ToArray());
        var coinbase = Normalize(points.Select(point => point.Coinbase).ToArray());
        var finite = bitvavo.Concat(revolut).Concat(coinbase).Where(double.IsFinite).ToArray();
        var minimum = finite.Length == 0 ? -0.001 : finite.Min();
        var maximum = finite.Length == 0 ? 0.001 : finite.Max();
        if (maximum - minimum < 0.0005)
        {
            minimum -= 0.00025;
            maximum += 0.00025;
        }

        DrawSeries(e.Graphics, plot, bitvavo, minimum, maximum, Color.FromArgb(75, 210, 124));
        DrawSeries(e.Graphics, plot, revolut, minimum, maximum, Color.FromArgb(244, 178, 42));
        DrawSeries(e.Graphics, plot, coinbase, minimum, maximum, Color.FromArgb(82, 162, 238));

        e.Graphics.DrawString(maximum.ToString("+0.00%;-0.00%;0.00%"), Font, mutedBrush, 4, plot.Top - 7);
        e.Graphics.DrawString(minimum.ToString("+0.00%;-0.00%;0.00%"), Font, mutedBrush, 4, plot.Bottom - 14);
        DrawLegend(e.Graphics, plot.Right - 330, 12, "Coinbase", Color.FromArgb(75, 210, 124));
        DrawLegend(e.Graphics, plot.Right - 220, 12, "Revolut X", Color.FromArgb(244, 178, 42));
        DrawLegend(e.Graphics, plot.Right - 100, 12, "Bitvavo", Color.FromArgb(82, 162, 238));
    }

    private static double[] Normalize(IReadOnlyList<double?> values)
    {
        var first = values.FirstOrDefault(value => value is > 0);
        if (first is null) return values.Select(_ => double.NaN).ToArray();
        return values.Select(value => value is > 0 ? value.Value / first.Value - 1 : double.NaN).ToArray();
    }

    private static void DrawSeries(
        Graphics graphics,
        RectangleF plot,
        IReadOnlyList<double> values,
        double minimum,
        double maximum,
        Color color)
    {
        if (values.Count == 0) return;
        using var pen = new Pen(color, 2f);
        PointF? previous = null;
        for (var index = 0; index < values.Count; index++)
        {
            if (!double.IsFinite(values[index]))
            {
                previous = null;
                continue;
            }
            var x = values.Count == 1
                ? plot.Left
                : plot.Left + plot.Width * index / (values.Count - 1f);
            var y = plot.Bottom - (float)((values[index] - minimum) / (maximum - minimum)) * plot.Height;
            var current = new PointF(x, y);
            if (previous is not null) graphics.DrawLine(pen, previous.Value, current);
            else
            {
                using var pointBrush = new SolidBrush(color);
                graphics.FillEllipse(pointBrush, x - 2, y - 2, 4, 4);
            }
            previous = current;
        }
    }

    private static void DrawLegend(Graphics graphics, float x, float y, string text, Color color)
    {
        using var brush = new SolidBrush(color);
        graphics.FillRectangle(brush, x, y + 5, 12, 3);
        graphics.DrawString(text, SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont, brush, x + 17, y);
    }

    private sealed record MirrorPoint(
        DateTimeOffset TimestampUtc,
        double Bitvavo,
        double? Revolut,
        double? Coinbase);
}
