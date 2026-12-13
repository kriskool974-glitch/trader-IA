using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using Sentinelle24.Core;

if (args.Length > 0 && args[0] == "--agents")
{
    // Banc d'essai des agents : chaque agent rejoué heure par heure sur 2 ans, frais du comptant.
    var agentsOut = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.Combine(Environment.CurrentDirectory, "agents");
    Directory.CreateDirectory(agentsOut);
    var symbols = args.Length > 2 ? args.Skip(2).ToArray() : new[] { "BTC-EUR", "ETH-EUR", "SOL-EUR", "XRP-EUR", "ADA-EUR", "LINK-EUR" };
    var data = new Dictionary<string, IReadOnlyList<Candle>>();
    foreach (var symbol in symbols)
    {
        var cache = Path.Combine(agentsOut, symbol + ".json");
        try
        {
            if (File.Exists(cache))
            {
                var rows = JsonSerializer.Deserialize<double[][]>(await File.ReadAllTextAsync(cache))!;
                data[symbol] = rows.Select(r => new Candle((long)r[0], r[1], r[2], r[3], r[4], r[5])).ToList();
            }
            else
            {
                data[symbol] = await StrategyLab.DownloadHourlyAsync(symbol, "730d", CancellationToken.None);
                await File.WriteAllTextAsync(cache,
                    JsonSerializer.Serialize(data[symbol].Select(c => new[] { c.UnixTime, c.Low, c.High, c.Open, c.Close, c.Volume })));
            }
            Console.WriteLine($"{symbol}: {data[symbol].Count} bougies 1 h");
        }
        catch (Exception exception) { Console.WriteLine($"{symbol}: données impossibles ({exception.Message})"); }
    }
    // Humeur de la foule : indice peur/avidité (tout l'historique) et taux de financement Binance (2 ans).
    using var crowd = new CrowdSources();
    async Task<IReadOnlyList<TimedValue>?> Cached(string file, Func<Task<IReadOnlyList<TimedValue>>> load)
    {
        var path = Path.Combine(agentsOut, file);
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<double[][]>(await File.ReadAllTextAsync(path))!
                    .Select(r => new TimedValue((long)r[0], r[1])).ToList();
            var values = await load();
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(values.Select(v => new[] { v.UnixTime, v.Value })));
            return values;
        }
        catch (Exception exception)
        {
            Console.WriteLine($"{file}: données impossibles ({exception.Message})");
            return null;
        }
    }
    var fearGreed = await Cached("fear-greed.json", () => crowd.GetFearGreedAsync(0, CancellationToken.None));
    Console.WriteLine($"Peur/avidité : {fearGreed?.Count ?? 0} jours");
    var funding = new Dictionary<string, IReadOnlyList<TimedValue>>();
    foreach (var symbol in data.Keys)
    {
        var from = DateTimeOffset.FromUnixTimeSeconds(data[symbol][0].UnixTime);
        var rates = await Cached(symbol + "-funding.json", () => crowd.GetFundingHistoryAsync(symbol, from, CancellationToken.None));
        if (rates is not null) funding[symbol] = rates;
        Console.WriteLine($"{symbol}: {rates?.Count ?? 0} taux de financement");
    }
    var agentResults = AgentLab.Run(data, LabCosts.Taker, fearGreed, funding);
    var agentLines = agentResults.Select(AgentLab.Format).ToList();
    agentLines.Add("");
    agentLines.Add("SYNTHÈSE PAR AGENT (6 cryptos, frais du comptant 0,60 % + 0,60 % + glissement)");
    foreach (var group in agentResults.GroupBy(r => r.Agent))
    {
        var items = group.ToList();
        double Avg(Func<AgentLabResult, double> f) => items.Select(f).Where(double.IsFinite).DefaultIfEmpty(double.NaN).Average();
        agentLines.Add(string.Format(CultureInfo.GetCultureInfo("fr-FR"),
            "{0,-36} avance achat moy.={1,7:+0.00%;-0.00%} (positive sur {2}/{3}) | avance vente moy.={4,7:+0.00%;-0.00%} | " +
            "suivre achat seul: gagnant sur {5}/{3}, net moy.={6,8:P1}, trades moy.={7,5:0} | achat+vente: gagnant sur {8}/{3}, net moy.={9,8:P1}",
            group.Key, Avg(r => r.BuyEdge), items.Count(r => r.BuyEdge > 0), items.Count, Avg(r => r.SellEdge),
            items.Count(r => r.BuyOnly.NetReturn > 0), Avg(r => r.BuyOnly.NetReturn), Avg(r => r.BuyOnly.Trades),
            items.Count(r => r.LongShort.NetReturn > 0), Avg(r => r.LongShort.NetReturn)));
    }
    await File.WriteAllLinesAsync(Path.Combine(agentsOut, "agents.txt"), agentLines);
    agentLines.ForEach(Console.WriteLine);
    return;
}

if (args.Length > 0 && args[0] == "--v2")
{
    // V2 : validation walk-forward ancrée, hors échantillon, sur l'historique public Coinbase (bougies 1 h, 6 h, 1 j).
    // Usage : --v2 <dossier> [--depuis AAAA-MM-JJ] [--jusqua AAAA-MM-JJ] [--apprentissage 0.4] [--tranches 5] BTC-EUR ETH-EUR XRP-EUR
    var v2Out = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.Combine(Environment.CurrentDirectory, "v2");
    Directory.CreateDirectory(v2Out);
    var rest = args.Skip(2).ToList();
    DateTimeOffset ReadDate(string flag, DateTimeOffset fallback)
    {
        var at = rest.IndexOf(flag);
        if (at < 0 || at + 1 >= rest.Count) return fallback;
        var value = DateTimeOffset.ParseExact(rest[at + 1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        rest.RemoveRange(at, 2);
        return value;
    }
    var from = ReadDate("--depuis", new DateTimeOffset(2018, 1, 1, 0, 0, 0, TimeSpan.Zero));
    var to = ReadDate("--jusqua", new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero));
    double ReadNumber(string flag, double fallback)
    {
        var at = rest.IndexOf(flag);
        if (at < 0 || at + 1 >= rest.Count) return fallback;
        var value = double.Parse(rest[at + 1], CultureInfo.InvariantCulture);
        rest.RemoveRange(at, 2);
        return value;
    }
    var training = ReadNumber("--apprentissage", WalkForwardLab.DefaultInitialTrainingFraction);
    var sliceCount = (int)ReadNumber("--tranches", WalkForwardLab.DefaultSlices);
    var v2Symbols = rest.Count > 0 ? rest.ToArray() : new[] { "BTC-EUR", "ETH-EUR", "XRP-EUR" };
    using var coinbase = new CoinbasePublicClient();
    var v2Lines = new List<string>
    {
        $"Trader IA V2 - validation walk-forward ancrée (Coinbase {from:yyyy-MM-dd} → {to:yyyy-MM-dd}, calcul du {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC)",
        $"Apprentissage initial {training:P0} de l'historique, puis {sliceCount} tranches jamais vues. " +
        $"Frais comptant : achat {LabCosts.Taker.EntryRate:P2}, vente {LabCosts.Taker.ExitRate:P2}, glissement {LabCosts.Taker.SlippageRate:P2} par côté (aller-retour {LabCosts.Taker.RoundTrip:P2}).",
        ""
    };
    var v2Results = new List<AnchoredWalkForwardResult>();
    foreach (var symbol in v2Symbols)
    {
        foreach (var (timeframe, seconds) in new[] { ("1 h", 3600), ("6 h", 21600), ("1 j", 86400) })
        {
            var cache = Path.Combine(v2Out, $"{symbol}-{seconds}-{from:yyyyMMdd}-{to:yyyyMMdd}.json");
            IReadOnlyList<Candle> candles;
            try
            {
                if (File.Exists(cache))
                    candles = JsonSerializer.Deserialize<double[][]>(await File.ReadAllTextAsync(cache))!
                        .Select(r => new Candle((long)r[0], r[1], r[2], r[3], r[4], r[5])).ToList();
                else
                {
                    candles = await coinbase.GetCandleHistoryAsync(symbol, seconds, from, to, CancellationToken.None);
                    await File.WriteAllTextAsync(cache,
                        JsonSerializer.Serialize(candles.Select(c => new[] { c.UnixTime, c.Low, c.High, c.Open, c.Close, c.Volume })));
                }
            }
            catch (Exception exception) { Console.WriteLine($"{symbol} {timeframe}: données impossibles ({exception.Message})"); continue; }
            // Un marché retiré puis recoté (XRP en 2021-2023) : on ne garde que la dernière période continue.
            candles = WalkForwardLab.LastContiguousSegment(candles, Math.Max(7 * 86_400L, 10L * seconds));
            var header = $"{symbol} {timeframe}: {candles.Count} bougies, {candles[0].UtcTime:yyyy-MM-dd} → {candles[^1].UtcTime:yyyy-MM-dd}";
            Console.WriteLine(header);
            v2Lines.Add(header);
            foreach (var family in WalkForwardLab.DefaultFamilies)
            {
                foreach (var limit in new[] { false, true })
                {
                    if (limit && !family.Name.StartsWith("Détention", StringComparison.Ordinal) && !family.Name.StartsWith("Cassure", StringComparison.Ordinal)) continue;
                    try
                    {
                        var result = WalkForwardLab.Validate(family, symbol, timeframe, candles, LabCosts.Taker, limit, training, sliceCount);
                        v2Results.Add(result);
                        v2Lines.Add(WalkForwardLab.Format(result));
                    }
                    catch (Exception exception) { v2Lines.Add($"{family.Name} {symbol} {timeframe}: {exception.Message}"); }
                }
            }
            v2Lines.Add("");
        }
    }
    var v2Name = $"v2-{training.ToString("0.##", CultureInfo.InvariantCulture)}-{sliceCount}";
    await File.WriteAllLinesAsync(Path.Combine(v2Out, v2Name + ".txt"), v2Lines);
    await File.WriteAllTextAsync(Path.Combine(v2Out, v2Name + ".json"), JsonSerializer.Serialize(v2Results, new JsonSerializerOptions { WriteIndented = true }));
    v2Lines.ForEach(Console.WriteLine);
    return;
}

if (args.Length > 0 && args[0] == "--labo")
{
    // Laboratoire : stratégies simples + moteur GoldenEye sur 2 ans de bougies horaires Yahoo Finance.
    var laboOut = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.Combine(Environment.CurrentDirectory, "labo");
    Directory.CreateDirectory(laboOut);
    var symbols = args.Length > 2 ? args.Skip(2).ToArray() : new[] { "BTC-EUR", "ETH-EUR", "SOL-EUR", "XRP-EUR" };
    var lines = new List<string>();
    var all = new List<LabResult>();
    foreach (var symbol in symbols)
    {
        IReadOnlyList<Candle> hourly;
        try { hourly = await StrategyLab.DownloadHourlyAsync(symbol, "730d", CancellationToken.None); }
        catch (Exception exception) { Console.WriteLine($"{symbol}: téléchargement impossible ({exception.Message})"); continue; }
        Console.WriteLine($"{symbol}: {hourly.Count} bougies 1 h, {hourly[0].UtcTime:yyyy-MM-dd} → {hourly[^1].UtcTime:yyyy-MM-dd}");
        await File.WriteAllTextAsync(Path.Combine(laboOut, symbol + ".json"),
            JsonSerializer.Serialize(hourly.Select(c => new[] { c.UnixTime, c.Low, c.High, c.Open, c.Close, c.Volume })));
        foreach (var (label, costs) in new[] { ("maker", LabCosts.MakerEntry), ("preneur", LabCosts.Taker) })
        {
            foreach (var result in StrategyLab.RunAll(symbol, hourly, costs))
            {
                all.Add(result with { Strategy = result.Strategy + " [" + label + "]" });
                lines.Add(StrategyLab.Format(all[^1]));
            }
        }
        foreach (var (label, risk, tradingCosts) in new[]
                 {
                     ("GoldenEye prudent [preneur]", RiskSettings.Conservative, TradingCosts.ConservativePaper),
                     ("GoldenEye frais réduits [maker]", RiskSettings.FeeAware, new TradingCosts(0.0050, 0.0005)),
                 })
        {
            try
            {
                var engineResult = new BacktestEngine().Run(symbol, hourly, new BacktestSettings { Risk = risk, Costs = tradingCosts });
                var m = engineResult.Metrics;
                lines.Add(string.Format(CultureInfo.GetCultureInfo("fr-FR"),
                    "{0,-32} {1,-9} trades={2,4} réussite={3,5:P0} net={4,8:P1} PF={5,5:0.00} DD={6,6:P1} expo={7,5:P0}",
                    label, symbol, m.TradeCount, m.WinRate, m.TotalReturn, m.ProfitFactor, m.MaximumDrawdown, m.ExposureFraction));
            }
            catch (Exception exception) { lines.Add($"{label} {symbol}: {exception.Message}"); }
        }
        lines.Add("");
    }
    var robust = all.Where(r => r.IsRobust).ToList();
    lines.Add($"Stratégies robustes (≥ 20 trades, gagnantes après frais sur les 2 moitiés, PF ≥ 1,2) : {robust.Count}");
    lines.AddRange(robust.Select(StrategyLab.Format));
    await File.WriteAllLinesAsync(Path.Combine(laboOut, "labo.txt"), lines);
    await File.WriteAllTextAsync(Path.Combine(laboOut, "labo.json"), JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
    lines.ForEach(Console.WriteLine);
    return;
}

var outputDirectory = args.Length > 0
    ? Path.GetFullPath(args[0])
    : Path.Combine(Environment.CurrentDirectory, "research-output");
Directory.CreateDirectory(outputDirectory);

var products = args.Skip(1).Any()
    ? args.Skip(1).ToArray()
    : new[] { "BTC-EUR", "ETH-EUR", "SOL-EUR" };
var settings = new BacktestSettings
{
    InitialCapital = 10_000,
    GranularitySeconds = 3_600,
    WarmupBars = 100,
    Costs = TradingCosts.ConservativePaper,
    Risk = RiskSettings.Conservative
};
var runner = new BacktestEngine();
var results = new List<ProductResearchResult>();
var candlesByProduct = new Dictionary<string, IReadOnlyList<Candle>>(StringComparer.OrdinalIgnoreCase);

using var client = new BitvavoPublicClient();
foreach (var product in products)
{
    Console.WriteLine($"Téléchargement {product}…");
    var inputDirectory = Environment.GetEnvironmentVariable("GOLDENEYE24_RESEARCH_INPUT") ??
                         Environment.GetEnvironmentVariable("S24_RESEARCH_INPUT");
    var inputPath = inputDirectory is null
        ? null
        : Path.Combine(inputDirectory, product + ".json");
    var candles = inputPath is not null && File.Exists(inputPath)
        ? ReadBitvavoCandles(await File.ReadAllTextAsync(inputPath))
        : await client.GetCandlesAsync(product, 3_600, 1_440, CancellationToken.None);
    if (candles.Count < 900)
    {
        Console.WriteLine($"Ignoré : seulement {candles.Count} bougies.");
        continue;
    }
    candlesByProduct[product] = candles;

    var backtest = runner.Run(product, candles, settings);
    var walkForward = runner.RunWalkForward(product, candles, 3, 600, settings);
    var buyAndHold = BuyAndHold(candles, settings);
    results.Add(new ProductResearchResult(
        product,
        candles.Count,
        candles[0].UtcTime,
        candles[^1].UtcTime,
        buyAndHold,
        backtest,
        walkForward));
    Console.WriteLine(
        $"{product}: stratégie {backtest.Metrics.TotalReturn:P2}, " +
        $"buy & hold {buyAndHold:P2}, trades {backtest.Metrics.TradeCount}, " +
        $"walk-forward médian {walkForward.MedianValidationReturn:P2}");
}

var candidates = BuildCandidates(settings);
var trainingCandidates = new List<TrainingCandidateSummary>();
foreach (var candidate in candidates)
{
    var productMetrics = new List<CandidateProductMetrics>();
    foreach (var (product, candles) in candlesByProduct)
    {
        var split = (int)Math.Floor(candles.Count * 0.60);
        var run = runner.Run(
            product,
            candles,
            candidate.Settings,
            candidate.EntryRule,
            candidate.Settings.WarmupBars,
            split);
        productMetrics.Add(new CandidateProductMetrics(product, run.Metrics));
    }
    var tradeCount = productMetrics.Sum(item => item.Metrics.TradeCount);
    var meanReturn = productMetrics.Average(item => item.Metrics.TotalReturn);
    var meanDrawdown = productMetrics.Average(item => item.Metrics.MaximumDrawdown);
    var score = tradeCount < 12 ? double.NegativeInfinity : meanReturn - 0.25 * meanDrawdown;
    trainingCandidates.Add(new TrainingCandidateSummary(
        candidate.Name,
        candidate.Description,
        meanReturn,
        productMetrics.Min(item => item.Metrics.TotalReturn),
        meanDrawdown,
        tradeCount,
        score,
        productMetrics));
}

var selectedSummary = trainingCandidates
    .OrderByDescending(candidate => candidate.SelectionScore)
    .First();
var selectedDefinition = candidates.Single(candidate => candidate.Name == selectedSummary.Name);
var holdoutProducts = new List<CandidateProductMetrics>();
foreach (var (product, candles) in candlesByProduct)
{
    var split = (int)Math.Floor(candles.Count * 0.60);
    var run = runner.Run(
        product,
        candles,
        selectedDefinition.Settings,
        selectedDefinition.EntryRule,
        split,
        candles.Count);
    holdoutProducts.Add(new CandidateProductMetrics(product, run.Metrics));
}
var holdoutMean = holdoutProducts.Average(item => item.Metrics.TotalReturn);
var profitableHoldoutFraction = holdoutProducts.Count(item => item.Metrics.TotalReturn > 0) /
                                (double)Math.Max(1, holdoutProducts.Count);
var holdoutTrades = holdoutProducts.Sum(item => item.Metrics.TradeCount);
var extendedPaperEligible = holdoutMean > 0 &&
                            profitableHoldoutFraction >= 2d / 3 &&
                            holdoutTrades >= 30 &&
                            holdoutProducts.All(item => item.Metrics.MaximumDrawdown < 0.10);
var selection = new CandidateSelectionReport(
    "Les variantes sont classées exclusivement sur les 60 % initiaux. Une seule variante est ensuite évaluée sur les 40 % finaux.",
    trainingCandidates,
    selectedDefinition.Name,
    holdoutProducts,
    holdoutMean,
    profitableHoldoutFraction,
    holdoutTrades,
    extendedPaperEligible,
    false,
    extendedPaperEligible
        ? "Étape suivante autorisée : paper trading prolongé; le réel reste interdit."
        : "Avantage hors échantillon insuffisant : conserver la simulation et retravailler le signal.");
Console.WriteLine(
    $"Variante sélectionnée sur entraînement : {selection.SelectedCandidate}; " +
    $"validation finale moyenne {selection.HoldoutMeanReturn:P2}, " +
    $"{selection.HoldoutTradeCount} trades, passage paper prolongé = {selection.EligibleForExtendedPaperTest}.");

var report = new ResearchReport(
    "GoldenEye24 v1 Research",
    DateTimeOffset.UtcNow,
    "API publique Bitvavo, bougies 1 h",
    "Frais taker 0,25 % par côté et slippage 0,05 % par côté (hypothèses configurables)",
    "Recherche / simulation uniquement. Aucun ordre réel.",
    results,
    selection);
var options = new JsonSerializerOptions
{
    WriteIndented = true,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
};
var outputPath = Path.Combine(outputDirectory, "goldeneye24-research-results.json");
await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(report, options));
Console.WriteLine($"Résultats écrits dans {outputPath}");

static IReadOnlyList<Candle> ReadBitvavoCandles(string json)
{
    using var document = JsonDocument.Parse(json);
    var candles = new Dictionary<long, Candle>();
    foreach (var row in document.RootElement.EnumerateArray())
    {
        if (row.GetArrayLength() < 6 ||
            !AsLong(row[0], out var timestampMs) ||
            !AsDouble(row[1], out var open) ||
            !AsDouble(row[2], out var high) ||
            !AsDouble(row[3], out var low) ||
            !AsDouble(row[4], out var close) ||
            !AsDouble(row[5], out var volume)) continue;
        if (low <= 0 || high < low || open < low || open > high ||
            close < low || close > high || volume < 0) continue;
        candles[timestampMs / 1000] =
            new Candle(timestampMs / 1000, low, high, open, close, volume);
    }
    return candles.Values.OrderBy(candle => candle.UnixTime).ToList();
}

static bool AsDouble(JsonElement value, out double result)
{
    if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out result))
        return double.IsFinite(result);
    if (value.ValueKind == JsonValueKind.String && double.TryParse(
            value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result))
        return double.IsFinite(result);
    result = 0;
    return false;
}

static bool AsLong(JsonElement value, out long result)
{
    if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out result)) return true;
    if (value.ValueKind == JsonValueKind.String && long.TryParse(
            value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result)) return true;
    result = 0;
    return false;
}

static double BuyAndHold(IReadOnlyList<Candle> candles, BacktestSettings settings)
{
    var first = candles[Math.Min(settings.WarmupBars, candles.Count - 2)].Open;
    var last = candles[^1].Close;
    var entry = settings.Costs.BuyFill(first);
    var quantity = settings.InitialCapital / (entry * (1 + settings.Costs.TakerFeeRate));
    var exit = settings.Costs.SellFill(last);
    var proceeds = quantity * exit;
    proceeds -= settings.Costs.Fee(proceeds);
    return proceeds / settings.InitialCapital - 1;
}

static IReadOnlyList<CandidateDefinition> BuildCandidates(BacktestSettings baseline)
{
    BacktestSettings WithRisk(RiskSettings risk, int confirmations = 2) => baseline with
    {
        Risk = risk,
        SignalExitConfirmations = confirmations
    };
    var trendRisk = baseline.Risk with
    {
        StopLossFraction = 0.030,
        TakeProfitFraction = 0.090,
        TrailingStopFraction = 0.025,
        MaximumHoldingHours = 168
    };
    var balancedRisk = baseline.Risk with
    {
        StopLossFraction = 0.025,
        TakeProfitFraction = 0.075,
        TrailingStopFraction = 0.020,
        MaximumHoldingHours = 120
    };
    var breakoutRisk = baseline.Risk with
    {
        StopLossFraction = 0.030,
        TakeProfitFraction = 0.120,
        TrailingStopFraction = 0.030,
        MaximumHoldingHours = 168
    };
    return new[]
    {
        new CandidateDefinition(
            "BASELINE_V11",
            "Politique RC5 avec coûts et deux confirmations de sortie.",
            baseline,
            DecisionPolicy.IsBacktestEligible),
        new CandidateDefinition(
            "TREND_QUALITY",
            "Tendance haussière, qualité forte et momentum non extrême; ratio objectif/stop 3:1.",
            WithRisk(trendRisk, 3),
            result => result.IsValid && result.Signal == "HAUSSE" &&
                      result.Regime == "Haussier" && result.DataQuality >= 0.90 &&
                      result.DirectionalIndex >= 0.60 && result.Confidence >= 0.14 &&
                      result.Rsi is >= 48 and <= 73 && result.Change24h is >= -0.02 and <= 0.15 &&
                      result.QuoteVolume24h >= 500_000 && result.Risk != "Très élevé"),
        new CandidateDefinition(
            "TREND_BALANCED",
            "Filtre de tendance plus souple, stop 2,5 %, objectif 7,5 % et détention cinq jours.",
            WithRisk(balancedRisk, 2),
            result => result.IsValid && result.Signal == "HAUSSE" &&
                      result.Regime == "Haussier" && result.DataQuality >= 0.85 &&
                      result.DirectionalIndex >= 0.58 && result.Confidence >= 0.10 &&
                      result.Rsi is >= 45 and <= 72 && result.Change24h is >= -0.03 and <= 0.18 &&
                      result.QuoteVolume24h >= 500_000 && result.Risk != "Très élevé"),
        new CandidateDefinition(
            "TREND_PULLBACK",
            "Entrée sur reprise modérée en tendance haussière, sans RSI ni hausse 24 h excessifs.",
            WithRisk(balancedRisk, 3),
            result => result.IsValid && result.Signal == "HAUSSE" &&
                      result.Regime == "Haussier" && result.DataQuality >= 0.90 &&
                      result.DirectionalIndex is >= 0.57 and <= 0.67 &&
                      result.Rsi is >= 45 and <= 64 && result.Change24h is >= -0.04 and <= 0.10 &&
                      result.QuoteVolume24h >= 500_000 && result.Risk != "Très élevé"),
        new CandidateDefinition(
            "BREAKOUT_STRICT",
            "Momentum fort et confirmé, objectif quatre fois le stop, fréquence réduite.",
            WithRisk(breakoutRisk, 3),
            result => result.IsValid && result.Signal == "HAUSSE" &&
                      result.Regime == "Haussier" && result.DataQuality >= 0.90 &&
                      result.DirectionalIndex >= 0.64 && result.Confidence >= 0.18 &&
                      result.Rsi is >= 55 and <= 74 && result.Change24h is >= 0.01 and <= 0.14 &&
                      result.QuoteVolume24h >= 1_000_000 && result.Risk != "Très élevé")
    };
}

internal sealed record ProductResearchResult(
    string Product,
    int CandleCount,
    DateTimeOffset FirstCandleUtc,
    DateTimeOffset LastCandleUtc,
    double BuyAndHoldReturn,
    BacktestResult Strategy,
    WalkForwardResult WalkForward);

internal sealed record ResearchReport(
    string Version,
    DateTimeOffset GeneratedAtUtc,
    string DataSource,
    string CostAssumptions,
    string SafetyStatus,
    IReadOnlyList<ProductResearchResult> Products,
    CandidateSelectionReport CandidateSelection);

internal sealed record CandidateDefinition(
    string Name,
    string Description,
    BacktestSettings Settings,
    Func<AnalysisResult, bool> EntryRule);

internal sealed record CandidateProductMetrics(string Product, BacktestMetrics Metrics);

internal sealed record TrainingCandidateSummary(
    string Name,
    string Description,
    double MeanReturn,
    double WorstProductReturn,
    double MeanMaximumDrawdown,
    int TradeCount,
    double SelectionScore,
    IReadOnlyList<CandidateProductMetrics> Products);

internal sealed record CandidateSelectionReport(
    string Protocol,
    IReadOnlyList<TrainingCandidateSummary> TrainingCandidates,
    string SelectedCandidate,
    IReadOnlyList<CandidateProductMetrics> HoldoutProducts,
    double HoldoutMeanReturn,
    double ProfitableHoldoutFraction,
    int HoldoutTradeCount,
    bool EligibleForExtendedPaperTest,
    bool EligibleForLiveTrading,
    string Decision);
