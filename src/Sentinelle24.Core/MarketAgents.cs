namespace Sentinelle24.Core;

public enum AgentStance
{
    Buy,
    Sell,
    Neutral,
    Caution
}

/// <summary>Avis d'un agent IA, écrit pour être lu par un humain.</summary>
/// <param name="Abstains">L'agent n'a pas encore ses données : il ne compte pas dans la moyenne.</param>
public sealed record AgentOpinion(string Agent, AgentStance Stance, double Strength, string Reason, bool Abstains = false)
{
    public string StanceLabel => Stance switch
    {
        AgentStance.Buy => "Achat",
        AgentStance.Sell => "Vente",
        AgentStance.Caution => "Prudence",
        _ => "Neutre"
    };
}

/// <summary>Ce que les agents savent d'un marché à un instant donné.</summary>
public sealed record AgentContext(
    string Product,
    IReadOnlyList<double> RecentPrices,
    BookSentiment? Sentiment,
    MarketQuote? Quote,
    AnalysisResult? Analysis,
    IReadOnlyList<MarketMoveEvent> RecentMoves,
    double Change24h,
    LeveragedPosition? LeveragedPosition = null,
    PaperPosition? SpotPosition = null,
    double RoundTripCost = 0.013,
    double? MarketBreadth = null,
    IReadOnlyList<double>? DailyCloses = null,
    AgentOpinion? Analyst = null,
    double? FearGreed = null,
    double? FundingRate = null,
    TrendHoldState? TrendHold = null);

/// <param name="EntryBlocked">Veto du gardien du risque ou marché fermé : aucune nouvelle entrée.</param>
public sealed record AgentVerdict(
    IReadOnlyList<AgentOpinion> Opinions,
    AgentStance Stance,
    double Score,
    string Summary,
    bool EntryBlocked = false);

/// <summary>
/// Conseil d'agents IA spécialisés. Chaque agent regarde une chose (tendance, carnet,
/// mouvements rapides, consensus multi-source, risque) et le conseil fait la synthèse.
/// Les agents conseillent ; ils n'ont accès qu'aux comptes fictifs.
/// </summary>
public static class AgentCouncil
{
    public const string TrendAgent = "Agent tendance";
    public const string BookAgent = "Agent carnet";
    public const string MonitorAgent = "Agent moniteur";
    public const string ConsensusAgent = "Agent consensus";
    public const string RiskAgent = "Agent risque";
    public const string OscillatorAgent = "Agent oscillateurs";
    public const string MarketAgent = "Agent marché global";
    public const string FeeAgent = "Agent frais";
    public const string DeepTrendAgent = "Agent tendance de fond";
    public const string BreakoutAgent = "Agent cassure";
    public const string FearGreedAgent = "Agent peur/avidité";
    public const string FundingAgent = "Agent financement";
    /// <summary>Modèle de langage (Gemini ou Claude) : vote seulement si une clé est enregistrée.</summary>
    public const string AnalystAgent = LlmAnalystPrompt.AgentName;

    /// <summary>
    /// Seuil d'un avis ACHAT / VENTE affiché (conseil seulement, pas d'ordre) : 15 % suffit,
    /// car les agents sans signal votent « attendre » et diluent le score. Les entrées des agents
    /// gardent leur propre seuil (<see cref="AgentTraderSettings.EntryScore"/>).
    /// </summary>
    public const double AdviceThreshold = 0.15;

    /// <summary>Agents qui donnent une direction (achat / vente). Risque et frais ne font que freiner.</summary>
    public static IReadOnlyList<string> DirectionalAgents { get; } =
        new[] { TrendAgent, BookAgent, MonitorAgent, ConsensusAgent, OscillatorAgent, MarketAgent, DeepTrendAgent, BreakoutAgent, AnalystAgent,
                FearGreedAgent, FundingAgent };

    /// <summary>
    /// Familles d'agents qui regardent la même chose : une famille ne compte que pour UNE voix
    /// (le poids de chaque membre actif est divisé par le nombre de membres actifs), pour qu'un même
    /// signal (le prix monte depuis quelques heures) ne soit pas compté trois ou quatre fois.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Families { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [TrendAgent] = "élan court terme",
        [BreakoutAgent] = "élan court terme",
        [MonitorAgent] = "élan court terme",
        [ConsensusAgent] = "élan court terme",
        [FearGreedAgent] = "humeur de la foule",
        [FundingAgent] = "humeur de la foule"
    };

    /// <summary>Part de voix d'un agent dans sa famille (1 s'il est seul ou sans famille).</summary>
    public static double FamilyShare(string agent, IEnumerable<string> activeAgents)
    {
        if (!Families.TryGetValue(agent, out var family)) return 1;
        var members = activeAgents.Count(other => Families.TryGetValue(other, out var f) && f == family);
        return members <= 1 ? 1 : 1d / members;
    }

    public static IReadOnlyList<string> AllAgents { get; } =
        DirectionalAgents.Concat(new[] { RiskAgent, FeeAgent }).ToList();

    /// <summary>
    /// Synthèse du conseil. <paramref name="weights"/> vient du suivi des performances :
    /// un agent qui a souvent eu raison pèse plus, un agent souvent faux pèse moins.
    /// </summary>
    public static AgentVerdict Evaluate(AgentContext context, IReadOnlyDictionary<string, double>? weights = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var opinions = new List<AgentOpinion>
        {
            Trend(context),
            Book(context),
            Monitor(context),
            Consensus(context),
            Oscillator(context),
            Market(context),
            DeepTrend(context),
            Breakout(context),
            FearGreed(context),
            Funding(context),
            Risk(context),
            Fees(context)
        };
        if (context.Analyst is { } analyst) opinions.Insert(8, analyst);
        // Score de −1 (vente) à +1 (achat) ; la prudence du risque et des frais réduit l'enthousiasme.
        // Poids 0 = agent mis en pause par le suivi des performances : il ne vote plus.
        double Weight(string agent) =>
            weights is not null && weights.TryGetValue(agent, out var weight) && double.IsFinite(weight)
                ? weight <= 0 ? 0 : Math.Clamp(weight, 0.1, 3)
                : 1;
        var active = opinions.Where(opinion => DirectionalAgents.Contains(opinion.Agent) && !opinion.Abstains && Weight(opinion.Agent) > 0).ToList();
        var activeNames = active.Select(opinion => opinion.Agent).ToList();
        double BaseWeight(string agent) => Weight(agent);
        // Les agents d'une même famille se partagent une seule voix.
        var directional = active;
        double FamilyWeight(string agent) => BaseWeight(agent) * FamilyShare(agent, activeNames);
        // Un agent sans signal (« neutre ») compte pour moitié : il tempère sans noyer l'avis de ceux qui voient quelque chose.
        var totalWeight = directional.Sum(opinion => FamilyWeight(opinion.Agent) * VoteShare(opinion));
        var score = directional.Sum(opinion => FamilyWeight(opinion.Agent) * (opinion.Stance switch
        {
            AgentStance.Buy => opinion.Strength,
            AgentStance.Sell => -opinion.Strength,
            _ => 0
        })) / Math.Max(1e-9, totalWeight);
        var risk = opinions.First(opinion => opinion.Agent == RiskAgent);
        if (risk.Stance == AgentStance.Caution) score *= 1 - 0.5 * risk.Strength;
        var fees = opinions.First(opinion => opinion.Agent == FeeAgent);
        if (fees.Stance == AgentStance.Caution) score *= 1 - 0.6 * fees.Strength;
        score = Math.Clamp(score, -1, 1);
        var stance = score >= AdviceThreshold ? AgentStance.Buy : score <= -AdviceThreshold ? AgentStance.Sell : AgentStance.Neutral;
        var buyers = directional.Count(opinion => opinion.Stance == AgentStance.Buy);
        var sellers = directional.Count(opinion => opinion.Stance == AgentStance.Sell);
        var summary = stance switch
        {
            AgentStance.Buy => $"Les agents penchent pour l'ACHAT ({buyers} pour, {sellers} contre).",
            AgentStance.Sell => $"Les agents penchent pour la VENTE ({sellers} pour, {buyers} contre).",
            _ => $"Pas d'avis net ({buyers} achat, {sellers} vente) : mieux vaut attendre."
        };
        if (risk.Stance == AgentStance.Caution) summary += " " + risk.Reason;
        if (fees.Stance == AgentStance.Caution) summary += " " + fees.Reason;
        return new AgentVerdict(opinions, stance, score, summary);
    }

    /// <summary>Part d'un avis dans la moyenne : 1 pour un achat / une vente, 0,5 pour « rien de net ».</summary>
    public static double VoteShare(AgentOpinion opinion) =>
        opinion.Stance is AgentStance.Buy or AgentStance.Sell ? 1 : 0.5;

    /// <summary>RSI 14 : rebond depuis la survente = achat, surchauffe = vente modérée.</summary>
    internal static AgentOpinion Oscillator(AgentContext context)
    {
        var prices = context.RecentPrices.Where(price => double.IsFinite(price) && price > 0).ToList();
        if (prices.Count < 20)
            return new AgentOpinion(OscillatorAgent, AgentStance.Neutral, 0, "Pas encore assez de cours pour le RSI.");
        var rsi = RelativeStrength(prices, 14);
        var turningUp = prices[^1] > prices[^2];
        var turningDown = prices[^1] < prices[^2];
        if (rsi <= 30 && turningUp)
            return new AgentOpinion(OscillatorAgent, AgentStance.Buy, Math.Clamp((35 - rsi) / 20, 0.3, 1),
                $"RSI {rsi:0} : survente et premier rebond.");
        if (rsi >= 75 && turningDown)
            return new AgentOpinion(OscillatorAgent, AgentStance.Sell, Math.Clamp((rsi - 70) / 20, 0.3, 0.8),
                $"RSI {rsi:0} : surchauffe qui commence à se retourner.");
        if (rsi >= 80)
            return new AgentOpinion(OscillatorAgent, AgentStance.Neutral, 0, $"RSI {rsi:0} : surchauffe, éviter d'acheter au plus haut.");
        return new AgentOpinion(OscillatorAgent, AgentStance.Neutral, 0, $"RSI {rsi:0} : zone normale.");
    }

    /// <summary>
    /// Tendance de fond en bougies journalières (EMA 20/50). Choisi par l'agent laboratoire : seule
    /// famille de règles restée gagnante après frais sur 2 ans pour BTC, ETH et SOL (achat + vente),
    /// sans preuve d'avantage durable. Il donne le sens du courant, pas le moment d'entrer.
    /// </summary>
    /// <summary>Début des avis de la tendance de fond donnés par la règle de détention (6 h ou jour), et non par les moyennes EMA.</summary>
    public const string TrendHoldPrefix = "Tendance 6 h";

    public const string DailyTrendHoldPrefix = "Tendance du jour";

    public static string TrendHoldPrefixFor(string product) => TrendHold.IsDaily(product) ? DailyTrendHoldPrefix : TrendHoldPrefix;

    /// <summary>Vrai si l'avis vient de la règle de détention validée (et pas de l'ancienne moyenne journalière).</summary>
    public static bool IsTrendHoldReason(string? reason) =>
        reason is not null &&
        (reason.StartsWith(TrendHoldPrefix, StringComparison.Ordinal) || reason.StartsWith(DailyTrendHoldPrefix, StringComparison.Ordinal));

    internal static AgentOpinion DeepTrend(AgentContext context)
    {
        // Trader AI V2 : sur les marchés validés, la tendance de fond suit la détention filtrée
        // (bougies de 6 h pour BTC / ETH, d'un jour pour les actions, ETF et indices).
        if (TrendHold.IsValidated(context.Product) && context.TrendHold is { } hold)
        {
            var prefix = TrendHoldPrefixFor(context.Product);
            var where = $"clôture {TrendHold.CandleLabel(context.Product)} {hold.Gap:+0.0 %;-0.0 %} par rapport à sa moyenne ({hold.Parameters})";
            return hold.InMarket
                ? new AgentOpinion(DeepTrendAgent, AgentStance.Buy, 0.6, $"{prefix} haussière : {where}. Règle : rester investi.")
                : new AgentOpinion(DeepTrendAgent, AgentStance.Sell, 0.5, $"{prefix} cassée : {where}. Règle : hors marché.");
        }
        var closes = context.DailyCloses?.Where(price => double.IsFinite(price) && price > 0).ToList();
        if (closes is null || closes.Count < 60)
            return new AgentOpinion(DeepTrendAgent, AgentStance.Neutral, 0, "Historique journalier pas encore chargé.", Abstains: true);
        var fast = Indicators.Ema(closes, 20)[^1];
        var slow = Indicators.Ema(closes, 50)[^1];
        var gap = Math.Abs(fast / slow - 1);
        var strength = Math.Clamp(0.35 + gap * 5, 0.35, 0.7);
        return StrategyLab.DailyTrendSignal(closes) switch
        {
            1 => new AgentOpinion(DeepTrendAgent, AgentStance.Buy, strength,
                $"Tendance de fond haussière (journalier : moyenne 20 j au-dessus de 50 j, écart {gap:P1})."),
            -1 => new AgentOpinion(DeepTrendAgent, AgentStance.Sell, strength,
                $"Tendance de fond baissière (journalier : moyenne 20 j sous 50 j, écart {gap:P1})."),
            _ => new AgentOpinion(DeepTrendAgent, AgentStance.Neutral, 0, "Tendance de fond indécise : le cours hésite autour de ses moyennes."),
        };
    }

    /// <summary>
    /// Cassure : le cours sort du plus haut / plus bas des 30 derniers relevés. Plus fiable après une période
    /// calme (bandes resserrées), car l'énergie accumulée se libère dans le sens de la sortie.
    /// </summary>
    /// <summary>Seuils fixés à l'avance (classiques), jamais ajustés sur le banc d'essai.</summary>
    public const double ExtremeFear = 20, ExtremeGreed = 80;
    public const double CrowdedLongFunding = 0.0003, CrowdedShortFunding = -0.0001;

    /// <summary>
    /// Indice peur / avidité (crypto) lu à contre-courant : peur extrême = la foule vend, souvent près d'un creux ;
    /// avidité extrême = la foule achète, souvent près d'un sommet.
    /// </summary>
    internal static AgentOpinion FearGreed(AgentContext context)
    {
        if (context.FearGreed is not { } value || !double.IsFinite(value))
            return new AgentOpinion(FearGreedAgent, AgentStance.Neutral, 0, "Indice peur/avidité indisponible (crypto seulement).", Abstains: true);
        if (value <= ExtremeFear)
            return new AgentOpinion(FearGreedAgent, AgentStance.Buy, 0.4, $"Peur extrême ({value:0}/100) : la foule vend, souvent près d'un creux.");
        if (value >= ExtremeGreed)
            return new AgentOpinion(FearGreedAgent, AgentStance.Sell, 0.4, $"Avidité extrême ({value:0}/100) : la foule achète, souvent près d'un sommet.");
        return new AgentOpinion(FearGreedAgent, AgentStance.Neutral, 0, $"Humeur du marché {value:0}/100 : ni panique ni euphorie.");
    }

    /// <summary>
    /// Taux de financement des contrats perpétuels (crypto) lu à contre-courant : très positif = trop d'acheteurs
    /// à levier (risque de purge vers le bas) ; négatif = trop de vendeurs (risque de rachat brutal vers le haut).
    /// </summary>
    internal static AgentOpinion Funding(AgentContext context)
    {
        if (context.FundingRate is not { } rate || !double.IsFinite(rate))
            return new AgentOpinion(FundingAgent, AgentStance.Neutral, 0, "Taux de financement indisponible (crypto seulement).", Abstains: true);
        var culture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
        var shown = (rate * 100).ToString("+0.000;-0.000", culture) + " % / 8 h";
        if (rate >= CrowdedLongFunding)
            return new AgentOpinion(FundingAgent, AgentStance.Sell, 0.35, $"Financement {shown} : trop d'acheteurs à levier, risque de chute.");
        if (rate <= CrowdedShortFunding)
            return new AgentOpinion(FundingAgent, AgentStance.Buy, 0.35, $"Financement {shown} : trop de vendeurs à découvert, risque de rebond brutal.");
        return new AgentOpinion(FundingAgent, AgentStance.Neutral, 0, $"Financement {shown} : positions équilibrées.");
    }

    internal static AgentOpinion Breakout(AgentContext context)
    {
        var prices = context.RecentPrices.Where(price => double.IsFinite(price) && price > 0).ToList();
        if (prices.Count < 40)
            return new AgentOpinion(BreakoutAgent, AgentStance.Neutral, 0, "Pas encore assez de cours pour repérer une cassure.", Abstains: true);
        var last = prices[^1];
        var window = prices.Skip(prices.Count - 31).Take(30).ToList();
        var high = window.Max();
        var low = window.Min();
        var squeeze = false;
        if (prices.Count >= 80)
        {
            var calm = Deviation(prices.Skip(prices.Count - 21).Take(20).ToList());
            var usual = Deviation(prices.Skip(prices.Count - 81).Take(60).ToList());
            squeeze = usual > 0 && calm < 0.6 * usual;
        }
        var bonus = squeeze ? 0.15 : 0;
        var after = squeeze ? " après une période calme" : "";
        if (last > high * 1.0005)
            return new AgentOpinion(BreakoutAgent, AgentStance.Buy, Math.Clamp((last / high - 1) / 0.01 + 0.3 + bonus, 0.3, 0.85),
                $"Cassure par le haut{after} : {last / high - 1:P2} au-dessus du plus haut récent.");
        if (last < low * 0.9995)
            return new AgentOpinion(BreakoutAgent, AgentStance.Sell, Math.Clamp((1 - last / low) / 0.01 + 0.3 + bonus, 0.3, 0.85),
                $"Cassure par le bas{after} : {1 - last / low:P2} sous le plus bas récent.");
        var position = high > low ? (last - low) / (high - low) : 0.5;
        return new AgentOpinion(BreakoutAgent, AgentStance.Neutral, 0,
            squeeze ? $"Marché calme, cassure possible bientôt (cours à {position:P0} de sa fourchette)."
                    : $"Cours dans sa fourchette récente ({position:P0} entre le plus bas et le plus haut).");
    }

    private static double Deviation(IReadOnlyList<double> values)
    {
        if (values.Count < 2) return 0;
        var mean = values.Average();
        return mean <= 0 ? 0 : Math.Sqrt(values.Sum(value => (value - mean) * (value - mean)) / (values.Count - 1)) / mean;
    }

    /// <summary>
    /// Rendement d'efficacité de Kaufman : 1 = le cours avance en ligne droite, proche de 0 = il fait du
    /// sur-place en zigzag. Sert à ne pas croire une tendance dans un marché qui hache.
    /// </summary>
    internal static double EfficiencyRatio(IReadOnlyList<double> prices, int period)
    {
        if (prices.Count <= period) return 1;
        var start = prices.Count - 1 - period;
        var path = 0d;
        for (var index = start + 1; index < prices.Count; index++) path += Math.Abs(prices[index] - prices[index - 1]);
        return path <= 0 ? 0 : Math.Abs(prices[^1] - prices[start]) / path;
    }

    /// <summary>Vue d'ensemble : part des marchés en hausse sur 24 h (la marée qui porte tous les bateaux).</summary>
    internal static AgentOpinion Market(AgentContext context)
    {
        if (context.MarketBreadth is not { } breadth || !double.IsFinite(breadth))
            return new AgentOpinion(MarketAgent, AgentStance.Neutral, 0, "Vue d'ensemble des marchés pas encore disponible.");
        if (breadth >= 0.65)
            return new AgentOpinion(MarketAgent, AgentStance.Buy, Math.Clamp((breadth - 0.5) / 0.4, 0.2, 1),
                $"{breadth:P0} des marchés montent : climat favorable.");
        if (breadth <= 0.35)
            return new AgentOpinion(MarketAgent, AgentStance.Sell, Math.Clamp((0.5 - breadth) / 0.4, 0.2, 1),
                $"Seulement {breadth:P0} des marchés montent : climat défavorable.");
        return new AgentOpinion(MarketAgent, AgentStance.Neutral, 0, $"{breadth:P0} des marchés montent : climat partagé.");
    }

    /// <summary>
    /// Gardien des frais : un trade n'a de sens que si le mouvement attendu dépasse nettement
    /// l'aller-retour (frais + glissement). Sinon il freine le conseil.
    /// </summary>
    internal static AgentOpinion Fees(AgentContext context)
    {
        var cost = double.IsFinite(context.RoundTripCost) && context.RoundTripCost > 0 ? context.RoundTripCost : 0.013;
        double expected;
        string basis;
        if (context.Analysis is { IsValid: true } analysis && analysis.ExpectedMoveFraction > 0)
        {
            expected = analysis.ExpectedMoveFraction;
            basis = "mouvement estimé par l'analyse";
        }
        else
        {
            var prices = context.RecentPrices.Where(price => double.IsFinite(price) && price > 0).TakeLast(60).ToList();
            if (prices.Count < 10)
                return new AgentOpinion(FeeAgent, AgentStance.Neutral, 0, $"Aller-retour estimé à {cost:P2} ; pas encore assez de cours.");
            expected = prices.Max() / prices.Min() - 1;
            basis = "amplitude récente";
        }
        var ratio = expected / cost;
        if (ratio >= 2)
            return new AgentOpinion(FeeAgent, AgentStance.Neutral, 0,
                $"Frais couverts : {basis} {expected:P2} pour {cost:P2} d'aller-retour.");
        return new AgentOpinion(FeeAgent, AgentStance.Caution, Math.Clamp(1 - ratio / 2, 0.2, 1),
            $"Frais : {basis} {expected:P2} pour {cost:P2} d'aller-retour, le gain risque d'être mangé par les frais.");
    }

    private static double RelativeStrength(IReadOnlyList<double> prices, int period)
    {
        double gain = 0, loss = 0;
        var start = Math.Max(1, prices.Count - period);
        for (var index = start; index < prices.Count; index++)
        {
            var change = prices[index] - prices[index - 1];
            if (change > 0) gain += change; else loss -= change;
        }
        if (gain + loss <= 0) return 50;
        return 100 * gain / (gain + loss);
    }

    internal static AgentOpinion Trend(AgentContext context)
    {
        var prices = context.RecentPrices.Where(price => double.IsFinite(price) && price > 0).ToList();
        if (prices.Count < 30)
            return new AgentOpinion(TrendAgent, AgentStance.Neutral, 0, "Pas encore assez de cours pour juger la tendance.");
        var fast = Indicators.Ema(prices, 9)[^1];
        var slow = Indicators.Ema(prices, 26)[^1];
        var gap = slow <= 0 ? 0 : fast / slow - 1;
        // Tendance dans un marché qui hache = signal moins sûr : la force est réduite (jamais annulée).
        var efficiency = EfficiencyRatio(prices, 30);
        var strength = Math.Clamp(Math.Abs(gap) / 0.004, 0, 1) * Math.Clamp(0.4 + efficiency, 0.4, 1);
        if (gap > 0.0005)
            return new AgentOpinion(TrendAgent, AgentStance.Buy, strength, $"Moyenne courte au-dessus de la longue (+{gap:P2}) : tendance haussière.");
        if (gap < -0.0005)
            return new AgentOpinion(TrendAgent, AgentStance.Sell, strength, $"Moyenne courte sous la longue ({gap:P2}) : tendance baissière.");
        return new AgentOpinion(TrendAgent, AgentStance.Neutral, 0, "Moyennes collées : pas de tendance claire.");
    }

    internal static AgentOpinion Book(AgentContext context)
    {
        if (context.Sentiment is not { } sentiment || sentiment.BidEuros + sentiment.AskEuros <= 0)
            return new AgentOpinion(BookAgent, AgentStance.Neutral, 0, "Carnet d'ordres pas encore lu.");
        var imbalance = sentiment.BuyerShare - sentiment.SellerShare;
        var strength = Math.Clamp(Math.Abs(imbalance) / 0.4, 0, 1);
        if (imbalance >= 0.15)
            return new AgentOpinion(BookAgent, AgentStance.Buy, strength, $"Acheteurs majoritaires dans le carnet ({sentiment.BuyerShare:P0}).");
        if (imbalance <= -0.15)
            return new AgentOpinion(BookAgent, AgentStance.Sell, strength, $"Vendeurs majoritaires dans le carnet ({sentiment.SellerShare:P0}).");
        return new AgentOpinion(BookAgent, AgentStance.Neutral, 0, $"Carnet équilibré ({sentiment.BuyerShare:P0} acheteurs).");
    }

    internal static AgentOpinion Monitor(AgentContext context)
    {
        var latest = context.RecentMoves
            .Where(move => move.Product.Equals(context.Product, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(move => move.At)
            .FirstOrDefault();
        if (latest is null)
            return new AgentOpinion(MonitorAgent, AgentStance.Neutral, 0, "Aucun mouvement brutal récent.");
        var strength = Math.Clamp(Math.Abs(latest.ChangeFraction) / 0.04, 0.3, 1);
        return latest.Kind switch
        {
            MarketMoveKind.RapidRise or MarketMoveKind.ReboundFromLow =>
                new AgentOpinion(MonitorAgent, AgentStance.Buy, strength, $"{latest.Label} à {latest.At.ToLocalTime():HH:mm} ({latest.ChangeFraction:+0.00%;-0.00%})."),
            _ => new AgentOpinion(MonitorAgent, AgentStance.Sell, strength, $"{latest.Label} à {latest.At.ToLocalTime():HH:mm} ({latest.ChangeFraction:+0.00%;-0.00%}).")
        };
    }

    internal static AgentOpinion Consensus(AgentContext context)
    {
        if (context.Analysis is not { IsValid: true } analysis)
        {
            if (Math.Abs(context.Change24h) >= 0.03)
                return new AgentOpinion(ConsensusAgent, context.Change24h > 0 ? AgentStance.Buy : AgentStance.Sell, 0.3,
                    $"Pas encore d'analyse complète ; variation 24 h de {context.Change24h:+0.00%;-0.00%}.");
            return new AgentOpinion(ConsensusAgent, AgentStance.Neutral, 0, "Avis des 13 sources en préparation : il arrive après l'étude des marchés (bouton « Actualiser » de l'accueil).");
        }
        var edge = analysis.ProbabilityUp - 0.5;
        var strength = Math.Clamp(Math.Abs(edge) / 0.2, 0, 1) * Math.Clamp(analysis.SourceAgreement, 0.3, 1);
        if (edge >= 0.05)
            return new AgentOpinion(ConsensusAgent, AgentStance.Buy, strength,
                $"Hausse probable à {analysis.ProbabilityUp:P0}, {analysis.SourceCount} sources d'accord à {analysis.SourceAgreement:P0}.");
        if (edge <= -0.05)
            return new AgentOpinion(ConsensusAgent, AgentStance.Sell, strength,
                $"Baisse probable ({1 - analysis.ProbabilityUp:P0}), {analysis.SourceCount} sources.");
        return new AgentOpinion(ConsensusAgent, AgentStance.Neutral, 0, $"Sources partagées ({analysis.ProbabilityUp:P0} de hausse).");
    }

    internal static AgentOpinion Risk(AgentContext context)
    {
        var warnings = new List<string>();
        var severity = 0d;
        if (context.Quote is { } quote && quote.SpreadPercent > 0.004)
        {
            warnings.Add($"spread élevé ({quote.SpreadPercent:P2})");
            severity = Math.Max(severity, 0.5);
        }
        if (context.LeveragedPosition is { } position && position.MarkPrice > 0)
        {
            var distance = Math.Abs(position.MarkPrice / position.LiquidationPrice - 1);
            if (distance < 0.02)
            {
                warnings.Add($"liquidation proche ({distance:P1} du prix)");
                severity = 1;
            }
            else if (position.Leverage >= 5)
            {
                warnings.Add($"levier x{position.Leverage:0} : une variation de {1 / position.Leverage:P0} efface la mise");
                severity = Math.Max(severity, 0.6);
            }
            if (position.StopPrice <= 0)
            {
                warnings.Add("position à levier sans stop loss");
                severity = Math.Max(severity, 0.8);
            }
        }
        if (context.SpotPosition is { } spot && spot.StopPrice <= 0 && spot.TrailingStopPrice <= 0)
        {
            warnings.Add("position sans stop loss");
            severity = Math.Max(severity, 0.5);
        }
        var volatileMoves = context.RecentMoves.Count(move =>
            move.Product.Equals(context.Product, StringComparison.OrdinalIgnoreCase) &&
            DateTimeOffset.UtcNow - move.At < TimeSpan.FromHours(1));
        if (volatileMoves >= 2)
        {
            warnings.Add("marché très agité cette dernière heure");
            severity = Math.Max(severity, 0.5);
        }
        return warnings.Count == 0
            ? new AgentOpinion(RiskAgent, AgentStance.Neutral, 0, "Aucun risque particulier détecté.")
            : new AgentOpinion(RiskAgent, AgentStance.Caution, severity, "Prudence : " + string.Join(", ", warnings) + ".");
    }
}

/// <summary>
/// Agent trader du compte « Agents IA » (argent fictif). Depuis la 2.9.10 il suit SEULEMENT l'agent
/// tendance de fond (journalier) : le banc d'essai a montré que les agents rapides ne couvrent pas les frais.
/// Les autres agents restent affichés pour information. Stop, objectif, veto du risque et pause restent actifs.
/// </summary>
public sealed record AgentTraderSettings(
    double MarginPerTrade = 100,
    double Leverage = 2,
    double EntryScore = 0.45,
    double StopFraction = 0.015,
    double TargetFraction = 0.03,
    int MaximumPositions = 4,
    TimeSpan? Cooldown = null,
    TimeSpan? MinimumHold = null,
    double VolatilityStopMultiple = 0,
    double MaximumStopFraction = 0.08,
    double RiskPerTrade = 0)
{
    /// <summary>
    /// Marge à engager (2.9.11) : la taille dépend de la perte au stop. Perte visée = <see cref="RiskPerTrade"/>
    /// du capital (frais compris), donc stop large = petite position, stop serré = plus grosse position.
    /// Bornée entre 20 € et 2 × <see cref="MarginPerTrade"/>. RiskPerTrade = 0 : marge fixe.
    /// </summary>
    public double MarginFor(double equity, double stopFraction, double roundTripCost)
    {
        if (RiskPerTrade <= 0 || !double.IsFinite(equity) || equity <= 0 || !double.IsFinite(stopFraction) || stopFraction <= 0)
            return MarginPerTrade;
        var cost = double.IsFinite(roundTripCost) && roundTripCost > 0 ? roundTripCost : 0;
        var exposure = equity * RiskPerTrade / (stopFraction + cost);
        return Math.Round(Math.Clamp(exposure / Math.Max(1, Leverage), 20, MarginPerTrade * 2), 2);
    }

    public TimeSpan EffectiveCooldown => Cooldown ?? TimeSpan.FromMinutes(10);
    public TimeSpan EffectiveMinimumHold => MinimumHold ?? TimeSpan.Zero;

    /// <summary>
    /// Stop et objectif d'une nouvelle position. Le stop s'adapte à l'agitation du marché
    /// (<paramref name="dailyVolatility"/> = écart-type des variations journalières) et ne descend
    /// jamais sous <see cref="StopFraction"/> ; l'objectif est fixé pour que le gain net (frais déduits) vaille
    /// au moins 2 fois la perte nette au stop (frais compris) : objectif ≥ 2 × (stop + frais) + frais.
    /// </summary>
    public (double Stop, double Target) ProtectionFor(double? dailyVolatility, double roundTripCost)
    {
        var stop = StopFraction;
        if (VolatilityStopMultiple > 0 && dailyVolatility is { } volatility && double.IsFinite(volatility) && volatility > 0)
            stop = Math.Max(stop, VolatilityStopMultiple * volatility);
        stop = Math.Min(stop, Math.Max(StopFraction, MaximumStopFraction));
        var cost = double.IsFinite(roundTripCost) && roundTripCost > 0 ? roundTripCost : 0;
        // Gain net à l'objectif (objectif − frais) ≥ 2 × perte nette au stop (stop + frais).
        var target = Math.Max(TargetFraction, 2 * (stop + cost) + cost);
        return (stop, target);
    }

    /// <summary>Réglage d'origine : les agents n'entrent que sur un avis très net (45 %).</summary>
    public static AgentTraderSettings Prudent { get; } = new();

    /// <summary>
    /// Mode actif (argent fictif) : entrée dès 30 % de conviction, achat ou vente à découvert.
    /// Depuis la 2.5 : stop d'au moins 2,5 % adapté à l'agitation du marché (les stops de 1,2 %
    /// étaient coupés par le simple bruit, frais ~1 %), objectif ≥ 2 × (stop + frais) + frais, 4 positions,
    /// 1 h de pause par marché et 2 h de détention minimum avant une sortie sur changement d'avis.
    /// </summary>
    public static AgentTraderSettings Active { get; } = new(
        EntryScore: 0.30, StopFraction: 0.025, TargetFraction: 0.05, MaximumPositions: 4,
        Cooldown: TimeSpan.FromHours(1), MinimumHold: TimeSpan.FromHours(2), VolatilityStopMultiple: 1.0, RiskPerTrade: 0.01);

    public static AgentTraderSettings ForProfile(string? profile) =>
        string.Equals(profile, ActiveProfile, StringComparison.OrdinalIgnoreCase) ? Active : Prudent;

    public const string PrudentProfile = "Prudent";
    public const string ActiveProfile = "Actif";
}

/// <summary>Ce que l'agent trader fait sur un marché et pourquoi (fil en direct).</summary>
public sealed record AgentWatchStatus(
    string Product,
    double Score,
    string Headline,
    string Detail,
    string NextTrigger,
    bool InPosition,
    bool Ready,
    double Gap);

public sealed record AgentTradeIntent(string Product, TradeSide Side, string Reason, bool Close = false, Guid PositionId = default);

public static class AgentTrader
{
    /// <summary>Sens donné par l'agent tendance de fond : +1 achat, −1 vente, 0 indécis ou pas de données.</summary>
    public static int DeepTrendDirection(AgentVerdict verdict)
    {
        var deep = DeepTrendOpinion(verdict);
        return deep is null ? 0 : deep.Stance switch { AgentStance.Buy => 1, AgentStance.Sell => -1, _ => 0 };
    }

    private static AgentOpinion? DeepTrendOpinion(AgentVerdict verdict) =>
        verdict.Opinions.FirstOrDefault(opinion => opinion.Agent == AgentCouncil.DeepTrendAgent && !opinion.Abstains);

    public static AgentTradeIntent? Decide(
        AgentVerdict verdict,
        string product,
        LeveragedPaperBook book,
        AgentTraderSettings settings,
        DateTimeOffset now,
        DateTimeOffset? lastTradeOnProduct)
    {
        var direction = DeepTrendDirection(verdict);
        var existing = book.Positions.FirstOrDefault(position =>
            position.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            // Pas de sortie sur simple changement d'avis avant la durée minimale (stop et objectif restent actifs).
            if (now - existing.OpenedAt < settings.EffectiveMinimumHold) return null;
            // Marchés validés : on attend que l'historique de la règle soit chargé avant de juger une sortie.
            if (TrendHold.IsValidated(product) && !AgentCouncil.IsTrendHoldReason(DeepTrendOpinion(verdict)?.Reason))
                return null;
            // Sortie seulement quand la tendance de fond se retourne ; indécise = on garde.
            var flipped = existing.Side == TradeSide.Long ? direction < 0 : direction > 0;
            return flipped
                ? new AgentTradeIntent(product, existing.Side, "la tendance de fond s'est retournée", true, existing.Id)
                : null;
        }
        if (verdict.EntryBlocked || direction == 0) return null;
        // V2 : achat seul, et seulement sur les marchés où la règle de détention a été validée (cryptos, actions, ETF, indices).
        // L'avis doit venir de la règle elle-même (pas des moyennes EMA tant que son historique n'est pas chargé).
        // L'ancienne règle EMA 20/50 achat + vente x2 perdait sur presque tous les marchés testés : plus aucune entrée avec elle.
        if (direction < 0 || !TrendHold.IsValidated(product) || !AgentCouncil.IsTrendHoldReason(DeepTrendOpinion(verdict)?.Reason))
            return null;
        if (book.Positions.Count >= Math.Max(settings.MaximumPositions, TrendHold.MaximumPositions)) return null;
        if (lastTradeOnProduct is { } last && now - last < settings.EffectiveCooldown) return null;
        var reason = DeepTrendOpinion(verdict)!.Reason;
        return new AgentTradeIntent(product, direction > 0 ? TradeSide.Long : TradeSide.Short, reason);
    }

    /// <summary>
    /// Explique la décision de l'agent trader sur un marché : en position, prêt, en pause, bloqué,
    /// ou en attente d'une tendance de fond nette. L'avis des autres agents est rappelé pour information.
    /// </summary>
    public static AgentWatchStatus Explain(
        AgentVerdict verdict,
        string product,
        LeveragedPaperBook book,
        AgentTraderSettings settings,
        DateTimeOffset now,
        DateTimeOffset? lastTradeOnProduct,
        bool tradingEnabled)
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
        var score = verdict.Score;
        var others = $"Autres agents (info seulement) : {(score >= 0 ? "achat" : "vente")} {Math.Abs(score).ToString("P0", culture)}.";
        var direction = DeepTrendDirection(verdict);
        var deep = DeepTrendOpinion(verdict);
        var trend = direction switch
        {
            1 => "Tendance de fond HAUSSIÈRE",
            -1 => "Tendance de fond BAISSIÈRE",
            _ => deep is null ? "Tendance de fond pas encore chargée" : "Tendance de fond indécise"
        };
        var nextTrigger = $"achat si clôture {TrendHold.CandleLabel(product)} > moyenne";
        var existing = book.Positions.FirstOrDefault(position =>
            position.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            var side = existing.Side == TradeSide.Long ? "ACHAT" : "VENTE";
            return new AgentWatchStatus(product, score, $"EN POSITION {side}",
                $"{trend}. {others}",
                TrendHold.IsValidated(product) ? "sortie quand la tendance casse" : "sortie si la tendance de fond se retourne, stop ou objectif",
                true, false, 0);
        }
        var gap = direction == 0 ? 1 : 0;
        if (!tradingEnabled)
            return new AgentWatchStatus(product, score, "OBSERVATION",
                $"{trend} (agents à l'arrêt). {others}", nextTrigger, false, gap == 0, gap);
        if (verdict.EntryBlocked)
            return new AgentWatchStatus(product, score, "BLOQUÉ",
                $"{trend}, mais aucune entrée : risque trop élevé ou marché fermé. {others}", nextTrigger, false, false, 1);
        var maximum = Math.Max(settings.MaximumPositions, TrendHold.MaximumPositions);
        if (book.Positions.Count >= maximum)
            return new AgentWatchStatus(product, score, "COMPLET",
                $"{book.Positions.Count} positions ouvertes sur {maximum} : les agents attendent qu'une se ferme.",
                nextTrigger, false, false, gap);
        if (lastTradeOnProduct is { } last && now - last < settings.EffectiveCooldown)
        {
            var remaining = settings.EffectiveCooldown - (now - last);
            return new AgentWatchStatus(product, score, "PAUSE",
                $"Trade récent sur ce marché : pause encore {Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))} min.",
                nextTrigger, false, false, gap);
        }
        if (!TrendHold.IsValidated(product))
            return new AgentWatchStatus(product, score, "OBSERVATION",
                $"Marché non validé : aucune règle testée n'y gagne, l'agent trader n'y achète pas. {others}",
                "aucun achat (marché non validé)", false, false, 1);
        if (direction < 0)
            return new AgentWatchStatus(product, score, "HORS MARCHÉ",
                $"{deep!.Reason} {others}", nextTrigger, false, false, 1);
        if (direction > 0 && !AgentCouncil.IsTrendHoldReason(deep?.Reason))
            return new AgentWatchStatus(product, score, "CHARGEMENT",
                $"Historique de la règle en cours de chargement. {others}", nextTrigger, false, false, 1);
        if (direction != 0)
            return new AgentWatchStatus(product, score, direction > 0 ? "ENTRE À L'ACHAT" : "ENTRE EN VENTE",
                $"{trend} : l'agent trader suit son sens. {others}", nextTrigger, false, true, 0);
        return new AgentWatchStatus(product, score, "ATTEND",
            $"{trend} : pas d'entrée. {others}", nextTrigger, false, false, gap);
    }
}
