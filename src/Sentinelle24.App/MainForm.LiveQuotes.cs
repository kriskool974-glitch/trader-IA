using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

public sealed partial class MainForm
{
    private static readonly TimeSpan MaximumQuoteAge = TimeSpan.FromSeconds(20);

    private async Task RefreshLiveQuotesAsync(bool reportFailure)
    {
        try
        {
            await _quoteRefreshGate.WaitAsync(_lifetimeCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            var quotes = MergeAssetQuotes(await _marketDataHub.GetLiveQuotesAsync(LiveFocusProducts(), _lifetimeCts.Token));
            if (quotes.Count == 0)
                throw new InvalidDataException("Aucune cotation exploitable n'a été reçue.");

            _quotes = quotes;
            _lastQuoteRefresh = DateTimeOffset.UtcNow;
            _liveHourTracker.Observe(quotes.Values);
            foreach (var product in _quickDecisions.Select(result => result.Product)
                         .Concat(_portfolio.Positions.Select(position => position.Product))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
                if (quotes.TryGetValue(product, out var chartQuote))
                    _mirrorComparisonChart.Observe(product, chartQuote);
            _mirrorProtocol.Observe(quotes.Values, _lastQuoteRefresh);
            if (_lastQuoteRefresh - _lastMirrorProtocolSave >= TimeSpan.FromMinutes(5))
            {
                SaveMirrorProtocol();
                _lastMirrorProtocolSave = _lastQuoteRefresh;
            }
            if (_learning.Resolve(quotes, _lastQuoteRefresh, MaximumQuoteAge) > 0)
                SaveLearningState();
            var autonomousPaperActive = _currentMode == OperatingMode.AiPaperAutonomous &&
                                        _autoTrainingEnabled && !_paused && !_emergencyActive;
            var riskActions = _automation.Process(
                _latest,
                quotes,
                _lastQuoteRefresh,
                MaximumQuoteAge,
                autonomousPaperActive,
                autonomousPaperActive,
                _recentReturns);
            HandleAutomationActions(riskActions);
            OnLiveQuotesRefreshed(quotes);

            var revolutMirrors = quotes.Values.Count(quote => quote.MirrorSource is not null);
            var bitvavoMirrors = quotes.Values.Count(quote => quote.SecondaryMirrorSource is not null);
            _sourceStatus.Text =
                $"Cours : Coinbase OK • Revolut X {revolutMirrors} • Bitvavo {bitvavoMirrors} • " +
                $"consensus {_consensusSnapshot.AvailableSourceCount}/{MultiSourceMarketClient.ConfiguredSourceCount} • {_lastQuoteRefresh:HH:mm:ss}";
            _sourceStatus.ForeColor = Positive;
            RefreshPortfolio();
            UpdatePriorityCard();
            UpdateMajorReferences();
        }
        catch (OperationCanceledException)
        {
            // Fermeture normale de l'application.
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Actualisation des cours directs");
            _sourceStatus.Text = "Cours directs indisponibles — achats simulés bloqués";
            _sourceStatus.ForeColor = Negative;
            if (reportFailure)
                _status.Text =
                    "Analyse possible, mais les achats simulés restent bloqués tant que le cours direct est indisponible.";
        }
        finally
        {
            try
            {
                _quoteRefreshGate.Release();
            }
            catch (ObjectDisposedException)
            {
                // Fermeture de l'application pendant une actualisation.
            }
        }
    }

    private async Task RefreshConsensusAsync(bool force)
    {
        if (_technicalLatest.Count == 0 || _cts is not null) return;
        if (!force && DateTimeOffset.UtcNow - _lastConsensusRefresh < TimeSpan.FromSeconds(30))
            return;
        if (!await _consensusRefreshGate.WaitAsync(0)) return;
        try
        {
            var bases = _technicalLatest
                .Select(result => result.Product.Split('-')[0])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var snapshot = await _multiSourceClient.GetSnapshotAsync(bases, _lifetimeCts.Token);
            _consensusSnapshot = snapshot;
            _lastConsensusRefresh = snapshot.CheckedAtUtc;
            var engine = new PredictionEngine();
            _latest.Clear();
            _latest.AddRange(_technicalLatest.Select(result =>
                engine.ApplyConsensus(
                    result,
                    snapshot.Markets.GetValueOrDefault(result.Product) ??
                    snapshot.Markets.GetValueOrDefault(result.Product.Split('-')[0] + "-EUR"),
                    _learning.ActiveModel)));
            _learning.Capture(_latest, _quotes, DateTimeOffset.UtcNow, MaximumQuoteAge);
            SaveLearningState();
            DisplayResults();
            _sourceStatus.Text =
                $"Temps réel : {snapshot.AvailableSourceCount}/{MultiSourceMarketClient.ConfiguredSourceCount} sources actives • " +
                $"quorum A ≥10 • validation B ≥5 dont 3 directes • {DateTime.Now:HH:mm:ss}";
            _sourceStatus.ForeColor = snapshot.AvailableSourceCount >= MultiSourceMarketClient.MinimumSourcesForForecast
                ? Positive
                : Warning;
        }
        catch (OperationCanceledException)
        {
            // Fermeture normale.
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Actualisation du consensus multi-source");
            if (force) _status.Text = "Le consensus multi-source n’a pas pu être actualisé.";
        }
        finally
        {
            _consensusRefreshGate.Release();
        }
    }

    // Marchés qui reçoivent un vrai prix acheteur/vendeur Coinbase à chaque actualisation :
    // positions ouvertes d'abord (protection), puis la demande en cours et les priorités.
    private IReadOnlyList<string> LiveFocusProducts() =>
        _portfolio.Positions.Select(position => position.Product)
            .Concat(_pendingFocusProduct is null ? Array.Empty<string>() : new[] { _pendingFocusProduct })
            .Concat(TradingFocusProducts())
            .Concat(_quickDecisions.Select(result => result.Product))
            .Where(product => !IsTraditional(product))
            // Les marchés cotés en USDC servent à l'analyse seulement (cours non en euros).
            .Where(product => !product.EndsWith("-USDC", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private string? _pendingFocusProduct;

    private async Task<MarketQuote?> GetFreshQuoteAsync(string product)
    {
        var now = DateTimeOffset.UtcNow;
        if (_quotes.TryGetValue(product, out var cached) &&
            cached.IsFresh(now, MaximumQuoteAge)) return cached;
        _pendingFocusProduct = product;

        await RefreshLiveQuotesAsync(true);
        now = DateTimeOffset.UtcNow;
        return _quotes.TryGetValue(product, out var refreshed) &&
               refreshed.IsFresh(now, MaximumQuoteAge)
            ? refreshed
            : null;
    }

    private void UpdateMajorReferences()
    {
        var references = DecisionPolicy.MajorMarketReferences(_latest)
            .ToDictionary(result => result.Product, StringComparer.OrdinalIgnoreCase);
        _majorReferences.Text = "Repères majeurs — " + string.Join("  •  ",
            new[] { "BTC-EUR", "ETH-EUR", "SOL-EUR" }.Select(product =>
            {
                var shortName = product[..product.IndexOf('-')];
                if (!references.TryGetValue(product, out var result))
                    return $"{shortName} : non analysé";
                var price = _quotes.TryGetValue(product, out var quote)
                    ? quote.Mid
                    : result.LastPrice;
                return $"{shortName} {FormatPrice(price)} € — {result.Signal} ({result.ProbabilityUp:P1})";
            }));
    }

    private string QuoteState(PaperPosition position)
    {
        var age = DateTimeOffset.UtcNow - position.LastQuoteAt;
        if (age > MaximumQuoteAge) return $"PÉRIMÉ • {position.LastQuoteAt.ToLocalTime():HH:mm:ss}";
        return $"{position.QuoteSource} • {position.LastQuoteAt.ToLocalTime():HH:mm:ss}";
    }

    private static string FormatMoney(double value) =>
        value.ToString("N2", CultureInfo.CurrentCulture) + " €";

    private static string FormatProfitLoss(double value)
    {
        var decimals = value != 0 && Math.Abs(value) < 0.01 ? "N4" : "N2";
        var prefix = value > 0 ? "+" : "";
        return prefix + value.ToString(decimals, CultureInfo.CurrentCulture) + " €";
    }
}
