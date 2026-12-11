namespace Sentinelle24.Core;

public static class DecisionPolicy
{
    private static readonly HashSet<string> MajorReferences = new(
        new[] { "BTC-EUR", "ETH-EUR", "SOL-EUR" },
        StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<AnalysisResult> Rank(IEnumerable<AnalysisResult> results) =>
        results
            .OrderByDescending(result => result.IsValid)
            .ThenByDescending(SelectionScore)
            .ThenByDescending(result => result.QuoteVolume24h)
            .ThenBy(result => result.Product, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static IReadOnlyList<AnalysisResult> SelectTop(IEnumerable<AnalysisResult> results, int count)
    {
        if (count <= 0) return Array.Empty<AnalysisResult>();

        var ranked = Rank(results).Where(result => result.IsValid).ToList();
        var selected = new List<AnalysisResult>(count);
        var products = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Add(ranked.Where(IsEligible));
        return selected;

        void Add(IEnumerable<AnalysisResult> candidates)
        {
            foreach (var candidate in candidates)
            {
                if (selected.Count >= count) return;
                if (products.Add(candidate.Product)) selected.Add(candidate);
            }
        }
    }

    public static IReadOnlyList<AnalysisResult> SelectForDisplay(
        IEnumerable<AnalysisResult> results,
        int count)
    {
        if (count <= 0) return Array.Empty<AnalysisResult>();

        var ranked = Rank(results).Where(result => result.IsValid).ToList();
        var selected = new List<AnalysisResult>(count);
        var products = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Add(ranked.Where(IsValidated));
        Add(ranked.Where(IsPrudent));
        Add(ranked);
        return selected;

        void Add(IEnumerable<AnalysisResult> candidates)
        {
            foreach (var candidate in candidates)
            {
                if (selected.Count >= count) return;
                if (products.Add(candidate.Product)) selected.Add(candidate);
            }
        }
    }

    // Les marchés cotés en USDC (ajoutés pour élargir l'analyse) ne sont jamais achetés automatiquement.
    public static bool IsEligible(AnalysisResult result) =>
        !IsUsdcOnly(result.Product) && (IsValidated(result) || IsPrudent(result));

    public static bool IsUsdcOnly(string product) =>
        product.EndsWith("-USDC", StringComparison.OrdinalIgnoreCase);

    public static bool IsValidated(AnalysisResult result) =>
        !IsUsdcOnly(result.Product) && result.IsValid && result.ForecastReady &&
        result.SourceCount >= MultiSourceMarketClient.MinimumSourcesForForecast &&
        result.VenueSourceCount >= MultiSourceMarketClient.MinimumVenueSourcesForForecast &&
        result.Signal == "HAUSSE" &&
        result.DataQuality >= (result.SourceTier == "A" ? 0.75 : 0.68) &&
        result.ProbabilityUp >= 0.57 && result.Confidence >= 0.10 &&
        result.ExpertAgreement >= 0.58 && result.EstimatedNetEdgeFraction >= 0.0010 &&
        result.Momentum1 >= -0.004 && result.MomentumAcceleration >= -0.006 &&
        result.QuoteVolume24h >= 250_000 && result.Risk != "Très élevé" &&
        result.Change24h <= 0.22 &&
        LearnedScorePolicy.Passes(result, LearnedScorePolicy.ValidatedLift);

    public static bool IsPrudent(AnalysisResult result) =>
        !IsUsdcOnly(result.Product) && result.IsValid && result.ForecastReady && !IsValidated(result) &&
        result.SourceCount >= MultiSourceMarketClient.MinimumSourcesForForecast &&
        result.VenueSourceCount >= MultiSourceMarketClient.MinimumVenueSourcesForForecast &&
        result.Signal is "HAUSSE" or "NEUTRE" &&
        result.DataQuality >= (result.SourceTier == "A" ? 0.68 : 0.64) &&
        result.ProbabilityUp >= 0.54 && result.Confidence >= 0.06 &&
        result.ExpertAgreement >= 0.52 && result.EstimatedNetEdgeFraction >= -0.0010 &&
        result.Momentum1 >= -0.008 && result.MomentumAcceleration >= -0.010 &&
        result.QuoteVolume24h >= 100_000 && result.Risk != "Très élevé" &&
        result.Change24h <= 0.25 &&
        LearnedScorePolicy.Passes(result, LearnedScorePolicy.PrudentLift);

    public static string CandidateStatus(AnalysisResult result) =>
        IsValidated(result) ? "VALIDÉ" :
        IsPrudent(result) ? "PRUDENT" :
        result.IsValid && result.ForecastReady ? "OBSERVATION" : "BLOQUÉ";

    public static string EligibilityReason(AnalysisResult result)
    {
        if (!result.IsValid) return result.ErrorMessage ?? "Historique indisponible";
        if (!result.ForecastReady)
        {
            if (result.SourceCount < MultiSourceMarketClient.MinimumSourcesForForecast)
                return $"Quorum insuffisant : {result.SourceCount}/{MultiSourceMarketClient.MinimumSourcesForForecast} sources";
            if (result.VenueSourceCount < MultiSourceMarketClient.MinimumVenueSourcesForForecast)
                return $"Marchés directs insuffisants : {result.VenueSourceCount}/{MultiSourceMarketClient.MinimumVenueSourcesForForecast}";
            return "Consensus trop dispersé ou accord insuffisant";
        }
        if (IsValidated(result)) return "Validé : critères renforcés satisfaits";
        if (IsPrudent(result)) return "Prudent : taille fictive fortement réduite";
        if (result.Signal is not ("HAUSSE" or "NEUTRE")) return $"Signal {result.Signal.ToLowerInvariant()}";
        if (result.DataQuality < (result.SourceTier == "A" ? 0.68 : 0.64))
            return $"Qualité trop faible : {result.DataQuality:P0}";
        if (result.ProbabilityUp < 0.54) return $"Score trop faible : {result.ProbabilityUp:P1}";
        if (result.Confidence < 0.06) return $"Confiance trop faible : {result.Confidence:P1}";
        if (result.ExpertAgreement < 0.52) return $"Accord des experts trop faible : {result.ExpertAgreement:P0}";
        if (result.EstimatedNetEdgeFraction < -0.0010)
            return $"Marge insuffisante après coûts : {result.EstimatedNetEdgeFraction:P2}";
        if (result.Momentum1 < -0.008) return $"Dernière bougie en baisse : {result.Momentum1:P2}";
        if (result.MomentumAcceleration < -0.010) return $"Momentum en décélération : {result.MomentumAcceleration:P2}";
        if (result.QuoteVolume24h < 100_000) return $"Liquidité faible : {result.QuoteVolume24h:N0} €";
        if (result.Risk == "Très élevé") return "Risque très élevé";
        if (result.Change24h > 0.25) return $"Hausse 24 h excessive : {result.Change24h:P1}";
        if (!LearnedScorePolicy.Passes(result, LearnedScorePolicy.PrudentLift))
            return $"Score appris trop bas : {result.LearnedSuccessProbability:P1} de chances de +0,6 % net " +
                   $"(habituel {result.LearnedBaseRate:P1})";
        return "Observation : critères d’entrée incomplets";
    }

    public static double PositionSizeFactor(AnalysisResult result) =>
        IsValidated(result)
            ? result.SourceTier == "A" ? 1.0 : result.SourceTier == "B" ? 0.5 : 0
            : IsPrudent(result)
                ? result.SourceTier == "A" ? 0.35 : result.SourceTier == "B" ? 0.25 : 0
                : 0;

    public static bool IsBacktestEligible(AnalysisResult result) =>
        result.IsValid && result.Signal == "HAUSSE" && result.DataQuality >= 0.75 &&
        result.ProbabilityUp >= 0.57 && result.Confidence >= 0.10 &&
        result.ExpertAgreement >= 0.58 && result.EstimatedNetEdgeFraction >= 0.0010 &&
        result.QuoteVolume24h >= 250_000 && result.Risk != "Très élevé" &&
        result.Change24h <= 0.22 &&
        LearnedScorePolicy.Passes(result, LearnedScorePolicy.ValidatedLift);

    public static double SelectionScore(AnalysisResult result)
    {
        if (!result.IsValid) return double.MinValue;
        var liquidity = Clamp((Math.Log10(Math.Max(result.QuoteVolume24h, 1)) - 5) / 3, 0, 1);
        var riskPenalty = result.Risk switch
        {
            "Très élevé" => 2.20,
            "Élevé" => 0.95,
            "Moyen" => 0.30,
            _ => 0
        };
        var direction = (result.ProbabilityUp - 0.5) * 4;
        var candidateBonus = result.Decision == "Candidat simulation" ? 0.55 : 0;
        var regimeBonus = result.Regime == "Haussier" ? 0.30 :
                          result.Regime == "Baissier" ? -0.45 : 0;
        var pumpPenalty = Math.Max(0, Math.Abs(result.Change24h) - 0.18) * 5;
        var lowLiquidityPenalty = (1 - liquidity) * 0.90;
        var majorReferenceBonus = MajorReferences.Contains(result.Product) ? 0.20 : 0;
        var recentMomentum = Clamp(result.Momentum1 * 30, -1, 1) * 0.90;
        var acceleration = Clamp(result.MomentumAcceleration * 35, -1, 1) * 0.60;
        var expertAgreement = (result.ExpertAgreement - 0.50) * 1.20;
        var costAdjustedEdge = Clamp(result.EstimatedNetEdgeFraction * 80, -0.80, 0.80);
        return direction + result.Confidence * 1.25 + result.DataQuality * 1.10 +
               liquidity * 1.60 + candidateBonus + regimeBonus + majorReferenceBonus +
               recentMomentum + acceleration + expertAgreement + costAdjustedEdge -
               riskPenalty - pumpPenalty - lowLiquidityPenalty;
    }

    public static IReadOnlyList<AnalysisResult> MajorMarketReferences(
        IEnumerable<AnalysisResult> results) =>
        results
            .Where(result => MajorReferences.Contains(result.Product))
            .OrderBy(result => result.Product.Equals("BTC-EUR", StringComparison.OrdinalIgnoreCase) ? 0 :
                               result.Product.Equals("ETH-EUR", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ToList();

    private static double Clamp(double value, double min, double max) =>
        Math.Max(min, Math.Min(max, value));
}

/// <summary>
/// Score appris = probabilité d'un gain net ≥ 0,6 % en 15 min. Il ne se compare jamais aux seuils
/// de la probabilité de hausse (57 % / 54 %) : on le compare à la fréquence habituelle de ce gain.
/// Le même calcul sert en direct et en backtest.
/// </summary>
public static class LearnedScorePolicy
{
    /// <summary>Entrée « validée » : au moins 25 % de chances en plus que d'habitude.</summary>
    public const double ValidatedLift = 1.25;
    /// <summary>Entrée « prudente » : au moins autant de chances que d'habitude.</summary>
    public const double PrudentLift = 1.0;

    public static AnalysisResult Apply(AnalysisResult result, CalibrationModel? model, double sourceAgreement)
    {
        if (!result.IsValid || model is null || !model.IsTrained)
            return result with
            {
                LearnedSuccessProbability = double.NaN,
                LearnedBaseRate = double.NaN,
                IsProbabilityCalibrated = false
            };
        var learned = model.Predict(
            result.ProbabilityUp,
            result.ExpertAgreement,
            result.MomentumAcceleration,
            double.IsFinite(sourceAgreement) ? sourceAgreement : 0.50);
        return result with
        {
            LearnedSuccessProbability = learned,
            LearnedBaseRate = model.BaseRate,
            IsProbabilityCalibrated = true
        };
    }

    /// <summary>Sans modèle entraîné, le score appris ne bloque rien.</summary>
    public static bool Passes(AnalysisResult result, double minimumLift) =>
        !result.HasLearnedScore || result.LearnedLift >= minimumLift;
}
