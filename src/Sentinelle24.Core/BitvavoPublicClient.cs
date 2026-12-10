using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Sentinelle24.Core;

public sealed class BitvavoPublicClient : IDisposable
{
    private const int MaximumAttempts = 4;
    private static readonly HashSet<string> ExcludedBases = new(StringComparer.OrdinalIgnoreCase)
    {
        "EUR", "USDC", "USDT", "DAI", "EURC", "PYUSD", "GUSD"
    };
    private static readonly Dictionary<string, int> MajorCurrencyOrder =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["BTC"] = 0,
            ["ETH"] = 1,
            ["SOL"] = 2,
            ["XRP"] = 3,
            ["ADA"] = 4,
            ["DOGE"] = 5,
            ["LINK"] = 6,
            ["AVAX"] = 7,
            ["LTC"] = 8,
            ["BCH"] = 9
        };
    private static readonly IReadOnlyDictionary<int, string> Intervals =
        new Dictionary<int, string>
        {
            [60] = "1m",
            [300] = "5m",
            [900] = "15m",
            [1800] = "30m",
            [3600] = "1h",
            [7200] = "2h",
            [14400] = "4h",
            [21600] = "6h",
            [28800] = "8h",
            [43200] = "12h",
            [86400] = "1d"
        };

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private DateTimeOffset _nextRequestAt = DateTimeOffset.MinValue;
    private bool _disposed;

    public BitvavoPublicClient()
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
            BaseAddress = new Uri("https://api.bitvavo.com/v2/"),
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 16 * 1024 * 1024
        };
        _http.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("GoldenEye24", "1.0"));
        _http.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public async Task<IReadOnlyList<MarketProduct>> GetEurProductsAsync(
        CancellationToken token)
    {
        ThrowIfDisposed();
        var marketsJson = await GetJsonAsync("markets", token);
        var referenceVolumes = new Dictionary<string, double>(
            StringComparer.OrdinalIgnoreCase);

        try
        {
            var tickerJson = await GetJsonAsync("ticker/24h", token);
            using var tickerDocument = JsonDocument.Parse(tickerJson);
            if (tickerDocument.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in tickerDocument.RootElement.EnumerateArray())
                {
                    var market = GetString(item, "market");
                    var last = GetDouble(item, "last");
                    var volume = GetDouble(item, "volume");
                    if (!string.IsNullOrWhiteSpace(market) && last > 0 && volume >= 0)
                        referenceVolumes[market] = last * volume;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Le volume améliore le classement initial, sans être requis pour analyser.
        }

        using var document = JsonDocument.Parse(marketsJson);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("La liste des marchés Bitvavo est invalide.");

        var products = new List<MarketProduct>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var market = GetString(item, "market");
            var baseCurrency = GetString(item, "base");
            var quoteCurrency = GetString(item, "quote");
            var status = GetString(item, "status");
            if (string.IsNullOrWhiteSpace(market) ||
                !quoteCurrency.Equals("EUR", StringComparison.OrdinalIgnoreCase) ||
                !status.Equals("trading", StringComparison.OrdinalIgnoreCase) ||
                ExcludedBases.Contains(baseCurrency)) continue;

            products.Add(new MarketProduct(
                market,
                baseCurrency,
                quoteCurrency,
                status,
                referenceVolumes.GetValueOrDefault(market)));
        }

        return products
            .OrderBy(product =>
                MajorCurrencyOrder.GetValueOrDefault(product.BaseCurrency, int.MaxValue))
            .ThenByDescending(product => product.ReferenceVolume24h)
            .ThenBy(product => product.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<Candle>> GetCandlesAsync(
        string product,
        int granularitySeconds,
        int candleCount,
        CancellationToken token)
    {
        ThrowIfDisposed();
        if (!Intervals.TryGetValue(granularitySeconds, out var interval))
            throw new ArgumentOutOfRangeException(
                nameof(granularitySeconds),
                "Intervalle Bitvavo non pris en charge.");
        if (string.IsNullOrWhiteSpace(product))
            throw new ArgumentException("Le marché est obligatoire.", nameof(product));

        candleCount = Math.Clamp(candleCount, 80, 1440);
        var url =
            $"{Uri.EscapeDataString(product)}/candles?interval={interval}&limit={candleCount}";
        var json = await GetJsonAsync(url, token);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Les bougies Bitvavo sont invalides.");

        var candles = new Dictionary<long, Candle>();
        foreach (var row in document.RootElement.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 6) continue;
            if (!TryLong(row[0], out var timestampMs) ||
                !TryDouble(row[1], out var open) ||
                !TryDouble(row[2], out var high) ||
                !TryDouble(row[3], out var low) ||
                !TryDouble(row[4], out var close) ||
                !TryDouble(row[5], out var volume)) continue;

            if (!double.IsFinite(low) || !double.IsFinite(high) ||
                !double.IsFinite(open) || !double.IsFinite(close) ||
                !double.IsFinite(volume) || low <= 0 || high < low ||
                open < low || open > high || close < low || close > high ||
                volume < 0) continue;

            var timestampSeconds = timestampMs / 1000;
            candles[timestampSeconds] =
                new Candle(timestampSeconds, low, high, open, close, volume);
        }

        return candles.Values
            .OrderBy(candle => candle.UnixTime)
            .TakeLast(candleCount)
            .ToList();
    }

    public async Task<IReadOnlyDictionary<string, MarketQuote>> GetBookQuotesAsync(
        CancellationToken token)
    {
        ThrowIfDisposed();
        var json = await GetJsonAsync("ticker/book", token);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Le carnet de prix Bitvavo est invalide.");

        var receivedAt = DateTimeOffset.UtcNow;
        var quotes = new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var market = GetString(item, "market");
            var bid = GetDouble(item, "bid");
            var ask = GetDouble(item, "ask");
            if (string.IsNullOrWhiteSpace(market) || bid <= 0 || ask <= 0 || ask < bid)
                continue;
            quotes[market] = new MarketQuote(
                market,
                bid,
                ask,
                (bid + ask) / 2d,
                receivedAt,
                "Bitvavo");
        }
        return quotes;
    }

    private async Task<string> GetJsonAsync(string relativeUrl, CancellationToken token)
    {
        Exception? lastError = null;
        for (var attempt = 0; attempt < MaximumAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            await WaitForRequestSlotAsync(token);
            try
            {
                using var response = await _http.GetAsync(
                    relativeUrl,
                    HttpCompletionOption.ResponseHeadersRead,
                    token);
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsStringAsync(token);

                var transient = response.StatusCode == HttpStatusCode.TooManyRequests ||
                                (int)response.StatusCode >= 500;
                if (!transient || attempt == MaximumAttempts - 1)
                    throw new HttpRequestException(
                        $"Bitvavo a répondu {(int)response.StatusCode} ({response.ReasonPhrase}).",
                        null,
                        response.StatusCode);
                await Task.Delay(GetRetryDelay(response, attempt), token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                lastError = new TimeoutException("Bitvavo n'a pas répondu à temps.");
                if (attempt < MaximumAttempts - 1)
                    await Task.Delay(Backoff(attempt), token);
            }
            catch (HttpRequestException exception) when (
                attempt < MaximumAttempts - 1 && IsRetryable(exception.StatusCode))
            {
                lastError = exception;
                await Task.Delay(Backoff(attempt), token);
            }
        }
        throw new HttpRequestException(
            "Impossible de joindre l'API publique Bitvavo après plusieurs tentatives.",
            lastError);
    }

    private async Task WaitForRequestSlotAsync(CancellationToken token)
    {
        await _requestGate.WaitAsync(token);
        try
        {
            var wait = _nextRequestAt - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, token);
            _nextRequestAt = DateTimeOffset.UtcNow.AddMilliseconds(100);
        }
        finally
        {
            _requestGate.Release();
        }
    }

    private static TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return delta > TimeSpan.FromSeconds(15) ? TimeSpan.FromSeconds(15) : delta;
        return Backoff(attempt);
    }

    private static TimeSpan Backoff(int attempt) => TimeSpan.FromMilliseconds(
        400 * Math.Pow(2, attempt) + Random.Shared.Next(40, 180));

    private static bool IsRetryable(HttpStatusCode? statusCode) =>
        statusCode is null || statusCode == HttpStatusCode.TooManyRequests ||
        (statusCode.HasValue && (int)statusCode.Value >= 500);

    private static string GetString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static double GetDouble(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        TryDouble(value, out var result) ? result : 0;

    private static bool TryDouble(JsonElement value, out double result)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out result))
            return double.IsFinite(result);
        if (value.ValueKind == JsonValueKind.String && double.TryParse(
                value.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out result))
            return double.IsFinite(result);
        result = 0;
        return false;
    }

    private static bool TryLong(JsonElement value, out long result)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out result))
            return true;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(
                value.GetString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out result)) return true;
        result = 0;
        return false;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(BitvavoPublicClient));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
        _requestGate.Dispose();
    }
}
