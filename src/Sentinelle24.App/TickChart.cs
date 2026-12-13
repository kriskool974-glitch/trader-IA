using System.Drawing.Drawing2D;
using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Graphique de prix « mode rapide » : courbe en direct (1 s, 5 s) ou bougies de 1 min à 1 an,
/// avec lignes du prix d'entrée, du stop loss et du take profit de la position ouverte.
/// </summary>
public sealed class TickChart : Control
{
    private const int MaximumTicks = 20_000;
    private readonly List<(DateTimeOffset At, double Price)> _ticks = new();
    private readonly Font _font = new("Segoe UI", 8f);
    private TimeSpan _interval = TimeSpan.FromSeconds(1);
    private readonly List<Candle> _candles = new();
    private ChartPeriod _period = ChartPeriods.All[0];

    /// <summary>Ex. « Marché fermé » : affiché en haut du graphique (vide = marché ouvert).</summary>
    public string? ClosedNote { get; set; }
    private static readonly Color UpColor = Color.FromArgb(46, 196, 112);
    private static readonly Color DownColor = Color.FromArgb(236, 72, 84);
    private static readonly Color MutedColor = Color.FromArgb(150, 165, 170);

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

    /// <summary>Période affichée. En direct (1 s, 5 s) : courbe des ticks ; sinon bougies.</summary>
    public ChartPeriod Period
    {
        get => _period;
        set
        {
            _period = value;
            _interval = value.Bucket;
            _candles.Clear();
            Invalidate();
        }
    }

    public bool Loading { get; set; }
    /// <summary>Texte montré pendant le chargement (ex. pause demandée par Coinbase).</summary>
    public string? LoadingText { get; set; }
    /// <summary>Texte quand rien n'est arrivé (erreur), à la place de « pas assez d'historique ».</summary>
    public string? EmptyText { get; set; }
    /// <summary>Marché traditionnel : la fenêtre finit à la dernière bougie, pas à maintenant.</summary>
    public bool EndsAtLastCandle { get; set; }
    public int CandleCount => _candles.Count;

    /// <summary>Historique en bougies (déjà en euros) pour la période choisie.</summary>
    public void SetCandles(IEnumerable<Candle> candles)
    {
        _candles.Clear();
        // En direct (1 min, 5 min) avec des bougies de 1 min (marché fermé) : les dernières minutes seulement.
        _candles.AddRange(_period.Live
#if NEWUI
            // Bougies de 1 min sur la durée affichée (1 ou 5 min), minutes sans échange comblées.
            ? EndsAtLastCandle
                ? candles.Where(candle => candle.Close > 0).OrderBy(candle => candle.UnixTime)
                    .TakeLast(Math.Max(2, (int)Math.Round(_period.Span.TotalMinutes)))
                : ChartPeriods.FillGaps(candles, _period with { Bucket = TimeSpan.FromMinutes(1), Live = false },
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds())
#else
            ? candles.Where(candle => candle.Close > 0).OrderBy(candle => candle.UnixTime)
                .TakeLast(Math.Max(2, (int)Math.Round(_period.Span.TotalMinutes)))
#endif
#if NEWUI
            // Une bougie par case de temps jusqu'à maintenant : plus de trous ni de bougie géante.
            // (crypto 24/7 seulement : les nuits et week-ends des bourses ne sont pas remplis).
            : EndsAtLastCandle ? ChartPeriods.InWindow(candles, _period)
            : ChartPeriods.FillGaps(candles, _period, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
#else
            : ChartPeriods.InWindow(candles, _period));
#endif
        Loading = false;
        LoadingText = null;
        EmptyText = null;
        Invalidate();
    }

    public void Reset(string product)
    {
        Product = product;
        _ticks.Clear();
        _candles.Clear();
        EntryPrice = StopPrice = TargetPrice = 0;
#if NEWUI
        // Changement de marché : « chargement » tout de suite, pas un faux « pas assez d'historique ».
        Loading = true;
        LoadingText = null;
#endif
        Invalidate();
    }

    public void AddTick(DateTimeOffset at, double price)
    {
        if (!double.IsFinite(price) || price <= 0) return;
        if (_ticks.Count > 0 && at <= _ticks[^1].At) return;
        _ticks.Add((at, price));
        if (_ticks.Count > MaximumTicks) _ticks.RemoveRange(0, _ticks.Count - MaximumTicks);
        if (!_period.Live && _candles.Count > 0) UpdateLastCandle(at, price);
        Invalidate();
    }

    public void Seed(IEnumerable<(DateTimeOffset At, double Price)> history)
    {
        foreach (var point in history.OrderBy(point => point.At)) AddTick(point.At, point.Price);
    }

    /// <summary>Le dernier cours prolonge la bougie en cours, ou en ouvre une nouvelle (périodes courtes).</summary>
    private void UpdateLastCandle(DateTimeOffset at, double price)
    {
        var last = _candles[^1];
        var bucketSeconds = (long)_period.Bucket.TotalSeconds;
        var unix = at.ToUnixTimeSeconds();
        if (!_period.Calendar && _period.Bucket < TimeSpan.FromDays(7) && unix >= last.UnixTime + bucketSeconds)
        {
            _candles.Add(new Candle(unix - unix % bucketSeconds, price, price, price, price, 0));
#if NEWUI
            var kept = EndsAtLastCandle ? ChartPeriods.InWindow(_candles, _period) : ChartPeriods.FillGaps(_candles.ToList(), _period, unix);
#else
            var kept = ChartPeriods.InWindow(_candles, _period);
#endif
            _candles.Clear();
            _candles.AddRange(kept);
            return;
        }
        _candles[^1] = last with { Close = price, High = Math.Max(last.High, price), Low = Math.Min(last.Low, price) };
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
        // Seulement la fenêtre choisie (1 min = la dernière minute), jusqu'au dernier cours.
        if (buckets.Count == 0) return buckets;
        var start = buckets[^1].At - _period.Span;
        return buckets.Where(point => point.At > start).ToList();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
#if NEWUI
        // Bandeau d'en-tête au-dessus du tracé, pas sur les bougies.
        var plot = new Rectangle(10, 28, Math.Max(10, Width - 100), Math.Max(10, Height - 56));
#else
        var plot = new Rectangle(10, 12, Math.Max(10, Width - 100), Math.Max(10, Height - 40));
#endif
        // En direct sans cours récents (marché fermé) : on montre les dernières bougies de 1 min.
        if (!_period.Live || Buckets().Count < 2 && _candles.Count >= 2)
        {
            PaintCandles(g, plot);
            return;
        }
        var points = Buckets();
#if NEWUI
        // Début de fenêtre sans cours reçu : on part du dernier cours connu (bougies 1 min) pour couvrir toute la durée.
        if (points.Count > 0 && _candles.Count > 0)
        {
            var start = (points[^1].At > DateTimeOffset.UtcNow ? points[^1].At : DateTimeOffset.UtcNow) - _period.Span;
            if (points[0].At > start.AddSeconds(_period.Bucket.TotalSeconds))
            {
                var before = _candles.LastOrDefault(candle => candle.UtcTime < points[0].At);
                if (before is not null) points.Insert(0, (start, before.Close));
            }
        }
        // Plus de cours reçu depuis un moment : la courbe est prolongée au dernier cours jusqu'à maintenant.
        if (points.Count > 0 && DateTimeOffset.UtcNow - points[^1].At > _period.Bucket + TimeSpan.FromSeconds(2))
            points.Add((DateTimeOffset.UtcNow, points[^1].Price));
#endif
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

#if NEWUI
        // Axe du temps réel : la fenêtre entière (1 min = 60 s) de gauche à droite, même avec peu de cours reçus.
        var windowEnd = points[^1].At > DateTimeOffset.UtcNow ? points[^1].At : DateTimeOffset.UtcNow;
        var windowStart = windowEnd - _period.Span;
        float XAt(DateTimeOffset at) => plot.Left + plot.Width *
            (float)Math.Clamp((at - windowStart).TotalSeconds / _period.Span.TotalSeconds, 0, 1);
        float X(int index) => XAt(points[index].At);
#else
        float X(int index) => plot.Left + plot.Width * index / (float)Math.Max(1, points.Count - 1);
#endif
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
#if NEWUI
        TextRenderer.DrawText(g, windowStart.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), _font,
            new Point(plot.Left, plot.Bottom + 6), Color.FromArgb(150, 165, 170));
        TextRenderer.DrawText(g, windowEnd.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), _font,
            new Point(plot.Right - 50, plot.Bottom + 6), Color.FromArgb(150, 165, 170));
        TextRenderer.DrawText(g, $"En direct : {_period.Label} affichée  •  un point par {_period.BucketText}", _font,
            new Point(plot.Left + 4, plot.Top - 22), MutedColor);
#else
        TextRenderer.DrawText(g, points[0].At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), _font,
            new Point(plot.Left, plot.Bottom + 6), Color.FromArgb(150, 165, 170));
        TextRenderer.DrawText(g, points[^1].At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture), _font,
            new Point(plot.Right - 50, plot.Bottom + 6), Color.FromArgb(150, 165, 170));
#endif
    }

    private void PaintCandles(Graphics g, Rectangle plot)
    {
        if (_candles.Count < 2)
        {
            TextRenderer.DrawText(g, Loading ? LoadingText ?? $"Chargement des {_period.Label} affichées…" : EmptyText ?? $"Pas assez d'historique sur {_period.Label} pour ce marché.",
                _font, new Point(16, 16), MutedColor);
            return;
        }
        var prices = _candles.SelectMany(candle => new[] { candle.Low, candle.High }).ToList();
        foreach (var level in new[] { EntryPrice, StopPrice, TargetPrice })
            if (level > 0) prices.Add(level);
        var min = prices.Min();
        var max = prices.Max();
        if (max - min < max * 0.0002)
        {
            min -= max * 0.0002;
            max += max * 0.0002;
        }
        float Y(double price) => (float)(plot.Bottom - (price - min) / (max - min) * plot.Height);
        var step = plot.Width / (float)_candles.Count;
#if NEWUI
        var body = Math.Clamp(step * 0.65f, 1f, 14f);
#else
        var body = Math.Max(1f, step * 0.65f);
#endif

        using (var grid = new Pen(Color.FromArgb(22, 48, 66)))
        {
            for (var line = 0; line <= 4; line++)
            {
                var y = plot.Top + plot.Height * line / 4f;
                g.DrawLine(grid, plot.Left, y, plot.Right, y);
                TextRenderer.DrawText(g, MarketListControl.FormatPrice(max - (max - min) * line / 4), _font,
                    new Point(plot.Right + 6, (int)y - 7), MutedColor);
            }
        }
        g.SmoothingMode = SmoothingMode.None;
        for (var index = 0; index < _candles.Count; index++)
        {
            var candle = _candles[index];
            var color = candle.Close >= candle.Open ? UpColor : DownColor;
            var x = plot.Left + step * index + step / 2;
            using (var wick = new Pen(color, 1f)) g.DrawLine(wick, x, Y(candle.High), x, Y(candle.Low));
            var top = Y(Math.Max(candle.Open, candle.Close));
            var height = Math.Max(1f, Y(Math.Min(candle.Open, candle.Close)) - top);
            using var brush = new SolidBrush(color);
            g.FillRectangle(brush, x - body / 2, top, body, height);
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;

        DrawLevel(g, plot, Y, EntryPrice, "Entrée", Color.FromArgb(244, 178, 42));
        DrawLevel(g, plot, Y, StopPrice, "Stop loss", DownColor);
        DrawLevel(g, plot, Y, TargetPrice, "Take profit", UpColor);

        // Dernier cours : trait pointillé et étiquette à droite.
        var lastClose = _candles[^1].Close;
        var lastY = Y(lastClose);
        using (var pen = new Pen(Color.FromArgb(160, 238, 241, 238), 1f) { DashStyle = DashStyle.Dot })
            g.DrawLine(pen, plot.Left, lastY, plot.Right, lastY);
        var tagColor = _candles[^1].Close >= _candles[^1].Open ? UpColor : DownColor;
        var tag = new Rectangle(plot.Right + 2, (int)lastY - 9, 86, 18);
        using (var tagBrush = new SolidBrush(tagColor)) g.FillRectangle(tagBrush, tag);
        TextRenderer.DrawText(g, MarketListControl.FormatPrice(lastClose), _font, tag, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        // Dates : 5 repères répartis sous le graphique, au format de la période.
        for (var mark = 0; mark <= 4; mark++)
        {
            var index = (int)Math.Round((_candles.Count - 1) * mark / 4.0);
            var text = _candles[index].UtcTime.ToLocalTime().ToString(_period.DateFormat, CultureInfo.CurrentCulture);
            var x = plot.Left + step * index + step / 2;
            var width = TextRenderer.MeasureText(text, _font).Width;
            var left = Math.Clamp((int)x - width / 2, plot.Left, plot.Right - width);
            TextRenderer.DrawText(g, text, _font, new Point(left, plot.Bottom + 6), MutedColor);
        }
        // Dernière bougie d'un autre jour (marché fermé, week-end) : on le dit clairement, avec la date.
        var lastLocal = _candles[^1].UtcTime.ToLocalTime();
#if NEWUI
        var header = $"Durée affichée : {_period.Label}  •  bougies de {(_period.Live ? "1 min" : _period.BucketText)}";
#else
        var header = $"Durée affichée : {_period.Label}  •  bougies de {_period.BucketText}";
#endif
        var old = lastLocal.Date != DateTime.Now.Date;
        if (old)
            header += "  •  " + (string.IsNullOrWhiteSpace(ClosedNote) ? "" : ClosedNote + " : ") +
                      "dernière bougie le " + lastLocal.ToString("dddd d MMMM 'à' HH:mm", CultureInfo.CurrentCulture);
        else if (!string.IsNullOrWhiteSpace(ClosedNote))
            header += "  •  " + ClosedNote;
#if NEWUI
        var headerY = plot.Top - 22;
#else
        var headerY = plot.Top + 2;
#endif
        TextRenderer.DrawText(g, header, _font, new Point(plot.Left + 4, headerY), old || !string.IsNullOrWhiteSpace(ClosedNote) ? Color.FromArgb(240, 190, 70) : MutedColor);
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
