namespace Sentinelle24.Core;

/// <summary>
/// « Point clé » d'un marché (pivot classique) : au-dessus, biais haussier vers la résistance ;
/// en dessous, biais baissier vers le support. Calculé sur les derniers cours connus.
/// </summary>
public sealed record KeyLevel(double Pivot, double Resistance, double Support, int Bias)
{
    public string BiasLabel => Bias switch
    {
        > 0 => "au-dessus du point clé : biais haussier",
        < 0 => "sous le point clé : biais baissier",
        _ => "sur le point clé : indécis"
    };
}

public static class KeyLevels
{
    /// <summary>
    /// <paramref name="prices"/> : cours récents (journaliers de préférence), du plus ancien au plus récent.
    /// <paramref name="window"/> : nombre de cours pris en compte pour le plus haut / plus bas.
    /// </summary>
    public static KeyLevel? Compute(IReadOnlyList<double> prices, double currentPrice, int window = 5)
    {
        ArgumentNullException.ThrowIfNull(prices);
        var recent = prices.Where(price => double.IsFinite(price) && price > 0).TakeLast(Math.Max(2, window)).ToList();
        if (recent.Count < 2 || !double.IsFinite(currentPrice) || currentPrice <= 0) return null;
        var high = recent.Max();
        var low = recent.Min();
        var close = recent[^1];
        var pivot = (high + low + close) / 3;
        var resistance = 2 * pivot - low;
        var support = 2 * pivot - high;
        // Zone neutre de ±0,1 % autour du pivot pour ne pas changer d'avis à chaque tic.
        var bias = currentPrice > pivot * 1.001 ? 1 : currentPrice < pivot * 0.999 ? -1 : 0;
        return new KeyLevel(pivot, resistance, support, bias);
    }
}
