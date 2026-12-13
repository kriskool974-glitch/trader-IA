using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Pages Alertes et Paramètres et barre du haut de l'interface Trader IA (style cartes).
/// </summary>
public sealed partial class MainForm
{
    private CardListControl? _alertCards;
    private Label? _topBarStatus;

    // ---------------------------------------------------------------- barre du haut

    private Control BuildTraderTopBar()
    {
        var back = Color.FromArgb(2, 11, 20);
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 92,
            ColumnCount = 3,
            BackColor = back,
            Padding = new Padding(20, 9, 14, 9)
        };
#if NEWUI
        // Trader IA 3 : les boutons de droite prennent juste leur place, le titre cède la sienne (rien de coupé).
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
#else
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
#endif

        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = back };
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        heading.Controls.Add(_pageTitle, 0, 0);
        heading.Controls.Add(_pageSubtitle, 0, 1);
        bar.Controls.Add(heading, 0, 0);

        _topBarStatus = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Positive,
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
            AutoEllipsis = true
        };
        // Ligne d'état, puis les trois choix de pilotage (manuel, manuel + IA, IA autonome).
        var middle = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = back, Margin = Padding.Empty };
        middle.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        middle.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        middle.Controls.Add(_topBarStatus, 0, 0);
        middle.Controls.Add(BuildControlModeSelector(back), 0, 1);
        bar.Controls.Add(middle, 1, 0);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = back,
            WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 14, 0, 0)
        };
#if NEWUI
        buttons.AutoSize = true;
        buttons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        buttons.Dock = DockStyle.Right;
        var full = CreateButton("⛶");
        _toolTip.SetToolTip(full, "Plein écran (F11)");
#else
        var full = CreateButton("⛶  Plein écran");
#endif
        full.Height = 38;
        full.Margin = new Padding(8, 0, 0, 0);
        full.Click += (_, _) => ToggleFullScreen();
        _notificationButton.AutoSize = true;
        _notificationButton.Height = 38;
        _notificationButton.Dock = DockStyle.None;
        _notificationButton.Margin = new Padding(8, 0, 0, 0);
        _notificationButton.Click += (_, _) => NavigateSidebar(3);
#if NEWUI
        // Trader IA 3 : l'arrêt d'urgence est toujours visible, tout à droite.
        _topEmergency = CreateButton("");
        _topEmergency.AutoSize = true;
        _topEmergency.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _topEmergency.MinimumSize = new Size(0, 38);
        _topEmergency.Padding = new Padding(10, 0, 10, 0);
        _topEmergency.Margin = new Padding(8, 0, 0, 0);
        _topEmergency.ForeColor = Color.White;
        _topEmergency.Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);
        _topEmergency.Click += (_, _) =>
        {
            if (_emergencyActive) ClearEmergencyWithConfirmation();
            else EmergencyStop();
            RefreshTopEmergency();
            RefreshTopBarStatus();
            if (_currentPageIndex == SimpleHomePageIndex) UpdatePortfolioHome();
        };
        buttons.Controls.Add(_topEmergency);
        RefreshTopEmergency();
#endif
        buttons.Controls.Add(full);
        buttons.Controls.Add(_notificationButton);
        bar.Controls.Add(buttons, 2, 0);
        RefreshTopBarStatus();
        return bar;
    }

    /// <summary>Une ligne d'état claire : cours en direct, argent fictif, pilote, agents.</summary>
    private void RefreshTopBarStatus()
    {
        if (_topBarStatus is null || _topBarStatus.IsDisposed) return;
        var quotes = _lastQuoteRefresh == default
            ? "●  Cours en attente"
            : $"●  En direct {_lastQuoteRefresh.ToLocalTime():HH:mm:ss}";
        var pilot = _emergencyActive ? "ARRÊT D'URGENCE" : _autoTrainingEnabled ? "Pilote : marche" : "Pilote : arrêt";
        var agents = _agentTradingEnabled
            ? $"Agents : {(_agentProfile == AgentTraderSettings.ActiveProfile ? "actif" : "prudent")}"
            : "Agents : arrêt";
        _topBarStatus.Text = $"{quotes}  •  Argent fictif  •  {pilot}  •  {agents}";
        _topBarStatus.ForeColor = _emergencyActive ? Negative : _lastQuoteRefresh == default ? Warning : Positive;
    }

    // ---------------------------------------------------------------- alertes

    private Control BuildAlertCardsPage()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, BackColor = Background };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(SectionHeader("MES ALERTES",
            "Une alerte sonne quand le prix franchit ton seuil. Les alertes de position viennent de l'IA. Clic sur une alerte : la supprimer."), 0, 0);

        var create = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            WrapContents = false,
            Padding = new Padding(12, 14, 12, 8)
        };
        _alertProduct.Width = 120;
        _alertPrice.Width = 130;
        var upper = CreateButton("▲  Alerte hausse", true);
        var lower = CreateButton("▼  Alerte baisse");
        var suggest = CreateButton("✦  Alertes proposées par l'IA");
        var clear = CreateButton("Effacer les alertes déclenchées");
        clear.Click += (_, _) =>
        {
            _priceAlerts.RemoveAll(alert => alert.Triggered);
            RefreshAlerts();
            SaveAppState();
        };
        upper.Click += (_, _) => { AddPriceAlert(true); RefreshAlertCards(); };
        lower.Click += (_, _) => { AddPriceAlert(false); RefreshAlertCards(); };
        suggest.Click += (_, _) => { SuggestPriorityAlerts(); RefreshAlertCards(); };
        create.Controls.AddRange(new Control[]
        {
            ToolbarLabel("Marché :"), _alertProduct, ToolbarLabel("Seuil (€) :"), _alertPrice, upper, lower, suggest, clear
        });
        layout.Controls.Add(create, 0, 1);

        _alertCards = new CardListControl
        {
            Dock = DockStyle.Top,
            EmptyText = "Aucune alerte. Crée-en une ci-dessus ou demande à l'IA de les proposer."
        };
        _alertCards.CardClicked += card =>
        {
            string label;
            switch (card.Tag)
            {
                case PriceAlert price:
                    label = $"l'alerte {price.Product} à {FormatPrice(price.Target)} €";
                    break;
                case PositionAlert position:
                    label = $"l'alerte de position {position.Product}";
                    break;
                default:
                    return;
            }
            if (MessageBox.Show($"Supprimer {label} ?", "Trader IA — alertes", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (card.Tag is PriceAlert p) _priceAlerts.Remove(p);
            if (card.Tag is PositionAlert a) _positionAlerts.Remove(a);
            RefreshAlerts();
            SaveAppState();
        };
        var scroll = new PagedHost(_alertCards, CardListControl.RowHeight);
        layout.Controls.Add(scroll, 0, 2);
        RefreshAlertCards();
        return layout;
    }

    private void RefreshAlertCards()
    {
        if (_alertCards is null || _alertCards.IsDisposed) return;
        var culture = CultureInfo.CurrentCulture;
        var cards = new List<CardListControl.Card>();
        foreach (var alert in _positionAlerts.OrderByDescending(item => item.CreatedAt))
        {
            var critical = alert.Severity == AutomationSeverity.Critical;
            cards.Add(new CardListControl.Card(
                alert.CreatedAt.ToLocalTime().ToString("dd/MM HH:mm", culture),
                $"{ShortName(alert.Product)}   •   POSITION",
                alert.Message,
                critical ? Negative : Warning,
                critical ? "ACTION IA" : "À SURVEILLER",
                critical ? Negative : Warning,
                "alerte de l'IA",
                alert));
        }
        foreach (var alert in _priceAlerts)
        {
            var current = _quotes.TryGetValue(alert.Product, out var quote) ? quote.Mid : double.NaN;
            var gap = double.IsNaN(current) || current <= 0 ? double.NaN : alert.Target / current - 1;
            cards.Add(new CardListControl.Card(
                alert.CreatedAt.ToLocalTime().ToString("dd/MM HH:mm", culture),
                $"{ShortName(alert.Product)}   •   {(alert.IsUpper ? "HAUSSE ≥" : "BAISSE ≤")} {FormatPrice(alert.Target)} €",
                alert.Triggered
                    ? "Seuil atteint"
                    : double.IsNaN(gap) ? "Cours en attente" : $"Cours {FormatPrice(current)} € • encore {gap:+0.00 %;-0.00 %}",
                alert.Triggered ? Positive : alert.IsUpper ? Positive : Negative,
                alert.Triggered ? "DÉCLENCHÉE" : "ACTIVE",
                alert.Triggered ? Gold : Foreground,
                alert.Origin == "Humain" ? "créée par toi" : "proposée par l'IA",
                alert));
        }
        _alertCards.SetCards(cards);
    }

    // ---------------------------------------------------------------- paramètres

    private Control BuildTraderSettingsPage()
    {
        // Sans barre de défilement : les réglages sont rangés en 3 onglets, chacun tient dans la fenêtre.
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Background };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var tabs = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Background, Padding = new Padding(0, 4, 0, 8) };
        foreach (var (index, label) in new[] { (0, "Ordres, agents et sécurité"), (1, "Pilote, téléphone et données"), (2, "✦ Agent analyste IA (clé gratuite)") })
        {
            var tab = CreateButton(label, _settingsTab == index);
            tab.Height = 38;
            tab.Margin = new Padding(0, 0, 10, 0);
            tab.Click += (_, _) =>
            {
                _settingsTab = index;
                ShowPage(_currentPageIndex);
            };
            tabs.Controls.Add(tab);
        }
        page.Controls.Add(tabs, 0, 0);
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Background
        };
        for (var index = 0; index < 3; index++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(grid, 0, 1);
        void Place(Control card, int column, int row)
        {
            if (row != _settingsTab) return;
            grid.Controls.Add(card, column, 0);
        }

        // 1. Mes ordres fictifs
        var orders = SettingsColumn();
        orders.Controls.Add(SettingRow("Montant conseillé (€)", _recommendedOrderAmount));
        orders.Controls.Add(SettingRow("Stop loss (%)", _stopLossPercent));
        orders.Controls.Add(SettingRow("Take profit (%)", _takeProfitPercent));
        orders.Controls.Add(_feeAwareEnabled);
        orders.Controls.Add(SettingsNote("Mode frais réduits : achat en ordre limite (0,40 %) au lieu d'un ordre au marché (0,60 %)."));
        Place(CardWithTitle("MES ORDRES FICTIFS", "Montant, stop loss et take profit par défaut", orders), 0, 0);

        // 2. Agents IA
        var agents = SettingsColumn();
        var toggle = CreateButton(_agentTradingEnabled ? "■  Arrêter les agents traders" : "▶  Laisser les agents trader (fictif)", !_agentTradingEnabled);
        toggle.Height = 36;
        toggle.Click += (_, _) =>
        {
            _agentTradingEnabled = !_agentTradingEnabled;
            AppendJournal(_agentTradingEnabled
                ? "Agents IA traders activés sur le compte Agents IA (argent fictif)."
                : "Agents IA traders arrêtés.");
            SaveLeverageState();
            ShowPage(_currentPageIndex);
        };
        agents.Controls.Add(toggle);
        foreach (var (profile, text) in new[]
                 {
                     (AgentTraderSettings.PrudentProfile, "Mode prudent — entrée à 45 %"),
                     (AgentTraderSettings.ActiveProfile, "Mode actif — dès 30 %, stops larges")
                 })
        {
            var button = CreateButton((_agentProfile == profile ? "✓  " : "") + text, _agentProfile == profile);
            button.Height = 36;
            button.Margin = new Padding(0, 10, 0, 0);
            button.Click += (_, _) =>
            {
                SetAgentProfile(profile, true);
                ShowPage(_currentPageIndex);
            };
            agents.Controls.Add(button);
        }
        var agentNote = SettingsNote(
            $"Mise {_agentTraderSettings.MarginPerTrade:0} € • levier x{_agentTraderSettings.Leverage:0} • " +
            (_agentTraderSettings.VolatilityStopMultiple > 0
                ? $"stop selon l'agitation (au moins {_agentTraderSettings.StopFraction:P1})\nobjectif : gain net ≥ 2 × la perte au stop, frais compris • garde {_agentTraderSettings.EffectiveMinimumHold.TotalHours:0} h minimum\n"
                : $"stop {_agentTraderSettings.StopFraction:P1} • objectif {_agentTraderSettings.TargetFraction:P1}\n") +
            $"{_agentTraderSettings.MaximumPositions} positions max • argent fictif.\nLes agents qui se trompent sont mis en pause (voir Équipe IA).");
        agentNote.Height = 110;
        agents.Controls.Add(agentNote);
        Place(CardWithTitle("AGENTS IA", "Ils tradent sur leur propre compte fictif", agents), 1, 0);

        // 3. Sécurité
        var safety = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor, Padding = new Padding(18) };
        var safetyText = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Foreground,
            Font = new Font("Segoe UI", 10.5f),
            Text =
                "ARGENT RÉEL : VERROUILLÉ\n" +
                "Aucun ordre réel n'est envoyé. Pilote et agents tradent en argent fictif sur les vrais prix.\n\n" +
                "Le compte Coinbase réel ne s'ouvrira que sur ta décision : ta clé (lecture + trading, jamais de retrait), " +
                "un budget maximum, un aperçu avant chaque ordre et un arrêt d'urgence.\n\n" +
                (_emergencyActive ? "ARRÊT D'URGENCE ACTIF : aucune nouvelle entrée." : "Arrêt d'urgence : non déclenché.")
        };
        var clearEmergency = CreateButton("Lever l’arrêt d’urgence…");
        clearEmergency.Dock = DockStyle.Bottom;
        clearEmergency.AutoSize = false;
        clearEmergency.Height = 40;
        clearEmergency.Click += (_, _) => ClearEmergencyWithConfirmation();
        safety.Controls.Add(safetyText);
        safety.Controls.Add(clearEmergency);
        Place(CardWithTitle("SÉCURITÉ", "Compte réel verrouillé ; aucun ordre réel n'est envoyé", safety), 2, 0);

        // 4. Pilote automatique (réglages fins)
        var pilot = SettingsColumn();
        pilot.Controls.Add(SettingRow("Marchés à analyser (max.)", _scanProducts));
        pilot.Controls.Add(SettingRow("Durée d’une bougie", _timeframe));
        pilot.Controls.Add(SettingRow("Bougies d’historique", _candleCount));
        pilot.Controls.Add(SettingRow("Rotations max. / jour", _maximumDailyRotations));
        pilot.Controls.Add(SettingRow("Coût max. des rotations (€)", _maximumDailyRotationCost));
        pilot.Controls.Add(SettingRow("Corrélation max. (%)", _maximumCorrelationPercent));
        pilot.Controls.Add(SettingRow("Confirmation rotation (s)", _rotationConfirmationSeconds));
        pilot.Controls.Add(_continuousRotationEnabled);
        var defaults = CreateButton("Rétablir les réglages conseillés");
        defaults.Height = 34;
        defaults.Margin = new Padding(0, 10, 0, 0);
        defaults.Click += (_, _) =>
        {
            _timeframe.SelectedIndex = 0;
            _candleCount.Value = 200;
            _scanProducts.Value = 250;
            _recommendedOrderAmount.Value = 20;
            _stopLossPercent.Value = 1.5M;
            _takeProfitPercent.Value = 4.5M;
            _maximumDailyRotations.Value = 1;
            _maximumDailyRotationCost.Value = 2;
            _maximumCorrelationPercent.Value = 85;
            _rotationConfirmationSeconds.Value = 15;
            _continuousRotationEnabled.Checked = false;
            _feeAwareEnabled.Checked = true;
            _status.Text = "Réglages conseillés restaurés.";
        };
        pilot.Controls.Add(defaults);
        Place(CardWithTitle("PILOTE AUTOMATIQUE", "Réglages fins de l'analyse et des rotations", pilot), 0, 1);

        // 5. Téléphone
        var phone = SettingsColumn();
        phone.Controls.Add(_androidCompanionEnabled);
        phone.Controls.Add(_companionStatus);
        phone.Controls.Add(SettingsNote("Le téléphone voit l'état de l'appli sur le même Wi-Fi, en lecture seule : aucun achat ni réglage possible à distance."));
        Place(CardWithTitle("TÉLÉPHONE", "Suivre Trader IA depuis ton téléphone", phone), 1, 1);

        // 6. Données
        Place(CardWithTitle("DONNÉES", "Sources et sauvegarde",
            TextPanel(
                "Prix : Coinbase en direct, croisé avec 13 sources (Revolut X, Bitvavo, Binance, Kraken, OKX, Bybit, KuCoin, Bitget, Gate.io, Bitstamp, CoinGecko, CoinPaprika).\n\n" +
                "Actions, ETF, matières, forex, indices : Yahoo Finance, contrôlés avec Nasdaq (actions et ETF américains) " +
                "et les taux de la BCE (forex), qui prennent le relais si Yahoo ne répond pas. Actualité : Yahoo et Google News.\n\n" +
                "Top 15 : jusqu'à 250 cryptos analysées au démarrage puis toutes les 15 minutes (Coinbase n'a qu'une trentaine " +
                "de paires en euros : les autres viennent des paires USDC, converties en €, en analyse seulement).\n\n" +
                "Portefeuilles, alertes et réglages sont sauvegardés sur ce PC. Aucune clé privée ni retrait possible.")), 2, 1);

        // 7. Agent analyste IA (modèle de langage : Gemini gratuit ou Claude)
        Place(CardWithTitle("AGENT ANALYSTE IA", "Un vrai modèle d'IA donne un deuxième avis argumenté", BuildAnalystSettings()), 0, 2);
        var help = CardWithTitle("CLÉ GRATUITE", "Comment obtenir une clé Gemini sans payer", BuildAnalystHelp());
        Place(help, 1, 2);
        if (_settingsTab == 2) grid.SetColumnSpan(help, 2);

        return page;
    }

    private FlowLayoutPanel SettingsColumn() => new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = false,
        Padding = new Padding(16, 10, 10, 10),
        BackColor = PanelColor
    };

    private Label SettingsNote(string text) => new()
    {
        AutoSize = false,
        Width = 370,
        Height = 64,
        ForeColor = Muted,
        Margin = new Padding(0, 10, 0, 0),
        Text = text
    };
}
