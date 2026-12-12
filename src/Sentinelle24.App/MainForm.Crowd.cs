using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Humeur de la foule pour la crypto : indice peur/avidité (1 fois par heure) et taux de financement
/// des contrats perpétuels (toutes les 30 min). Données publiques, sans clé ni compte.
/// </summary>
public sealed partial class MainForm
{
    private readonly CrowdSources _crowd = new();
    private double? _fearGreed;
    private IReadOnlyDictionary<string, double> _funding = new Dictionary<string, double>();
    private DateTimeOffset _fearGreedAt = DateTimeOffset.MinValue;
    private DateTimeOffset _fundingAt = DateTimeOffset.MinValue;
    private bool _crowdLoading;

    /// <summary>Indice peur/avidité et taux de financement d'un marché (null hors crypto ou si inconnu).</summary>
    private (double? FearGreed, double? Funding) CrowdData(string product)
    {
        var now = DateTimeOffset.UtcNow;
        if (!_crowdLoading && (now - _fearGreedAt > TimeSpan.FromHours(1) || now - _fundingAt > TimeSpan.FromMinutes(30)))
        {
            _crowdLoading = true;
            _ = LoadCrowdAsync();
        }
        if (TraditionalMarkets.TryGet(product, out _)) return (null, null);
        var fearGreed = now - _fearGreedAt < TimeSpan.FromHours(30) ? _fearGreed : null;
        double? funding = now - _fundingAt < TimeSpan.FromHours(2) && _funding.TryGetValue(product, out var rate) ? rate : null;
        return (fearGreed, funding);
    }

    private async Task LoadCrowdAsync()
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _fearGreedAt > TimeSpan.FromHours(1))
            {
                try
                {
                    var values = await _crowd.GetFearGreedAsync(1, _lifetimeCts.Token);
                    if (values.Count > 0) { _fearGreed = values[^1].Value; _fearGreedAt = now; }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    AppLog.Write(exception, "Indice peur/avidité");
                    _fearGreedAt = now - TimeSpan.FromMinutes(45); // nouvel essai dans 15 min
                }
            }
            if (now - _fundingAt > TimeSpan.FromMinutes(30))
            {
                try
                {
                    var rates = await _crowd.GetFundingNowAsync(_lifetimeCts.Token);
                    if (rates.Count > 0) { _funding = rates; _fundingAt = now; }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    AppLog.Write(exception, "Taux de financement");
                    _fundingAt = now - TimeSpan.FromMinutes(15);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _crowdLoading = false;
        }
    }
}
