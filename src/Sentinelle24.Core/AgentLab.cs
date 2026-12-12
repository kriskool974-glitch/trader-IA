using System.Globalization;

namespace Sentinelle24.Core;

/// <summary>Bilan d'un agent rejoué heure par heure sur un historique.</summary>
public sealed record AgentLabResult(
    string Agent,
    string Product,
    int BuyCalls,
    int SellCalls,
    double AfterBuy24h,
    double AfterSell24h,
    double Baseline24h,
    double AfterBuy4h,
    LabResult BuyOnly,
    LabResult LongShort)
{
    /// <summary>Avance de l'avis d'achat sur une heure prise au hasard (rendement 24 h, avant frais).</summary>
    public double BuyEdge => AfterBuy24h - Baseline24h;

    /// <summary>Avance de l'avis de vente (baisse après l'avis, comparée au hasard).</summary>
    public double SellEdge => Baseline24h - AfterSell24h;
}

/// <summary>
/// Banc d'essai des agents : chaque agent qu'on peut rejouer sur des bougies horaires donne son avis
/// à chaque clôture d'heure, avec seulement le passé. On mesure (1) ce que le prix a fait 4 h et 24 h
/// après ses avis, comparé à une heure prise au hasard, et (2) ce qu'aurait rapporté le suivre seul,
/// frais du comptant compris : entrée sur « achat », sortie sur « vente ».
/// Agents non rejouables (pas d'historique) : carnet d'ordres, actualité, analyste IA, consensus complet.
/// </summary>
public static class AgentLab
{
    public const int History = 240;

    public static IReadOnlyList<string> TestedAgents { get; } = new[]
    {
        AgentCouncil.TrendAgent, AgentCouncil.OscillatorAgent, AgentCouncil.BreakoutAgent,
        AgentCouncil.DeepTrendAgent, AgentCouncil.MonitorAgent, AgentCouncil.MarketAgent,
        AgentCouncil.ConsensusAgent + " (variation 24 h)", AgentCouncil.FearGreedAgent, AgentCouncil.FundingAgent
    };

    /// <summary>Rejoue tous les agents sur les marchés donnés (bougies horaires alignées sur l'heure).</summary>
    /// <param name="fearGreed">Indice peur/avidité journalier (alternative.me), même valeur pour toutes les cryptos.</param>
    /// <param name="funding">Taux de financement par marché (Binance, toutes les 8 h).</param>
    public static IReadOnlyList<AgentLabResult> Run(IReadOnlyDictionary<string, IReadOnlyList<Candle>> hourlyByProduct, LabCosts costs,
        IReadOnlyList<TimedValue>? fearGreed = null, IReadOnlyDictionary<string, IReadOnlyList<TimedValue>>? funding = null)
    {
        // Part des marchés en hausse sur 24 h, heure par heure (pour l'agent marché global).
        var closeAt = hourlyByProduct.ToDictionary(pair => pair.Key,
            pair => pair.Value.GroupBy(c => c.UnixTime / 3600 * 3600).ToDictionary(g => g.Key, g => g.Last().Close));
        double? Breadth(long time)
        {
            var up = 0;
            var known = 0;
            foreach (var closes in closeAt.Values)
            {
                if (!closes.TryGetValue(time, out var now) || !closes.TryGetValue(time - 86_400, out var before) || before <= 0) continue;
                known++;
                if (now > before) up++;
            }
            return known < 3 ? null : up / (double)known;
        }

        var results = new List<AgentLabResult>();
        foreach (var (product, candles) in hourlyByProduct)
        {
            if (candles.Count < History + 48) continue;
            var closes = candles.Select(c => c.Close).ToArray();
            var monitor = new MarketMoveMonitor(new MarketMoveSettings(TimeSpan.FromHours(3)));
            var stances = TestedAgents.ToDictionary(agent => agent, _ => new int[candles.Count]);
            var dailyCloses = new List<double>();
            var currentDay = candles[0].UnixTime / 86_400;
            for (var i = 0; i < candles.Count; i++)
            {
                var day = candles[i].UnixTime / 86_400;
                if (day != currentDay)
                {
                    dailyCloses.Add(closes[i - 1]);
                    currentDay = day;
                }
                monitor.Observe(product, closes[i], candles[i].UtcTime);
                if (i < History) continue;
                var recent = new ArraySegment<double>(closes, i - History + 1, History);
                var change24h = i >= 24 && closes[i - 24] > 0 ? closes[i] / closes[i - 24] - 1 : 0;
                // Seulement des valeurs déjà publiées à cette heure-là (jamais le futur).
                var at = candles[i].UnixTime + 3600;
                var context = new AgentContext(product, recent, null, null, null, monitor.Events, change24h,
                    MarketBreadth: Breadth(candles[i].UnixTime / 3600 * 3600),
                    DailyCloses: dailyCloses.Append(closes[i]).ToList(),
                    FearGreed: CrowdSources.ValueAt(fearGreed, at, 2 * 86_400),
                    FundingRate: CrowdSources.ValueAt(funding is not null && funding.TryGetValue(product, out var rates) ? rates : null, at, 86_400));
                Set(AgentCouncil.TrendAgent, AgentCouncil.Trend(context));
                Set(AgentCouncil.OscillatorAgent, AgentCouncil.Oscillator(context));
                Set(AgentCouncil.BreakoutAgent, AgentCouncil.Breakout(context));
                Set(AgentCouncil.DeepTrendAgent, AgentCouncil.DeepTrend(context));
                Set(AgentCouncil.MonitorAgent, AgentCouncil.Monitor(context));
                Set(AgentCouncil.MarketAgent, AgentCouncil.Market(context));
                Set(AgentCouncil.ConsensusAgent + " (variation 24 h)", AgentCouncil.Consensus(context));
                Set(AgentCouncil.FearGreedAgent, AgentCouncil.FearGreed(context));
                Set(AgentCouncil.FundingAgent, AgentCouncil.Funding(context));

                void Set(string agent, AgentOpinion opinion) =>
                    stances[agent][i] = opinion.Abstains ? 0 : opinion.Stance switch
                    {
                        AgentStance.Buy => 1,
                        AgentStance.Sell => -1,
                        _ => 0
                    };
            }

            var baseline = ForwardAverage(closes, Enumerable.Range(History, candles.Count - History), 24);
            foreach (var agent in TestedAgents)
            {
                var stance = stances[agent];
                var buys = Enumerable.Range(0, candles.Count).Where(i => stance[i] == 1).ToList();
                var sells = Enumerable.Range(0, candles.Count).Where(i => stance[i] == -1).ToList();
                results.Add(new AgentLabResult(agent, product, buys.Count, sells.Count,
                    ForwardAverage(closes, buys, 24), ForwardAverage(closes, sells, 24), baseline,
                    ForwardAverage(closes, buys, 4),
                    StrategyLab.Simulate($"{agent} achat seul", product, candles, Hold(stance, false), costs),
                    StrategyLab.Simulate($"{agent} achat+vente", product, candles, Hold(stance, true), costs)));
            }
        }
        return results;
    }

    /// <summary>
    /// Suivre l'agent : on entre sur son avis d'achat (ou de vente si permis) et on garde la position
    /// tant qu'il ne dit pas le contraire (un avis neutre ne fait pas sortir).
    /// </summary>
    public static int[] Hold(int[] stance, bool allowShort)
    {
        var wanted = new int[stance.Length];
        var side = 0;
        for (var i = 0; i < stance.Length; i++)
        {
            if (stance[i] == 1) side = 1;
            else if (stance[i] == -1) side = allowShort ? -1 : 0;
            wanted[i] = side;
        }
        return wanted;
    }

    private static double ForwardAverage(double[] closes, IEnumerable<int> indexes, int hours)
    {
        double sum = 0;
        var count = 0;
        foreach (var i in indexes)
        {
            if (i + hours >= closes.Length || closes[i] <= 0) continue;
            sum += closes[i + hours] / closes[i] - 1;
            count++;
        }
        return count == 0 ? double.NaN : sum / count;
    }

    public static string Format(AgentLabResult r) => string.Format(CultureInfo.GetCultureInfo("fr-FR"),
        "{0,-36} {1,-9} achats={2,6} ventes={3,6} 24h après achat={4,7:+0.00%;-0.00%} hasard={5,7:+0.00%;-0.00%} " +
        "avance achat={6,7:+0.00%;-0.00%} avance vente={7,7:+0.00%;-0.00%} | suivre achat seul: trades={8,4} net={9,8:P1} PF={10,5:0.00} " +
        "| achat+vente: trades={11,4} net={12,8:P1}",
        r.Agent, r.Product, r.BuyCalls, r.SellCalls, r.AfterBuy24h, r.Baseline24h, r.BuyEdge, r.SellEdge,
        r.BuyOnly.Trades, r.BuyOnly.NetReturn, r.BuyOnly.ProfitFactor, r.LongShort.Trades, r.LongShort.NetReturn);
}
