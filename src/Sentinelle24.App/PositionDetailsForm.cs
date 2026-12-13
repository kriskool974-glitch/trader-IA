using System.Drawing.Drawing2D;
using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

internal sealed class PositionDetailsForm : Form
{
    private static readonly Color Background = Color.FromArgb(3, 17, 28);
    private static readonly Color Panel = Color.FromArgb(7, 30, 45);
    private static readonly Color Foreground = Color.FromArgb(238, 244, 248);
    private static readonly Color Muted = Color.FromArgb(166, 193, 210);
    private static readonly Color Accent = Color.FromArgb(244, 178, 42);
    private static readonly Color Positive = Color.FromArgb(48, 218, 135);
    private static readonly Color Negative = Color.FromArgb(255, 82, 94);
    private static readonly Color Warning = Color.FromArgb(255, 184, 38);

    private readonly string _product;
    private readonly Func<PaperPosition?> _positionProvider;
    private readonly Func<AnalysisResult?> _analysisProvider;
    private readonly Func<MarketQuote?>? _quoteProvider;
    private readonly Func<LeveragedPosition?>? _leveragedProvider;
    private readonly Func<string?>? _agentNote;
    private readonly Func<int, int, CancellationToken, Task<(IReadOnlyList<Candle> Candles, string Source)>>? _candleLoader;
    private readonly bool _loadHistoryOnShown;
    private readonly ComboBox _period = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    private readonly Label _headline = CreateLabel(18, FontStyle.Bold);
    private readonly Label _status = CreateLabel(9);
    private readonly Label _positionDetails = CreateLabel(9);
    private readonly Label _analysisDetails = CreateLabel(9);
    private readonly PriceEvolutionChart _chart = new() { Dock = DockStyle.Fill };
    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 2_000 };
    private CancellationTokenSource? _loadCts;

    public PositionDetailsForm(
        string product,
        Func<PaperPosition?> positionProvider,
        Func<AnalysisResult?> analysisProvider,
        bool loadHistoryOnShown = true,
        Func<MarketQuote?>? quoteProvider = null,
        Func<LeveragedPosition?>? leveragedProvider = null,
        Func<string?>? agentNote = null,
        Func<int, int, CancellationToken, Task<(IReadOnlyList<Candle> Candles, string Source)>>? candleLoader = null)
    {
        _product = product;
        _positionProvider = positionProvider;
        _analysisProvider = analysisProvider;
        _quoteProvider = quoteProvider;
        _leveragedProvider = leveragedProvider;
        _agentNote = agentNote;
        _candleLoader = candleLoader;
        _loadHistoryOnShown = loadHistoryOnShown;
        Text = $"Trader AI — Détail de {product}";
        Width = 1220;
        Height = 820;
        MinimumSize = new Size(900, 650);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Background;
        ForeColor = Foreground;
        Font = new Font("Segoe UI", 10);
        DoubleBuffered = true;

        _period.Items.AddRange(new object[]
        {
            new PeriodChoice("1 heure", 60, 80),
            new PeriodChoice("1 jour", 300, 288),
            new PeriodChoice("1 semaine", 3600, 168),
            new PeriodChoice("1 mois", 21600, 120),
            new PeriodChoice("1 an", 86400, 365)
        });
        _period.SelectedIndex = 1;
        _period.SelectedIndexChanged += async (_, _) => await LoadRangeAsync();
        _refreshTimer.Tick += (_, _) => RefreshDetails();

        Controls.Add(BuildLayout());
        Shown += async (_, _) =>
        {
            RefreshDetails();
            _refreshTimer.Start();
            if (_loadHistoryOnShown) await LoadRangeAsync();
        };
        FormClosed += (_, _) =>
        {
            _refreshTimer.Stop();
            _loadCts?.Cancel();
            _loadCts?.Dispose();
        };
    }

    private Control BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 3,
            ColumnCount = 1,
            Padding = new Padding(18),
            BackColor = Background
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 215));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            BackColor = Panel,
            Padding = new Padding(16, 8, 12, 8)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 370));
        var titleBox = new Panel { Dock = DockStyle.Fill, BackColor = Panel };
        _headline.Dock = DockStyle.Top;
        _headline.Height = 38;
        _status.Dock = DockStyle.Fill;
        _status.ForeColor = Muted;
        titleBox.Controls.Add(_status);
        titleBox.Controls.Add(_headline);
        var filter = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Panel,
            Padding = new Padding(0, 14, 0, 0)
        };
        filter.Controls.Add(new Label
        {
            AutoSize = true,
            Text = "Période :",
            ForeColor = Muted,
            Padding = new Padding(0, 6, 6, 0)
        });
        filter.Controls.Add(_period);
        var reload = new Button
        {
            Text = "Recharger",
            AutoSize = true,
            Height = 32,
            Margin = new Padding(8, 0, 0, 0),
            FlatStyle = FlatStyle.Flat,
            BackColor = Panel,
            ForeColor = Foreground
        };
        reload.Click += async (_, _) => await LoadRangeAsync();
        filter.Controls.Add(reload);
        header.Controls.Add(titleBox, 0, 0);
        header.Controls.Add(filter, 1, 0);

        var details = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            BackColor = Background,
            Padding = new Padding(0, 12, 0, 0)
        };
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        ConfigureDetailLabel(_positionDetails);
        ConfigureDetailLabel(_analysisDetails);
        details.Controls.Add(DetailCard("COURS, POSITION ET PROTECTIONS", _positionDetails), 0, 0);
        details.Controls.Add(DetailCard("ANALYSE IA ET SOURCES", _analysisDetails), 1, 0);

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(_chart, 0, 1);
        root.Controls.Add(details, 0, 2);
        return root;
    }

    private async Task LoadRangeAsync()
    {
        if (_period.SelectedItem is not PeriodChoice choice) return;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;
        _status.Text = $"Chargement de l’évolution sur {choice.Label}…";
        try
        {
            IReadOnlyList<Candle> candles;
            var source = "Coinbase OHLCV";
            if (_candleLoader is not null)
            {
                // Actions, ETF, indices : cours Yahoo Finance convertis en euros par la fenêtre principale.
                (candles, source) = await _candleLoader(choice.GranularitySeconds, choice.CandleCount, token);
                if (candles.Count < 2) throw new InvalidDataException("Historique insuffisant.");
            }
            else try
            {
                using var client = new CoinbasePublicClient();
                candles = await client.GetCandlesAsync(
                    _product,
                    choice.GranularitySeconds,
                    choice.CandleCount,
                    token);
                if (candles.Count < 2) throw new InvalidDataException("Historique Coinbase insuffisant.");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _status.Text = "Coinbase indisponible, essai du miroir public Bitvavo…";
                using var bitvavo = new BitvavoPublicClient();
                candles = await bitvavo.GetCandlesAsync(
                    _product,
                    choice.GranularitySeconds,
                    choice.CandleCount,
                    token);
                source = "Bitvavo public OHLCV (repli)";
            }
            if (token.IsCancellationRequested) return;
            _chart.SetData(candles, _positionProvider(), choice.Label, source);
            _status.Text =
                $"{candles.Count} points • source {source} • dernière donnée " +
                (candles.Count == 0 ? "indisponible" : candles[^1].UtcTime.ToLocalTime().ToString("dd/MM/yyyy HH:mm"));
        }
        catch (OperationCanceledException)
        {
            // Un autre intervalle a été choisi.
        }
        catch (Exception exception)
        {
            _status.Text = "Graphique indisponible : " + exception.Message;
            _chart.SetError("Impossible de charger l’historique pour cette période.");
        }
    }

    private void RefreshDetails()
    {
        var position = _positionProvider();
        var analysis = _analysisProvider();
        if (position is null && _leveragedProvider?.Invoke() is { } leveraged)
        {
            ShowLeveraged(leveraged, analysis);
            return;
        }
        if (position is null)
        {
            var quote = _quoteProvider?.Invoke();
            var currentPrice = quote?.Mid ?? analysis?.LastPrice ?? 0;
            _headline.Text = currentPrice > 0
                ? $"{_product}  •  {FormatPrice(currentPrice)} €  •  FICHE MARCHÉ"
                : $"{_product}  •  FICHE MARCHÉ";
            _headline.ForeColor = analysis?.Signal switch
            {
                "HAUSSE" => Positive,
                "BAISSE" => Negative,
                _ => Warning
            };
            _positionDetails.Text = quote is null
                ? "Aucune position fictive ouverte. Cours direct en attente; le graphique historique reste consultable."
                :
                    "Aucune position fictive ouverte.\n" +
                    $"Cours direct : {FormatPrice(quote.Mid)} €   •   Achat : {FormatPrice(quote.Ask)} €   •   Vente : {FormatPrice(quote.Bid)} €\n" +
                    $"Spread : {quote.SpreadPercent:P2}   •   actualisé à {quote.TimestampUtc.ToLocalTime():HH:mm:ss}\n" +
                    $"Source : {quote.Source}   •   miroirs : {string.Join(" + ", new[] { quote.MirrorSource, quote.SecondaryMirrorSource }.Where(value => !string.IsNullOrWhiteSpace(value)))}";
            _analysisDetails.Text = AnalysisText(analysis);
            return;
        }

        var health = PositionMonitoringPolicy.Assess(position, analysis);
        _headline.Text =
            $"{position.Product}  •  {FormatSignedMoney(position.ProfitLoss)}  ({position.ProfitLossPercent:P2})  •  {health.Health}";
        _headline.ForeColor = health.Severity switch
        {
            AutomationSeverity.Critical => Negative,
            AutomationSeverity.Warning => Warning,
            _ => Positive
        };
        var holding = DateTimeOffset.UtcNow - position.OpenedAt;
        _positionDetails.Text =
            $"Décision IA : {health.Recommendation}\n" +
            $"Montant investi : {position.Invested:N2} €   •   Valeur : {position.CurrentValue:N2} €\n" +
            $"Entrée : {FormatPrice(position.EntryPrice)} €   •   Cours : {FormatPrice(position.CurrentPrice)} €\n" +
            $"Stop : {FormatPrice(position.StopPrice)} €   •   Stop suiveur : {FormatPrice(position.TrailingStopPrice)} €   •   Objectif : {FormatPrice(position.TargetPrice)} €\n" +
            $"Ouverte depuis {FormatDuration(holding)}   •   dernier cours {position.LastQuoteAt.ToLocalTime():HH:mm:ss} ({position.QuoteSource})";
        _analysisDetails.Text = AnalysisText(analysis);
        _chart.UpdatePosition(position);
    }

    /// <summary>Position d'un compte à levier (agents IA ou démo) : sens, levier, protections et raison de l'agent.</summary>
    private void ShowLeveraged(LeveragedPosition position, AnalysisResult? analysis)
    {
        var profit = position.UnrealizedProfitLoss;
        var side = position.Side == TradeSide.Long ? "ACHAT" : "VENTE";
        _headline.Text =
            $"{position.Product}  •  {FormatSignedMoney(profit)}  ({position.ReturnOnMargin:+0.00 %;-0.00 %})  •  {position.Owner.ToUpperInvariant()} {side} x{position.Leverage:0}";
        _headline.ForeColor = profit >= 0 ? Positive : Negative;
        var holding = DateTimeOffset.UtcNow - position.OpenedAt;
        var protections = position.StopPrice <= 0 && position.TargetPrice <= 0
            ? "Sans stop ni objectif : sortie quand la tendance casse (règle de l'agent)."
            : $"Stop : {FormatPrice(position.StopPrice)} €   •   Objectif : {FormatPrice(position.TargetPrice)} €";
        var liquidation = position.Leverage > 1 ? $"   •   Liquidation : {FormatPrice(position.LiquidationPrice)} €" : "";
        _positionDetails.Text =
            $"Compte : {position.Owner} (argent fictif)   •   {side} x{position.Leverage:0}\n" +
            $"Mise : {position.Margin:N2} €   •   Exposition : {position.Notional:N2} €   •   Frais d'entrée : {position.EntryFee:N2} €\n" +
            $"Entrée : {FormatPrice(position.EntryPrice)} €   •   Cours : {FormatPrice(position.MarkPrice)} €{liquidation}\n" +
            protections + "\n" +
            $"Ouverte le {position.OpenedAt.ToLocalTime():dd/MM HH:mm} (depuis {FormatDuration(holding)})   •   dernier cours {position.LastUpdate.ToLocalTime():HH:mm:ss}";
        var note = _agentNote?.Invoke();
        _analysisDetails.Text = string.IsNullOrWhiteSpace(note) ? AnalysisText(analysis) : note + "\n\n" + AnalysisText(analysis);
        _chart.UpdateEntry(position.EntryPrice);
    }

    private static string AnalysisText(AnalysisResult? analysis)
    {
        if (analysis is null) return "Aucune analyse récente n’est disponible pour cette position.";
        return
            $"Décision : {analysis.Decision}   •   Signal : {analysis.Signal}   •   Régime : {analysis.Regime}\n" +
            $"Score directionnel : {analysis.ProbabilityUp:P1}   •   Confiance : {analysis.Confidence:P1}   •   RSI : {analysis.Rsi:N1}\n" +
            $"Variation 24 h : {analysis.Change24h:P2}   •   Risque : {analysis.Risk}   •   Qualité : {analysis.DataQuality:P0}\n" +
            $"Dernière bougie : {analysis.Momentum1:P2}   •   momentum 3 bougies : {analysis.Momentum3:P2}   •   accélération : {analysis.MomentumAcceleration:P2}\n" +
            $"Experts : accord {analysis.ExpertAgreement:P0}   •   mouvement estimé {analysis.ExpectedMoveFraction:P2}   •   marge après coûts {analysis.EstimatedNetEdgeFraction:P2}\n" +
            $"Profil : {analysis.StrategyProfile}   •   {analysis.IntelligenceSummary}\n" +
            $"Quorum {analysis.SourceTier} : {analysis.SourceCount}/{MultiSourceMarketClient.ConfiguredSourceCount} sources, dont {analysis.VenueSourceCount} marchés directs   •   accord {analysis.SourceAgreement:P0}\n" +
            $"Sources : {(string.IsNullOrWhiteSpace(analysis.SourceNames) ? "indisponibles" : analysis.SourceNames)}";
    }

    private Control DetailCard(string title, Control content)
    {
        var card = new Panel { Dock = DockStyle.Fill, BackColor = Panel, Margin = new Padding(0, 0, 10, 0), Padding = new Padding(14) };
        var caption = new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            Height = 28,
            ForeColor = Accent,
            Font = new Font("Segoe UI Semibold", 9, FontStyle.Bold)
        };
        card.Controls.Add(content);
        card.Controls.Add(caption);
        return card;
    }

    private static Label CreateLabel(float size, FontStyle style = FontStyle.Regular) => new()
    {
        AutoSize = false,
        ForeColor = Foreground,
        Font = new Font("Segoe UI", size, style),
        TextAlign = ContentAlignment.MiddleLeft
    };

    private static void ConfigureDetailLabel(Label label)
    {
        label.Dock = DockStyle.Fill;
        label.ForeColor = Foreground;
        label.Padding = new Padding(0, 28, 0, 0);
        label.TextAlign = ContentAlignment.TopLeft;
        label.AutoEllipsis = true;
    }

    private static string FormatDuration(TimeSpan duration) => duration.TotalDays >= 1
        ? $"{(int)duration.TotalDays} j {duration.Hours} h"
        : duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours} h {duration.Minutes} min"
            : $"{Math.Max(0, (int)duration.TotalMinutes)} min";

    private static string FormatSignedMoney(double value) =>
        (value > 0 ? "+" : "") + value.ToString("N2", CultureInfo.CurrentCulture) + " €";

    private static string FormatPrice(double price) => price switch
    {
        <= 0 => "—",
        >= 1000 => price.ToString("N2", CultureInfo.CurrentCulture),
        >= 1 => price.ToString("N4", CultureInfo.CurrentCulture),
        >= 0.01 => price.ToString("N6", CultureInfo.CurrentCulture),
        _ => price.ToString("G8", CultureInfo.CurrentCulture)
    };

    private sealed record PeriodChoice(string Label, int GranularitySeconds, int CandleCount)
    {
        public override string ToString() => Label;
    }

    private sealed class PriceEvolutionChart : Control
    {
        private IReadOnlyList<Candle> _candles = Array.Empty<Candle>();
        private PaperPosition? _position;
        private string _period = "";
        private string _historySource = "historique public";
        private string? _error;
        private double _entryOverride;

        public PriceEvolutionChart()
        {
            DoubleBuffered = true;
            BackColor = Panel;
            ForeColor = Foreground;
            Margin = new Padding(0, 12, 0, 0);
        }

        public void SetData(
            IReadOnlyList<Candle> candles,
            PaperPosition? position,
            string period,
            string source)
        {
            _candles = candles;
            _position = position;
            _period = period;
            _historySource = source;
            _error = null;
            Invalidate();
        }

        /// <summary>Ligne d'entrée d'une position à levier (pas de PaperPosition).</summary>
        public void UpdateEntry(double entryPrice)
        {
            if (Math.Abs(_entryOverride - entryPrice) < 1e-12) return;
            _entryOverride = entryPrice;
            Invalidate();
        }

        public void UpdatePosition(PaperPosition position)
        {
            _position = position;
            Invalidate();
        }

        public void SetError(string message)
        {
            _error = message;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(Panel);
            using var titleFont = new Font("Segoe UI Semibold", 11, FontStyle.Bold);
            using var smallFont = new Font("Segoe UI", 8);
            using var mutedBrush = new SolidBrush(Muted);
            using var foregroundBrush = new SolidBrush(Foreground);
            e.Graphics.DrawString($"ÉVOLUTION DU COURS — {_period.ToUpperInvariant()}", titleFont, foregroundBrush, 18, 14);
            e.Graphics.DrawString($"Clôtures {_historySource}; lignes de protection si une position fictive est ouverte", smallFont, mutedBrush, 18, 39);

            if (!string.IsNullOrWhiteSpace(_error))
            {
                e.Graphics.DrawString(_error, Font, mutedBrush, 18, 82);
                return;
            }
            if (_candles.Count < 2)
            {
                e.Graphics.DrawString("Historique insuffisant pour tracer une évolution.", Font, mutedBrush, 18, 82);
                return;
            }

            var plot = new RectangleF(78, 70, Math.Max(100, Width - 112), Math.Max(100, Height - 126));
            var values = _candles.SelectMany(candle => new[] { candle.Low, candle.High }).ToList();
            if (_position is not null)
            {
                values.Add(_position.EntryPrice);
                if (_position.StopPrice > 0) values.Add(_position.StopPrice);
                if (_position.TargetPrice > 0) values.Add(_position.TargetPrice);
                if (_position.TrailingStopPrice > 0) values.Add(_position.TrailingStopPrice);
                values.Add(_position.CurrentPrice);
            }
            else if (_entryOverride > 0) values.Add(_entryOverride);
            var minimum = values.Min();
            var maximum = values.Max();
            var padding = Math.Max((maximum - minimum) * 0.08, Math.Max(maximum * 0.002, 0.0000001));
            minimum -= padding;
            maximum += padding;

            using var gridPen = new Pen(Color.FromArgb(34, 71, 91), 1);
            using var axisPen = new Pen(Color.FromArgb(76, 111, 130), 1);
            for (var index = 0; index <= 5; index++)
            {
                var y = plot.Top + plot.Height * index / 5f;
                e.Graphics.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                var value = maximum - (maximum - minimum) * index / 5d;
                e.Graphics.DrawString(FormatPrice(value), smallFont, mutedBrush, 8, y - 7);
            }
            e.Graphics.DrawLine(axisPen, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
            e.Graphics.DrawLine(axisPen, plot.Left, plot.Top, plot.Left, plot.Bottom);

            var points = new PointF[_candles.Count];
            for (var index = 0; index < _candles.Count; index++)
            {
                var x = plot.Left + plot.Width * index / Math.Max(1, _candles.Count - 1f);
                var y = plot.Bottom - (float)((_candles[index].Close - minimum) / (maximum - minimum) * plot.Height);
                points[index] = new PointF(x, y);
            }
            using var pricePen = new Pen(Accent, 2.2f);
            e.Graphics.DrawLines(pricePen, points);

            for (var index = 0; index <= 4; index++)
            {
                var candleIndex = (int)Math.Round((_candles.Count - 1) * index / 4d);
                var x = plot.Left + plot.Width * candleIndex / Math.Max(1, _candles.Count - 1f);
                var text = _candles[candleIndex].UtcTime.ToLocalTime().ToString(
                    _period == "1 an" ? "MMM yy" : _period == "1 heure" ? "HH:mm" : "dd/MM HH:mm");
                var size = e.Graphics.MeasureString(text, smallFont);
                e.Graphics.DrawString(text, smallFont, mutedBrush, x - size.Width / 2, plot.Bottom + 8);
            }

            if (_position is not null)
            {
                DrawReference(e.Graphics, plot, minimum, maximum, _position.EntryPrice, "Entrée", Accent, DashStyle.Dash, smallFont);
                DrawReference(e.Graphics, plot, minimum, maximum, _position.StopPrice, "Stop", Negative, DashStyle.Dash, smallFont);
                DrawReference(e.Graphics, plot, minimum, maximum, _position.TrailingStopPrice, "Suiveur", Warning, DashStyle.Dot, smallFont);
                DrawReference(e.Graphics, plot, minimum, maximum, _position.TargetPrice, "Objectif", Positive, DashStyle.Dash, smallFont);
                DrawReference(e.Graphics, plot, minimum, maximum, _position.CurrentPrice, "Cours", Foreground, DashStyle.Solid, smallFont);
            }
            else if (_entryOverride > 0)
                DrawReference(e.Graphics, plot, minimum, maximum, _entryOverride, "Entrée", Accent, DashStyle.Dash, smallFont);
        }

        private static void DrawReference(
            Graphics graphics,
            RectangleF plot,
            double minimum,
            double maximum,
            double value,
            string label,
            Color color,
            DashStyle dashStyle,
            Font font)
        {
            if (value <= 0 || value < minimum || value > maximum) return;
            var y = plot.Bottom - (float)((value - minimum) / (maximum - minimum) * plot.Height);
            using var pen = new Pen(color, 1.2f) { DashStyle = dashStyle };
            using var brush = new SolidBrush(color);
            graphics.DrawLine(pen, plot.Left, y, plot.Right, y);
            graphics.DrawString($"{label} {FormatPrice(value)}", font, brush, plot.Right - 126, y - 15);
        }
    }
}
