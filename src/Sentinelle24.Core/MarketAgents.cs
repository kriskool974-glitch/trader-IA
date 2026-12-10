namespace Sentinelle24.Core;

public enum AgentStance
{
    Buy,
    Sell,
    Neutral,
    Caution
}

/// <summary>Avis d'un agent IA, écrit pour être lu par un humain.</summary>
public sealed record AgentOpinion(string Agent, AgentStance Stance, double Strength, string Reason)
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
    PaperPosition? SpotPosition = null);

public sealed record AgentVerdict(
    IReadOnlyList<AgentOpinion> Opinions,
    AgentStance Stance,
    double Score,
    string Summary);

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

    public static AgentVerdict Evaluate(AgentContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var opinions = new List<AgentOpinion>
        {
            Trend(context),
            Book(context),
            Monitor(context),
            Consensus(context),
            Risk(context)
        };
        // Score de −1 (vente) à +1 (achat) ; la prudence du risque réduit l'enthousiasme.
        var directional = opinions.Where(opinion => opinion.Agent != RiskAgent).ToList();
        var score = directional.Sum(opinion => opinion.Stance switch
        {
            AgentStance.Buy => opinion.Strength,
            AgentStance.Sell => -opinion.Strength,
            _ => 0
        }) / Math.Max(1, directional.Count);
        var risk = opinions.First(opinion => opinion.Agent == RiskAgent);
        if (risk.Stance == AgentStance.Caution) score *= 1 - 0.5 * risk.Strength;
        score = Math.Clamp(score, -1, 1);
        var stance = score >= 0.25 ? AgentStance.Buy : score <= -0.25 ? AgentStance.Sell : AgentStance.Neutral;
        var buyers = directional.Count(opinion => opinion.Stance == AgentStance.Buy);
        var sellers = directional.Count(opinion => opinion.Stance == AgentStance.Sell);
        var summary = stance switch
        {
            AgentStance.Buy => $"Les agents penchent pour l'ACHAT ({buyers} pour, {sellers} contre).",
            AgentStance.Sell => $"Les agents penchent pour la VENTE ({sellers} pour, {buyers} contre).",
            _ => $"Pas d'avis net ({buyers} achat, {sellers} vente) : mieux vaut attendre."
        };
        if (risk.Stance == AgentStance.Caution) summary += " " + risk.Reason;
        return new AgentVerdict(opinions, stance, score, summary);
    }

    internal static AgentOpinion Trend(AgentContext context)
    {
        var prices = context.RecentPrices.Where(price => double.IsFinite(price) && price > 0).ToList();
        if (prices.Count < 30)
            return new AgentOpinion(TrendAgent, AgentStance.Neutral, 0, "Pas encore assez de cours pour juger la tendance.");
        var fast = Indicators.Ema(prices, 9)[^1];
        var slow = Indicators.Ema(prices, 26)[^1];
        var gap = slow <= 0 ? 0 : fast / slow - 1;
        var strength = Math.Clamp(Math.Abs(gap) / 0.004, 0, 1);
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
            return new AgentOpinion(ConsensusAgent, AgentStance.Neutral, 0, "Lancez ANALYSER pour avoir l'avis des 13 sources.");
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
/// Agent trader du compte « Agents IA » (argent fictif) : il ouvre une position quand le conseil
/// d'agents est net, avec stop loss et take profit, et la ferme quand l'avis se retourne.
/// </summary>
public sealed record AgentTraderSettings(
    double MarginPerTrade = 100,
    double Leverage = 2,
    double EntryScore = 0.45,
    double StopFraction = 0.015,
    double TargetFraction = 0.03,
    int MaximumPositions = 4,
    TimeSpan? Cooldown = null)
{
    public TimeSpan EffectiveCooldown => Cooldown ?? TimeSpan.FromMinutes(10);
}

public sealed record AgentTradeIntent(string Product, TradeSide Side, string Reason, bool Close = false, Guid PositionId = default);

public static class AgentTrader
{
    public static AgentTradeIntent? Decide(
        AgentVerdict verdict,
        string product,
        LeveragedPaperBook book,
        AgentTraderSettings settings,
        DateTimeOffset now,
        DateTimeOffset? lastTradeOnProduct)
    {
        var existing = book.Positions.FirstOrDefault(position =>
            position.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            var flipped = existing.Side == TradeSide.Long
                ? verdict.Score <= -settings.EntryScore / 2
                : verdict.Score >= settings.EntryScore / 2;
            return flipped
                ? new AgentTradeIntent(product, existing.Side, "les agents ont changé d'avis", true, existing.Id)
                : null;
        }
        if (book.Positions.Count >= settings.MaximumPositions) return null;
        if (lastTradeOnProduct is { } last && now - last < settings.EffectiveCooldown) return null;
        if (verdict.Score >= settings.EntryScore)
            return new AgentTradeIntent(product, TradeSide.Long, verdict.Summary);
        if (verdict.Score <= -settings.EntryScore)
            return new AgentTradeIntent(product, TradeSide.Short, verdict.Summary);
        return null;
    }
}
