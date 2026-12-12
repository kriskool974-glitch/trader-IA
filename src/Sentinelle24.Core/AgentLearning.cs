namespace Sentinelle24.Core;

/// <summary>
/// Bilan d'un agent : combien de ses avis d'achat / vente se sont vérifiés, et ce qu'ils auraient
/// rapporté (<see cref="Recent"/> : variation de prix dans le sens de chacun des derniers avis, avant frais).
/// </summary>
public sealed record AgentTrackRecord(string Agent, int Correct, int Wrong, IReadOnlyList<double>? Recent = null)
{
    /// <summary>Nombre d'avis récents gardés pour le résultat net et la pause automatique.</summary>
    public const int RecentWindow = 60;

    /// <summary>Il faut au moins ce nombre d'avis récents pour juger un agent (pause / reprise).</summary>
    public const int MinimumForPause = 30;

    public int Judged => Correct + Wrong;

    /// <summary>Taux de réussite lissé (5 justes + 5 faux fictifs au départ, pour ne pas s'emballer).</summary>
    public double SmoothedHitRate => (Correct + 5d) / (Judged + 10d);

    public double HitRate => Judged == 0 ? 0 : Correct / (double)Judged;

    public int RecentCount => Recent?.Count ?? 0;

    /// <summary>Gain moyen d'un avis récent avant frais (0,01 = +1 %).</summary>
    public double RecentGrossAverage => RecentCount == 0 ? 0 : Recent!.Average();

    /// <summary>Ce qu'auraient rapporté les avis récents avec 100 € chacun, frais aller-retour déduits.</summary>
    public double RecentNetEuros(double roundTripCost) =>
        RecentCount == 0 ? 0 : Recent!.Sum(move => move - Math.Max(0, roundTripCost)) * 100;

    /// <summary>
    /// Pause automatique : sur au moins 30 avis récents, l'agent se trompe de sens en moyenne
    /// (il perd même avant frais). Il continue d'être noté pendant la pause et reprend dès que
    /// ses avis récents redeviennent gagnants.
    /// </summary>
    public bool Paused => RecentCount >= MinimumForPause && RecentGrossAverage < 0;

    /// <summary>Poids dans le conseil : 1 = normal, jusqu'à 2 pour un agent fiable, 0,25 pour un agent souvent faux, 0 en pause.</summary>
    public double Weight => Paused ? 0 : Math.Clamp(1 + (SmoothedHitRate - 0.5) * 4, 0.25, 2);
}

public sealed record AgentLearningState(
    IReadOnlyList<AgentTrackRecord> Records,
    IReadOnlyList<AgentPendingCall> Pending);

/// <param name="Horizon">Délai avant notation ; absent = horizon par défaut du suivi (30 min).</param>
public sealed record AgentPendingCall(
    string Product,
    DateTimeOffset At,
    double Price,
    IReadOnlyList<AgentOpinion> Opinions,
    TimeSpan? Horizon = null);

/// <summary>
/// Les agents s'améliorent : chaque avis d'achat ou de vente est noté au bout d'un horizon
/// (30 min par défaut). Un avis est juste si le prix a bougé dans son sens de plus que le seuil
/// (la moitié des frais aller-retour), faux s'il a bougé de plus que le seuil dans l'autre sens.
/// Les poids qui en sortent orientent le conseil d'agents.
/// Chaque agent est noté sur son propre horizon : l'agent tendance de fond (bougies journalières)
/// est vérifié 24 h après son avis, au plus une fois par jour et par marché (pas de notes qui se chevauchent).
/// </summary>
public sealed class AgentPerformanceTracker
{
    public const int MaximumPending = 800;
    private readonly object _sync = new();
    private readonly Dictionary<string, (int Correct, int Wrong)> _records = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<double>> _recent = new(StringComparer.Ordinal);
    private readonly List<AgentPendingCall> _pending = new();

    public AgentPerformanceTracker(TimeSpan? horizon = null, double threshold = 0.0065, TimeSpan? spacing = null, double? roundTripCost = null,
        bool perAgentHorizons = false)
    {
        PerAgentHorizons = perAgentHorizons;
        RoundTripCost = roundTripCost ?? threshold * 2;
        Horizon = horizon ?? TimeSpan.FromMinutes(30);
        Threshold = threshold;
        Spacing = spacing ?? TimeSpan.FromMinutes(5);
        if (Horizon <= TimeSpan.Zero || !double.IsFinite(threshold) || threshold < 0)
            throw new ArgumentOutOfRangeException(nameof(horizon));
    }

    public TimeSpan Horizon { get; }

    /// <summary>Horizon propre à certains agents (les autres sont notés à <see cref="Horizon"/>).</summary>
    public static IReadOnlyDictionary<string, TimeSpan> AgentHorizons { get; } =
        new Dictionary<string, TimeSpan>(StringComparer.Ordinal)
        {
            // Chaque agent est noté sur l'horizon qu'il prétend prévoir (2.9.11) :
            // carnet et mouvements rapides 1 h, élan et oscillateurs 4 h, humeur de la foule et tendance de fond 24 h.
            [AgentCouncil.BookAgent] = TimeSpan.FromHours(1),
            [AgentCouncil.MonitorAgent] = TimeSpan.FromHours(1),
            [AgentCouncil.TrendAgent] = TimeSpan.FromHours(4),
            [AgentCouncil.BreakoutAgent] = TimeSpan.FromHours(4),
            [AgentCouncil.OscillatorAgent] = TimeSpan.FromHours(4),
            [AgentCouncil.ConsensusAgent] = TimeSpan.FromHours(4),
            [AgentCouncil.MarketAgent] = TimeSpan.FromHours(4),
            [NewsAgent.Name] = TimeSpan.FromHours(4),
            [AgentCouncil.AnalystAgent] = TimeSpan.FromHours(4),
            [AgentCouncil.FearGreedAgent] = TimeSpan.FromHours(24),
            [AgentCouncil.FundingAgent] = TimeSpan.FromHours(24),
            [AgentCouncil.DeepTrendAgent] = TimeSpan.FromHours(24)
        };

    /// <summary>Horizon de notation d'un agent.</summary>
    public TimeSpan HorizonFor(string agent) =>
        (PerAgentHorizons || agent == AgentCouncil.DeepTrendAgent) && AgentHorizons.TryGetValue(agent, out var horizon) ? horizon : Horizon;

    /// <summary>Vrai : chaque agent est noté sur son propre horizon (appli). Faux : seule la tendance de fond (24 h).</summary>
    public bool PerAgentHorizons { get; }

    public double Threshold { get; }
    public TimeSpan Spacing { get; }

    /// <summary>Frais aller-retour déduits du résultat net de chaque avis.</summary>
    public double RoundTripCost { get; }

    public int PendingCount
    {
        get { lock (_sync) return _pending.Count; }
    }

    /// <summary>
    /// Enregistre les avis d'un conseil : au plus un par marché toutes les 5 minutes pour les agents
    /// rapides, et un par marché et par horizon pour les agents lents (tendance de fond : 1 par 24 h).
    /// </summary>
    public bool Record(string product, AgentVerdict verdict, double price, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(product) || verdict is null || !double.IsFinite(price) || price <= 0) return false;
        var groups = verdict.Opinions
            .Where(opinion => opinion.Stance is AgentStance.Buy or AgentStance.Sell)
            .GroupBy(opinion => HorizonFor(opinion.Agent))
            .ToList();
        if (groups.Count == 0) return false;
        var recorded = false;
        lock (_sync)
        {
            foreach (var group in groups)
            {
                var horizon = group.Key;
                var standard = horizon == Horizon;
                var spacing = standard ? Spacing : horizon;
                if (_pending.Any(item => item.Product.Equals(product, StringComparison.OrdinalIgnoreCase) &&
                                         (item.Horizon ?? Horizon) == horizon &&
                                         now - item.At < spacing)) continue;
                _pending.Add(new AgentPendingCall(product, now, price, group.ToList(), standard ? null : horizon));
                recorded = true;
            }
            // Trop d'avis en attente : on retire d'abord les plus anciens avis rapides, pour ne pas
            // perdre les avis lents (24 h) qui sont forcément les plus anciens.
            while (_pending.Count > MaximumPending)
            {
                var shortest = _pending.Min(item => item.Horizon ?? Horizon);
                var oldest = _pending.FindIndex(item => (item.Horizon ?? Horizon) == shortest);
                _pending.RemoveAt(oldest >= 0 ? oldest : 0);
            }
        }
        return recorded;
    }

    /// <summary>Note les avis arrivés à échéance. Retourne le nombre d'avis notés.</summary>
    public int Resolve(Func<string, double?> currentPrice, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(currentPrice);
        var judged = 0;
        lock (_sync)
        {
            for (var index = _pending.Count - 1; index >= 0; index--)
            {
                var call = _pending[index];
                var horizon = call.Horizon ?? Horizon;
                if (now - call.At < horizon) continue;
                if (now - call.At > horizon * 4)
                {
                    _pending.RemoveAt(index);
                    continue;
                }
                if (currentPrice(call.Product) is not { } price || !double.IsFinite(price) || price <= 0) continue;
                var move = price / call.Price - 1;
                _pending.RemoveAt(index);
                // Résultat « si on avait suivi l'avis » : compté pour tous les avis, même les petits mouvements.
                foreach (var opinion in call.Opinions)
                {
                    var gross = opinion.Stance == AgentStance.Buy ? move : -move;
                    if (!_recent.TryGetValue(opinion.Agent, out var list)) _recent[opinion.Agent] = list = new List<double>();
                    list.Add(gross);
                    if (list.Count > AgentTrackRecord.RecentWindow) list.RemoveRange(0, list.Count - AgentTrackRecord.RecentWindow);
                }
                if (Math.Abs(move) < Threshold) continue;
                foreach (var opinion in call.Opinions)
                {
                    var right = opinion.Stance == AgentStance.Buy ? move > 0 : move < 0;
                    _records.TryGetValue(opinion.Agent, out var record);
                    _records[opinion.Agent] = right ? (record.Correct + 1, record.Wrong) : (record.Correct, record.Wrong + 1);
                    judged++;
                }
            }
        }
        return judged;
    }

    public IReadOnlyList<AgentTrackRecord> Records()
    {
        lock (_sync)
        {
            IReadOnlyList<double>? Recent(string agent) => _recent.TryGetValue(agent, out var list) ? list.ToList() : null;
            return AgentCouncil.AllAgents
                .Select(agent => _records.TryGetValue(agent, out var record)
                    ? new AgentTrackRecord(agent, record.Correct, record.Wrong, Recent(agent))
                    : new AgentTrackRecord(agent, 0, 0, Recent(agent)))
                .Concat(_records.Keys.Concat(_recent.Keys).Distinct(StringComparer.Ordinal)
                    .Where(agent => !AgentCouncil.AllAgents.Contains(agent))
                    .Select(agent => _records.TryGetValue(agent, out var record)
                        ? new AgentTrackRecord(agent, record.Correct, record.Wrong, Recent(agent))
                        : new AgentTrackRecord(agent, 0, 0, Recent(agent))))
                .ToList();
        }
    }

    public IReadOnlyDictionary<string, double> Weights() =>
        Records().ToDictionary(record => record.Agent, record => record.Weight, StringComparer.Ordinal);

    /// <summary>Conseil de l'agent coach : qui suivre, qui écouter moins.</summary>
    public string CoachSummary()
    {
        var all = Records();
        var paused = all.Where(record => record.Paused).Select(record => record.Agent.Replace("Agent ", "")).ToList();
        var pauseText = paused.Count == 0 ? "" : $" En pause (se trompent de sens) : {string.Join(", ", paused)}.";
        return Coach(all) + pauseText;
    }

    private static string Coach(IReadOnlyList<AgentTrackRecord> records)
    {
        var judged = records.Where(record => record.Judged >= 10).OrderByDescending(record => record.SmoothedHitRate).ToList();
        if (judged.Count == 0)
            return "Agent coach : les agents se notent eux-mêmes ; il faut encore quelques heures d'avis pour juger qui est fiable.";
        var best = judged[0];
        var worst = judged[^1];
        return judged.Count == 1 || best.Agent == worst.Agent
            ? $"Agent coach : {best.Agent} a raison {best.Correct} fois sur {best.Judged}."
            : $"Agent coach : {best.Agent} est le plus fiable ({best.Correct}/{best.Judged}, poids ×{best.Weight:0.00}) ; " +
              $"{worst.Agent} est le moins fiable ({worst.Correct}/{worst.Judged}, poids ×{worst.Weight:0.00}).";
    }

    public AgentLearningState Export()
    {
        lock (_sync)
            return new AgentLearningState(
                _records.Keys.Concat(_recent.Keys).Distinct(StringComparer.Ordinal)
                    .Select(agent => new AgentTrackRecord(agent,
                        _records.TryGetValue(agent, out var record) ? record.Correct : 0,
                        _records.TryGetValue(agent, out var again) ? again.Wrong : 0,
                        _recent.TryGetValue(agent, out var list) ? list.ToList() : null)).ToList(),
                _pending.ToList());
    }

    public bool TryRestore(AgentLearningState? state)
    {
        if (state?.Records is null || state.Pending is null) return false;
        lock (_sync)
        {
            _records.Clear();
            _recent.Clear();
            foreach (var record in state.Records.Where(record =>
                         !string.IsNullOrWhiteSpace(record.Agent) && record.Correct >= 0 && record.Wrong >= 0))
            {
                _records[record.Agent] = (record.Correct, record.Wrong);
                if (record.Recent is { Count: > 0 } recent)
                    _recent[record.Agent] = recent.Where(double.IsFinite).TakeLast(AgentTrackRecord.RecentWindow).ToList();
            }
            _pending.Clear();
            _pending.AddRange(state.Pending.Where(call =>
                    !string.IsNullOrWhiteSpace(call.Product) && double.IsFinite(call.Price) && call.Price > 0 &&
                    call.Opinions is not null && (call.Horizon is null || call.Horizon > TimeSpan.Zero))
                .TakeLast(MaximumPending));
        }
        return true;
    }
}
