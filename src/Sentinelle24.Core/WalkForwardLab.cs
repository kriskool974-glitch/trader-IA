using System.Globalization;

namespace Sentinelle24.Core;

/// <summary>Verdict honnête d'une validation hors échantillon (jamais une promesse de gain).</summary>
public enum WalkForwardVerdict
{
    /// <summary>Moins de 30 trades hors échantillon : impossible de conclure, quel que soit le résultat.</summary>
    NonConcluant,
    /// <summary>Perd de l'argent hors échantillon, frais compris.</summary>
    Perdant,
    /// <summary>Gagne, mais instable d'une tranche à l'autre ou moins bien que la simple détention.</summary>
    Fragile,
    /// <summary>Gagne, plus que la simple détention, de façon assez régulière : à confirmer en argent fictif.</summary>
    PrometteurAConfirmer,
}

/// <summary>Une variante de stratégie (un jeu de paramètres) : position voulue (investi ou non) à la clôture de chaque bougie.</summary>
public sealed record StrategyVariant(string Parameters, Func<IReadOnlyList<Candle>, bool[]> Rule);

/// <summary>Famille de stratégies dont les paramètres sont choisis sur le passé seulement.</summary>
public sealed record StrategyFamily(string Name, IReadOnlyList<StrategyVariant> Variants);

/// <summary>Une tranche jamais vue : paramètres choisis sur tout le passé, puis appliqués sans les revoir.</summary>
public sealed record WalkForwardSlice(
    int Number,
    DateTimeOffset TrainingStartUtc,
    DateTimeOffset TestStartUtc,
    DateTimeOffset TestEndUtc,
    string ChosenParameters,
    double NetReturn,
    double HoldReturn,
    int Trades);

/// <summary>Résultat hors échantillon d'une validation walk-forward ancrée.</summary>
public sealed record AnchoredWalkForwardResult(
    string Strategy,
    string Product,
    string Timeframe,
    string Execution,
    DateTimeOffset OutOfSampleStartUtc,
    DateTimeOffset OutOfSampleEndUtc,
    IReadOnlyList<WalkForwardSlice> Slices,
    int Trades,
    double NetReturn,
    double MaximumDrawdown,
    double Exposure,
    double HoldReturn,
    double HoldMaximumDrawdown,
    double PositiveSliceFraction,
    int MissedEntries,
    WalkForwardVerdict Verdict)
{
    public double ExcessOverHold => NetReturn - HoldReturn;
}

/// <summary>
/// Validation walk-forward ANCRÉE, au comptant (achat seul, comme en réel sur Coinbase) :
/// 1. l'historique est coupé en une période d'apprentissage initiale puis N tranches de test ;
/// 2. avant chaque tranche, on choisit les paramètres sur TOUT le passé disponible (début fixe = ancré),
///    sans jamais regarder la tranche ;
/// 3. on applique ces paramètres à la tranche, sans les revoir ; le signal est calculé à la clôture
///    et exécuté à l'ouverture de la bougie suivante (aucune lecture du futur) ;
/// 4. seules les tranches de test comptent dans le résultat, comparé à la simple détention sur la même période.
/// Verdicts : NON_CONCLUANT (&lt; 30 trades hors échantillon), PERDANT, FRAGILE, PROMETTEUR_A_CONFIRMER.
/// </summary>
public static class WalkForwardLab
{
    public const int MinimumOutOfSampleTrades = 30;
    public const double DefaultInitialTrainingFraction = 0.4;
    public const int DefaultSlices = 5;

    public static string Label(this WalkForwardVerdict verdict) => verdict switch
    {
        WalkForwardVerdict.NonConcluant => "NON_CONCLUANT",
        WalkForwardVerdict.Perdant => "PERDANT",
        WalkForwardVerdict.Fragile => "FRAGILE",
        _ => "PROMETTEUR_A_CONFIRMER",
    };

    /// <summary>Règle de verdict, fixée à l'avance et identique pour toutes les stratégies.</summary>
    public static WalkForwardVerdict Judge(int trades, double netReturn, double holdReturn, double positiveSliceFraction)
    {
        if (trades < MinimumOutOfSampleTrades) return WalkForwardVerdict.NonConcluant;
        if (netReturn <= 0) return WalkForwardVerdict.Perdant;
        if (netReturn < holdReturn || positiveSliceFraction < 0.5) return WalkForwardVerdict.Fragile;
        return WalkForwardVerdict.PrometteurAConfirmer;
    }

    // ---------------------------------------------------------------- règles (causales : bougie i = passé jusqu'à i inclus)

    public static double[] Sma(IReadOnlyList<double> values, int period)
    {
        var result = new double[values.Count];
        var sum = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            sum += values[i];
            if (i >= period) sum -= values[i - period];
            result[i] = i >= period - 1 ? sum / period : double.NaN;
        }
        return result;
    }

    /// <summary>
    /// Détention filtrée par la tendance : investi quand la clôture est au-dessus de la SMA,
    /// hors marché sinon. Hystérésis h : on entre au-dessus de SMA × (1 + h), on sort sous SMA × (1 − h).
    /// Aucun stop. Peu de trades : c'est une détention « avec un interrupteur », pas du trading actif.
    /// </summary>
    public static bool[] TrendFilteredHold(IReadOnlyList<Candle> candles, int smaPeriod, double hysteresis)
    {
        var closes = candles.Select(c => c.Close).ToArray();
        var sma = Sma(closes, smaPeriod);
        var wanted = new bool[candles.Count];
        for (var i = smaPeriod - 1; i < candles.Count; i++)
        {
            var held = i > 0 && wanted[i - 1];
            wanted[i] = held ? closes[i] >= sma[i] * (1 - hysteresis) : closes[i] > sma[i] * (1 + hysteresis);
        }
        return wanted;
    }

    /// <summary>
    /// Cassure avec filtre de régime : entrée quand la clôture dépasse le plus haut des <paramref name="entryBars"/>
    /// bougies précédentes ET que la clôture est au-dessus de la SMA <paramref name="regimeSma"/> ;
    /// sortie sous le plus bas des <paramref name="exitBars"/> bougies précédentes ou sous la SMA.
    /// </summary>
    public static bool[] RegimeBreakout(IReadOnlyList<Candle> candles, int entryBars, int exitBars, int regimeSma)
    {
        var closes = candles.Select(c => c.Close).ToArray();
        var sma = Sma(closes, regimeSma);
        var wanted = new bool[candles.Count];
        var start = Math.Max(regimeSma - 1, Math.Max(entryBars, exitBars));
        for (var i = start; i < candles.Count; i++)
        {
            var high = double.MinValue;
            for (var k = i - entryBars; k < i; k++) high = Math.Max(high, candles[k].High);
            var low = double.MaxValue;
            for (var k = i - exitBars; k < i; k++) low = Math.Min(low, candles[k].Low);
            wanted[i] = wanted[i - 1]
                ? closes[i] > low && closes[i] > sma[i]
                : closes[i] > high && closes[i] > sma[i];
        }
        return wanted;
    }

    /// <summary>Familles comparées : la nouvelle stratégie, la cassure filtrée et les règles déjà présentes dans trader-IA.</summary>
    public static IReadOnlyList<StrategyFamily> DefaultFamilies { get; } = new[]
    {
        new StrategyFamily("Détention filtrée par la tendance (SMA)", new[]
        {
            new StrategyVariant("SMA 100, hystérésis 0 %", c => TrendFilteredHold(c, 100, 0)),
            new StrategyVariant("SMA 100, hystérésis 2 %", c => TrendFilteredHold(c, 100, 0.02)),
            new StrategyVariant("SMA 200, hystérésis 0 %", c => TrendFilteredHold(c, 200, 0)),
            new StrategyVariant("SMA 200, hystérésis 2 %", c => TrendFilteredHold(c, 200, 0.02)),
        }),
        new StrategyFamily("Cassure + filtre de régime SMA 200", new[]
        {
            new StrategyVariant("cassure 20 / sortie 10", c => RegimeBreakout(c, 20, 10, 200)),
            new StrategyVariant("cassure 55 / sortie 20", c => RegimeBreakout(c, 55, 20, 200)),
        }),
        // Règle de l'« agent tendance de fond » (EMA courte/longue, achat seul). En bougies d'un jour avec 20/50,
        // c'est exactement l'agent que suit l'agent trader depuis la 2.9.10.
        new StrategyFamily("Agent tendance de fond (EMA, achat seul)", new[]
        {
            new StrategyVariant("EMA 10/30", c => Long(StrategyLab.DailyTrendRule(c, false, 10, 30))),
            new StrategyVariant("EMA 20/50", c => Long(StrategyLab.DailyTrendRule(c, false, 20, 50))),
            new StrategyVariant("EMA 30/100", c => Long(StrategyLab.DailyTrendRule(c, false, 30, 100))),
        }),
        new StrategyFamily("Labo : tendance EMA 50/200", new[] { new StrategyVariant("fixe", c => StrategyLab.TrendRule(c)) }),
        new StrategyFamily("Labo : rebond RSI en tendance", new[] { new StrategyVariant("fixe", c => StrategyLab.PullbackRule(c)) }),
        new StrategyFamily("Labo : cassure 48 bougies", new[] { new StrategyVariant("fixe", c => StrategyLab.BreakoutRule(c)) }),
    };

    private static bool[] Long(int[] wanted) => wanted.Select(w => w > 0).ToArray();

    // ---------------------------------------------------------------- simulation au comptant

    private sealed record Run(double[] Equity, int Trades, int Exposed, int MissedEntries);

    /// <summary>
    /// Choix des réglages comme dans la validation ancrée, mais pour l'usage en direct : la variante de la famille
    /// au meilleur rendement net (frais compris) sur [warmup, fin) ; égalité = la première variante. Renvoie −1 si trop court.
    /// </summary>
    public static int ChooseVariant(StrategyFamily family, IReadOnlyList<Candle> candles, LabCosts costs, int warmup = 210)
    {
        if (family.Variants.Count == 0 || candles.Count - warmup < 50) return -1;
        var best = -1;
        var bestReturn = double.NegativeInfinity;
        for (var v = 0; v < family.Variants.Count; v++)
        {
            var signal = family.Variants[v].Rule(candles);
            var decision = Enumerable.Range(0, candles.Count).Select(i => i > 0 && signal[i - 1]).ToArray();
            var run = Simulate(candles, decision, warmup, candles.Count, costs, false);
            if (run.Equity[^1] > bestReturn + 1e-12) { bestReturn = run.Equity[^1]; best = v; }
        }
        return best;
    }

    /// <summary>
    /// Rejoue les bougies [start, end) : investedWanted[i] est la décision prise à la clôture de i − 1,
    /// exécutée à l'ouverture de i. Achat au marché (frais preneur + glissement) ou ordre limite au prix de
    /// la clôture précédente (frais maker, rempli seulement si le prix y redescend pendant la bougie, sinon
    /// on réessaie à la bougie suivante ; il faut que le prix passe sous la limite d'un glissement, pour tenir compte
    /// de la file d'attente). Vente toujours au marché. Position ouverte fermée à la dernière clôture.
    /// </summary>
    private static Run Simulate(IReadOnlyList<Candle> candles, bool[] decision, int start, int end, LabCosts costs, bool limitEntry)
    {
        var equity = new double[end - start];
        var cash = 1.0;
        var invested = false;
        var entryPrice = 0.0;
        var trades = 0;
        var exposed = 0;
        var missed = 0;
        for (var i = start; i < end; i++)
        {
            var bar = candles[i];
            var want = decision[i];
            if (invested && !want)
            {
                cash *= bar.Open * (1 - costs.SlippageRate) / entryPrice * (1 - costs.ExitRate);
                invested = false;
                trades++;
            }
            else if (!invested && want)
            {
                if (!limitEntry)
                {
                    entryPrice = bar.Open * (1 + costs.SlippageRate);
                    cash *= 1 - costs.EntryRate;
                    invested = true;
                }
                else
                {
                    var limit = i > 0 ? candles[i - 1].Close : bar.Open;
                    // File d'attente : on ne compte l'ordre rempli que si le prix passe franchement sous la limite.
                    if (bar.Low <= limit * (1 - costs.SlippageRate))
                    {
                        entryPrice = Math.Min(bar.Open, limit);
                        cash *= 1 - LabCosts.MakerEntry.EntryRate;
                        invested = true;
                    }
                    else missed++;
                }
            }
            if (invested) exposed++;
            equity[i - start] = invested ? cash * bar.Close / entryPrice : cash;
        }
        if (invested)
        {
            cash *= candles[end - 1].Close * (1 - costs.SlippageRate) / entryPrice * (1 - costs.ExitRate);
            equity[^1] = cash;
            trades++;
        }
        return new Run(equity, trades, exposed, missed);
    }

    private static double MaxDrawdown(IEnumerable<double> curve)
    {
        var peak = 1.0;
        var worst = 0.0;
        foreach (var value in curve)
        {
            peak = Math.Max(peak, value);
            worst = Math.Max(worst, 1 - value / peak);
        }
        return worst;
    }

    /// <summary>Simple détention sur [start, end) : achat à l'ouverture de start, vente à la dernière clôture, frais du comptant.</summary>
    public static (double NetReturn, double MaximumDrawdown) BuyAndHold(IReadOnlyList<Candle> candles, int start, int end, LabCosts costs)
    {
        var decision = Enumerable.Repeat(true, candles.Count).ToArray();
        var run = Simulate(candles, decision, start, end, costs, false);
        return (run.Equity[^1] - 1, MaxDrawdown(run.Equity));
    }

    /// <summary>Indice de la première bougie de chaque tranche de test, puis la fin.</summary>
    public static int[] SliceBounds(int count, double initialTrainingFraction, int slices)
    {
        if (slices < 2) throw new ArgumentOutOfRangeException(nameof(slices));
        if (initialTrainingFraction is <= 0 or >= 1) throw new ArgumentOutOfRangeException(nameof(initialTrainingFraction));
        var first = (int)(count * initialTrainingFraction);
        var size = (count - first) / slices;
        if (size < 10) throw new ArgumentException("Historique insuffisant pour la validation walk-forward ancrée.");
        return Enumerable.Range(0, slices).Select(k => first + k * size).Append(count).ToArray();
    }

    /// <summary>
    /// Validation walk-forward ancrée d'une famille. <paramref name="warmup"/> bougies sont laissées aux moyennes
    /// avant le début de l'apprentissage ; le choix se fait sur le rendement net (frais compris) de [warmup, début de tranche).
    /// </summary>
    public static AnchoredWalkForwardResult Validate(
        StrategyFamily family, string product, string timeframe, IReadOnlyList<Candle> candles, LabCosts costs,
        bool limitEntry = false, double initialTrainingFraction = DefaultInitialTrainingFraction, int slices = DefaultSlices,
        int warmup = 210)
    {
        if (family.Variants.Count == 0) throw new ArgumentException("Famille vide.", nameof(family));
        var bounds = SliceBounds(candles.Count, initialTrainingFraction, slices);
        if (bounds[0] - warmup < 50) throw new ArgumentException("Période d'apprentissage trop courte.");
        // Signal de chaque variante, calculé une fois : la valeur en i ne dépend que des bougies ≤ i.
        var signals = family.Variants.Select(v => v.Rule(candles)).ToArray();
        bool[] Shifted(bool[] signal) => Enumerable.Range(0, candles.Count).Select(i => i > 0 && signal[i - 1]).ToArray();
        var decisions = signals.Select(Shifted).ToArray();

        var oosDecision = new bool[candles.Count];
        var chosen = new int[slices];
        for (var s = 0; s < slices; s++)
        {
            var testStart = bounds[s];
            // Choix sur le passé uniquement : [warmup, testStart). Égalité : la première variante (ordre fixé à l'avance).
            var best = 0;
            var bestReturn = double.NegativeInfinity;
            for (var v = 0; v < decisions.Length; v++)
            {
                var train = Simulate(candles, decisions[v], warmup, testStart, costs, limitEntry);
                if (train.Equity[^1] > bestReturn + 1e-12) { bestReturn = train.Equity[^1]; best = v; }
            }
            chosen[s] = best;
            for (var i = testStart; i < bounds[s + 1]; i++) oosDecision[i] = decisions[best][i];
        }

        var oosStart = bounds[0];
        var run = Simulate(candles, oosDecision, oosStart, candles.Count, costs, limitEntry);
        var hold = BuyAndHold(candles, oosStart, candles.Count, costs);
        var holdCurve = Simulate(candles, Enumerable.Repeat(true, candles.Count).ToArray(), oosStart, candles.Count, costs, false).Equity;
        var sliceResults = new List<WalkForwardSlice>();
        for (var s = 0; s < slices; s++)
        {
            var from = bounds[s] - oosStart;
            var to = bounds[s + 1] - oosStart - 1;
            var before = from == 0 ? 1.0 : run.Equity[from - 1];
            var holdBefore = from == 0 ? 1.0 : holdCurve[from - 1];
            var sliceRun = Simulate(candles, oosDecision, bounds[s], bounds[s + 1], costs, limitEntry);
            sliceResults.Add(new WalkForwardSlice(
                s + 1, candles[warmup].UtcTime, candles[bounds[s]].UtcTime, candles[bounds[s + 1] - 1].UtcTime,
                family.Variants[chosen[s]].Parameters,
                run.Equity[to] / before - 1,
                holdCurve[to] / holdBefore - 1,
                sliceRun.Trades));
        }
        var positive = sliceResults.Count(r => r.NetReturn > 0) / (double)slices;
        var net = run.Equity[^1] - 1;
        return new AnchoredWalkForwardResult(
            family.Name, product, timeframe, limitEntry ? "achat limite (maker)" : "achat au marché",
            candles[oosStart].UtcTime, candles[^1].UtcTime, sliceResults, run.Trades, net, MaxDrawdown(run.Equity),
            run.Exposed / (double)(candles.Count - oosStart), hold.NetReturn, hold.MaximumDrawdown, positive, run.MissedEntries,
            Judge(run.Trades, net, hold.NetReturn, positive));
    }

    /// <summary>Garde la dernière portion continue (trou de plus de <paramref name="maxGapSeconds"/> = marché fermé ou retiré).</summary>
    public static IReadOnlyList<Candle> LastContiguousSegment(IReadOnlyList<Candle> candles, long maxGapSeconds)
    {
        var start = 0;
        for (var i = 1; i < candles.Count; i++)
            if (candles[i].UnixTime - candles[i - 1].UnixTime > maxGapSeconds) start = i;
        return start == 0 ? candles : candles.Skip(start).ToList();
    }

    public static string Format(AnchoredWalkForwardResult r) => string.Format(CultureInfo.GetCultureInfo("fr-FR"),
        "{0,-42} {1,-8} {2,-4} {3,-21} hors échantillon {4:yyyy-MM-dd}→{5:yyyy-MM-dd} trades={6,4} net={7,8:P1} DD={8,6:P1} " +
        "expo={9,5:P0} | détention net={10,8:P1} DD={11,6:P1} | écart={12,8:P1} tranches gagnantes={13,4:P0} attente limite={14,4} => {15}  [{16}]",
        r.Strategy, r.Product, r.Timeframe, r.Execution, r.OutOfSampleStartUtc, r.OutOfSampleEndUtc, r.Trades, r.NetReturn,
        r.MaximumDrawdown, r.Exposure, r.HoldReturn, r.HoldMaximumDrawdown, r.ExcessOverHold, r.PositiveSliceFraction,
        r.MissedEntries, r.Verdict.Label(), string.Join(" | ", r.Slices.Select(s => s.ChosenParameters)));
}
