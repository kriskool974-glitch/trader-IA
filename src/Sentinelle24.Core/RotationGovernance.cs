namespace Sentinelle24.Core;

public sealed record RotationAudit(
    Guid Id,
    DateTimeOffset OccurredAtUtc,
    string OldProduct,
    string ReplacementProduct,
    double OldQuantity,
    double OldInvested,
    double OldExitPrice,
    double RealizedProfitLoss,
    double EstimatedRotationCost,
    DecisionOrigin Origin,
    double ReplacementAmount = 0,
    double ReplacementEntryPrice = 0,
    double CounterfactualHoldProfitLoss = 0,
    double ReplacementProfitLoss = 0,
    DateTimeOffset LastComparedAtUtc = default)
{
    public double RotationAdvantage =>
        ReplacementProfitLoss - CounterfactualHoldProfitLoss;
}

public sealed record RotationGovernanceState(IReadOnlyList<RotationAudit> Rotations);

public sealed class RotationGovernance
{
    private readonly List<RotationAudit> _rotations = new();

    public IReadOnlyList<RotationAudit> Rotations => _rotations;

    public int DailyCount(DateTimeOffset nowUtc) => _rotations.Count(rotation =>
        rotation.OccurredAtUtc.UtcDateTime.Date == nowUtc.UtcDateTime.Date);

    public double DailyCost(DateTimeOffset nowUtc) => _rotations
        .Where(rotation => rotation.OccurredAtUtc.UtcDateTime.Date == nowUtc.UtcDateTime.Date)
        .Sum(rotation => rotation.EstimatedRotationCost);

    public bool CanRotate(
        DateTimeOffset nowUtc,
        double estimatedCost,
        RiskSettings settings,
        out string reason)
    {
        if (DailyCount(nowUtc) >= settings.MaximumDailyRotations)
        {
            reason = $"plafond atteint ({settings.MaximumDailyRotations} rotations/jour)";
            return false;
        }
        if (DailyCost(nowUtc) + Math.Max(0, estimatedCost) > settings.MaximumDailyRotationCost)
        {
            reason = $"budget rotation dépassé ({settings.MaximumDailyRotationCost:N2} €/jour)";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    public RotationAudit Record(
        DateTimeOffset occurredAtUtc,
        PaperPosition oldPosition,
        PaperTrade exitTrade,
        string replacementProduct,
        double estimatedCost,
        DecisionOrigin origin)
    {
        var audit = new RotationAudit(
            Guid.NewGuid(), occurredAtUtc, oldPosition.Product, replacementProduct,
            oldPosition.Quantity, oldPosition.Invested, exitTrade.ExitPrice,
            exitTrade.NetProfitLoss, Math.Max(0, estimatedCost), origin);
        _rotations.Add(audit);
        Trim();
        return audit;
    }

    public void AttachReplacement(
        string product,
        double amount,
        double entryPrice,
        DateTimeOffset nowUtc)
    {
        var index = _rotations.FindLastIndex(rotation =>
            rotation.ReplacementAmount <= 0 &&
            rotation.ReplacementProduct.Equals(product, StringComparison.OrdinalIgnoreCase) &&
            nowUtc - rotation.OccurredAtUtc <= TimeSpan.FromMinutes(2));
        if (index < 0) return;
        _rotations[index] = _rotations[index] with
        {
            ReplacementAmount = Math.Max(0, amount),
            ReplacementEntryPrice = Math.Max(0, entryPrice)
        };
    }

    public void Observe(
        IReadOnlyDictionary<string, MarketQuote> quotes,
        PaperPortfolio portfolio,
        DateTimeOffset nowUtc)
    {
        for (var index = 0; index < _rotations.Count; index++)
        {
            var rotation = _rotations[index];
            if (nowUtc - rotation.OccurredAtUtc > TimeSpan.FromDays(30)) continue;
            var holdProfitLoss = rotation.CounterfactualHoldProfitLoss;
            if (quotes.TryGetValue(rotation.OldProduct, out var oldQuote) && oldQuote.Bid > 0)
            {
                var fill = portfolio.Costs.SellFill(oldQuote.Bid);
                var gross = rotation.OldQuantity * fill;
                var valueAtRotation = rotation.OldInvested + rotation.RealizedProfitLoss;
                holdProfitLoss = gross - portfolio.Costs.Fee(gross) - valueAtRotation;
            }

            var replacementProfitLoss = rotation.ReplacementProfitLoss;
            var open = portfolio.Positions.FirstOrDefault(position =>
                position.Product.Equals(rotation.ReplacementProduct, StringComparison.OrdinalIgnoreCase) &&
                position.OpenedAt >= rotation.OccurredAtUtc.AddSeconds(-10));
            if (open is not null)
                replacementProfitLoss = open.ProfitLoss;
            else
            {
                var closed = portfolio.Trades.LastOrDefault(trade =>
                    trade.Product.Equals(rotation.ReplacementProduct, StringComparison.OrdinalIgnoreCase) &&
                    trade.OpenedAt >= rotation.OccurredAtUtc.AddSeconds(-10));
                if (closed is not null) replacementProfitLoss = closed.NetProfitLoss;
            }

            _rotations[index] = rotation with
            {
                CounterfactualHoldProfitLoss = holdProfitLoss,
                ReplacementProfitLoss = replacementProfitLoss,
                LastComparedAtUtc = nowUtc
            };
        }
    }

    public RotationGovernanceState ExportState() => new(_rotations.ToList());

    public bool TryRestore(RotationGovernanceState? state)
    {
        if (state?.Rotations is null || state.Rotations.Count > 2_000 ||
            state.Rotations.Any(rotation => !IsValidRotation(rotation)) ||
            state.Rotations.Select(rotation => rotation.Id).Distinct().Count() != state.Rotations.Count)
            return false;
        _rotations.Clear();
        _rotations.AddRange(state.Rotations.OrderBy(rotation => rotation.OccurredAtUtc));
        Trim();
        return true;
    }

    private void Trim()
    {
        if (_rotations.Count > 2_000)
            _rotations.RemoveRange(0, _rotations.Count - 2_000);
    }

    private static bool IsValidRotation(RotationAudit rotation) =>
        rotation.Id != Guid.Empty &&
        rotation.OccurredAtUtc > DateTimeOffset.MinValue &&
        !string.IsNullOrWhiteSpace(rotation.OldProduct) &&
        !string.IsNullOrWhiteSpace(rotation.ReplacementProduct) &&
        double.IsFinite(rotation.OldQuantity) && rotation.OldQuantity > 0 &&
        double.IsFinite(rotation.OldInvested) && rotation.OldInvested > 0 &&
        double.IsFinite(rotation.OldExitPrice) && rotation.OldExitPrice > 0 &&
        double.IsFinite(rotation.RealizedProfitLoss) &&
        double.IsFinite(rotation.EstimatedRotationCost) && rotation.EstimatedRotationCost >= 0 &&
        double.IsFinite(rotation.ReplacementAmount) && rotation.ReplacementAmount >= 0 &&
        double.IsFinite(rotation.ReplacementEntryPrice) && rotation.ReplacementEntryPrice >= 0 &&
        double.IsFinite(rotation.CounterfactualHoldProfitLoss) &&
        double.IsFinite(rotation.ReplacementProfitLoss) &&
        rotation.LastComparedAtUtc >= DateTimeOffset.MinValue &&
        Enum.IsDefined(rotation.Origin);
}

public sealed record DecisionPerformance(
    DecisionOrigin Origin,
    int ClosedTrades,
    int WinningTrades,
    double RealizedProfitLoss,
    double Fees,
    double OpenProfitLoss)
{
    public double WinRate => ClosedTrades == 0 ? 0 : (double)WinningTrades / ClosedTrades;
    public double NetProfitLoss => RealizedProfitLoss + OpenProfitLoss;
}

public static class DecisionPerformanceCalculator
{
    public static IReadOnlyList<DecisionPerformance> Calculate(PaperPortfolio portfolio) =>
        Enum.GetValues<DecisionOrigin>().Select(origin =>
        {
            var trades = portfolio.Trades.Where(trade => trade.Origin == origin).ToArray();
            var positions = portfolio.Positions.Where(position => position.Origin == origin).ToArray();
            return new DecisionPerformance(
                origin,
                trades.Length,
                trades.Count(trade => trade.NetProfitLoss > 0),
                trades.Sum(trade => trade.NetProfitLoss),
                trades.Sum(trade => trade.EntryFee + trade.ExitFee) +
                positions.Sum(position => position.EntryFee + position.EstimatedExitFee),
                positions.Sum(position => position.ProfitLoss));
        }).ToArray();
}
