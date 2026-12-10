namespace Sentinelle24.Core;

public enum TradeSide
{
    /// <summary>Achat : gagne quand le prix monte.</summary>
    Long,
    /// <summary>Vente à découvert : gagne quand le prix baisse.</summary>
    Short
}

public enum LeveragedExitReason
{
    Manual,
    StopLoss,
    TakeProfit,
    Liquidation,
    AgentDecision
}

/// <summary>Hypothèses de simulation des contrats à levier (type futures Coinbase Europe).</summary>
public sealed record LeverageSettings(
    double MaximumLeverage = 10,
    double FeeRate = 0.0005,
    double SlippageRate = 0.0005,
    double MaintenanceMarginRate = 0.005,
    double FundingRatePerHour = 0.0000125)
{
    // Hypothèse prudente : 0,05 % de frais par ordre, 0,05 % de glissement, marge de maintien 0,5 %,
    // financement 0,01 % par tranche de 8 h. Les vrais tarifs s'affichent dans l'aperçu d'ordre Coinbase.
    public static LeverageSettings CoinbaseFuturesPaper { get; } = new();
}

public sealed record LeveragedPosition(
    Guid Id,
    string Product,
    TradeSide Side,
    double Leverage,
    double Margin,
    double Quantity,
    double EntryPrice,
    double StopPrice,
    double TargetPrice,
    double LiquidationPrice,
    DateTimeOffset OpenedAt,
    double EntryFee,
    double FundingPaid,
    double MarkPrice,
    DateTimeOffset LastUpdate,
    string Owner)
{
    public double Notional => Quantity * EntryPrice;
    public double Direction => Side == TradeSide.Long ? 1 : -1;
    /// <summary>Résultat latent hors frais de sortie : quantité × écart de prix dans le bon sens − financement.</summary>
    public double UnrealizedProfitLoss => Direction * (MarkPrice - EntryPrice) * Quantity - FundingPaid;
    public double ReturnOnMargin => Margin <= 0 ? 0 : UnrealizedProfitLoss / Margin;
}

public sealed record LeveragedTrade(
    string Product,
    TradeSide Side,
    double Leverage,
    double Margin,
    double EntryPrice,
    double ExitPrice,
    double NetProfitLoss,
    LeveragedExitReason Reason,
    DateTimeOffset OpenedAt,
    DateTimeOffset ClosedAt,
    string Owner);

public sealed record LeveragedBookState(
    string Name,
    double InitialCash,
    double Cash,
    IReadOnlyList<LeveragedPosition> Positions,
    IReadOnlyList<LeveragedTrade> Trades);

/// <summary>
/// Compte fictif à levier : achat ou vente à découvert, marge, prix de liquidation,
/// stop loss / take profit et frais de financement. Aucun lien avec un compte réel.
/// </summary>
public sealed class LeveragedPaperBook
{
    public const int MaximumPositions = 10;
    private readonly List<LeveragedPosition> _positions = new();
    private readonly List<LeveragedTrade> _trades = new();

    public LeveragedPaperBook(string name, double initialCash, LeverageSettings? settings = null)
    {
        if (!double.IsFinite(initialCash) || initialCash <= 0) throw new ArgumentOutOfRangeException(nameof(initialCash));
        Name = name;
        InitialCash = initialCash;
        Cash = initialCash;
        Settings = settings ?? LeverageSettings.CoinbaseFuturesPaper;
    }

    public string Name { get; }
    public double InitialCash { get; private set; }
    public double Cash { get; private set; }
    public LeverageSettings Settings { get; }
    public IReadOnlyList<LeveragedPosition> Positions => _positions;
    public IReadOnlyList<LeveragedTrade> Trades => _trades;
    public double UsedMargin => _positions.Sum(position => position.Margin);
    public double Equity => Cash + _positions.Sum(position => position.Margin + position.UnrealizedProfitLoss);
    public double RealizedProfitLoss => _trades.Sum(trade => trade.NetProfitLoss);

    /// <summary>Prix auquel la marge est épuisée (moins la marge de maintien).</summary>
    public static double LiquidationPrice(TradeSide side, double entry, double leverage, double maintenanceRate) =>
        side == TradeSide.Long
            ? entry * (1 - 1 / leverage + maintenanceRate)
            : entry * (1 + 1 / leverage - maintenanceRate);

    public bool TryOpen(
        string product,
        TradeSide side,
        double margin,
        double leverage,
        double bid,
        double ask,
        double stopPrice,
        double targetPrice,
        DateTimeOffset now,
        string owner,
        out LeveragedPosition? position,
        out string error)
    {
        position = null;
        error = "";
        if (string.IsNullOrWhiteSpace(product)) error = "Marché manquant.";
        else if (!double.IsFinite(margin) || margin <= 0) error = "Mise (marge) invalide.";
        else if (margin > Cash + 0.000001) error = "Argent fictif disponible insuffisant pour cette marge.";
        else if (!double.IsFinite(leverage) || leverage < 1 || leverage > Settings.MaximumLeverage)
            error = $"Effet de levier entre x1 et x{Settings.MaximumLeverage:0}.";
        else if (!double.IsFinite(bid) || !double.IsFinite(ask) || bid <= 0 || ask <= 0 || ask < bid)
            error = "Aucun cours acheteur/vendeur valable.";
        else if (_positions.Count >= MaximumPositions) error = $"Maximum {MaximumPositions} positions à levier.";
        if (error.Length > 0) return false;

        var raw = side == TradeSide.Long ? ask : bid;
        var entry = side == TradeSide.Long ? raw * (1 + Settings.SlippageRate) : raw * (1 - Settings.SlippageRate);
        var notional = margin * leverage;
        var fee = notional * Settings.FeeRate;
        if (margin + fee > Cash + 0.000001)
        {
            error = "Argent fictif insuffisant pour la marge et les frais.";
            return false;
        }
        var liquidation = LiquidationPrice(side, entry, leverage, Settings.MaintenanceMarginRate);
        if (stopPrice > 0 && (side == TradeSide.Long ? stopPrice >= entry : stopPrice <= entry))
        {
            error = side == TradeSide.Long ? "Le stop loss d'un achat doit être sous le prix d'entrée." : "Le stop loss d'une vente doit être au-dessus du prix d'entrée.";
            return false;
        }
        if (targetPrice > 0 && (side == TradeSide.Long ? targetPrice <= entry : targetPrice >= entry))
        {
            error = side == TradeSide.Long ? "Le take profit d'un achat doit être au-dessus du prix d'entrée." : "Le take profit d'une vente doit être sous le prix d'entrée.";
            return false;
        }
        Cash -= margin + fee;
        position = new LeveragedPosition(
            Guid.NewGuid(), product.ToUpperInvariant(), side, leverage, margin, notional / entry, entry,
            Math.Max(0, stopPrice), Math.Max(0, targetPrice), liquidation, now, fee, 0, entry, now, owner);
        _positions.Add(position);
        return true;
    }

    /// <summary>Met à jour les prix, le financement, et ferme ce qui touche stop, objectif ou liquidation.</summary>
    public IReadOnlyList<LeveragedTrade> Mark(IReadOnlyDictionary<string, MarketQuote> quotes, DateTimeOffset now)
    {
        var closed = new List<LeveragedTrade>();
        foreach (var position in _positions.ToList())
        {
            if (!quotes.TryGetValue(position.Product, out var quote) || quote.Bid <= 0 || quote.Ask <= 0) continue;
            // Une position longue se revend au prix acheteur ; une vente à découvert se rachète au prix vendeur.
            var exitSide = position.Side == TradeSide.Long ? quote.Bid : quote.Ask;
            var hours = Math.Max(0, (now - position.LastUpdate).TotalHours);
            var funding = position.Notional * Settings.FundingRatePerHour * hours;
            var updated = position with
            {
                MarkPrice = exitSide,
                FundingPaid = position.FundingPaid + funding,
                LastUpdate = now
            };
            Replace(updated);
            var liquidated = position.Side == TradeSide.Long
                ? exitSide <= position.LiquidationPrice
                : exitSide >= position.LiquidationPrice;
            var stopped = position.StopPrice > 0 && (position.Side == TradeSide.Long
                ? exitSide <= position.StopPrice
                : exitSide >= position.StopPrice);
            var target = position.TargetPrice > 0 && (position.Side == TradeSide.Long
                ? exitSide >= position.TargetPrice
                : exitSide <= position.TargetPrice);
            if (liquidated)
                closed.Add(CloseInternal(updated, position.LiquidationPrice, LeveragedExitReason.Liquidation, now));
            else if (stopped)
                closed.Add(CloseInternal(updated, exitSide, LeveragedExitReason.StopLoss, now));
            else if (target)
                closed.Add(CloseInternal(updated, exitSide, LeveragedExitReason.TakeProfit, now));
        }
        return closed;
    }

    public LeveragedTrade? Close(Guid id, double bid, double ask, LeveragedExitReason reason, DateTimeOffset now)
    {
        var position = _positions.FirstOrDefault(item => item.Id == id);
        if (position is null || bid <= 0 || ask <= 0) return null;
        var raw = position.Side == TradeSide.Long ? bid : ask;
        return CloseInternal(position, raw, reason, now);
    }

    private LeveragedTrade CloseInternal(LeveragedPosition position, double rawExit, LeveragedExitReason reason, DateTimeOffset now)
    {
        var exit = position.Side == TradeSide.Long
            ? rawExit * (1 - Settings.SlippageRate)
            : rawExit * (1 + Settings.SlippageRate);
        var exitFee = position.Quantity * exit * Settings.FeeRate;
        var gross = position.Direction * (exit - position.EntryPrice) * position.Quantity;
        var pnl = gross - position.FundingPaid - exitFee - position.EntryFee;
        // La perte ne peut jamais dépasser la marge (le compte fictif ne devient pas négatif).
        var returned = reason == LeveragedExitReason.Liquidation
            ? 0
            : Math.Max(0, position.Margin + gross - position.FundingPaid - exitFee);
        var net = reason == LeveragedExitReason.Liquidation ? -position.Margin - position.EntryFee : Math.Max(pnl, -position.Margin - position.EntryFee);
        Cash += returned;
        _positions.RemoveAll(item => item.Id == position.Id);
        var trade = new LeveragedTrade(
            position.Product, position.Side, position.Leverage, position.Margin,
            position.EntryPrice, exit, net, reason, position.OpenedAt, now, position.Owner);
        _trades.Add(trade);
        if (_trades.Count > 500) _trades.RemoveRange(0, _trades.Count - 500);
        return trade;
    }

    private void Replace(LeveragedPosition updated)
    {
        var index = _positions.FindIndex(item => item.Id == updated.Id);
        if (index >= 0) _positions[index] = updated;
    }

    public void Reset(double initialCash)
    {
        if (!double.IsFinite(initialCash) || initialCash <= 0) return;
        _positions.Clear();
        _trades.Clear();
        InitialCash = initialCash;
        Cash = initialCash;
    }

    public LeveragedBookState Export() => new(Name, InitialCash, Cash, _positions.ToList(), _trades.ToList());

    public bool TryRestore(LeveragedBookState? state)
    {
        if (state is null || !double.IsFinite(state.Cash) || state.Cash < 0 ||
            !double.IsFinite(state.InitialCash) || state.InitialCash <= 0) return false;
        _positions.Clear();
        _trades.Clear();
        _positions.AddRange((state.Positions ?? Array.Empty<LeveragedPosition>())
            .Where(position => position.Quantity > 0 && position.EntryPrice > 0 && position.Margin > 0)
            .Take(MaximumPositions));
        _trades.AddRange((state.Trades ?? Array.Empty<LeveragedTrade>()).TakeLast(500));
        InitialCash = state.InitialCash;
        Cash = state.Cash;
        return true;
    }
}

public sealed record LeverageTicketPlan(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    TradeSide Side,
    double Leverage,
    double Margin,
    double EntryPrice,
    double Quantity,
    double Exposure,
    double LiquidationPrice,
    double StopPrice,
    double TargetPrice,
    double LossAtStop,
    double GainAtTarget,
    double OpenFee);

/// <summary>Calcul du ticket à levier (achat ou vente à découvert) avant confirmation.</summary>
public static class LeverageTicketCalculator
{
    public static LeverageTicketPlan Plan(
        TradeSide side,
        double margin,
        double leverage,
        double bid,
        double ask,
        ProtectionInput stopLoss,
        ProtectionInput takeProfit,
        LeverageSettings settings,
        double availableCash,
        double minimumMargin = 5)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        if (!double.IsFinite(margin) || margin < minimumMargin) errors.Add($"Mise minimum : {minimumMargin:0.##} €.");
        if (margin > availableCash + 0.000001) errors.Add("Argent fictif disponible insuffisant.");
        if (!double.IsFinite(leverage) || leverage < 1 || leverage > settings.MaximumLeverage)
            errors.Add($"Effet de levier entre x1 et x{settings.MaximumLeverage:0}.");
        if (!double.IsFinite(bid) || !double.IsFinite(ask) || bid <= 0 || ask <= 0 || ask < bid)
            errors.Add("Aucun cours acheteur/vendeur valable pour ce marché.");
        if (errors.Count > 0) return Invalid(errors, warnings, side, leverage, margin);

        var direction = side == TradeSide.Long ? 1d : -1d;
        var entry = side == TradeSide.Long ? ask * (1 + settings.SlippageRate) : bid * (1 - settings.SlippageRate);
        var exposure = margin * leverage;
        var quantity = exposure / entry;
        var fee = exposure * settings.FeeRate;
        var liquidation = LeveragedPaperBook.LiquidationPrice(side, entry, leverage, settings.MaintenanceMarginRate);

        double Resolve(ProtectionInput input, bool isStop)
        {
            if (!input.Enabled) return 0;
            if (!double.IsFinite(input.Value) || input.Value <= 0)
            {
                errors.Add(isStop ? "Valeur du stop loss invalide." : "Valeur du take profit invalide.");
                return 0;
            }
            var sign = isStop ? -direction : direction;
            return input.Unit switch
            {
                ProtectionUnit.Price => input.Value,
                ProtectionUnit.Percent => entry * (1 + sign * input.Value),
                _ => entry + sign * input.Value / quantity
            };
        }

        var stop = Resolve(stopLoss, true);
        var target = Resolve(takeProfit, false);
        if (stop > 0 && direction * (stop - entry) >= 0)
            errors.Add(side == TradeSide.Long ? "Le stop loss d'un achat doit être sous le prix d'entrée." : "Le stop loss d'une vente doit être au-dessus du prix d'entrée.");
        if (target > 0 && direction * (target - entry) <= 0)
            errors.Add(side == TradeSide.Long ? "Le take profit d'un achat doit être au-dessus du prix d'entrée." : "Le take profit d'une vente doit être sous le prix d'entrée.");
        if (stop < 0 || target < 0) errors.Add("Le montant demandé dépasse ce que le prix peut faire.");
        if (errors.Count > 0) return Invalid(errors, warnings, side, leverage, margin);

        if (stop > 0 && direction * (stop - liquidation) <= 0)
            warnings.Add("Le stop loss est au-delà du prix de liquidation : la liquidation arriverait avant.");
        if (!stopLoss.Enabled) warnings.Add("Aucun stop loss : avec le levier, la mise entière peut être perdue.");
        if (leverage >= 5) warnings.Add($"Levier x{leverage:0} : une variation de {1 / leverage:P0} contre vous efface la mise.");
        if (side == TradeSide.Short) warnings.Add("Vente à découvert : vous gagnez si le prix baisse, vous perdez s'il monte.");

        double Result(double price) =>
            price <= 0 ? 0 : direction * (price - entry) * quantity - fee - quantity * price * settings.FeeRate;
        var lossAtStop = stop > 0 ? Math.Max(Result(stop), -margin - fee) : -margin - fee;
        var gainAtTarget = target > 0 ? Result(target) : 0;
        return new LeverageTicketPlan(true, errors, warnings, side, leverage, margin, entry, quantity, exposure,
            liquidation, stop, target, lossAtStop, gainAtTarget, fee);
    }

    private static LeverageTicketPlan Invalid(List<string> errors, List<string> warnings, TradeSide side, double leverage, double margin) =>
        new(false, errors, warnings, side, leverage, margin, 0, 0, 0, 0, 0, 0, 0, 0, 0);
}
