namespace Sentinelle24.Core;

public sealed record EquityPoint(DateTimeOffset TimestampUtc, double Equity);

public sealed record BacktestMetrics(
    double TotalReturn,
    double AnnualizedReturn,
    double AnnualizedSharpe,
    double MaximumDrawdown,
    int TradeCount,
    double WinRate,
    double ProfitFactor,
    double AverageTrade,
    double ExposureFraction,
    double TotalFees,
    bool HasMinimumSample);

public sealed record BacktestResult(
    string Product,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    BacktestMetrics Metrics,
    IReadOnlyList<PaperTrade> Trades,
    IReadOnlyList<EquityPoint> EquityCurve,
    string ExecutionConvention);

public sealed record WalkForwardFold(
    int Number,
    DateTimeOffset TrainingEndUtc,
    DateTimeOffset ValidationStartUtc,
    DateTimeOffset ValidationEndUtc,
    BacktestMetrics Metrics);

public sealed record WalkForwardResult(
    string Product,
    IReadOnlyList<WalkForwardFold> Folds,
    double MeanValidationReturn,
    double MedianValidationReturn,
    double ProfitableFoldFraction,
    bool IsStable);

public sealed record BacktestSettings
{
    public double InitialCapital { get; init; } = 10_000;
    public int GranularitySeconds { get; init; } = 3_600;
    public int WarmupBars { get; init; } = 100;
    public int SignalExitConfirmations { get; init; } = 2;
    public int MinimumBarsBeforeSignalExit { get; init; } = 3;
    public TradingCosts Costs { get; init; } = TradingCosts.ConservativePaper;
    public RiskSettings Risk { get; init; } = RiskSettings.Conservative;
    /// <summary>Modèle appris du direct : appliqué à l'identique dans le backtest (null = pas encore entraîné).</summary>
    public CalibrationModel? Calibration { get; init; }

    public void Validate()
    {
        if (!double.IsFinite(InitialCapital) || InitialCapital <= 0)
            throw new ArgumentOutOfRangeException(nameof(InitialCapital));
        if (GranularitySeconds <= 0) throw new ArgumentOutOfRangeException(nameof(GranularitySeconds));
        if (WarmupBars < 80) throw new ArgumentOutOfRangeException(nameof(WarmupBars));
        if (SignalExitConfirmations <= 0)
            throw new ArgumentOutOfRangeException(nameof(SignalExitConfirmations));
        if (MinimumBarsBeforeSignalExit < 0)
            throw new ArgumentOutOfRangeException(nameof(MinimumBarsBeforeSignalExit));
        Costs.Validate();
        Risk.Validate();
    }
}

public sealed class BacktestEngine
{
    private const string Convention =
        "Signal calculé à la clôture, exécution à l'ouverture suivante; frais et slippage sur chaque côté; " +
        "si stop et objectif sont touchés dans la même bougie, le stop est exécuté en premier.";


    public BacktestResult Run(
        string product,
        IReadOnlyList<Candle> candles,
        BacktestSettings? settings = null,
        Func<AnalysisResult, bool>? entryRule = null,
        int? validationStartIndex = null,
        int? validationEndExclusive = null)
    {
        settings ??= new BacktestSettings();
        settings.Validate();
        if (string.IsNullOrWhiteSpace(product)) throw new ArgumentException("Produit requis.", nameof(product));

        var ordered = candles
            .Where(IsUsable)
            .GroupBy(candle => candle.UnixTime)
            .Select(group => group.Last())
            .OrderBy(candle => candle.UnixTime)
            .ToList();
        if (ordered.Count <= settings.WarmupBars + 1)
            throw new ArgumentException("Historique insuffisant pour le backtest.", nameof(candles));

        var activeStart = Math.Max(settings.WarmupBars, validationStartIndex ?? settings.WarmupBars);
        var activeEnd = Math.Min(ordered.Count, validationEndExclusive ?? ordered.Count);
        if (activeEnd <= activeStart + 1)
            throw new ArgumentException("Fenêtre de validation insuffisante.");

        entryRule ??= DecisionPolicy.IsBacktestEligible;
        var prediction = new PredictionEngine(settings.Costs);
        var portfolio = new PaperPortfolio(settings.InitialCapital, settings.Costs);
        var equity = new List<EquityPoint>();
        var pendingEntry = false;
        PaperExitReason? pendingExit = null;
        var barsHeld = 0;
        var signalExitConfirmations = 0;
        var exposedBars = 0;
        var cooldownBarsRemaining = 0;
        var maximumHoldingBars = Math.Max(
            1,
            (int)Math.Ceiling(
                settings.Risk.MaximumHoldingHours * 3600d / settings.GranularitySeconds));
        var configuredCooldownBars = Math.Max(
            0,
            (int)Math.Ceiling(
                settings.Risk.CooldownMinutes * 60d / settings.GranularitySeconds));

        for (var index = activeStart; index < activeEnd; index++)
        {
            var bar = ordered[index];
            var timestamp = bar.UtcTime;

            if (pendingExit is not null && portfolio.Positions.Count > 0)
            {
                portfolio.SellAll(
                    product,
                    bar.Open,
                    out _,
                    out _,
                    pendingExit.Value,
                    timestamp);
                pendingExit = null;
                barsHeld = 0;
                signalExitConfirmations = 0;
                cooldownBarsRemaining = configuredCooldownBars;
            }

            if (pendingEntry && cooldownBarsRemaining > 0)
                pendingEntry = false;
            if (pendingEntry && portfolio.Positions.Count == 0)
            {
                var fill = settings.Costs.BuyFill(bar.Open);
                var stop = fill * (1 - settings.Risk.StopLossFraction);
                var block = RiskManager.EntryBlockReason(
                    portfolio.CurrentDrawdown,
                    portfolio.DailyProfitLoss,
                    portfolio.SessionStartEquity,
                    portfolio.Positions.Count,
                    settings.Risk);
                var amount = block is null
                    ? RiskManager.ComputeOrderAmount(
                        portfolio.TotalValue,
                        portfolio.Cash,
                        portfolio.GrossExposure,
                        fill,
                        stop,
                        settings.Risk)
                    : 0;
                if (amount > 0)
                {
                    portfolio.Buy(
                        product,
                        amount,
                        bar.Open,
                        timestamp,
                        "Backtest OHLC",
                        settings.Risk.StopLossFraction,
                        settings.Risk.TakeProfitFraction,
                        settings.Risk.TrailingStopFraction);
                    signalExitConfirmations = 0;
                }
                pendingEntry = false;
            }

            if (portfolio.Positions.Count > 0)
            {
                exposedBars++;
                barsHeld++;
                var position = portfolio.Positions[0];
                var stopHit = position.StopPrice > 0 && bar.Low <= position.StopPrice;
                var trailingHit = position.TrailingStopPrice > 0 && bar.Low <= position.TrailingStopPrice;
                var targetHit = position.TargetPrice > 0 && bar.High >= position.TargetPrice;
                PaperExitReason? protectiveReason = stopHit
                    ? PaperExitReason.StopLoss
                    : trailingHit
                        ? PaperExitReason.TrailingStop
                        : targetHit
                            ? PaperExitReason.TakeProfit
                            : null;
                if (protectiveReason is not null)
                {
                    var threshold = protectiveReason switch
                    {
                        PaperExitReason.StopLoss => position.StopPrice,
                        PaperExitReason.TrailingStop => position.TrailingStopPrice,
                        _ => position.TargetPrice
                    };
                    var rawExit = protectiveReason == PaperExitReason.TakeProfit
                        ? Math.Max(bar.Open, threshold)
                        : Math.Min(bar.Open, threshold);
                    portfolio.SellAll(
                        product,
                        rawExit,
                        out _,
                        out _,
                        protectiveReason.Value,
                        timestamp);
                    barsHeld = 0;
                    signalExitConfirmations = 0;
                    cooldownBarsRemaining = configuredCooldownBars;
                }
                else
                {
                    // Le nouveau trailing stop ne peut agir qu'à partir de la
                    // bougie suivante, évitant un ordre intrabougie inventé.
                    portfolio.UpdateHighWaterMark(
                        product,
                        bar.High,
                        settings.Risk.TrailingStopFraction);
                    portfolio.UpdatePrice(product, bar.Close, timestamp, "Backtest OHLC");
                }
            }

            equity.Add(new EquityPoint(timestamp, portfolio.TotalValue));

            // Même calcul qu'en direct : probabilité de hausse + score appris avec ses propres seuils.
            // Pas d'historique du consensus multi-source : accord des sources neutre (50 %).
            var analysis = LearnedScorePolicy.Apply(
                prediction.Analyse(
                    product,
                    ordered.Take(index + 1).ToList(),
                    settings.GranularitySeconds,
                    timestamp),
                settings.Calibration,
                0.50);
            if (portfolio.Positions.Count > 0)
            {
                signalExitConfirmations = analysis.IsValid &&
                                          analysis.Signal == "BAISSE" &&
                                          analysis.Confidence >= 0.10
                    ? signalExitConfirmations + 1
                    : 0;
                if (barsHeld >= settings.MinimumBarsBeforeSignalExit &&
                    signalExitConfirmations >= settings.SignalExitConfirmations)
                    pendingExit = PaperExitReason.SignalDeterioration;
                else if (barsHeld >= maximumHoldingBars)
                    pendingExit = PaperExitReason.MaximumHoldingPeriod;
            }
            else if (cooldownBarsRemaining == 0 &&
                     index + 1 < activeEnd && analysis.IsValid && entryRule(analysis))
            {
                pendingEntry = true;
            }
            if (portfolio.Positions.Count == 0 && cooldownBarsRemaining > 0)
                cooldownBarsRemaining--;
        }

        if (portfolio.Positions.Count > 0)
        {
            var finalBar = ordered[activeEnd - 1];
            portfolio.SellAll(
                product,
                finalBar.Close,
                out _,
                out _,
                PaperExitReason.EndOfBacktest,
                finalBar.UtcTime);
            equity[^1] = equity[^1] with { Equity = portfolio.TotalValue };
        }

        var metrics = ComputeMetrics(
            settings.InitialCapital,
            settings.GranularitySeconds,
            equity,
            portfolio.Trades,
            exposedBars,
            activeEnd - activeStart,
            portfolio.TotalFees);
        return new BacktestResult(
            product,
            ordered[activeStart].UtcTime,
            ordered[activeEnd - 1].UtcTime,
            metrics,
            portfolio.Trades.ToList(),
            equity,
            Convention);
    }

    public WalkForwardResult RunWalkForward(
        string product,
        IReadOnlyList<Candle> candles,
        int folds = 3,
        int minimumTrainingBars = 300,
        BacktestSettings? settings = null,
        Func<AnalysisResult, bool>? entryRule = null)
    {
        settings ??= new BacktestSettings();
        settings.Validate();
        if (folds < 2) throw new ArgumentOutOfRangeException(nameof(folds));
        if (minimumTrainingBars < settings.WarmupBars)
            throw new ArgumentOutOfRangeException(nameof(minimumTrainingBars));
        var ordered = candles.OrderBy(candle => candle.UnixTime).ToList();
        var remaining = ordered.Count - minimumTrainingBars;
        if (remaining < folds * 20)
            throw new ArgumentException("Historique insuffisant pour les fenêtres walk-forward.");
        var foldSize = remaining / folds;
        var results = new List<WalkForwardFold>();
        for (var fold = 0; fold < folds; fold++)
        {
            var start = minimumTrainingBars + fold * foldSize;
            var end = fold == folds - 1 ? ordered.Count : start + foldSize;
            var run = Run(product, ordered, settings, entryRule, start, end);
            results.Add(new WalkForwardFold(
                fold + 1,
                ordered[start - 1].UtcTime,
                ordered[start].UtcTime,
                ordered[end - 1].UtcTime,
                run.Metrics));
        }
        var returns = results.Select(result => result.Metrics.TotalReturn).OrderBy(value => value).ToList();
        var median = returns.Count % 2 == 1
            ? returns[returns.Count / 2]
            : (returns[returns.Count / 2 - 1] + returns[returns.Count / 2]) / 2;
        var profitable = returns.Count(value => value > 0) / (double)returns.Count;
        return new WalkForwardResult(
            product,
            results,
            returns.Average(),
            median,
            profitable,
            profitable >= 2d / 3 && median > 0 && results.All(result => result.Metrics.MaximumDrawdown < 0.20));
    }

    private static BacktestMetrics ComputeMetrics(
        double initialCapital,
        int granularitySeconds,
        IReadOnlyList<EquityPoint> equity,
        IReadOnlyList<PaperTrade> trades,
        int exposedBars,
        int totalBars,
        double totalFees)
    {
        var finalEquity = equity.Count == 0 ? initialCapital : equity[^1].Equity;
        var totalReturn = finalEquity / initialCapital - 1;
        var years = Math.Max(
            granularitySeconds / (365.0 * 86400),
            totalBars * granularitySeconds / (365.0 * 86400));
        var annualizedReturn = finalEquity > 0
            ? Math.Pow(finalEquity / initialCapital, 1 / years) - 1
            : -1;
        var returns = new List<double>();
        var previous = initialCapital;
        var peak = initialCapital;
        var maximumDrawdown = 0d;
        foreach (var point in equity)
        {
            if (previous > 0) returns.Add(point.Equity / previous - 1);
            previous = point.Equity;
            peak = Math.Max(peak, point.Equity);
            if (peak > 0) maximumDrawdown = Math.Max(maximumDrawdown, 1 - point.Equity / peak);
        }
        var mean = returns.Count == 0 ? 0 : returns.Average();
        var variance = returns.Count < 2
            ? 0
            : returns.Sum(value => Math.Pow(value - mean, 2)) / (returns.Count - 1);
        var periodsPerYear = 365d * 86400 / granularitySeconds;
        var sharpe = variance <= 0 ? 0 : mean / Math.Sqrt(variance) * Math.Sqrt(periodsPerYear);
        var wins = trades.Where(trade => trade.NetProfitLoss > 0).ToList();
        var losses = trades.Where(trade => trade.NetProfitLoss < 0).ToList();
        var grossProfit = wins.Sum(trade => trade.NetProfitLoss);
        var grossLoss = -losses.Sum(trade => trade.NetProfitLoss);
        var profitFactor = grossLoss > 0 ? grossProfit / grossLoss : grossProfit > 0 ? double.PositiveInfinity : 0;
        return new BacktestMetrics(
            totalReturn,
            annualizedReturn,
            sharpe,
            maximumDrawdown,
            trades.Count,
            trades.Count == 0 ? 0 : wins.Count / (double)trades.Count,
            profitFactor,
            trades.Count == 0 ? 0 : trades.Average(trade => trade.NetProfitLoss),
            totalBars <= 0 ? 0 : exposedBars / (double)totalBars,
            totalFees,
            trades.Count >= 30 && totalBars >= 1_000);
    }

    private static bool IsUsable(Candle candle) =>
        candle.UnixTime > 0 && double.IsFinite(candle.Low) &&
        double.IsFinite(candle.High) && double.IsFinite(candle.Open) &&
        double.IsFinite(candle.Close) && double.IsFinite(candle.Volume) &&
        candle.Low > 0 && candle.High >= candle.Low &&
        candle.Open >= candle.Low && candle.Open <= candle.High &&
        candle.Close >= candle.Low && candle.Close <= candle.High && candle.Volume >= 0;
}
