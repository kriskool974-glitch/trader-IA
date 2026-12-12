using System.Globalization;
using System.Text.Json;
using Sentinelle24.Core;

namespace Sentinelle24.App;

public sealed partial class MainForm
{
    private Control BuildTopAndWhyPanel()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 2,
            ColumnCount = 1,
            BackColor = Background
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 76));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 24));
        layout.Controls.Add(_topGrid, 0, 0);
        layout.Controls.Add(_whyDecision, 0, 1);
        return layout;
    }

    private Control BuildSelectedPanel()
    {
        _selectionCards.Clear();
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 2,
            ColumnCount = 1,
            BackColor = Background,
            Padding = new Padding(6)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 132));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var cards = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = false,
            WrapContents = false,
            BackColor = Background
        };
        for (var index = 0; index < 5; index++)
        {
            var card = new Label
            {
                Width = 245,
                Height = 112,
                Margin = new Padding(7),
                Padding = new Padding(12),
                BackColor = PanelColor,
                ForeColor = Muted,
                Font = new Font("Segoe UI Semibold", 10),
                Text = $"EMPLACEMENT {index + 1}\nEn attente d'analyse",
                TextAlign = ContentAlignment.MiddleLeft
            };
            _selectionCards.Add(card);
            cards.Controls.Add(card);
        }
        layout.Controls.Add(cards, 0, 0);
        layout.Controls.Add(_selectedGrid, 0, 1);
        return layout;
    }

    private Control BuildSourcesPanel()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Background };
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 54,
            Padding = new Padding(8),
            BackColor = PanelColor
        };
        var refresh = CreateButton("Tester et actualiser les sources", true);
        refresh.Click += async (_, _) =>
        {
            await RefreshLiveQuotesAsync(true);
            await RefreshConsensusAsync(true);
        };
        toolbar.Controls.Add(refresh);
        panel.Controls.Add(_sourceDetails);
        panel.Controls.Add(toolbar);
        return panel;
    }

    private Control BuildTrainingPanel()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Background };
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 56,
            Padding = new Padding(8),
            BackColor = PanelColor
        };
        var analyseNow = CreateButton("Analyser maintenant");
        var pauseTraining = CreateButton("Mettre en pause / reprendre");
        analyseNow.Click += async (_, _) => await AnalyseAsync();
        pauseTraining.Click += (_, _) => TogglePause();
        toolbar.Controls.AddRange(new Control[]
        {
            ToolbarLabel("Mode :"), _operatingMode,
            _autoTraining, pauseTraining, analyseNow
        });
        panel.Controls.Add(_trainingLog);
        panel.Controls.Add(toolbar);
        return panel;
    }

    private Control BuildAlertsPanel()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Background };
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 58,
            Padding = new Padding(8),
            WrapContents = false,
            AutoScroll = true,
            BackColor = PanelColor
        };
        var upper = CreateButton("Créer alerte hausse", true);
        var lower = CreateButton("Créer alerte baisse");
        var remove = CreateButton("Supprimer l'alerte sélectionnée");
        var suggest = CreateButton("Proposer les alertes IA", true);
        upper.Click += (_, _) => AddPriceAlert(true);
        lower.Click += (_, _) => AddPriceAlert(false);
        remove.Click += (_, _) => RemoveSelectedAlert();
        suggest.Click += (_, _) => SuggestPriorityAlerts();
        toolbar.Controls.AddRange(new Control[]
        {
            ToolbarLabel("Crypto :"), _alertProduct,
            ToolbarLabel("Seuil € :"), _alertPrice,
            suggest, upper, lower, remove
        });
        panel.Controls.Add(_alertsGrid);
        panel.Controls.Add(toolbar);
        return panel;
    }

    private Control BuildSecurityPanel()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Background };
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 58,
            Padding = new Padding(8),
            BackColor = PanelColor
        };
        var realMode = CreateButton("Configurer Revolut X — réel verrouillé");
        var emergencySecurity = CreateButton("ARRÊT D'URGENCE");
        var clearEmergency = CreateButton("Lever l'arrêt d'urgence…");
        realMode.Click += (_, _) => MessageBox.Show(
            "L’API officielle Revolut X est prévue dans l’architecture, mais le trading réel reste verrouillé. " +
            "Il faudra configurer une clé dédiée, des limites humaines immuables, un test de signature et une validation hors échantillon positive. " +
            "Aucune clé privée ni permission de trading n’est actuellement présente.",
            "Trader IA — mode réel verrouillé",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
        clearEmergency.Click += (_, _) => ClearEmergencyWithConfirmation();
        emergencySecurity.Click += (_, _) => EmergencyStop();
        toolbar.Controls.AddRange(new Control[] { realMode, emergencySecurity, clearEmergency });
        panel.Controls.Add(_securityDetails);
        panel.Controls.Add(toolbar);
        return panel;
    }

    private void TogglePause()
    {
        if (_emergencyActive) return;
        _paused = !_paused;
        _pause.Text = _paused ? "▶ Reprendre" : "⏸ Mettre en pause";
        _pause.BackColor = _paused ? Warning : PanelColor2;
        _modeStatus.Text = _paused ? "MODE : PAUSE SÛRE" : CurrentModeLabel();
        _modeStatus.ForeColor = _paused ? Warning : Positive;
        _buy.Enabled = !_paused && _currentMode == OperatingMode.AssistedPaper;
        _sell.Enabled = true;
        _trainingLog.Text = _paused
            ? "Pause sûre active : aucune nouvelle position ne sera ouverte. Les cours et les gains/pertes continuent d'être suivis."
            : "Entraînement repris. Le suivi des cours est actif.";
        _status.Text = _trainingLog.Text;
        UpdateFeaturePanels();
    }

    private void ToggleAutoTraining()
    {
        if (_emergencyActive)
        {
            MessageBox.Show(
                "Levez d'abord l'arrêt d'urgence depuis l'onglet Sécurité.",
                "Trader IA",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }
        _autoTrainingEnabled = !_autoTrainingEnabled;
        _currentMode = _autoTrainingEnabled
            ? OperatingMode.AiPaperAutonomous
            : OperatingMode.AssistedPaper;
        SelectOperatingMode(_currentMode);
        _analysisTimer.Enabled = _autoTrainingEnabled;
        _autoTraining.Text = _autoTrainingEnabled
            ? "Arrêter l’IA autonome"
            : "Démarrer l’IA autonome";
        _modeStatus.Text = CurrentModeLabel();
        UpdateSidebarFooter();
        _trainingLog.Text = _autoTrainingEnabled
            ? "IA autonome fictive active : nouveau scan toutes les 60 secondes, validation dès 5 sources dont 3 marchés directs. " +
              (_riskSettings.ContinuousRotationOnTickDown
                  ? "Surveillance toutes les 5 secondes : remplacement immédiat vers un candidat validé dès qu’une cotation baisse."
                  : "Surveillance toutes les 5 secondes : alerte dès -0,35 %, rotation fictive possible à -0,60 % après trois confirmations.")
            : "Mode IA + humain fictif : l’IA classe, explique et propose ; vous validez ou modifiez les décisions. Les positions restent suivies.";
        _status.Text = _trainingLog.Text;
        UpdateFeaturePanels();
        SyncControlModeFromPilot();
        if (_autoTrainingEnabled) _ = RunAutonomousAnalysisAsync();
    }

    private void ChangeOperatingMode()
    {
        if (_changingMode || _operatingMode.SelectedItem is not ModeChoice choice) return;
        if (choice.Mode is OperatingMode.AiLiveLocked or OperatingMode.ManualLiveLocked)
        {
            MessageBox.Show(
                "Mode réel non armé. Les limites humaines doivent d’abord être enregistrées et verrouillées, " +
                "la clé Revolut X doit être configurée avec les permissions minimales, et la stratégie doit réussir les contrôles hors échantillon après frais.",
                "Trader IA — argent réel verrouillé",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            SelectOperatingMode(_currentMode);
            return;
        }

        _currentMode = choice.Mode;
        _autoTrainingEnabled = choice.Mode == OperatingMode.AiPaperAutonomous;
        _analysisTimer.Enabled = _autoTrainingEnabled;
        _autoTraining.Text = _autoTrainingEnabled ? "Arrêter l’IA autonome" : "Démarrer l’IA autonome";
        _modeStatus.Text = CurrentModeLabel();
        UpdateSidebarFooter();
        _trainingLog.Text = _autoTrainingEnabled
            ? "IA autonome fictive active. Analyse chaque minute; validation minimum de 5 sources dont 3 marchés directs. " +
              (_riskSettings.ContinuousRotationOnTickDown
                  ? "Toute nouvelle cotation en baisse déclenche un remplacement immédiat si un candidat haussier exploitable existe."
                  : "Les rotations attendent la confirmation réglée.")
            : "IA + humain fictif : sélectionnez une proposition, lisez l’explication puis acceptez-la ou choisissez une autre crypto.";
        _buy.Enabled = !_paused && !_emergencyActive && _currentMode == OperatingMode.AssistedPaper;
        UpdateFeaturePanels();
    }

    private void SelectOperatingMode(OperatingMode mode)
    {
        _changingMode = true;
        try
        {
            for (var index = 0; index < _operatingMode.Items.Count; index++)
            {
                if (_operatingMode.Items[index] is ModeChoice choice && choice.Mode == mode)
                {
                    _operatingMode.SelectedIndex = index;
                    break;
                }
            }
        }
        finally
        {
            _changingMode = false;
        }
    }

    private string CurrentModeLabel() => _currentMode switch
    {
        OperatingMode.AiPaperAutonomous => "MODE : IA AUTONOME — FICTIF",
        OperatingMode.AssistedPaper => "MODE : IA + HUMAIN — FICTIF",
        OperatingMode.AiLiveLocked => "MODE : IA AUTONOME — RÉEL VERROUILLÉ",
        _ => "MODE : HUMAIN — RÉEL VERROUILLÉ"
    };

    private void EmergencyStop()
    {
        _emergencyActive = true;
        _paused = true;
        _autoTrainingEnabled = false;
        _cts?.Cancel();
        _analysisTimer.Stop();
        _autoTraining.Text = "Démarrer l’IA autonome";
        _pause.Text = "▶ Reprendre";
        _emergency.Text = "URGENCE ACTIVE";
        _emergency.BackColor = Negative;
        _modeStatus.Text = "MODE : ARRÊT D'URGENCE";
        _modeStatus.ForeColor = Negative;
        _buy.Enabled = false;
        _sell.Enabled = true;
        _securityDetails.Text =
            "ARRÊT D'URGENCE ACTIF\n\nAnalyse stoppée et nouvelles positions bloquées.\nLe suivi des cours continue afin de ne pas masquer les pertes ou gains simulés.\nLes ventes simulées restent possibles.";
        _status.Text = "Arrêt d'urgence actif. Aucune nouvelle position ne peut être ouverte.";
    }

    private void ClearEmergencyWithConfirmation()
    {
        if (!_emergencyActive) return;
        var result = MessageBox.Show(
            "Lever l'arrêt d'urgence et revenir en pause sûre ?",
            "Trader IA — confirmation",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (result != DialogResult.Yes) return;

        _emergencyActive = false;
        _paused = true;
        _emergency.Text = "ARRÊT D'URGENCE";
        _emergency.BackColor = PanelColor2;
        _modeStatus.Text = "MODE : PAUSE SÛRE";
        _modeStatus.ForeColor = Warning;
        _securityDetails.Text =
            "MODE RÉEL VERROUILLÉ\n\nArrêt d'urgence levé. L'application reste en pause sûre.\nAucune clé API enregistrée. Aucun ordre réel possible.";
        _status.Text = "Arrêt d'urgence levé. Cliquez sur Reprendre pour autoriser de nouvelles simulations.";
    }

    private async Task RunAutoTrainingCycleAsync()
    {
        if (!_autoTrainingEnabled || _paused || _emergencyActive) return;
        await RefreshLiveQuotesAsync(true);
        var actions = _automation.Process(
            _latest,
            _quotes,
            DateTimeOffset.UtcNow,
            MaximumQuoteAge,
            true,
            true,
            _recentReturns);
        HandleAutomationActions(actions);
        RefreshPortfolio();
        _trainingLog.Text = actions.Count == 0
            ? "Cycle IA terminé : aucune nouvelle position n'a satisfait le quorum adaptatif, la qualité, la liquidité, le risque et la fraîcheur."
            : "Cycle IA terminé :\n" + string.Join("\n", actions.Select(action =>
                $"{action.Action} {action.Product} — {action.Reason}" +
                (action.Amount > 0 ? $" ({FormatMoney(action.Amount)})" : "")));
    }

    private async Task RunAutonomousAnalysisAsync()
    {
        if (!_autoTrainingEnabled || _currentMode != OperatingMode.AiPaperAutonomous ||
            _paused || _emergencyActive || _cts is not null) return;
        await AnalyseAsync();
    }

    private void SuggestPriorityAlerts()
    {
        if (_quickDecisions.Count == 0)
        {
            MessageBox.Show("Lancez d’abord une analyse pour obtenir une proposition d’alertes.", "Trader IA");
            return;
        }
        var result = _quickDecisions[_priorityIndex];
        var price = CurrentDisplayPrice(result);
        var distance = Math.Clamp(Math.Max(result.AtrPercent, 0.012), 0.012, 0.08);
        var lower = price * (1 - distance);
        var upper = price * (1 + distance * 1.5);
        _priceAlerts.RemoveAll(alert =>
            alert.Product.Equals(result.Product, StringComparison.OrdinalIgnoreCase) &&
            alert.Origin == "IA");
        _priceAlerts.Add(new PriceAlert(result.Product, lower, false, DateTimeOffset.UtcNow, false, "IA"));
        _priceAlerts.Add(new PriceAlert(result.Product, upper, true, DateTimeOffset.UtcNow, false, "IA"));
        _alertProduct.Text = result.Product;
        _alertPrice.Value = (decimal)Math.Clamp(upper, (double)_alertPrice.Minimum, (double)_alertPrice.Maximum);
        RefreshAlerts();
        SaveAppState();
        _status.Text =
            $"Alertes IA proposées pour {result.Product} : baisse {FormatPrice(lower)} € et hausse {FormatPrice(upper)} €, " +
            $"calculées depuis la volatilité récente. Vous pouvez les modifier ou les supprimer.";
    }

    private void AddPriceAlert(bool isUpper)
    {
        var product = _alertProduct.Text.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(product) || !product.Contains('-'))
        {
            MessageBox.Show("Saisissez un marché tel que BTC-EUR.", "Trader IA");
            return;
        }
        _priceAlerts.Add(new PriceAlert(
            product,
            (double)_alertPrice.Value,
            isUpper,
            DateTimeOffset.UtcNow));
        RefreshAlerts();
        SaveAppState();
        _status.Text = isUpper
            ? $"Alerte hausse créée sur {product}."
            : $"Alerte baisse créée sur {product}.";
    }

    private void RemoveSelectedAlert()
    {
        switch (_alertsGrid.CurrentRow?.Tag)
        {
            case PriceAlert priceAlert:
                _priceAlerts.Remove(priceAlert);
                break;
            case PositionAlert positionAlert:
                _positionAlerts.Remove(positionAlert);
                break;
            default:
                return;
        }
        RefreshAlerts();
        SaveAppState();
    }

    private void HandleAutomationActions(IEnumerable<AutomationAction> actions)
    {
        var material = actions.ToList();
        foreach (var action in material)
        {
            AppendJournal(
                $"{action.Action} {action.Product} — {action.Reason}" +
                (action.ProfitLoss == 0 ? "" : $"; résultat {FormatProfitLoss(action.ProfitLoss)}"));
            if (action.CountdownSeconds > 0)
            {
                _pendingRotationProduct = action.Product;
                _rotationCountdown.Text =
                    $"{action.Product} → {action.ReplacementProduct ?? "à déterminer"} dans {action.CountdownSeconds} s";
                _cancelRotation.Enabled = true;
                ShowImmediateNotification(
                    $"Rotation proposée : {action.Product} → {action.ReplacementProduct ?? "remplaçant en attente"} dans {action.CountdownSeconds} s. Annulation possible dans le Command Center.",
                    AutomationSeverity.Warning);
            }
            else if (action.Action is "VENTE SIMULÉE" or "ROTATION BLOQUÉE" &&
                     action.Product.Equals(_pendingRotationProduct, StringComparison.OrdinalIgnoreCase))
            {
                _pendingRotationProduct = null;
                _rotationCountdown.Text = action.Action == "ROTATION BLOQUÉE"
                    ? "Dernière rotation bloquée par les limites humaines."
                    : "Rotation confirmée et journalisée.";
                _cancelRotation.Enabled = false;
            }
            if (!action.NotifyHuman) continue;
            _positionAlerts.RemoveAll(alert =>
                alert.Product.Equals(action.Product, StringComparison.OrdinalIgnoreCase));
            _positionAlerts.Add(new PositionAlert(
                action.Product,
                $"{action.Action} — {action.Reason}",
                action.Severity,
                action.TimestampUtc));
        }
        var notifications = material.Where(action => action.NotifyHuman).ToList();
        if (material.Any(action => action.Action is "ACHAT SIMULÉ" or "VENTE SIMULÉE"))
            SaveAppState();
        if (notifications.Count == 0) return;
        if (!CaptureMode) System.Media.SystemSounds.Exclamation.Play();
        var latest = notifications[^1];
        _status.Text = $"{latest.Action} {latest.Product} : {latest.Reason}";
        ShowImmediateNotification(
            $"{latest.Action} {latest.Product} : {latest.Reason}",
            latest.Severity);
        RefreshAlerts();
        SaveAppState();
    }

    private void CancelRotationFromDashboard()
    {
        if (string.IsNullOrWhiteSpace(_pendingRotationProduct)) return;
        var product = _pendingRotationProduct;
        _automation.CancelPendingRotation(product, DateTimeOffset.UtcNow);
        _pendingRotationProduct = null;
        _cancelRotation.Enabled = false;
        _rotationCountdown.Text = $"Rotation {product} annulée pour 10 minutes.";
        HideImmediateNotification();
        AppendJournal($"Rotation annulée par l’humain : {product} — pause de 10 minutes.");
    }

    private void RefreshAlerts()
    {
        var newlyTriggered = new List<PriceAlert>();
        for (var index = 0; index < _priceAlerts.Count; index++)
        {
            var alert = _priceAlerts[index];
            if (alert.Triggered || !_quotes.TryGetValue(alert.Product, out var quote)) continue;
            var reached = alert.IsUpper ? quote.Mid >= alert.Target : quote.Mid <= alert.Target;
            if (!reached) continue;
            var triggered = alert with { Triggered = true };
            _priceAlerts[index] = triggered;
            newlyTriggered.Add(triggered);
        }

        _alertsGrid.Rows.Clear();
        foreach (var alert in _priceAlerts)
        {
            var current = _quotes.TryGetValue(alert.Product, out var quote)
                ? FormatPrice(quote.Mid) + " €"
                : "—";
            var rowIndex = _alertsGrid.Rows.Add(
                alert.Product,
                alert.IsUpper ? "Hausse ≥" : "Baisse ≤",
                FormatPrice(alert.Target) + " €",
                current,
                alert.Triggered ? "DÉCLENCHÉE" : "Active",
                alert.CreatedAt.ToLocalTime().ToString("dd/MM HH:mm"),
                alert.Origin);
            var row = _alertsGrid.Rows[rowIndex];
            row.Tag = alert;
            row.Cells["alertState"].Style.ForeColor = alert.Triggered ? Positive : Warning;
        }

        foreach (var alert in _positionAlerts.OrderByDescending(item => item.CreatedAt))
        {
            var current = _quotes.TryGetValue(alert.Product, out var quote)
                ? FormatPrice(quote.Mid) + " €"
                : "—";
            var rowIndex = _alertsGrid.Rows.Add(
                alert.Product,
                "Suivi position",
                "—",
                current,
                alert.Severity == AutomationSeverity.Critical ? "ACTION IA" : "À SURVEILLER",
                alert.CreatedAt.ToLocalTime().ToString("dd/MM HH:mm"),
                "IA autonome");
            var row = _alertsGrid.Rows[rowIndex];
            row.Tag = alert;
            row.Cells["alertState"].Style.ForeColor =
                alert.Severity == AutomationSeverity.Critical ? Negative : Warning;
            foreach (DataGridViewCell cell in row.Cells) cell.ToolTipText = alert.Message;
        }

        RefreshAlertCards();
        if (newlyTriggered.Count > 0)
        {
            SaveAppState();
            if (!CaptureMode) System.Media.SystemSounds.Exclamation.Play();
            _status.Text = "Alerte déclenchée : " + string.Join(
                ", ",
                newlyTriggered.Select(alert => alert.Product));
            ShowImmediateNotification(
                "Alerte de prix déclenchée : " + string.Join(", ", newlyTriggered.Select(alert => alert.Product)),
                AutomationSeverity.Warning);
        }
        UpdateHomeSummaries();
    }

    private void UpdateFeaturePanels()
    {
        var mirrored = _quotes.Values.Count(quote => quote.MirrorSource is not null);
        var coinbaseMirrored = _quotes.Values.Count(quote => quote.SecondaryMirrorSource is not null);
        var sources = _consensusSnapshot.AvailableSourceCount;
        var lastSourceCheck = _lastQuoteRefresh == default
            ? "en attente"
            : _lastQuoteRefresh.ToLocalTime().ToString("HH:mm:ss");
        var mirrorProtocol = _mirrorProtocol.Status();
        _cockpitMetrics.Text =
            $"Sources actives {sources}/{MultiSourceMarketClient.ConfiguredSourceCount}   •   validation 5+ dont 3 directes   •   " +
            $"Analyses {AnalysedMetric.Replace(" ", "")} marchés €   •   " +
            $"Positions pilote {_portfolio.Positions.Count}/5, agents IA {_agentBook.Positions.Count}   •   Capital {FormatMoney(_portfolio.TotalValue)}   •   " +
            $"Résultat {FormatProfitLoss(_portfolio.TotalProfitLoss)}" +
            (_analysisRefreshInProgress ? "   •   MISE À JOUR EN COURS — instantané précédent conservé" : string.Empty);
        SetMetric("sources", $"{sources} / {MultiSourceMarketClient.ConfiguredSourceCount}");
        SetMetric("analyses", AnalysedMetric);
        SetMetric("visible", AnalysedMetric);
        SetMetric("top", $"{Math.Min(_quickDecisions.Count, 15)} / 15");
        SetMetric("selection", $"{DecisionPolicy.SelectTop(_latest, 5).Count} / 5");
        SetMetric("positions", PositionsMetric);
        SetMetric(
            "rotations",
            _riskSettings.ContinuousRotationOnTickDown
                ? $"{_rotationGovernance.DailyCount(DateTimeOffset.UtcNow)} / ∞"
                : $"{_rotationGovernance.DailyCount(DateTimeOffset.UtcNow)} / {_riskSettings.MaximumDailyRotations}");
        SetMetric("capital", FormatMoney(_portfolio.TotalValue));
        SetMetric("session", FormatProfitLoss(_portfolio.TotalProfitLoss),
            _portfolio.TotalProfitLoss < 0 ? Negative : Positive);
        UpdateSimpleHome();
        var candidateStatuses = _latest
            .GroupBy(DecisionPolicy.CandidateStatus)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var leadingRejections = _latest
            .Where(result => !DecisionPolicy.IsEligible(result))
            .GroupBy(DecisionPolicy.EligibilityReason)
            .OrderByDescending(group => group.Count())
            .Take(2)
            .Select(group => $"{group.Count()} × {group.Key}")
            .ToList();
        _candidateAuditSummary.Text = _latest.Count == 0
            ? "DIAGNOSTIC DE SÉLECTION\nEn attente de la première analyse."
            : "DIAGNOSTIC DE SÉLECTION\n" +
              $"{candidateStatuses.GetValueOrDefault("VALIDÉ")} validé(s) • " +
              $"{candidateStatuses.GetValueOrDefault("PRUDENT")} prudent(s) • " +
              $"{candidateStatuses.GetValueOrDefault("OBSERVATION")} observation(s) • " +
              $"{candidateStatuses.GetValueOrDefault("BLOQUÉ")} bloqué(s)" +
              (leadingRejections.Count == 0 ? string.Empty : "\nFreins principaux : " + string.Join(" • ", leadingRejections));
        _updateLabel.Text = $"Dernière mise à jour : {DateTime.Now:HH:mm:ss}";
        var sourceLines = _consensusSnapshot.Sources.Count == 0
            ? $"Les {MultiSourceMarketClient.ConfiguredSourceCount} sources seront testées pendant la prochaine analyse."
            : string.Join("\n", _consensusSnapshot.Sources.Select(source =>
                $"{(source.Available ? "✓" : "✕")} {source.Source} — " +
                (source.Available
                    ? $"OK, {source.UsableMarkets} marchés exploitables"
                    : $"indisponible ({source.Error ?? "aucune donnée valide"})")));
        _sourceDetails.Text =
            $"RÈGLE DE PRÉVISION\nQuorum A : 10 sources ou plus. Quorum B validé : au moins {MultiSourceMarketClient.MinimumSourcesForForecast} sources, " +
            $"dont {MultiSourceMarketClient.MinimumVenueSourcesForForecast} marchés directs, accord ≥70 % et dispersion ≤3,5 %. " +
            $"En quorum B, la taille autonome est divisée par deux. Avec 3 ou 4 sources : surveillance uniquement. État global : {sources}/{MultiSourceMarketClient.ConfiguredSourceCount}.\n\n" +
            $"COURS D’EXÉCUTION FICTIF\nCoinbase (EUR) : {(_quotes.Count > 0 ? "OK" : "EN ATTENTE")} • {_quotes.Count} cotations • contrôle {lastSourceCheck}\n" +
            $"Revolut X : {mirrored} comparaisons • Bitvavo : {coinbaseMirrored} comparaisons. " +
            $"Un écart croisé supérieur à 2 % bloque l’entrée.\n\n" +
            $"PROTOCOLE MIROIR 7 JOURS\nJour {Math.Min(mirrorProtocol.DaysCovered, mirrorProtocol.TargetDays)}/{mirrorProtocol.TargetDays} • " +
            $"{mirrorProtocol.Samples:N0} comparaisons • écart moyen {mirrorProtocol.AverageDeviation:P2} • " +
            $"maximum {mirrorProtocol.MaximumDeviation:P2} • contradictions bloquées {mirrorProtocol.Contradictions}.\n" +
            "Le protocole utilise Coinbase comme exécution fictive et Revolut X / Bitvavo uniquement en lecture pour contrôle.\n\n" +
            $"SOURCES DU CONSENSUS\n{sourceLines}\n\n" +
            "Aucune donnée n’est remplacée ou inventée lorsqu’une source tombe en panne.";
        _securityDetails.Text =
            "ARGENT RÉEL : VERROUILLÉ\n" +
            "Aucun ordre réel n'est envoyé par cette édition. Les modes Revolut X restent visibles afin de montrer le parcours, " +
            "mais ils ne peuvent pas être armés tant que la stratégie n'a pas réussi les validations après coûts.\n\n" +
            "ENVELOPPE HUMAINE IMMUABLE (PROTOTYPE)\n" + _humanRiskLimits.Summary + "\n" +
            "Retraits : interdits • levier : interdit. Le moteur IA et l'apprentissage ne possèdent aucun accès en écriture à ces limites.\n\n" +
            "PROTECTIONS ACTIVES EN SIMULATION\n" +
            "Stop, objectif, stop suiveur, taille et exposition plafonnées, perte journalière, drawdown, cooldown et arrêt d'urgence.\n" +
            (_riskSettings.ContinuousRotationOnTickDown
                ? "Rotation intelligente : contrôle au premier recul; le Bouclier exige un avantage net après coûts."
                : "Rotations plafonnées avec délai de confirmation.");
        UpdateSelectionCards();
        UpdateHomeCandidateCards();
        UpdateLearningPanel();
        RefreshAlerts();
        UpdateHomeSummaries();
        UpdateCompanionSnapshot();
    }

    private void UpdateHomeSummaries()
    {
        var valid = _latest.Count(result => result.IsValid);
        var selected = DecisionPolicy.SelectTop(_latest, 5).Count;
        var sources = _consensusSnapshot.AvailableSourceCount;
        _homeAnalysisSummary.Text = _latest.Count == 0
            ? (_analysisRefreshInProgress
                ? "Première analyse en cours.\n\nLes marchés apparaîtront ensemble dès que le consensus sera terminé."
                : "Aucune analyse lancée.\n\nDémarrez un scan pour construire le Top 15 et la sélection des cinq candidats.")
            : $"{_latest.Count} marchés analysés\n{valid} historiques valides\n" +
              $"{_latest.Count(result => result.SourceTier == "A")} prévisions quorum A • " +
              $"{_latest.Count(result => result.SourceTier == "B")} quorum B\n" +
              $"{selected}/5 candidats sélectionnables" +
              (_analysisRefreshInProgress ? "\nMise à jour en cours — cet instantané reste visible" : string.Empty);

        _homePositionsSummary.Text =
            $"{_portfolio.Positions.Count} position(s) sur 5\n" +
            $"Capital total : {FormatMoney(_portfolio.TotalValue)}\n" +
            $"Résultat : {FormatProfitLoss(_portfolio.TotalProfitLoss)}\n" +
            $"Réalisé : {FormatProfitLoss(_portfolio.RealizedProfitLoss)}";
        _homePositionsSummary.ForeColor = _portfolio.TotalProfitLoss >= 0 ? Positive : Negative;

        var triggered = _priceAlerts.Count(alert => alert.Triggered);
        var positionWarnings = _positionAlerts.Count;
        var priorityAlertCount = triggered + positionWarnings;
        _homeAlertsSummary.Text = _priceAlerts.Count == 0 && positionWarnings == 0
            ? "Aucune alerte active.\n\nL’IA prévient dès qu’une position se dégrade et prépare un remplacement contrôlé."
            : $"{_priceAlerts.Count} alerte(s) de prix • {positionWarnings} alerte(s) de position\n" +
              $"{triggered} seuil(s) déclenché(s)\n\n" +
              string.Join("\n", _positionAlerts.TakeLast(2).Select(alert =>
                  $"{alert.Product} • {alert.Message}"));
        _homeAlertsSummary.ForeColor = priorityAlertCount > 0 ? Warning : Foreground;
        _notificationButton.Text = priorityAlertCount > 0
            ? $"Alertes : {priorityAlertCount} !"
            : $"Alertes : {_priceAlerts.Count}";
        _notificationButton.ForeColor = priorityAlertCount > 0 ? Warning : Foreground;

        var mirrored = _quotes.Values.Count(quote => quote.MirrorSource is not null);
        var coinbaseMirrored = _quotes.Values.Count(quote => quote.SecondaryMirrorSource is not null);
        var quoteState = _lastQuoteRefresh == default
            ? "Cours directs en attente"
            : $"Dernier cours : {_lastQuoteRefresh.ToLocalTime():HH:mm:ss}";
        var safetyMode = _emergencyActive
            ? "ARRÊT D’URGENCE ACTIF"
            : _paused
                ? "Pause sûre active"
                : "Simulation active";
        _homeSafetySummary.Text =
            $"Sources actives : {sources}/{MultiSourceMarketClient.ConfiguredSourceCount}\n" +
            $"Miroirs : Revolut X {mirrored} • Coinbase {coinbaseMirrored}\n" +
            $"Prochain radar : {NextDailyRadarText()}\n" +
            $"{quoteState}\n" +
            $"{safetyMode}\n{CurrentModeLabel()}\nArgent réel : verrouillé";
        _homeSafetySummary.ForeColor = _emergencyActive ? Negative : _paused ? Warning : Positive;

        var performances = DecisionPerformanceCalculator.Calculate(_portfolio);
        _decisionPerformanceSummary.Text = string.Join("\n", performances.Select(performance =>
            $"{DecisionOriginLabel(performance.Origin),-8}  {performance.ClosedTrades,2} clôt. • " +
            $"réussite {performance.WinRate:P0} • net {FormatProfitLoss(performance.NetProfitLoss)} • frais {FormatMoney(performance.Fees)}"));
        var today = DateTimeOffset.UtcNow;
        var latestRotation = _rotationGovernance.Rotations.LastOrDefault();
        var comparison = latestRotation is null
            ? "Aucune rotation : comparaison en attente."
            : $"Dernière : {latestRotation.OldProduct} → {latestRotation.ReplacementProduct} • " +
              $"rotation vs conservation {FormatProfitLoss(latestRotation.RotationAdvantage)}";
        _rotationGovernanceSummary.Text = _riskSettings.ContinuousRotationOnTickDown
            ? $"Aujourd’hui : {_rotationGovernance.DailyCount(today)} rotation(s), sans plafond • " +
              $"coût mesuré {_rotationGovernance.DailyCost(today):N2} €\n{comparison}"
            : $"Aujourd’hui : {_rotationGovernance.DailyCount(today)}/{_riskSettings.MaximumDailyRotations} • " +
              $"coût {_rotationGovernance.DailyCost(today):N2}/{_riskSettings.MaximumDailyRotationCost:N2} €\n{comparison}";
        if (string.IsNullOrWhiteSpace(_pendingRotationProduct))
            _rotationCountdown.Text = _riskSettings.ContinuousRotationOnTickDown
                ? $"MODE CONTINU • remplacement immédiat au premier recul • corrélation max {_riskSettings.MaximumPositionCorrelation:P0}"
                : $"Confirmation {_riskSettings.RotationConfirmationSeconds} s • corrélation max {_riskSettings.MaximumPositionCorrelation:P0}";
    }

    private static string DecisionOriginLabel(DecisionOrigin origin) => origin switch
    {
        DecisionOrigin.Ai => "IA",
        DecisionOrigin.Human => "HUMAIN",
        _ => "HYBRIDE"
    };

    private void UpdateSelectionCards()
    {
        var followed = DecisionPolicy.SelectForDisplay(_latest, 5);
        for (var index = 0; index < _selectionCards.Count; index++)
        {
            var card = _selectionCards[index];
            if (index >= followed.Count)
            {
                card.Text = $"EMPLACEMENT {index + 1}\nEn attente d’analyse";
                card.ForeColor = Muted;
                continue;
            }
            var result = followed[index];
            var price = CurrentDisplayPrice(result);
            var eligibility = DecisionPolicy.CandidateStatus(result);
            card.Text =
                $"{index + 1}. {result.Product} — {eligibility}\n{FormatPrice(price)} € • {result.Signal}\n" +
                $"Sources {result.SourceCount}/{MultiSourceMarketClient.ConfiguredSourceCount} • accord {result.SourceAgreement:P0}\n" +
                $"Risque {result.Risk} • {DecisionPolicy.EligibilityReason(result)}" +
                (_analysisRefreshInProgress ? "\nMise à jour en cours" : string.Empty);
            card.ForeColor = DecisionPolicy.IsValidated(result)
                ? Positive
                : DecisionPolicy.IsPrudent(result) ? Warning : Muted;
        }
    }

    private void UpdateHomeCandidateCards()
    {
        // Les marchés achetables en euros d'abord ; mots simples, sans jargon.
        var followed = DecisionPolicy.SelectForDisplay(_latest, 12)
            .OrderBy(result => DecisionPolicy.IsUsdcOnly(result.Product))
            .Take(_homeCandidateCards.Count)
            .ToList();
        for (var index = 0; index < _homeCandidateCards.Count; index++)
        {
            var card = _homeCandidateCards[index];
            if (index >= followed.Count)
            {
                card.Text = $"PLACE {index + 1}\nEn attente d’analyse";
                card.ForeColor = Muted;
                continue;
            }
            var result = followed[index];
            var name = result.Product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase)
                .Replace("-USDC", "", StringComparison.OrdinalIgnoreCase);
            var verdict = DecisionPolicy.IsValidated(result) ? "prêt à acheter"
                : DecisionPolicy.IsPrudent(result) ? "possible, petite mise"
                : result.IsValid && result.ForecastReady ? "à surveiller"
                : "pas assez d’informations";
            var trend = result.Signal switch
            {
                "HAUSSE" => "tendance : hausse",
                "BAISSE" => "tendance : baisse",
                "NEUTRE" => "tendance : hésitante",
                _ => "pas assez de sources"
            };
            card.Text =
                $"{index + 1}. {name}" + (DecisionPolicy.IsUsdcOnly(result.Product) ? "  (suivi seul)" : "") + "\n" +
                $"{char.ToUpper(verdict[0]) + verdict[1..]}\n" +
                $"{FormatPrice(CurrentDisplayPrice(result))} €  •  {trend}\n" +
                $"Prix vérifiés : {result.SourceCount} sources, accord {result.SourceAgreement:P0}" +
                (_analysisRefreshInProgress ? "\nMise à jour en cours" : string.Empty);
            card.ForeColor = DecisionPolicy.IsValidated(result)
                ? Positive
                : DecisionPolicy.IsPrudent(result) ? Warning : Muted;
        }
    }

    private void UpdateLearningPanel()
    {
        var learning = _learning.Status();
        var brier = learning.LastActiveBrier is null
            ? "pas encore calculée"
            : learning.LastActiveBrier.Value.ToString("N4");
        _trainingVersionValue.Text = $"v{learning.ModelVersion}";
        _trainingPendingValue.Text = learning.PendingObservations.ToString("N0");
        _trainingResolvedValue.Text = learning.ResolvedObservations.ToString("N0");
        _trainingProgressValue.Text = $"{learning.EvaluationProgress} / {learning.EvaluationTarget}";
        _trainingBrierValue.Text = learning.LastActiveBrier?.ToString("N4") ?? "EN ATTENTE";
        _trainingBrierValue.ForeColor = learning.LastActiveBrier is null ? Muted : Foreground;
        _trainingChart.SetData(learning.Evolution);
        var nextEvaluation = Math.Max(0, learning.EvaluationTarget - learning.EvaluationProgress);
        var noProgressReason = learning.PendingObservations == 0 && learning.ResolvedObservations == 0
            ? "Aucune expérience n’est encore suivie : lancez une analyse complète et vérifiez que les cours directs sont disponibles."
            : learning.PendingObservations > 0
                ? $"{learning.PendingObservations} prévision(s) attendent leur horizon de 15 minutes. Elles ne comptent pas encore comme entraînement terminé."
                : $"Il reste {nextEvaluation} observation(s) résolue(s) avant la prochaine comparaison du modèle candidat.";
        _trainingLog.Text =
            $"MODE ACTUEL\n{CurrentModeLabel()}\n\n" +
            $"APPRENTISSAGE RÉEL ET MESURÉ\nVersion active : {learning.ModelVersion} • " +
            $"prévisions résolues : {learning.ResolvedObservations} • en attente (horizon 15 min) : {learning.PendingObservations}\n" +
            $"Observations d’entraînement : {learning.TrainingObservations} • validation réservée : {learning.ValidationObservations} • " +
            $"erreur Brier active : {brier}\n" +
            $"Poids appris — experts : {learning.ExpertAgreementWeight:+0.000;-0.000;0.000} • " +
            $"accélération : {learning.MomentumAccelerationWeight:+0.000;-0.000;0.000} • " +
            $"sources : {learning.SourceAgreementWeight:+0.000;-0.000;0.000}\n" +
            $"Progression de l’évaluation : {learning.EvaluationProgress}/{learning.EvaluationTarget}\n" +
            $"Dernière décision : {learning.LastDecision}\n\n" +
            $"DIAGNOSTIC\n{noProgressReason}\n\n" +
            "Une nouvelle version n’est adoptée qu’après amélioration d’au moins 2 % sur un lot séparé de validation. " +
            "L’IA ne s’attribue aucune progression avant que le prix futur soit réellement observable.";
    }

    private void SaveLearningState()
    {
        if (CaptureMode) return;
        try
        {
            _learning.Save(LearningStatePath());
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Write(exception, "Sauvegarde de l’apprentissage");
        }
    }

    private void UpdateDecisionExplanation()
    {
        if (_quickDecisions.Count == 0)
        {
            _whyDecision.Text =
                "Pourquoi Trader IA agit ainsi : aucune décision avant une analyse complète et des données suffisamment fraîches.";
            return;
        }
        var result = _quickDecisions[_priorityIndex];
        var liquidity = result.QuoteVolume24h >= 10_000_000 ? "forte" :
                        result.QuoteVolume24h >= 1_000_000 ? "correcte" : "faible";
        _whyDecision.Text =
            $"Pourquoi ce rang ? Tendance {result.Regime.ToLowerInvariant()}, RSI {result.Rsi:N1}, " +
            $"variation 24 h {result.Change24h:P2}, liquidité {liquidity} ({result.QuoteVolume24h:N0} €), " +
            $"risque {result.Risk.ToLowerInvariant()}, qualité {result.DataQuality:P0}, " +
            $"{result.SourceCount} sources, accord directionnel {result.SourceAgreement:P0} et accord des experts {result.ExpertAgreement:P0}. " +
            $"Mouvement estimé {result.ExpectedMoveFraction:P2}; marge estimée après frais {result.EstimatedNetEdgeFraction:P2}. " +
            $"{result.IntelligenceSummary}. Le Bouclier pénalise les pics extrêmes, le manque de liquidité, les données anciennes, les désaccords et les rotations sans avantage économique.";
    }
}
