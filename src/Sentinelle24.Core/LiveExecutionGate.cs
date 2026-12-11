namespace Sentinelle24.Core;

/// <summary>Niveau de liberté laissé aux agents IA sur le vrai compte Coinbase.</summary>
public enum LiveTradingMode
{
    /// <summary>Rien ne part vers Coinbase.</summary>
    Off,
    /// <summary>Les agents travaillent en argent fictif sur les vrais prix (choix actuel de Christophe).</summary>
    Paper,
    /// <summary>Ordre réel préparé par les agents, envoyé seulement après un clic humain.</summary>
    Assisted,
    /// <summary>Ordre réel envoyé seul, dans le budget fixé.</summary>
    Live
}

public sealed record LiveTradingSettings(
    LiveTradingMode Mode = LiveTradingMode.Paper,
    double MaximumOrderEuros = 25,
    double DailyBudgetEuros = 100,
    int MaximumOpenPositions = 3,
    double MinimumOrderEuros = 1)
{
    public static LiveTradingSettings Default { get; } = new();
}

/// <summary>Ordre spot qu'un agent (ou l'humain) veut passer. Pas de levier ni de vente à découvert en réel.</summary>
public sealed record LiveOrderIntent(
    string Product,
    LiveOrderSide Side,
    double QuoteEuros,
    double BaseSize,
    string Origin,
    string Reason,
    double Leverage = 1,
    bool IsShort = false);

public enum LiveGateOutcome { Refused, PaperOnly, NeedsConfirmation, Approved }

public sealed record LiveGateDecision(LiveGateOutcome Outcome, string Reason, LiveOrderIntent Intent);

/// <summary>Autorisation d'envoyer UN ordre réel. Seule la barrière peut en créer ; utilisable une fois.</summary>
public sealed class LiveOrderTicket
{
    private int _used;

    internal LiveOrderTicket(LiveOrderIntent intent, string clientOrderId, bool confirmedByHuman)
    {
        Intent = intent;
        ClientOrderId = clientOrderId;
        ConfirmedByHuman = confirmedByHuman;
    }

    public LiveOrderIntent Intent { get; }
    public string ClientOrderId { get; }
    public bool ConfirmedByHuman { get; }

    internal bool TryConsume() => Interlocked.Exchange(ref _used, 1) == 0;
}

/// <summary>
/// Barrière de sécurité entre les agents et le vrai compte Coinbase. Tant que
/// <see cref="RealTradingUnlocked"/> est faux (réglage d'usine), aucun mode réel n'est possible :
/// tout reste en argent fictif.
/// </summary>
public sealed class LiveExecutionGate
{
    private readonly Dictionary<DateOnly, double> _spentByDay = new();

    public LiveExecutionGate(LiveTradingSettings? settings = null)
    {
        Settings = settings ?? LiveTradingSettings.Default;
    }

    public LiveTradingSettings Settings { get; private set; }
    public bool EmergencyStop { get; private set; }

    /// <summary>
    /// Verrou général. Il ne s'ouvre que par une action explicite de l'utilisateur
    /// (décision de Christophe : fictif d'abord, réel plus tard).
    /// </summary>
    public bool RealTradingUnlocked { get; private set; }

    public LiveTradingMode EffectiveMode =>
        EmergencyStop ? LiveTradingMode.Off :
        !RealTradingUnlocked && Settings.Mode is LiveTradingMode.Assisted or LiveTradingMode.Live
            ? LiveTradingMode.Paper
            : Settings.Mode;

    public void Configure(LiveTradingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!double.IsFinite(settings.MaximumOrderEuros) || settings.MaximumOrderEuros <= 0 ||
            !double.IsFinite(settings.DailyBudgetEuros) || settings.DailyBudgetEuros <= 0 ||
            settings.MaximumOpenPositions < 0)
            throw new ArgumentOutOfRangeException(nameof(settings));
        Settings = settings;
    }

    public void Unlock(bool humanConfirmed)
    {
        if (!humanConfirmed) throw new InvalidOperationException("Le réel ne s'ouvre que sur confirmation humaine.");
        RealTradingUnlocked = true;
    }

    public void Lock() => RealTradingUnlocked = false;

    /// <summary>Arrêt d'urgence : plus aucun ordre réel jusqu'à réarmement manuel.</summary>
    public void TriggerEmergencyStop() => EmergencyStop = true;

    public void ResetEmergencyStop() => EmergencyStop = false;

    public double SpentToday(DateTimeOffset now) =>
        _spentByDay.TryGetValue(DateOnly.FromDateTime(now.LocalDateTime), out var spent) ? spent : 0;

    public LiveGateDecision Evaluate(
        LiveOrderIntent intent,
        CoinbaseKeyPermissions? permissions,
        int openRealPositions,
        double heldBaseQuantity,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(intent);
        LiveGateDecision Refuse(string reason) => new(LiveGateOutcome.Refused, reason, intent);

        var mode = EffectiveMode;
        if (EmergencyStop) return Refuse("Arrêt d'urgence actif.");
        if (mode == LiveTradingMode.Off) return Refuse("Exécution arrêtée.");
        if (mode == LiveTradingMode.Paper)
            return new LiveGateDecision(LiveGateOutcome.PaperOnly, "Argent fictif : rien n'est envoyé à Coinbase.", intent);

        if (intent.Leverage > 1 || intent.IsShort)
            return Refuse("Levier et vente à découvert restent en fictif.");
        if (!intent.Product.EndsWith("-EUR", StringComparison.OrdinalIgnoreCase))
            return Refuse("Seuls les marchés en euros sont autorisés.");
        if (permissions is null) return Refuse("Clé Coinbase non vérifiée.");
        if (permissions.CanTransfer) return Refuse("Clé refusée : elle autorise les retraits. Crée une clé « Voir + Trader » seulement.");
        if (!permissions.CanTrade || !permissions.CanView) return Refuse("La clé n'a pas les droits Voir + Trader.");

        if (intent.Side == LiveOrderSide.Buy)
        {
            if (!double.IsFinite(intent.QuoteEuros) || intent.QuoteEuros < Settings.MinimumOrderEuros)
                return Refuse($"Montant trop petit (minimum {Settings.MinimumOrderEuros:0.##} €).");
            if (intent.QuoteEuros > Settings.MaximumOrderEuros)
                return Refuse($"Montant au-dessus du maximum par ordre ({Settings.MaximumOrderEuros:0.##} €).");
            if (SpentToday(now) + intent.QuoteEuros > Settings.DailyBudgetEuros)
                return Refuse($"Budget du jour atteint ({Settings.DailyBudgetEuros:0.##} €).");
            if (openRealPositions >= Settings.MaximumOpenPositions)
                return Refuse($"Déjà {openRealPositions} positions réelles ouvertes (maximum {Settings.MaximumOpenPositions}).");
        }
        else
        {
            if (!double.IsFinite(intent.BaseSize) || intent.BaseSize <= 0) return Refuse("Quantité à vendre invalide.");
            if (intent.BaseSize > heldBaseQuantity + 1e-12) return Refuse("On ne vend que ce qui est détenu.");
        }

        return mode == LiveTradingMode.Assisted
            ? new LiveGateDecision(LiveGateOutcome.NeedsConfirmation, "En attente de ta confirmation.", intent)
            : new LiveGateDecision(LiveGateOutcome.Approved, "Dans les limites fixées.", intent);
    }

    /// <summary>Délivre le ticket d'envoi. En mode Assisté, il faut la confirmation humaine.</summary>
    public LiveOrderTicket? Authorize(LiveGateDecision decision, bool confirmedByHuman, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (EmergencyStop || !RealTradingUnlocked) return null;
        var allowed = decision.Outcome == LiveGateOutcome.Approved ||
                      decision.Outcome == LiveGateOutcome.NeedsConfirmation && confirmedByHuman;
        if (!allowed) return null;
        if (decision.Intent.Side == LiveOrderSide.Buy)
        {
            var day = DateOnly.FromDateTime(now.LocalDateTime);
            _spentByDay[day] = SpentToday(now) + decision.Intent.QuoteEuros;
        }
        return new LiveOrderTicket(decision.Intent, "ge24-" + Guid.NewGuid().ToString("N"), confirmedByHuman);
    }
}

/// <summary>Un critère du bulletin des agents.</summary>
public sealed record ScorecardCriterion(string Label, bool Passed, string Detail);

/// <summary>
/// Bulletin des agents, calculé sur un compte « miroir du réel » : il rejoue chaque trade des agents
/// comme le ferait le vrai compte Coinbase. Seuls les achats comptent (en réel : comptant, sans levier
/// ni vente à découvert), avec une mise fixe et les frais du comptant (≈ 1,3 % l'aller-retour, glissement
/// compris). Les ventes à découvert des agents sont ignorées. Le compte à levier fictif (frais de type
/// futures, beaucoup plus faibles) ne sert plus à juger le passage au réel.
/// </summary>
public sealed record AgentScorecard(
    int Trades,
    int Wins,
    double WinRate,
    double NetProfitLoss,
    double ReturnFraction,
    double AverageWin,
    double AverageLoss,
    double ProfitFactor,
    double MaximumDrawdownFraction,
    double BestTrade,
    double WorstTrade,
    int Liquidations,
    double DaysCovered,
    IReadOnlyList<(string Product, double NetProfitLoss, int Trades)> ByProduct,
    IReadOnlyList<ScorecardCriterion> Criteria,
    int IgnoredShorts = 0,
    double AverageNetFraction = 0,
    double RoundTripCost = 0.013)
{
    public int PassedCriteria => Criteria.Count(criterion => criterion.Passed);
    public bool ReadyForReal => Criteria.Count > 0 && Criteria.All(criterion => criterion.Passed);

    public string Verdict => ReadyForReal
        ? "Les agents remplissent tous les critères sur le compte miroir du réel : tu peux envisager le réel avec un petit budget."
        : $"Pas encore prêts pour le réel : {PassedCriteria} critère(s) sur {Criteria.Count}.";

    /// <summary>Achats terminés exigés (un échantillon de 30 se remplit trop facilement par chance).</summary>
    public const int MinimumTrades = 100;
    public const double MinimumDays = 30;
    public const double MinimumProfitFactor = 1.3;
    /// <summary>Gain moyen net exigé par achat, frais du comptant déduits (0,003 = +0,3 %).</summary>
    public const double MinimumAverageNet = 0.003;
    public const double MaximumDrawdownAllowed = 0.15;

    /// <summary>Aller-retour du comptant Coinbase : 0,60 % à l'achat + 0,60 % à la vente + 0,05 % de glissement de chaque côté.</summary>
    public const double SpotRoundTripCost = 0.013;
    /// <summary>Mise de chaque achat du compte miroir.</summary>
    public const double MirrorStake = 100;
    /// <summary>Capital du compte miroir (10 mises) : la pire baisse se mesure sur ce capital.</summary>
    public const double MirrorCapital = 1_000;

    /// <summary>Résultat net d'un achat rejoué au comptant (fraction de la mise, frais déduits).</summary>
    public static double SpotNetFraction(LeveragedTrade trade, double roundTripCost = SpotRoundTripCost) =>
        trade.EntryPrice > 0 && trade.ExitPrice > 0 ? trade.ExitPrice / trade.EntryPrice - 1 - roundTripCost : -roundTripCost;

    public static AgentScorecard Compute(IReadOnlyList<LeveragedTrade> trades, DateTimeOffset now,
        double roundTripCost = SpotRoundTripCost)
    {
        ArgumentNullException.ThrowIfNull(trades);
        if (!double.IsFinite(roundTripCost) || roundTripCost < 0) roundTripCost = SpotRoundTripCost;
        var all = trades.OrderBy(trade => trade.ClosedAt).ToList();
        var buys = all.Where(trade => trade.Side == TradeSide.Long).ToList();
        var ignoredShorts = all.Count - buys.Count;
        var results = buys.Select(trade => (Trade: trade, Net: SpotNetFraction(trade, roundTripCost) * MirrorStake)).ToList();
        var wins = results.Where(item => item.Net > 0).ToList();
        var losses = results.Where(item => item.Net <= 0).ToList();
        var grossWin = wins.Sum(item => item.Net);
        var grossLoss = -losses.Sum(item => item.Net);
        var net = results.Sum(item => item.Net);

        double peak = MirrorCapital, running = MirrorCapital, drawdown = 0;
        foreach (var item in results)
        {
            running += item.Net;
            peak = Math.Max(peak, running);
            if (peak > 0) drawdown = Math.Max(drawdown, (peak - running) / peak);
        }

        var days = buys.Count == 0 ? 0 : Math.Max(0, (now - buys.Min(trade => trade.OpenedAt)).TotalDays);
        var profitFactor = grossLoss <= 0 ? (grossWin > 0 ? double.PositiveInfinity : 0) : grossWin / grossLoss;
        var liquidations = all.Count(trade => trade.Reason == LeveragedExitReason.Liquidation);
        var averageNet = results.Count == 0 ? 0 : results.Average(item => item.Net) / MirrorStake;

        var byProduct = results.GroupBy(item => item.Trade.Product, StringComparer.OrdinalIgnoreCase)
            .Select(group => (group.Key, group.Sum(item => item.Net), group.Count()))
            .OrderByDescending(item => item.Item2)
            .ToList();

        var criteria = new List<ScorecardCriterion>
        {
            new($"Au moins {MinimumTrades} achats terminés", buys.Count >= MinimumTrades,
                $"{buys.Count} achat(s)" + (ignoredShorts > 0 ? $", {ignoredShorts} vente(s) à découvert ignorée(s)" : "")),
            new($"Au moins {MinimumDays:0} jours d'essai", days >= MinimumDays, $"{days:0.#} jour(s)"),
            new($"Gagnant après frais du comptant ({roundTripCost:P1} l'aller-retour)", net > 0, $"{net:+0.00;-0.00;0.00} € pour {MirrorStake:0} € par achat"),
            new($"Gain moyen ≥ {MinimumAverageNet:+0.0%} par achat, frais déduits", averageNet >= MinimumAverageNet, $"{averageNet:+0.00%;-0.00%;0.00%}"),
            new($"Gains ≥ {MinimumProfitFactor:0.0} × pertes", profitFactor >= MinimumProfitFactor,
                double.IsPositiveInfinity(profitFactor) ? "aucune perte" : $"{profitFactor:0.00} ×"),
            new($"Pire baisse ≤ {MaximumDrawdownAllowed:P0} d'un compte de {MirrorCapital:0} €", drawdown <= MaximumDrawdownAllowed, $"{drawdown:P1}"),
            new("Aucune liquidation", liquidations == 0, $"{liquidations} liquidation(s)")
        };

        return new AgentScorecard(
            buys.Count, wins.Count, buys.Count == 0 ? 0 : (double)wins.Count / buys.Count,
            net, net / MirrorCapital,
            wins.Count == 0 ? 0 : grossWin / wins.Count,
            losses.Count == 0 ? 0 : -grossLoss / losses.Count,
            profitFactor, drawdown,
            results.Count == 0 ? 0 : results.Max(item => item.Net),
            results.Count == 0 ? 0 : results.Min(item => item.Net),
            liquidations, days, byProduct, criteria, ignoredShorts, averageNet, roundTripCost);
    }
}
