namespace Sentinelle24.Core;

/// <summary>État de la règle « détention filtrée par la tendance » sur la dernière bougie de 6 h CLOSE.</summary>
public sealed record TrendHoldState(
    string Product,
    bool InMarket,
    string Parameters,
    double Close,
    double Sma,
    DateTimeOffset CandleCloseUtc)
{
    /// <summary>Écart de la clôture à la moyenne (positif = au-dessus).</summary>
    public double Gap => Sma > 0 ? Close / Sma - 1 : 0;
}

/// <summary>
/// Trader AI V2 : règle suivie par l'agent trader sur les cryptos depuis la 2.10.
/// Bougies de 6 h, investi quand la clôture est au-dessus de sa moyenne simple (SMA 100 ou 200, hystérésis 0 ou 2 %),
/// hors marché sinon. Achat seul, sans levier, sans objectif ni stop serré : la sortie se fait quand la tendance casse.
/// Choix fait sur la validation walk-forward (docs/V2_STRATEGIES.md) : bougies de 2 h à 1 jour comparées,
/// la zone 6 h – 12 h bat la simple détention sur BTC et ETH avec les 3 découpages, 6 h a le meilleur rendement
/// et la plus faible perte max. Seulement BTC et ETH : sur XRP elle perd de l'argent. Argent fictif uniquement.
/// </summary>
public static class TrendHold
{
    public const int GranularitySeconds = 21_600;

    /// <summary>Historique chargé : environ 500 jours de bougies de 6 h (choix des réglages + SMA 200).</summary>
    public const int HistoryDays = 500;

    public const int MinimumCandles = 400;

    /// <summary>Marchés où la règle a été validée hors échantillon. Ailleurs, l'agent trader n'ouvre rien.</summary>
    public static IReadOnlyList<string> ValidatedProducts { get; } = new[] { "BTC-EUR", "ETH-EUR" };

    public static bool IsValidated(string product) =>
        ValidatedProducts.Contains(product, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Évalue la règle sur des bougies de 6 h. La bougie en cours (pas encore close à <paramref name="nowUtc"/>)
    /// est ignorée : la décision ne dépend que de bougies terminées, comme dans la validation.
    /// Les réglages sont choisis sur tout l'historique fourni (même méthode que la validation ancrée).
    /// </summary>
    public static TrendHoldState? Evaluate(string product, IReadOnlyList<Candle> candles, DateTimeOffset nowUtc)
    {
        var closed = candles
            .Where(c => double.IsFinite(c.Close) && c.Close > 0 && c.UnixTime + GranularitySeconds <= nowUtc.ToUnixTimeSeconds())
            .OrderBy(c => c.UnixTime)
            .ToList();
        if (closed.Count < MinimumCandles) return null;
        var family = WalkForwardLab.DefaultFamilies[0];
        var chosen = WalkForwardLab.ChooseVariant(family, closed, LabCosts.Taker);
        if (chosen < 0) return null;
        var variant = family.Variants[chosen];
        var wanted = variant.Rule(closed);
        var period = variant.Parameters.Contains("200", StringComparison.Ordinal) ? 200 : 100;
        var sma = WalkForwardLab.Sma(closed.Select(c => c.Close).ToArray(), period)[^1];
        var last = closed[^1];
        return new TrendHoldState(product, wanted[^1], variant.Parameters, last.Close, sma,
            DateTimeOffset.FromUnixTimeSeconds(last.UnixTime + GranularitySeconds));
    }
}
