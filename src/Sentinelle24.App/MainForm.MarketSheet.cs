using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Fiche marché (signal « point clé », sentiment du carnet, horaires, frais) et favoris recommandés.
/// Idées reprises de l'ergonomie XTrend, avec nos propres données et nos propres agents.
/// </summary>
public sealed partial class MainForm
{
    private Label? _quickMarketSheet;

    private static readonly string[] RecommendedFavoriteCandidates =
    {
        "USD-EUR", "OR-EUR", "CAC40-EUR", "SP500-EUR", "NAS100-EUR", "ETH-EUR", "SOL-EUR",
        "PETROLE-EUR", "DAX-EUR", "MES-EUR", "GBP-EUR", "NVDA-EUR"
    };

    private KeyLevel? KeyLevelFor(string product, double price)
    {
        var daily = DailyCloses(product);
        if (daily is { Count: >= 3 }) return KeyLevels.Compute(daily, price);
        return _priceHistory.TryGetValue(product, out var history) && history.Count >= 20
            ? KeyLevels.Compute(history.ToList(), price, 60)
            : null;
    }

    private static string TradingHours(string product)
    {
        if (!TraditionalMarkets.TryGet(product, out var asset)) return "24 h/24, 7 j/7 (crypto)";
        return asset.Class switch
        {
            AssetClass.Forex => "24 h/24 du lundi au vendredi",
            AssetClass.Indice when asset.Code is "CAC40" or "DAX" or "ESTX50" => "jours de bourse, 9 h – 17 h 30",
            AssetClass.Indice => "jours de bourse, 15 h 30 – 22 h (heure de Paris)",
            AssetClass.MiniContrat or AssetClass.MatierePremiere => "presque 24 h/24, du dimanche soir au vendredi soir",
            _ when asset.Symbol.EndsWith(".PA", StringComparison.Ordinal) || asset.Symbol.EndsWith(".AS", StringComparison.Ordinal)
                => "jours de bourse, 9 h – 17 h 30",
            _ => "jours de bourse, 15 h 30 – 22 h (heure de Paris)"
        };
    }

    private string MarketSheetText(string product)
    {
        var price = _quickQuote is { Bid: > 0, Ask: > 0 } live && product.Equals(_quickProduct, StringComparison.OrdinalIgnoreCase)
            ? (live.Bid + live.Ask) / 2
            : _tickers.FirstOrDefault(ticker => ticker.Product.Equals(product, StringComparison.OrdinalIgnoreCase))?.Price
              ?? (_assetSnapshots.TryGetValue(product, out var snapshot) ? snapshot.PriceEuros : 0);
        var lines = new List<string>();
        var level = price > 0 ? KeyLevelFor(product, price) : null;
        if (level is null)
        {
            lines.Add("TENDANCE DU MOMENT");
            lines.Add("Prix repère : en calcul (historique en chargement)");
        }
        else
        {
            lines.Add("TENDANCE DU MOMENT : " + (level.Bias > 0 ? "plutôt à la hausse" : level.Bias < 0 ? "plutôt à la baisse" : "hésitante"));
            lines.Add($"Prix repère : {FormatPrice(level.Pivot)} €");
            lines.Add($"▲ Au-dessus, il peut monter vers {FormatPrice(level.Resistance)} €");
            lines.Add($"▼ En dessous, il peut baisser vers {FormatPrice(level.Support)} €");
        }
        var depth = _depthCache.TryGetValue(product, out var cached) && DateTimeOffset.UtcNow - cached.At < DepthCacheAge * 3
            ? cached.Depth
            : null;
        if (depth is not null)
        {
            var sentiment = BookSentiment.FromDepth(depth);
            lines.Add($"En ce moment : {sentiment.BuyerShare:P0} acheteurs, {sentiment.SellerShare:P0} vendeurs");
        }
        lines.Add($"Ouvert : {TradingHours(product)}");
        if (IsTraditional(product)) lines.Add("État : " + AssetMarketState(product));
        if (_assetCrossChecks.TryGetValue(product, out var check))
            lines.Add("Vérifié avec " + check.Describe(System.Globalization.CultureInfo.CurrentCulture));
        lines.Add($"Frais achat + revente : {_portfolio.Costs.RoundTripRate:P1} (fictif)");
        return string.Join("\n", lines);
    }

    private void UpdateQuickMarketSheet()
    {
        if (_quickMarketSheet is null || _quickMarketSheet.IsDisposed) return;
        _quickMarketSheet.Text = MarketSheetText(_quickProduct);
    }

    private List<string> RecommendedFavorites() =>
        RecommendedFavoriteCandidates
            .Where(product => !_favoriteProducts.Contains(product))
            .Where(product => !IsTraditional(product) || TraditionalMarkets.TryGet(product, out _))
            .Take(3)
            .ToList();

    /// <summary>Bandeau « Favoris recommandés » de l'onglet Favoris : ajout en un clic.</summary>
    private Control BuildRecommendedFavoritesBar()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Background, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
        var recommended = RecommendedFavorites();
        if (recommended.Count == 0) return bar;
        bar.Controls.Add(new Label
        {
            Text = "Favoris recommandés :",
            AutoSize = true,
            ForeColor = Gold,
            Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
            Margin = new Padding(0, 9, 10, 0)
        });
        foreach (var product in recommended)
        {
            var button = CreateButton("+  " + AssetDisplayName(product), false);
            button.Height = 34;
            button.Margin = new Padding(0, 0, 8, 0);
            button.Click += (_, _) => AddFavorites(new[] { product });
            bar.Controls.Add(button);
        }
        var all = CreateButton("★  Ajouter aux favoris", true);
        all.Height = 34;
        all.Click += (_, _) => AddFavorites(recommended);
        bar.Controls.Add(all);
        return bar;
    }

    private void AddFavorites(IEnumerable<string> products)
    {
        foreach (var product in products) _favoriteProducts.Add(product);
        SaveLeverageState();
        ShowPage(MarketsPageIndex);
        _ = RefreshAssetsAsync(true);
    }
}
