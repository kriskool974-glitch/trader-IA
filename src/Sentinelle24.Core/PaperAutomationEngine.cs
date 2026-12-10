namespace Sentinelle24.Core;

public sealed record AutomationAction(
    DateTimeOffset TimestampUtc,
    string Product,
    string Action,
    string Reason,
    double Amount = 0,
    double ProfitLoss = 0,
    AutomationSeverity Severity = AutomationSeverity.Information,
    bool NotifyHuman = false,
    int CountdownSeconds = 0,
    string? ReplacementProduct = null,
    double EstimatedCost = 0);

public enum AutomationSeverity
{
    Information,
    Warning,
    Critical
}

public sealed record PositionHealthAssessment(
    string Health,
    string Recommendation,
    AutomationSeverity Severity);

public static class PositionMonitoringPolicy
{
    // Mode réactif fictif : on détecte tôt, mais une rotation exige trois
    // cotations successives afin de ne pas vendre sur un seul tick bruité.
    public const double WarningLossFraction = -0.0035;
    public const double RotationLossFraction = -0.0060;
    public const double CriticalLossFraction = -0.0100;
    public const int RequiredConsecutiveConfirmations = 3;

    public static PositionHealthAssessment Assess(
        PaperPosition position,
        AnalysisResult? analysis,
        AnalysisResult? replacement = null)
    {
        var analysisWeak = analysis is null || !analysis.ForecastReady ||
                           analysis.Signal != "HAUSSE" || analysis.ProbabilityUp < 0.53 ||
                           analysis.Momentum1 < -0.003 && analysis.MomentumAcceleration < 0;
        var replacementBetter = analysis is not null && replacement is not null &&
            DecisionPolicy.SelectionScore(replacement) >=
            DecisionPolicy.SelectionScore(analysis) + 0.25;

        if (position.ProfitLossPercent <= CriticalLossFraction)
            return new PositionHealthAssessment(
                "SORTIE PROBABLE",
                replacement is null
                    ? "Protection IA : perte forte, sortie contrôlée si le cours reste confirmé."
                    : $"Rotation IA préparée vers {replacement.Product}.",
                AutomationSeverity.Critical);
        if (position.ProfitLossPercent <= RotationLossFraction &&
            (analysisWeak || replacementBetter))
            return new PositionHealthAssessment(
                "REMPLACEMENT À CONFIRMER",
                replacement is null
                    ? "Dégradation détectée; attente d'une seconde confirmation."
                    : $"{replacement.Product} est mieux classé; seconde confirmation requise.",
                AutomationSeverity.Warning);
        if (position.ProfitLossPercent <= WarningLossFraction || analysisWeak)
            return new PositionHealthAssessment(
                "À SURVEILLER",
                replacement is null
                    ? "Alerte humaine active; conserver sous contrôle."
                    : $"Surveiller {replacement.Product} comme remplacement possible.",
                AutomationSeverity.Warning);
        return new PositionHealthAssessment(
            "STABLE",
            "Conserver avec stop, objectif et stop suiveur actifs.",
            AutomationSeverity.Information);
    }
}

public sealed class PaperAutomationEngine
{
    private readonly PaperPortfolio _portfolio;
    private readonly RiskSettings _settings;
    private readonly double _recommendedOrderAmount;
    private readonly RotationGovernance _governance;
    private readonly Dictionary<string, DegradationState> _degradation =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _lastExitAt =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _lastWarningAt =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _cancelledRotationUntil =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PendingMakerEntry> _makerEntries =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ordre d'achat limite (maker) qui attend au prix acheteur.</summary>
    public sealed record PendingMakerEntry(string Product, double Limit, double Amount, DateTimeOffset CreatedUtc, string Reason);

    public IReadOnlyCollection<PendingMakerEntry> PendingMakerEntries => _makerEntries.Values;

    public PaperAutomationEngine(
        PaperPortfolio portfolio,
        RiskSettings settings,
        double recommendedOrderAmount = 20,
        RotationGovernance? governance = null)
    {
        _portfolio = portfolio ?? throw new ArgumentNullException(nameof(portfolio));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _settings.Validate();
        if (!double.IsFinite(recommendedOrderAmount) || recommendedOrderAmount <= 0)
            throw new ArgumentOutOfRangeException(nameof(recommendedOrderAmount));
        _recommendedOrderAmount = recommendedOrderAmount;
        _governance = governance ?? new RotationGovernance();
    }

    public RotationGovernance Governance => _governance;

    public void CancelPendingRotation(string product, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(product)) return;
        _degradation.Remove(product);
        _cancelledRotationUntil[product] = nowUtc.AddMinutes(10);
    }

    public IReadOnlyList<AutomationAction> Process(
        IEnumerable<AnalysisResult> analyses,
        IReadOnlyDictionary<string, MarketQuote> quotes,
        DateTimeOffset nowUtc,
        TimeSpan maximumQuoteAge,
        bool allowEntries,
        bool allowDiscretionaryRotation = true,
        IReadOnlyDictionary<string, IReadOnlyList<double>>? recentReturns = null)
    {
        var byProduct = analyses
            .Where(result => result.IsValid)
            .GroupBy(result => result.Product, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);
        var actions = ManageExistingPositions(
            byProduct,
            quotes,
            nowUtc,
            maximumQuoteAge,
            allowDiscretionaryRotation,
            recentReturns).ToList();
        _governance.Observe(quotes, _portfolio, nowUtc);
        if (_makerEntries.Count > 0)
            actions.AddRange(ProcessMakerEntries(quotes, nowUtc, maximumQuoteAge, allowEntries));
        var rotationTargets = actions
            .Where(action => action.Action == "VENTE SIMULÉE" &&
                             !string.IsNullOrWhiteSpace(action.ReplacementProduct))
            .Select(action => action.ReplacementProduct!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!allowEntries ||
            rotationTargets.Count == 0 && actions.Any(action => action.CountdownSeconds > 0))
            return actions;

        foreach (var result in DecisionPolicy.Rank(byProduct.Values)
                     .Where(DecisionPolicy.IsEligible)
                     .OrderByDescending(result => rotationTargets.Contains(result.Product)))
        {
            if (_portfolio.Positions.Any(position =>
                    position.Product.Equals(result.Product, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (_makerEntries.ContainsKey(result.Product)) continue;
            if (result.EstimatedNetEdgeFraction < _settings.MinimumNetEdgeFraction)
                continue;
            if (_lastExitAt.TryGetValue(result.Product, out var lastExit) &&
                nowUtc - lastExit < TimeSpan.FromMinutes(_settings.CooldownMinutes))
                continue;
            if (recentReturns is not null)
            {
                var correlated = PositionCorrelation.FindStrongest(
                    result.Product,
                    _portfolio.Positions.Select(position => position.Product),
                    recentReturns,
                    _settings.MaximumPositionCorrelation);
                if (correlated is not null)
                {
                    actions.Add(new AutomationAction(
                        nowUtc,
                        result.Product,
                        "BLOQUÉ",
                        $"corrélation {correlated.Correlation:P0} avec {correlated.ExistingProduct}"));
                    continue;
                }
            }
            var block = RiskManager.EntryBlockReason(
                _portfolio.CurrentDrawdown,
                _portfolio.DailyProfitLoss,
                _portfolio.SessionStartEquity,
                _portfolio.Positions.Count + _makerEntries.Count,
                _settings);
            if (block is not null)
            {
                actions.Add(new AutomationAction(nowUtc, result.Product, "BLOQUÉ", block));
                break;
            }
            if (!TryFreshQuote(result.Product, quotes, nowUtc, maximumQuoteAge, out var quote))
                continue;
            if (quote.SpreadPercent > 0.015)
            {
                actions.Add(new AutomationAction(
                    nowUtc,
                    result.Product,
                    "BLOQUÉ",
                    $"spread excessif {quote.SpreadPercent:P2}"));
                continue;
            }
            if ((quote.MirrorSource is not null || quote.SecondaryMirrorSource is not null) &&
                quote.MirrorDeviationPercent > 0.02)
            {
                actions.Add(new AutomationAction(
                    nowUtc,
                    result.Product,
                    "BLOQUÉ",
                    $"écart entre sources {quote.MirrorDeviationPercent:P2}"));
                continue;
            }

            var estimatedFill = _portfolio.Costs.BuyFill(quote.Ask);
            var stop = estimatedFill * (1 - _settings.StopLossFraction);
            var amount = RiskManager.ComputeOrderAmount(
                _portfolio.TotalValue,
                _portfolio.Cash,
                _portfolio.GrossExposure,
                estimatedFill,
                stop,
                _settings);
            amount = Math.Min(amount, _recommendedOrderAmount);
            amount *= DecisionPolicy.PositionSizeFactor(result);
            amount = Math.Min(amount, _portfolio.Cash - _makerEntries.Values.Sum(entry => entry.Amount));
            if (amount < _settings.MinimumOrderAmount) continue;
            if (_settings.MakerEntries)
            {
                // Ordre limite au prix acheteur : frais maker, aucun glissement. S'il n'est pas exécuté
                // à temps, il est annulé plutôt que remplacé par un achat au marché (frais taker).
                var reason = DecisionPolicy.IsPrudent(result)
                    ? $"candidat prudent {result.SourceTier}"
                    : $"quorum {result.SourceTier} validé";
                _makerEntries[result.Product] = new PendingMakerEntry(result.Product, quote.Bid, amount, nowUtc, reason);
                actions.Add(new AutomationAction(
                    nowUtc,
                    result.Product,
                    "ORDRE LIMITE",
                    $"{reason} : achat limite (maker) placé au prix acheteur, valable {_settings.MakerOrderTimeoutSeconds / 60.0:0.#} min",
                    amount));
                continue;
            }
            if (!_portfolio.Buy(
                    result.Product,
                    amount,
                    quote.Ask,
                    quote.TimestampUtc,
                    quote.Source,
                    _settings.StopLossFraction,
                    _settings.TakeProfitFraction,
                    _settings.TrailingStopFraction,
                    DecisionOrigin.Ai))
                continue;
            _portfolio.UpdatePrice(
                result.Product,
                quote.Bid,
                quote.TimestampUtc,
                quote.Source,
                _settings.TrailingStopFraction);
            _governance.AttachReplacement(result.Product, amount, estimatedFill, nowUtc);
            actions.Add(new AutomationAction(
                nowUtc,
                result.Product,
                "ACHAT SIMULÉ",
                DecisionPolicy.IsPrudent(result)
                    ? $"candidat prudent {result.SourceTier} : taille fictive limitée à {DecisionPolicy.PositionSizeFactor(result):P0}"
                    : result.SourceTier == "A"
                        ? "quorum A et contrôles de risque validés"
                        : "quorum B : taille réduite de moitié et contrôles de risque validés",
                amount));
        }
        return actions;
    }

    private IEnumerable<AutomationAction> ManageExistingPositions(
        IReadOnlyDictionary<string, AnalysisResult> analyses,
        IReadOnlyDictionary<string, MarketQuote> quotes,
        DateTimeOffset nowUtc,
        TimeSpan maximumQuoteAge,
        bool allowDiscretionaryRotation,
        IReadOnlyDictionary<string, IReadOnlyList<double>>? recentReturns)
    {
        var plannedReplacements = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var snapshot in _portfolio.Positions.ToList())
        {
            if (!TryFreshQuote(snapshot.Product, quotes, nowUtc, maximumQuoteAge, out var quote))
                continue;

            // On vérifie les seuils déjà connus avant de relever le trailing stop.
            var rawBid = quote.Bid;
            var tickDown = snapshot.CurrentPrice > 0 &&
                           _portfolio.Costs.SellFill(rawBid) < snapshot.CurrentPrice * (1 - 0.0000001);
            var deteriorationConfirmed = false;
            var rotationPressure = false;
            AnalysisResult? replacement = null;
            AnalysisResult? currentAnalysis = null;
            SmartRotationEvaluation? smartRotation = null;
            var continuousRotation = false;
            if (analyses.TryGetValue(snapshot.Product, out var foundAnalysis))
            {
                currentAnalysis = foundAnalysis;
                var candidates = DecisionPolicy.Rank(analyses.Values)
                    .Where(DecisionPolicy.IsEligible)
                    .Where(candidate => !candidate.Product.Equals(snapshot.Product, StringComparison.OrdinalIgnoreCase))
                    .Where(candidate => !_portfolio.Positions.Any(position =>
                        position.Product.Equals(candidate.Product, StringComparison.OrdinalIgnoreCase)))
                    .Where(candidate => !plannedReplacements.Contains(candidate.Product))
                    .Where(candidate => candidate.Signal.Equals("HAUSSE", StringComparison.OrdinalIgnoreCase) &&
                                        candidate.Momentum1 > 0)
                    .Where(candidate => !_lastExitAt.TryGetValue(candidate.Product, out var lastExit) ||
                                        nowUtc - lastExit >= TimeSpan.FromMinutes(_settings.CooldownMinutes))
                    .Where(candidate => IsExecutableCandidate(
                        candidate.Product,
                        quotes,
                        nowUtc,
                        maximumQuoteAge))
                    .Where(candidate => recentReturns is null || PositionCorrelation.FindStrongest(
                        candidate.Product,
                        _portfolio.Positions
                            .Where(position => !position.Product.Equals(snapshot.Product, StringComparison.OrdinalIgnoreCase))
                            .Select(position => position.Product),
                        recentReturns,
                        _settings.MaximumPositionCorrelation) is null)
                    .ToList();
                replacement = candidates.FirstOrDefault();
                if (allowDiscretionaryRotation &&
                    _settings.ContinuousRotationOnTickDown &&
                    tickDown && replacement is not null)
                {
                    smartRotation = SmartRotationPolicy.Evaluate(
                        snapshot,
                        currentAnalysis,
                        replacement,
                        quote,
                        _portfolio.Costs);
                    continuousRotation = smartRotation.ShouldRotate;
                }
                var replacementBetter = replacement is not null &&
                    DecisionPolicy.SelectionScore(replacement) >=
                    DecisionPolicy.SelectionScore(currentAnalysis) + 0.25;
                var analysisWeak = !currentAnalysis.ForecastReady ||
                                   currentAnalysis.Signal != "HAUSSE" ||
                                   currentAnalysis.ProbabilityUp < 0.53 ||
                                   currentAnalysis.Momentum1 < -0.003 &&
                                   currentAnalysis.MomentumAcceleration < 0;
                rotationPressure = snapshot.ProfitLossPercent <= PositionMonitoringPolicy.RotationLossFraction &&
                                   (analysisWeak || replacementBetter);
                _degradation.TryGetValue(snapshot.Product, out var state);
                var observationStamp = quote.TimestampUtc;
                if (state.LastObservationUtc != observationStamp)
                {
                    var underPressure = continuousRotation || rotationPressure ||
                                        snapshot.ProfitLossPercent <= PositionMonitoringPolicy.CriticalLossFraction ||
                                        currentAnalysis.Signal == "BAISSE" && currentAnalysis.Confidence >= 0.10;
                    var count = underPressure ? state.Count + 1 : 0;
                    var firstObserved = underPressure
                        ? state.Count == 0 ? nowUtc : state.FirstObservedUtc
                        : default;
                    state = new DegradationState(observationStamp, firstObserved, count);
                    _degradation[snapshot.Product] = state;
                }
                var rotationCancelled = _cancelledRotationUntil.TryGetValue(snapshot.Product, out var cancelledUntil) &&
                                        cancelledUntil > nowUtc;
                deteriorationConfirmed = continuousRotation ||
                    state.Count >= PositionMonitoringPolicy.RequiredConsecutiveConfirmations &&
                    state.FirstObservedUtc != default &&
                    nowUtc - state.FirstObservedUtc >= TimeSpan.FromSeconds(_settings.RotationConfirmationSeconds) &&
                    !rotationCancelled &&
                    nowUtc - snapshot.OpenedAt >= TimeSpan.FromSeconds(30);

                if (!continuousRotation && allowDiscretionaryRotation &&
                    (rotationPressure || snapshot.ProfitLossPercent <= PositionMonitoringPolicy.CriticalLossFraction) &&
                    !deteriorationConfirmed &&
                    !rotationCancelled && state.FirstObservedUtc != default)
                {
                    var remaining = Math.Max(1, (int)Math.Ceiling(
                        _settings.RotationConfirmationSeconds -
                        (nowUtc - state.FirstObservedUtc).TotalSeconds));
                    yield return new AutomationAction(
                        nowUtc,
                        snapshot.Product,
                        "ROTATION EN ATTENTE",
                        replacement is null
                            ? "dégradation à confirmer; aucun remplaçant validé"
                            : $"remplacement proposé : {replacement.Product}",
                        Severity: AutomationSeverity.Warning,
                        CountdownSeconds: remaining,
                        ReplacementProduct: replacement?.Product);
                }
            }

            if (allowDiscretionaryRotation && tickDown && replacement is not null &&
                smartRotation is { ShouldRotate: false } &&
                (!_lastWarningAt.TryGetValue(snapshot.Product, out var shieldAt) ||
                 nowUtc - shieldAt >= TimeSpan.FromSeconds(30)))
            {
                _lastWarningAt[snapshot.Product] = nowUtc;
                yield return new AutomationAction(
                    nowUtc,
                    snapshot.Product,
                    "BOUCLIER SENTINELLE",
                    $"baisse détectée immédiatement, rotation évitée : {smartRotation.Reason}",
                    Severity: AutomationSeverity.Warning,
                    NotifyHuman: true,
                    ReplacementProduct: replacement.Product);
            }

            var strongLoss = snapshot.ProfitLossPercent <= PositionMonitoringPolicy.CriticalLossFraction &&
                             nowUtc - snapshot.OpenedAt >= TimeSpan.FromSeconds(30);
            if (!allowDiscretionaryRotation && (strongLoss || deteriorationConfirmed) &&
                (!_lastWarningAt.TryGetValue(snapshot.Product, out var recommendationAt) ||
                 nowUtc - recommendationAt >= TimeSpan.FromSeconds(30)))
            {
                _lastWarningAt[snapshot.Product] = nowUtc;
                yield return new AutomationAction(
                    nowUtc,
                    snapshot.Product,
                    "RECOMMANDATION IA",
                    $"vendre ou remplacer : dégradation confirmée ({snapshot.ProfitLossPercent:P2}); décision laissée à l'humain",
                    Severity: AutomationSeverity.Critical,
                    NotifyHuman: true);
            }
            var shouldWarn = tickDown ||
                             snapshot.ProfitLossPercent <= PositionMonitoringPolicy.WarningLossFraction ||
                             currentAnalysis is not null &&
                             (!currentAnalysis.ForecastReady || currentAnalysis.Signal != "HAUSSE");
            if (shouldWarn && !strongLoss && !deteriorationConfirmed &&
                (!_lastWarningAt.TryGetValue(snapshot.Product, out var warnedAt) ||
                 nowUtc - warnedAt >= TimeSpan.FromSeconds(30)))
            {
                _lastWarningAt[snapshot.Product] = nowUtc;
                var replacementText = replacement is null
                    ? "aucun remplacement plus solide n'est encore validé"
                    : $"remplacement surveillé : {replacement.Product}";
                yield return new AutomationAction(
                    nowUtc,
                    snapshot.Product,
                    "ALERTE IA",
                    $"position à surveiller ({snapshot.ProfitLossPercent:P2}) ; {replacementText}",
                    Severity: AutomationSeverity.Warning,
                    NotifyHuman: true);
            }

            var immediateTickRotation = continuousRotation;
            var reason = snapshot.StopPrice > 0 && rawBid <= snapshot.StopPrice
                ? PaperExitReason.StopLoss
                : snapshot.TrailingStopPrice > 0 && rawBid <= snapshot.TrailingStopPrice
                    ? PaperExitReason.TrailingStop
                    : snapshot.TargetPrice > 0 && rawBid >= snapshot.TargetPrice
                        ? PaperExitReason.TakeProfit
                        : allowDiscretionaryRotation && (immediateTickRotation || deteriorationConfirmed)
                            ? PaperExitReason.SignalDeterioration
                            : nowUtc - snapshot.OpenedAt >=
                              TimeSpan.FromHours(_settings.MaximumHoldingHours)
                                ? PaperExitReason.MaximumHoldingPeriod
                                : (PaperExitReason?)null;

            // Détention minimale : pas de sortie « de confort » trop tôt (chaque aller-retour coûte des frais).
            // Les stops, le take profit et une perte critique restent immédiats.
            if (reason == PaperExitReason.SignalDeterioration && _settings.MinimumHoldingMinutes > 0 &&
                nowUtc - snapshot.OpenedAt < TimeSpan.FromMinutes(_settings.MinimumHoldingMinutes) &&
                snapshot.ProfitLossPercent > PositionMonitoringPolicy.CriticalLossFraction)
            {
                reason = null;
                immediateTickRotation = false;
            }

            var estimatedRotationCost = reason == PaperExitReason.SignalDeterioration && replacement is not null
                ? EstimateRotationCost(snapshot)
                : 0;
            if (!immediateTickRotation && reason == PaperExitReason.SignalDeterioration && replacement is not null &&
                !_governance.CanRotate(nowUtc, estimatedRotationCost, _settings, out var rotationBlock))
            {
                yield return new AutomationAction(
                    nowUtc,
                    snapshot.Product,
                    "ROTATION BLOQUÉE",
                    rotationBlock,
                    Severity: AutomationSeverity.Warning,
                    NotifyHuman: true,
                    ReplacementProduct: replacement.Product,
                    EstimatedCost: estimatedRotationCost);
                _degradation.Remove(snapshot.Product);
                _portfolio.UpdatePrice(
                    snapshot.Product,
                    rawBid,
                    quote.TimestampUtc,
                    quote.Source,
                    _settings.TrailingStopFraction);
                continue;
            }

            var makerExit = reason == PaperExitReason.TakeProfit && _settings.MakerTakeProfit && snapshot.TargetPrice > 0;
            if (reason is not null && _portfolio.SellAll(
                    snapshot.Product,
                    makerExit ? snapshot.TargetPrice : rawBid,
                    out var proceeds,
                    out var profitLoss,
                    reason.Value,
                    quote.TimestampUtc,
                    makerExit))
            {
                _degradation.Remove(snapshot.Product);
                _lastWarningAt.Remove(snapshot.Product);
                _lastExitAt[snapshot.Product] = nowUtc;
                var exitReason = reason == PaperExitReason.SignalDeterioration
                    ? immediateTickRotation && replacement is not null
                        ? $"rotation intelligente : {smartRotation?.Reason}; remplacement par {replacement.Product}"
                        : replacement is null
                        ? $"protection IA : dégradation confirmée ({snapshot.ProfitLossPercent:P2})"
                        : $"rotation IA : dégradation confirmée, prochain candidat {replacement.Product}"
                    : ExitLabel(reason.Value);
                if (reason == PaperExitReason.SignalDeterioration && replacement is not null)
                {
                    plannedReplacements.Add(replacement.Product);
                    var exitTrade = _portfolio.Trades[^1];
                    _governance.Record(
                        nowUtc,
                        snapshot,
                        exitTrade,
                        replacement.Product,
                        estimatedRotationCost,
                        DecisionOrigin.Ai);
                }
                yield return new AutomationAction(
                    nowUtc,
                    snapshot.Product,
                    "VENTE SIMULÉE",
                    exitReason,
                    proceeds,
                    profitLoss,
                    reason == PaperExitReason.SignalDeterioration
                        ? AutomationSeverity.Critical
                        : AutomationSeverity.Information,
                    NotifyHuman: true,
                    ReplacementProduct: replacement?.Product,
                    EstimatedCost: estimatedRotationCost);
                continue;
            }

            _portfolio.UpdatePrice(
                snapshot.Product,
                rawBid,
                quote.TimestampUtc,
                quote.Source,
                _settings.TrailingStopFraction);
        }
    }

    private IEnumerable<AutomationAction> ProcessMakerEntries(
        IReadOnlyDictionary<string, MarketQuote> quotes,
        DateTimeOffset nowUtc,
        TimeSpan maximumQuoteAge,
        bool allowEntries)
    {
        foreach (var entry in _makerEntries.Values.ToList())
        {
            if (!allowEntries)
            {
                _makerEntries.Remove(entry.Product);
                yield return new AutomationAction(nowUtc, entry.Product, "ORDRE LIMITE ANNULÉ",
                    "pilote arrêté ou en pause : ordre limite retiré", entry.Amount);
                continue;
            }
            var filled = TryFreshQuote(entry.Product, quotes, nowUtc, maximumQuoteAge, out var quote) &&
                         (quote.Ask <= entry.Limit || quote.Last > 0 && quote.Last < entry.Limit);
            if (filled)
            {
                _makerEntries.Remove(entry.Product);
                if (_portfolio.Buy(
                        entry.Product,
                        Math.Min(entry.Amount, _portfolio.Cash),
                        entry.Limit,
                        quote.TimestampUtc,
                        quote.Source,
                        _settings.StopLossFraction,
                        _settings.TakeProfitFraction,
                        _settings.TrailingStopFraction,
                        DecisionOrigin.Ai,
                        asMaker: true))
                {
                    _portfolio.UpdatePrice(entry.Product, quote.Bid, quote.TimestampUtc, quote.Source,
                        _settings.TrailingStopFraction);
                    _governance.AttachReplacement(entry.Product, entry.Amount, entry.Limit, nowUtc);
                    yield return new AutomationAction(nowUtc, entry.Product, "ACHAT SIMULÉ",
                        $"{entry.Reason} : ordre limite maker exécuté à {entry.Limit:0.########} € (frais maker {_portfolio.Costs.MakerRate:P2}, sans glissement)",
                        entry.Amount);
                }
                continue;
            }
            if (nowUtc - entry.CreatedUtc >= TimeSpan.FromSeconds(_settings.MakerOrderTimeoutSeconds))
            {
                _makerEntries.Remove(entry.Product);
                _lastExitAt[entry.Product] = nowUtc - TimeSpan.FromMinutes(_settings.CooldownMinutes) + TimeSpan.FromMinutes(15);
                yield return new AutomationAction(nowUtc, entry.Product, "ORDRE LIMITE ANNULÉ",
                    "pas exécuté à temps : on n'achète pas au marché pour éviter les frais taker", entry.Amount);
            }
        }
    }

    private static bool TryFreshQuote(
        string product,
        IReadOnlyDictionary<string, MarketQuote> quotes,
        DateTimeOffset nowUtc,
        TimeSpan maximumQuoteAge,
        out MarketQuote quote)
    {
        if (quotes.TryGetValue(product, out var found) && found.IsFresh(nowUtc, maximumQuoteAge))
        {
            quote = found;
            return true;
        }
        quote = default!;
        return false;
    }

    private static bool IsExecutableCandidate(
        string product,
        IReadOnlyDictionary<string, MarketQuote> quotes,
        DateTimeOffset nowUtc,
        TimeSpan maximumQuoteAge)
    {
        if (!TryFreshQuote(product, quotes, nowUtc, maximumQuoteAge, out var quote)) return false;
        if (quote.SpreadPercent > 0.015) return false;
        return (quote.MirrorSource is null && quote.SecondaryMirrorSource is null) ||
               quote.MirrorDeviationPercent <= 0.02;
    }

    private static string ExitLabel(PaperExitReason reason) => reason switch
    {
        PaperExitReason.StopLoss => "stop de protection",
        PaperExitReason.TakeProfit => "objectif atteint",
        PaperExitReason.TrailingStop => "stop suiveur",
        PaperExitReason.SignalDeterioration => "dégradation confirmée du signal",
        _ => reason.ToString()
    };

    private double EstimateRotationCost(PaperPosition oldPosition)
    {
        var exitNotional = Math.Max(0, oldPosition.Quantity * oldPosition.CurrentPrice);
        var entryNotional = Math.Min(_recommendedOrderAmount, Math.Max(0, _portfolio.Cash + oldPosition.CurrentValue));
        return oldPosition.EstimatedExitFee +
               exitNotional * _portfolio.Costs.SlippageRate +
               entryNotional * (_portfolio.Costs.TakerFeeRate + _portfolio.Costs.SlippageRate);
    }

    private readonly record struct DegradationState(
        DateTimeOffset LastObservationUtc,
        DateTimeOffset FirstObservedUtc,
        int Count);
}
