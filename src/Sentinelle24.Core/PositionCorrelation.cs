namespace Sentinelle24.Core;

public sealed record PositionCorrelationResult(
    string Product,
    string ExistingProduct,
    double Correlation,
    int ObservationCount);

public static class PositionCorrelation
{
    public static PositionCorrelationResult? FindStrongest(
        string product,
        IEnumerable<string> existingProducts,
        IReadOnlyDictionary<string, IReadOnlyList<double>> returnSeries,
        double threshold,
        int minimumObservations = 20)
    {
        if (!returnSeries.TryGetValue(product, out var candidate)) return null;
        PositionCorrelationResult? strongest = null;
        foreach (var existingProduct in existingProducts)
        {
            if (!returnSeries.TryGetValue(existingProduct, out var existing)) continue;
            var count = Math.Min(candidate.Count, existing.Count);
            if (count < minimumObservations) continue;
            var correlation = Pearson(
                candidate.Skip(candidate.Count - count),
                existing.Skip(existing.Count - count));
            if (!double.IsFinite(correlation) || correlation < threshold) continue;
            if (strongest is null || correlation > strongest.Correlation)
                strongest = new PositionCorrelationResult(
                    product, existingProduct, correlation, count);
        }
        return strongest;
    }

    public static double Pearson(IEnumerable<double> left, IEnumerable<double> right)
    {
        var pairs = left.Zip(right).Where(pair =>
            double.IsFinite(pair.First) && double.IsFinite(pair.Second)).ToArray();
        if (pairs.Length < 2) return double.NaN;
        var leftMean = pairs.Average(pair => pair.First);
        var rightMean = pairs.Average(pair => pair.Second);
        var covariance = pairs.Sum(pair =>
            (pair.First - leftMean) * (pair.Second - rightMean));
        var leftVariance = pairs.Sum(pair => Math.Pow(pair.First - leftMean, 2));
        var rightVariance = pairs.Sum(pair => Math.Pow(pair.Second - rightMean, 2));
        var denominator = Math.Sqrt(leftVariance * rightVariance);
        return denominator <= 1e-15 ? double.NaN : covariance / denominator;
    }
}
