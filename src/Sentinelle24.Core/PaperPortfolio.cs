namespace Sentinelle24.Core;

public sealed record PaperPortfolioState(
    double InitialCash,
    double Cash,
    double RealizedProfitLoss,
    double TotalFees,
    double HighestEquity,
    DateOnly SessionDate,
    double SessionStartEquity,
    IReadOnlyList<PaperPosition> Positions,
    IReadOnlyList<PaperTrade> Trades);

public sealed class PaperPortfolio
{
    private readonly List<PaperPosition> _positions = new();
    private readonly List<PaperTrade> _trades = new();
    private DateOnly _sessionDate;
    private double _sessionStartEquity;

    public PaperPortfolio(double initialCash = 10_000, TradingCosts? costs = null)
    {
        if (!double.IsFinite(initialCash) || initialCash <= 0)
            throw new ArgumentOutOfRangeException(nameof(initialCash));
        Costs = costs ?? TradingCosts.None;
        Costs.Validate();
        InitialCash = initialCash;
        Cash = initialCash;
        HighestEquity = initialCash;
        _sessionDate = DateOnly.FromDateTime(DateTime.UtcNow);
        _sessionStartEquity = initialCash;
    }

    public double InitialCash { get; }
    public TradingCosts Costs { get; }
    public double Cash { get; private set; }
    public double RealizedProfitLoss { get; private set; }
    public double TotalFees { get; private set; }
    public double HighestEquity { get; private set; }
    public double SessionStartEquity => _sessionStartEquity;
    public double DailyProfitLoss => TotalValue - _sessionStartEquity;
    public double CurrentDrawdown => HighestEquity <= 0
        ? 0
        : Math.Max(0, 1 - TotalValue / HighestEquity);
    public IReadOnlyList<PaperPosition> Positions => _positions;
    public IReadOnlyList<PaperTrade> Trades => _trades;

    public bool Buy(
        string product,
        double amount,
        double price,
        DateTimeOffset? quoteAt = null,
        string quoteSource = "Marché public",
        double stopLossFraction = 0,
        double takeProfitFraction = 0,
        double trailingStopFraction = 0,
        DecisionOrigin origin = DecisionOrigin.Hybrid,
        bool asMaker = false)
    {
        RollSession(quoteAt ?? DateTimeOffset.UtcNow);
        if (string.IsNullOrWhiteSpace(product) ||
            !double.IsFinite(amount) || !double.IsFinite(price) ||
            amount <= 0 || price <= 0 || amount > Cash ||
            !ValidFraction(stopLossFraction) ||
            !ValidFraction(takeProfitFraction) ||
            !ValidFraction(trailingStopFraction)) return false;

        // Ordre limite maker : exécuté au prix limite, sans glissement, frais maker.
        var fill = asMaker ? price : Costs.BuyFill(price);
        var feeRate = asMaker ? Costs.MakerRate : Costs.TakerFeeRate;
        var quantity = amount / (fill * (1 + feeRate));
        var notional = quantity * fill;
        var fee = Math.Max(0, notional) * feeRate;
        var debit = notional + fee;
        if (!double.IsFinite(quantity) || quantity <= 0 || debit > Cash + 0.0000001)
            return false;

        var timestamp = quoteAt ?? DateTimeOffset.UtcNow;
        var index = _positions.FindIndex(position =>
            string.Equals(position.Product, product, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            var current = _positions[index];
            var combinedQuantity = current.Quantity + quantity;
            var combinedEntry =
                (current.Quantity * current.EntryPrice + notional) / combinedQuantity;
            var liquidation = Costs.SellFill(price);
            _positions[index] = current with
            {
                Quantity = combinedQuantity,
                EntryPrice = combinedEntry,
                CurrentPrice = liquidation,
                LastQuoteAt = timestamp,
                QuoteSource = quoteSource,
                EntryFee = current.EntryFee + fee,
                EstimatedExitFee = Costs.Fee(combinedQuantity * liquidation),
                StopPrice = stopLossFraction > 0
                    ? combinedEntry * (1 - stopLossFraction)
                    : current.StopPrice,
                TargetPrice = takeProfitFraction > 0
                    ? combinedEntry * (1 + takeProfitFraction)
                    : current.TargetPrice,
                TrailingStopPrice = trailingStopFraction > 0
                    ? Math.Max(current.TrailingStopPrice, fill * (1 - trailingStopFraction))
                    : current.TrailingStopPrice,
                HighestPrice = Math.Max(current.HighestPrice, fill),
                Origin = current.Origin == origin ? origin : DecisionOrigin.Hybrid
            };
        }
        else
        {
            var liquidation = Costs.SellFill(price);
            _positions.Add(new PaperPosition(
                product, quantity, fill, liquidation, timestamp, timestamp,
                quoteSource, fee, Costs.Fee(quantity * liquidation),
                stopLossFraction > 0 ? fill * (1 - stopLossFraction) : 0,
                takeProfitFraction > 0 ? fill * (1 + takeProfitFraction) : 0,
                trailingStopFraction > 0 ? fill * (1 - trailingStopFraction) : 0,
                fill,
                origin));
        }

        Cash -= debit;
        TotalFees += fee;
        TrackEquity();
        return true;
    }

    public bool SellAll(
        string product,
        double price,
        out double proceeds,
        out double profitLoss,
        PaperExitReason reason = PaperExitReason.Manual,
        DateTimeOffset? quoteAt = null,
        bool asMaker = false)
    {
        proceeds = 0;
        profitLoss = 0;
        if (string.IsNullOrWhiteSpace(product) ||
            !double.IsFinite(price) || price <= 0) return false;

        var index = _positions.FindIndex(position =>
            string.Equals(position.Product, product, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;

        var closedAt = quoteAt ?? DateTimeOffset.UtcNow;
        RollSession(closedAt);
        var position = _positions[index];
        var fill = asMaker ? price : Costs.SellFill(price);
        var gross = position.Quantity * fill;
        var fee = Math.Max(0, gross) * (asMaker ? Costs.MakerRate : Costs.TakerFeeRate);
        proceeds = Math.Max(0, gross - fee);
        profitLoss = proceeds - position.Invested;
        Cash += proceeds;
        TotalFees += fee;
        RealizedProfitLoss += profitLoss;
        _trades.Add(new PaperTrade(
            position.Product, position.OpenedAt, closedAt, position.Quantity,
            position.EntryPrice, fill, position.EntryFee, fee, profitLoss, reason,
            position.Origin));
        _positions.RemoveAt(index);
        TrackEquity();
        return true;
    }

    public void UpdatePrice(
        string product,
        double price,
        DateTimeOffset? quoteAt = null,
        string quoteSource = "Marché public",
        double trailingStopFraction = 0)
    {
        if (!double.IsFinite(price) || price <= 0 || !ValidFraction(trailingStopFraction)) return;
        var timestamp = quoteAt ?? DateTimeOffset.UtcNow;
        RollSession(timestamp);
        var liquidation = Costs.SellFill(price);
        for (var index = 0; index < _positions.Count; index++)
        {
            if (!string.Equals(_positions[index].Product, product, StringComparison.OrdinalIgnoreCase))
                continue;
            var position = _positions[index];
            var highest = Math.Max(position.HighestPrice, liquidation);
            var trailing = trailingStopFraction > 0
                ? Math.Max(position.TrailingStopPrice, highest * (1 - trailingStopFraction))
                : position.TrailingStopPrice;
            _positions[index] = position with
            {
                CurrentPrice = liquidation,
                LastQuoteAt = timestamp,
                QuoteSource = quoteSource,
                EstimatedExitFee = Costs.Fee(position.Quantity * liquidation),
                HighestPrice = highest,
                TrailingStopPrice = trailing
            };
        }
        TrackEquity();
    }

    public void UpdateHighWaterMark(
        string product,
        double highPrice,
        double trailingStopFraction)
    {
        if (!double.IsFinite(highPrice) || highPrice <= 0 ||
            !ValidFraction(trailingStopFraction)) return;
        for (var index = 0; index < _positions.Count; index++)
        {
            if (!string.Equals(_positions[index].Product, product, StringComparison.OrdinalIgnoreCase))
                continue;
            var position = _positions[index];
            var highest = Math.Max(position.HighestPrice, highPrice);
            _positions[index] = position with
            {
                HighestPrice = highest,
                TrailingStopPrice = trailingStopFraction > 0
                    ? Math.Max(position.TrailingStopPrice, highest * (1 - trailingStopFraction))
                    : position.TrailingStopPrice
            };
        }
    }

    public void Reset()
    {
        _positions.Clear();
        _trades.Clear();
        Cash = InitialCash;
        RealizedProfitLoss = 0;
        TotalFees = 0;
        HighestEquity = InitialCash;
        _sessionDate = DateOnly.FromDateTime(DateTime.UtcNow);
        _sessionStartEquity = InitialCash;
    }

    public PaperPortfolioState ExportState() => new(
        InitialCash,
        Cash,
        RealizedProfitLoss,
        TotalFees,
        HighestEquity,
        _sessionDate,
        _sessionStartEquity,
        _positions.ToList(),
        _trades.ToList());

    public bool TryRestore(PaperPortfolioState? state)
    {
        if (state is null || !double.IsFinite(state.InitialCash) ||
            Math.Abs(state.InitialCash - InitialCash) > 0.01 ||
            !double.IsFinite(state.Cash) || state.Cash < 0 ||
            !double.IsFinite(state.RealizedProfitLoss) ||
            !double.IsFinite(state.TotalFees) || state.TotalFees < 0 ||
            !double.IsFinite(state.HighestEquity) || state.HighestEquity <= 0 ||
            !double.IsFinite(state.SessionStartEquity) || state.SessionStartEquity <= 0 ||
            state.Positions is null || state.Trades is null ||
            state.Positions.Count > 20 || state.Trades.Count > 50_000)
            return false;
        if (state.Positions.Any(position => !IsValidPosition(position)) ||
            state.Trades.Any(trade => !IsValidTrade(trade)) ||
            state.Positions.Select(position => position.Product)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.Positions.Count)
            return false;
        var restoredValue = state.Cash + state.Positions.Sum(position => position.CurrentValue);
        if (!double.IsFinite(restoredValue)) return false;

        _positions.Clear();
        _positions.AddRange(state.Positions);
        _trades.Clear();
        _trades.AddRange(state.Trades);
        Cash = state.Cash;
        RealizedProfitLoss = state.RealizedProfitLoss;
        TotalFees = state.TotalFees;
        HighestEquity = Math.Max(state.HighestEquity, TotalValue);
        _sessionDate = state.SessionDate;
        _sessionStartEquity = state.SessionStartEquity;
        return true;
    }

    public double GrossExposure => _positions.Sum(position => position.CurrentValue);
    public double TotalValue => Cash + GrossExposure;
    public double TotalProfitLoss => TotalValue - InitialCash;

    private void RollSession(DateTimeOffset timestamp)
    {
        var date = DateOnly.FromDateTime(timestamp.UtcDateTime);
        if (date == _sessionDate) return;
        _sessionDate = date;
        _sessionStartEquity = TotalValue;
    }

    private void TrackEquity() => HighestEquity = Math.Max(HighestEquity, TotalValue);

    private static bool IsValidPosition(PaperPosition position) =>
        !string.IsNullOrWhiteSpace(position.Product) &&
        !string.IsNullOrWhiteSpace(position.QuoteSource) &&
        position.OpenedAt > DateTimeOffset.MinValue &&
        position.LastQuoteAt >= position.OpenedAt &&
        double.IsFinite(position.Quantity) && position.Quantity > 0 &&
        double.IsFinite(position.EntryPrice) && position.EntryPrice > 0 &&
        double.IsFinite(position.CurrentPrice) && position.CurrentPrice > 0 &&
        double.IsFinite(position.EntryFee) && position.EntryFee >= 0 &&
        double.IsFinite(position.EstimatedExitFee) && position.EstimatedExitFee >= 0 &&
        double.IsFinite(position.StopPrice) && position.StopPrice >= 0 &&
        double.IsFinite(position.TargetPrice) && position.TargetPrice >= 0 &&
        double.IsFinite(position.TrailingStopPrice) && position.TrailingStopPrice >= 0 &&
        double.IsFinite(position.HighestPrice) && position.HighestPrice >= 0 &&
        double.IsFinite(position.Invested) &&
        double.IsFinite(position.CurrentValue) &&
        Enum.IsDefined(position.Origin);

    private static bool IsValidTrade(PaperTrade trade) =>
        !string.IsNullOrWhiteSpace(trade.Product) &&
        trade.OpenedAt > DateTimeOffset.MinValue &&
        trade.ClosedAt >= trade.OpenedAt &&
        double.IsFinite(trade.Quantity) && trade.Quantity > 0 &&
        double.IsFinite(trade.EntryPrice) && trade.EntryPrice > 0 &&
        double.IsFinite(trade.ExitPrice) && trade.ExitPrice > 0 &&
        double.IsFinite(trade.EntryFee) && trade.EntryFee >= 0 &&
        double.IsFinite(trade.ExitFee) && trade.ExitFee >= 0 &&
        double.IsFinite(trade.NetProfitLoss) &&
        Enum.IsDefined(trade.ExitReason) && Enum.IsDefined(trade.Origin);

    private static bool ValidFraction(double value) =>
        double.IsFinite(value) && value is >= 0 and < 1;
}
