using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Page « Conseil IA » : le conseil des agents donne son avis sur chaque marché (crypto, actions,
/// ETF, matières premières), avec ses raisons, et l'on achète ou vend en un clic (ticket d'ordre
/// avec stop loss et take profit). Argent fictif uniquement.
/// </summary>
public sealed partial class MainForm
{
    private const int AdvicePageIndex = 18;
    private const int AdviceCryptoCount = 25;
    private AdviceListControl? _adviceList;
    private Label? _adviceStatus;
    private AssetClass? _adviceClass;
    private string _adviceFilter = "Tous les avis";

    private Control BuildAdvicePage()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, BackColor = Background };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 124));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Background, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        foreach (var (label, assetClass) in new (string, AssetClass?)[]
                 {
                     ("TOUT", null), ("CRYPTO", AssetClass.Crypto), ("ACTIONS", AssetClass.Action),
                     ("ETF", AssetClass.Etf), ("MATIÈRES", AssetClass.MatierePremiere), ("FOREX", AssetClass.Forex),
                     ("INDICES", AssetClass.Indice), ("MINI-CONTRATS", AssetClass.MiniContrat)
                 })
        {
            var button = CreateButton(label, assetClass == _adviceClass);
            button.Height = 36;
            button.Margin = new Padding(0, 0, 8, 0);
            button.Click += (_, _) =>
            {
                _adviceClass = assetClass;
                ShowPage(AdvicePageIndex);
            };
            filters.Controls.Add(button);
        }
        filters.Controls.Add(new Label { Width = 18 });
        foreach (var filter in new[] { "Tous les avis", "Achats", "Ventes" })
        {
            var button = CreateButton(filter, filter == _adviceFilter);
            button.Height = 36;
            button.Margin = new Padding(0, 0, 8, 0);
            button.Click += (_, _) =>
            {
                _adviceFilter = filter;
                ShowPage(AdvicePageIndex);
            };
            filters.Controls.Add(button);
        }
        layout.Controls.Add(filters, 0, 0);

        var metrics = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Background, Padding = new Padding(0, 4, 0, 8) };
        for (var column = 0; column < 4; column++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        metrics.Controls.Add(CreateMetric("adv_buy", "AVIS D'ACHAT", "—", Positive), 0, 0);
        metrics.Controls.Add(CreateMetric("adv_sell", "AVIS DE VENTE", "—", Negative), 1, 0);
        metrics.Controls.Add(CreateMetric("adv_wait", "À ATTENDRE", "—", Muted), 2, 0);
        metrics.Controls.Add(CreateMetric("adv_climate", "CLIMAT DES CRYPTOS (24 H)", "—", Gold), 3, 0);
        layout.Controls.Add(metrics, 0, 1);

        _adviceStatus = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Muted,
            Font = new Font("Segoe UI", 9.5f),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Text = "Les agents préparent leurs avis…"
        };
        layout.Controls.Add(_adviceStatus, 0, 2);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Background };
        _adviceList = new AdviceListControl { Dock = DockStyle.Top };
        _adviceList.BuyClicked += async product => await OpenTradeTicketAsync(product);
        _adviceList.SellClicked += async product => await SellProductAsync(product, true);
        _adviceList.RowClicked += product =>
        {
            _quickProduct = product;
            ShowPage(QuickTradePageIndex);
        };
        scroll.Controls.Add(_adviceList);
        layout.Controls.Add(scroll, 0, 3);

        RefreshAdviceList();
        if (DateTimeOffset.UtcNow - _lastTickerRefresh > TimeSpan.FromSeconds(10)) _ = RefreshTickersAsync(true);
        if (_adviceClass != AssetClass.Crypto && DateTimeOffset.UtcNow - _lastAssetCatalogRefresh > TimeSpan.FromSeconds(30))
            _ = RefreshAdviceAssetsAsync();
        return layout;
    }

    private async Task RefreshAdviceAssetsAsync()
    {
        await RefreshAssetsAsync(true);
        if (_currentPageIndex == AdvicePageIndex) RefreshAdviceList();
    }

    /// <summary>Marchés suivis par le conseil : cryptos les plus échangées + positions + marchés traditionnels.</summary>
    private IEnumerable<MarketTicker> AdviceTickers()
    {
        var held = _portfolio.Positions.Select(position => position.Product)
            .Concat(_demoLeverage.Positions.Select(position => position.Product))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var crypto = _tickers
            .Where(ticker => ticker.Price > 0)
            .OrderByDescending(ticker => held.Contains(ticker.Product))
            .ThenByDescending(ticker => _favoriteProducts.Contains(ticker.Product))
            .ThenByDescending(ticker => ticker.Volume24hEuros)
            .Take(AdviceCryptoCount);
        var traditional = MarketClasses.Where(assetClass => assetClass != AssetClass.Crypto)
            .SelectMany(AssetTickers)
            .Where(ticker => ticker.Price > 0);
        return _adviceClass switch
        {
            null => crypto.Concat(traditional),
            AssetClass.Crypto => crypto,
            var assetClass => AssetTickers(assetClass.Value).Where(ticker => ticker.Price > 0)
        };
    }

    private void RefreshAdviceList()
    {
        if (_adviceList is null || _adviceList.IsDisposed) return;
        var now = DateTimeOffset.UtcNow;
        var held = _portfolio.Positions.Select(position => position.Product)
            .Concat(_demoLeverage.Positions.Select(position => position.Product))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stop = _riskSettings.StopLossFraction;
        var target = _riskSettings.TakeProfitFraction;
        var rows = new List<AdviceListControl.Row>();
        foreach (var ticker in AdviceTickers())
        {
            var verdict = EvaluateAgents(ticker.Product);
            var directional = verdict.Opinions
                .Where(opinion => AgentCouncil.DirectionalAgents.Contains(opinion.Agent) && !opinion.Abstains)
                .ToList();
            var reasons = verdict.Opinions
                .Where(opinion => opinion.Stance is AgentStance.Buy or AgentStance.Sell)
                .Where(opinion => verdict.Stance == AgentStance.Neutral || opinion.Stance == verdict.Stance)
                // Le climat global est le même pour tous : les raisons propres au marché passent avant.
                .OrderBy(opinion => opinion.Agent == AgentCouncil.MarketAgent)
                .ThenByDescending(opinion => opinion.Strength)
                .Take(2)
                .Select(opinion => $"{opinion.Agent.Replace("Agent ", "", StringComparison.Ordinal)} : {opinion.Reason}")
                .ToList();
            var caution = verdict.Opinions.FirstOrDefault(opinion =>
                opinion.Stance == AgentStance.Caution &&
                (opinion.Agent == AgentCouncil.FeeAgent || opinion.Agent == AgentCouncil.RiskAgent));
            if (reasons.Count == 0)
                reasons.Add(caution?.Reason ?? "Aucun agent ne voit de signal net pour l'instant.");
            // Sommet de la pyramide : la décision du chef de classe et du stratège passe en premier.
            if (_lastHierarchy.TryGetValue(ticker.Product, out var hierarchy))
                reasons.Insert(0, hierarchy.RiskVeto ? hierarchy.Final.Summary + " " + hierarchy.RiskReason : hierarchy.Final.Summary);
            var plan = verdict.Stance switch
            {
                AgentStance.Buy => $"Plan proposé : achat, stop loss −{stop:P1}, take profit +{target:P1}" +
                                   (caution is null ? "" : $" • prudence : {caution.Reason}"),
                AgentStance.Sell when held.Contains(ticker.Product) => "Plan proposé : alléger ou revendre la position",
                AgentStance.Sell => $"Plan proposé : vente à découvert (compte Démo), stop loss +{stop:P1}, take profit −{target:P1}",
                _ => "Plan proposé : attendre un avis plus net" + (caution is null ? "" : $" • {caution.Reason}")
            };
            var traditional = TraditionalMarkets.TryGet(ticker.Product, out var asset);
            var live = _quotes.TryGetValue(ticker.Product, out var quote) && quote.IsFresh(now, MaximumQuoteAge) ? quote : null;
            var tradable = !traditional || _assetSnapshots.TryGetValue(ticker.Product, out var snapshot) && snapshot.IsOpen;
            rows.Add(new AdviceListControl.Row(
                ticker.Product,
                AssetDisplayName(ticker.Product),
                traditional ? TraditionalMarkets.ClassLabel(asset.Class) : "Crypto",
                ticker.Price,
                ticker.Change24hFraction,
                live?.Bid ?? 0,
                live?.Ask ?? 0,
                verdict.Stance,
                verdict.Score,
                directional.Count(opinion => opinion.Stance == AgentStance.Buy),
                directional.Count(opinion => opinion.Stance == AgentStance.Sell),
                directional.Count(opinion => opinion.Stance is not (AgentStance.Buy or AgentStance.Sell)),
                string.Join("   •   ", reasons),
                plan,
                held.Contains(ticker.Product),
                tradable));
        }

        var buys = rows.Count(row => row.Stance == AgentStance.Buy);
        var sells = rows.Count(row => row.Stance == AgentStance.Sell);
        var shown = (_adviceFilter switch
            {
                "Achats" => rows.Where(row => row.Stance == AgentStance.Buy),
                "Ventes" => rows.Where(row => row.Stance == AgentStance.Sell),
                _ => rows
            })
            .OrderByDescending(row => row.Held)
            .ThenByDescending(row => row.Stance != AgentStance.Neutral)
            .ThenByDescending(row => Math.Abs(row.Score))
            .ToList();
        _adviceList.EmptyText = rows.Count == 0
            ? "Chargement des cours, puis les agents donnent leur avis…"
            : _adviceFilter == "Achats" ? "Aucun avis d'achat pour l'instant : les agents préfèrent attendre."
            : _adviceFilter == "Ventes" ? "Aucun avis de vente pour l'instant."
            : "Aucun marché dans cette catégorie.";
        _adviceList.SetRows(shown);

        SetMetric("adv_buy", buys.ToString(CultureInfo.CurrentCulture), Positive);
        SetMetric("adv_sell", sells.ToString(CultureInfo.CurrentCulture), Negative);
        SetMetric("adv_wait", (rows.Count - buys - sells).ToString(CultureInfo.CurrentCulture), Muted);
        var breadth = MarketBreadth();
        SetMetric("adv_climate", breadth is { } value ? $"{value:P0} montent" : "—",
            breadth is null ? Muted : breadth >= 0.55 ? Positive : breadth <= 0.45 ? Negative : Gold);
        if (_adviceStatus is not null)
            _adviceStatus.Text =
                $"{rows.Count} marché(s) suivis par {AgentCouncil.AllAgents.Count - (_analyst.Enabled ? 0 : 1)} agents IA (tendance, tendance de fond, cassure, carnet, moniteur, " +
                "consensus, oscillateurs, marché global, risque, frais" + (_analyst.Enabled ? ", analyste IA" : "") + ") • « Acheter » / « Vendre » ouvrent le ticket avec stop loss et take profit • " +
                "clic sur une carte : mode rapide • argent fictif, aucun ordre réel";
    }

    private void SetMetric(string key, string value, Color color)
    {
        if (!_metricValues.TryGetValue(key, out var label) || label.IsDisposed) return;
        label.Text = value;
        label.ForeColor = color;
    }
}
