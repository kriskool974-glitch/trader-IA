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

        RunVeto(check);
    }

    static LlmCouncilVerdict Council(DateTimeOffset at, params AgentStance[] votes) =>
        LlmCouncilVote.Combine("BTC-EUR", votes.Select((vote, i) => (
            (LlmProvider)((int)LlmProvider.Gemini + i), $"IA {i}", "m",
            (LlmAdvice?)new LlmAdvice("BTC-EUR", vote, 0.8, "test", Array.Empty<string>(), "", at, "m"), "")).ToList(), at);

    /// <summary>Veto des IA en observation : il note, il ne bloque rien.</summary>
    static void RunVeto(Action<bool, string> check)
    {
        var t0 = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        check(AiVetoJournal.WouldVeto(Council(t0, AgentStance.Sell, AgentStance.Sell)) &&
              !AiVetoJournal.WouldVeto(Council(t0, AgentStance.Sell, AgentStance.Buy)) &&
              !AiVetoJournal.WouldVeto(Council(t0, AgentStance.Buy, AgentStance.Buy)) &&
              !AiVetoJournal.WouldVeto(Council(t0, AgentStance.Sell, AgentStance.Neutral)),
            "Veto IA : seulement une majorité claire pour vendre (désaccord ou égalité = pas de veto)");

        var journal = new AiVetoJournal();
        var vetoed = journal.RecordEntry("BTC-EUR", t0, 50_000, Council(t0, AgentStance.Sell, AgentStance.Sell));
        var pending = journal.RecordEntry("ETH-EUR", t0, 2_000, null);
        check(vetoed.Advice == ShadowVetoAdvice.Veto && pending.Advice == ShadowVetoAdvice.Pending &&
              journal.PendingProducts.SequenceEqual(new[] { "ETH-EUR" }),
            "Veto IA : avis noté à l'achat, ou en attente s'il n'y en a pas");
        var early = journal.ResolveAdvice("ETH-EUR", null, t0.AddMinutes(10));
        var later = journal.ResolveAdvice("ETH-EUR", Council(t0.AddMinutes(12), AgentStance.Buy, AgentStance.Neutral), t0.AddMinutes(12));
        check(early.Count == 0 && later is [{ Advice: ShadowVetoAdvice.NoVeto }], "Veto IA : l'avis arrivé après l'achat est rattaché");
        var lateJournal = new AiVetoJournal();
        lateJournal.RecordEntry("BTC-EUR", t0, 1, null);
        check(lateJournal.ResolveAdvice("BTC-EUR", null, t0.AddMinutes(31)) is [{ Advice: ShadowVetoAdvice.NoAdvice }],
            "Veto IA : sans avis en 30 min, l'achat n'est pas compté");

        var trades = new[]
        {
            new LeveragedTrade("BTC-EUR", TradeSide.Long, 1, 250, 50_000, 45_000, -26, LeveragedExitReason.AgentDecision, t0, t0.AddDays(3), "Agents IA"),
            new LeveragedTrade("ETH-EUR", TradeSide.Long, 1, 250, 2_000, 2_400, 48, LeveragedExitReason.AgentDecision, t0, t0.AddDays(9), "Agents IA"),
        };
        var done = journal.Reconcile(trades);
        var summary = journal.Summary();
        check(done.Count == 2 && journal.Reconcile(trades).Count == 0 &&
              summary is { Entries: 2, Vetoes: 1, ClosedVetoes: 1, VetoesThatAvoidedLoss: 1 } &&
              Math.Abs(summary.LossAvoided - 26) < 1e-9 && summary.GainMissed == 0 && summary.NetEffect > 0 &&
              journal.Describe().Contains("perte évitée", StringComparison.Ordinal),
            "Veto IA : résultat réel rattaché, bilan perte évitée / gain raté");
        var copy = new AiVetoJournal();
        copy.Import(journal.Export());
        check(copy.Summary() == summary, "Veto IA : le journal se sauvegarde et se relit");

        var english = LlmAnalystPrompt.Parse("BTC-EUR", "{\"avis\":\"ACHAT\",\"confidence\":72,\"resume\":\"ok\"}", t0, "m");
        check(english is { Stance: AgentStance.Buy } && Math.Abs(english.Confidence - 0.72) < 1e-9,
            "IA : la confiance en anglais (« confidence ») est lue");
    }
}
