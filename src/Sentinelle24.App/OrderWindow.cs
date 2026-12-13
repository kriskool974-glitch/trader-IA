#if NEWUI
using System.Drawing.Drawing2D;
using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>Ce que l'utilisateur choisit dans la fenêtre d'ordre.</summary>
internal sealed record OrderChoice(TradeSide Side, double Amount, double Leverage, double StopFraction, double TargetFraction);

/// <summary>Résultat chiffré, recalculé à chaque changement (argent fictif, frais compris).</summary>
internal sealed record OrderPreview(
    bool IsValid,
    IReadOnlyList<string> Errors,
    double Entry,
    double Stop,
    double Target,
    double Liquidation,
    double LossAtStop,
    double GainAtTarget,
    double Fee,
    double Exposure);

/// <summary>
/// Trader IA 3 : fenêtre « avant d'acheter ». On choisit le sens, la mise, l'effet de levier, le stop loss et le
/// take profit, et on VOIT tout de suite ce que ça donne : niveaux de prix sur une échelle, gain et perte en euros,
/// prix de liquidation. Rien ne part tant qu'on n'a pas cliqué « Confirmer ». Argent fictif uniquement.
/// </summary>
internal sealed class OrderWindow : Form
{
    private static readonly Color Back = Color.FromArgb(3, 14, 25);
    private static readonly Color Panel2 = Color.FromArgb(12, 34, 52);
    private static readonly Color TextColor = Color.FromArgb(238, 241, 238);
    private static readonly Color Muted = Color.FromArgb(150, 165, 170);
    private static readonly Color Green = Color.FromArgb(46, 196, 112);
    private static readonly Color Red = Color.FromArgb(236, 72, 84);
    private static readonly Color Gold = Color.FromArgb(244, 178, 42);
    private static readonly double[] Leverages = { 1, 2, 3, 5, 10 };

    private readonly Func<OrderChoice, OrderPreview> _preview;
    private readonly Func<Task> _refreshQuote;
    private readonly string _name;
    private readonly NumericUpDown _amount = Number(5, 100_000, 0);
    private readonly NumericUpDown _stop = Number(0.2m, 50, 1);
    private readonly NumericUpDown _target = Number(0.2m, 200, 1);
    private readonly List<Button> _leverageButtons = new();
    private readonly Button _buy = new();
    private readonly Button _sell = new();
    private readonly Button _confirm = new();
    private readonly Label _summary = new();
    private readonly LevelsChart _chart = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3000 };
    private TradeSide _side;
    private double _leverage;

    public OrderChoice? Choice { get; private set; }

    public OrderWindow(string displayName, OrderChoice initial, Func<OrderChoice, OrderPreview> preview, Func<Task> refreshQuote)
    {
        _name = displayName;
        _preview = preview;
        _refreshQuote = refreshQuote;
        _side = initial.Side;
        _leverage = initial.Leverage;
        Text = $"{AppPaths.ProductName} — ordre {displayName} (argent fictif)";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Back;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(940, 600);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Back, Padding = new Padding(16) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 430));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var form = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, BackColor = Back, Margin = new Padding(0, 0, 16, 0) };
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));  // titre
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));  // sens
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));  // mise
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));  // levier
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));  // stop
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));  // objectif
        form.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // résumé
        form.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));  // boutons

        form.Controls.Add(new Label
        {
            Text = displayName,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 17f, FontStyle.Bold),
            ForeColor = TextColor
        }, 0, 0);

        var sides = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Back };
        sides.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        sides.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        Style(_buy, "▲  ACHETER\n(je gagne si ça monte)");
        Style(_sell, "▼  VENDRE\n(je gagne si ça baisse)");
        _buy.Click += (_, _) => { _side = TradeSide.Long; Recalculate(); };
        _sell.Click += (_, _) => { _side = TradeSide.Short; Recalculate(); };
        sides.Controls.Add(_buy, 0, 0);
        sides.Controls.Add(_sell, 1, 0);
        form.Controls.Add(sides, 0, 1);

        _amount.Value = (decimal)Math.Clamp(initial.Amount, 5, 100_000);
        form.Controls.Add(Field("Ma mise (€ fictifs)", _amount), 0, 2);

        var leverageRow = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Back, WrapContents = false, Padding = new Padding(0, 2, 0, 0) };
        foreach (var value in Leverages)
        {
            var button = new Button();
            Style(button, value <= 1 ? "x1\nsans levier" : $"x{value:0}");
            button.Size = new Size(78, 44);
            button.Tag = value;
            button.Margin = new Padding(0, 0, 6, 0);
            button.Click += (_, _) => { _leverage = value; Recalculate(); };
            _leverageButtons.Add(button);
            leverageRow.Controls.Add(button);
        }
        var leverageBox = new Panel { Dock = DockStyle.Fill, BackColor = Back };
        leverageBox.Controls.Add(leverageRow);
        leverageBox.Controls.Add(Caption("Effet de levier (le gain ET la perte sont multipliés)"));
        form.Controls.Add(leverageBox, 0, 3);

        _stop.Value = (decimal)Math.Clamp(initial.StopFraction * 100, 0.2, 50);
        _target.Value = (decimal)Math.Clamp(initial.TargetFraction * 100, 0.2, 200);
        form.Controls.Add(Field("Stop loss : je coupe si le prix va contre moi de (%)", _stop), 0, 4);
        form.Controls.Add(Field("Take profit : j'encaisse si le prix va dans mon sens de (%)", _target), 0, 5);

        _summary.Dock = DockStyle.Fill;
        _summary.Font = new Font("Segoe UI", 10.5f);
        _summary.ForeColor = TextColor;
        _summary.Padding = new Padding(0, 6, 0, 0);
        form.Controls.Add(_summary, 0, 6);

        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Back };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
        Style(_confirm, "");
        _confirm.Font = new Font("Segoe UI Semibold", 11f, FontStyle.Bold);
        _confirm.Click += (_, _) =>
        {
            var choice = CurrentChoice();
            if (!_preview(choice).IsValid) return;
            Choice = choice;
            DialogResult = DialogResult.OK;
            Close();
        };
        var cancel = new Button();
        Style(cancel, "Annuler");
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        CancelButton = cancel;
        actions.Controls.Add(_confirm, 0, 0);
        actions.Controls.Add(cancel, 1, 0);
        form.Controls.Add(actions, 0, 7);

        _chart.Dock = DockStyle.Fill;
        root.Controls.Add(form, 0, 0);
        root.Controls.Add(_chart, 1, 0);
        Controls.Add(root);

        _amount.ValueChanged += (_, _) => Recalculate();
        _stop.ValueChanged += (_, _) => Recalculate();
        _target.ValueChanged += (_, _) => Recalculate();
        _timer.Tick += async (_, _) =>
        {
            try
            {
                await _refreshQuote();
                if (!IsDisposed) Recalculate();
            }
            catch
            {
                // Cours non rafraîchi : on garde le dernier.
            }
        };
        Shown += (_, _) => _timer.Start();
        FormClosed += (_, _) => _timer.Dispose();
        Recalculate();
    }

    private OrderChoice CurrentChoice() =>
        new(_side, (double)_amount.Value, _leverage, (double)_stop.Value / 100d, (double)_target.Value / 100d);

    private void Recalculate()
    {
        var choice = CurrentChoice();
        var preview = _preview(choice);
        var culture = CultureInfo.CurrentCulture;
        Highlight(_buy, _side == TradeSide.Long, Green);
        Highlight(_sell, _side == TradeSide.Short, Red);
        foreach (var button in _leverageButtons)
            Highlight(button, button.Tag is double value && Math.Abs(value - _leverage) < 0.01, Gold);

        var verb = _side == TradeSide.Long ? "ACHETER" : "VENDRE";
        _confirm.Text = $"✔  Confirmer : {verb} {_name}" + (_leverage > 1 ? $" x{_leverage:0}" : "") + "\n(argent fictif)";
        _confirm.Enabled = preview.IsValid;
        Highlight(_confirm, preview.IsValid, _side == TradeSide.Long ? Green : Red);

        if (!preview.IsValid)
        {
            _summary.ForeColor = Red;
            _summary.Text = "Impossible pour le moment :\n• " + string.Join("\n• ", preview.Errors);
            _chart.Set(null, _side);
            return;
        }
        _summary.ForeColor = TextColor;
        var direction = _side == TradeSide.Long ? "monte" : "baisse";
        var against = _side == TradeSide.Long ? "descend" : "monte";
        _summary.Text =
            $"Je mise {Money(choice.Amount)} et je joue {Money(preview.Exposure)} (x{_leverage:0}).\n" +
            $"• Si le prix {direction} jusqu'à {Price(preview.Target)} €, je gagne {Money(preview.GainAtTarget)}.\n" +
            $"• S'il {against} jusqu'à {Price(preview.Stop)} €, je perds {Money(preview.LossAtStop)}.\n" +
            (preview.Liquidation > 0
                ? $"• Liquidation (toute la mise perdue) à {Price(preview.Liquidation)} €.\n"
                : "• Sans levier : pas de liquidation.\n") +
            $"• Frais d'entrée ≈ {Money(preview.Fee)}. Gain possible / perte possible : " +
            (preview.LossAtStop > 0 ? (preview.GainAtTarget / preview.LossAtStop).ToString("0.0", culture) : "—") + ".";
        _chart.Set(preview, _side);
    }

    private static string Money(double value) => value.ToString("N2", CultureInfo.CurrentCulture) + " €";

    internal static string Price(double value) => value switch
    {
        >= 1000 => value.ToString("N2", CultureInfo.CurrentCulture),
        >= 1 => value.ToString("N4", CultureInfo.CurrentCulture),
        >= 0.01 => value.ToString("0.000000", CultureInfo.CurrentCulture),
        // SHIB et autres prix minuscules : entrée, stop et objectif restent distincts (4 chiffres significatifs).
        _ => MarketListControl.FormatPrice(value)
    };

    private static NumericUpDown Number(decimal min, decimal max, int decimals) => new()
    {
        Minimum = min,
        Maximum = max,
        DecimalPlaces = decimals,
        Increment = decimals == 0 ? 10 : 0.5m,
        Width = 160,
        Font = new Font("Segoe UI Semibold", 13f, FontStyle.Bold),
        BackColor = Panel2,
        ForeColor = TextColor,
        TextAlign = HorizontalAlignment.Right
    };

    private static Label Caption(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Top,
        Height = 24,
        ForeColor = Muted,
        Font = new Font("Segoe UI", 9.5f)
    };

    private static Control Field(string caption, Control input)
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Back };
        input.Dock = DockStyle.Left;
        panel.Controls.Add(input);
        panel.Controls.Add(Caption(caption));
        return panel;
    }

    private static void Style(Button button, string text)
    {
        button.Text = text;
        button.Dock = DockStyle.Fill;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(24, 55, 76);
        button.BackColor = Panel2;
        button.ForeColor = TextColor;
        button.Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold);
        button.Margin = new Padding(0, 0, 8, 0);
        button.Cursor = Cursors.Hand;
        button.UseVisualStyleBackColor = false;
    }

    private static void Highlight(Button button, bool active, Color color)
    {
        button.BackColor = active ? color : Panel2;
        button.ForeColor = active ? Color.FromArgb(2, 12, 22) : TextColor;
    }
}

/// <summary>Échelle de prix verticale : objectif, entrée, stop et liquidation, avec les euros gagnés ou perdus.</summary>
internal sealed class LevelsChart : Control
{
    private static readonly Color Back = Color.FromArgb(7, 25, 40);
    private OrderPreview? _preview;
    private TradeSide _side;

    /// <summary>Ligne du milieu : l'entrée pour un nouvel ordre, le cours actuel pour une position ouverte.</summary>
    public string EntryLabel { get; set; } = "ENTRÉE (cours actuel)";
    public string EntryMoney { get; set; } = "0 €";

    public LevelsChart()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Back;
    }

    public void Set(OrderPreview? preview, TradeSide side)
    {
        _preview = preview;
        _side = side;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Back);
        using var titleFont = new Font("Segoe UI Semibold", 11f, FontStyle.Bold);
        using var font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold);
        using var small = new Font("Segoe UI", 9f);
        TextRenderer.DrawText(g, "CE QUI SE PASSE SELON LE PRIX", titleFont, new Point(14, 10), Color.FromArgb(150, 165, 170));
        if (_preview is not { IsValid: true } p)
        {
            TextRenderer.DrawText(g, "Choisis une mise valable pour voir les niveaux.", small, new Rectangle(0, 0, Width, Height),
                Color.FromArgb(150, 165, 170), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var levels = new List<(double Price, string Label, string Money, Color Color)>
        {
            (p.Target, "TAKE PROFIT", "+" + p.GainAtTarget.ToString("N2") + " €", Color.FromArgb(46, 196, 112)),
            (p.Entry, EntryLabel, EntryMoney, Color.FromArgb(238, 241, 238)),
            (p.Stop, "STOP LOSS", "−" + p.LossAtStop.ToString("N2") + " €", Color.FromArgb(236, 72, 84))
        };
        if (p.Liquidation > 0) levels.Add((p.Liquidation, "LIQUIDATION", "mise perdue", Color.FromArgb(150, 40, 50)));
        var prices = levels.Select(level => level.Price).Where(price => price > 0).ToList();
        var high = prices.Max();
        var low = prices.Min();
        var span = Math.Max(high - low, high * 0.001);
        high += span * 0.08;
        low -= span * 0.08;
        var top = 50;
        var bottom = Height - 24;
        int Y(double price) => (int)Math.Round(top + (high - price) / (high - low) * (bottom - top));

        // Zones : gain en vert entre l'entrée et l'objectif, perte en rouge entre l'entrée et le stop.
        var barLeft = 30;
        var barWidth = 54;
        void Zone(double from, double to, Color color)
        {
            var y1 = Math.Min(Y(from), Y(to));
            var y2 = Math.Max(Y(from), Y(to));
            using var brush = new SolidBrush(Color.FromArgb(90, color));
            g.FillRectangle(brush, barLeft, y1, barWidth, Math.Max(2, y2 - y1));
        }
        Zone(p.Entry, p.Target, Color.FromArgb(46, 196, 112));
        Zone(p.Entry, p.Stop, Color.FromArgb(236, 72, 84));

        var lastLabelY = int.MinValue;
        foreach (var level in levels.OrderByDescending(level => level.Price))
        {
            var y = Y(level.Price);
            using var pen = new Pen(level.Color, 2) { DashStyle = level.Label.StartsWith("ENTRÉE", StringComparison.Ordinal) ? DashStyle.Solid : DashStyle.Dash };
            g.DrawLine(pen, barLeft, y, Width - 16, y);
            // Étiquettes jamais les unes sur les autres.
            var labelY = Math.Max(y - 22, lastLabelY + 40);
            lastLabelY = labelY;
            TextRenderer.DrawText(g, $"{level.Label}   {OrderWindow.Price(level.Price)} €", font, new Point(barLeft + barWidth + 12, labelY), level.Color);
            TextRenderer.DrawText(g, level.Money, font, new Point(barLeft + barWidth + 12, labelY + 18), level.Color);
        }
        var arrow = _side == TradeSide.Long ? "▲ tu gagnes si ça monte" : "▼ tu gagnes si ça baisse";
        TextRenderer.DrawText(g, arrow, small, new Point(14, Height - 22), Color.FromArgb(244, 178, 42));
    }
}
#endif
