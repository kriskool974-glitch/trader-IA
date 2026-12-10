namespace Sentinelle24.Core;

public sealed class PredictionEngine
{
    private readonly TradingCosts _costs;

    // Les coûts retranchés du mouvement attendu suivent la plateforme d'exécution
    // (Coinbase par défaut). Ils restent injectables pour tester la logique seule.
    public PredictionEngine(TradingCosts? costs = null)
    {
        _costs = costs ?? TradingCosts.ConservativePaper;
        _costs.Validate();
    }

    public TradingCosts Costs => _costs;

    private const int MinimumCandles = 80;

    public AnalysisResult Analyse(
        string product,
        IReadOnlyList<Candle> candles,
        int granularitySeconds = 3600,
        DateTimeOffset? nowUtc = null)
    {
        if (granularitySeconds <= 0)
            return AnalysisResult.FromError(product, "Granularité invalide.");

        var usable = candles
            .Where(IsUsable)
            .GroupBy(candle => candle.UnixTime)
            .Select(group => group.Last())
            .OrderBy(candle => candle.UnixTime)
            .ToList();

        if (usable.Count < MinimumCandles)
            return AnalysisResult.FromError(
                product,
                $"Historique insuffisant ({usable.Count}/{MinimumCandles} bougies valides).");

        var closes = usable.Select(candle => candle.Close).ToArray();
        var highs = usable.Select(candle => candle.High).ToArray();
        var lows = usable.Select(candle => candle.Low).ToArray();
        var volumes = usable.Select(candle => candle.Volume).ToArray();

        var rsi = Indicators.Rsi(closes, 14);
        var ema12 = Indicators.Ema(closes, 12);
        var ema20 = Indicators.Ema(closes, 20);
        var ema26 = Indicators.Ema(closes, 26);
        var ema50 = Indicators.Ema(closes, 50);
        var atr = Indicators.Atr(highs, lows, closes, 14);
        var volatility = Indicators.StdDevReturns(closes, 20);

        var last = closes.Length - 1;
        var price = closes[last];
        if (!double.IsFinite(price) || price <= 0)
            return AnalysisResult.FromError(product, "Prix invalide.");

        var macdPct = (ema12[last] - ema26[last]) / price;
        var trend20 = price / ema20[last] - 1;
        var trend50 = price / ema50[last] - 1;
        var atrPct = atr[last] / price;
        var momentum1 = price / closes[last - 1] - 1;
        var momentum3 = price / closes[last - 3] - 1;
        var momentum8 = price / closes[last - 8] - 1;
        var momentumAcceleration = momentum1 - momentum3 / 3d;
        var volumeRatio = Indicators.VolumeRatio(volumes, 20);
        var rangeStart = Math.Max(0, last - 20);
        var recentLow = lows.Skip(rangeStart).Take(last - rangeStart).DefaultIfEmpty(price).Min();
        var recentHigh = highs.Skip(rangeStart).Take(last - rangeStart).DefaultIfEmpty(price).Max();
        var rangePosition = recentHigh <= recentLow
            ? 0.50
            : Clamp((price - recentLow) / (recentHigh - recentLow), 0, 1);
        var intelligence = GoldenEyeIntelligence.Evaluate(
            rsi[last],
            macdPct,
            trend20,
            trend50,
            momentum1,
            momentum3,
            momentum8,
            volumeRatio,
            atrPct,
            volatility,
            rangePosition);

        var periods24h = Math.Max(
            1,
            (int)Math.Round(86400d / granularitySeconds));
        var referenceIndex = Math.Max(0, last - periods24h);
        var change24h = closes[referenceIndex] <= 0
            ? 0
            : price / closes[referenceIndex] - 1;
        var volumeStart = Math.Max(0, usable.Count - periods24h);
        var quoteVolume24h = usable
            .Skip(volumeStart)
            .Sum(candle =>
                candle.Volume *
                ((candle.High + candle.Low + candle.Close) / 3d));

        var dataQuality = ComputeDataQuality(
            usable,
            granularitySeconds,
            nowUtc ?? DateTimeOffset.UtcNow);
        var liquidityFactor = Clamp(
            (Math.Log10(Math.Max(quoteVolume24h, 1)) - 5) / 3,
            0,
            1);

        var technicalScore =
            0.75 * NormalizeRsi(rsi[last]) +
            1.35 * Clamp(macdPct * 65, -1, 1) +
            0.95 * Clamp(trend20 * 16, -1, 1) +
            0.70 * Clamp(trend50 * 10, -1, 1) +
            0.80 * Clamp(momentum3 * 16, -1, 1) +
            0.60 * Clamp(momentum8 * 10, -1, 1) +
            0.25 * Clamp(volumeRatio - 1, -1, 1) +
            1.10 * intelligence.Composite;

        technicalScore -= Math.Max(0, atrPct - 0.020) * 20;
        technicalScore -= Math.Max(0, volatility - 0.030) * 14;
        technicalScore -= Math.Max(0, Math.Abs(change24h) - 0.18) * 4;
        var score =
            technicalScore * (0.70 + 0.30 * dataQuality) -
            (1 - dataQuality) * 1.10 -
            (1 - liquidityFactor) * 0.75;

        // L'ancien calcul appliquait la sigmoïde au score brut et saturait presque
        // tous les marchés à 99-100 %. L'échelle 3,2 conserve une vraie dispersion.
        var probabilityUp = 1.0 / (1.0 + Math.Exp(-(score / 3.2)));
        var confidence = Clamp(
            Math.Abs(probabilityUp - 0.5) *
            2 *
            dataQuality *
            (0.55 + 0.45 * liquidityFactor),
            0,
            1);
        var signal = dataQuality < 0.55
            ? "DONNÉES FAIBLES"
            : probabilityUp >= 0.57
                ? "HAUSSE"
                : probabilityUp <= 0.43
                    ? "BAISSE"
                    : "NEUTRE";
        var regime = trend20 > 0.015 && trend50 > 0
            ? "Haussier"
            : trend20 < -0.015 && trend50 < 0
                ? "Baissier"
                : "Latéral";
        var risk = atrPct >= 0.05 || volatility >= 0.06
            ? "Très élevé"
            : atrPct >= 0.03 || volatility >= 0.04
                ? "Élevé"
                : atrPct >= 0.018
                    ? "Moyen"
                    : "Modéré";

        var decision = dataQuality < 0.70
            ? "Données à vérifier"
            : signal == "HAUSSE" &&
              confidence >= 0.10 &&
              risk != "Très élevé" &&
              quoteVolume24h >= 250_000 &&
              change24h <= 0.22
                ? "Candidat simulation"
                : signal == "BAISSE"
                    ? "Éviter / baisse"
                    : "Attendre";

        return new AnalysisResult(
            product,
            true,
            price,
            probabilityUp,
            confidence,
            signal,
            regime,
            risk,
            score,
            usable[last].UtcTime,
            null,
            rsi[last],
            change24h,
            quoteVolume24h,
            dataQuality,
            decision,
            atrPct,
            volatility,
            IsProbabilityCalibrated: false,
            Momentum1: momentum1,
            Momentum3: momentum3,
            MomentumAcceleration: momentumAcceleration,
            ExpertAgreement: intelligence.ExpertAgreement,
            ExpectedMoveFraction: intelligence.ExpectedMoveFraction,
            EstimatedNetEdgeFraction:
                intelligence.ExpectedMoveFraction - _costs.RoundTripRate,
            StrategyProfile: intelligence.Profile,
            IntelligenceSummary: intelligence.Summary);
    }

    public AnalysisResult ApplyConsensus(
        AnalysisResult technical,
        MarketConsensus? consensus,
        CalibrationModel? calibration = null)
    {
        if (!technical.IsValid) return technical;
        if (consensus is null)
            return technical with
            {
                Confidence = 0,
                Signal = "SOURCES INSUFF.",
                Decision = $"Prévision bloquée (0/{MultiSourceMarketClient.MinimumSourcesForForecast} sources)",
                DataQuality = technical.DataQuality * 0.50,
                SourceCount = 0,
                VenueSourceCount = 0,
                SourceTier = "BLOQUÉ",
                ForecastReady = false
            };

        var sourceDirection = Clamp(consensus.MedianChange24h * 18, -1, 1);
        var agreementDirection = consensus.MedianChange24h > 0.001
            ? consensus.DirectionAgreement - 0.5
            : consensus.MedianChange24h < -0.001
                ? -(consensus.DirectionAgreement - 0.5)
                : 0;
        var score =
            technical.Score * 0.78 +
            sourceDirection * 1.05 +
            agreementDirection * 1.30;
        // La probabilité de hausse reste celle du consensus : c'est elle que comparent les seuils 57 % / 54 %.
        // Le modèle appris (gain net ≥ 0,6 % en 15 min) est un critère séparé, avec ses propres seuils.
        var probabilityUp = 1.0 / (1.0 + Math.Exp(-(score / 3.2)));
        var dataQuality = Math.Min(technical.DataQuality, consensus.Quality);
        var signalQualityFloor = consensus.SourceCount >= MultiSourceMarketClient.HighConfidenceSourceCount
            ? 0.65
            : 0.64;
        var candidateQualityFloor = consensus.SourceCount >= MultiSourceMarketClient.HighConfidenceSourceCount
            ? 0.75
            : 0.68;
        var confidence = Clamp(
            Math.Abs(probabilityUp - 0.5) * 2 *
            dataQuality *
            (0.45 + 0.55 * consensus.DirectionAgreement),
            0,
            1);
        var expertAgreement = Clamp(
            technical.ExpertAgreement * 0.72 + consensus.DirectionAgreement * 0.28,
            0,
            1);
        var expectedMove = technical.ExpectedMoveFraction * (0.65 + 0.35 * consensus.DirectionAgreement);
        var estimatedNetEdge = expectedMove - _costs.RoundTripRate;
        var ready = consensus.IsForecastReady;
        var signal = !ready
            ? "SOURCES INSUFF."
            : dataQuality < signalQualityFloor
                ? "DONNÉES FAIBLES"
                : probabilityUp >= 0.57
                    ? "HAUSSE"
                    : probabilityUp <= 0.43
                        ? "BAISSE"
                        : "NEUTRE";
        var decision = !ready
            ? consensus.SourceCount >= MultiSourceMarketClient.WatchOnlySourceCount
                ? $"Surveillance uniquement ({consensus.SourceCount} sources, {consensus.EffectiveVenueSourceCount} directes)"
                : $"Prévision bloquée ({consensus.SourceCount}/{MultiSourceMarketClient.MinimumSourcesForForecast} sources)"
            : dataQuality < candidateQualityFloor
                ? "Données à vérifier"
                : signal == "HAUSSE" && confidence >= 0.10 &&
                  expertAgreement >= 0.58 && estimatedNetEdge >= 0.0010 &&
                  technical.Risk != "Très élevé" &&
                  technical.QuoteVolume24h >= 250_000 &&
                  technical.Change24h <= 0.22
                    ? "Candidat simulation"
                    : signal == "BAISSE"
                        ? "Éviter / baisse"
                        : "Attendre";

        var combined = technical with
        {
            ProbabilityUp = probabilityUp,
            Confidence = confidence,
            Signal = signal,
            Score = score,
            DataQuality = dataQuality,
            Decision = decision,
            SourceCount = consensus.SourceCount,
            SourceAgreement = consensus.DirectionAgreement,
            SourceDispersion = consensus.Dispersion,
            SourceNames = string.Join(", ", consensus.Sources),
            ConsensusUtc = consensus.ObservedAtUtc,
            ForecastReady = ready,
            VenueSourceCount = consensus.EffectiveVenueSourceCount,
            SourceTier = consensus.ConfidenceTier,
            ExpertAgreement = expertAgreement,
            ExpectedMoveFraction = expectedMove,
            EstimatedNetEdgeFraction = estimatedNetEdge,
            StrategyProfile = GoldenEyeIntelligence.ProfileName,
            IntelligenceSummary =
                $"{technical.IntelligenceSummary}; consensus multi-source {consensus.DirectionAgreement:P0}, " +
                $"mouvement brut estimé {expectedMove:P2}, marge après coûts {estimatedNetEdge:P2}"
        };
        return LearnedScorePolicy.Apply(combined, calibration, consensus.DirectionAgreement);
    }

    private static double ComputeDataQuality(
        IReadOnlyList<Candle> candles,
        int granularitySeconds,
        DateTimeOffset nowUtc)
    {
        var start = Math.Max(1, candles.Count - 100);
        var expected = candles.Count - start;
        var regular = 0;
        for (var index = start; index < candles.Count; index++)
        {
            var gap = candles[index].UnixTime - candles[index - 1].UnixTime;
            if (gap >= granularitySeconds * 0.5 &&
                gap <= granularitySeconds * 1.5)
                regular++;
        }

        var completeness = expected <= 0
            ? 0
            : regular / (double)expected;
        var ageSeconds = Math.Max(
            0,
            (nowUtc - candles[^1].UtcTime).TotalSeconds);
        var freshness = ageSeconds <= granularitySeconds * 2.5
            ? 1.0
            : ageSeconds <= granularitySeconds * 6.0
                ? 0.60
                : 0.25;
        return Clamp(completeness * freshness, 0, 1);
    }

    private static bool IsUsable(Candle candle) =>
        candle.UnixTime > 0 &&
        double.IsFinite(candle.Low) &&
        double.IsFinite(candle.High) &&
        double.IsFinite(candle.Open) &&
        double.IsFinite(candle.Close) &&
        double.IsFinite(candle.Volume) &&
        candle.Low > 0 &&
        candle.High >= candle.Low &&
        candle.Open >= candle.Low &&
        candle.Open <= candle.High &&
        candle.Close >= candle.Low &&
        candle.Close <= candle.High &&
        candle.Volume >= 0;

    private static double NormalizeRsi(double value)
    {
        if (double.IsNaN(value)) return 0;
        var centered = Clamp((value - 50) / 20, -1, 1);
        if (value > 78) centered -= (value - 78) / 15;
        if (value < 22) centered += (22 - value) / 15;
        return Clamp(centered, -1, 1);
    }

    private static double Clamp(double value, double min, double max) =>
        Math.Max(min, Math.Min(max, value));
}
