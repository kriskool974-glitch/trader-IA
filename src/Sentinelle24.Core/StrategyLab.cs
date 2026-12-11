using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Sentinelle24.Core;

/// <summary>Résultat d'une stratégie simple sur un historique, frais compris.</summary>
public sealed record LabResult(
    string Strategy,
    string Product,
    int Trades,
    double WinRate,
    double NetReturn,
    double ProfitFactor,
    double MaximumDrawdown,
    double Exposure,
    double FirstHalfReturn,
    double SecondHalfReturn,
    double BuyAndHold)
{
    /// <summary>Gagnant net, sur les deux moitiés de l'historique, avec un échantillon suffisant.</summary>
    public bool IsRobust => Trades >= 20 && NetReturn > 0 && FirstHalfReturn > 0 && SecondHalfReturn > 0 && ProfitFactor >= 1.2;
}

/// <summary>Coûts d'un aller-retour : entrée (maker ou preneur) et sortie (preneur), glissement compris.</summary>
public sealed record LabCosts(double EntryRate, double ExitRate, double SlippageRate)
{
    public static LabCosts MakerEntry { get; } = new(0.0040, 0.0060, 0.0005);
    public static LabCosts Taker { get; } = new(0.0060, 0.0060, 0.0005);
    public double RoundTrip => EntryRate + ExitRate + 2 * SlippageRate;
}

/// <summary>
/// Laboratoire de stratégies : l'agent « labo » rejoue des règles simples et lisibles sur l'historique
/// (signal à la clôture, exécution à l'ouverture suivante, frais à l'achat et à la vente) et ne garde
/// que celles qui gagnent après frais sur les deux moitiés de l'historique.
/// </summary>
public static class StrategyLab
{
    /// <summary>Position voulue (true = investi) à la clôture de chaque bougie.</summary>
    public delegate bool[] Rule(IReadOnlyList<Candle> candles);

    public static IReadOnlyDictionary<string, Rule> Rules { get; } = new Dictionary<string, Rule>
    {
        ["Tendance EMA 50/200"] = TrendRule,
        ["Rebond RSI en tendance"] = PullbackRule,
        ["Cassure 48 bougies"] = BreakoutRule,
    };

    public static IReadOnlyList<Candle> Aggregate(IReadOnlyList<Candle> candles, int factor)
    {
        if (factor <= 1) return candles;
        var result = new List<Candle>();
        var seconds = 3_600L * factor;
        foreach (var group in candles.GroupBy(candle => candle.UnixTime / seconds))
        {
            var items = group.OrderBy(candle => candle.UnixTime).ToList();
            result.Add(new Candle(group.Key * seconds, items.Min(c => c.Low), items.Max(c => c.High),
                items[0].Open, items[^1].Close, items.Sum(c => c.Volume)));
        }
        return result;
    }

    public static bool[] TrendRule(IReadOnlyList<Candle> candles)
    {
        var closes = candles.Select(c => c.Close).ToArray();
        var fast = Indicators.Ema(closes, 50);
        var slow = Indicators.Ema(closes, 200);
        var wanted = new bool[candles.Count];
        for (var i = 200; i < candles.Count; i++)
        {
            var held = wanted[i - 1];
            wanted[i] = held
                ? closes[i] > slow[i] && fast[i] > slow[i] && closes[i] > fast[i] * 0.99
                : fast[i] > slow[i] && closes[i] > fast[i];
        }
        return wanted;
    }

    public static bool[] PullbackRule(IReadOnlyList<Candle> candles)
    {
        var closes = candles.Select(c => c.Close).ToArray();
        var trend = Indicators.Ema(closes, 200);
        var rsi = Indicators.Rsi(closes, 14);
        var wanted = new bool[candles.Count];
        var entry = 0.0;
        var bars = 0;
        for (var i = 200; i < candles.Count; i++)
        {
            if (wanted[i - 1])
            {
                bars++;
                var exit = rsi[i] > 60 || bars >= 48 || closes[i] < entry * 0.96;
                wanted[i] = !exit;
            }
            else if (rsi[i] < 30 && closes[i] > trend[i])
            {
                wanted[i] = true;
                entry = closes[i];
                bars = 0;
            }
        }
        return wanted;
    }

    public static bool[] BreakoutRule(IReadOnlyList<Candle> candles)
    {
        var wanted = new bool[candles.Count];
        for (var i = 48; i < candles.Count; i++)
        {
            var high = double.MinValue;
            for (var k = i - 48; k < i; k++) high = Math.Max(high, candles[k].High);
            var low = double.MaxValue;
            for (var k = i - 24; k < i; k++) low = Math.Min(low, candles[k].Low);
            wanted[i] = wanted[i - 1] ? candles[i].Close > low : candles[i].Close > high;
        }
        return wanted;
    }

    /// <summary>Rejoue une position voulue (investi ou non) : exécution à l'ouverture de la bougie suivante.</summary>
    public static LabResult Simulate(string strategy, string product, IReadOnlyList<Candle> candles, bool[] wanted, LabCosts costs) =>
        Simulate(strategy, product, candles, wanted.Select(w => w ? 1 : 0).ToArray(), costs);

    /// <summary>
    /// Rejoue une position voulue : +1 acheteur, −1 vendeur à découvert (compte Démo à levier x1),
    /// 0 à plat. Exécution à l'ouverture de la bougie suivante, frais et glissement à chaque côté.
    /// </summary>
    public static LabResult Simulate(string strategy, string product, IReadOnlyList<Candle> candles, int[] wanted, LabCosts costs)
    {
        if (candles.Count < 3) throw new ArgumentException("Historique insuffisant.", nameof(candles));
        var equity = 1.0;
        var peak = 1.0;
        var drawdown = 0.0;
        var trades = new List<double>();
        var side = 0;
        var entryPrice = 0.0;
        var exposed = 0;
        var half = candles.Count / 2;
        var equityAtHalf = 1.0;
        double Mark(double price) => side == 0 ? equity : equity * (1 + side * (price / entryPrice - 1));
        void Close(double price)
        {
            var exit = price * (1 - side * costs.SlippageRate);
            var move = side * (exit / entryPrice - 1);
            var before = equity / (1 - costs.EntryRate);
            equity *= (1 + move) * (1 - costs.ExitRate);
            trades.Add(equity / before - 1);
            side = 0;
        }
        for (var i = 1; i < candles.Count; i++)
        {
            if (i == half) equityAtHalf = Mark(candles[i].Open);
            var want = Math.Sign(wanted[i - 1]);
            if (want != side)
            {
                if (side != 0) Close(candles[i].Open);
                if (want != 0)
                {
                    side = want;
                    entryPrice = candles[i].Open * (1 + want * costs.SlippageRate);
                    equity *= 1 - costs.EntryRate;
                }
            }
            if (side != 0) exposed++;
            var mark = Mark(candles[i].Close);
            peak = Math.Max(peak, mark);
            drawdown = Math.Max(drawdown, 1 - Math.Max(0, mark) / peak);
        }
        if (side != 0) Close(candles[^1].Close);
        var wins = trades.Where(t => t > 0).Sum();
        var losses = -trades.Where(t => t < 0).Sum();
        return new LabResult(
            strategy, product, trades.Count,
            trades.Count == 0 ? 0 : trades.Count(t => t > 0) / (double)trades.Count,
            equity - 1,
            losses > 0 ? wins / losses : wins > 0 ? 99 : 0,
            drawdown,
            exposed / (double)(candles.Count - 1),
            equityAtHalf - 1,
            equity / equityAtHalf - 1,
            candles[^1].Close / candles[0].Open - 1);
    }

    /// <summary>
    /// Tendance de fond en bougies journalières : EMA 20 au-dessus de l'EMA 50 et cours au-dessus
    /// de l'EMA 20 = acheteur ; l'inverse = vendeur ; sinon à plat. Seule famille de règles restée
    /// gagnante après frais sur 2 ans (labo du 11/12/2026), sans preuve d'avantage durable.
    /// </summary>
    public static int DailyTrendSignal(IReadOnlyList<double> dailyCloses, bool allowShort = true)
    {
        if (dailyCloses.Count < 60) return 0;
        var fast = Indicators.Ema(dailyCloses, 20);
        var slow = Indicators.Ema(dailyCloses, 50);
        var last = dailyCloses[^1];
        if (fast[^1] > slow[^1] && last > fast[^1]) return 1;
        if (allowShort && fast[^1] < slow[^1] && last < fast[^1]) return -1;
        return 0;
    }

    public static int[] DailyTrendRule(IReadOnlyList<Candle> dailyCandles, bool allowShort) =>
        DailyTrendRule(dailyCandles, allowShort, 20, 50);

    public static int[] DailyTrendRule(IReadOnlyList<Candle> dailyCandles, bool allowShort, int fastPeriod, int slowPeriod)
    {
        var closes = dailyCandles.Select(c => c.Close).ToArray();
        var fast = Indicators.Ema(closes, fastPeriod);
        var slow = Indicators.Ema(closes, slowPeriod);
        var wanted = new int[dailyCandles.Count];
        for (var i = Math.Max(60, slowPeriod + 10); i < dailyCandles.Count; i++)
        {
            if (fast[i] > slow[i] && closes[i] > fast[i]) wanted[i] = 1;
            else if (allowShort && fast[i] < slow[i] && closes[i] < fast[i]) wanted[i] = -1;
        }
        return wanted;
    }

    /// <summary>Couples de moyennes testés par la validation glissante.</summary>
    public static IReadOnlyList<(int Fast, int Slow)> WalkForwardGrid { get; } =
        new[] { (10, 30), (20, 50), (30, 100) };

    /// <summary>
    /// Validation glissante (walk-forward) de la tendance de fond journalière, avec les frais du comptant :
    /// sur chaque fenêtre de <paramref name="trainDays"/> jours on choisit le meilleur couple de moyennes,
    /// puis on l'applique SANS le revoir aux <paramref name="testDays"/> jours suivants, et on avance.
    /// Seules ces périodes de test, jamais vues au moment du choix, produisent des trades : c'est une
    /// mesure honnête de ce que la règle aurait donné en vrai. Avant la première fenêtre, on reste à plat.
    /// </summary>
    public static LabResult WalkForwardDailyTrend(string product, IReadOnlyList<Candle> daily, LabCosts costs,
        bool allowShort, int trainDays = 365, int testDays = 90)
    {
        if (trainDays < 120 || testDays < 10) throw new ArgumentOutOfRangeException(nameof(trainDays));
        var signals = WalkForwardGrid.ToDictionary(pair => pair, pair => DailyTrendRule(daily, allowShort, pair.Fast, pair.Slow));
        var wanted = new int[daily.Count];
        for (var testStart = trainDays; testStart < daily.Count; testStart += testDays)
        {
            var train = daily.Skip(testStart - trainDays).Take(trainDays + 1).ToList();
            var best = WalkForwardGrid
                .Select(pair => (Pair: pair, Result: Simulate("choix", product, train,
                    signals[pair].Skip(testStart - trainDays).Take(trainDays + 1).ToArray(), costs)))
                .OrderByDescending(item => item.Result.NetReturn)
                .First().Pair;
            var end = Math.Min(daily.Count, testStart + testDays);
            for (var i = testStart; i < end; i++) wanted[i] = signals[best][i];
        }
        var label = allowShort ? "Validation glissante tendance de fond achat+vente" : "Validation glissante tendance de fond achat seul";
        return Simulate($"{label} (24 h)", product, daily, wanted, costs);
    }

    /// <summary>Toutes les règles, en 1 h et en 4 h.</summary>
    public static IReadOnlyList<LabResult> RunAll(string product, IReadOnlyList<Candle> hourly, LabCosts costs)
    {
        var results = new List<LabResult>();
        foreach (var (suffix, factor) in new[] { ("1 h", 1), ("4 h", 4) })
        {
            var candles = Aggregate(hourly, factor);
            if (candles.Count < 260) continue;
            foreach (var (name, rule) in Rules)
                results.Add(Simulate($"{name} ({suffix})", product, candles, rule(candles), costs));
        }
        var daily = Aggregate(hourly, 24);
        if (daily.Count >= 120)
        {
            results.Add(Simulate("Tendance de fond 20/50 (24 h)", product, daily, DailyTrendRule(daily, false), costs));
            results.Add(Simulate("Tendance de fond 20/50 achat+vente (24 h)", product, daily, DailyTrendRule(daily, true), costs));
            if (daily.Count >= 365 + 60)
            {
                results.Add(WalkForwardDailyTrend(product, daily, costs, false));
                results.Add(WalkForwardDailyTrend(product, daily, costs, true));
            }
        }
        return results;
    }

    /// <summary>Bougies horaires Yahoo Finance (jusqu'à 730 jours), converties en euros si besoin.</summary>
    public static async Task<IReadOnlyList<Candle>> DownloadHourlyAsync(string yahooSymbol, string range, CancellationToken token)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Mozilla", "5.0"));
        var url = "https://query1.finance.yahoo.com/v8/finance/chart/" + Uri.EscapeDataString(yahooSymbol) +
                  "?range=" + range + "&interval=1h&includePrePost=false";
        var text = await http.GetStringAsync(url, token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(text);
        return ParseCandles(document.RootElement);
    }

    public static IReadOnlyList<Candle> ParseCandles(JsonElement root)
    {
        var result = new List<Candle>();
        if (!root.TryGetProperty("chart", out var chart) || !chart.TryGetProperty("result", out var results) ||
            results.ValueKind != JsonValueKind.Array || results.GetArrayLength() == 0) return result;
        var first = results[0];
        if (!first.TryGetProperty("timestamp", out var times) ||
            !first.TryGetProperty("indicators", out var indicators) ||
            !indicators.TryGetProperty("quote", out var quotes) || quotes.GetArrayLength() == 0) return result;
        var quote = quotes[0];
        double At(string name, int index) =>
            quote.TryGetProperty(name, out var array) && index < array.GetArrayLength() &&
            array[index].ValueKind == JsonValueKind.Number ? array[index].GetDouble() : double.NaN;
        var index = 0;
        foreach (var time in times.EnumerateArray())
        {
            var open = At("open", index);
            var high = At("high", index);
            var low = At("low", index);
            var close = At("close", index);
            var volume = At("volume", index);
            index++;
            if (!(open > 0 && high > 0 && low > 0 && close > 0)) continue;
            high = Math.Max(high, Math.Max(open, close));
            low = Math.Min(low, Math.Min(open, close));
            result.Add(new Candle(time.GetInt64(), low, high, open, close, double.IsFinite(volume) ? volume : 0));
        }
        return result;
    }

    public static string Format(LabResult r) => string.Format(CultureInfo.GetCultureInfo("fr-FR"),
        "{0,-32} {1,-9} trades={2,4} réussite={3,5:P0} net={4,8:P1} PF={5,5:0.00} DD={6,6:P1} expo={7,5:P0} " +
        "1re moitié={8,8:P1} 2e moitié={9,8:P1} conserver={10,8:P1}{11}",
        r.Strategy, r.Product, r.Trades, r.WinRate, r.NetReturn, r.ProfitFactor, r.MaximumDrawdown, r.Exposure,
        r.FirstHalfReturn, r.SecondHalfReturn, r.BuyAndHold, r.IsRobust ? "  ROBUSTE" : "");
}
