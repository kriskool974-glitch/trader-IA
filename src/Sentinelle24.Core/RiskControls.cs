namespace Sentinelle24.Core;

public sealed record TradingCosts(
    double TakerFeeRate,
    double SlippageRate,
    double MakerFeeRate = -1)
{
    /// <summary>Frais « maker » (ordre limite qui attend dans le carnet) ; à défaut, ceux du « taker ».</summary>
    public double MakerRate => MakerFeeRate >= 0 ? MakerFeeRate : TakerFeeRate;

    /// <summary>
    /// Hypothèse prudente Coinbase Advanced en euros avec ordres limites : 0,40 % maker
    /// (palier d'entrée arrondi au-dessus), 0,60 % taker, 0,05 % de glissement sur les ordres au marché.
    /// </summary>
    public static TradingCosts CoinbaseMakerPaper { get; } = new(0.0060, 0.0005, 0.0040);

    /// <summary>Aller-retour avec entrée limite (maker, sans glissement) et sortie au marché (taker).</summary>
    public double MakerEntryRoundTripRate => MakerRate + TakerFeeRate + SlippageRate;

    public static TradingCosts None { get; } = new(0, 0);

    // Hypothèse prudente pour Coinbase Advanced en euros (frais « taker » du palier
    // d'entrée, arrondis au-dessus) + 0,05 % de glissement. Ce n'est pas le tarif
    // contractuel d'un compte : le vrai tarif s'affiche dans l'aperçu d'ordre Coinbase.
    public static TradingCosts ConservativePaper { get; } = new(0.0060, 0.0005);

    public void Validate()
    {
        if (!double.IsFinite(TakerFeeRate) || TakerFeeRate is < 0 or >= 0.10)
            throw new ArgumentOutOfRangeException(nameof(TakerFeeRate));
        if (!double.IsFinite(SlippageRate) || SlippageRate is < 0 or >= 0.10)
            throw new ArgumentOutOfRangeException(nameof(SlippageRate));
        if (!double.IsFinite(MakerFeeRate) || MakerFeeRate >= 0.10)
            throw new ArgumentOutOfRangeException(nameof(MakerFeeRate));
    }

    public double BuyFill(double rawAsk) => ValidPrice(rawAsk) * (1 + SlippageRate);
    public double SellFill(double rawBid) => ValidPrice(rawBid) * (1 - SlippageRate);
    public double Fee(double notional) => Math.Max(0, notional) * TakerFeeRate;
    public double RoundTripRate => 2 * (TakerFeeRate + SlippageRate);

    private static double ValidPrice(double price)
    {
        if (!double.IsFinite(price) || price <= 0)
            throw new ArgumentOutOfRangeException(nameof(price));
        return price;
    }
}

public sealed record RiskSettings(
    double RiskPerTradeFraction = 0.005,
    double MaximumPositionFraction = 0.15,
    double MaximumExposureFraction = 0.60,
    int MaximumOpenPositions = 5,
    double StopLossFraction = 0.015,
    double TakeProfitFraction = 0.045,
    double TrailingStopFraction = 0.018,
    double MaximumDailyLossFraction = 0.020,
    double MaximumDrawdownFraction = 0.10,
    int MaximumHoldingHours = 168,
    int CooldownMinutes = 360,
    double MinimumOrderAmount = 5,
    int MaximumDailyRotations = 3,
    double MaximumDailyRotationCost = 2.00,
    double MaximumPositionCorrelation = 0.85,
    int RotationConfirmationSeconds = 15,
    bool ContinuousRotationOnTickDown = true,
    bool MakerEntries = false,
    int MakerOrderTimeoutSeconds = 180,
    bool MakerTakeProfit = false,
    int MinimumHoldingMinutes = 0,
    double MinimumNetEdgeFraction = -1)
{
    public static RiskSettings Conservative { get; } = new();

    /// <summary>
    /// Réglage « frais d'abord » : entrées par ordre limite maker (au prix acheteur, annulé après 3 min),
    /// take profit en ordre limite maker, pas de rotation à chaque petite baisse, au plus 1 rotation par jour,
    /// détention minimale de 2 h avant une sortie de confort (les stops restent immédiats), et entrée
    /// seulement si le gain attendu dépasse les frais d'au moins 0,10 %.
    /// </summary>
    public static RiskSettings FeeAware { get; } = new(
        ContinuousRotationOnTickDown: false,
        MaximumDailyRotations: 1,
        MakerEntries: true,
        MakerOrderTimeoutSeconds: 180,
        MakerTakeProfit: true,
        MinimumHoldingMinutes: 120,
        MinimumNetEdgeFraction: 0.0010);

    public void Validate()
    {
        Fraction(RiskPerTradeFraction, nameof(RiskPerTradeFraction), false);
        Fraction(MaximumPositionFraction, nameof(MaximumPositionFraction), false);
        Fraction(MaximumExposureFraction, nameof(MaximumExposureFraction), false);
        Fraction(StopLossFraction, nameof(StopLossFraction), false);
        Fraction(TakeProfitFraction, nameof(TakeProfitFraction), false);
        Fraction(TrailingStopFraction, nameof(TrailingStopFraction), true);
        Fraction(MaximumDailyLossFraction, nameof(MaximumDailyLossFraction), false);
        Fraction(MaximumDrawdownFraction, nameof(MaximumDrawdownFraction), false);
        if (MaximumOpenPositions <= 0) throw new ArgumentOutOfRangeException(nameof(MaximumOpenPositions));
        if (MaximumHoldingHours <= 0) throw new ArgumentOutOfRangeException(nameof(MaximumHoldingHours));
        if (CooldownMinutes < 0) throw new ArgumentOutOfRangeException(nameof(CooldownMinutes));
        if (!double.IsFinite(MinimumOrderAmount) || MinimumOrderAmount <= 0)
            throw new ArgumentOutOfRangeException(nameof(MinimumOrderAmount));
        if (MaximumDailyRotations < 0)
            throw new ArgumentOutOfRangeException(nameof(MaximumDailyRotations));
        if (!double.IsFinite(MaximumDailyRotationCost) || MaximumDailyRotationCost < 0)
            throw new ArgumentOutOfRangeException(nameof(MaximumDailyRotationCost));
        if (!double.IsFinite(MaximumPositionCorrelation) ||
            MaximumPositionCorrelation is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(MaximumPositionCorrelation));
        if (RotationConfirmationSeconds is < 5 or > 300)
            throw new ArgumentOutOfRangeException(nameof(RotationConfirmationSeconds));
        if (MakerOrderTimeoutSeconds is < 10 or > 3_600)
            throw new ArgumentOutOfRangeException(nameof(MakerOrderTimeoutSeconds));
        if (MinimumHoldingMinutes is < 0 or > 10_080)
            throw new ArgumentOutOfRangeException(nameof(MinimumHoldingMinutes));
        if (!double.IsFinite(MinimumNetEdgeFraction))
            throw new ArgumentOutOfRangeException(nameof(MinimumNetEdgeFraction));
        if (MaximumPositionFraction > MaximumExposureFraction)
            throw new ArgumentException("La taille maximale d'une position dépasse l'exposition totale.");
    }

    private static void Fraction(double value, string name, bool allowZero)
    {
        if (!double.IsFinite(value) || value >= 1 || (allowZero ? value < 0 : value <= 0))
            throw new ArgumentOutOfRangeException(name);
    }
}

/// <summary>
/// Enveloppe immuable destinée à un futur exécuteur réel. Une fois construite
/// et transmise au composant d'exécution, ni le moteur de décision ni le module
/// d'apprentissage ne disposent d'une méthode permettant de la modifier.
/// </summary>
public sealed class HumanRiskLimits
{
    public decimal MaximumOrderAmount { get; }
    public decimal MaximumDailyLossAmount { get; }
    public decimal MaximumTotalExposureAmount { get; }
    public int MaximumOpenPositions { get; }
    public bool WithdrawalsAllowed { get; }
    public bool LeverageAllowed { get; }
    public DateTimeOffset LockedAtUtc { get; }

    public HumanRiskLimits(
        decimal maximumOrderAmount,
        decimal maximumDailyLossAmount,
        decimal maximumTotalExposureAmount,
        int maximumOpenPositions,
        DateTimeOffset lockedAtUtc)
    {
        if (maximumOrderAmount <= 0) throw new ArgumentOutOfRangeException(nameof(maximumOrderAmount));
        if (maximumDailyLossAmount <= 0) throw new ArgumentOutOfRangeException(nameof(maximumDailyLossAmount));
        if (maximumTotalExposureAmount < maximumOrderAmount)
            throw new ArgumentOutOfRangeException(nameof(maximumTotalExposureAmount));
        if (maximumOpenPositions <= 0) throw new ArgumentOutOfRangeException(nameof(maximumOpenPositions));
        if (lockedAtUtc == default) throw new ArgumentOutOfRangeException(nameof(lockedAtUtc));

        MaximumOrderAmount = maximumOrderAmount;
        MaximumDailyLossAmount = maximumDailyLossAmount;
        MaximumTotalExposureAmount = maximumTotalExposureAmount;
        MaximumOpenPositions = maximumOpenPositions;
        LockedAtUtc = lockedAtUtc;
        WithdrawalsAllowed = false;
        LeverageAllowed = false;
    }

    public string Summary =>
        $"Ordre {MaximumOrderAmount:N0} € max • perte/jour {MaximumDailyLossAmount:N0} € max • " +
        $"exposition {MaximumTotalExposureAmount:N0} € max • {MaximumOpenPositions} positions max";
}

public static class RiskManager
{
    public static double ComputeOrderAmount(
        double equity,
        double cash,
        double currentExposure,
        double entryPrice,
        double stopPrice,
        RiskSettings settings)
    {
        settings.Validate();
        if (!double.IsFinite(equity) || !double.IsFinite(cash) ||
            !double.IsFinite(currentExposure) || !double.IsFinite(entryPrice) ||
            !double.IsFinite(stopPrice) || equity <= 0 || cash <= 0 ||
            entryPrice <= 0 || stopPrice <= 0 || stopPrice >= entryPrice)
            return 0;

        var stopDistance = (entryPrice - stopPrice) / entryPrice;
        var riskBudget = equity * settings.RiskPerTradeFraction;
        var riskSized = riskBudget / stopDistance;
        var positionCap = equity * settings.MaximumPositionFraction;
        var exposureCapacity = Math.Max(
            0,
            equity * settings.MaximumExposureFraction - currentExposure);
        var amount = Math.Min(
            Math.Min(riskSized, positionCap),
            Math.Min(exposureCapacity, cash));
        return amount >= settings.MinimumOrderAmount ? amount : 0;
    }

    public static string? EntryBlockReason(
        double currentDrawdown,
        double dailyProfitLoss,
        double sessionStartEquity,
        int openPositions,
        RiskSettings settings)
    {
        settings.Validate();
        if (currentDrawdown >= settings.MaximumDrawdownFraction)
            return "drawdown maximal atteint";
        if (sessionStartEquity > 0 &&
            dailyProfitLoss <= -sessionStartEquity * settings.MaximumDailyLossFraction)
            return "perte journalière maximale atteinte";
        if (openPositions >= settings.MaximumOpenPositions)
            return "nombre maximal de positions atteint";
        return null;
    }
}
