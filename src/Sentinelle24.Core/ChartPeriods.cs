using System.Text.Json;

namespace Sentinelle24.Core;

/// <summary>
/// Une période du graphique = la DURÉE affichée (fenêtre) : « 1 h » montre la dernière heure,
/// jusqu'au dernier cours (maintenant, ou la clôture si le marché est fermé). Bucket = taille
/// d'une bougie (ou d'un point en direct pour 1 min et 5 min).
/// </summary>
public sealed record ChartPeriod(
    string Label,
    TimeSpan Bucket,
    bool Live,
    int CoinbaseGranularity,
    int CoinbaseCount,
    string YahooInterval,
    string YahooRange,
    string DateFormat,
    TimeSpan Window = default)
{
    /// <summary>Durée affichée ; par défaut 150 bougies.</summary>
    public TimeSpan Span => Window > TimeSpan.Zero ? Window : TimeSpan.FromTicks(Bucket.Ticks * 150);

    /// <summary>Taille d'une bougie en mots simples (« 1 min », « 4 h », « 1 jour »).</summary>
    public string BucketText => Bucket.TotalSeconds < 60 ? $"{Bucket.TotalSeconds:0} s"
        : Bucket.TotalMinutes < 60 ? $"{Bucket.TotalMinutes:0} min"
        : Bucket.TotalHours < 24 ? $"{Bucket.TotalHours:0} h"
        : Bucket.TotalDays < 2 ? "1 jour" : $"{Bucket.TotalDays:0} jours";

    /// <summary>Bougies annuelles ou mensuelles : regroupées par calendrier et non par durée fixe.</summary>
    public bool Calendar => Bucket >= TimeSpan.FromDays(28);
}

public static class ChartPeriods
{
    // Le bouton dit la durée montrée : 1 min = la dernière minute, 1 h = la dernière heure, 1 an = la dernière année.
    public static IReadOnlyList<ChartPeriod> All { get; } = new[]
    {
        new ChartPeriod("1 min", TimeSpan.FromSeconds(1), true, 60, 120, "1m", "5d", "HH:mm:ss", TimeSpan.FromMinutes(1)),
        new ChartPeriod("5 min", TimeSpan.FromSeconds(5), true, 60, 120, "1m", "5d", "HH:mm:ss", TimeSpan.FromMinutes(5)),
        new ChartPeriod("15 min", TimeSpan.FromMinutes(1), false, 60, 300, "1m", "5d", "HH:mm", TimeSpan.FromMinutes(15)),
        new ChartPeriod("30 min", TimeSpan.FromMinutes(1), false, 60, 300, "1m", "5d", "HH:mm", TimeSpan.FromMinutes(30)),
        new ChartPeriod("1 h", TimeSpan.FromMinutes(1), false, 60, 300, "1m", "5d", "HH:mm", TimeSpan.FromHours(1)),
        new ChartPeriod("4 h", TimeSpan.FromMinutes(5), false, 300, 150, "5m", "5d", "HH:mm", TimeSpan.FromHours(4)),
        new ChartPeriod("1 jour", TimeSpan.FromMinutes(15), false, 900, 140, "15m", "5d", "HH:mm", TimeSpan.FromDays(1)),
        new ChartPeriod("1 semaine", TimeSpan.FromHours(1), false, 3600, 220, "60m", "1mo", "ddd HH:mm", TimeSpan.FromDays(7)),
        new ChartPeriod("1 mois", TimeSpan.FromHours(4), false, 3600, 800, "60m", "3mo", "dd/MM", TimeSpan.FromDays(31)),
        new ChartPeriod("1 an", TimeSpan.FromDays(1), false, 86400, 400, "1d", "2y", "MM/yyyy", TimeSpan.FromDays(366))
    };

    /// <summary>Garde seulement la fenêtre de la période, qui se termine à la dernière bougie.</summary>
    public static IReadOnlyList<Candle> InWindow(IEnumerable<Candle> candles, ChartPeriod period)
    {
        var ordered = candles.Where(candle => candle.Close > 0).OrderBy(candle => candle.UnixTime).ToList();
        if (ordered.Count == 0) return ordered;
        var end = ordered[^1].UnixTime + (long)period.Bucket.TotalSeconds;
        var start = end - (long)period.Span.TotalSeconds;
        return ordered.Where(candle => candle.UnixTime >= start).ToList();
    }

    /// <summary>
    /// Fenêtre complète, une bougie par case de temps : Coinbase ne renvoie pas les minutes sans échange
    /// (petites cryptos), ce qui donnait des trous, une seule bougie sur toute la largeur ou « pas assez
    /// d'historique ». Chaque case vide reçoit une bougie plate au dernier cours connu (même d'avant la fenêtre).
    /// La fenêtre se termine à <paramref name="endUnix"/> (maintenant pour une crypto) ou à la dernière bougie.
    /// Les périodes calendaires (mois, année) ne sont pas complétées.
    /// </summary>
    public static IReadOnlyList<Candle> FillGaps(IEnumerable<Candle> candles, ChartPeriod period, long? endUnix = null)
    {
        var ordered = candles.Where(candle => candle.Close > 0).OrderBy(candle => candle.UnixTime).ToList();
        if (ordered.Count == 0 || period.Calendar || period.Bucket < TimeSpan.FromMinutes(1)) return InWindow(ordered, period);
        var bucket = (long)period.Bucket.TotalSeconds;
        var lastBucket = Math.Max(ordered[^1].UnixTime, endUnix ?? 0);
        lastBucket -= lastBucket % bucket;
        var slots = (int)Math.Max(2, Math.Min(2000, period.Span.TotalSeconds / bucket));
        var firstBucket = lastBucket - (slots - 1) * bucket;
        // Marché plus jeune que la fenêtre : on commence à sa première bougie, sans ligne plate inventée avant.
        var firstKnown = ordered[0].UnixTime - ordered[0].UnixTime % bucket;
        if (firstKnown > firstBucket) firstBucket = Math.Min(firstKnown, lastBucket - bucket);
        var byTime = new Dictionary<long, Candle>();
        foreach (var candle in ordered) byTime[candle.UnixTime - candle.UnixTime % bucket] = candle;
        // Dernier cours connu avant la fenêtre ; sinon la première bougie de la fenêtre.
        var previous = ordered.LastOrDefault(candle => candle.UnixTime < firstBucket)?.Close
                       ?? ordered.First(candle => candle.UnixTime >= firstBucket).Open;
        var filled = new List<Candle>(slots);
        for (var time = firstBucket; time <= lastBucket; time += bucket)
        {
            if (byTime.TryGetValue(time, out var candle))
            {
                filled.Add(candle with { UnixTime = time });
                previous = candle.Close;
            }
            else
            {
                filled.Add(new Candle(time, previous, previous, previous, previous, 0));
            }
        }
        return filled;
    }

    public static ChartPeriod Find(string label) =>
        All.FirstOrDefault(period => period.Label == label) ?? All[0];

    /// <summary>
    /// Regroupe des bougies en bougies plus longues : 4 h, semaine (lundi), mois ou année calendaires.
    /// Ouverture = première, clôture = dernière, plus haut / plus bas sur la période, volumes additionnés.
    /// </summary>
    public static IReadOnlyList<Candle> Aggregate(IEnumerable<Candle> candles, ChartPeriod period)
    {
        long Key(Candle candle)
        {
            var at = candle.UtcTime;
            if (period.Bucket >= TimeSpan.FromDays(365))
                return new DateTimeOffset(at.Year, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            if (period.Bucket >= TimeSpan.FromDays(28))
                return new DateTimeOffset(at.Year, at.Month, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            if (period.Bucket == TimeSpan.FromDays(7))
            {
                var monday = at.UtcDateTime.Date.AddDays(-(((int)at.UtcDateTime.DayOfWeek + 6) % 7));
                return new DateTimeOffset(monday, TimeSpan.Zero).ToUnixTimeSeconds();
            }
            var seconds = (long)period.Bucket.TotalSeconds;
            return candle.UnixTime - candle.UnixTime % seconds;
        }

        return candles
            .Where(candle => candle.Close > 0 && double.IsFinite(candle.Close))
            .OrderBy(candle => candle.UnixTime)
            .GroupBy(Key)
            .Select(group =>
            {
                var items = group.ToList();
                return new Candle(group.Key,
                    items.Min(item => item.Low > 0 ? item.Low : item.Close),
                    items.Max(item => Math.Max(item.High, item.Close)),
                    items[0].Open > 0 ? items[0].Open : items[0].Close,
                    items[^1].Close,
                    items.Sum(item => item.Volume));
            })
            .ToList();
    }

    /// <summary>Faut-il regrouper les bougies reçues (Coinbase n'a ni 4 h, ni semaine, ni mois, ni année) ?</summary>
    public static bool NeedsCoinbaseAggregation(ChartPeriod period) =>
        !period.Live && period.Bucket.TotalSeconds > period.CoinbaseGranularity;

    /// <summary>Faut-il regrouper les bougies Yahoo (4 h depuis 1 h, année depuis mois) ?</summary>
    public static bool NeedsYahooAggregation(ChartPeriod period) =>
        !period.Live && period.Bucket.TotalSeconds > YahooIntervalSeconds(period.YahooInterval);

    private static double YahooIntervalSeconds(string interval) => interval switch
    {
        "1m" => 60, "2m" => 120, "5m" => 300, "15m" => 900, "30m" => 1800, "60m" or "1h" => 3600,
        "1d" => 86400, "1wk" => 604800, _ => 2_678_400
    };

    /// <summary>Bougies d'une réponse Yahoo « chart » (devise de cotation d'origine).</summary>
    public static (string Currency, IReadOnlyList<Candle> Candles) ParseYahooCandles(JsonElement root)
    {
        var candles = new List<Candle>();
        if (!root.TryGetProperty("chart", out var chart) || !chart.TryGetProperty("result", out var results) ||
            results.ValueKind != JsonValueKind.Array || results.GetArrayLength() == 0)
            return ("", candles);
        var result = results[0];
        var currency = result.TryGetProperty("meta", out var meta) && meta.TryGetProperty("currency", out var c) &&
                       c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
        if (!result.TryGetProperty("timestamp", out var stamps) || stamps.ValueKind != JsonValueKind.Array ||
            !result.TryGetProperty("indicators", out var indicators) ||
            !indicators.TryGetProperty("quote", out var quotes) || quotes.ValueKind != JsonValueKind.Array ||
            quotes.GetArrayLength() == 0)
            return (currency, candles);
        var quote = quotes[0];
        double At(string name, int index) =>
            quote.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array &&
            index < array.GetArrayLength() && array[index].ValueKind == JsonValueKind.Number &&
            array[index].TryGetDouble(out var value) ? value : double.NaN;
        var count = stamps.GetArrayLength();
        for (var index = 0; index < count; index++)
        {
            if (!stamps[index].TryGetInt64(out var time)) continue;
            var close = At("close", index);
            if (!double.IsFinite(close) || close <= 0) continue;
            var open = At("open", index);
            var high = At("high", index);
            var low = At("low", index);
            var volume = At("volume", index);
            candles.Add(new Candle(time,
                double.IsFinite(low) && low > 0 ? low : close,
                double.IsFinite(high) && high > 0 ? high : close,
                double.IsFinite(open) && open > 0 ? open : close,
                close,
                double.IsFinite(volume) ? volume : 0));
        }
        return (currency, candles);
    }
}
