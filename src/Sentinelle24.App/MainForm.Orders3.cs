#if NEWUI
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Trader IA 3 : tout achat ou vente manuel passe par la fenêtre « avant d'acheter » (OrderWindow), qui montre
/// l'effet du stop loss, du take profit et du levier, puis un message clair confirme la position ouverte.
/// Clic sur une position à levier : sa fiche (PositionWindow) au lieu de la page Portefeuilles.
/// </summary>
public sealed partial class MainForm
{
    private const double DefaultStopFraction = 0.03;
    private const double DefaultTargetFraction = 0.06;

    private async Task OpenOrderWindowAsync(string product, TradeSide side, double amount, double leverage,
        double stopFraction = DefaultStopFraction, double targetFraction = DefaultTargetFraction)
    {
        if (!ManualTradingAllowed(product)) return;
        var quote = await FetchTradingQuoteAsync(product, _lifetimeCts.Token);
        if (quote is null || !quote.IsFresh(DateTimeOffset.UtcNow, MaximumQuoteAge))
        {
            MessageBox.Show($"Cours Coinbase de {AssetDisplayName(product)} indisponible pour le moment. Réessaie dans quelques secondes.",
                AppPaths.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var current = quote;
        OrderPreview Preview(OrderChoice choice) => BuildOrderPreview(product, choice, current);

        var initial = new OrderChoice(side, Math.Max(_riskSettings.MinimumOrderAmount, amount), Math.Max(1, leverage),
            stopFraction > 0 ? stopFraction : DefaultStopFraction, targetFraction > 0 ? targetFraction : DefaultTargetFraction);
        OrderChoice choice;
        if (ButtonTestMode)
        {
            // Test automatique des boutons : pas de fenêtre, l'ordre fictif part avec les réglages proposés.
            choice = initial;
        }
        else
        {
            using var window = new OrderWindow(AssetDisplayName(product), initial, Preview, async () =>
            {
                var fresh = await FetchTradingQuoteAsync(product, _lifetimeCts.Token);
                if (fresh is not null && fresh.IsFresh(DateTimeOffset.UtcNow, MaximumQuoteAge)) current = fresh;
            });
            if (window.ShowDialog(this) != DialogResult.OK || window.Choice is null) return;
            choice = window.Choice;
        }
        await ExecuteOrderChoiceAsync(product, choice);
    }

    private OrderPreview BuildOrderPreview(string product, OrderChoice choice, MarketQuote quote)
    {
        var stop = new ProtectionInput(true, ProtectionUnit.Percent, choice.StopFraction);
        var target = new ProtectionInput(true, ProtectionUnit.Percent, choice.TargetFraction);
        if (choice.Side == TradeSide.Long && choice.Leverage <= 1)
        {
            var request = new TradeTicketRequest(product, TicketOrderType.Market, choice.Amount, quote.Ask, quote.Bid, null, stop, target);
            var spot = TradeTicketCalculator.Plan(request, _portfolio.Costs, _portfolio.Cash, _riskSettings.MinimumOrderAmount);
            return new OrderPreview(spot.IsValid, spot.Errors, spot.EstimatedFill, spot.StopPrice, spot.TargetPrice, 0,
                Math.Abs(spot.LossAtStop), spot.GainAtTarget, spot.EntryFee, choice.Amount);
        }
        var plan = LeverageTicketCalculator.Plan(choice.Side, choice.Amount, choice.Leverage, quote.Bid, quote.Ask, stop, target,
            _demoLeverage.Settings, _demoLeverage.Cash, _riskSettings.MinimumOrderAmount);
        return new OrderPreview(plan.IsValid, plan.Errors, plan.EntryPrice, plan.StopPrice, plan.TargetPrice, plan.LiquidationPrice,
            Math.Abs(plan.LossAtStop), plan.GainAtTarget, plan.OpenFee, plan.Exposure);
    }

    private async Task ExecuteOrderChoiceAsync(string product, OrderChoice choice)
    {
        if (!ManualTradingAllowed(product)) return;
        var quote = await FetchTradingQuoteAsync(product, _lifetimeCts.Token);
        if (quote is null || !quote.IsFresh(DateTimeOffset.UtcNow, MaximumQuoteAge))
        {
            MessageBox.Show("Cours Coinbase indisponible : rien n'a été acheté.", AppPaths.ProductName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var stop = new ProtectionInput(true, ProtectionUnit.Percent, choice.StopFraction);
        var target = new ProtectionInput(true, ProtectionUnit.Percent, choice.TargetFraction);
        var preview = BuildOrderPreview(product, choice, quote);
        bool opened;
        if (choice.Side == TradeSide.Long && choice.Leverage <= 1)
        {
            var request = new TradeTicketRequest(product, TicketOrderType.Market, choice.Amount, quote.Ask, quote.Bid, null, stop, target);
            var plan = TradeTicketCalculator.Plan(request, _portfolio.Costs, _portfolio.Cash, _riskSettings.MinimumOrderAmount);
            if (!plan.IsValid)
            {
                MessageBox.Show(string.Join("\n", plan.Errors), AppPaths.ProductName + " — ordre refusé", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            opened = await ExecuteTicketAsync(request, plan, 0);
        }
        else
        {
            var plan = LeverageTicketCalculator.Plan(choice.Side, choice.Amount, choice.Leverage, quote.Bid, quote.Ask, stop, target,
                _demoLeverage.Settings, _demoLeverage.Cash, _riskSettings.MinimumOrderAmount);
            if (!plan.IsValid)
            {
                MessageBox.Show(string.Join("\n", plan.Errors), AppPaths.ProductName + " — ordre refusé", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            opened = ExecuteLeveragedTicket(product, plan, quote, _demoLeverage, "Démo");
        }
        if (!opened) return;
        UpdateQuickPosition();
        if (_currentPageIndex == SimpleHomePageIndex) UpdatePortfolioHome();
        if (ButtonTestMode) return;
        var verb = choice.Side == TradeSide.Long ? "ACHAT" : "VENTE";
        MessageBox.Show(
            $"✅ Position ouverte (argent fictif)\n\n{AssetDisplayName(product)} • {verb}" + (choice.Leverage > 1 ? $" x{choice.Leverage:0}" : "") +
            $" • mise {FormatMoney(choice.Amount)}\nEntrée {FormatPrice(preview.Entry)} €\n" +
            $"Stop loss {FormatPrice(preview.Stop)} € (−{FormatMoney(preview.LossAtStop)})\n" +
            $"Take profit {FormatPrice(preview.Target)} € (+{FormatMoney(preview.GainAtTarget)})\n\n" +
            "Elle est dans « Mes positions » et sur l'accueil.",
            AppPaths.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>Réglages du Mode rapide (mise, levier, stop, objectif) pour pré-remplir la fenêtre.</summary>
    private async Task OpenQuickOrderWindowAsync(TradeSide side)
    {
        var amount = _quickAmount is null ? (double)_recommendedOrderAmount.Value : (double)_quickAmount.Value;
        var plan = QuickPlan(side);
        double Fraction(double level) => plan is { Entry: > 0 } && level > 0 ? Math.Abs(level / plan.Entry - 1) : 0;
        await OpenOrderWindowAsync(_quickProduct, side, amount, QuickLeverage, Fraction(plan?.Stop ?? 0), Fraction(plan?.Target ?? 0));
    }

    // ---------------------------------------------------------------- fiche d'une position à levier

    private void OpenLeveragedPositionWindow(LeveragedPosition position)
    {
        var book = _agentBook.Positions.Any(item => item.Id == position.Id) ? _agentBook : _demoLeverage;
        using var window = new PositionWindow(
            AssetDisplayName(position.Product),
            book == _agentBook ? "Agents IA" : "Mon compte à levier",
            () => book.Positions.FirstOrDefault(item => item.Id == position.Id));
        var result = window.ShowDialog(this);
        if (result == DialogResult.Yes)
        {
            var still = book.Positions.FirstOrDefault(item => item.Id == position.Id);
            if (still is not null) _ = CloseLeveragedAsync(book, still, true);
        }
        else if (result == DialogResult.Retry)
        {
            _quickProduct = position.Product;
            ShowPage(QuickTradePageIndex);
        }
    }
}

/// <summary>Fiche d'une position à levier : niveaux de prix, résultat en direct, fermer ou suivre en Mode rapide.</summary>
internal sealed class PositionWindow : Form
{
    private readonly Func<LeveragedPosition?> _position;
    private readonly Label _header = new();
    private readonly Label _details = new();
    private readonly LevelsChart _chart = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };

    public PositionWindow(string name, string account, Func<LeveragedPosition?> position)
    {
        _position = position;
        Text = $"{AppPaths.ProductName} — position {name} ({account}, argent fictif)";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(3, 14, 25);
        ForeColor = Color.FromArgb(238, 241, 238);
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(900, 520);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = BackColor, Padding = new Padding(16) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 400));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        var left = new Panel { Dock = DockStyle.Fill, BackColor = BackColor, Margin = new Padding(0, 0, 16, 0) };
        _header.Dock = DockStyle.Top;
        _header.Height = 92;
        _header.Font = new Font("Segoe UI Semibold", 15f, FontStyle.Bold);
        _details.Dock = DockStyle.Fill;
        _details.Font = new Font("Segoe UI", 10.5f);
        _details.Text = $"Compte : {account}";
        left.Controls.Add(_details);
        left.Controls.Add(_header);
        root.Controls.Add(left, 0, 0);
        _chart.Dock = DockStyle.Fill;
        root.Controls.Add(_chart, 1, 0);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = BackColor, WrapContents = false };
        buttons.Controls.Add(MakeButton("■  Fermer la position", Color.FromArgb(104, 34, 43), DialogResult.Yes));
        buttons.Controls.Add(MakeButton("⚡  Suivre en Mode rapide", Color.FromArgb(12, 34, 52), DialogResult.Retry));
        var close = MakeButton("Fermer la fenêtre", Color.FromArgb(12, 34, 52), DialogResult.Cancel);
        CancelButton = close;
        buttons.Controls.Add(close);
        root.Controls.Add(buttons, 0, 1);
        root.SetColumnSpan(buttons, 2);
        Controls.Add(root);

        _timer.Tick += (_, _) => Refresh(account);
        Shown += (_, _) => _timer.Start();
        FormClosed += (_, _) => _timer.Dispose();
        Refresh(account);
    }

    private Button MakeButton(string text, Color back, DialogResult result)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(0, 42),
            Padding = new Padding(12, 0, 12, 0),
            FlatStyle = FlatStyle.Flat,
            BackColor = back,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
            Margin = new Padding(0, 6, 10, 0),
            DialogResult = result,
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(24, 55, 76);
        return button;
    }

    private void Refresh(string account)
    {
        var position = _position();
        if (position is null)
        {
            _header.Text = "Position fermée";
            _header.ForeColor = Color.FromArgb(150, 165, 170);
            _details.Text = "Cette position n'est plus ouverte (stop, objectif ou fermeture).";
            _chart.Set(null, TradeSide.Long);
            _timer.Stop();
            return;
        }
        double Result(double price) => price > 0 ? position.Direction * (price - position.EntryPrice) * position.Quantity : 0;
        var result = position.UnrealizedProfitLoss;
        var side = position.Side == TradeSide.Long ? "ACHAT" : "VENTE";
        _header.Text = $"{side} x{position.Leverage:0}\nrésultat {(result >= 0 ? "+" : "")}{result:N2} €";
        _header.ForeColor = result >= 0 ? Color.FromArgb(46, 196, 112) : Color.FromArgb(236, 72, 84);
        _details.Text =
            $"Compte : {account}\n" +
            $"Mise : {position.Margin:N2} €  •  exposé : {position.Notional:N2} €\n" +
            $"Entrée : {OrderWindow.Price(position.EntryPrice)} €\n" +
            $"Cours actuel : {OrderWindow.Price(position.MarkPrice)} €\n" +
            (position.StopPrice > 0 ? $"Stop loss : {OrderWindow.Price(position.StopPrice)} € ({Result(position.StopPrice):+0.00;-0.00} €)\n" : "Pas de stop loss\n") +
            (position.TargetPrice > 0 ? $"Take profit : {OrderWindow.Price(position.TargetPrice)} € ({Result(position.TargetPrice):+0.00;-0.00} €)\n" : "Pas de take profit\n") +
            $"Liquidation : {OrderWindow.Price(position.LiquidationPrice)} €\n" +
            $"Ouverte le {position.OpenedAt.ToLocalTime():dd/MM à HH:mm}\n\nArgent fictif.";
        _chart.EntryLabel = "COURS ACTUEL";
        _chart.EntryMoney = $"{(result >= 0 ? "+" : "")}{result:N2} € maintenant";
        _chart.Set(new OrderPreview(true, Array.Empty<string>(), position.MarkPrice,
            position.StopPrice > 0 ? position.StopPrice : position.LiquidationPrice,
            position.TargetPrice > 0 ? position.TargetPrice : position.MarkPrice,
            position.LiquidationPrice,
            Math.Abs(Result(position.StopPrice > 0 ? position.StopPrice : position.LiquidationPrice)),
            Math.Max(0, Result(position.TargetPrice)), 0, position.Notional), position.Side);
    }
}
#endif
