using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Sentinelle24.Core;

/// <summary>Cours de contrôle d'une autre source que Yahoo Finance (déjà converti en euros).</summary>
public sealed record CrossCheck(string Source, double PriceEuros, double DeviationFraction, DateTimeOffset CheckedUtc)
{
    /// <summary>Texte court pour la fiche marché.</summary>
    public string Describe(CultureInfo culture) =>
        $"{Source} {PriceEuros.ToString(PriceEuros >= 100 ? "N2" : "N4", culture)} € " +
        $"(écart {DeviationFraction.ToString("+0.00 %;-0.00 %;0.00 %", culture)})";
}

/// <summary>
/// Sources gratuites et sans clé qui complètent Yahoo Finance :
/// • taux de référence de la Banque centrale européenne (via Frankfurter) pour le forex et la conversion en euros ;
/// • cotations Nasdaq (prix, achat / vente) pour les actions et ETF américains.
/// Elles servent de secours quand Yahoo ne répond pas et de contrôle croisé des cours.
/// </summary>
public sealed class SecondaryMarketSources : IDisposable
{
    public const string EcbSourceName = "BCE (taux de référence)";
    public const string NasdaqSourceName = "Nasdaq";
    private readonly HttpClient _http;
    private bool _disposed;

    public SecondaryMarketSources(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, true);
        _http.Timeout = TimeSpan.FromSeconds(10);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Mozilla", "5.0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>Taux BCE du jour : unités de devise pour 1 euro (USD 1,08 = 1 € vaut 1,08 $).</summary>
    public async Task<IReadOnlyDictionary<string, double>> GetEcbRatesAsync(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var response = await _http.GetAsync("https://api.frankfurter.app/latest?from=EUR", token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return new Dictionary<string, double>();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        return ParseEcbRates(document.RootElement);
    }

    /// <summary>Dernier cours Nasdaq en dollars (actions ou ETF américains), ou null.</summary>
    public async Task<NasdaqQuote?> GetNasdaqQuoteAsync(string symbol, bool etf, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsNasdaqSymbol(symbol)) return null;
        var url = $"https://api.nasdaq.com/api/quote/{Uri.EscapeDataString(symbol)}/info?assetclass={(etf ? "etf" : "stocks")}";
        using var response = await _http.GetAsync(url, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        return ParseNasdaq(document.RootElement);
    }

    /// <summary>Symbole américain simple (pas de place étrangère, d'indice, de contrat ou de devise).</summary>
    public static bool IsNasdaqSymbol(string symbol) =>
        !string.IsNullOrWhiteSpace(symbol) && symbol.All(c => char.IsLetter(c) || c == '-') && symbol.Length <= 6;

    /// <summary>Taux BCE pour la devise d'un marché forex du catalogue (code « USD », « GBP »…), en euros pour 1 unité.</summary>
    public static double? EurosPerUnit(IReadOnlyDictionary<string, double> ecbRates, string currency) =>
        ecbRates.TryGetValue(currency, out var perEuro) && perEuro > 0 ? 1 / perEuro : null;

    internal static IReadOnlyDictionary<string, double> ParseEcbRates(JsonElement root)
    {
        var rates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("rates", out var items) ||
            items.ValueKind != JsonValueKind.Object) return rates;
        foreach (var item in items.EnumerateObject())
            if (item.Value.ValueKind == JsonValueKind.Number && item.Value.TryGetDouble(out var rate) && rate > 0)
                rates[item.Name] = rate;
        return rates;
    }

    internal static NasdaqQuote? ParseNasdaq(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("primaryData", out var primary) ||
            primary.ValueKind != JsonValueKind.Object) return null;
        var last = Dollars(primary, "lastSalePrice");
        if (!(last > 0)) return null;
        var change = primary.TryGetProperty("percentageChange", out var pct) && pct.ValueKind == JsonValueKind.String &&
                     double.TryParse(pct.GetString()!.Replace("%", "").Replace("+", "").Trim(), NumberStyles.Float,
                         CultureInfo.InvariantCulture, out var value)
            ? value / 100
            : 0;
        return new NasdaqQuote(last, Dollars(primary, "bidPrice"), Dollars(primary, "askPrice"), change);
    }

    private static double Dollars(JsonElement element, string name) =>
        element.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String &&
        double.TryParse(item.GetString()!.Replace("$", "").Replace(",", "").Trim(), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : 0;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}

/// <summary>Cotation Nasdaq en dollars (achat / vente à 0 si absents).</summary>
public sealed record NasdaqQuote(double Last, double Bid, double Ask, double ChangeFraction);
