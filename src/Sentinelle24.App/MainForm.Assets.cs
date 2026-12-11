using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Actions, ETF et matières premières à côté des cryptos : cours Yahoo Finance convertis en euros,
/// achat / vente en argent fictif avec stop loss et take profit, avis des agents IA.
/// </summary>
public sealed partial class MainForm
{
    private static readonly TimeSpan AssetCatalogRefresh = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan AssetFocusRefresh = TimeSpan.FromSeconds(12);

    private readonly YahooChartClient _assetClient = new();
    private readonly Dictionary<string, AssetSnapshot> _assetSnapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _assetRefreshGate = new(1, 1);
    private AssetClass _assetClassFilter = AssetClass.Crypto;
    private DateTimeOffset _lastAssetCatalogRefresh;
    private DateTimeOffset _lastAssetFocusRefresh;
    private double _eurUsd;
    private DateTimeOffset _eurUsdAt;

    private static bool IsTraditional(string product) => TraditionalMarkets.IsTraditional(product);

    /// <summary>Cotations fraîches des marchés hors crypto (fusionnées avec les cotations Coinbase).</summary>
    private IReadOnlyDictionary<string, MarketQuote> AssetQuotes() =>
        _assetSnapshots.Values.ToDictionary(snapshot => snapshot.Asset.Product, snapshot => snapshot.ToQuote(),
            StringComparer.OrdinalIgnoreCase);

    private IReadOnlyDictionary<string, MarketQuote> MergeAssetQuotes(IReadOnlyDictionary<string, MarketQuote> quotes)
    {
        if (_assetSnapshots.Count == 0) return quotes;
        var merged = new Dictionary<string, MarketQuote>(quotes, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in AssetQuotes()) merged[pair.Key] = pair.Value;
        return merged;
    }

    private IEnumerable<string> AssetFocusProducts() =>
        _portfolio.Positions.Select(position => position.Product)
            .Concat(_demoLeverage.Positions.Select(position => position.Product))
            .Concat(_limitOrders.Orders.Select(order => order.Product))
            .Append(_quickProduct)
            .Where(IsTraditional)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tout le catalogue toutes les 60 s (page Marchés), les marchés détenus toutes les 12 s.</summary>
    private async Task RefreshAssetsAsync(bool force)
    {
        var now = DateTimeOffset.UtcNow;
        var catalogDue = force ||
                         (_currentPageIndex == MarketsPageIndex && _assetClassFilter != AssetClass.Crypto ||
                          _currentPageIndex == AdvicePageIndex && _adviceClass != AssetClass.Crypto) &&
                         now - _lastAssetCatalogRefresh >= AssetCatalogRefresh ||
                         _lastAssetCatalogRefresh == default && _currentPageIndex == MarketsPageIndex;
        var focus = AssetFocusProducts().ToList();
        var focusDue = focus.Count > 0 && now - _lastAssetFocusRefresh >= AssetFocusRefresh;
        if (!catalogDue && !focusDue) return;
        if (!await _assetRefreshGate.WaitAsync(0)) return;
        try
        {
            var assets = catalogDue
                ? TraditionalMarkets.Catalog
                : TraditionalMarkets.Catalog.Where(asset => focus.Contains(asset.Product, StringComparer.OrdinalIgnoreCase)).ToList();
            await RefreshAssetListAsync(assets, _lifetimeCts.Token);
            if (catalogDue) _lastAssetCatalogRefresh = DateTimeOffset.UtcNow;
            _lastAssetFocusRefresh = DateTimeOffset.UtcNow;
            if (_currentPageIndex == MarketsPageIndex && _assetClassFilter != AssetClass.Crypto) RefreshMarketList();
            if (_currentPageIndex == AdvicePageIndex) RefreshAdviceList();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Cours actions / ETF / matières premières");
        }
        finally
        {
            try
            {
                _assetRefreshGate.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task RefreshAssetListAsync(IEnumerable<TraditionalAsset> assets, CancellationToken token)
    {
        var list = assets.ToList();
        if (list.Count == 0) return;
        if (list.Any(asset => asset.Symbol.EndsWith("=F", StringComparison.Ordinal) || !asset.Symbol.Contains('.')) &&
            (DateTimeOffset.UtcNow - _eurUsdAt > TimeSpan.FromMinutes(5) || _eurUsd <= 0))
        {
            var fx = await _assetClient.GetChartAsync(TraditionalMarkets.EurUsdSymbol, token);
            if (fx is { Price: > 0.5 and < 2.5 })
            {
                _eurUsd = fx.Price;
                _eurUsdAt = DateTimeOffset.UtcNow;
            }
        }
        foreach (var asset in list)
        {
            var chart = await _assetClient.GetChartAsync(asset.Symbol, token);
            if (chart is null) continue;
            var snapshot = YahooChartClient.ToSnapshot(asset, chart, _eurUsd, DateTimeOffset.UtcNow);
            if (snapshot is null) continue;
            var first = !_assetSnapshots.ContainsKey(asset.Product);
            _assetSnapshots[asset.Product] = snapshot;
            if (first)
                foreach (var close in snapshot.RecentEuros.TakeLast(MaximumPriceHistory)) RecordPrice(asset.Product, close);
            else if (snapshot.IsOpen)
                RecordPrice(asset.Product, snapshot.PriceEuros);
        }
    }

    /// <summary>Cotation à jour d'un marché hors crypto, pour le ticket d'ordre et le mode rapide.</summary>
    private async Task<MarketQuote?> FetchAssetQuoteAsync(string product, CancellationToken token)
    {
        if (!TraditionalMarkets.TryGet(product, out var asset)) return null;
        // Mode rapide : une requête toutes les 5 s au plus par marché (cours de référence, pas de carnet).
        if (_assetSnapshots.TryGetValue(product, out var cached) &&
            DateTimeOffset.UtcNow - cached.FetchedUtc < TimeSpan.FromSeconds(5))
            return cached.ToQuote();
        try
        {
            await RefreshAssetListAsync(new[] { asset }, token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, $"Cours {asset.Name}");
        }
        return _assetSnapshots.TryGetValue(product, out var snapshot) ? snapshot.ToQuote() : null;
    }

    private IEnumerable<MarketTicker> AssetTickers(AssetClass assetClass) =>
        TraditionalMarkets.Catalog
            .Where(asset => asset.Class == assetClass)
            .Select(asset => _assetSnapshots.TryGetValue(asset.Product, out var snapshot)
                ? snapshot.ToTicker()
                : new MarketTicker(asset.Product, asset.Code, 0, 0, 0));

    private static string AssetDisplayName(string product) =>
        TraditionalMarkets.TryGet(product, out var asset) ? asset.Name : product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase);

    private string AssetMarketState(string product) =>
        _assetSnapshots.TryGetValue(product, out var snapshot)
            ? snapshot.IsOpen ? "marché ouvert" : $"marché fermé (dernier cours {snapshot.LastTradeUtc.ToLocalTime():dd/MM HH:mm})"
            : "cours en chargement";

    private void DisposeAssets()
    {
        _assetClient.Dispose();
    }
}
