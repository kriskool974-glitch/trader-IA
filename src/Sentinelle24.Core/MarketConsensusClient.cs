using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Sentinelle24.Core;

public sealed record SourceMarketSignal(
    string Source,
    string BaseCurrency,
    string QuoteCurrency,
    double LastPrice,
    double Change24h,
    double QuoteVolume24h,
    DateTimeOffset ObservedAtUtc);

public sealed record MarketSourceHealth(
    string Source,
    bool Available,
    int UsableMarkets,
    DateTimeOffset CheckedAtUtc,
    string? Error = null);

public sealed record MarketConsensus(
    string Product,
    int SourceCount,
    double MedianChange24h,
    double DirectionAgreement,
    double Dispersion,
    double Quality,
    DateTimeOffset ObservedAtUtc,
    IReadOnlyList<string> Sources,
    int VenueSourceCount = 0,
    int ReferenceSourceCount = 0)
{
    public int EffectiveVenueSourceCount => VenueSourceCount > 0 ? VenueSourceCount : SourceCount;
    public string ConfidenceTier => IsForecastReady
        ? SourceCount >= MultiSourceMarketClient.HighConfidenceSourceCount ? "A" : "B"
        : SourceCount >= MultiSourceMarketClient.WatchOnlySourceCount ? "SURVEILLANCE" : "BLOQUÉ";

    public double MinimumRequiredQuality =>
        SourceCount >= MultiSourceMarketClient.HighConfidenceSourceCount ? 0.70 : 0.64;

    public bool IsForecastReady =>
        SourceCount >= MultiSourceMarketClient.MinimumSourcesForForecast &&
        EffectiveVenueSourceCount >= MultiSourceMarketClient.MinimumVenueSourcesForForecast &&
        DirectionAgreement >= 0.70 &&
        Dispersion <= 0.035 &&
        Quality >= MinimumRequiredQuality;
}

public sealed record MarketConsensusSnapshot(
    IReadOnlyDictionary<string, MarketConsensus> Markets,
    IReadOnlyList<MarketSourceHealth> Sources,
    DateTimeOffset CheckedAtUtc)
{
    public int AvailableSourceCount => Sources.Count(source => source.Available);

    public static MarketConsensusSnapshot Empty { get; } = new(
        new Dictionary<string, MarketConsensus>(StringComparer.OrdinalIgnoreCase),
        Array.Empty<MarketSourceHealth>(),
        DateTimeOffset.MinValue);
}

public sealed class MultiSourceMarketClient : IDisposable
{
    public const int WatchOnlySourceCount = 3;
    public const int MinimumSourcesForForecast = 5;
    public const int MinimumVenueSourcesForForecast = 3;
    public const int HighConfidenceSourceCount = 10;
    public const int ConfiguredSourceCount = 13;

    private static readonly HashSet<string> ReferenceSources = new(
        new[] { "CoinPaprika", "CoinGecko" },
        StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan MaximumSignalAge = TimeSpan.FromMinutes(10);
    private static readonly string[] PreferredQuotes = { "EUR", "USD", "USDT", "USDC" };
    private readonly HttpClient _http;
    private bool _disposed;

    public MultiSourceMarketClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression =
                DecompressionMethods.GZip |
                DecompressionMethods.Deflate |
                DecompressionMethods.Brotli
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(16),
            MaxResponseContentBufferSize = 32 * 1024 * 1024
        };
        _http.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("GoldenEye24", "1.0"));
        _http.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public async Task<MarketConsensusSnapshot> GetSnapshotAsync(
        IEnumerable<string> baseCurrencies,
        CancellationToken token)
    {
        ThrowIfDisposed();
        var requested = baseCurrencies
            .Select(NormalizeAsset)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (requested.Count == 0) return MarketConsensusSnapshot.Empty;

        var fetches = Providers()
            .Select(provider => FetchProviderAsync(provider, requested, token))
            .ToArray();
        var results = await Task.WhenAll(fetches).ConfigureAwait(false);
        var checkedAt = DateTimeOffset.UtcNow;
        var health = results
            .Select(result => new MarketSourceHealth(
                result.Name,
                result.Error is null && result.Signals.Count > 0,
                result.Signals.Count,
                checkedAt,
                result.Error))
            .OrderBy(result => result.Source, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var markets = new Dictionary<string, MarketConsensus>(StringComparer.OrdinalIgnoreCase);
        foreach (var baseCurrency in requested)
        {
            var signals = results
                .SelectMany(result => result.Signals)
                .Where(signal =>
                    signal.BaseCurrency.Equals(baseCurrency, StringComparison.OrdinalIgnoreCase) &&
                    IsUsable(signal, checkedAt))
                .GroupBy(signal => signal.Source, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderBy(signal => QuoteRank(signal.QuoteCurrency)).First())
                .ToList();
            if (signals.Count == 0) continue;

            var changes = signals.Select(signal => signal.Change24h).OrderBy(value => value).ToList();
            var median = Median(changes);
            var medianSign = Direction(median);
            var agreement = signals.Count == 0
                ? 0
                : signals.Count(signal => Direction(signal.Change24h) == medianSign) /
                  (double)signals.Count;
            var dispersion = Median(changes.Select(value => Math.Abs(value - median)).OrderBy(value => value).ToList());
            var coverage = Math.Min(1, signals.Count / (double)HighConfidenceSourceCount);
            var dispersionQuality = Math.Clamp(1 - dispersion / 0.08, 0, 1);
            var quality = Math.Clamp(
                0.55 * coverage + 0.30 * agreement + 0.15 * dispersionQuality,
                0,
                1);
            var product = baseCurrency + "-EUR";
            var venueCount = signals.Count(signal => !ReferenceSources.Contains(signal.Source));
            markets[product] = new MarketConsensus(
                product,
                signals.Count,
                median,
                agreement,
                dispersion,
                quality,
                signals.Max(signal => signal.ObservedAtUtc),
                signals.Select(signal => signal.Source)
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                venueCount,
                signals.Count - venueCount);
        }

        return new MarketConsensusSnapshot(markets, health, checkedAt);
    }

    private async Task<ProviderResult> FetchProviderAsync(
        ProviderDefinition provider,
        IReadOnlySet<string> requested,
        CancellationToken token)
    {
        try
        {
            if (provider.Name.Equals("Revolut X", StringComparison.OrdinalIgnoreCase))
                await RevolutPublicThrottle.WaitTurnAsync(token).ConfigureAwait(false);
            using var response = await _http.GetAsync(
                provider.Url,
                HttpCompletionOption.ResponseHeadersRead,
                token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            var receivedAt = DateTimeOffset.UtcNow;
            var parsed = provider.Parser(document.RootElement, receivedAt)
                .Where(signal => requested.Contains(signal.BaseCurrency))
                .GroupBy(signal => signal.BaseCurrency, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderBy(signal => QuoteRank(signal.QuoteCurrency)).First())
                .ToList();
            return new ProviderResult(provider.Name, parsed, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new ProviderResult(
                provider.Name,
                Array.Empty<SourceMarketSignal>(),
                FriendlyError(exception));
        }
    }

    private static IReadOnlyList<ProviderDefinition> Providers() => new[]
    {
        new ProviderDefinition("Coinbase", "https://api.coinbase.com/api/v3/brokerage/market/products?limit=1000&product_type=SPOT", ParseCoinbase),
        new ProviderDefinition("Bitvavo", "https://api.bitvavo.com/v2/ticker/24h", ParseBitvavo),
        new ProviderDefinition("Revolut X", "https://revx.revolut.com/api/1.0/public/tickers?region=EEA", ParseRevolut),
        new ProviderDefinition("Binance", "https://api.binance.com/api/v3/ticker/24hr", ParseBinance),
        new ProviderDefinition("Kraken", "https://api.kraken.com/0/public/Ticker?assetVersion=1", ParseKraken),
        new ProviderDefinition("OKX", "https://www.okx.com/api/v5/market/tickers?instType=SPOT", ParseOkx),
        new ProviderDefinition("Bybit", "https://api.bybit.com/v5/market/tickers?category=spot", ParseBybit),
        new ProviderDefinition("KuCoin", "https://api.kucoin.com/api/v1/market/allTickers", ParseKuCoin),
        new ProviderDefinition("Bitget", "https://api.bitget.com/api/v2/spot/market/tickers", ParseBitget),
        new ProviderDefinition("Gate.io", "https://api.gateio.ws/api/v4/spot/tickers", ParseGate),
        new ProviderDefinition("Bitstamp", "https://www.bitstamp.net/api/v2/ticker/", ParseBitstamp),
        new ProviderDefinition("CoinPaprika", "https://api.coinpaprika.com/v1/tickers?quotes=USD&limit=1000", ParseCoinPaprika),
        new ProviderDefinition("CoinGecko", "https://api.coingecko.com/api/v3/coins/markets?vs_currency=usd&per_page=250&page=1&price_change_percentage=24h", ParseCoinGecko)
    };

    // Coinbase est à la fois la plateforme d'exécution et une source d'information :
    // sa variation 24 h et son volume participent au consensus comme les autres marchés.
    internal static IReadOnlyList<SourceMarketSignal> ParseCoinbase(JsonElement root, DateTimeOffset receivedAt)
    {
        if (!root.TryGetProperty("products", out var products)) return Array.Empty<SourceMarketSignal>();
        return ParseArray(products, "Coinbase", receivedAt, item =>
        {
            var last = GetDouble(item, "price");
            var volume = FirstPositive(
                GetDouble(item, "approximate_quote_24h_volume"),
                GetDouble(item, "volume_24h") * last);
            return FromObjectPair(
                "Coinbase", GetString(item, "product_id"), last,
                GetDouble(item, "price_percentage_change_24h") / 100d, volume, receivedAt);
        });
    }

    internal static IReadOnlyList<SourceMarketSignal> ParseBitvavo(JsonElement root, DateTimeOffset receivedAt) =>
        ParseArray(root, "Bitvavo", receivedAt, item =>
        {
            var last = GetDouble(item, "last");
            var volume = FirstPositive(
                GetDouble(item, "volumeQuote"),
                GetDouble(item, "volume") * last);
            return FromObjectPair(
                "Bitvavo", GetString(item, "market"), last,
                ChangeFromOpen(item, "open", "last"), volume, receivedAt);
        });

    internal static IReadOnlyList<SourceMarketSignal> ParseRevolut(JsonElement root, DateTimeOffset receivedAt)
    {
        if (!root.TryGetProperty("data", out var data)) return Array.Empty<SourceMarketSignal>();
        var observed = TryTimestamp(root, "metadata", "timestamp") ?? receivedAt;
        return ParseArray(data, "Revolut X", observed, item =>
        {
            var last = FirstPositive(GetDouble(item, "last_price"), GetDouble(item, "last"));
            var absoluteChange = FirstFinite(
                GetDouble(item, "price_change_24h"),
                GetDouble(item, "change_24h"),
                GetDouble(item, "change24h"));
            var previous = last - absoluteChange;
            var change = previous > 0 ? absoluteChange / previous : double.NaN;
            if (!double.IsFinite(change)) change = ChangeFromOpen(item, "open", "last_price");
            var baseVolume = FirstPositive(GetDouble(item, "volume_24h"), GetDouble(item, "volume"));
            return FromObjectPair(
                "Revolut X", GetString(item, "symbol").Replace('/', '-'),
                last, change,
                FirstPositive(GetDouble(item, "quote_volume_24h"), baseVolume * last), observed);
        });
    }

    internal static IReadOnlyList<SourceMarketSignal> ParseBinance(JsonElement root, DateTimeOffset receivedAt) =>
        ParseArray(root, "Binance", receivedAt, item => FromCompactPair(
            "Binance", GetString(item, "symbol"), GetDouble(item, "lastPrice"),
            GetDouble(item, "priceChangePercent") / 100d, GetDouble(item, "quoteVolume"),
            TryUnixMilliseconds(item, "closeTime") ?? receivedAt));

    internal static IReadOnlyList<SourceMarketSignal> ParseKraken(JsonElement root, DateTimeOffset receivedAt)
    {
        if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            return Array.Empty<SourceMarketSignal>();
        var signals = new List<SourceMarketSignal>();
        foreach (var pair in result.EnumerateObject())
        {
            var last = GetArrayDouble(pair.Value, "c", 0);
            var open = GetDouble(pair.Value, "o");
            var volume = GetArrayDouble(pair.Value, "v", 1) * last;
            var signal = FromObjectPair(
                "Kraken", pair.Name.Replace('/', '-'), last,
                open > 0 ? last / open - 1 : double.NaN, volume, receivedAt);
            if (signal is not null) signals.Add(signal);
        }
        return signals;
    }

    internal static IReadOnlyList<SourceMarketSignal> ParseOkx(JsonElement root, DateTimeOffset receivedAt)
    {
        if (!root.TryGetProperty("data", out var data)) return Array.Empty<SourceMarketSignal>();
        return ParseArray(data, "OKX", receivedAt, item => FromObjectPair(
            "OKX", GetString(item, "instId"), GetDouble(item, "last"),
            ChangeFromOpen(item, "open24h", "last"), GetDouble(item, "volCcy24h"),
            TryUnixMilliseconds(item, "ts") ?? receivedAt));
    }

    internal static IReadOnlyList<SourceMarketSignal> ParseBybit(JsonElement root, DateTimeOffset receivedAt)
    {
        if (!root.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("list", out var data)) return Array.Empty<SourceMarketSignal>();
        var observed = TryUnixMilliseconds(root, "time") ?? receivedAt;
        return ParseArray(data, "Bybit", observed, item => FromCompactPair(
            "Bybit", GetString(item, "symbol"), GetDouble(item, "lastPrice"),
            GetDouble(item, "price24hPcnt"), GetDouble(item, "turnover24h"), observed));
    }

    internal static IReadOnlyList<SourceMarketSignal> ParseKuCoin(JsonElement root, DateTimeOffset receivedAt)
    {
        if (!root.TryGetProperty("data", out var envelope) ||
            !envelope.TryGetProperty("ticker", out var data)) return Array.Empty<SourceMarketSignal>();
        var observed = TryUnixMilliseconds(envelope, "time") ?? receivedAt;
        return ParseArray(data, "KuCoin", observed, item => FromObjectPair(
            "KuCoin", GetString(item, "symbol"), GetDouble(item, "last"),
            GetDouble(item, "changeRate"), GetDouble(item, "volValue"), observed));
    }

    internal static IReadOnlyList<SourceMarketSignal> ParseBitget(JsonElement root, DateTimeOffset receivedAt)
    {
        if (!root.TryGetProperty("data", out var data)) return Array.Empty<SourceMarketSignal>();
        return ParseArray(data, "Bitget", receivedAt, item => FromCompactPair(
            "Bitget", GetString(item, "symbol"), GetDouble(item, "lastPr"),
            FirstFinite(GetDouble(item, "change24h"), GetDouble(item, "changeUtc24h")),
            FirstPositive(GetDouble(item, "quoteVolume"), GetDouble(item, "usdtVolume")),
            TryUnixMilliseconds(item, "ts") ?? receivedAt));
    }

    internal static IReadOnlyList<SourceMarketSignal> ParseGate(JsonElement root, DateTimeOffset receivedAt) =>
        ParseArray(root, "Gate.io", receivedAt, item => FromObjectPair(
            "Gate.io", GetString(item, "currency_pair").Replace('_', '-'),
            GetDouble(item, "last"), GetDouble(item, "change_percentage") / 100d,
            GetDouble(item, "quote_volume"), receivedAt));

    internal static IReadOnlyList<SourceMarketSignal> ParseBitstamp(JsonElement root, DateTimeOffset receivedAt) =>
        ParseArray(root, "Bitstamp", receivedAt, item =>
        {
            var pair = FirstText(
                GetString(item, "pair"),
                GetString(item, "market"),
                GetString(item, "url_symbol"));
            var last = GetDouble(item, "last");
            var change = GetDouble(item, "percent_change_24") / 100d;
            if (change == 0) change = ChangeFromOpen(item, "open", "last");
            return FromFlexiblePair(
                "Bitstamp", pair, last, change, GetDouble(item, "volume") * last,
                TryUnixSeconds(item, "timestamp") ?? receivedAt);
        });

    internal static IReadOnlyList<SourceMarketSignal> ParseCoinPaprika(JsonElement root, DateTimeOffset receivedAt) =>
        ParseArray(root, "CoinPaprika", receivedAt, item =>
        {
            if (!item.TryGetProperty("quotes", out var quotes) ||
                !quotes.TryGetProperty("USD", out var usd)) return null;
            return CreateSignal(
                "CoinPaprika", GetString(item, "symbol"), "USD",
                GetDouble(usd, "price"), GetDouble(usd, "percent_change_24h") / 100d,
                GetDouble(usd, "volume_24h"), TryDateTime(item, "last_updated") ?? receivedAt);
        });

    internal static IReadOnlyList<SourceMarketSignal> ParseCoinGecko(JsonElement root, DateTimeOffset receivedAt) =>
        ParseArray(root, "CoinGecko", receivedAt, item => CreateSignal(
            "CoinGecko", GetString(item, "symbol").ToUpperInvariant(), "USD",
            GetDouble(item, "current_price"), GetDouble(item, "price_change_percentage_24h") / 100d,
            GetDouble(item, "total_volume"), TryDateTime(item, "last_updated") ?? receivedAt));

    private static IReadOnlyList<SourceMarketSignal> ParseArray(
        JsonElement root,
        string source,
        DateTimeOffset observedAt,
        Func<JsonElement, SourceMarketSignal?> parser)
    {
        if (root.ValueKind != JsonValueKind.Array) return Array.Empty<SourceMarketSignal>();
        var signals = new List<SourceMarketSignal>();
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var signal = parser(item);
            if (signal is not null) signals.Add(signal);
        }
        return signals;
    }

    private static SourceMarketSignal? FromObjectPair(
        string source,
        string pair,
        double last,
        double change,
        double volume,
        DateTimeOffset observedAt) =>
        FromDelimitedPair(source, pair, last, change, volume, observedAt, '-', '/');

    private static SourceMarketSignal? FromFlexiblePair(
        string source,
        string pair,
        double last,
        double change,
        double volume,
        DateTimeOffset observedAt)
    {
        var delimited = FromDelimitedPair(source, pair, last, change, volume, observedAt, '-', '/', '_');
        return delimited ?? FromCompactPair(source, pair, last, change, volume, observedAt);
    }

    private static SourceMarketSignal? FromDelimitedPair(
        string source,
        string pair,
        double last,
        double change,
        double volume,
        DateTimeOffset observedAt,
        params char[] separators)
    {
        if (string.IsNullOrWhiteSpace(pair)) return null;
        var parts = pair.ToUpperInvariant().Split(separators, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !PreferredQuotes.Contains(parts[1], StringComparer.OrdinalIgnoreCase))
            return null;
        return CreateSignal(source, parts[0], parts[1], last, change, volume, observedAt);
    }

    private static SourceMarketSignal? FromCompactPair(
        string source,
        string pair,
        double last,
        double change,
        double volume,
        DateTimeOffset observedAt)
    {
        if (string.IsNullOrWhiteSpace(pair)) return null;
        var compact = pair.Replace("-", "").Replace("/", "").Replace("_", "").ToUpperInvariant();
        var quote = PreferredQuotes.FirstOrDefault(value => compact.EndsWith(value, StringComparison.OrdinalIgnoreCase));
        if (quote is null || compact.Length <= quote.Length) return null;
        return CreateSignal(source, compact[..^quote.Length], quote, last, change, volume, observedAt);
    }

    private static SourceMarketSignal? CreateSignal(
        string source,
        string baseCurrency,
        string quoteCurrency,
        double last,
        double change,
        double volume,
        DateTimeOffset observedAt)
    {
        baseCurrency = NormalizeAsset(baseCurrency);
        quoteCurrency = NormalizeAsset(quoteCurrency);
        if (string.IsNullOrWhiteSpace(baseCurrency) ||
            !PreferredQuotes.Contains(quoteCurrency, StringComparer.OrdinalIgnoreCase) ||
            !double.IsFinite(last) || last <= 0 ||
            !double.IsFinite(change) || change is <= -0.95 or > 5 ||
            !double.IsFinite(volume) || volume < 0) return null;
        return new SourceMarketSignal(
            source, baseCurrency, quoteCurrency, last, change, volume, observedAt);
    }

    private static bool IsUsable(SourceMarketSignal signal, DateTimeOffset nowUtc) =>
        signal.LastPrice > 0 && double.IsFinite(signal.LastPrice) &&
        double.IsFinite(signal.Change24h) && signal.Change24h is > -0.95 and <= 5 &&
        signal.ObservedAtUtc != DateTimeOffset.MinValue &&
        signal.ObservedAtUtc <= nowUtc.AddMinutes(2) &&
        nowUtc - signal.ObservedAtUtc <= MaximumSignalAge;

    private static int QuoteRank(string quote)
    {
        var index = Array.FindIndex(PreferredQuotes, value => value.Equals(quote, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? int.MaxValue : index;
    }

    private static int Direction(double value) => value > 0.001 ? 1 : value < -0.001 ? -1 : 0;

    private static double Median(IReadOnlyList<double> ordered)
    {
        if (ordered.Count == 0) return 0;
        var middle = ordered.Count / 2;
        return ordered.Count % 2 == 1
            ? ordered[middle]
            : (ordered[middle - 1] + ordered[middle]) / 2d;
    }

    private static string NormalizeAsset(string value) => value.Trim().ToUpperInvariant() switch
    {
        "XBT" or "XXBT" => "BTC",
        "XDG" or "XXDG" => "DOGE",
        var normalized when normalized.StartsWith('X') && normalized.Length == 4 => normalized[1..],
        var normalized => normalized
    };

    private static double ChangeFromOpen(JsonElement item, string openName, string lastName)
    {
        var open = GetDouble(item, openName);
        var last = GetDouble(item, lastName);
        return open > 0 && last > 0 ? last / open - 1 : double.NaN;
    }

    private static string GetString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static double GetDouble(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value))
            return double.NaN;
        return TryDouble(value, out var result) ? result : double.NaN;
    }

    private static double GetArrayDouble(JsonElement item, string name, int index)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var values) ||
            values.ValueKind != JsonValueKind.Array || values.GetArrayLength() <= index)
            return double.NaN;
        return TryDouble(values[index], out var result) ? result : double.NaN;
    }

    private static bool TryDouble(JsonElement value, out double result)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out result))
            return double.IsFinite(result);
        if (value.ValueKind == JsonValueKind.String && double.TryParse(
                value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result))
            return double.IsFinite(result);
        result = double.NaN;
        return false;
    }

    private static double FirstPositive(params double[] values) =>
        values.FirstOrDefault(value => double.IsFinite(value) && value > 0, double.NaN);

    private static double FirstFinite(params double[] values) =>
        values.FirstOrDefault(double.IsFinite, double.NaN);

    private static string FirstText(params string[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";

    private static DateTimeOffset? TryUnixMilliseconds(JsonElement item, string name)
    {
        var value = GetDouble(item, name);
        if (!double.IsFinite(value) || value <= 0 || value > long.MaxValue) return null;
        try { return DateTimeOffset.FromUnixTimeMilliseconds((long)value); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static DateTimeOffset? TryUnixSeconds(JsonElement item, string name)
    {
        var value = GetDouble(item, name);
        if (!double.IsFinite(value) || value <= 0 || value > long.MaxValue) return null;
        try { return DateTimeOffset.FromUnixTimeSeconds((long)value); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static DateTimeOffset? TryDateTime(JsonElement item, string name) =>
        DateTimeOffset.TryParse(
            GetString(item, name), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var value) ? value : null;

    private static DateTimeOffset? TryTimestamp(JsonElement root, string objectName, string valueName) =>
        root.TryGetProperty(objectName, out var envelope) ? TryUnixMilliseconds(envelope, valueName) : null;

    private static string FriendlyError(Exception exception) => exception switch
    {
        TaskCanceledException => "délai dépassé",
        HttpRequestException http when http.StatusCode is not null => $"HTTP {(int)http.StatusCode.Value}",
        HttpRequestException => "réseau indisponible",
        JsonException => "réponse JSON invalide",
        InvalidDataException => "réponse invalide",
        _ => exception.GetType().Name
    };

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(MultiSourceMarketClient));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }

    private sealed record ProviderDefinition(
        string Name,
        string Url,
        Func<JsonElement, DateTimeOffset, IReadOnlyList<SourceMarketSignal>> Parser);

    private sealed record ProviderResult(
        string Name,
        IReadOnlyList<SourceMarketSignal> Signals,
        string? Error);
}
