namespace Sentinelle24.Core;

/// <summary>Unité dans laquelle l'utilisateur règle un stop loss ou un take profit.</summary>
public enum ProtectionUnit
{
    /// <summary>Prix de déclenchement en euros.</summary>
    Price,
    /// <summary>Écart en pourcentage par rapport au prix d'entrée (0,02 = 2 %).</summary>
    Percent,
    /// <summary>Perte maximale (stop) ou gain visé (take profit) en euros, frais compris.</summary>
    Euros
}

public sealed record ProtectionInput(bool Enabled, ProtectionUnit Unit, double Value)
{
    public static ProtectionInput Off { get; } = new(false, ProtectionUnit.Percent, 0);
}

public enum TicketOrderType
{
    /// <summary>Exécution immédiate au meilleur prix vendeur.</summary>
    Market,
    /// <summary>Achat seulement si le prix vendeur descend jusqu'à la limite.</summary>
    Limit
}

public sealed record TradeTicketRequest(
    string Product,
    TicketOrderType OrderType,
    double Amount,
    double Ask,
    double Bid,
    double? LimitPrice,
    ProtectionInput StopLoss,
    ProtectionInput TakeProfit,
    double TrailingStopFraction = 0);

/// <summary>
/// Résultat chiffré d'un ticket d'ordre fictif : ce que l'utilisateur voit avant de confirmer.
/// Tous les montants en euros incluent les frais et le glissement simulés.
/// </summary>
public sealed record TradeTicketPlan(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    double ReferencePrice,
    double EstimatedFill,
    double Quantity,
    double EntryFee,
    double StopPrice,
    double TargetPrice,
    double StopLossFraction,
    double TakeProfitFraction,
    double LossAtStop,
    double GainAtTarget,
    double BreakEvenPrice,
    double RewardToRisk);

public static class TradeTicketCalculator
{
    /// <summary>Parts du capital proposées en un clic, comme sur les applis de trading mobiles.</summary>
    public static IReadOnlyList<double> QuickShares { get; } = new[] { 0.10, 0.20, 0.50, 0.90 };

    public static double AmountFromShare(double availableCash, double share) =>
        !double.IsFinite(availableCash) || availableCash <= 0 || !double.IsFinite(share) || share <= 0
            ? 0
            : Math.Floor(availableCash * Math.Min(1, share) * 100) / 100;

    public static TradeTicketPlan Plan(
        TradeTicketRequest request,
        TradingCosts costs,
        double availableCash,
        double minimumAmount = 5)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(costs);
        var errors = new List<string>();
        var warnings = new List<string>();

        if (string.IsNullOrWhiteSpace(request.Product)) errors.Add("Choisissez un marché.");
        if (!double.IsFinite(request.Amount) || request.Amount <= 0)
            errors.Add("Indiquez un montant.");
        else if (request.Amount < minimumAmount)
            errors.Add($"Montant minimum : {minimumAmount:0.##} €.");
        if (double.IsFinite(request.Amount) && request.Amount > availableCash + 0.000001)
            errors.Add("Argent fictif disponible insuffisant.");
        if (!double.IsFinite(request.Ask) || request.Ask <= 0 ||
            !double.IsFinite(request.Bid) || request.Bid <= 0 || request.Ask < request.Bid)
            errors.Add("Aucun cours acheteur/vendeur valable pour ce marché.");
        if (!double.IsFinite(request.TrailingStopFraction) ||
            request.TrailingStopFraction is < 0 or >= 1)
            errors.Add("Stop suiveur invalide.");

        var reference = request.Ask;
        if (request.OrderType == TicketOrderType.Limit)
        {
            if (request.LimitPrice is not { } limit || !double.IsFinite(limit) || limit <= 0)
                errors.Add("Indiquez le prix limite.");
            else
            {
                reference = limit;
                if (request.Ask > 0 && limit >= request.Ask)
                    warnings.Add("Le prix limite est au-dessus du prix vendeur : l'ordre partira tout de suite.");
                if (request.Ask > 0 && limit < request.Ask * 0.80)
                    warnings.Add("Le prix limite est très loin du cours actuel : l'ordre risque de ne jamais partir.");
            }
        }

        if (errors.Count > 0)
            return Invalid(errors, warnings, reference);

        var fill = costs.BuyFill(reference);
        var quantity = request.Amount / (fill * (1 + costs.TakerFeeRate));
        var notional = quantity * fill;
        var entryFee = costs.Fee(notional);
        var debit = notional + entryFee;
        // Prix brut auquel une vente rendrait exactement la mise (frais et glissement compris).
        var breakEven = debit / (quantity * (1 - costs.SlippageRate) * (1 - costs.TakerFeeRate));

        var stopPrice = ResolveStop(request.StopLoss, fill, quantity, debit, costs, errors);
        var targetPrice = ResolveTarget(request.TakeProfit, fill, quantity, debit, costs, errors);
        if (errors.Count > 0)
            return Invalid(errors, warnings, reference);

        if (stopPrice > 0 && request.Bid > 0 && stopPrice >= request.Bid && request.OrderType == TicketOrderType.Market)
            warnings.Add("Le stop loss est au-dessus du prix acheteur actuel : il se déclencherait immédiatement.");
        if (targetPrice > 0 && targetPrice <= breakEven)
            warnings.Add("Le take profit ne couvre pas les frais : la vente à l'objectif serait perdante.");
        if (!request.StopLoss.Enabled && request.TrailingStopFraction <= 0)
            warnings.Add("Aucun stop loss : la perte n'est pas limitée.");

        var lossAtStop = stopPrice > 0 ? NetResult(stopPrice, quantity, debit, costs) : -debit;
        var gainAtTarget = targetPrice > 0 ? NetResult(targetPrice, quantity, debit, costs) : 0;
        var rewardToRisk = stopPrice > 0 && targetPrice > 0 && lossAtStop < 0
            ? gainAtTarget / Math.Abs(lossAtStop)
            : 0;
        if (rewardToRisk is > 0 and < 1)
            warnings.Add("Le gain visé est plus petit que la perte acceptée.");

        return new TradeTicketPlan(
            true,
            errors,
            warnings,
            reference,
            fill,
            quantity,
            entryFee,
            stopPrice,
            targetPrice,
            stopPrice > 0 ? Math.Clamp(1 - stopPrice / fill, 0, 0.99) : 0,
            targetPrice > 0 ? Math.Max(0, targetPrice / fill - 1) : 0,
            lossAtStop,
            gainAtTarget,
            breakEven,
            rewardToRisk);
    }

    /// <summary>Résultat net en euros si toute la position est vendue au prix brut <paramref name="rawBid"/>.</summary>
    public static double NetResult(double rawBid, double quantity, double debit, TradingCosts costs)
    {
        var proceedsGross = quantity * rawBid * (1 - costs.SlippageRate);
        return proceedsGross - costs.Fee(proceedsGross) - debit;
    }

    private static double ResolveStop(
        ProtectionInput input, double fill, double quantity, double debit, TradingCosts costs, List<string> errors)
    {
        if (!input.Enabled) return 0;
        if (!double.IsFinite(input.Value) || input.Value <= 0)
        {
            errors.Add("Valeur du stop loss invalide.");
            return 0;
        }
        var price = input.Unit switch
        {
            ProtectionUnit.Price => input.Value,
            ProtectionUnit.Percent => fill * (1 - input.Value),
            _ => PriceForResult(-input.Value, quantity, debit, costs)
        };
        if (!double.IsFinite(price) || price <= 0)
        {
            errors.Add("La perte maximale dépasse la mise : stop loss impossible.");
            return 0;
        }
        if (price >= fill)
        {
            errors.Add("Le stop loss doit être sous le prix d'achat.");
            return 0;
        }
        return price;
    }

    private static double ResolveTarget(
        ProtectionInput input, double fill, double quantity, double debit, TradingCosts costs, List<string> errors)
    {
        if (!input.Enabled) return 0;
        if (!double.IsFinite(input.Value) || input.Value <= 0)
        {
            errors.Add("Valeur du take profit invalide.");
            return 0;
        }
        var price = input.Unit switch
        {
            ProtectionUnit.Price => input.Value,
            ProtectionUnit.Percent => fill * (1 + input.Value),
            _ => PriceForResult(input.Value, quantity, debit, costs)
        };
        if (!double.IsFinite(price) || price <= fill)
        {
            errors.Add("Le take profit doit être au-dessus du prix d'achat.");
            return 0;
        }
        return price;
    }

    // Prix brut de vente qui produit exactement le résultat net demandé (frais compris).
    private static double PriceForResult(double result, double quantity, double debit, TradingCosts costs) =>
        (debit + result) / (quantity * (1 - costs.SlippageRate) * (1 - costs.TakerFeeRate));

    private static TradeTicketPlan Invalid(List<string> errors, List<string> warnings, double reference) =>
        new(false, errors, warnings, reference, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
}
