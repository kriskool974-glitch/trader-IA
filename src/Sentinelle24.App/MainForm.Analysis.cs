using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

public sealed partial class MainForm
{
    private async Task AnalyseAsync()
    {
        if (_cts is not null) return;
        _lastAnalysisStarted = DateTimeOffset.UtcNow;
        using var currentCts = new CancellationTokenSource();
        _cts = currentCts;
        _analysisRefreshInProgress = true;
        SetBusy(true);
        UpdateFeaturePanels();
        var technicalResults = new List<AnalysisResult>();
        var returnSeries = new Dictionary<string, IReadOnlyList<double>>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var client = new CoinbasePublicClient();
            _status.Text = _latest.Count == 0
                ? "Chargement et classement des marchés Coinbase en euros…"
                : "Nouvelle analyse en cours — le dernier classement reste visible jusqu’au remplacement complet.";
            // Coinbase n'a qu'une trentaine de paires en euros : au-delà, on complète avec les cryptos
            // cotées en USDC (prix convertis en euros, analyse seulement : aucun achat automatique).
            var limit = (int)_scanProducts.Value;
            var products = (await client.GetEurProductsAsync(currentCts.Token)).Take(limit).ToList();
            if (products.Count == 0)
                throw new InvalidOperationException("Aucun marché EUR disponible n'a été trouvé.");
            var usdcToEur = 0d;
            if (products.Count < limit)
            {
                try
                {
                    var rate = await client.GetCandlesAsync("USDC-EUR", 3600, 3, currentCts.Token);
                    usdcToEur = rate.Count > 0 ? rate[^1].Close : 0;
                    if (usdcToEur is > 0.5 and < 1.5)
                        products.AddRange((await client.GetUsdcOnlyProductsAsync(currentCts.Token))
                            .OrderByDescending(product => product.ReferenceVolume24h)
                            .Take(limit - products.Count));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception)
                {
                    AppLog.Write(exception, "Marchés USDC (élargissement de l'analyse)");
                }
            }
            _lastUsdcConverted = products.Count(product => product.QuoteCurrency == "USDC");
            _lastUniverseCount = products.Count;

            _progress.Minimum = 0;
            _progress.Maximum = products.Count;
            _progress.Value = 0;
            var timeframe = (Tf)_timeframe.SelectedItem!;
            var engine = new PredictionEngine();
            _status.Text =
                $"Contrôle de {MultiSourceMarketClient.ConfiguredSourceCount} sources en parallèle, puis analyse des historiques de prix…";
            var consensusTask = _multiSourceClient.GetSnapshotAsync(
                products.Select(product => product.BaseCurrency),
                currentCts.Token);

            const int analysisConcurrency = 4;
            for (var start = 0; start < products.Count; start += analysisConcurrency)
            {
                currentCts.Token.ThrowIfCancellationRequested();
                var batch = products.Skip(start).Take(analysisConcurrency).ToList();
                // Après un refus 429 de Coinbase, on attend la fin de la pause commune avant le lot suivant.
#if NEWUI
                if (CoinbaseHistoryPaused)
                    _status.Text = $"Analyse en pause : Coinbase demande d'attendre un peu (reprise vers {_coinbaseHistoryPauseUntil.ToLocalTime():HH:mm:ss}) — {start}/{products.Count} marchés faits";
#endif
                await WaitForCoinbaseHistoryAsync(currentCts.Token);
                _status.Text =
                    $"Analyse rapide par lots — {Math.Min(start + batch.Count, products.Count)}/{products.Count} marchés…";
                var batchResults = await Task.WhenAll(batch.Select(async product =>
                {
                    try
                    {
                        IReadOnlyList<Candle> candles;
                        try
                        {
                            candles = await client.GetCandlesAsync(product.Id, timeframe.Seconds, (int)_candleCount.Value, currentCts.Token);
                        }
                        catch (Exception exception) when (IsCoinbaseLimit(exception))
                        {
                            PauseCoinbaseHistory();
                            await WaitForCoinbaseHistoryAsync(currentCts.Token);
                            candles = await client.GetCandlesAsync(product.Id, timeframe.Seconds, (int)_candleCount.Value, currentCts.Token);
                        }
                        if (product.QuoteCurrency == "USDC") candles = UsdcCandlesInEuros(candles, usdcToEur);
                        return (
                            Result: engine.Analyse(product.Id, candles, timeframe.Seconds),
                            Returns: RecentReturns(candles));
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        // Encore refusé après la pause : marché repris à la prochaine analyse, sans alerte.
                        if (IsCoinbaseLimit(exception)) PauseCoinbaseHistory();
                        else AppLog.Write(exception, $"Analyse du marché {product.Id}");
                        return (
                            Result: AnalysisResult.FromError(product.Id, FriendlyError(exception)),
                            Returns: Array.Empty<double>());
                    }
                }));
                technicalResults.AddRange(batchResults.Select(item => item.Result));
                foreach (var item in batchResults.Where(item => item.Returns.Length > 0))
                    returnSeries[item.Result.Product] = item.Returns;
                _progress.Value = Math.Min(start + batch.Count, products.Count);
            }

            _status.Text = "Validation finale du consensus multi-source…";
            _consensusSnapshot = await consensusTask;
            _lastConsensusRefresh = _consensusSnapshot.CheckedAtUtc;
            var refreshedResults = technicalResults.Select(result =>
                engine.ApplyConsensus(
                    result,
                    ConsensusFor(result.Product),
                    _learning.ActiveModel)).ToList();

            _technicalLatest.Clear();
            _technicalLatest.AddRange(technicalResults);
            _recentReturns.Clear();
            foreach (var item in returnSeries) _recentReturns[item.Key] = item.Value;
            _latest.Clear();
            _latest.AddRange(refreshedResults);

            _learning.Capture(_latest, _quotes, DateTimeOffset.UtcNow, MaximumQuoteAge);
            SaveLearningState();

            DisplayResults();
            await RunAutoTrainingCycleAsync();
            var valid = _latest.Count(item => item.IsValid);
            var errors = _latest.Count - valid;
            var selected = DecisionPolicy.SelectTop(_latest, 5).Count;
            var validated = _latest.Count(DecisionPolicy.IsValidated);
            var prudent = _latest.Count(DecisionPolicy.IsPrudent);
            var forecastReady = _latest.Count(item => item.ForecastReady);
            _status.Text =
                $"Analyse terminée : {_latest.Count} marchés scannés, {valid} valides, " +
                $"{forecastReady} prévisions validées par quorum A ou B, {errors} indisponibles, " +
                $"{selected}/5 candidats sélectionnables ({validated} validés, {prudent} prudents).";
        }
        catch (OperationCanceledException)
        {
            _status.Text = _latest.Count > 0
                ? $"Analyse arrêtée : le dernier instantané complet reste affiché ({_latest.Count} marchés)."
                : "Analyse arrêtée.";
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Analyse générale");
            _status.Text = "Analyse impossible : " + FriendlyError(exception);
            if (!CaptureMode && !_quietAnalysis) MessageBox.Show(
                FriendlyError(exception) + "\n\nVérifiez la connexion Internet puis réessayez.",
                "Trader IA — analyse impossible",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            if (ReferenceEquals(_cts, currentCts)) _cts = null;
            _analysisRefreshInProgress = false;
            SetBusy(false);
            UpdatePriorityCard();
            if (_closeRequested) Close();
        }
    }

    private DateTimeOffset _lastAnalysisStarted;

    /// <summary>Consensus multi-source d'un marché ; les paires USDC utilisent celui de la même crypto en euros.</summary>
    private MarketConsensus? ConsensusFor(string product) =>
        _consensusSnapshot.Markets.GetValueOrDefault(product) ??
        _consensusSnapshot.Markets.GetValueOrDefault(product.Split('-')[0] + "-EUR");
    // Marchés USDC ajoutés au dernier scan (prix convertis en euros, jamais achetés automatiquement).
    private int _lastUsdcConverted;

    internal static IReadOnlyList<Candle> UsdcCandlesInEuros(IReadOnlyList<Candle> candles, double usdcToEur) =>
        candles.Select(candle => candle with
        {
            Low = candle.Low * usdcToEur,
            High = candle.High * usdcToEur,
            Open = candle.Open * usdcToEur,
            Close = candle.Close * usdcToEur
        }).ToList();
    // Nombre de marchés Coinbase en euros réellement disponibles au dernier scan (250 n'est qu'un plafond).
    private int _lastUniverseCount;
    private string AnalysedMetric => $"{_latest.Count} / {(_lastUniverseCount > 0 ? _lastUniverseCount : (int)_scanProducts.Value)}";
    // Positions du pilote (comptant) et des agents IA (compte à levier séparé), toutes fictives.
    private string PositionsMetric => $"{_portfolio.Positions.Count + _demoLeverage.Positions.Count} • {_agentBook.Positions.Count}";
    private bool _quietAnalysis;
    private static readonly TimeSpan BackgroundAnalysisInterval = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Le Top 15 se construit tout seul : une analyse au démarrage puis toutes les 15 minutes,
    /// sans fenêtre d'erreur (une analyse ne passe aucun ordre ; le pilote garde ses propres règles).
    /// </summary>
    private async Task RunBackgroundAnalysisIfStaleAsync()
    {
        if (CaptureMode || _cts is not null || _closeRequested) return;
        if (DateTimeOffset.UtcNow - _lastAnalysisStarted < BackgroundAnalysisInterval) return;
        _quietAnalysis = true;
        try
        {
            await AnalyseAsync();
        }
        finally
        {
            _quietAnalysis = false;
        }
    }

    private void DisplayResults()
    {
        var ordered = DecisionPolicy.Rank(_latest).ToList();
        // Top 15 : les marchés en euros d'abord ; les cryptos cotées en USDC complètent la liste.
        var quick = ordered.Where(result => result.IsValid)
            .OrderBy(result => DecisionPolicy.IsUsdcOnly(result.Product))
            .Take(15).ToList();
        var selected = DecisionPolicy.SelectForDisplay(ordered, 5);

        _quickDecisions.Clear();
        _quickDecisions.AddRange(quick);
        _priorityIndex = 0;
        FillGrid(_universeGrid, ordered);
        FillGrid(_topGrid, quick);
        FillGrid(_selectedGrid, selected);
        RefreshTop15Cards();

        RefreshPortfolio();
        UpdateMajorReferences();

        if (_topGrid.Rows.Count > 0)
        {
            _syncingPriority = true;
            _topGrid.CurrentCell = _topGrid.Rows[0].Cells["product"];
            _topGrid.Rows[0].Selected = true;
            _syncingPriority = false;
        }
        UpdatePriorityCard();
    }

    private void FillGrid(DataGridView grid, IReadOnlyList<AnalysisResult> values)
    {
        grid.Rows.Clear();
        for (var index = 0; index < values.Count; index++)
        {
            var result = values[index];
            var rowIndex = grid.Rows.Add(
                index + 1,
                result.Product,
                result.IsValid ? FormatPrice(CurrentDisplayPrice(result)) : "Erreur",
                result.Decision,
                DecisionPolicy.CandidateStatus(result),
                DecisionPolicy.EligibilityReason(result),
                result.Signal,
                result.IsValid ? result.ProbabilityUp.ToString("P1", CultureInfo.CurrentCulture) : "—",
                result.IsValid ? result.Confidence.ToString("P1", CultureInfo.CurrentCulture) : "—",
                result.IsValid ? result.Change24h.ToString("P1", CultureInfo.CurrentCulture) : "—",
                result.Regime,
                result.Risk,
                result.IsValid ? $"{result.QuoteVolume24h:N0} €" : "—",
                result.IsValid ? result.DataQuality.ToString("P0", CultureInfo.CurrentCulture) : "—",
                result.IsValid ? $"{result.SourceTier} • {result.SourceCount}/{MultiSourceMarketClient.ConfiguredSourceCount}" : "—");
            var row = grid.Rows[rowIndex];
            row.Tag = result;
            ApplyResultStyle(row, result);
            row.Cells["candidate"].ToolTipText = DecisionPolicy.EligibilityReason(result);
            row.Cells["reason"].ToolTipText = DecisionPolicy.EligibilityReason(result);
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                foreach (DataGridViewCell cell in row.Cells) cell.ToolTipText = result.ErrorMessage;
        }
    }

    private void MovePriority(int delta)
    {
        if (_quickDecisions.Count == 0) return;
        _priorityIndex = Math.Clamp(_priorityIndex + delta, 0, _quickDecisions.Count - 1);
        _syncingPriority = true;
        var target = _quickDecisions[_priorityIndex];
        var targetRow = _topGrid.Rows
            .Cast<DataGridViewRow>()
            .FirstOrDefault(row =>
                row.Tag is AnalysisResult result &&
                string.Equals(
                    result.Product,
                    target.Product,
                    StringComparison.OrdinalIgnoreCase));
        if (targetRow is not null)
        {
            _topGrid.ClearSelection();
            _topGrid.CurrentCell = targetRow.Cells["product"];
            targetRow.Selected = true;
        }
        _syncingPriority = false;
        UpdatePriorityCard();
    }

    private void SyncPriorityFromGrid()
    {
        if (_syncingPriority || _topGrid.CurrentRow?.Tag is not AnalysisResult selected) return;
        var index = _quickDecisions.FindIndex(result =>
            string.Equals(result.Product, selected.Product, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        _priorityIndex = index;
        UpdatePriorityCard();
    }

    private void UpdatePriorityCard()
    {
        if (_quickDecisions.Count == 0)
        {
            _mirrorComparisonChart.SetProduct(null);
            _priorityTitle.Text = "Priorité actuelle : en attente d'analyse";
            _priorityTitle.ForeColor = Foreground;
            _priorityDetails.Text = "Le bouton Suivante permettra de parcourir les 15 décisions rapides.";
            _previous.Enabled = false;
            _next.Enabled = false;
            UpdateDecisionExplanation();
            UpdateFeaturePanels();
            return;
        }

        _priorityIndex = Math.Clamp(_priorityIndex, 0, _quickDecisions.Count - 1);
        var result = _quickDecisions[_priorityIndex];
        _mirrorComparisonChart.SetProduct(result.Product);
        if (_quotes.TryGetValue(result.Product, out var mirrorQuote))
            _mirrorComparisonChart.Observe(result.Product, mirrorQuote);
        _priorityTitle.Text =
            $"Priorité {_priorityIndex + 1}/{_quickDecisions.Count} : {result.Product} — {result.Decision}" +
            (_analysisRefreshInProgress ? "  •  MISE À JOUR EN COURS" : string.Empty);
        _priorityTitle.ForeColor = result.Signal == "HAUSSE" ? Positive :
                                   result.Signal == "BAISSE" ? Negative : Warning;
        _priorityDetails.Text =
            $"Prix {FormatPrice(CurrentDisplayPrice(result))} €  •  confiance {result.Confidence:P1}  •  " +
            $"24 h {result.Change24h:P1}  •  risque {result.Risk}\n" +
            HourSummary(result.Product) + "\n" +
            $"Sources {result.SourceTier} {result.SourceCount}/{MultiSourceMarketClient.ConfiguredSourceCount} " +
            $"({result.VenueSourceCount} directes)  •  accord {result.SourceAgreement:P0}  •  {CurrentPriceSource(result)}";
        _previous.Enabled = _priorityIndex > 0;
        _next.Enabled = _priorityIndex < _quickDecisions.Count - 1;
        UpdateDecisionExplanation();
        UpdateFeaturePanels();
    }

    private static string FriendlyError(Exception exception) => exception switch
    {
        HttpRequestException => "Le service public Coinbase est temporairement inaccessible.",
        TimeoutException => "Le service public Coinbase n'a pas répondu à temps.",
        InvalidDataException => "Coinbase a renvoyé des données illisibles.",
        _ => string.IsNullOrWhiteSpace(exception.Message) ? "Erreur inattendue." : exception.Message
    };

    private static void ApplyResultStyle(DataGridViewRow row, AnalysisResult result)
    {
        if (!result.IsValid)
        {
            row.DefaultCellStyle.ForeColor = Negative;
            row.DefaultCellStyle.BackColor = Color.FromArgb(48, 25, 31);
            return;
        }

        row.DefaultCellStyle.ForeColor = Foreground;
        if (result.Signal == "HAUSSE") row.Cells["signal"].Style.ForeColor = Positive;
        else if (result.Signal == "BAISSE") row.Cells["signal"].Style.ForeColor = Negative;
        else row.Cells["signal"].Style.ForeColor = Warning;
        row.Cells["decision"].Style.ForeColor =
            result.Decision == "Candidat simulation" ? Positive : Muted;
        row.Cells["candidate"].Style.ForeColor = DecisionPolicy.IsValidated(result)
            ? Positive
            : DecisionPolicy.IsPrudent(result) ? Warning : Muted;
        row.Cells["change"].Style.ForeColor = result.Change24h >= 0 ? Positive : Negative;
        if (result.Risk == "Très élevé") row.Cells["risk"].Style.ForeColor = Negative;
    }

    private static string FormatPrice(double price) => price switch
    {
        >= 100 => price.ToString("N2", CultureInfo.CurrentCulture),
        >= 1 => price.ToString("N4", CultureInfo.CurrentCulture),
        >= 0.01 => price.ToString("N6", CultureInfo.CurrentCulture),
#if NEWUI
        _ => MarketListControl.FormatPrice(price)
#else
        _ => price.ToString("G8", CultureInfo.CurrentCulture)
#endif
    };

    private double CurrentDisplayPrice(AnalysisResult result) =>
        _quotes.TryGetValue(result.Product, out var quote) &&
        quote.IsFresh(DateTimeOffset.UtcNow, MaximumQuoteAge)
            ? quote.Mid
            : result.LastPrice;

    private string CurrentPriceSource(AnalysisResult result) =>
        _quotes.TryGetValue(result.Product, out var quote) &&
        quote.IsFresh(DateTimeOffset.UtcNow, MaximumQuoteAge)
            ? $"cours direct {quote.Source} {quote.TimestampUtc.ToLocalTime():HH:mm:ss}"
            : "dernier cours de bougie";

    private string HourSummary(string product)
    {
        var hour = _liveHourTracker.Snapshot(product, DateTimeOffset.UtcNow);
        if (hour.Samples == 0) return "Heure en cours : collecte des premières cotations…";
        return
            $"Heure en cours {hour.CurrentHourChange:+0.00%;-0.00%;0.00%}  •  " +
            $"haut {FormatPrice(hour.High)} €  •  bas {FormatPrice(hour.Low)} €  •  " +
            $"60 min {hour.RollingHourChange:+0.00%;-0.00%;0.00%}  •  {hour.Samples} points directs";
    }

    private static double[] RecentReturns(IReadOnlyList<Candle> candles) => candles
        .OrderBy(candle => candle.UnixTime)
        .TakeLast(61)
        .Select(candle => candle.Close)
        .Zip(candles.OrderBy(candle => candle.UnixTime).TakeLast(61).Select(candle => candle.Close).Skip(1),
            (previous, current) => previous > 0 ? current / previous - 1 : double.NaN)
        .Where(double.IsFinite)
        .ToArray();
}
