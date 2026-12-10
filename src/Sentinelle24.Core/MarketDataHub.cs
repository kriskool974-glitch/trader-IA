namespace Sentinelle24.Core;

/// <summary>
/// Cours en direct. Depuis l'étape 2, Coinbase (euros, API publique sans clé) est la
/// source principale ; Revolut X et Bitvavo restent des contrôles croisés en lecture.
/// </summary>
public sealed class MarketDataHub : IDisposable
{
    public const string PrimarySourceName = CoinbasePublicClient.SourceName;
    private static readonly TimeSpan SlowRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly string[] MajorProducts =
        { "BTC-EUR", "ETH-EUR", "SOL-EUR", "XRP-EUR", "ADA-EUR" };

    private readonly CoinbasePublicClient _coinbase = new();
    private readonly RevolutXPublicClient _revolut = new();
    private readonly BitvavoPublicClient _bitvavo = new();
    private IReadOnlyDictionary<string, MarketQuote> _coinbaseLastPrices =
        new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, MarketQuote> _revolutMirror =
        new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, MarketQuote> _bitvavoMirror =
        new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _nextSlowRefresh = DateTimeOffset.MinValue;
    private bool _disposed;

    /// <summary>
    /// Renvoie les cotations Coinbase. Les marchés suivis (positions, priorités, majeures)
    /// reçoivent un vrai prix acheteur/vendeur ; les autres n'ont que le dernier prix et
    /// ne sont donc jamais « frais » pour un achat (IsFresh exige acheteur et vendeur).
    /// </summary>
    public async Task<IReadOnlyDictionary<string, MarketQuote>> GetLiveQuotesAsync(
        IEnumerable<string> focusProducts,
        CancellationToken token)
    {
        ThrowIfDisposed();
        var focus = focusProducts
            .Concat(MajorProducts)
            .Where(product => !string.IsNullOrWhiteSpace(product))
            .Select(product => product.ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(CoinbasePublicClient.MaximumBookProducts)
            .ToList();

        if (DateTimeOffset.UtcNow >= _nextSlowRefresh)
        {
            _nextSlowRefresh = DateTimeOffset.UtcNow.Add(SlowRefreshInterval);
            await Task.WhenAll(
                RefreshCoinbaseLastPricesAsync(token),
                RefreshRevolutAsync(token),
                RefreshBitvavoAsync(token));
        }

        var books = await _coinbase.GetBookQuotesAsync(focus, token);
        if (books.Count == 0 && _coinbaseLastPrices.Count == 0)
            throw new HttpRequestException("Coinbase n'a renvoyé aucune cotation exploitable.");

        var combined = new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _coinbaseLastPrices)
            combined[pair.Key] = new MarketQuote(
                pair.Key, 0, 0, pair.Value.Last, pair.Value.TimestampUtc, PrimarySourceName);
        foreach (var pair in books) combined[pair.Key] = pair.Value;

        foreach (var key in combined.Keys.ToList())
        {
            var quote = combined[key];
            if (_revolutMirror.TryGetValue(key, out var mirror))
                quote = quote with { MirrorMid = mirror.Mid, MirrorSource = mirror.Source };
            if (_bitvavoMirror.TryGetValue(key, out var secondary))
                quote = quote with
                {
                    SecondaryMirrorMid = secondary.Mid,
                    SecondaryMirrorSource = secondary.Source
                };
            combined[key] = quote;
        }
        return combined;
    }

    private async Task RefreshCoinbaseLastPricesAsync(CancellationToken token)
    {
        try
        {
            _coinbaseLastPrices = await _coinbase.GetPublicProductsAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { }
    }

    private async Task RefreshRevolutAsync(CancellationToken token)
    {
        try
        {
            _revolutMirror = await _revolut.GetTickersAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { }
    }

    private async Task RefreshBitvavoAsync(CancellationToken token)
    {
        try
        {
            _bitvavoMirror = await _bitvavo.GetBookQuotesAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(MarketDataHub));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _coinbase.Dispose();
        _revolut.Dispose();
        _bitvavo.Dispose();
    }
}
