using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Sentinelle24.Core;

/// <summary>Valeur datée (indice peur/avidité, taux de financement…).</summary>
public sealed record TimedValue(long UnixTime, double Value);

/// <summary>
/// Données « humeur de la foule » gratuites et sans clé, pour la crypto seulement :
/// • indice peur / avidité (alternative.me), 0 = peur extrême, 100 = avidité extrême, 1 valeur par jour ;
/// • taux de financement des contrats perpétuels (Binance), payé toutes les 8 h par les acheteurs
///   à levier aux vendeurs quand il est positif (trop d'acheteurs), et l'inverse quand il est négatif.
/// Les flux vers les plateformes n'ont pas de source gratuite sans clé : non utilisés.
/// </summary>
public sealed class CrowdSources : IDisposable
{
    public const string FearGreedUrl = "https://api.alternative.me/fng/?limit={0}&format=json";
    public const string FundingNowUrl = "https://fapi.binance.com/fapi/v1/premiumIndex";
    private readonly HttpClient _http;

    public CrowdSources(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, true);
        _http.Timeout = TimeSpan.FromSeconds(15);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("TraderIA", "2.9"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>Indice peur / avidité, du plus ancien au plus récent (limit 0 = tout l'historique).</summary>
    public async Task<IReadOnlyList<TimedValue>> GetFearGreedAsync(int limit, CancellationToken token)
    {
        var json = await _http.GetStringAsync(string.Format(CultureInfo.InvariantCulture, FearGreedUrl, limit), token).ConfigureAwait(false);
        return ParseFearGreed(json);
    }

    /// <summary>Dernier taux de financement par marché crypto (clé « BTC-EUR »), pour toutes les paires USDT de Binance.</summary>
    public async Task<IReadOnlyDictionary<string, double>> GetFundingNowAsync(CancellationToken token)
    {
        var json = await _http.GetStringAsync(FundingNowUrl, token).ConfigureAwait(false);
        return ParseFundingNow(json);
    }

    /// <summary>Historique des taux de financement d'un marché (pages de 1 000), du plus ancien au plus récent.</summary>
    public async Task<IReadOnlyList<TimedValue>> GetFundingHistoryAsync(string product, DateTimeOffset from, CancellationToken token)
    {
        var symbol = BinanceSymbol(product) ?? throw new ArgumentException("Marché non crypto", nameof(product));
        var all = new List<TimedValue>();
        var start = from.ToUnixTimeMilliseconds();
        for (var page = 0; page < 20; page++)
        {
            var url = $"https://fapi.binance.com/fapi/v1/fundingRate?symbol={symbol}&startTime={start}&limit=1000";
            var rows = ParseFundingHistory(await _http.GetStringAsync(url, token).ConfigureAwait(false));
            if (rows.Count == 0) break;
            all.AddRange(rows);
            start = rows[^1].UnixTime * 1000 + 1;
            if (rows.Count < 1000) break;
        }
        return all;
    }

    /// <summary>« BTC-EUR » → « BTCUSDT » (null si ce n'est pas une crypto simple).</summary>
    public static string? BinanceSymbol(string product)
    {
        var dash = product.IndexOf('-');
        var asset = dash > 0 ? product[..dash] : product;
        return asset.Length is >= 2 and <= 10 && asset.All(char.IsLetterOrDigit) ? asset.ToUpperInvariant() + "USDT" : null;
    }

    public static IReadOnlyList<TimedValue> ParseFearGreed(string json)
    {
        var list = new List<TimedValue>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return list;
            foreach (var item in data.EnumerateArray())
            {
                if (TryNumber(item, "value", out var value) && TryNumber(item, "timestamp", out var time) && value is >= 0 and <= 100)
                    list.Add(new TimedValue((long)time, value));
            }
        }
        catch (JsonException) { }
        return list.OrderBy(item => item.UnixTime).ToList();
    }

    public static IReadOnlyDictionary<string, double> ParseFundingNow(string json)
    {
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return map;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                var symbol = item.TryGetProperty("symbol", out var s) ? s.GetString() : null;
                if (symbol is null || !symbol.EndsWith("USDT", StringComparison.Ordinal)) continue;
                if (TryNumber(item, "lastFundingRate", out var rate) && double.IsFinite(rate))
                    map[symbol[..^4] + "-EUR"] = rate;
            }
        }
        catch (JsonException) { }
        return map;
    }

    public static IReadOnlyList<TimedValue> ParseFundingHistory(string json)
    {
        var list = new List<TimedValue>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var item in document.RootElement.EnumerateArray())
                if (TryNumber(item, "fundingRate", out var rate) && TryNumber(item, "fundingTime", out var time) && double.IsFinite(rate))
                    list.Add(new TimedValue((long)(time / 1000), rate));
        }
        catch (JsonException) { }
        return list.OrderBy(item => item.UnixTime).ToList();
    }

    /// <summary>Dernière valeur connue à l'instant donné (jamais une valeur du futur).</summary>
    public static double? ValueAt(IReadOnlyList<TimedValue>? series, long unixTime, long maximumAge)
    {
        if (series is null || series.Count == 0) return null;
        int low = 0, high = series.Count - 1, found = -1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (series[mid].UnixTime <= unixTime) { found = mid; low = mid + 1; }
            else high = mid - 1;
        }
        return found < 0 || unixTime - series[found].UnixTime > maximumAge ? null : series[found].Value;
    }

    private static bool TryNumber(JsonElement item, string name, out double value)
    {
        value = double.NaN;
        if (!item.TryGetProperty(name, out var element)) return false;
        return element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetDouble(out value),
            JsonValueKind.String => double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }

    public void Dispose() => _http.Dispose();
}
