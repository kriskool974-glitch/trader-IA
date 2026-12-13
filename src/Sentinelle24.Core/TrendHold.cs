namespace Sentinelle24.Core;

/// <summary>État de la règle « détention filtrée par la tendance » sur la dernière bougie CLOSE (6 h ou jour).</summary>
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
/// Trader AI V2 : règle suivie par l'agent trader depuis la 2.10 (cryptos) et la 2.11 (actions, ETF, indices).
/// Cryptos : bougies de 6 h. Actions / ETF / indices : bougies d'un jour.
/// Investi quand la clôture est au-dessus de sa moyenne simple (SMA 100 ou 200, hystérésis 0 ou 2 %),
/// hors marché sinon. Achat seul, sans levier, sans objectif ni stop serré : la sortie se fait quand la tendance casse.
/// Choix fait sur la validation walk-forward (docs/V2_STRATEGIES.md) : bougies de 2 h à 1 jour comparées,
/// la zone 6 h – 12 h bat la simple détention sur BTC et ETH avec les 3 découpages, 6 h a le meilleur rendement
/// et la plus faible perte max. Sur les actions et ETF, elle gagne moins que la simple détention mais perd moins
/// dans les krachs. Argent fictif uniquement.
/// </summary>
public static class TrendHold
{
    /// <summary>Bougies de 6 h pour les cryptos validées.</summary>
    public const int GranularitySeconds = 21_600;

    /// <summary>Bougies d'un jour pour les actions, ETF et indices validés.</summary>
    public const int DailyGranularitySeconds = 86_400;

    /// <summary>Historique chargé : environ 500 jours de bougies de 6 h (choix des réglages + SMA 200).</summary>
    public const int HistoryDays = 500;

    /// <summary>Historique journalier chargé chez Yahoo Finance (environ 1 250 séances).</summary>
    public const string DailyHistoryRange = "5y";

    public const int MinimumCandles = 400;

    /// <summary>Positions « détention » simultanées au plus, chacune d'environ un huitième du capital du compte Agents IA.</summary>
    public const int MaximumPositions = 8;

    public const double PositionFraction = 0.125;

    /// <summary>Frais retenus pour les actions / ETF / indices (choix des réglages), comme dans la validation.</summary>
    public static LabCosts DailyCosts { get; } = new(0.001, 0.001, 0.0005);

    /// <summary>Cryptos où la règle 6 h a été validée hors échantillon (sur XRP elle perd de l'argent).</summary>
    public static IReadOnlyList<string> CryptoProducts { get; } = new[] { "BTC-EUR", "ETH-EUR" };

    /// <summary>
    /// Actions, ETF et indices où la règle en bougies d'un jour a été validée (docs/V2_STRATEGIES.md, ~20 ans Yahoo,
    /// 3 découpages walk-forward) : rendement hors échantillon positif dans les 3 découpages ET perte maximale plus
    /// faible que la simple détention. Doublons retirés (S&amp;P 500 = SPY, Nasdaq 100 = QQQ, MSCI World = CW8,
    /// or = GLD, mini-contrats). Ordre = priorité (le plus diversifié d'abord). Forex, gaz, blé, argent, Total, Sanofi :
    /// aucune règle testée n'y gagne, l'agent n'y achète pas.
    /// </summary>
    public static IReadOnlyList<string> DailyProducts { get; } = new[]
    {
        "SPY-EUR", "CW8-EUR", "QQQ-EUR", "GLD-EUR", "DAX-EUR", "CAC40-EUR", "DOW-EUR",
        "MSFT-EUR", "AAPL-EUR", "NVDA-EUR", "GOOGL-EUR", "AMZN-EUR", "META-EUR", "LVMH-EUR", "AIRBUS-EUR"
    };

    /// <summary>Tous les marchés validés, cryptos d'abord. Ailleurs, l'agent trader n'ouvre rien.</summary>
    public static IReadOnlyList<string> ValidatedProducts { get; } = CryptoProducts.Concat(DailyProducts).ToArray();

    public static bool IsValidated(string product) =>
        ValidatedProducts.Contains(product, StringComparer.OrdinalIgnoreCase);

    public static bool IsDaily(string product) =>
        DailyProducts.Contains(product, StringComparer.OrdinalIgnoreCase);

    public static int GranularityFor(string product) => IsDaily(product) ? DailyGranularitySeconds : GranularitySeconds;

    public static LabCosts CostsFor(string product) => IsDaily(product) ? DailyCosts : LabCosts.Taker;

    /// <summary>« 6 h » ou « du jour », pour les textes.</summary>
    public static string CandleLabel(string product) => IsDaily(product) ? "du jour" : "6 h";

    /// <summary>
    /// Évalue la règle. La bougie en cours (pas encore close à <paramref name="nowUtc"/>) est ignorée :
    /// la décision ne dépend que de bougies terminées, comme dans la validation.
    /// Les réglages sont choisis sur tout l'historique fourni (même méthode que la validation ancrée).
    /// </summary>
    public static TrendHoldState? Evaluate(string product, IReadOnlyList<Candle> candles, DateTimeOffset nowUtc)
    {
        var granularity = GranularityFor(product);
        var closed = candles
            .Where(c => double.IsFinite(c.Close) && c.Close > 0 && double.IsFinite(c.Open) && c.Open > 0 &&
                        c.UnixTime + granularity <= nowUtc.ToUnixTimeSeconds())
            .OrderBy(c => c.UnixTime)
            .ToList();
        if (closed.Count < MinimumCandles) return null;
        var family = WalkForwardLab.DefaultFamilies[0];
        var chosen = WalkForwardLab.ChooseVariant(family, closed, CostsFor(product));
        if (chosen < 0) return null;
        var variant = family.Variants[chosen];
        var wanted = variant.Rule(closed);
        var period = variant.Parameters.Contains("200", StringComparison.Ordinal) ? 200 : 100;
        var sma = WalkForwardLab.Sma(closed.Select(c => c.Close).ToArray(), period)[^1];
        var last = closed[^1];
        return new TrendHoldState(product, wanted[^1], variant.Parameters, last.Close, sma,
            DateTimeOffset.FromUnixTimeSeconds(last.UnixTime + granularity));
    }
}
