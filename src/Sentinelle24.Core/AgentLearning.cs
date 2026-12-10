namespace Sentinelle24.Core;

/// <summary>Bilan d'un agent : combien de ses avis d'achat / vente se sont vérifiés.</summary>
public sealed record AgentTrackRecord(string Agent, int Correct, int Wrong)
{
    public int Judged => Correct + Wrong;

    /// <summary>Taux de réussite lissé (5 justes + 5 faux fictifs au départ, pour ne pas s'emballer).</summary>
    public double SmoothedHitRate => (Correct + 5d) / (Judged + 10d);

    /// <summary>Poids dans le conseil : 1 = normal, jusqu'à 2 pour un agent fiable, 0,25 pour un agent souvent faux.</summary>
    public double Weight => Math.Clamp(1 + (SmoothedHitRate - 0.5) * 4, 0.25, 2);
}

public sealed record AgentLearningState(
    IReadOnlyList<AgentTrackRecord> Records,
    IReadOnlyList<AgentPendingCall> Pending);

public sealed record AgentPendingCall(
    string Product,
    DateTimeOffset At,
    double Price,
    IReadOnlyList<AgentOpinion> Opinions);

/// <summary>
/// Les agents s'améliorent : chaque avis d'achat ou de vente est noté au bout d'un horizon
/// (30 min par défaut). Un avis est juste si le prix a bougé dans son sens de plus que le seuil
/// (la moitié des frais aller-retour), faux s'il a bougé de plus que le seuil dans l'autre sens.
/// Les poids qui en sortent orientent le conseil d'agents.
/// </summary>
public sealed class AgentPerformanceTracker
{
    public const int MaximumPending = 400;
    private readonly object _sync = new();
    private readonly Dictionary<string, (int Correct, int Wrong)> _records = new(StringComparer.Ordinal);
    private readonly List<AgentPendingCall> _pending = new();

    public AgentPerformanceTracker(TimeSpan? horizon = null, double threshold = 0.0065, TimeSpan? spacing = null)
    {
        Horizon = horizon ?? TimeSpan.FromMinutes(30);
        Threshold = threshold;
        Spacing = spacing ?? TimeSpan.FromMinutes(5);
        if (Horizon <= TimeSpan.Zero || !double.IsFinite(threshold) || threshold < 0)
            throw new ArgumentOutOfRangeException(nameof(horizon));
    }

    public TimeSpan Horizon { get; }
    public double Threshold { get; }
    public TimeSpan Spacing { get; }

    public int PendingCount
    {
        get { lock (_sync) return _pending.Count; }
    }

    /// <summary>Enregistre les avis d'un conseil (au plus un par marché toutes les 5 minutes).</summary>
    public bool Record(string product, AgentVerdict verdict, double price, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(product) || verdict is null || !double.IsFinite(price) || price <= 0) return false;
        var calls = verdict.Opinions
            .Where(opinion => opinion.Stance is AgentStance.Buy or AgentStance.Sell)
            .ToList();
        if (calls.Count == 0) return false;
        lock (_sync)
        {
            if (_pending.Any(item => item.Product.Equals(product, StringComparison.OrdinalIgnoreCase) &&
                                     now - item.At < Spacing)) return false;
            _pending.Add(new AgentPendingCall(product, now, price, calls));
            if (_pending.Count > MaximumPending) _pending.RemoveRange(0, _pending.Count - MaximumPending);
            return true;
        }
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
                if (now - call.At < Horizon) continue;
                if (now - call.At > Horizon * 4)
                {
                    _pending.RemoveAt(index);
                    continue;
                }
                if (currentPrice(call.Product) is not { } price || !double.IsFinite(price) || price <= 0) continue;
                var move = price / call.Price - 1;
                _pending.RemoveAt(index);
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
            return AgentCouncil.AllAgents
                .Select(agent => _records.TryGetValue(agent, out var record)
                    ? new AgentTrackRecord(agent, record.Correct, record.Wrong)
                    : new AgentTrackRecord(agent, 0, 0))
                .Concat(_records.Keys.Where(agent => !AgentCouncil.AllAgents.Contains(agent))
                    .Select(agent => new AgentTrackRecord(agent, _records[agent].Correct, _records[agent].Wrong)))
                .ToList();
        }
    }

    public IReadOnlyDictionary<string, double> Weights() =>
        Records().ToDictionary(record => record.Agent, record => record.Weight, StringComparer.Ordinal);

    /// <summary>Conseil de l'agent coach : qui suivre, qui écouter moins.</summary>
    public string CoachSummary()
    {
        var judged = Records().Where(record => record.Judged >= 10).OrderByDescending(record => record.SmoothedHitRate).ToList();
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
                _records.Select(pair => new AgentTrackRecord(pair.Key, pair.Value.Correct, pair.Value.Wrong)).ToList(),
                _pending.ToList());
    }

    public bool TryRestore(AgentLearningState? state)
    {
        if (state?.Records is null || state.Pending is null) return false;
        lock (_sync)
        {
            _records.Clear();
            foreach (var record in state.Records.Where(record =>
                         !string.IsNullOrWhiteSpace(record.Agent) && record.Correct >= 0 && record.Wrong >= 0))
                _records[record.Agent] = (record.Correct, record.Wrong);
            _pending.Clear();
            _pending.AddRange(state.Pending.Where(call =>
                    !string.IsNullOrWhiteSpace(call.Product) && double.IsFinite(call.Price) && call.Price > 0 &&
                    call.Opinions is not null)
                .TakeLast(MaximumPending));
        }
        return true;
    }
}
