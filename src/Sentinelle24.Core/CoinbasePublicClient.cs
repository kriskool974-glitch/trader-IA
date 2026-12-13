using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Sentinelle24.Core;

/// <summary>
/// Client public Coinbase Advanced Trade (aucune clé, aucune route d'ordre).
/// Source principale des cours en euros de GoldenEye24 depuis l'étape 2.
/// </summary>
public sealed class CoinbasePublicClient : IDisposable
{
    public const string SourceName = "Coinbase";
    public const int MaximumBookProducts = 25;
    private const int MaximumAttempts = 3;
    private static readonly HashSet<string> ExcludedBases = new(StringComparer.OrdinalIgnoreCase)
    {
        "EUR", "USD", "USDC", "USDT", "DAI", "EURC", "PYUSD", "GUSD", "GBP"
    };
    private static readonly Dictionary<string, int> MajorCurrencyOrder =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["BTC"] = 0, ["ETH"] = 1, ["SOL"] = 2, ["XRP"] = 3, ["ADA"] = 4,
            ["DOGE"] = 5, ["LINK"] = 6, ["AVAX"] = 7, ["LTC"] = 8, ["BCH"] = 9
        };

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private DateTimeOffset _nextRequestAt = DateTimeOffset.MinValue;
    private bool _disposed;

    public CoinbasePublicClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, true);
        _http.BaseAddress = new Uri("https://api.coinbase.com/api/v3/brokerage/market/");
        _http.Timeout = TimeSpan.FromSeconds(12);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GoldenEye24", "1.0"));
        _http.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
    }

    public async Task<IReadOnlyDictionary<string, MarketQuote>> GetPublicProductsAsync(
        CancellationToken token)
    {
        ThrowIfDisposed();
        using var document = await GetJsonDocumentAsync("products?limit=1000&product_type=SPOT", token)
            .ConfigureAwait(false);
        return ParseProducts(document.RootElement, DateTimeOffset.UtcNow);
    }

    /// <summary>Marchés spot en euros ouverts au trading, classés comme Bitvavo (majeures puis volume).</summary>
    public async Task<IReadOnlyList<MarketProduct>> GetEurProductsAsync(CancellationToken token)
    {
        ThrowIfDisposed();
        using var document = await GetJsonDocumentAsync("products?limit=1000&product_type=SPOT", token)
            .ConfigureAwait(false);
        return ParseEurProducts(document.RootElement);
    }

    /// <summary>
    /// Meilleur prix acheteur / vendeur pour une liste courte de marchés (carnet public, 1 niveau).
    /// Les marchés en erreur sont simplement absents : aucune cotation n'est inventée.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, MarketQuote>> GetBookQuotesAsync(
        IEnumerable<string> products,
        CancellationToken token)
    {
        ThrowIfDisposed();
        var quotes = new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase);
        foreach (var product in products
                     .Where(product => !string.IsNullOrWhiteSpace(product))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .Take(MaximumBookProducts))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var document = await GetJsonDocumentAsync(
                    $"product_book?product_id={Uri.EscapeDataString(product)}&limit=1", token)
                    .ConfigureAwait(false);
                var quote = ParseProductBook(document.RootElement, DateTimeOffset.UtcNow);
                if (quote is not null) quotes[quote.Product] = quote;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (HttpRequestException) { }
            catch (TimeoutException) { }
            catch (JsonException) { }
        }
        return quotes;
    }

    /// <summary>Liste des marchés en euros avec prix, variation 24 h et volume (un seul appel).</summary>
    public async Task<IReadOnlyList<MarketTicker>> GetEurTickersAsync(CancellationToken token)
    {
        ThrowIfDisposed();
        using var document = await GetJsonDocumentAsync("products?limit=1000&product_type=SPOT", token)
            .ConfigureAwait(false);
        return ParseEurTickers(document.RootElement);
    }

    /// <summary>Carnet d'ordres public sur plusieurs niveaux (profondeur), pour le sentiment acheteurs/vendeurs.</summary>
    public async Task<OrderBookDepth?> GetBookDepthAsync(string product, int levels, CancellationToken token)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(product)) throw new ArgumentException("Produit requis.", nameof(product));
        levels = Math.Clamp(levels, 1, 500);
        using var document = await GetJsonDocumentAsync(
            $"product_book?product_id={Uri.EscapeDataString(product)}&limit={levels}", token)
            .ConfigureAwait(false);
        return ParseBookDepth(document.RootElement, DateTimeOffset.UtcNow);
    }

    internal static IReadOnlyList<MarketTicker> ParseEurTickers(JsonElement root)
    {
        var allowed = ParseEurProducts(root);
        var order = allowed.Select((product, index) => (product.Id, index))
            .ToDictionary(item => item.Id, item => item.index, StringComparer.OrdinalIgnoreCase);
        var tickers = new List<MarketTicker>();
        if (!root.TryGetProperty("products", out var items) || items.ValueKind != JsonValueKind.Array)
            return tickers;
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = GetString(item, "product_id").ToUpperInvariant();
            if (!order.ContainsKey(id)) continue;
            var price = GetDouble(item, "price");
            if (!double.IsFinite(price) || price <= 0) continue;
            var change = GetDouble(item, "price_percentage_change_24h");
            change = double.IsFinite(change) ? change / 100d : 0;
            var volume = GetDouble(item, "approximate_quote_24h_volume");
            if (!double.IsFinite(volume) || volume <= 0) volume = Math.Max(0, price * GetDouble(item, "volume_24h"));
            tickers.Add(new MarketTicker(id, id[..id.IndexOf('-')], price, change, double.IsFinite(volume) ? volume : 0));
        }
        return tickers.OrderBy(ticker => order[ticker.Product]).ToList();
    }

    internal static OrderBookDepth? ParseBookDepth(JsonElement root, DateTimeOffset receivedAt)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("pricebook", out var book) || book.ValueKind != JsonValueKind.Object)
            return null;
        var product = GetString(book, "product_id").ToUpperInvariant();
        var bids = Levels(book, "bids").OrderByDescending(level => level.Price).ToList();
        var asks = Levels(book, "asks").OrderBy(level => level.Price).ToList();
        if (string.IsNullOrWhiteSpace(product) || bids.Count == 0 || asks.Count == 0 ||
            asks[0].Price < bids[0].Price) return null;
        return new OrderBookDepth(product, bids, asks, receivedAt);
    }

    private static IEnumerable<(double Price, double Size)> Levels(JsonElement book, string side)
    {
        if (!book.TryGetProperty(side, out var levels) || levels.ValueKind != JsonValueKind.Array) yield break;
        foreach (var level in levels.EnumerateArray())
        {
            var price = GetDouble(level, "price");
            var size = GetDouble(level, "size");
            if (double.IsFinite(price) && double.IsFinite(size) && price > 0 && size > 0)
                yield return (price, size);
        }
    }

    public async Task<IReadOnlyList<Candle>> GetCandlesAsync(
        string product,
        int granularitySeconds,
        int candleCount,
        CancellationToken token)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(product)) throw new ArgumentException("Produit requis.", nameof(product));
        if (granularitySeconds is not (60 or 300 or 900 or 1800 or 3600 or 7200 or 21600 or 86400))
            throw new ArgumentOutOfRangeException(nameof(granularitySeconds));
        candleCount = Math.Clamp(candleCount, 2, 600);
        var candles = new Dictionary<long, Candle>();
        var end = DateTimeOffset.UtcNow;
        while (candles.Count < candleCount)
        {
            var chunk = Math.Min(350, candleCount - candles.Count);
            var start = end.AddSeconds(-(long)granularitySeconds * chunk);
            var url =
                $"products/{Uri.EscapeDataString(product)}/candles" +
                $"?start={start.ToUnixTimeSeconds()}&end={end.ToUnixTimeSeconds()}" +
                $"&granularity={GranularityName(granularitySeconds)}&limit={chunk}";
            using var document = await GetJsonDocumentAsync(url, token).ConfigureAwait(false);
            var parsed = ParseCandles(document.RootElement);
            foreach (var candle in parsed) candles[candle.UnixTime] = candle;
            end = start;
            // L'API actuelle renvoie { candles: [...] }, mais l'ancien format
            // tableau est volontairement encore accepté par ParseCandles. Se
            // baser sur le résultat parsé maintient donc la pagination dans les
            // deux formats au lieu de s'arrêter après le premier lot historique.
            if (chunk < 350 || parsed.Count == 0) break;
        }
        return candles.Values.OrderBy(candle => candle.UnixTime).TakeLast(candleCount).ToList();
    }

    /// <summary>
    /// Historique long (recherche hors ligne) : toutes les bougies publiques entre deux dates, par lots de 350.
    /// Un lot vide (marché fermé ou pas encore coté) ne stoppe pas la lecture.
    /// </summary>
    public async Task<IReadOnlyList<Candle>> GetCandleHistoryAsync(
        string product,
        int granularitySeconds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken token)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(product)) throw new ArgumentException("Produit requis.", nameof(product));
        if (granularitySeconds is not (60 or 300 or 900 or 1800 or 3600 or 7200 or 21600 or 86400))
            throw new ArgumentOutOfRangeException(nameof(granularitySeconds));
        if (toUtc <= fromUtc) throw new ArgumentOutOfRangeException(nameof(toUtc));
        var candles = new Dictionary<long, Candle>();
        for (var start = fromUtc.ToUnixTimeSeconds(); start < toUtc.ToUnixTimeSeconds(); start += 350L * granularitySeconds)
        {
            var end = Math.Min(start + 350L * granularitySeconds, toUtc.ToUnixTimeSeconds());
            var url =
                $"products/{Uri.EscapeDataString(product)}/candles" +
                $"?start={start}&end={end}&granularity={GranularityName(granularitySeconds)}&limit=350";
            using var document = await GetJsonDocumentAsync(url, token).ConfigureAwait(false);
            foreach (var candle in ParseCandles(document.RootElement))
                if (candle.UnixTime >= start && candle.UnixTime < end) candles[candle.UnixTime] = candle;
        }
        return candles.Values.OrderBy(candle => candle.UnixTime).ToList();
    }

    internal static IReadOnlyDictionary<string, MarketQuote> ParseProducts(
        JsonElement root,
        DateTimeOffset receivedAt)
    {
        var quotes = new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("products", out var products) || products.ValueKind != JsonValueKind.Array)
            return quotes;
        foreach (var item in products.EnumerateArray())
        {
            var product = GetString(item, "product_id").ToUpperInvariant();
            if (!product.EndsWith("-EUR", StringComparison.OrdinalIgnoreCase)) continue;
            var price = GetDouble(item, "price");
            if (string.IsNullOrWhiteSpace(product) || price <= 0) continue;
            quotes[product] = new MarketQuote(
                product,
                price,
                price,
                price,
                receivedAt,
                "Coinbase public");
        }
        return quotes;
    }

    /// <summary>
    /// Marchés cotés en USDC dont la crypto n'a pas de paire en euros chez Coinbase (≈ 30 paires EUR
    /// seulement contre ≈ 400 en USDC). Sert à élargir l'analyse ; les prix sont ensuite convertis en euros.
    /// </summary>
    public async Task<IReadOnlyList<MarketProduct>> GetUsdcOnlyProductsAsync(CancellationToken token)
    {
        ThrowIfDisposed();
        using var document = await GetJsonDocumentAsync("products?limit=1000&product_type=SPOT", token)
            .ConfigureAwait(false);
        return ParseUsdcOnlyProducts(document.RootElement);
    }

    internal static IReadOnlyList<MarketProduct> ParseUsdcOnlyProducts(JsonElement root)
    {
        var eurBases = ParseEurProducts(root).Select(product => product.BaseCurrency)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ParseQuoteProducts(root, "USDC")
            .Where(product => !eurBases.Contains(product.BaseCurrency))
            .ToList();
    }

    internal static IReadOnlyList<MarketProduct> ParseEurProducts(JsonElement root) => ParseQuoteProducts(root, "EUR");

    internal static IReadOnlyList<MarketProduct> ParseQuoteProducts(JsonElement root, string quoteCurrency)
    {
        var products = new List<MarketProduct>();
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("products", out var items) || items.ValueKind != JsonValueKind.Array)
            return products;
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = GetString(item, "product_id").ToUpperInvariant();
            var quote = GetString(item, "quote_currency_id");
            var baseCurrency = GetString(item, "base_currency_id");
            if (string.IsNullOrWhiteSpace(quote) && id.Contains('-')) quote = id[(id.IndexOf('-') + 1)..];
            if (string.IsNullOrWhiteSpace(baseCurrency) && id.Contains('-')) baseCurrency = id[..id.IndexOf('-')];
            var status = GetString(item, "status");
            if (string.IsNullOrWhiteSpace(id) ||
                !quote.Equals(quoteCurrency, StringComparison.OrdinalIgnoreCase) ||
                ExcludedBases.Contains(baseCurrency) ||
                (!string.IsNullOrWhiteSpace(status) && !status.Equals("online", StringComparison.OrdinalIgnoreCase)) ||
                GetBool(item, "trading_disabled") || GetBool(item, "is_disabled") ||
                GetBool(item, "cancel_only") || GetBool(item, "view_only")) continue;
            var price = GetDouble(item, "price");
            var quoteVolume = GetDouble(item, "approximate_quote_24h_volume");
            if (quoteVolume <= 0) quoteVolume = Math.Max(0, price * GetDouble(item, "volume_24h"));
            products.Add(new MarketProduct(id, baseCurrency.ToUpperInvariant(), quoteCurrency.ToUpperInvariant(), "trading", quoteVolume));
        }
        return products
            .OrderBy(product => MajorCurrencyOrder.GetValueOrDefault(product.BaseCurrency, int.MaxValue))
            .ThenByDescending(product => product.ReferenceVolume24h)
            .ThenBy(product => product.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static MarketQuote? ParseProductBook(JsonElement root, DateTimeOffset receivedAt)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("pricebook", out var book) || book.ValueKind != JsonValueKind.Object)
            return null;
        var product = GetString(book, "product_id").ToUpperInvariant();
        var bid = FirstLevelPrice(book, "bids");
        var ask = FirstLevelPrice(book, "asks");
        if (string.IsNullOrWhiteSpace(product) || bid <= 0 || ask <= 0 || ask < bid) return null;
        var last = GetDouble(root, "last");
        if (last <= 0) last = (bid + ask) / 2d;
        return new MarketQuote(product, bid, ask, last, receivedAt, SourceName);
    }

    private static double FirstLevelPrice(JsonElement book, string side)
    {
        if (!book.TryGetProperty(side, out var levels) || levels.ValueKind != JsonValueKind.Array ||
            levels.GetArrayLength() == 0) return 0;
        var price = GetDouble(levels[0], "price");
        return double.IsFinite(price) ? price : 0;
    }

    private static bool GetBool(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.True;

    private async Task<JsonDocument> GetJsonDocumentAsync(string relativeUrl, CancellationToken token)
    {
        Exception? lastError = null;
        for (var attempt = 0; attempt < MaximumAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            await WaitForRequestSlotAsync(token).ConfigureAwait(false);
            try
            {
                using var response = await _http.GetAsync(relativeUrl, token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                    return await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
                }
                var transient = response.StatusCode == HttpStatusCode.TooManyRequests ||
                                (int)response.StatusCode >= 500;
                lastError = new HttpRequestException(
                    $"Coinbase a répondu {(int)response.StatusCode} ({response.ReasonPhrase}).",
                    null,
                    response.StatusCode);
                if (!transient) throw lastError;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                lastError = new TimeoutException("Coinbase n'a pas répondu à temps.");
            }
            catch (HttpRequestException exception) when (
                exception.StatusCode is null || exception.StatusCode == HttpStatusCode.TooManyRequests ||
                (int)exception.StatusCode >= 500)
            {
                lastError = exception;
            }
            if (attempt < MaximumAttempts - 1)
                await Task.Delay(TimeSpan.FromMilliseconds(400 * Math.Pow(2, attempt)), token).ConfigureAwait(false);
        }
        throw lastError as Exception ?? new HttpRequestException("Coinbase est injoignable.");
    }

    private async Task WaitForRequestSlotAsync(CancellationToken token)
    {
        // Les points d'accès publics Coinbase sont limités par adresse IP : on espace
        // les appels pour rester nettement sous la limite, même pendant un scan.
        await _requestGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var wait = _nextRequestAt - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, token).ConfigureAwait(false);
            _nextRequestAt = DateTimeOffset.UtcNow.AddMilliseconds(120);
        }
        finally
        {
            _requestGate.Release();
        }
    }

    internal static IReadOnlyList<Candle> ParseCandles(JsonElement root)
    {
        var candles = new List<Candle>();
        var rows = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("candles", out var current)
            ? current
            : root;
        if (rows.ValueKind != JsonValueKind.Array) return candles;
        foreach (var row in rows.EnumerateArray())
        {
            (long Time, double Low, double High, double Open, double Close, double Volume) currentCandle = default;
            var parsed = row.ValueKind switch
            {
                JsonValueKind.Object => TryParseCurrentCandle(row, out currentCandle),
                JsonValueKind.Array => TryParseLegacyCandle(row, out currentCandle),
                _ => false
            };
            if (!parsed) continue;
            var (time, low, high, open, close, volume) = currentCandle;
            if (
                time <= 0 || low <= 0 || high < low || open < low || open > high ||
                close < low || close > high || volume < 0) continue;
            candles.Add(new Candle(time, low, high, open, close, volume));
        }
        return candles.OrderBy(candle => candle.UnixTime).ToList();
    }

    private static bool TryParseCurrentCandle(
        JsonElement row,
        out (long Time, double Low, double High, double Open, double Close, double Volume) candle)
    {
        candle = default;
        if (!row.TryGetProperty("start", out var timeValue) || !TryLong(timeValue, out var time) ||
            !TryObjectDouble(row, "low", out var low) ||
            !TryObjectDouble(row, "high", out var high) ||
            !TryObjectDouble(row, "open", out var open) ||
            !TryObjectDouble(row, "close", out var close) ||
            !TryObjectDouble(row, "volume", out var volume)) return false;
        candle = (time, low, high, open, close, volume);
        return true;
    }

    private static bool TryParseLegacyCandle(
        JsonElement row,
        out (long Time, double Low, double High, double Open, double Close, double Volume) candle)
    {
        candle = default;
        if (row.GetArrayLength() < 6 ||
            !TryLong(row[0], out var time) ||
            !TryDouble(row[1], out var low) ||
            !TryDouble(row[2], out var high) ||
            !TryDouble(row[3], out var open) ||
            !TryDouble(row[4], out var close) ||
            !TryDouble(row[5], out var volume)) return false;
        candle = (time, low, high, open, close, volume);
        return true;
    }

    private static bool TryObjectDouble(JsonElement item, string name, out double result)
    {
        result = 0;
        return item.TryGetProperty(name, out var value) && TryDouble(value, out result);
    }

    private static string GranularityName(int seconds) => seconds switch
    {
        60 => "ONE_MINUTE",
        300 => "FIVE_MINUTE",
        900 => "FIFTEEN_MINUTE",
        1_800 => "THIRTY_MINUTE",
        3_600 => "ONE_HOUR",
        7_200 => "TWO_HOUR",
        21_600 => "SIX_HOUR",
        86_400 => "ONE_DAY",
        _ => throw new ArgumentOutOfRangeException(nameof(seconds))
    };

    private static string GetString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static double GetDouble(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && double.TryParse(
            value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            ? number
            : 0;
    }

    private static bool TryDouble(JsonElement value, out double result)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out result)) return true;
        result = 0;
        return value.ValueKind == JsonValueKind.String && double.TryParse(
            value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }

    private static bool TryLong(JsonElement value, out long result)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out result)) return true;
        result = 0;
        return value.ValueKind == JsonValueKind.String && long.TryParse(
            value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(CoinbasePublicClient));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
        _requestGate.Dispose();
    }
}
