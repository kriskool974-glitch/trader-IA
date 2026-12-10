namespace Sentinelle24.Core;

/// <summary>Ordre d'achat limité fictif, en attente que le prix vendeur descende jusqu'à la limite.</summary>
public sealed record PaperLimitOrder(
    Guid Id,
    string Product,
    double Amount,
    double LimitPrice,
    double StopLossFraction,
    double TakeProfitFraction,
    double TrailingStopFraction,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Carnet des ordres limités fictifs. Aucune liaison avec un compte réel :
/// un ordre se « remplit » quand un cours Coinbase frais atteint la limite.
/// </summary>
public sealed class PaperLimitOrderBook
{
    public const int MaximumPendingOrders = 20;
    private readonly List<PaperLimitOrder> _orders = new();

    public IReadOnlyList<PaperLimitOrder> Orders => _orders;

    public bool TryAdd(
        string product,
        double amount,
        double limitPrice,
        double stopLossFraction,
        double takeProfitFraction,
        double trailingStopFraction,
        DateTimeOffset now,
        TimeSpan validity,
        out PaperLimitOrder? order)
    {
        order = null;
        if (string.IsNullOrWhiteSpace(product) ||
            !double.IsFinite(amount) || amount <= 0 ||
            !double.IsFinite(limitPrice) || limitPrice <= 0 ||
            validity <= TimeSpan.Zero ||
            !ValidFraction(stopLossFraction) || !ValidFraction(takeProfitFraction) ||
            !ValidFraction(trailingStopFraction) ||
            _orders.Count >= MaximumPendingOrders) return false;
        order = new PaperLimitOrder(
            Guid.NewGuid(), product.ToUpperInvariant(), amount, limitPrice,
            stopLossFraction, takeProfitFraction, trailingStopFraction, now, now + validity);
        _orders.Add(order);
        return true;
    }

    public bool Cancel(Guid id) => _orders.RemoveAll(order => order.Id == id) > 0;

    public void Clear() => _orders.Clear();

    /// <summary>Somme engagée par les ordres en attente (pour avertir l'utilisateur).</summary>
    public double ReservedAmount => _orders.Sum(order => order.Amount);

    /// <summary>
    /// Retire et renvoie les ordres déclenchés (cours vendeur frais ≤ limite) et les ordres expirés.
    /// </summary>
    public (IReadOnlyList<PaperLimitOrder> Triggered, IReadOnlyList<PaperLimitOrder> Expired) Evaluate(
        IReadOnlyDictionary<string, MarketQuote> quotes,
        DateTimeOffset now,
        TimeSpan maximumQuoteAge)
    {
        var triggered = new List<PaperLimitOrder>();
        var expired = new List<PaperLimitOrder>();
        foreach (var order in _orders.ToList())
        {
            if (now >= order.ExpiresAt)
            {
                expired.Add(order);
                _orders.Remove(order);
                continue;
            }
            if (!quotes.TryGetValue(order.Product, out var quote) ||
                !quote.IsFresh(now, maximumQuoteAge) || quote.Ask <= 0) continue;
            if (quote.Ask <= order.LimitPrice)
            {
                triggered.Add(order);
                _orders.Remove(order);
            }
        }
        return (triggered, expired);
    }

    public void Restore(IEnumerable<PaperLimitOrder>? orders)
    {
        _orders.Clear();
        if (orders is null) return;
        foreach (var order in orders.Take(MaximumPendingOrders))
        {
            if (string.IsNullOrWhiteSpace(order.Product) || order.Amount <= 0 || order.LimitPrice <= 0) continue;
            _orders.Add(order);
        }
    }

    private static bool ValidFraction(double value) => double.IsFinite(value) && value is >= 0 and < 1;
}
