namespace Sentinelle24.Core;

public sealed record LiveHourSnapshot(
    string Product,
    DateTimeOffset HourStartedAt,
    double Open,
    double High,
    double Low,
    double Last,
    double CurrentHourChange,
    double RollingHourChange,
    int Samples,
    DateTimeOffset LastObservedAt)
{
    public static LiveHourSnapshot Empty(string product) => new(
        product, default, 0, 0, 0, 0, 0, 0, 0, default);
}

/// <summary>
/// Conserve un historique léger des cotations directes afin d'afficher l'heure
/// en cours et une fenêtre glissante de 60 minutes sans attendre une bougie close.
/// </summary>
public sealed class LiveHourTracker
{
    private readonly object _sync = new();
    private readonly Dictionary<string, List<PricePoint>> _points =
        new(StringComparer.OrdinalIgnoreCase);

    public void Observe(IEnumerable<MarketQuote> quotes)
    {
        lock (_sync)
        {
            foreach (var quote in quotes)
            {
                if (string.IsNullOrWhiteSpace(quote.Product) || quote.Mid <= 0 ||
                    quote.TimestampUtc == default) continue;
                if (!_points.TryGetValue(quote.Product, out var points))
                {
                    points = new List<PricePoint>();
                    _points[quote.Product] = points;
                }
                if (points.Count == 0 || points[^1].ObservedAtUtc != quote.TimestampUtc)
                    points.Add(new PricePoint(quote.TimestampUtc, quote.Mid));
                var cutoff = quote.TimestampUtc - TimeSpan.FromMinutes(65);
                points.RemoveAll(point => point.ObservedAtUtc < cutoff);
                if (points.Count > 1_000) points.RemoveRange(0, points.Count - 1_000);
            }
        }
    }

    public LiveHourSnapshot Snapshot(string product, DateTimeOffset nowUtc)
    {
        lock (_sync)
        {
            if (!_points.TryGetValue(product, out var points) || points.Count == 0)
                return LiveHourSnapshot.Empty(product);
            var ordered = points.OrderBy(point => point.ObservedAtUtc).ToList();
            var localNow = nowUtc.ToLocalTime();
            var localHour = new DateTimeOffset(
                localNow.Year,
                localNow.Month,
                localNow.Day,
                localNow.Hour,
                0,
                0,
                localNow.Offset);
            var hourStartUtc = localHour.ToUniversalTime();
            var currentHour = ordered.Where(point => point.ObservedAtUtc >= hourStartUtc).ToList();
            if (currentHour.Count == 0) currentHour.Add(ordered[^1]);
            var rolling = ordered.Where(point => point.ObservedAtUtc >= nowUtc - TimeSpan.FromHours(1)).ToList();
            if (rolling.Count == 0) rolling.Add(ordered[^1]);
            var open = currentHour[0].Price;
            var last = currentHour[^1].Price;
            var rollingOpen = rolling[0].Price;
            return new LiveHourSnapshot(
                product,
                hourStartUtc,
                open,
                currentHour.Max(point => point.Price),
                currentHour.Min(point => point.Price),
                last,
                open <= 0 ? 0 : last / open - 1,
                rollingOpen <= 0 ? 0 : rolling[^1].Price / rollingOpen - 1,
                currentHour.Count,
                currentHour[^1].ObservedAtUtc);
        }
    }

    private sealed record PricePoint(DateTimeOffset ObservedAtUtc, double Price);
}
