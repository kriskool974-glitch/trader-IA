namespace Sentinelle24.Core;

public sealed record Candle(long UnixTime, double Low, double High, double Open, double Close, double Volume)
{
    public DateTimeOffset UtcTime => DateTimeOffset.FromUnixTimeSeconds(UnixTime);
}

public sealed record MarketProduct(
    string Id,
    string BaseCurrency,
    string QuoteCurrency,
    string Status,
    double ReferenceVolume24h = 0);

public sealed record MarketQuote(
    string Product,
    double Bid,
    double Ask,
    double Last,
    DateTimeOffset TimestampUtc,
    string Source,
    double? MirrorMid = null,
    string? MirrorSource = null,
    double? SecondaryMirrorMid = null,
    string? SecondaryMirrorSource = null)
{
    public double Mid => Bid > 0 && Ask > 0 ? (Bid + Ask) / 2d : Last;
    public double SpreadPercent => Mid <= 0 ? 0 : Math.Max(0, Ask - Bid) / Mid;
    public double MirrorDeviationPercent =>
        new[]
        {
            MirrorMid is > 0 && Mid > 0 ? Math.Abs(MirrorMid.Value / Mid - 1) : 0,
            SecondaryMirrorMid is > 0 && Mid > 0 ? Math.Abs(SecondaryMirrorMid.Value / Mid - 1) : 0,
            MirrorMid is > 0 && SecondaryMirrorMid is > 0
                ? Math.Abs(SecondaryMirrorMid.Value / MirrorMid.Value - 1)
                : 0
        }.Max();
    public bool IsFresh(DateTimeOffset nowUtc, TimeSpan maximumAge) =>
        Bid > 0 && Ask > 0 && TimestampUtc > DateTimeOffset.MinValue &&
        maximumAge >= TimeSpan.Zero && TimestampUtc <= nowUtc &&
        nowUtc - TimestampUtc <= maximumAge;
}

public sealed record AnalysisResult(
    string Product,
    bool IsValid,
    double LastPrice,
    double ProbabilityUp,
    double Confidence,
    string Signal,
    string Regime,
    string Risk,
    double Score,
    DateTimeOffset LastCandleUtc,
    string? ErrorMessage = null,
    double Rsi = double.NaN,
    double Change24h = 0,
    double QuoteVolume24h = 0,
    double DataQuality = 0,
    string Decision = "Indisponible",
    double AtrPercent = 0,
    double Volatility = 0,
    bool IsProbabilityCalibrated = false,
    int SourceCount = 0,
    double SourceAgreement = 0,
    double SourceDispersion = 0,
    string SourceNames = "",
    DateTimeOffset ConsensusUtc = default,
    bool ForecastReady = false,
    int VenueSourceCount = 0,
    string SourceTier = "BLOQUÉ",
    double Momentum1 = 0,
    double Momentum3 = 0,
    double MomentumAcceleration = 0,
    double ExpertAgreement = 0,
    double ExpectedMoveFraction = 0,
    double EstimatedNetEdgeFraction = 0,
    string StrategyProfile = "Analyse technique classique",
    string IntelligenceSummary = "",
    double LearnedSuccessProbability = double.NaN,
    double LearnedBaseRate = double.NaN)
{
    /// <summary>Vrai quand le modèle appris est entraîné et a noté ce marché.</summary>
    public bool HasLearnedScore =>
        double.IsFinite(LearnedSuccessProbability) && double.IsFinite(LearnedBaseRate) && LearnedBaseRate > 0;

    /// <summary>
    /// Chance apprise d'un gain net d'au moins +0,6 % en 15 min, divisée par la fréquence observée
    /// de ce gain : 1 = marché ordinaire, 1,25 = 25 % de chances en plus que d'habitude.
    /// </summary>
    public double LearnedLift => HasLearnedScore ? LearnedSuccessProbability / LearnedBaseRate : double.NaN;

    // Compatibilité avec les versions antérieures : ProbabilityUp reste le nom
    // sérialisé, mais la valeur est un indice directionnel heuristique, pas une
    // probabilité statistiquement calibrée de gain.
    public double DirectionalIndex => ProbabilityUp;

    public static AnalysisResult FromError(string product, string message) =>
        new(product, false, 0, 0, 0, "ERREUR", "—", "—", double.MinValue, default, message);
}

public sealed record PaperPosition(
    string Product,
    double Quantity,
    double EntryPrice,
    double CurrentPrice,
    DateTimeOffset OpenedAt,
    DateTimeOffset LastQuoteAt,
    string QuoteSource,
    double EntryFee = 0,
    double EstimatedExitFee = 0,
    double StopPrice = 0,
    double TargetPrice = 0,
    double TrailingStopPrice = 0,
    double HighestPrice = 0,
    DecisionOrigin Origin = DecisionOrigin.Hybrid)
{
    public double Invested => Quantity * EntryPrice + EntryFee;
    public double CurrentValue => Math.Max(0, Quantity * CurrentPrice - EstimatedExitFee);
    public double ProfitLoss => CurrentValue - Invested;
    public double ProfitLossPercent => Invested == 0 ? 0 : ProfitLoss / Invested;
}

public enum DecisionOrigin
{
    Ai,
    Human,
    Hybrid
}

public enum PaperExitReason
{
    Manual,
    StopLoss,
    TakeProfit,
    TrailingStop,
    SignalDeterioration,
    MaximumHoldingPeriod,
    EndOfBacktest
}

public sealed record PaperTrade(
    string Product,
    DateTimeOffset OpenedAt,
    DateTimeOffset ClosedAt,
    double Quantity,
    double EntryPrice,
    double ExitPrice,
    double EntryFee,
    double ExitFee,
    double NetProfitLoss,
    PaperExitReason ExitReason,
    DecisionOrigin Origin = DecisionOrigin.Hybrid)
{
    public double Return => Quantity * EntryPrice + EntryFee <= 0
        ? 0
        : NetProfitLoss / (Quantity * EntryPrice + EntryFee);
}
