using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

public sealed partial class MainForm
{
    private async Task BuyCurrentPriorityAsync()
    {
        if (_paused || _emergencyActive)
        {
            MessageBox.Show(
                "Les nouvelles positions sont bloquées pendant la pause sûre ou l'arrêt d'urgence.",
                "Trader IA",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }
        if (_quickDecisions.Count == 0)
        {
            MessageBox.Show(
                "Lancez d'abord une analyse.",
                "Trader IA",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var result = _quickDecisions[_priorityIndex];
        if (_currentMode != OperatingMode.AssistedPaper)
        {
            MessageBox.Show(
                "Les décisions manuelles sont disponibles dans le mode « IA + humain — argent fictif ». " +
                "Le mode autonome n’accepte que l’arrêt d’urgence et les limites humaines.",
                "Trader IA — mode actuel",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }
        if (!DecisionPolicy.IsEligible(result))
        {
            var answer = MessageBox.Show(
                $"L’IA déconseille actuellement {result.Product}.\n\n" +
                $"Motif : {result.Decision}. Sources : {result.SourceCount}/{MultiSourceMarketClient.ConfiguredSourceCount}, " +
                $"accord {result.SourceAgreement:P0}, risque {result.Risk}.\n\n" +
                "Voulez-vous quand même tester ce choix avec l’argent fictif ?",
                "Avis de l’IA — choix humain",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            AppendJournal($"Choix humain simulé malgré l’avis IA : {result.Product} — {result.Decision}.");
        }
        var quote = await GetFreshQuoteAsync(result.Product);
        if (quote is null)
        {
            MessageBox.Show(
                "Achat simulé bloqué : aucun cours acheteur/vendeur frais n'est disponible.",
                "Trader IA — sécurité des données",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }
        if (quote.MirrorDeviationPercent > 0.02)
        {
            MessageBox.Show(
                $"Achat simulé bloqué : écart croisé de {quote.MirrorDeviationPercent:P2} entre Coinbase, Revolut X et/ou Bitvavo.",
                "Trader IA — sources incohérentes",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }
        if (quote.SpreadPercent > 0.015)
        {
            MessageBox.Show(
                $"Achat simulé bloqué : spread acheteur/vendeur excessif ({quote.SpreadPercent:P2}).",
                "Trader IA — liquidité insuffisante",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        var correlated = PositionCorrelation.FindStrongest(
            result.Product,
            _portfolio.Positions.Select(position => position.Product),
            _recentReturns,
            _riskSettings.MaximumPositionCorrelation);
        if (correlated is not null)
        {
            MessageBox.Show(
                $"Position simulée bloquée : {result.Product} est corrélé à {correlated.Correlation:P0} avec {correlated.ExistingProduct}. " +
                "Cette limite évite de concentrer le portefeuille sur le même mouvement de marché.",
                "Trader IA — diversification",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        var advisedAmount = (double)_recommendedOrderAmount.Value;
        var origin = DecisionPolicy.IsEligible(result)
            ? DecisionOrigin.Hybrid
            : DecisionOrigin.Human;
        if (!_portfolio.Buy(
                result.Product,
                advisedAmount,
                quote.Ask,
                quote.TimestampUtc,
                quote.Source,
                _riskSettings.StopLossFraction,
                _riskSettings.TakeProfitFraction,
                _riskSettings.TrailingStopFraction,
                origin))
        {
            MessageBox.Show(
                "Achat simulé impossible. Vérifiez le capital fictif disponible.",
                "Trader IA",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        // Une liquidation immédiate se ferait au meilleur prix acheteur : le spread
        // apparaît donc tout de suite au lieu d'un résultat artificiellement nul.
        _portfolio.UpdatePrice(
            result.Product,
            quote.Bid,
            quote.TimestampUtc,
            string.Join(" + contrôle ", new[] { quote.Source, quote.MirrorSource, quote.SecondaryMirrorSource }
                .Where(source => !string.IsNullOrWhiteSpace(source))),
            _riskSettings.TrailingStopFraction);
        RefreshPortfolio();
        SaveAppState();
        _status.Text =
            $"Achat simulé de {advisedAmount:N0} € sur {result.Product}; frais et slippage inclus, stop {_riskSettings.StopLossFraction:P1}, " +
            $"objectif {_riskSettings.TakeProfitFraction:P1}. Aucun ordre réel envoyé.";
    }

    private async Task SellSelectedPositionAsync()
    {
        if (_portfolioGrid.CurrentRow?.Tag is not PaperPosition selected)
        {
            MessageBox.Show(
                "Sélectionnez d'abord une position dans le tableau.",
                "Trader IA",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var quote = await GetFreshQuoteAsync(selected.Product);
        if (quote is null)
        {
            MessageBox.Show(
                "Vente simulée bloquée : le meilleur prix acheteur n'est pas assez récent.",
                "Trader IA — sécurité des données",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (!_portfolio.SellAll(
                selected.Product,
                quote.Bid,
                out var proceeds,
                out var profitLoss)) return;

        _positionAlerts.RemoveAll(alert =>
            alert.Product.Equals(selected.Product, StringComparison.OrdinalIgnoreCase));
        RefreshPortfolio();
        SaveAppState();
        _status.Text =
            $"Vente simulée de {selected.Product} au meilleur prix acheteur : {FormatMoney(proceeds)}, résultat {FormatProfitLoss(profitLoss)}.";
    }

    private void OpenSelectedPositionDetails()
    {
        if (_portfolioGrid.CurrentRow?.Tag is not PaperPosition selected)
        {
            MessageBox.Show(
                "Sélectionnez une position puis double-cliquez dessus pour ouvrir sa fiche.",
                "Trader IA",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        OpenPositionDetails(selected);
    }

    private void OpenPositionDetails(PaperPosition selected)
    {
        OpenCryptoDetails(selected.Product);
    }

    private void OpenAnalysisDetailsFromGrid(DataGridView grid, int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= grid.Rows.Count ||
            grid.Rows[rowIndex].Tag is not AnalysisResult selected) return;
        OpenCryptoDetails(selected.Product, selected);
    }

    private void OpenAlertProductDetails(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _alertsGrid.Rows.Count) return;
        var product = _alertsGrid.Rows[rowIndex].Tag switch
        {
            PriceAlert priceAlert => priceAlert.Product,
            PositionAlert positionAlert => positionAlert.Product,
            _ => null
        };
        if (!string.IsNullOrWhiteSpace(product)) OpenCryptoDetails(product);
    }

    private void OpenCryptoDetails(string product, AnalysisResult? snapshot = null) => OpenDetails(product, snapshot, null);

    /// <summary>Fiche d'une position d'un compte à levier (agents IA ou démo), au lieu d'ouvrir la page des comptes.</summary>
    private void OpenLeveragedDetails(LeveragedPosition selected) => OpenDetails(selected.Product, null, selected.Id);

    private void OpenDetails(string product, AnalysisResult? snapshot, Guid? leveragedId)
    {
        var form = new PositionDetailsForm(
            product,
            () => leveragedId is null
                ? _portfolio.Positions.FirstOrDefault(position => position.Product.Equals(product, StringComparison.OrdinalIgnoreCase))
                : null,
            () => _latest.FirstOrDefault(result =>
                      result.Product.Equals(product, StringComparison.OrdinalIgnoreCase)) ?? snapshot,
            quoteProvider: () => _quotes.TryGetValue(product, out var quote) ? quote : null,
            leveragedProvider: leveragedId is { } id
                ? () => _agentBook.Positions.Concat(_demoLeverage.Positions).FirstOrDefault(position => position.Id == id)
                : null,
            agentNote: () => _agentStatuses.TryGetValue(product, out var status)
                ? $"Agent trader : {status.Headline}\n{status.Detail}\nProchaine étape : {status.NextTrigger}"
                : null,
            candleLoader: TraditionalMarkets.TryGet(product, out var asset)
                ? (granularity, count, token) => LoadAssetCandlesInEurosAsync(asset, granularity, token)
                : null);
        form.Show(this);
    }

    /// <summary>Historique Yahoo d'une action / ETF / indice pour la fiche, converti en euros comme les cours affichés.</summary>
    private async Task<(IReadOnlyList<Candle> Candles, string Source)> LoadAssetCandlesInEurosAsync(
        TraditionalAsset asset, int granularity, CancellationToken token)
    {
        var (interval, range) = granularity switch
        {
            <= 60 => ("1m", "1d"),
            <= 300 => ("5m", "5d"),
            <= 3600 => ("60m", "1mo"),
            <= 21600 => ("1d", "6mo"),
            _ => ("1d", "2y")
        };
        var (currency, candles) = await _assetClient.GetCandlesAsync(asset.Symbol, interval, range, token);
        double Euros(double value) => TraditionalMarkets.ToEuros(value, currency, _eurUsd);
        var converted = candles
            .Where(candle => candle.Close > 0)
            .Select(candle => new Candle(candle.UnixTime, Euros(candle.Low), Euros(candle.High), Euros(candle.Open), Euros(candle.Close), candle.Volume))
            .ToList();
        return (converted, "Yahoo Finance (converti en €)");
    }

    private void ResetPortfolioWithConfirmation()
    {
        var first = MessageBox.Show(
            "Cette option efface toutes les positions et tous les résultats de la simulation. Continuer ?",
            "Réinitialisation protégée — étape 1/2",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (first != DialogResult.Yes) return;

        var second = MessageBox.Show(
            "Confirmez une seconde fois la remise à zéro du capital fictif à 10 000 €.",
            "Réinitialisation protégée — étape 2/2",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (second != DialogResult.Yes) return;

        _portfolio.Reset();
        _positionAlerts.Clear();
        RefreshPortfolio();
        SaveAppState();
        _status.Text = "Simulation réinitialisée après double confirmation.";
    }

    private void RefreshPortfolio()
    {
        RefreshPositionCards();
        _portfolioGrid.Rows.Clear();
        foreach (var position in _portfolio.Positions)
        {
            var analysis = _latest.FirstOrDefault(result =>
                result.Product.Equals(position.Product, StringComparison.OrdinalIgnoreCase));
            var replacement = DecisionPolicy.Rank(_latest)
                .Where(DecisionPolicy.IsEligible)
                .FirstOrDefault(result =>
                    !result.Product.Equals(position.Product, StringComparison.OrdinalIgnoreCase) &&
                    !_portfolio.Positions.Any(open =>
                        open.Product.Equals(result.Product, StringComparison.OrdinalIgnoreCase)));
            var health = PositionMonitoringPolicy.Assess(position, analysis, replacement);
            var holding = DateTimeOffset.UtcNow - position.OpenedAt;
            var rowIndex = _portfolioGrid.Rows.Add(
                position.Product,
                health.Health,
                health.Recommendation,
                analysis?.Signal ?? "EN ATTENTE",
                analysis is null ? "—" : $"{analysis.SourceTier} • {analysis.SourceCount}/12",
                position.Quantity.ToString("N8", CultureInfo.CurrentCulture),
                FormatPrice(position.EntryPrice) + " €",
                FormatPrice(position.CurrentPrice) + " €",
                FormatMoney(position.CurrentValue),
                FormatProfitLoss(position.ProfitLoss),
                position.ProfitLossPercent.ToString("P2", CultureInfo.CurrentCulture),
                FormatPrice(position.StopPrice) + " €",
                FormatPrice(position.TrailingStopPrice) + " €",
                FormatPrice(position.TargetPrice) + " €",
                FormatHoldingTime(holding),
                QuoteState(position),
                position.OpenedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"));
            var row = _portfolioGrid.Rows[rowIndex];
            row.Tag = position;
            row.DefaultCellStyle.ForeColor = position.ProfitLoss >= 0 ? Positive : Negative;
            row.Cells["health"].Style.ForeColor = health.Severity switch
            {
                AutomationSeverity.Critical => Negative,
                AutomationSeverity.Warning => Warning,
                _ => Positive
            };
            foreach (DataGridViewCell cell in row.Cells)
                cell.ToolTipText = health.Recommendation + " Double-cliquez pour le graphique et l’analyse complète.";
            if (DateTimeOffset.UtcNow - position.LastQuoteAt > MaximumQuoteAge)
                row.Cells["quote"].Style.ForeColor = Negative;
        }

        var freshness = _lastQuoteRefresh == default
            ? "cours directs en attente"
            : $"cours actualisés à {_lastQuoteRefresh.ToLocalTime():HH:mm:ss}";
        _portfolioSummary.Text =
            $"Capital fictif : {FormatMoney(_portfolio.Cash)}   •   Valeur totale : {FormatMoney(_portfolio.TotalValue)}   •   " +
            $"Résultat total : {FormatProfitLoss(_portfolio.TotalProfitLoss)}   •   " +
            $"Résultat réalisé : {FormatProfitLoss(_portfolio.RealizedProfitLoss)}   •   " +
            $"Frais : {FormatMoney(_portfolio.TotalFees)}   •   Drawdown : {_portfolio.CurrentDrawdown:P2}   •   {freshness}";
        _portfolioSummary.ForeColor = _portfolio.TotalProfitLoss >= 0 ? Positive : Negative;
        UpdateFeaturePanels();
    }

    private static string FormatHoldingTime(TimeSpan duration) => duration.TotalDays >= 1
        ? $"{(int)duration.TotalDays} j {duration.Hours} h"
        : duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours} h {duration.Minutes} min"
            : $"{Math.Max(0, (int)duration.TotalMinutes)} min";
}
