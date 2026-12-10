namespace Sentinelle24.Core;

public static class Indicators
{
    public static double[] Ema(IReadOnlyList<double> values, int period)
    {
        ValidatePeriod(period);
        var result = new double[values.Count];
        if (values.Count == 0) return result;
        var alpha = 2.0 / (period + 1.0);
        result[0] = values[0];
        for (var index = 1; index < values.Count; index++)
            result[index] = alpha * values[index] + (1.0 - alpha) * result[index - 1];
        return result;
    }

    public static double[] Rsi(IReadOnlyList<double> closes, int period)
    {
        ValidatePeriod(period);
        var result = Enumerable.Repeat(double.NaN, closes.Count).ToArray();
        if (closes.Count <= period) return result;

        double gain = 0;
        double loss = 0;
        for (var index = 1; index <= period; index++)
        {
            var change = closes[index] - closes[index - 1];
            if (change >= 0) gain += change;
            else loss -= change;
        }

        var averageGain = gain / period;
        var averageLoss = loss / period;
        result[period] = ToRsi(averageGain, averageLoss);

        for (var index = period + 1; index < closes.Count; index++)
        {
            var change = closes[index] - closes[index - 1];
            averageGain = ((averageGain * (period - 1)) + Math.Max(change, 0)) / period;
            averageLoss = ((averageLoss * (period - 1)) + Math.Max(-change, 0)) / period;
            result[index] = ToRsi(averageGain, averageLoss);
        }
        return result;
    }

    public static double[] Atr(
        IReadOnlyList<double> highs,
        IReadOnlyList<double> lows,
        IReadOnlyList<double> closes,
        int period)
    {
        ValidatePeriod(period);
        if (highs.Count != lows.Count || highs.Count != closes.Count)
            throw new ArgumentException("Les séries ATR doivent avoir la même longueur.");

        var trueRanges = new double[closes.Count];
        for (var index = 0; index < closes.Count; index++)
        {
            trueRanges[index] = index == 0
                ? highs[index] - lows[index]
                : Math.Max(
                    highs[index] - lows[index],
                    Math.Max(
                        Math.Abs(highs[index] - closes[index - 1]),
                        Math.Abs(lows[index] - closes[index - 1])));
        }
        return Ema(trueRanges, period);
    }

    public static double StdDevReturns(IReadOnlyList<double> closes, int period)
    {
        ValidatePeriod(period);
        if (closes.Count < period + 1) return 0;
        var returns = new List<double>();
        for (var index = closes.Count - period; index < closes.Count; index++)
        {
            if (index <= 0 || closes[index - 1] == 0) continue;
            returns.Add(closes[index] / closes[index - 1] - 1.0);
        }
        if (returns.Count < 2) return 0;
        var mean = returns.Average();
        return Math.Sqrt(returns.Sum(value => Math.Pow(value - mean, 2)) / (returns.Count - 1));
    }

    public static double VolumeRatio(IReadOnlyList<double> volumes, int period)
    {
        ValidatePeriod(period);
        if (volumes.Count < period + 1) return 1;
        var average = volumes.Skip(volumes.Count - period - 1).Take(period).Average();
        return average <= 0 ? 1 : volumes[^1] / average;
    }

    private static double ToRsi(double averageGain, double averageLoss)
    {
        if (averageGain == 0 && averageLoss == 0) return 50;
        if (averageLoss == 0) return 100;
        return 100 - 100 / (1 + averageGain / averageLoss);
    }

    private static void ValidatePeriod(int period)
    {
        if (period <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(period),
                "La période doit être strictement positive.");
    }
}
