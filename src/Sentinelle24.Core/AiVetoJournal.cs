using System.Globalization;

namespace Sentinelle24.Core;

/// <summary>Ce que le conseil des IA a dit au moment d'un achat de l'agent trader.</summary>
public enum ShadowVetoAdvice
{
    /// <summary>On attend encore l'avis des IA (demandé au moment de l'achat).</summary>
    Pending,
    /// <summary>Pas d'avis exploitable dans les 30 minutes (IA éteintes, quota, pas de quorum).</summary>
    NoAdvice,
    /// <summary>Les IA n'auraient pas bloqué l'achat.</summary>
    NoVeto,
    /// <summary>La majorité des IA disait « vendre » : elles auraient bloqué l'achat.</summary>
    Veto
}

/// <summary>Un achat de l'agent trader, l'avis des IA à ce moment et, une fois revendu, le résultat réel.</summary>
public sealed record ShadowVetoEntry(
    string Product,
    DateTimeOffset OpenedAt,
    double EntryPrice,
    ShadowVetoAdvice Advice,
    string AiSummary,
    double? NetProfitLoss = null,
    DateTimeOffset? ClosedAt = null);

/// <summary>Bilan du veto en observation : ce qu'il aurait évité et ce qu'il aurait fait rater.</summary>
public sealed record ShadowVetoSummary(
    int Entries,
    int Vetoes,
    int ClosedVetoes,
    int VetoesThatAvoidedLoss,
    double LossAvoided,
    double GainMissed)
{
    /// <summary>Effet net du veto s'il avait été actif (positif = il aurait aidé), sur les achats déjà revendus.</summary>
    public double NetEffect => LossAvoided - GainMissed;
}

/// <summary>
/// Trader AI V2 : droit de veto des IA en MODE OBSERVATION. L'agent trader achète normalement (règle 6 h) ;
/// on note seulement si la majorité des IA aurait bloqué l'achat, puis le résultat réel quand la position est revendue.
/// Un achat bloqué qui finit en perte = veto utile ; en gain = veto nuisible. Rien ici ne change les ordres.
/// </summary>
public sealed class AiVetoJournal
{
    /// <summary>Délai laissé aux IA pour répondre après un achat.</summary>
    public static readonly TimeSpan AdviceWindow = TimeSpan.FromMinutes(30);

    private readonly List<ShadowVetoEntry> _entries = new();

    public IReadOnlyList<ShadowVetoEntry> Entries => _entries;

    /// <summary>Le veto : quorum atteint et majorité claire pour « vendre » (un désaccord ne bloque rien).</summary>
    public static bool WouldVeto(LlmCouncilVerdict verdict) =>
        verdict.Quorum && !verdict.Disagreement && verdict.Stance == AgentStance.Sell;

    private static ShadowVetoAdvice Classify(LlmCouncilVerdict? verdict) =>
        verdict is null || !verdict.Quorum ? ShadowVetoAdvice.Pending
        : WouldVeto(verdict) ? ShadowVetoAdvice.Veto : ShadowVetoAdvice.NoVeto;

    /// <summary>Note un achat. Sans avis récent des IA, l'entrée reste « en attente » (l'appli demande alors un avis).</summary>
    public ShadowVetoEntry RecordEntry(string product, DateTimeOffset openedAt, double entryPrice, LlmCouncilVerdict? verdict)
    {
        var entry = new ShadowVetoEntry(product.ToUpperInvariant(), openedAt, entryPrice, Classify(verdict), verdict?.Summary ?? "");
        _entries.Add(entry);
        if (_entries.Count > 500) _entries.RemoveRange(0, _entries.Count - 500);
        return entry;
    }

    /// <summary>Complète les entrées en attente de ce marché avec l'avis arrivé depuis. Renvoie celles qui viennent d'être tranchées.</summary>
    public IReadOnlyList<ShadowVetoEntry> ResolveAdvice(string product, LlmCouncilVerdict? verdict, DateTimeOffset now)
    {
        var resolved = new List<ShadowVetoEntry>();
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (entry.Advice != ShadowVetoAdvice.Pending || !entry.Product.Equals(product, StringComparison.OrdinalIgnoreCase)) continue;
            var advice = Classify(verdict);
            if (advice == ShadowVetoAdvice.Pending && now - entry.OpenedAt < AdviceWindow) continue;
            if (advice == ShadowVetoAdvice.Pending) advice = ShadowVetoAdvice.NoAdvice;
            _entries[i] = entry with { Advice = advice, AiSummary = verdict?.Summary ?? entry.AiSummary };
            resolved.Add(_entries[i]);
        }
        return resolved;
    }

    /// <summary>Marchés qui attendent encore un avis des IA.</summary>
    public IEnumerable<string> PendingProducts =>
        _entries.Where(entry => entry.Advice == ShadowVetoAdvice.Pending).Select(entry => entry.Product).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Rattache les ventes de l'agent trader aux achats notés. Renvoie les entrées qui viennent d'être complétées.</summary>
    public IReadOnlyList<ShadowVetoEntry> Reconcile(IEnumerable<LeveragedTrade> trades)
    {
        var completed = new List<ShadowVetoEntry>();
        var list = trades.ToList();
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (entry.NetProfitLoss is not null) continue;
            var trade = list.FirstOrDefault(t => t.Product.Equals(entry.Product, StringComparison.OrdinalIgnoreCase) &&
                                                 Math.Abs((t.OpenedAt - entry.OpenedAt).TotalSeconds) < 1);
            if (trade is null) continue;
            _entries[i] = entry with { NetProfitLoss = trade.NetProfitLoss, ClosedAt = trade.ClosedAt };
            completed.Add(_entries[i]);
        }
        return completed;
    }

    public ShadowVetoSummary Summary()
    {
        var vetoes = _entries.Where(entry => entry.Advice == ShadowVetoAdvice.Veto).ToList();
        var closed = vetoes.Where(entry => entry.NetProfitLoss is not null).ToList();
        return new ShadowVetoSummary(
            _entries.Count,
            vetoes.Count,
            closed.Count,
            closed.Count(entry => entry.NetProfitLoss < 0),
            closed.Where(entry => entry.NetProfitLoss < 0).Sum(entry => -entry.NetProfitLoss!.Value),
            closed.Where(entry => entry.NetProfitLoss > 0).Sum(entry => entry.NetProfitLoss!.Value));
    }

    /// <summary>Phrase de bilan pour le journal.</summary>
    public string Describe()
    {
        var s = Summary();
        var culture = CultureInfo.GetCultureInfo("fr-FR");
        if (s.Vetoes == 0)
            return $"Veto des IA (observation) : {s.Entries} achat(s) suivi(s), aucun que les IA auraient bloqué.";
        var effect = s.ClosedVetoes == 0
            ? "aucun encore revendu"
            : $"{s.VetoesThatAvoidedLoss} sur {s.ClosedVetoes} revendu(s) ont fini en perte ; perte évitée {s.LossAvoided.ToString("N2", culture)} €, " +
              $"gain raté {s.GainMissed.ToString("N2", culture)} €, effet net {s.NetEffect.ToString("+0.00;-0.00", culture)} €";
        return $"Veto des IA (observation) : {s.Vetoes} achat(s) sur {s.Entries} auraient été bloqués ; {effect}. Argent fictif.";
    }

    public IReadOnlyList<ShadowVetoEntry> Export() => _entries.ToList();

    public void Import(IEnumerable<ShadowVetoEntry>? entries)
    {
        _entries.Clear();
        if (entries is null) return;
        _entries.AddRange(entries.Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Product)).TakeLast(500));
    }
}
