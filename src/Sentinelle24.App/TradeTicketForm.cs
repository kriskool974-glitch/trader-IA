using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Ticket d'ordre fictif inspiré des applis de trading mobiles :
/// ordre au marché ou limité, montant en un clic, stop loss et take profit
/// réglables en prix, en pourcentage ou en euros, stop suiveur, et onglet Détails.
/// Aucun ordre réel : le formulaire ne fait que préparer une décision en argent fictif.
/// </summary>
public sealed class TradeTicketForm : Form
{
    private static readonly Color Back = Color.FromArgb(3, 14, 25);
    private static readonly Color Panel1 = Color.FromArgb(7, 25, 40);
    private static readonly Color Panel2 = Color.FromArgb(12, 34, 52);
    private static readonly Color Fore = Color.FromArgb(238, 241, 238);
    private static readonly Color Muted = Color.FromArgb(160, 172, 176);
    private static readonly Color Up = Color.FromArgb(46, 196, 112);
    private static readonly Color Down = Color.FromArgb(236, 72, 84);
    private static readonly Color Gold = Color.FromArgb(244, 178, 42);
    private static readonly Color Border = Color.FromArgb(24, 55, 76);

    private readonly string _product;
    private readonly TradingCosts _costs;
    private readonly double _availableCash;
    private readonly double _minimumAmount;
    private readonly Func<CancellationToken, Task<MarketQuote?>> _quoteProvider;
    private readonly Func<CancellationToken, Task<OrderBookDepth?>> _depthProvider;
    private readonly MarketTicker? _ticker;
    private readonly LeverageSettings _leverageSettings;
    private readonly double _leverageCash;
    private readonly Func<OrderBookDepth?, AgentVerdict?>? _agentEvaluator;
    private TradeSide _side = TradeSide.Long;
    private readonly Button _buySide = new();
    private readonly Button _sellSide = new();
    private readonly ComboBox _leverage = new();
    private AgentVerdict? _verdict;
    private readonly CancellationTokenSource _cts = new();
    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 2_000 };

    private MarketQuote? _quote;
    private TicketOrderType _orderType = TicketOrderType.Market;
    private bool _syncing;
    private bool _refreshing;

    private readonly Label _priceHeader = new();
    private readonly Button _marketTab = new();
    private readonly Button _limitTab = new();
    private readonly Button _detailsTab = new();
    private readonly Panel _orderPanel = new();
    private readonly Panel _detailsPanel = new();
    private readonly Panel _limitRow = new();
    private readonly NumericUpDown _limitPrice = new();
    private readonly NumericUpDown _amount = new();
    private readonly Label _available = new();
    private readonly CheckBox _stopEnabled = new();
    private readonly ComboBox _stopUnit = new();
    private readonly NumericUpDown _stopValue = new();
    private readonly TrackBar _stopSlider = new();
    private readonly CheckBox _targetEnabled = new();
    private readonly ComboBox _targetUnit = new();
    private readonly NumericUpDown _targetValue = new();
    private readonly TrackBar _targetSlider = new();
    private readonly CheckBox _trailingEnabled = new();
    private readonly NumericUpDown _trailingValue = new();
    private readonly Label _summary = new();
    private readonly Button _confirm = new();
    private readonly SentimentBar _sentimentBar = new();
    private readonly Label _details = new();

    public TradeTicketForm(
        string product,
        MarketQuote? initialQuote,
        MarketTicker? ticker,
        TradingCosts costs,
        double availableCash,
        double minimumAmount,
        double suggestedAmount,
        double defaultStopFraction,
        double defaultTargetFraction,
        double defaultTrailingFraction,
        Func<CancellationToken, Task<MarketQuote?>> quoteProvider,
        Func<CancellationToken, Task<OrderBookDepth?>> depthProvider,
        LeverageSettings? leverageSettings = null,
        double leverageCash = 0,
        Func<OrderBookDepth?, AgentVerdict?>? agentEvaluator = null,
        TradeSide initialSide = TradeSide.Long)
    {
        _leverageSettings = leverageSettings ?? LeverageSettings.CoinbaseFuturesPaper;
        _leverageCash = leverageCash;
        _agentEvaluator = agentEvaluator;
        _side = initialSide;
        _product = product;
        _quote = initialQuote;
        _ticker = ticker;
        _costs = costs;
        _availableCash = availableCash;
        _minimumAmount = minimumAmount;
        _quoteProvider = quoteProvider;
        _depthProvider = depthProvider;

        Text = $"GoldenEye24 — Ordre fictif {product}";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Back;
        ForeColor = Fore;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(560, 900);
        AutoScaleMode = AutoScaleMode.Dpi;

        BuildLayout();
        ConfigureEditors(suggestedAmount, defaultStopFraction, defaultTargetFraction, defaultTrailingFraction);
        SelectTab(TicketOrderType.Market, false);
        UpdateHeader();
        Recalculate();

        _refreshTimer.Tick += async (_, _) => await RefreshMarketAsync(false);
        Shown += async (_, _) =>
        {
            ActiveControl = _amount;
            _orderPanel.AutoScrollPosition = Point.Empty;
            await RefreshMarketAsync(true);
            _refreshTimer.Start();
        };
        FormClosed += (_, _) =>
        {
            _refreshTimer.Stop();
            _cts.Cancel();
        };
    }

    /// <summary>Plan validé au moment de la confirmation.</summary>
    public TradeTicketPlan? ConfirmedPlan { get; private set; }
    public TradeTicketRequest? ConfirmedRequest { get; private set; }
    public double ConfirmedTrailingFraction { get; private set; }
    public LeverageTicketPlan? ConfirmedLeveragePlan { get; private set; }

    private double SelectedLeverage => _leverage.SelectedIndex < 0 ? 1 : _leverage.SelectedIndex + 1;
    private bool IsLeveraged => _side == TradeSide.Short || SelectedLeverage > 1;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refreshTimer.Dispose();
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Back,
            Padding = new Padding(16, 12, 16, 12)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));

        var header = new Panel { Dock = DockStyle.Fill, BackColor = Back };
        var title = new Label
        {
            Text = _product.Replace("-EUR", " / EUR", StringComparison.OrdinalIgnoreCase),
            Dock = DockStyle.Top,
            Height = 34,
            Font = new Font("Segoe UI Semibold", 16, FontStyle.Bold),
            ForeColor = Fore
        };
        _priceHeader.Dock = DockStyle.Fill;
        _priceHeader.Font = new Font("Segoe UI", 10);
        _priceHeader.ForeColor = Muted;
        header.Controls.Add(_priceHeader);
        header.Controls.Add(title);
        root.Controls.Add(header, 0, 0);

        var tabs = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = Back };
        for (var index = 0; index < 3; index++) tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        StyleTab(_marketTab, "Ordre au marché");
        StyleTab(_limitTab, "Ordre limité");
        StyleTab(_detailsTab, "Détails");
        _marketTab.Click += (_, _) => SelectTab(TicketOrderType.Market, false);
        _limitTab.Click += (_, _) => SelectTab(TicketOrderType.Limit, false);
        _detailsTab.Click += (_, _) => SelectTab(_orderType, true);
        tabs.Controls.Add(_marketTab, 0, 0);
        tabs.Controls.Add(_limitTab, 1, 0);
        tabs.Controls.Add(_detailsTab, 2, 0);
        root.Controls.Add(tabs, 0, 1);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Back };
        _orderPanel.Dock = DockStyle.Fill;
        _orderPanel.AutoScroll = true;
        _orderPanel.BackColor = Back;
        _detailsPanel.Dock = DockStyle.Fill;
        _detailsPanel.BackColor = Back;
        _detailsPanel.Visible = false;
        BuildOrderPanel();
        BuildDetailsPanel();
        body.Controls.Add(_orderPanel);
        body.Controls.Add(_detailsPanel);
        root.Controls.Add(body, 0, 2);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Back };
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        _confirm.Dock = DockStyle.Fill;
        _confirm.FlatStyle = FlatStyle.Flat;
        _confirm.FlatAppearance.BorderSize = 0;
        _confirm.BackColor = Up;
        _confirm.ForeColor = Color.White;
        _confirm.Font = new Font("Segoe UI Semibold", 13, FontStyle.Bold);
        _confirm.Cursor = Cursors.Hand;
        _confirm.Margin = new Padding(0, 4, 0, 4);
        _confirm.Click += (_, _) => Confirm();
        var cancel = new Button
        {
            Text = "Annuler",
            Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat,
            BackColor = Back,
            ForeColor = Muted,
            Cursor = Cursors.Hand,
            DialogResult = DialogResult.Cancel
        };
        cancel.FlatAppearance.BorderSize = 0;
        footer.Controls.Add(_confirm, 0, 0);
        footer.Controls.Add(cancel, 0, 1);
        root.Controls.Add(footer, 0, 3);
        CancelButton = cancel;

        Controls.Add(root);
    }

    private void BuildOrderPanel()
    {
        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            BackColor = Back,
            Padding = new Padding(0, 6, 0, 6)
        };
        const int width = 512;

        var sideCard = Card(width, 104);
        StyleSide(_buySide, "ACHETER", Up);
        StyleSide(_sellSide, "VENDRE", Down);
        _buySide.SetBounds(12, 10, 236, 44);
        _sellSide.SetBounds(264, 10, 236, 44);
        _buySide.Click += (_, _) => { _side = TradeSide.Long; Recalculate(); };
        _sellSide.Click += (_, _) => { _side = TradeSide.Short; Recalculate(); };
        sideCard.Controls.Add(_buySide);
        sideCard.Controls.Add(_sellSide);
        sideCard.Controls.Add(Caption("Effet de levier", 12, 68));
        _leverage.DropDownStyle = ComboBoxStyle.DropDownList;
        _leverage.FlatStyle = FlatStyle.Flat;
        _leverage.BackColor = Panel2;
        _leverage.ForeColor = Fore;
        _leverage.Font = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold);
        for (var multiple = 1; multiple <= (int)_leverageSettings.MaximumLeverage; multiple++)
            _leverage.Items.Add(multiple == 1 ? "x1 (sans levier)" : $"x{multiple}");
        _leverage.SelectedIndex = 0;
        _leverage.SetBounds(110, 64, 170, 28);
        _leverage.SelectedIndexChanged += (_, _) => Recalculate();
        sideCard.Controls.Add(_leverage);
        sideCard.Controls.Add(Caption("Vendre sans détenir = vente à découvert (compte Démo à levier)", 290, 70));
        stack.Controls.Add(sideCard);

        _limitRow.Size = new Size(width, 70);
        _limitRow.BackColor = Panel1;
        _limitRow.Margin = new Padding(0, 0, 0, 8);
        _limitRow.Controls.Add(Caption("Prix limite (€) — l'achat part seulement si le prix vendeur descend jusque-là", 10, 6));
        PlaceNumeric(_limitPrice, 12, 32, 250);
        _limitRow.Controls.Add(_limitPrice);
        stack.Controls.Add(_limitRow);

        var amountCard = Card(width, 118);
        amountCard.Controls.Add(Caption("Montant ou mise (€)", 10, 6));
        PlaceNumeric(_amount, 12, 30, 200);
        amountCard.Controls.Add(_amount);
        _available.SetBounds(225, 34, 280, 22);
        _available.ForeColor = Muted;
        amountCard.Controls.Add(_available);
        var x = 12;
        foreach (var share in TradeTicketCalculator.QuickShares)
        {
            var quick = SmallButton(share.ToString("P0", CultureInfo.CurrentCulture));
            quick.SetBounds(x, 72, 112, 32);
            var captured = share;
            quick.Click += (_, _) =>
            {
                var value = TradeTicketCalculator.AmountFromShare(IsLeveraged ? _leverageCash : _availableCash, captured);
                SetNumeric(_amount, value);
            };
            amountCard.Controls.Add(quick);
            x += 122;
        }
        stack.Controls.Add(amountCard);

        stack.Controls.Add(ProtectionCard(width, "Stop loss", _stopEnabled, _stopUnit, _stopValue, _stopSlider, Down,
            new[] { "Prix de déclenchement (€)", "Baisse maximale (%)", "Perte maximale (€)" }));
        stack.Controls.Add(ProtectionCard(width, "Take profit", _targetEnabled, _targetUnit, _targetValue, _targetSlider, Up,
            new[] { "Prix objectif (€)", "Hausse visée (%)", "Gain net visé (€)" }));

        var trailingCard = Card(width, 52);
        _trailingEnabled.Text = "Stop suiveur (remonte avec le prix)";
        _trailingEnabled.ForeColor = Fore;
        _trailingEnabled.SetBounds(12, 14, 290, 24);
        trailingCard.Controls.Add(_trailingEnabled);
        PlaceNumeric(_trailingValue, 320, 12, 110);
        trailingCard.Controls.Add(_trailingValue);
        trailingCard.Controls.Add(Caption("%", 438, 16));
        stack.Controls.Add(trailingCard);

        _summary.AutoSize = true;
        _summary.MinimumSize = new Size(width, 80);
        _summary.MaximumSize = new Size(width, 0);
        _summary.BackColor = Panel1;
        _summary.ForeColor = Fore;
        _summary.Padding = new Padding(10, 8, 10, 8);
        _summary.Font = new Font("Segoe UI", 9.5f);
        stack.Controls.Add(_summary);

        _orderPanel.Controls.Add(stack);
    }

    private Control ProtectionCard(
        int width, string title, CheckBox enabled, ComboBox unit, NumericUpDown value, TrackBar slider,
        Color color, string[] units)
    {
        var card = Card(width, 128);
        enabled.Text = title;
        enabled.ForeColor = color;
        enabled.Font = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold);
        enabled.SetBounds(12, 8, 160, 26);
        card.Controls.Add(enabled);
        unit.DropDownStyle = ComboBoxStyle.DropDownList;
        unit.FlatStyle = FlatStyle.Flat;
        unit.BackColor = Panel2;
        unit.ForeColor = Fore;
        unit.Items.AddRange(units);
        unit.SetBounds(180, 8, 320, 26);
        card.Controls.Add(unit);
        PlaceNumeric(value, 12, 44, 200);
        card.Controls.Add(value);
        slider.Minimum = 1;
        slider.Maximum = 100;
        slider.TickStyle = TickStyle.None;
        slider.BackColor = Panel1;
        slider.SetBounds(220, 42, 285, 30);
        card.Controls.Add(slider);
        card.Controls.Add(Caption("Curseur : de 0,1 % à 10 % du prix d'entrée", 222, 78));
        return card;
    }

    private void BuildDetailsPanel()
    {
        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Back,
            Padding = new Padding(0, 8, 0, 0)
        };
        var sentimentCard = Card(512, 110);
        sentimentCard.Controls.Add(Caption("Sentiment du carnet Coinbase (euros posés à ±1 % du prix)", 10, 8));
        _sentimentBar.SetBounds(12, 36, 488, 60);
        sentimentCard.Controls.Add(_sentimentBar);
        stack.Controls.Add(sentimentCard);
        _details.AutoSize = true;
        _details.MinimumSize = new Size(512, 120);
        _details.MaximumSize = new Size(512, 0);
        _details.BackColor = Panel1;
        _details.ForeColor = Fore;
        _details.Padding = new Padding(12, 10, 12, 10);
        _details.Font = new Font("Segoe UI", 10f);
        stack.Controls.Add(_details);
        _detailsPanel.Controls.Add(stack);
    }

    private void ConfigureEditors(double suggestedAmount, double stop, double target, double trailing)
    {
        var reference = _quote?.Ask > 0 ? _quote.Ask : _ticker?.Price ?? 1;
        var priceDecimals = PriceDecimals(reference);
        ConfigureNumeric(_limitPrice, priceDecimals, 0, (decimal)Math.Max(1, reference * 100));
        SetNumeric(_limitPrice, reference * 0.995);
        ConfigureNumeric(_amount, 2, 0, (decimal)Math.Max(1, Math.Floor(Math.Max(_availableCash, _leverageCash) * 100) / 100));
        SetNumeric(_amount, Math.Min(_availableCash, Math.Max(_minimumAmount, suggestedAmount)));
        _available.Text = $"Disponible : {_availableCash.ToString("N2", CultureInfo.CurrentCulture)} €";

        ConfigureNumeric(_trailingValue, 2, 0.1m, 50m);
        SetNumeric(_trailingValue, Math.Max(0.1, trailing * 100));
        _trailingEnabled.Checked = trailing > 0;

        _stopEnabled.Checked = stop > 0;
        _targetEnabled.Checked = target > 0;
        _stopUnit.SelectedIndex = 1;
        _targetUnit.SelectedIndex = 1;
        ApplyUnit(_stopUnit, _stopValue, false);
        ApplyUnit(_targetUnit, _targetValue, true);
        SetNumeric(_stopValue, Math.Max(0.1, stop * 100));
        SetNumeric(_targetValue, Math.Max(0.1, target * 100));
        SyncSlider(_stopSlider, stop);
        SyncSlider(_targetSlider, target);

        foreach (var numeric in new[] { _amount, _limitPrice, _stopValue, _targetValue, _trailingValue })
            numeric.ValueChanged += (_, _) => { if (!_syncing) Recalculate(); };
        foreach (var check in new[] { _stopEnabled, _targetEnabled, _trailingEnabled })
            check.CheckedChanged += (_, _) => Recalculate();
        _stopUnit.SelectedIndexChanged += (_, _) => UnitChanged(_stopUnit, _stopValue, _stopSlider, false);
        _targetUnit.SelectedIndexChanged += (_, _) => UnitChanged(_targetUnit, _targetValue, _targetSlider, true);
        _stopSlider.Scroll += (_, _) => SliderMoved(_stopSlider, _stopUnit, _stopValue, false);
        _targetSlider.Scroll += (_, _) => SliderMoved(_targetSlider, _targetUnit, _targetValue, true);
    }

    private void UnitChanged(ComboBox unit, NumericUpDown value, TrackBar slider, bool target)
    {
        ApplyUnit(unit, value, target);
        SliderMoved(slider, unit, value, target);
    }

    private void ApplyUnit(ComboBox unit, NumericUpDown value, bool target)
    {
        _syncing = true;
        try
        {
            switch (unit.SelectedIndex)
            {
                case 0:
                    var reference = ReferencePrice();
                    ConfigureNumeric(value, PriceDecimals(reference), 0, (decimal)Math.Max(1, reference * 100));
                    break;
                case 1:
                    ConfigureNumeric(value, 2, 0.01m, target ? 500m : 99m);
                    break;
                default:
                    ConfigureNumeric(value, 2, 0.01m, (decimal)Math.Max(1, target ? _availableCash * 10 : _availableCash));
                    break;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SliderMoved(TrackBar slider, ComboBox unit, NumericUpDown value, bool target)
    {
        var fraction = slider.Value / 1000d;
        var reference = ReferencePrice();
        var fill = reference <= 0 ? 0 : _side == TradeSide.Long ? _costs.BuyFill(reference) : (_quote?.Bid ?? reference);
        var amount = (double)_amount.Value;
        _syncing = true;
        try
        {
            switch (unit.SelectedIndex)
            {
                case 0:
                    var up = target == (_side == TradeSide.Long);
                    SetNumeric(value, fill * (up ? 1 + fraction : 1 - fraction));
                    break;
                case 1:
                    SetNumeric(value, fraction * 100);
                    break;
                default:
                    SetNumeric(value, Math.Max(0.01, amount * fraction));
                    break;
            }
        }
        finally
        {
            _syncing = false;
        }
        Recalculate();
    }

    private static void SyncSlider(TrackBar slider, double fraction) =>
        slider.Value = Math.Clamp((int)Math.Round(fraction * 1000), slider.Minimum, slider.Maximum);

    private void SelectTab(TicketOrderType type, bool details)
    {
        _orderType = type;
        _orderPanel.Visible = !details;
        _detailsPanel.Visible = details;
        _limitRow.Visible = type == TicketOrderType.Limit;
        foreach (var (button, active) in new[]
                 {
                     (_marketTab, !details && type == TicketOrderType.Market),
                     (_limitTab, !details && type == TicketOrderType.Limit),
                     (_detailsTab, details)
                 })
        {
            button.ForeColor = active ? Gold : Muted;
            button.FlatAppearance.BorderColor = active ? Gold : Back;
            button.FlatAppearance.BorderSize = active ? 1 : 0;
        }
        Recalculate();
    }

    private double ReferencePrice() =>
        _orderType == TicketOrderType.Limit && _limitPrice.Value > 0
            ? (double)_limitPrice.Value
            : _quote?.Ask > 0 ? _quote.Ask : _ticker?.Price ?? 0;

    private TradeTicketRequest BuildRequest() => new(
        _product,
        _orderType,
        (double)_amount.Value,
        _quote?.Ask ?? 0,
        _quote?.Bid ?? 0,
        _orderType == TicketOrderType.Limit ? (double)_limitPrice.Value : null,
        Protection(_stopEnabled, _stopUnit, _stopValue),
        Protection(_targetEnabled, _targetUnit, _targetValue),
        _trailingEnabled.Checked ? (double)_trailingValue.Value / 100d : 0);

    private static ProtectionInput Protection(CheckBox enabled, ComboBox unit, NumericUpDown value)
    {
        if (!enabled.Checked) return ProtectionInput.Off;
        var kind = unit.SelectedIndex switch
        {
            0 => ProtectionUnit.Price,
            1 => ProtectionUnit.Percent,
            _ => ProtectionUnit.Euros
        };
        var number = (double)value.Value;
        return new ProtectionInput(true, kind, kind == ProtectionUnit.Percent ? number / 100d : number);
    }

    private void Recalculate()
    {
        foreach (var control in new Control[] { _stopUnit, _stopValue, _stopSlider })
            control.Enabled = _stopEnabled.Checked;
        foreach (var control in new Control[] { _targetUnit, _targetValue, _targetSlider })
            control.Enabled = _targetEnabled.Checked;
        _trailingValue.Enabled = _trailingEnabled.Checked;

        UpdateSideButtons();
        if (IsLeveraged)
        {
            RecalculateLeveraged();
            UpdateDetails();
            return;
        }
        _available.Text = $"Disponible : {_availableCash.ToString("N2", CultureInfo.CurrentCulture)} €";
        var plan = TradeTicketCalculator.Plan(BuildRequest(), _costs, _availableCash, _minimumAmount);
        var culture = CultureInfo.CurrentCulture;
        var lines = new List<string>();
        if (_verdict is not null) lines.Add("🤖 " + _verdict.Summary);
        if (plan.IsValid)
        {
            lines.Add($"Quantité estimée : {plan.Quantity.ToString("0.########", culture)} {_product.Split('-')[0]}  •  prix d'entrée estimé {Price(plan.EstimatedFill)} €");
            lines.Add($"Frais d'achat simulés : {plan.EntryFee.ToString("N2", culture)} €  •  point mort (frais compris) : {Price(plan.BreakEvenPrice)} €");
            lines.Add(plan.StopPrice > 0
                ? $"Stop loss à {Price(plan.StopPrice)} € (−{plan.StopLossFraction.ToString("P2", culture)}) → {Money(plan.LossAtStop)}"
                : "Stop loss : désactivé");
            lines.Add(plan.TargetPrice > 0
                ? $"Take profit à {Price(plan.TargetPrice)} € (+{plan.TakeProfitFraction.ToString("P2", culture)}) → {Money(plan.GainAtTarget)}"
                : "Take profit : désactivé");
            if (plan.RewardToRisk > 0)
                lines.Add($"Rapport gain / risque : {plan.RewardToRisk.ToString("0.00", culture)}");
        }
        lines.AddRange(plan.Errors.Select(error => "⛔ " + error));
        lines.AddRange(plan.Warnings.Select(warning => "⚠ " + warning));
        lines.Add("Argent fictif uniquement — aucun ordre n'est envoyé à Coinbase.");
        _summary.Text = string.Join("\n", lines);
        _summary.ForeColor = plan.IsValid ? Fore : Down;

        _confirm.Enabled = plan.IsValid;
        _confirm.BackColor = plan.IsValid ? Up : Color.FromArgb(40, 70, 60);
        _confirm.Text = _orderType == TicketOrderType.Limit
            ? $"PLACER L'ORDRE LIMITÉ @ {Price((double)_limitPrice.Value)} €"
            : $"ACHETER @ {Price(_quote?.Ask ?? 0)} €";
        UpdateDetails();
    }

    private LeverageTicketPlan BuildLeveragePlan() => LeverageTicketCalculator.Plan(
        _side,
        (double)_amount.Value,
        SelectedLeverage,
        _quote?.Bid ?? 0,
        _quote?.Ask ?? 0,
        Protection(_stopEnabled, _stopUnit, _stopValue),
        Protection(_targetEnabled, _targetUnit, _targetValue),
        _leverageSettings,
        _leverageCash,
        _minimumAmount);

    private void RecalculateLeveraged()
    {
        var culture = CultureInfo.CurrentCulture;
        _available.Text = $"Compte Démo à levier : {_leverageCash.ToString("N2", culture)} €";
        var plan = BuildLeveragePlan();
        var lines = new List<string>();
        if (_verdict is not null) lines.Add("🤖 " + _verdict.Summary);
        if (_orderType == TicketOrderType.Limit)
        {
            lines.Add("⛔ L'ordre limité existe seulement en achat au comptant (x1). Choisissez « Ordre au marché ».");
            _summary.Text = string.Join("\n", lines);
            _summary.ForeColor = Down;
            _confirm.Enabled = false;
            _confirm.BackColor = Color.FromArgb(40, 70, 60);
            return;
        }
        if (plan.IsValid)
        {
            var verb = plan.Side == TradeSide.Long ? "Achat" : "Vente à découvert";
            lines.Add($"{verb} x{plan.Leverage:0} : mise {plan.Margin.ToString("N2", culture)} € → exposition {plan.Exposure.ToString("N2", culture)} €");
            lines.Add($"Prix d'entrée estimé {Price(plan.EntryPrice)} €  •  frais d'ouverture {plan.OpenFee.ToString("N2", culture)} €");
            lines.Add($"Prix de LIQUIDATION : {Price(plan.LiquidationPrice)} € (la mise est alors perdue)");
            lines.Add(plan.StopPrice > 0 ? $"Stop loss à {Price(plan.StopPrice)} € → {Money(plan.LossAtStop)}" : "Stop loss : désactivé");
            lines.Add(plan.TargetPrice > 0 ? $"Take profit à {Price(plan.TargetPrice)} € → {Money(plan.GainAtTarget)}" : "Take profit : désactivé");
        }
        lines.AddRange(plan.Errors.Select(error => "⛔ " + error));
        lines.AddRange(plan.Warnings.Select(warning => "⚠ " + warning));
        lines.Add("Argent fictif uniquement — aucun ordre n'est envoyé à Coinbase.");
        _summary.Text = string.Join("\n", lines);
        _summary.ForeColor = plan.IsValid ? Fore : Down;
        _confirm.Enabled = plan.IsValid;
        var color = _side == TradeSide.Long ? Up : Down;
        _confirm.BackColor = plan.IsValid ? color : Color.FromArgb(70, 50, 50);
        _confirm.Text = _side == TradeSide.Long
            ? $"ACHETER x{SelectedLeverage:0} @ {Price(_quote?.Ask ?? 0)} €"
            : $"VENDRE x{SelectedLeverage:0} @ {Price(_quote?.Bid ?? 0)} €";
    }

    private void UpdateSideButtons()
    {
        _buySide.BackColor = _side == TradeSide.Long ? Up : Panel2;
        _buySide.ForeColor = _side == TradeSide.Long ? Color.White : Muted;
        _sellSide.BackColor = _side == TradeSide.Short ? Down : Panel2;
        _sellSide.ForeColor = _side == TradeSide.Short ? Color.White : Muted;
    }

    private static void StyleSide(Button button, string text, Color color)
    {
        button.Text = text;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = color;
        button.FlatAppearance.BorderSize = 1;
        button.Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
    }

    private void Confirm()
    {
        if (IsLeveraged)
        {
            var leveragePlan = BuildLeveragePlan();
            if (!leveragePlan.IsValid || _orderType == TicketOrderType.Limit)
            {
                Recalculate();
                return;
            }
            ConfirmedLeveragePlan = leveragePlan;
            ConfirmedRequest = BuildRequest();
            DialogResult = DialogResult.OK;
            Close();
            return;
        }
        var request = BuildRequest();
        var plan = TradeTicketCalculator.Plan(request, _costs, _availableCash, _minimumAmount);
        if (!plan.IsValid)
        {
            Recalculate();
            return;
        }
        ConfirmedRequest = request;
        ConfirmedPlan = plan;
        ConfirmedTrailingFraction = request.TrailingStopFraction;
        DialogResult = DialogResult.OK;
        Close();
    }

    private OrderBookDepth? _depth;

    private async Task RefreshMarketAsync(bool first)
    {
        if (_refreshing || _cts.IsCancellationRequested) return;
        _refreshing = true;
        try
        {
            var quote = await _quoteProvider(_cts.Token);
            if (quote is not null) _quote = quote;
            if (first || _detailsPanel.Visible || DateTimeOffset.UtcNow.Second % 6 < 2)
            {
                var depth = await _depthProvider(_cts.Token);
                if (depth is not null) _depth = depth;
            }
            if (IsDisposed) return;
            if (_agentEvaluator is not null) _verdict = _agentEvaluator(_depth);
            if (first && _quote is not null && _quote.Ask > 0)
            {
                _syncing = true;
                try
                {
                    SetNumeric(_limitPrice, _quote.Ask * 0.995);
                }
                finally
                {
                    _syncing = false;
                }
            }
            UpdateHeader();
            Recalculate();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, $"Ticket d'ordre {_product}");
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void UpdateHeader()
    {
        var culture = CultureInfo.CurrentCulture;
        if (_quote is null || _quote.Ask <= 0)
        {
            _priceHeader.Text = "Cours acheteur/vendeur Coinbase en attente…";
            return;
        }
        var change = _ticker is null ? "" : $"   •   24 h {_ticker.Change24hFraction.ToString("+0.00 %;-0.00 %;0.00 %", culture)}";
        _priceHeader.Text =
            $"Vendre {Price(_quote.Bid)} €   |   Acheter {Price(_quote.Ask)} €\n" +
            $"Spread {_quote.SpreadPercent.ToString("P3", culture)}{change}   •   {_quote.TimestampUtc.ToLocalTime():HH:mm:ss}";
        _priceHeader.ForeColor = _ticker is null || _ticker.Change24hFraction >= 0 ? Up : Down;
    }

    private void UpdateDetails()
    {
        var culture = CultureInfo.CurrentCulture;
        var sentiment = _depth is null ? null : BookSentiment.FromDepth(_depth);
        _sentimentBar.SetValue(sentiment);
        var lines = new List<string>();
        if (_verdict is not null)
        {
            lines.Add("AGENTS IA");
            lines.AddRange(_verdict.Opinions.Select(opinion => $"• {opinion.Agent} — {opinion.StanceLabel} : {opinion.Reason}"));
            lines.Add("→ " + _verdict.Summary);
            lines.Add("");
        }
        lines.AddRange(new[]
        {
            "CONDITIONS DE TRADING (simulation)",
            $"Marché : {_product} — comptant (spot), sans effet de levier",
            $"Prix acheteur / vendeur : {Price(_quote?.Bid ?? 0)} / {Price(_quote?.Ask ?? 0)} €",
            $"Spread : {(_quote?.SpreadPercent ?? 0).ToString("P3", culture)}",
            $"Frais simulés : {_costs.TakerFeeRate.ToString("P2", culture)} par ordre + glissement {_costs.SlippageRate.ToString("P2", culture)}",
            $"Aller-retour complet : environ {_costs.RoundTripRate.ToString("P2", culture)}",
            $"Montant minimum : {_minimumAmount.ToString("N2", culture)} €",
            $"Levier (compte Démo) : jusqu'à x{_leverageSettings.MaximumLeverage:0}, frais {_leverageSettings.FeeRate.ToString("P2", culture)}, financement {(_leverageSettings.FundingRatePerHour * 8).ToString("P3", culture)} / 8 h",
            ""
        });
        if (_ticker is not null)
        {
            lines.Add($"Variation 24 h : {_ticker.Change24hFraction.ToString("+0.00 %;-0.00 %;0.00 %", culture)}");
            lines.Add($"Volume 24 h : {_ticker.Volume24hEuros.ToString("N0", culture)} €");
        }
        if (sentiment is not null)
        {
            lines.Add($"Euros côté acheteurs (±1 %) : {sentiment.BidEuros.ToString("N0", culture)} €");
            lines.Add($"Euros côté vendeurs (±1 %) : {sentiment.AskEuros.ToString("N0", culture)} €");
            lines.Add(sentiment.BuyerShare >= 0.6
                ? "Lecture : les acheteurs dominent le carnet."
                : sentiment.SellerShare >= 0.6
                    ? "Lecture : les vendeurs dominent le carnet."
                    : "Lecture : carnet équilibré.");
        }
        lines.Add("");
        lines.Add("Stop loss et take profit sont surveillés par GoldenEye24 à chaque actualisation " +
                  "des cours ; la vente fictive se fait au prix acheteur.");
        _details.Text = string.Join("\n", lines);
    }

    private static string Price(double value) => MarketListControl.FormatPrice(value);

    private static string Money(double value) =>
        (value > 0 ? "+" : "") + value.ToString("N2", CultureInfo.CurrentCulture) + " €";

    private static int PriceDecimals(double price) => price >= 1000 ? 2 : price >= 1 ? 4 : price >= 0.01 ? 5 : 8;

    private static void ConfigureNumeric(NumericUpDown numeric, int decimals, decimal minimum, decimal maximum)
    {
        var current = numeric.Value;
        numeric.DecimalPlaces = decimals;
        numeric.Minimum = minimum;
        numeric.Maximum = Math.Max(minimum + 1, maximum);
        numeric.Increment = decimals >= 4 ? 0.0001m : decimals >= 2 ? 0.01m : 1m;
        numeric.Value = Math.Clamp(current, numeric.Minimum, numeric.Maximum);
    }

    private static void SetNumeric(NumericUpDown numeric, double value)
    {
        if (!double.IsFinite(value)) return;
        var rounded = Math.Round((decimal)Math.Clamp(value, -7.9e27, 7.9e27), numeric.DecimalPlaces);
        numeric.Value = Math.Clamp(rounded, numeric.Minimum, numeric.Maximum);
    }

    private void PlaceNumeric(NumericUpDown numeric, int x, int y, int width)
    {
        numeric.SetBounds(x, y, width, 30);
        numeric.BackColor = Panel2;
        numeric.ForeColor = Fore;
        numeric.BorderStyle = BorderStyle.FixedSingle;
        numeric.Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold);
        numeric.ThousandsSeparator = true;
    }

    private static Panel Card(int width, int height) => new()
    {
        Size = new Size(width, height),
        BackColor = Panel1,
        Margin = new Padding(0, 0, 0, 8)
    };

    private static Label Caption(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true,
        ForeColor = Muted,
        Font = new Font("Segoe UI", 8.5f)
    };

    private static Button SmallButton(string text)
    {
        var button = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            BackColor = Panel2,
            ForeColor = Fore,
            Cursor = Cursors.Hand,
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold)
        };
        button.FlatAppearance.BorderColor = Border;
        return button;
    }

    private static void StyleTab(Button button, string text)
    {
        button.Text = text;
        button.Dock = DockStyle.Fill;
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = Back;
        button.ForeColor = Muted;
        button.Font = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
        button.Margin = new Padding(2);
    }

    /// <summary>Barre rouge / verte : part des vendeurs et des acheteurs dans le carnet.</summary>
    private sealed class SentimentBar : Control
    {
        private BookSentiment? _value;

        public SentimentBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Panel1;
        }

        public void SetValue(BookSentiment? value)
        {
            _value = value;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            using var font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold);
            if (_value is null)
            {
                TextRenderer.DrawText(g, "Lecture du carnet en cours…", font, new Point(0, 4), Muted);
                return;
            }
            var bar = new Rectangle(0, 26, Width - 1, 12);
            var sellWidth = (int)(bar.Width * _value.SellerShare);
            using (var down = new SolidBrush(Down)) g.FillRectangle(down, bar.Left, bar.Top, sellWidth, bar.Height);
            using (var up = new SolidBrush(Up)) g.FillRectangle(up, bar.Left + sellWidth, bar.Top, bar.Width - sellWidth, bar.Height);
            var culture = CultureInfo.CurrentCulture;
            TextRenderer.DrawText(g, $"Vendeurs {_value.SellerShare.ToString("P0", culture)}", font, new Point(0, 2), Down);
            var buyText = $"Acheteurs {_value.BuyerShare.ToString("P0", culture)}";
            var size = TextRenderer.MeasureText(buyText, font);
            TextRenderer.DrawText(g, buyText, font, new Point(Width - size.Width, 2), Up);
        }
    }
}
