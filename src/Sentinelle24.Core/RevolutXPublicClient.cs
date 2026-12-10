using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Sentinelle24.Core;

public sealed class RevolutXPublicClient : IDisposable
{
    private readonly HttpClient _http;
    private bool _disposed;

    public RevolutXPublicClient()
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
            BaseAddress = new Uri("https://revx.revolut.com/api/"),
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 8 * 1024 * 1024
        };
        _http.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("GoldenEye24", "1.0"));
        _http.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public async Task<IReadOnlyDictionary<string, MarketQuote>> GetTickersAsync(
        CancellationToken token)
    {
        ThrowIfDisposed();
        await RevolutPublicThrottle.WaitTurnAsync(token).ConfigureAwait(false);
        using var response = await _http.GetAsync(
            "1.0/public/tickers?region=EEA",
            HttpCompletionOption.ResponseHeadersRead,
            token);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(token);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Les cotations publiques Revolut X sont invalides.");

        var receivedAt = DateTimeOffset.UtcNow;
        var timestamp = receivedAt;
        if (document.RootElement.TryGetProperty("metadata", out var metadata) &&
            metadata.ValueKind == JsonValueKind.Object &&
            metadata.TryGetProperty("timestamp", out var timestampElement) &&
            TryLong(timestampElement, out var timestampMs))
        {
            var sourceTimestamp = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs);
            // Une horloge distante en avance ne doit pas rendre une cotation
            // artificiellement "fraîche". La réception locale reste alors la borne sûre.
            timestamp = sourceTimestamp <= receivedAt ? sourceTimestamp : receivedAt;
        }

        var quotes = new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in data.EnumerateArray())
        {
            var symbol = GetString(item, "symbol").Replace('/', '-');
            var bid = GetDouble(item, "bid");
            var ask = GetDouble(item, "ask");
            var last = GetDouble(item, "last_price");
            if (string.IsNullOrWhiteSpace(symbol) || bid <= 0 || ask <= 0 || ask < bid)
                continue;
            quotes[symbol] = new MarketQuote(
                symbol,
                bid,
                ask,
                last > 0 ? last : (bid + ask) / 2d,
                timestamp,
                "Revolut X");
        }
        return quotes;
    }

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
                out result)) return double.IsFinite(result);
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
        if (_disposed) throw new ObjectDisposedException(nameof(RevolutXPublicClient));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}
