using Sentinelle24.Core;

/// <summary>Trader AI V2 : règle « détention filtrée par la tendance » en bougies de 6 h, branchée sur l'agent trader.</summary>
static class TrendHoldTests
{
    const long Step = TrendHold.GranularitySeconds;

    static List<Candle> Series(int count, Func<int, double> price, long start = 1_700_006_400)
    {
        var start6h = start - start % Step;
        return Enumerable.Range(0, count).Select(i =>
        {
            var close = price(i);
            var open = i == 0 ? close : price(i - 1);
            return new Candle(start6h + i * Step, Math.Min(open, close) * 0.999, Math.Max(open, close) * 1.001, open, close, 10);
        }).ToList();
    }

    static DateTimeOffset After(List<Candle> candles) => DateTimeOffset.FromUnixTimeSeconds(candles[^1].UnixTime + Step);

    static AgentVerdict Verdict(string product, TrendHoldState? hold) =>
        AgentCouncil.Evaluate(new AgentContext(product, Array.Empty<double>(), null, null, null,
            Array.Empty<MarketMoveEvent>(), 0, TrendHold: hold));

    public static void Run(Action<bool, string> check)
    {
        // Hausse régulière puis forte baisse sur les 80 dernières bougies.
        var rising = Series(800, i => 20_000 * Math.Pow(1.002, i));
        var falling = Series(800, i => i < 720 ? 20_000 * Math.Pow(1.002, i) : 20_000 * Math.Pow(1.002, 720) * Math.Pow(0.99, i - 720));

        check(TrendHold.Evaluate("BTC-EUR", rising.Take(100).ToList(), After(rising)) is null,
            "V2 6 h : trop peu de bougies → pas d'avis");
        var up = TrendHold.Evaluate("BTC-EUR", rising, After(rising));
        check(up is { InMarket: true } && up.Close > up.Sma, "V2 6 h : hausse au-dessus de la moyenne → investi");
        var down = TrendHold.Evaluate("BTC-EUR", falling, After(falling));
        check(down is { InMarket: false } && down.Close < down.Sma, "V2 6 h : tendance cassée → hors marché");

        // La bougie en cours (pas encore close) est ignorée : un krach en cours ne change pas la décision.
        var withOpen = rising.Append(new Candle(rising[^1].UnixTime + Step, 1, 50_000, 40_000, 1, 1)).ToList();
        var ignored = TrendHold.Evaluate("BTC-EUR", withOpen, After(rising).AddHours(1));
        check(ignored is { InMarket: true } && ignored.Close == up!.Close, "V2 6 h : bougie en cours ignorée (aucune donnée future)");

        check(TrendHold.IsValidated("btc-eur") && TrendHold.IsValidated("ETH-EUR") && !TrendHold.IsValidated("XRP-EUR"),
            "V2 6 h : seulement BTC et ETH (règle perdante sur XRP)");

        var book = new LeveragedPaperBook("Agents IA", 1_000);
        var now = After(rising);
        var buy = AgentTrader.Decide(Verdict("BTC-EUR", up), "BTC-EUR", book, AgentTraderSettings.Active, now, null);
        check(buy is { Side: TradeSide.Long, Close: false } && buy.Reason.StartsWith(AgentCouncil.TrendHoldPrefix),
            "V2 6 h : agent trader achète BTC quand la règle dit investi");
        var noShort = AgentTrader.Decide(Verdict("BTC-EUR", down), "BTC-EUR", book, AgentTraderSettings.Active, now, null);
        check(noShort is null, "V2 6 h : jamais de vente à découvert sur crypto");
        var xrp = AgentTrader.Decide(Verdict("XRP-EUR", null), "XRP-EUR", book, AgentTraderSettings.Active, now, null);
        check(xrp is null, "V2 6 h : aucun achat sur un marché non validé");
        var notLoaded = AgentTrader.Decide(Verdict("BTC-EUR", null), "BTC-EUR", book, AgentTraderSettings.Active, now, null);
        check(notLoaded is null, "V2 6 h : rien tant que l'historique 6 h n'est pas chargé");

        var opened = book.TryOpen("BTC-EUR", TradeSide.Long, 250, 1, 30_000, 30_010, 0, 0, now.AddDays(-3), "Agents IA", out var position, out _);
        check(opened && position is { StopPrice: 0, TargetPrice: 0, Leverage: 1 }, "V2 6 h : position x1 sans objectif ni stop acceptée");
        var keep = AgentTrader.Decide(Verdict("BTC-EUR", up), "BTC-EUR", book, AgentTraderSettings.Active, now, null);
        check(keep is null, "V2 6 h : tendance intacte → on garde");
        var exit = AgentTrader.Decide(Verdict("BTC-EUR", down), "BTC-EUR", book, AgentTraderSettings.Active, now, null);
        check(exit is { Close: true } && exit.PositionId == position!.Id, "V2 6 h : tendance cassée → sortie");
        var wait = AgentTrader.Decide(Verdict("BTC-EUR", null), "BTC-EUR", book, AgentTraderSettings.Active, now, null);
        check(wait is null, "V2 6 h : pas de sortie sur la moyenne journalière avant le chargement 6 h");
    }
}
