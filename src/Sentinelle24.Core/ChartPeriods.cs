using System.Text.Json;

namespace Sentinelle24.Core;

/// <summary>Une période du graphique : 1 s et 5 s en direct, puis des bougies de 1 min à 1 an.</summary>
public sealed record ChartPeriod(
    string Label,
    TimeSpan Bucket,
    bool Live,
    int CoinbaseGranularity,
    int CoinbaseCount,
    string YahooInterval,
    string YahooRange,
    string DateFormat)
{
    /// <summary>Bougies annuelles ou mensuelles : regroupées par calendrier et non par durée fixe.</summary>
    public bool Calendar => Bucket >= TimeSpan.FromDays(28);
}

public static class ChartPeriods
{
    public static IReadOnlyList<ChartPeriod> All { get; } = new[]
    {
        new ChartPeriod("1 s", TimeSpan.FromSeconds(1), true, 60, 120, "1m", "1d", "HH:mm:ss"),
        new ChartPeriod("5 s", TimeSpan.FromSeconds(5), true, 60, 120, "1m", "1d", "HH:mm:ss"),
        new ChartPeriod("1 min", TimeSpan.FromMinutes(1), false, 60, 150, "1m", "1d", "HH:mm"),
        new ChartPeriod("5 min", TimeSpan.FromMinutes(5), false, 300, 150, "5m", "5d", "HH:mm"),
        new ChartPeriod("15 min", TimeSpan.FromMinutes(15), false, 900, 150, "15m", "5d", "dd/MM HH:mm"),
        new ChartPeriod("30 min", TimeSpan.FromMinutes(30), false, 1800, 150, "30m", "1mo", "dd/MM HH:mm"),
        new ChartPeriod("1 h", TimeSpan.FromHours(1), false, 3600, 150, "60m", "1mo", "dd/MM HH:mm"),
        new ChartPeriod("4 h", TimeSpan.FromHours(4), false, 3600, 600, "60m", "6mo", "dd/MM HH:mm"),
        new ChartPeriod("1 jour", TimeSpan.FromDays(1), false, 86400, 150, "1d", "1y", "dd/MM/yy"),
        new ChartPeriod("1 semaine", TimeSpan.FromDays(7), false, 86400, 600, "1wk", "5y", "dd/MM/yy"),
        new ChartPeriod("1 mois", TimeSpan.FromDays(30), false, 86400, 600, "1mo", "max", "MM/yyyy"),
        new ChartPeriod("1 an", TimeSpan.FromDays(365), false, 86400, 600, "1mo", "max", "yyyy")
    };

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
        period.Label is "4 h" or "1 an";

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
