namespace Sentinelle24.Core;

/// <summary>
/// Synthèse explicable de plusieurs familles de signaux. Les valeurs sont des
/// indices directionnels bornés entre -1 et +1, jamais des promesses de gain.
/// </summary>
public sealed record IntelligenceSnapshot(
    double Trend,
    double Momentum,
    double Breakout,
    double MeanReversion,
    double Participation,
    double Composite,
    double ExpertAgreement,
    double ExpectedMoveFraction,
    string Profile,
    string Summary);

public static class GoldenEyeIntelligence
{
    public const string ProfileName = "GoldenEye Ensemble v1";

    public static IntelligenceSnapshot Evaluate(
        double rsi,
        double macdFraction,
        double trend20,
        double trend50,
        double momentum1,
        double momentum3,
        double momentum8,
        double volumeRatio,
        double atrFraction,
        double volatility,
        double rangePosition)
    {
        var trend = Clamp(
            trend20 * 18 + trend50 * 11 + macdFraction * 70,
            -1,
            1);
        var momentum = Clamp(
            momentum1 * 42 + momentum3 * 17 + momentum8 * 7,
            -1,
            1);
        var breakout = Clamp((rangePosition - 0.50) * 2.20, -1, 1);

        // L'expert de retour à la moyenne n'essaie pas d'attraper une chute :
        // il ne devient positif en zone survendue que si la tendance n'est pas
        // franchement baissière.
        var meanReversion = rsi switch
        {
            > 78 => Clamp(-(rsi - 72) / 18, -1, 0),
            < 28 when trend > -0.20 => Clamp((34 - rsi) / 18, 0, 1),
            < 35 => -0.20,
            _ => Clamp(1 - Math.Abs(rsi - 57) / 24, -0.25, 0.75)
        };
        var participation = Clamp(
            (volumeRatio - 1) * 0.90 * Math.Sign(Math.Abs(momentum) < 0.03 ? trend : momentum),
            -1,
            1);

        var experts = new[]
        {
            (Value: trend, Weight: 0.30),
            (Value: momentum, Weight: 0.30),
            (Value: breakout, Weight: 0.18),
            (Value: meanReversion, Weight: 0.12),
            (Value: participation, Weight: 0.10)
        };
        var composite = Clamp(experts.Sum(item => item.Value * item.Weight), -1, 1);
        var direction = Math.Sign(composite);
        var activeWeight = experts.Where(item => Math.Abs(item.Value) >= 0.05).Sum(item => item.Weight);
        var alignedWeight = experts
            .Where(item => Math.Abs(item.Value) >= 0.05 && Math.Sign(item.Value) == direction)
            .Sum(item => item.Weight);
        var agreement = activeWeight <= 0 ? 0.50 : Clamp(alignedWeight / activeWeight, 0, 1);

        var riskScale = Clamp(1 - Math.Max(0, volatility - 0.025) * 12, 0.45, 1);
        var expectedMove = Math.Max(
            0,
            (atrFraction * (0.30 + 0.85 * Math.Abs(composite)) * agreement +
             Math.Max(0, momentum1) * 0.30 +
             Math.Max(0, momentum3 / 3d) * 0.25) * riskScale);

        var summary =
            $"tendance {Label(trend)}, momentum {Label(momentum)}, cassure {Label(breakout)}, " +
            $"participation {Label(participation)}, accord des experts {agreement:P0}";
        return new IntelligenceSnapshot(
            trend,
            momentum,
            breakout,
            meanReversion,
            participation,
            composite,
            agreement,
            expectedMove,
            ProfileName,
            summary);
    }

    private static string Label(double value) => value switch
    {
        >= 0.45 => "fortement positive",
        >= 0.12 => "positive",
        <= -0.45 => "fortement négative",
        <= -0.12 => "négative",
        _ => "neutre"
    };

    private static double Clamp(double value, double minimum, double maximum) =>
        Math.Max(minimum, Math.Min(maximum, value));
}

public sealed record SmartRotationEvaluation(
    bool ShouldRotate,
    string Reason,
    double TickDeclineFraction,
    double ScoreAdvantage,
    double EstimatedNetEdgeFraction,
    double MinimumMeaningfulDeclineFraction);

/// <summary>
/// Bouclier anti-surrotation : une baisse est détectée au premier tick, mais le
/// capital n'est déplacé que si le mouvement dépasse le bruit et si le nouveau
/// candidat possède un avantage estimé après frais.
/// </summary>
public static class SmartRotationPolicy
{
    public static SmartRotationEvaluation Evaluate(
        PaperPosition currentPosition,
        AnalysisResult currentAnalysis,
        AnalysisResult replacement,
        MarketQuote currentQuote,
        TradingCosts costs)
    {
        var currentLiquidation = costs.SellFill(currentQuote.Bid);
        var tickDecline = currentPosition.CurrentPrice <= 0
            ? 0
            : Math.Max(0, 1 - currentLiquidation / currentPosition.CurrentPrice);
        var meaningfulDecline = Math.Max(0.00025, currentQuote.SpreadPercent * 0.75);
        var scoreAdvantage =
            DecisionPolicy.SelectionScore(replacement) - DecisionPolicy.SelectionScore(currentAnalysis);
        var agreement = replacement.ExpertAgreement > 0
            ? replacement.ExpertAgreement
            : replacement.SourceAgreement;
        var fallbackGrossEdge =
            Math.Max(0, replacement.Momentum1) +
            Math.Max(0, replacement.Momentum3 / 3d) +
            Math.Max(0, replacement.ProbabilityUp - 0.50) * 0.025;
        var estimatedNetEdge = replacement.ExpectedMoveFraction > 0
            ? replacement.ExpectedMoveFraction - costs.RoundTripRate - currentQuote.SpreadPercent
            : fallbackGrossEdge - costs.RoundTripRate - currentQuote.SpreadPercent;

        if (tickDecline < meaningfulDecline)
            return Result(false, "recul inférieur au bruit et au spread", estimatedNetEdge);
        if (scoreAdvantage < 0.35)
            return Result(false, $"avantage de classement insuffisant ({scoreAdvantage:N2})", estimatedNetEdge);
        if (agreement < 0.58)
            return Result(false, $"accord des experts insuffisant ({agreement:P0})", estimatedNetEdge);
        if (estimatedNetEdge <= 0)
            return Result(false, $"avantage estimé négatif après coûts ({estimatedNetEdge:P2})", estimatedNetEdge);
        return Result(
            true,
            $"baisse significative {tickDecline:P2}, avantage après coûts {estimatedNetEdge:P2}",
            estimatedNetEdge);

        SmartRotationEvaluation Result(bool rotate, string reason, double edge) => new(
            rotate,
            reason,
            tickDecline,
            scoreAdvantage,
            edge,
            meaningfulDecline);
    }
}
