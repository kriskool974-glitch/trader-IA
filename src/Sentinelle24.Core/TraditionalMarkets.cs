using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Sentinelle24.Core;

public enum AssetClass
{
    Crypto,
    Action,
    Etf,
    MatierePremiere,
    Forex,
    Indice,
    MiniContrat
}

/// <summary>Un marché hors crypto suivi par l'appli (cours Yahoo Finance, convertis en euros).</summary>
public sealed record TraditionalAsset(string Code, string Symbol, string Name, AssetClass Class)
{
    /// <summary>Identifiant interne, sur le même modèle que les paires Coinbase (« AAPL-EUR »).</summary>
    public string Product => Code + "-EUR";
}

/// <summary>Instantané d'un marché hors crypto, déjà converti en euros.</summary>
public sealed record AssetSnapshot(
    TraditionalAsset Asset,
    double PriceEuros,
    double PreviousCloseEuros,
    string Currency,
    DateTimeOffset LastTradeUtc,
    bool IsOpen,
    IReadOnlyList<double> RecentEuros,
    DateTimeOffset FetchedUtc)
{
    public double Change24h => PreviousCloseEuros > 0 ? PriceEuros / PreviousCloseEuros - 1 : 0;

    /// <summary>
    /// Cotation au format de l'appli. Écart achat / vente supposé de ±0,05 % (cours de référence, pas de carnet).
    /// Marché fermé : l'horodatage reste celui du dernier échange, donc la cotation n'est pas « fraîche »
    /// et aucun ordre ne peut partir.
    /// </summary>
    public MarketQuote ToQuote(double halfSpread = 0.0005) => new(
        Asset.Product,
        PriceEuros * (1 - halfSpread),
        PriceEuros * (1 + halfSpread),
        PriceEuros,
        IsOpen ? FetchedUtc : LastTradeUtc,
        TraditionalMarkets.SourceName);

    public MarketTicker ToTicker() => new(Asset.Product, Asset.Code, PriceEuros, Change24h, 0);
}

public static class TraditionalMarkets
{
    public const string SourceName = "Yahoo Finance";
    public const string EurUsdSymbol = "EURUSD=X";

    public static IReadOnlyList<TraditionalAsset> Catalog { get; } = new[]
    {
        new TraditionalAsset("AAPL", "AAPL", "Apple", AssetClass.Action),
        new TraditionalAsset("MSFT", "MSFT", "Microsoft", AssetClass.Action),
        new TraditionalAsset("NVDA", "NVDA", "Nvidia", AssetClass.Action),
        new TraditionalAsset("TSLA", "TSLA", "Tesla", AssetClass.Action),
        new TraditionalAsset("AMZN", "AMZN", "Amazon", AssetClass.Action),
        new TraditionalAsset("GOOGL", "GOOGL", "Alphabet (Google)", AssetClass.Action),
        new TraditionalAsset("META", "META", "Meta", AssetClass.Action),
        new TraditionalAsset("COIN", "COIN", "Coinbase", AssetClass.Action),
        new TraditionalAsset("LVMH", "MC.PA", "LVMH", AssetClass.Action),
        new TraditionalAsset("AIRBUS", "AIR.PA", "Airbus", AssetClass.Action),
        new TraditionalAsset("TOTAL", "TTE.PA", "TotalEnergies", AssetClass.Action),
        new TraditionalAsset("SANOFI", "SAN.PA", "Sanofi", AssetClass.Action),
        new TraditionalAsset("ASML", "ASML.AS", "ASML", AssetClass.Action),
        new TraditionalAsset("SPY", "SPY", "ETF S&P 500 (SPDR)", AssetClass.Etf),
        new TraditionalAsset("QQQ", "QQQ", "ETF Nasdaq-100 (Invesco)", AssetClass.Etf),
        new TraditionalAsset("CW8", "CW8.PA", "ETF MSCI World (Amundi)", AssetClass.Etf),
        new TraditionalAsset("IWDA", "IWDA.AS", "ETF MSCI World (iShares)", AssetClass.Etf),
        new TraditionalAsset("C40", "C40.PA", "ETF CAC 40 (Amundi)", AssetClass.Etf),
        new TraditionalAsset("GLD", "GLD", "ETF or physique (SPDR)", AssetClass.Etf),
        new TraditionalAsset("OR", "GC=F", "Or (once)", AssetClass.MatierePremiere),
        new TraditionalAsset("ARGENT", "SI=F", "Argent (once)", AssetClass.MatierePremiere),
        new TraditionalAsset("PETROLE", "CL=F", "Pétrole WTI (baril)", AssetClass.MatierePremiere),
        new TraditionalAsset("BRENT", "BZ=F", "Pétrole Brent (baril)", AssetClass.MatierePremiere),
        new TraditionalAsset("GAZ", "NG=F", "Gaz naturel", AssetClass.MatierePremiere),
        new TraditionalAsset("CUIVRE", "HG=F", "Cuivre (livre)", AssetClass.MatierePremiere),
        new TraditionalAsset("BLE", "ZW=F", "Blé (boisseau)", AssetClass.MatierePremiere),
        // Forex : prix d'une unité de devise en euros (cotations Yahoo déjà en EUR).
        new TraditionalAsset("USD", "EUR=X", "Dollar US (1 USD en €)", AssetClass.Forex),
        new TraditionalAsset("GBP", "GBPEUR=X", "Livre sterling (1 GBP en €)", AssetClass.Forex),
        new TraditionalAsset("CHF", "CHFEUR=X", "Franc suisse (1 CHF en €)", AssetClass.Forex),
        new TraditionalAsset("JPY", "JPYEUR=X", "Yen japonais (1 JPY en €)", AssetClass.Forex),
        new TraditionalAsset("AUD", "AUDEUR=X", "Dollar australien (1 AUD en €)", AssetClass.Forex),
        new TraditionalAsset("CAD", "CADEUR=X", "Dollar canadien (1 CAD en €)", AssetClass.Forex),
        // Indices : points, convertis en euros pour les indices américains.
        new TraditionalAsset("CAC40", "^FCHI", "CAC 40 (Paris)", AssetClass.Indice),
        new TraditionalAsset("DAX", "^GDAXI", "DAX 40 (Francfort)", AssetClass.Indice),
        new TraditionalAsset("ESTX50", "^STOXX50E", "Euro Stoxx 50", AssetClass.Indice),
        new TraditionalAsset("SP500", "^GSPC", "S&P 500 (États-Unis)", AssetClass.Indice),
        new TraditionalAsset("NAS100", "^NDX", "Nasdaq 100 (États-Unis)", AssetClass.Indice),
        new TraditionalAsset("DOW", "^DJI", "Dow Jones 30 (États-Unis)", AssetClass.Indice),
        // Mini-contrats (micro futures CME), convertis en euros.
        new TraditionalAsset("MES", "MES=F", "Micro S&P 500", AssetClass.MiniContrat),
        new TraditionalAsset("MNQ", "MNQ=F", "Micro Nasdaq 100", AssetClass.MiniContrat),
        new TraditionalAsset("MYM", "MYM=F", "Micro Dow Jones", AssetClass.MiniContrat),
        new TraditionalAsset("M2K", "M2K=F", "Micro Russell 2000", AssetClass.MiniContrat),
        new TraditionalAsset("MGC", "MGC=F", "Micro or", AssetClass.MiniContrat),
        new TraditionalAsset("MCL", "MCL=F", "Micro pétrole WTI", AssetClass.MiniContrat),
        new TraditionalAsset("SIL", "SIL=F", "Micro argent", AssetClass.MiniContrat)
    };

    private static readonly Dictionary<string, TraditionalAsset> ByProductMap =
        Catalog.ToDictionary(asset => asset.Product, StringComparer.OrdinalIgnoreCase);

    public static bool TryGet(string product, out TraditionalAsset asset) =>
        ByProductMap.TryGetValue(product ?? string.Empty, out asset!);

    public static bool IsTraditional(string product) => ByProductMap.ContainsKey(product ?? string.Empty);

    public static string ClassLabel(AssetClass assetClass) => assetClass switch
    {
        AssetClass.Action => "Actions",
        AssetClass.Etf => "ETF",
        AssetClass.MatierePremiere => "Matières premières",
        AssetClass.Forex => "Forex",
        AssetClass.Indice => "Indices",
        AssetClass.MiniContrat => "Mini-contrats",
        _ => "Crypto"
    };

    /// <summary>Convertit un prix dans la devise de cotation en euros (EURUSD = dollars pour 1 euro).</summary>
    public static double ToEuros(double price, string currency, double eurUsd) =>
        currency.ToUpperInvariant() switch
        {
            "EUR" => price,
            "USD" => eurUsd > 0 ? price / eurUsd : double.NaN,
            "USX" => eurUsd > 0 ? price / 100 / eurUsd : double.NaN,
            _ => double.NaN
        };
}

/// <summary>Données brutes d'un graphique Yahoo Finance (devise de cotation).</summary>
public sealed record ChartData(
    string Symbol,
    string Currency,
    double Price,
    double PreviousClose,
    DateTimeOffset LastTradeUtc,
    DateTimeOffset? RegularStartUtc,
    DateTimeOffset? RegularEndUtc,
    IReadOnlyList<double> Closes);

/// <summary>
/// Client public Yahoo Finance (graphique intrajournalier, sans clé). Sert aux actions, ETF et
/// matières premières. Cours de référence : certains marchés européens sont différés de 15 min.
/// </summary>
public sealed class YahooChartClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public YahooChartClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, true);
        _http.BaseAddress = new Uri("https://query1.finance.yahoo.com/v8/finance/chart/");
        _http.Timeout = TimeSpan.FromSeconds(12);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Mozilla", "5.0"));
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(compatible; GoldenEye24)"));
    }

    public async Task<ChartData?> GetChartAsync(string symbol, CancellationToken token)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(YahooChartClient));
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var response = await _http.GetAsync(
                Uri.EscapeDataString(symbol) + "?range=1d&interval=5m&includePrePost=false", token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(text);
            return ParseChart(document.RootElement);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Clôtures journalières sur 6 mois (devise de cotation) pour l'agent tendance de fond.</summary>
    public async Task<IReadOnlyList<double>> GetDailyClosesAsync(string symbol, CancellationToken token)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(YahooChartClient));
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var response = await _http.GetAsync(
                Uri.EscapeDataString(symbol) + "?range=6mo&interval=1d", token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return Array.Empty<double>();
            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(text);
            return ParseChart(document.RootElement)?.Closes ?? (IReadOnlyList<double>)Array.Empty<double>();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Bougies d'une période du graphique (intervalle et profondeur Yahoo), dans la devise de cotation.
    /// Fonctionne aussi pour les cryptos (symbole « BTC-EUR »), utile pour les longues périodes.
    /// </summary>
    public async Task<(string Currency, IReadOnlyList<Candle> Candles)> GetCandlesAsync(
        string symbol, string interval, string range, CancellationToken token)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(YahooChartClient));
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var response = await _http.GetAsync(
                $"{Uri.EscapeDataString(symbol)}?range={Uri.EscapeDataString(range)}&interval={Uri.EscapeDataString(interval)}&includePrePost=false",
                token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return ("", Array.Empty<Candle>());
            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(text);
            return ChartPeriods.ParseYahooCandles(document.RootElement);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Instantané en euros. Retourne null si le cours ou le taux de change manque.</summary>
    public static AssetSnapshot? ToSnapshot(TraditionalAsset asset, ChartData chart, double eurUsd, DateTimeOffset now)
    {
        var price = TraditionalMarkets.ToEuros(chart.Price, chart.Currency, eurUsd);
        var previous = TraditionalMarkets.ToEuros(chart.PreviousClose, chart.Currency, eurUsd);
        if (!double.IsFinite(price) || price <= 0) return null;
        var open = now - chart.LastTradeUtc <= TimeSpan.FromMinutes(30) &&
                   (chart.RegularStartUtc is null || chart.RegularEndUtc is null ||
                    now >= chart.RegularStartUtc && now <= chart.RegularEndUtc.Value.AddMinutes(5));
        var recent = chart.Closes
            .Select(close => TraditionalMarkets.ToEuros(close, chart.Currency, eurUsd))
            .Where(value => double.IsFinite(value) && value > 0)
            .ToList();
        return new AssetSnapshot(asset, price, double.IsFinite(previous) ? previous : 0, chart.Currency,
            chart.LastTradeUtc, open, recent, now);
    }

    internal static ChartData? ParseChart(JsonElement root)
    {
        if (!root.TryGetProperty("chart", out var chart) ||
            !chart.TryGetProperty("result", out var results) ||
            results.ValueKind != JsonValueKind.Array || results.GetArrayLength() == 0) return null;
        var result = results[0];
        if (!result.TryGetProperty("meta", out var meta)) return null;
        var price = Number(meta, "regularMarketPrice");
        if (!(price > 0)) return null;
        var previous = Number(meta, "chartPreviousClose");
        if (!(previous > 0)) previous = Number(meta, "previousClose");
        var lastTrade = meta.TryGetProperty("regularMarketTime", out var time) && time.TryGetInt64(out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : DateTimeOffset.MinValue;
        DateTimeOffset? start = null, end = null;
        if (meta.TryGetProperty("currentTradingPeriod", out var period) &&
            period.TryGetProperty("regular", out var regular))
        {
            if (regular.TryGetProperty("start", out var s) && s.TryGetInt64(out var startSeconds))
                start = DateTimeOffset.FromUnixTimeSeconds(startSeconds);
            if (regular.TryGetProperty("end", out var e) && e.TryGetInt64(out var endSeconds))
                end = DateTimeOffset.FromUnixTimeSeconds(endSeconds);
        }
        var closes = new List<double>();
        if (result.TryGetProperty("indicators", out var indicators) &&
            indicators.TryGetProperty("quote", out var quotes) && quotes.ValueKind == JsonValueKind.Array &&
            quotes.GetArrayLength() > 0 && quotes[0].TryGetProperty("close", out var closeArray) &&
            closeArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in closeArray.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out var close) && close > 0)
                    closes.Add(close);
        }
        var currency = meta.TryGetProperty("currency", out var c) && c.ValueKind == JsonValueKind.String
            ? c.GetString() ?? "USD"
            : "USD";
        var symbol = meta.TryGetProperty("symbol", out var sym) && sym.ValueKind == JsonValueKind.String
            ? sym.GetString() ?? string.Empty
            : string.Empty;
        return new ChartData(symbol, currency, price, previous, lastTrade, start, end, closes);
    }

    private static double Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return value.ValueKind == JsonValueKind.String &&
               double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            ? number
            : 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
        _gate.Dispose();
    }
}
