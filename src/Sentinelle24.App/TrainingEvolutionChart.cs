using System.Drawing.Drawing2D;
using Sentinelle24.Core;

namespace Sentinelle24.App;

internal sealed class TrainingEvolutionChart : Control
{
    private IReadOnlyList<LearningEvolutionPoint> _points = Array.Empty<LearningEvolutionPoint>();

    public TrainingEvolutionChart()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(7, 25, 40);
        ForeColor = Color.FromArgb(238, 241, 238);
        Font = new Font("Segoe UI", 9);
        MinimumSize = new Size(420, 260);
    }

    public void SetData(IReadOnlyList<LearningEvolutionPoint> points)
    {
        _points = points.OrderBy(point => point.TimestampUtc).TakeLast(250).ToList();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(BackColor);

        var content = Rectangle.Inflate(ClientRectangle, -18, -14);
        if (content.Width < 160 || content.Height < 140) return;
        using var titleFont = new Font(Font.FontFamily, 10, FontStyle.Bold);
        using var mutedBrush = new SolidBrush(Color.FromArgb(180, 190, 187));
        using var foregroundBrush = new SolidBrush(ForeColor);
        graphics.DrawString("Progression des expériences résolues", titleFont, foregroundBrush, content.Left, content.Top);

        if (_points.Count == 0)
        {
            graphics.DrawString(
                "Aucun résultat arrivé à échéance. Une prévision doit attendre 15 minutes, puis recevoir un cours frais.",
                Font,
                mutedBrush,
                new RectangleF(content.Left, content.Top + 38, content.Width, 52));
            graphics.DrawString(
                "Le graphique se construira automatiquement sans inventer de données.",
                Font,
                mutedBrush,
                content.Left,
                content.Top + 94);
            return;
        }

        var upper = new Rectangle(content.Left + 44, content.Top + 34, content.Width - 56, Math.Max(72, content.Height / 2 - 42));
        var lower = new Rectangle(content.Left + 44, upper.Bottom + 52, content.Width - 56, Math.Max(58, content.Bottom - upper.Bottom - 70));
        DrawResolved(graphics, upper, mutedBrush);
        DrawBrier(graphics, lower, mutedBrush, foregroundBrush, titleFont);
    }

    private void DrawResolved(Graphics graphics, Rectangle area, Brush mutedBrush)
    {
        DrawAxes(graphics, area);
        var maximum = Math.Max(1, _points.Max(point => point.ResolvedObservations));
        var path = BuildPath(area, _points.Select(point => (double)point.ResolvedObservations).ToList(), 0, maximum);
        using (path)
        using (var pen = new Pen(Color.FromArgb(244, 178, 42), 2.4f))
            graphics.DrawPath(pen, path);
        DrawMarkers(graphics, area, _points.Select(point => (double)point.ResolvedObservations).ToList(), 0, maximum, Color.FromArgb(244, 178, 42));
        graphics.DrawString(maximum.ToString(), Font, mutedBrush, 2, area.Top - 4);
        graphics.DrawString("0", Font, mutedBrush, 18, area.Bottom - 15);
        var first = _points[0].TimestampUtc.ToLocalTime();
        var last = _points[^1].TimestampUtc.ToLocalTime();
        graphics.DrawString(first.ToString("dd/MM HH:mm"), Font, mutedBrush, area.Left, area.Bottom + 4);
        var lastText = last.ToString("dd/MM HH:mm");
        var lastSize = graphics.MeasureString(lastText, Font);
        graphics.DrawString(lastText, Font, mutedBrush, area.Right - lastSize.Width, area.Bottom + 4);
    }

    private void DrawBrier(Graphics graphics, Rectangle area, Brush mutedBrush, Brush foregroundBrush, Font titleFont)
    {
        graphics.DrawString("Erreur de validation (Brier, plus bas = mieux)", titleFont, foregroundBrush, area.Left - 44, area.Top - 28);
        var available = _points.Where(point => point.ActiveBrier is not null || point.CandidateBrier is not null).ToList();
        if (available.Count == 0)
        {
            graphics.DrawString("En attente d’observations de validation.", Font, mutedBrush, area.Left, area.Top + 18);
            return;
        }

        DrawAxes(graphics, area);
        var values = available.SelectMany(point => new[] { point.ActiveBrier, point.CandidateBrier })
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToList();
        var maximum = Math.Max(0.05, values.Max() * 1.1);
        DrawNullableSeries(graphics, area, _points.Select(point => point.ActiveBrier).ToList(), 0, maximum, Color.FromArgb(75, 150, 210));
        DrawNullableSeries(graphics, area, _points.Select(point => point.CandidateBrier).ToList(), 0, maximum, Color.FromArgb(244, 178, 42));
        graphics.DrawString(maximum.ToString("N3"), Font, mutedBrush, 0, area.Top - 4);
        graphics.DrawString("0", Font, mutedBrush, 18, area.Bottom - 15);
        using var activePen = new Pen(Color.FromArgb(75, 150, 210), 2);
        using var candidatePen = new Pen(Color.FromArgb(244, 178, 42), 2) { DashStyle = DashStyle.Dash };
        graphics.DrawLine(activePen, area.Right - 205, area.Top - 20, area.Right - 180, area.Top - 20);
        graphics.DrawString("active", Font, mutedBrush, area.Right - 176, area.Top - 28);
        graphics.DrawLine(candidatePen, area.Right - 105, area.Top - 20, area.Right - 80, area.Top - 20);
        graphics.DrawString("candidate", Font, mutedBrush, area.Right - 76, area.Top - 28);
    }

    private void DrawNullableSeries(Graphics graphics, Rectangle area, IReadOnlyList<double?> values, double minimum, double maximum, Color color)
    {
        PointF? previous = null;
        using var pen = new Pen(color, 2);
        for (var index = 0; index < values.Count; index++)
        {
            if (values[index] is not { } value)
            {
                previous = null;
                continue;
            }
            var point = PointFor(area, index, values.Count, value, minimum, maximum);
            if (previous is not null) graphics.DrawLine(pen, previous.Value, point);
            using var brush = new SolidBrush(color);
            graphics.FillEllipse(brush, point.X - 2.5f, point.Y - 2.5f, 5, 5);
            previous = point;
        }
    }

    private static GraphicsPath BuildPath(Rectangle area, IReadOnlyList<double> values, double minimum, double maximum)
    {
        var path = new GraphicsPath();
        if (values.Count == 1)
        {
            var point = PointFor(area, 0, 1, values[0], minimum, maximum);
            path.AddLine(point, point);
            return path;
        }
        for (var index = 1; index < values.Count; index++)
            path.AddLine(
                PointFor(area, index - 1, values.Count, values[index - 1], minimum, maximum),
                PointFor(area, index, values.Count, values[index], minimum, maximum));
        return path;
    }

    private static void DrawMarkers(Graphics graphics, Rectangle area, IReadOnlyList<double> values, double minimum, double maximum, Color color)
    {
        using var brush = new SolidBrush(color);
        var stride = Math.Max(1, values.Count / 30);
        for (var index = 0; index < values.Count; index += stride)
        {
            var point = PointFor(area, index, values.Count, values[index], minimum, maximum);
            graphics.FillEllipse(brush, point.X - 2.5f, point.Y - 2.5f, 5, 5);
        }
    }

    private static PointF PointFor(Rectangle area, int index, int count, double value, double minimum, double maximum)
    {
        var x = count <= 1 ? area.Left : area.Left + index * area.Width / (float)(count - 1);
        var ratio = maximum <= minimum ? 0 : (value - minimum) / (maximum - minimum);
        var y = area.Bottom - (float)Math.Clamp(ratio, 0, 1) * area.Height;
        return new PointF(x, y);
    }

    private static void DrawAxes(Graphics graphics, Rectangle area)
    {
        using var axis = new Pen(Color.FromArgb(80, 104, 120), 1);
        using var grid = new Pen(Color.FromArgb(30, 60, 78), 1);
        graphics.DrawLine(axis, area.Left, area.Top, area.Left, area.Bottom);
        graphics.DrawLine(axis, area.Left, area.Bottom, area.Right, area.Bottom);
        for (var step = 1; step < 4; step++)
        {
            var y = area.Top + area.Height * step / 4f;
            graphics.DrawLine(grid, area.Left, y, area.Right, y);
        }
    }
}
