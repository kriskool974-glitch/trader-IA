namespace Sentinelle24.Core;

public enum MarketMoveKind
{
    RapidDrop,
    RapidRise,
    ReboundFromLow,
    PullbackFromHigh
}

public sealed record MarketMoveEvent(
    DateTimeOffset At,
    string Product,
    MarketMoveKind Kind,
    double ChangeFraction,
    double Price)
{
    public string Label => Kind switch
    {
        MarketMoveKind.RapidDrop => "Chute rapide",
        MarketMoveKind.RapidRise => "Hausse rapide",
        MarketMoveKind.ReboundFromLow => "Rebond depuis le bas",
        _ => "Repli depuis le haut"
    };
}

public sealed record MarketMoveSettings(
    TimeSpan Window,
    double RapidMoveFraction = 0.015,
    double ReversalFraction = 0.006,
    TimeSpan? Cooldown = null)
{
    public static MarketMoveSettings Default { get; } = new(TimeSpan.FromMinutes(15));
    public TimeSpan EffectiveCooldown => Cooldown ?? TimeSpan.FromMinutes(10);
}

/// <summary>
/// « Moniteur IA » : repère les chutes et hausses rapides, et les retournements,
/// à partir des cours successifs. Il ne passe aucun ordre ; il signale seulement.
/// </summary>
public sealed class MarketMoveMonitor
{
    public const int MaximumEvents = 200;
    private readonly MarketMoveSettings _settings;
    private readonly Dictionary<string, List<(DateTimeOffset At, double Price)>> _history =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string, MarketMoveKind), DateTimeOffset> _lastSignal = new();
    private readonly List<MarketMoveEvent> _events = new();

    public MarketMoveMonitor(MarketMoveSettings? settings = null)
    {
        _settings = settings ?? MarketMoveSettings.Default;
        if (_settings.Window <= TimeSpan.Zero ||
            !double.IsFinite(_settings.RapidMoveFraction) || _settings.RapidMoveFraction <= 0 ||
            !double.IsFinite(_settings.ReversalFraction) || _settings.ReversalFraction <= 0)
            throw new ArgumentOutOfRangeException(nameof(settings));
    }

    /// <summary>Événements récents, le plus récent en premier.</summary>
    public IReadOnlyList<MarketMoveEvent> Events => _events;

    public IReadOnlyList<MarketMoveEvent> Observe(string product, double price, DateTimeOffset at)
    {
        var found = new List<MarketMoveEvent>();
        if (string.IsNullOrWhiteSpace(product) || !double.IsFinite(price) || price <= 0) return found;
        if (!_history.TryGetValue(product, out var points))
            _history[product] = points = new List<(DateTimeOffset, double)>();
        if (points.Count > 0 && at <= points[^1].At) return found;
        points.Add((at, price));
        points.RemoveAll(point => at - point.At > _settings.Window);
        if (points.Count < 2) return found;

        var first = points[0].Price;
        var high = points.Max(point => point.Price);
        var low = points.Min(point => point.Price);
        var change = price / first - 1;
        var fromHigh = price / high - 1;
        var fromLow = price / low - 1;

        if (change <= -_settings.RapidMoveFraction)
            Add(found, product, MarketMoveKind.RapidDrop, change, price, at);
        else if (change >= _settings.RapidMoveFraction)
            Add(found, product, MarketMoveKind.RapidRise, change, price, at);

        // Retournement : un grand mouvement dans la fenêtre, puis une reprise nette dans l'autre sens.
        if (low / high - 1 <= -_settings.RapidMoveFraction)
        {
            var lowIndex = points.FindLastIndex(point => point.Price == low);
            var highIndex = points.FindLastIndex(point => point.Price == high);
            if (lowIndex > highIndex && fromLow >= _settings.ReversalFraction)
                Add(found, product, MarketMoveKind.ReboundFromLow, fromLow, price, at);
            else if (highIndex > lowIndex && fromHigh <= -_settings.ReversalFraction)
                Add(found, product, MarketMoveKind.PullbackFromHigh, fromHigh, price, at);
        }
        return found;
    }

    public IReadOnlyList<MarketMoveEvent> ObserveAll(
        IReadOnlyDictionary<string, MarketQuote> quotes,
        DateTimeOffset at)
    {
        var found = new List<MarketMoveEvent>();
        foreach (var quote in quotes.Values)
        {
            var price = quote.Mid;
            found.AddRange(Observe(quote.Product, price, quote.TimestampUtc == default ? at : quote.TimestampUtc));
        }
        return found;
    }

    private void Add(
        List<MarketMoveEvent> found,
        string product,
        MarketMoveKind kind,
        double change,
        double price,
        DateTimeOffset at)
    {
        var key = (product.ToUpperInvariant(), kind);
        if (_lastSignal.TryGetValue(key, out var last) && at - last < _settings.EffectiveCooldown) return;
        _lastSignal[key] = at;
        var move = new MarketMoveEvent(at, product.ToUpperInvariant(), kind, change, price);
        found.Add(move);
        _events.Insert(0, move);
        if (_events.Count > MaximumEvents) _events.RemoveRange(MaximumEvents, _events.Count - MaximumEvents);
    }
}

/// <summary>Profondeur du carnet d'ordres public (plusieurs niveaux de prix).</summary>
public sealed record OrderBookDepth(
    string Product,
    IReadOnlyList<(double Price, double Size)> Bids,
    IReadOnlyList<(double Price, double Size)> Asks,
    DateTimeOffset TimestampUtc)
{
    public double BestBid => Bids.Count > 0 ? Bids[0].Price : 0;
    public double BestAsk => Asks.Count > 0 ? Asks[0].Price : 0;
    public double Mid => BestBid > 0 && BestAsk > 0 ? (BestBid + BestAsk) / 2 : 0;
}

/// <summary>Sentiment acheteurs / vendeurs déduit du carnet : part des euros posés de chaque côté.</summary>
public sealed record BookSentiment(double BuyerShare, double SellerShare, double BidEuros, double AskEuros)
{
    public static BookSentiment FromDepth(OrderBookDepth depth, double band = 0.01)
    {
        ArgumentNullException.ThrowIfNull(depth);
        var mid = depth.Mid;
        if (mid <= 0) return new BookSentiment(0.5, 0.5, 0, 0);
        var bidEuros = depth.Bids
            .Where(level => level.Price > 0 && level.Size > 0 && level.Price >= mid * (1 - band))
            .Sum(level => level.Price * level.Size);
        var askEuros = depth.Asks
            .Where(level => level.Price > 0 && level.Size > 0 && level.Price <= mid * (1 + band))
            .Sum(level => level.Price * level.Size);
        var total = bidEuros + askEuros;
        return total <= 0
            ? new BookSentiment(0.5, 0.5, 0, 0)
            : new BookSentiment(bidEuros / total, askEuros / total, bidEuros, askEuros);
    }
}

/// <summary>Ligne de la liste des marchés : prix, variation 24 h et volume.</summary>
public sealed record MarketTicker(string Product, string BaseCurrency, double Price, double Change24hFraction, double Volume24hEuros);
