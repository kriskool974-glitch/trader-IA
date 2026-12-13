using Sentinelle24.Core;

namespace Sentinelle24.App;

public sealed partial class MainForm
{
    private static readonly Color Border = Color.FromArgb(24, 55, 76);
    private static readonly Color Gold = Color.FromArgb(244, 178, 42);
    private static readonly Color SidebarColor = Color.FromArgb(2, 12, 22);

    private static readonly string[] PageTitles =
    {
        "COMMAND CENTER",
        "TOP 15 TEMPS RÉEL",
        "CANDIDATS DÉTECTÉS",
        "ALERTES",
        "JOURNAL D’EXÉCUTION",
        "ANALYSE MANUELLE",
        "SIMULATIONS",
        "POSITIONS",
        "ÉVALUATION DES SOURCES",
        "ÉVALUATION IA",
        "ENTRAÎNEMENT IA",
        "PARAMÈTRES",
        "AIDE & DOCUMENTATION",
        "ACCUEIL",
        "MARCHÉS",
        "MODE RAPIDE",
        "MONITEUR IA",
        "COMPTES",
        "CONSEIL IA",
        "TOP 15",
        "ACTUALITÉ",
        "ÉQUIPE IA"
    };

    // Page d'accueil simple, ouverte au démarrage. Les 13 pages historiques restent
    // disponibles via « Mode avancé ».
    private const int SimpleHomePageIndex = 13;
    private readonly List<Button> _simpleNavButtons = new();
    private Button? _interfaceModeToggle;
    private bool _advancedInterface;
    private readonly Label _simpleHomeStatus = new()
    {
        Dock = DockStyle.Fill,
        ForeColor = Foreground,
        Font = new Font("Segoe UI", 12f),
        Padding = new Padding(18, 12, 12, 8),
        AutoEllipsis = true
    };
    private Button? _simplePilotButton;

    private static readonly string[] PageSubtitles =
    {
        "L’essentiel, les alertes prioritaires et les actions principales",
        "Classement complet, navigation des priorités et explication de la décision",
        "Toutes les cryptos analysées, leur statut et les cinq priorités suivies",
        "Alertes de prix et alertes de position de l’IA",
        "Historique réel des actions et messages du programme",
        "Lancer et contrôler une analyse des marchés",
        "Piloter l’entraînement et les ordres fictifs",
        "Positions du pilote et des agents IA, en argent fictif",
        "État détaillé des 12 sources et quorum adaptatif A/B",
        "Comprendre les critères, l’apprentissage mesuré et le comportement du moteur",
        "Suivre les expériences, la validation et les versions du modèle",
        "Ordres fictifs, agents IA, pilote automatique, sécurité et téléphone",
        "Mode d’emploi rapide et rappels de sécurité",
        "L’essentiel en un coup d’œil : votre argent fictif, le pilote automatique et la meilleure opportunité",
        "Favoris, 24/7, crypto, actions, ETF, matières premières, forex, indices et mini-contrats, en euros",
        "Graphique de la dernière minute à la dernière année, achat et vente immédiats avec take profit et stop loss",
        "Chutes et hausses rapides détectées, rebonds, et vos ordres limités en attente",
        "Compte réel (verrouillé), compte démo et compte des agents IA : levier, positions, copie des agents",
        "L'avis des agents IA (spécialistes, chef de classe, stratège) sur chaque marché, et l'achat ou la vente en un clic",
        "Les 15 meilleurs marchés crypto en euros, mis à jour tout seuls toutes les 15 minutes",
        "Les dernières nouvelles des marchés, lues par l’agent actualité toutes les 10 minutes",
        "Organisation pyramidale des agents IA : spécialistes, chefs par classe, stratège et gardien du risque"
    };

    private void BuildUi()
    {
        SuspendLayout();
        ConfigureColumns();

        _pageHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = false,
            BackColor = Background,
            Padding = new Padding(22, 20, 22, 18)
        };

        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Background,
            Margin = Padding.Empty
        };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 238));
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.Controls.Add(BuildSidebar(), 0, 0);

        var right = new Panel { Dock = DockStyle.Fill, BackColor = Background };
        right.Controls.Add(_pageHost);
        right.Controls.Add(BuildTraderTopBar());
        shell.Controls.Add(right, 1, 0);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Background,
            Margin = Padding.Empty
        };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 7));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        _rootLayout = root;
        root.Controls.Add(shell, 0, 0);
        _liveNotificationBanner = BuildImmediateNotificationBanner();
        root.Controls.Add(_liveNotificationBanner, 0, 1);
        _progress.Dock = DockStyle.Fill;
        _status.Dock = DockStyle.Fill;
        root.Controls.Add(_progress, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);

        ApplyInterfaceMode(false);
        ApplyMenuHelp();
        ShowPage(SimpleHomePageIndex);
        ResumeLayout(true);
    }

    private Panel BuildImmediateNotificationBanner()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(86, 48, 10),
            Padding = new Padding(8, 6, 8, 6),
            Visible = false
        };
        var dismiss = CreateButton("Masquer");
        dismiss.Dock = DockStyle.Right;
        dismiss.Width = 112;
        dismiss.AutoSize = false;
        dismiss.Click += (_, _) => HideImmediateNotification();
        var open = CreateButton("Voir l’alerte", true);
        open.Dock = DockStyle.Right;
        open.Width = 120;
        open.AutoSize = false;
        open.Click += (_, _) => NavigateSidebar(3);
        _liveNotificationText.Click += (_, _) => NavigateSidebar(3);
        _liveNotificationText.Cursor = Cursors.Hand;
        panel.Controls.Add(_liveNotificationText);
        panel.Controls.Add(dismiss);
        panel.Controls.Add(open);
        return panel;
    }

    private void ShowImmediateNotification(string message, AutomationSeverity severity)
    {
        if (_rootLayout is null || _liveNotificationBanner is null || string.IsNullOrWhiteSpace(message)) return;
        _liveNotificationText.Text = $"⚠  {DateTime.Now:HH:mm:ss} — {message}";
        _liveNotificationBanner.BackColor = severity == AutomationSeverity.Critical
            ? Color.FromArgb(116, 31, 39)
            : Color.FromArgb(94, 59, 12);
        _liveNotificationBanner.Visible = true;
        _rootLayout.RowStyles[1].Height = 58;
        _liveNotificationBanner.BringToFront();
    }

    private void HideImmediateNotification()
    {
        if (_rootLayout is null || _liveNotificationBanner is null) return;
        _liveNotificationBanner.Visible = false;
        _rootLayout.RowStyles[1].Height = 0;
    }

    private Control BuildTopBar()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 92,
            ColumnCount = 6,
            BackColor = Color.FromArgb(2, 11, 20),
            Padding = new Padding(20, 9, 14, 9)
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 245));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 142));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 74));

        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = bar.BackColor };
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        heading.Controls.Add(_pageTitle, 0, 0);
        heading.Controls.Add(_pageSubtitle, 0, 1);
        bar.Controls.Add(heading, 0, 0);

        var surveillance = new Label
        {
            Text = "●  SURVEILLANCE ACTIVE",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Positive,
            Font = new Font("Segoe UI Semibold", 8, FontStyle.Bold)
        };
        bar.Controls.Add(surveillance, 1, 0);

        var clockPanel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = bar.BackColor };
        clockPanel.Controls.Add(_clockLabel, 0, 0);
        clockPanel.Controls.Add(_updateLabel, 0, 1);
        _clockLabel.Dock = DockStyle.Fill;
        _updateLabel.Dock = DockStyle.Fill;
        clockPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        clockPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        bar.Controls.Add(clockPanel, 2, 0);

        _notificationButton.AutoSize = false;
        _notificationButton.Dock = DockStyle.Fill;
        _notificationButton.Margin = new Padding(4);
        _notificationButton.Click += (_, _) => NavigateSidebar(3);
        bar.Controls.Add(_notificationButton, 3, 0);

        var settings = CreateButton("Paramètres");
        settings.AutoSize = false;
        settings.Dock = DockStyle.Fill;
        settings.Margin = new Padding(4);
        settings.Click += (_, _) => NavigateSidebar(11);
        bar.Controls.Add(settings, 4, 0);

        var full = CreateButton("F11");
        full.AutoSize = false;
        full.Dock = DockStyle.Fill;
        full.Margin = new Padding(4);
        full.Click += (_, _) => ToggleFullScreen();
        bar.Controls.Add(full, 5, 0);
        return bar;
    }

    private Control BuildSidebar()
    {
        var side = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = SidebarColor,
            Padding = new Padding(12, 12, 11, 12),
            ColumnCount = 1,
            RowCount = 3
        };
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        side.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));
        var logo = new Label
        {
            Dock = DockStyle.Top,
            Height = 78,
            Text = "◉  " + AppPaths.ProductName,
            ForeColor = Foreground,
            Font = new Font("Segoe UI Semibold", 14, FontStyle.Bold),
            Padding = new Padding(4, 4, 0, 0)
        };

        var menu = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = false,
            Padding = new Padding(0, 10, 0, 8),
            BackColor = SidebarColor
        };
        var entries = new (string Text, int PageIndex)[]
        {
            ("▣  COMMAND CENTER", 0),
            ("⇅  MARCHÉS", MarketsPageIndex),
            ("⚡  MODE RAPIDE", QuickTradePageIndex),
            ("◆  CONSEIL IA", AdvicePageIndex),
            ("◎  MONITEUR IA", MonitorPageIndex),
            ("▦  COMPTES", AccountsPageIndex),
            ("▥  TOP 15 TEMPS RÉEL", 1),
            ("♙  CANDIDATS DÉTECTÉS", 2),
            ("⚠  ALERTES & RISQUES", 3),
            ("▤  JOURNAL D’EXÉCUTION", 4),
            ("▱  SIMULATIONS", 6),
            ("☷  POSITIONS", 7),
            ("↗  ENTRAÎNEMENT IA", 10),
            ("⚙  PARAMÈTRES", 11),
            ("?  AIDE", 12)
        };
#if NEWUI
        // Trader IA 3 : 3 onglets principaux, puis tout le reste sous « Plus ».
        const int firstMoreEntry = MarketsPageIndex;
        var simpleEntries = new (string Text, int PageIndex)[]
        {
            ("⌂  ACCUEIL", SimpleHomePageIndex),
            ("◆  CONSEIL IA", AdvicePageIndex),
            ("⚡  MODE RAPIDE", QuickTradePageIndex),
            ("⇅  MARCHÉS", MarketsPageIndex),
            ("☷  MES POSITIONS", 7),
            ("▦  PORTEFEUILLES", AccountsPageIndex),
            ("▥  TOP 15", Top15CardsPageIndex),
            // Actualité retirée du menu (Christophe : pas utile) ; les nouvelles nourrissent toujours les agents.
            ("▲  ÉQUIPE IA", TeamPageIndex),
            ("◎  MONITEUR IA", MonitorPageIndex),
            ("⚠  ALERTES", 3),
            ("⚙  PARAMÈTRES", 11),
            ("?  AIDE", 12)
        };
#else
        const int firstMoreEntry = Top15CardsPageIndex;
        var simpleEntries = new (string Text, int PageIndex)[]
        {
            ("⌂  ACCUEIL", SimpleHomePageIndex),
            ("⇅  MARCHÉS", MarketsPageIndex),
            ("◆  CONSEIL IA", AdvicePageIndex),
            ("☷  MES POSITIONS", 7),
            ("📰  ACTUALITÉ", NewsPageIndex),
            ("?  AIDE", 12),
            // Le reste, sous « Pour aller plus loin ».
            ("▥  TOP 15", Top15CardsPageIndex),
            ("⚡  MODE RAPIDE", QuickTradePageIndex),
            ("▲  ÉQUIPE IA", TeamPageIndex),
            ("◎  MONITEUR IA", MonitorPageIndex),
            ("▦  COMPTES", AccountsPageIndex),
            ("⚙  PARAMÈTRES", 11)
        };
#endif
        foreach (var entry in simpleEntries)
        {
            if (entry.PageIndex == firstMoreEntry)
            {
                _simpleMoreLabel = new Label
                {
#if NEWUI
                    Text = "☰  PLUS",
#else
                    Text = "PLUS D'OUTILS",
#endif
                    AutoSize = false,
                    Width = 160,
                    Height = 34,
                    ForeColor = Muted,
                    Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold),
                    TextAlign = ContentAlignment.BottomLeft,
                    Margin = new Padding(14, 10, 0, 4)
                };
                menu.Controls.Add(_simpleMoreLabel);
            }
            var button = CreateNavButton(entry.Text, entry.PageIndex == SimpleHomePageIndex);
            button.Tag = entry.PageIndex;
            button.Click += (_, _) => NavigateSidebar(entry.PageIndex);
            _simpleNavButtons.Add(button);
            menu.Controls.Add(button);
        }
        foreach (var entry in entries)
        {
            var button = CreateNavButton(entry.Text, false);
            button.Tag = entry.PageIndex;
            button.Click += (_, _) => NavigateSidebar(entry.PageIndex);
            _navButtons.Add(button);
            menu.Controls.Add(button);
        }
        // Mode expert (ancien écran GoldenEye24) : ouvert depuis Paramètres, retour par ce bouton.
        _interfaceModeToggle = CreateNavButton("◂  Retour à Trader IA", false);
        _interfaceModeToggle.Visible = false;
        _interfaceModeToggle.ForeColor = Muted;
        _interfaceModeToggle.Margin = new Padding(0, 14, 0, 4);
        _interfaceModeToggle.Click += (_, _) =>
        {
            ApplyInterfaceMode(!_advancedInterface);
            ShowPage(_advancedInterface ? 0 : SimpleHomePageIndex);
        };
        menu.Controls.Add(_interfaceModeToggle);

        side.Controls.Add(logo, 0, 0);
        side.Controls.Add(menu, 0, 1);
        side.Controls.Add(BuildSidebarFooter(), 0, 2);
        return side;
    }

    private Control BuildSidebarFooter()
    {
        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            Padding = new Padding(12)
        };
        footer.Controls.Add(_sidebarFooter);
        return footer;
    }

    private Button CreateNavButton(string text, bool selected)
    {
        var button = new Button
        {
            Text = text,
            Width = 174,
            Height = 40,
            Margin = new Padding(0, 0, 0, 4),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 0, 0),
            FlatStyle = FlatStyle.Flat,
            BackColor = selected ? Color.FromArgb(35, 32, 21) : SidebarColor,
            ForeColor = selected ? Gold : Foreground,
            Font = new Font("Segoe UI", 8.5f),
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = selected ? 1 : 0;
        button.FlatAppearance.BorderColor = selected ? Color.FromArgb(100, 78, 31) : SidebarColor;
        return button;
    }

    private void NavigateSidebar(int index)
    {
        if (index < 0 || index >= PageTitles.Length) return;
        // Interface Trader IA : les anciens écrans GoldenEye24 ne sont plus accessibles.
        index = index switch
        {
            0 or 4 or 5 or 6 or 8 or 9 or 10 => SimpleHomePageIndex,
            1 or 2 => Top15CardsPageIndex,
            _ => index
        };
        ShowPage(index);
    }

    private void ShowPage(int index)
    {
        if (_pageHost is null) return;
        _currentPageIndex = index;
        _pageTitle.Text = PageTitles[index];
        _pageSubtitle.Text = PageSubtitles[index];
#if NEWUI
        if (index == SimpleHomePageIndex)
            _pageSubtitle.Text = "Ton argent, tes portefeuilles, tes positions, puis l'avis des IA";
        else if (index == AccountsPageIndex)
            _pageTitle.Text = "PORTEFEUILLES";
#endif
        UpdateNavigationStyles(index);

        _pageHost.SuspendLayout();
        _pageHost.Controls.Clear();
        void FixRows(Control parent)
        {
            // Tableau d'une seule ligne sans hauteur donnée : la ligne prenait la hauteur « naturelle » des boutons
            // (plus grande à 125 %) et débordait de sa place → bas de page rogné. Elle prend maintenant la place donnée.
            foreach (Control child in parent.Controls)
            {
                if (child is TableLayoutPanel table && table.Dock == DockStyle.Fill && table.RowStyles.Count == 0 && table.RowCount <= 1 &&
                    table.Controls.Count <= Math.Max(1, table.ColumnCount) &&
                    table.Controls.Cast<Control>().All(control => table.GetRow(control) <= 0))
                {
                    table.RowCount = 1;
                    table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                }
                if (child.HasChildren) FixRows(child);
            }
        }
        Control page;
        try
        {
            page = index switch
            {
                0 => BuildCommandCenterPage(),
                1 => BuildTop15Page(),
                2 => BuildCandidatesPage(),
                3 => BuildAlertCardsPage(),
                4 => BuildJournalPage(),
                5 => BuildAnalysisPage(),
                6 => BuildSimulationPage(),
                7 => BuildPositionCardsPage(),
                8 => BuildSourcesPanel(),
                9 => BuildEvaluationPage(),
                10 => BuildTrainingPage(),
                11 => BuildTraderSettingsPage(),
#if NEWUI
                SimpleHomePageIndex => BuildPortfolioHomePage(),
#else
                SimpleHomePageIndex => BuildSimpleHomePage(),
#endif
                MarketsPageIndex => BuildMarketsPage(),
                QuickTradePageIndex => BuildQuickTradePage(),
                MonitorPageIndex => BuildMonitorPage(),
                AccountsPageIndex => BuildAccountsPage(),
                AdvicePageIndex => BuildAdvicePage(),
                Top15CardsPageIndex => BuildTop15CardsPage(),
                NewsPageIndex => BuildNewsPage(),
                TeamPageIndex => BuildTeamPage(),
                _ => BuildHelpPage()
            };
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, $"Ouverture de la page {PageTitles[index]}");
            _status.Text = $"La page {PageTitles[index]} n’a pas pu être ouverte : {exception.Message}";
            page = TextPanel(
                "Cette page a rencontré une erreur contrôlée. Le reste de Trader IA reste disponible.\n\n" +
                "Détail : " + exception.Message);
        }
        page.Dock = DockStyle.Fill;
        FixRows(page);
        _pageHost.Controls.Add(page);
        _pageHost.ResumeLayout(true);
        UpdateFeaturePanels();
        // Textes entiers : police réduite plutôt que « … ».
        TextFit.AttachAll(this);
    }

    private void ApplyInterfaceMode(bool advanced)
    {
        _advancedInterface = advanced;
        foreach (var button in _simpleNavButtons) button.Visible = !advanced;
        if (_simpleMoreLabel is not null) _simpleMoreLabel.Visible = !advanced;
        foreach (var button in _navButtons) button.Visible = advanced;
        if (_interfaceModeToggle is not null)
        {
            _interfaceModeToggle.Text = "◂  Retour à Trader IA";
            _interfaceModeToggle.Visible = advanced;
        }
    }

    private void UpdateNavigationStyles(int selectedIndex)
    {
        foreach (var button in _navButtons.Concat(_simpleNavButtons))
        {
            var selected = button.Tag is int pageIndex && pageIndex == selectedIndex;
            button.BackColor = selected ? Color.FromArgb(35, 32, 21) : SidebarColor;
            button.ForeColor = selected ? Gold : Foreground;
            button.FlatAppearance.BorderSize = selected ? 1 : 0;
            button.FlatAppearance.BorderColor = selected ? Color.FromArgb(100, 78, 31) : SidebarColor;
        }
    }

    private Control BuildSimpleHomePage()
    {
        // Sans barre de défilement : la ligne d'état prend la place qui reste, le reste a une hauteur fixe.
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            BackColor = Background,
            Padding = new Padding(0, 0, 0, 0)
        };
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, _guideSeen ? 0 : 112));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 140));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 196));
        if (!_guideSeen) body.Controls.Add(BuildWelcomeGuide(), 0, 0);
        body.Controls.Add(BuildWhatToDoCard(), 0, 1);

        var metrics = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = Background };
        for (var index = 0; index < 3; index++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        metrics.Controls.Add(CreateMetric("capital", "MON ARGENT FICTIF", FormatMoney(_portfolio.TotalValue), Gold), 0, 0);
        metrics.Controls.Add(CreateMetric("session", "GAIN / PERTE", FormatProfitLoss(_portfolio.TotalProfitLoss), _portfolio.TotalProfitLoss < 0 ? Negative : Positive), 1, 0);
        metrics.Controls.Add(CreateMetric("positions", "MES POSITIONS • CELLES DES AGENTS", PositionsMetric, Foreground), 2, 0);
        body.Controls.Add(metrics, 0, 2);

        var statusCard = CreateCard();
        statusCard.Margin = new Padding(0, 6, 12, 6);
        statusCard.Controls.Add(_simpleHomeStatus);
        body.Controls.Add(statusCard, 0, 3);

        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, BackColor = Background, Padding = new Padding(0, 4, 12, 4) };
        for (var index = 0; index < 4; index++) actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        _simplePilotButton = CreateLargeActionButton("", "", true);
        _simplePilotButton.Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold);
        _simplePilotButton.Click += (_, _) =>
        {
            ToggleAutoTraining();
            UpdateSimpleHome();
        };
        var analyse = CreateLargeActionButton("ACTUALISER", "Relancer l'étude des marchés");
        analyse.Click += async (_, _) => await AnalyseAsync();
        var buy = CreateLargeActionButton("ACHETER LE MIEUX CLASSÉ", "Argent fictif, montant conseillé");
        buy.Click += async (_, _) => await BuyCurrentPriorityAsync();
        var emergency = CreateLargeActionButton("ARRÊT D’URGENCE", "Plus aucune nouvelle entrée");
        emergency.BackColor = Color.FromArgb(104, 34, 43);
        emergency.ForeColor = Color.White;
        emergency.Click += (_, _) => EmergencyStop();
        actions.Controls.Add(_simplePilotButton, 0, 0);
        actions.Controls.Add(analyse, 1, 0);
        actions.Controls.Add(buy, 2, 0);
        actions.Controls.Add(emergency, 3, 0);
        body.Controls.Add(actions, 0, 4);

        body.Controls.Add(BuildHomeCandidateStrip(), 0, 5);
        UpdateSimpleHome();
        return body;
    }

    private void UpdateSimpleHome()
    {
#if NEWUI
        UpdatePortfolioHome();
#else
        if (_simplePilotButton is not null)
        {
            _simplePilotButton.Text = _autoTrainingEnabled
                ? "■  ARRÊTER LE PILOTE\nLe robot ne prendra plus de position"
                : "▶  DÉMARRER LE PILOTE\nAchats et ventes automatiques en argent fictif";
            _simplePilotButton.Enabled = !_emergencyActive;
        }

        var pilot = _emergencyActive
            ? "⛔  Arrêt d’urgence actif : aucune nouvelle entrée."
            : _paused
                ? "⏸  En pause : les positions restent surveillées, aucune nouvelle entrée."
                : _autoTrainingEnabled
                    ? "●  Pilote automatique en marche (argent fictif) : il achète ce qui monte et revend dès que ça baisse."
                    : "○  Pilote automatique à l’arrêt. Vous décidez vous-même, toujours en argent fictif.";
        var prices = _lastQuoteRefresh == default
            ? "Cours Coinbase en euros : en attente de la première mise à jour."
            : $"Cours Coinbase en euros : à jour à {_lastQuoteRefresh.ToLocalTime():HH:mm:ss}.";
        var costs = _portfolio.Costs;
        var fees = _feeAwareEnabled.Checked ? costs.MakerEntryRoundTripRate : costs.RoundTripRate;
        _simpleHomeStatus.Text =
            // 5 lignes : pilote, agents, marché le plus proche d'un déclenchement, analyste IA, cours et frais.
            pilot + "\n" + string.Join("\n", AgentHomeLine().Split('\n').Select(line => line.Trim()).Take(3)) + "\n" +
            prices.TrimEnd('.') + $" • frais simulés ≈ {fees:P1} l'aller-retour • argent fictif.";
        UpdateWhatToDo();
        _simpleHomeStatus.ForeColor = _emergencyActive ? Negative : Foreground;
#endif
    }

    private Control BuildCommandCenterPage()
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Background };
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 1136,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = Background,
            Padding = new Padding(0, 0, 0, 8)
        };
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 116));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 300));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 180));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 270));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 270));
        body.Controls.Add(BuildCommandCenterMetrics(), 0, 0);

        var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Background, Padding = new Padding(0, 5, 0, 5) };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
        main.Controls.Add(CardWithTitle("ACTIONS PRINCIPALES", "Toutes les commandes importantes au même endroit", BuildQuickActions()), 0, 0);
        main.Controls.Add(CardWithTitle("PRIORITÉ ACTUELLE", "Décision rapide et contrôlée", BuildPriorityPanel()), 1, 0);
        body.Controls.Add(main, 0, 1);

        body.Controls.Add(BuildHomeCandidateStrip(), 0, 2);

        var summaries = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = Background };
        summaries.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
        summaries.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        summaries.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        summaries.Controls.Add(SummaryCard("POSITIONS & RÉSULTAT", "Portefeuille fictif", _homePositionsSummary, "Ouvrir les positions", 7), 0, 0);
        summaries.Controls.Add(SummaryCard("ALERTES PRIORITAIRES", "Ce qui demande votre attention", _homeAlertsSummary, "Gérer les alertes", 3), 1, 0);
        summaries.Controls.Add(SummaryCard("SANTÉ & SÉCURITÉ", "Sources, fraîcheur et protections", _homeSafetySummary, "Voir les sources", 8), 2, 0);
        body.Controls.Add(summaries, 0, 3);

        var evidence = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Background, Padding = new Padding(0, 10, 0, 0) };
        evidence.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        evidence.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        evidence.Controls.Add(CardWithTitle(
            "COINBASE / REVOLUT X / BITVAVO",
            "Cours normalisés de la priorité actuelle ; aucune plateforme n’est remplacée par une estimation",
            _mirrorComparisonChart), 0, 0);
        var controls = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Background };
        controls.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        controls.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        controls.Controls.Add(CardWithTitle(
            "QUI PREND LES BONNES DÉCISIONS ?",
            "Performance nette séparée après frais",
            _decisionPerformanceSummary), 0, 0);
        controls.Controls.Add(CardWithTitle(
            "ROTATIONS SOUS CONTRÔLE",
            "Plafond, coût et comparaison avec la conservation",
            BuildRotationGovernancePanel()), 0, 1);
        evidence.Controls.Add(controls, 1, 0);
        body.Controls.Add(evidence, 0, 4);
        scroll.Controls.Add(body);
        UpdateHomeSummaries();
        return scroll;
    }

    private Control BuildCommandCenterMetrics()
    {
        _metricValues.Clear();
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, BackColor = Background };
        for (var index = 0; index < 5; index++) row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        row.Controls.Add(CreateMetric("sources", "SOURCES ACTIVES", "0 / 12", Positive), 0, 0);
        row.Controls.Add(CreateMetric("analyses", "MARCHÉS € ANALYSÉS", AnalysedMetric, Accent), 1, 0);
        row.Controls.Add(CreateMetric("positions", "POSITIONS PILOTE • IA", PositionsMetric, Foreground), 2, 0);
        row.Controls.Add(CreateMetric("rotations", "ROTATIONS / JOUR", "0 / 3", Warning), 3, 0);
        row.Controls.Add(CreateMetric("session", "RÉSULTAT PILOTE", "0,00 €", Positive), 4, 0);
        return row;
    }

    private Control BuildRotationGovernancePanel()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor };
        _cancelRotation.Dock = DockStyle.Right;
        _cancelRotation.Width = 150;
        _cancelRotation.Enabled = false;
        _cancelRotation.Click += (_, _) => CancelRotationFromDashboard();
        _rotationGovernanceSummary.Dock = DockStyle.Fill;
        _rotationCountdown.Dock = DockStyle.Bottom;
        _rotationCountdown.Height = 28;
        _rotationCountdown.ForeColor = Warning;
        panel.Controls.Add(_rotationGovernanceSummary);
        panel.Controls.Add(_rotationCountdown);
        panel.Controls.Add(_cancelRotation);
        return panel;
    }

    private Control CreateMetric(string key, string title, string value, Color color)
    {
        var card = CreateCard();
        card.Margin = new Padding(0, 0, 12, 0);
        card.Padding = new Padding(18, 14, 12, 10);
        var caption = new Label { Text = title, Dock = DockStyle.Top, Height = 26, ForeColor = Muted, Font = new Font("Segoe UI Semibold", 8, FontStyle.Bold) };
        var number = new Label { Text = value, Dock = DockStyle.Fill, ForeColor = color, Font = new Font("Segoe UI Semibold", 23, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        _metricValues[key] = number;
        card.Controls.Add(number);
        card.Controls.Add(caption);
        return card;
    }

    private Control BuildHomeCandidateStrip()
    {
        _homeCandidateCards.Clear();
        var strip = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 1,
            BackColor = PanelColor,
            Padding = new Padding(12, 8, 12, 10)
        };
        for (var index = 0; index < 5; index++)
        {
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
            var card = new Label
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(5),
                Padding = new Padding(12, 8, 8, 6),
                BackColor = PanelColor2,
                ForeColor = Muted,
                Font = new Font("Segoe UI Semibold", 9),
                Text = $"PLACE {index + 1}\nEn attente d’analyse",
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            _homeCandidateCards.Add(card);
            strip.Controls.Add(card, index, 0);
        }
        return CardWithTitle(
            "LES 5 MARCHÉS LES PLUS INTÉRESSANTS EN CE MOMENT",
            "Achetables en euros d'abord. « Prêt à acheter » = tous les contrôles sont réussis (argent fictif).",
            strip);
    }

    private Control BuildQuickActions()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = PanelColor, Padding = new Padding(16) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (var index = 0; index < 2; index++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        var analyse = CreateLargeActionButton("LANCER L’ANALYSE", "250 marchés maximum", true);
        analyse.Click += async (_, _) => await AnalyseAsync();
        var simulation = CreateLargeActionButton("MODES DE SIMULATION", "IA autonome ou IA + humain");
        simulation.Click += (_, _) => NavigateSidebar(6);
        var alerts = CreateLargeActionButton("CRÉER UNE ALERTE", "Hausse ou baisse");
        alerts.Click += (_, _) => NavigateSidebar(3);
        var emergency = CreateLargeActionButton("ARRÊT D’URGENCE", "Bloquer toute nouvelle entrée");
        emergency.BackColor = Color.FromArgb(104, 34, 43);
        emergency.ForeColor = Color.White;
        emergency.Click += (_, _) => EmergencyStop();

        grid.Controls.Add(analyse, 0, 0);
        grid.Controls.Add(simulation, 1, 0);
        grid.Controls.Add(alerts, 0, 1);
        grid.Controls.Add(emergency, 1, 1);
        return grid;
    }

    private static Button CreateLargeActionButton(string title, string subtitle, bool primary = false)
    {
        var button = new Button
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(7),
            Text = title + "\n" + subtitle,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(16, 5, 8, 5),
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : PanelColor2,
            ForeColor = primary ? Background : Foreground,
            Font = new Font("Segoe UI Semibold", 9, FontStyle.Bold),
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        return button;
    }

    private Control BuildPriorityPanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = PanelColor, Padding = new Padding(12) };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        _priorityTitle.Dock = DockStyle.Fill;
        _priorityDetails.Dock = DockStyle.Fill;
        panel.Controls.Add(_priorityTitle, 0, 0);
        panel.Controls.Add(_majorReferences, 0, 1);
        panel.Controls.Add(_priorityDetails, 0, 2);
        var navigation = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = PanelColor };
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _previous.Dock = DockStyle.Fill; _previous.AutoSize = false;
        _next.Dock = DockStyle.Fill; _next.AutoSize = false;
        navigation.Controls.Add(_previous, 0, 0);
        navigation.Controls.Add(_next, 1, 0);
        panel.Controls.Add(navigation, 0, 3);
        _buy.Dock = DockStyle.Fill; _buy.AutoSize = false;
        panel.Controls.Add(_buy, 0, 4);
        return panel;
    }

    private Control SummaryCard(string title, string subtitle, Label summary, string buttonText, int pageIndex)
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor };
        var button = CreateButton(buttonText);
        button.Dock = DockStyle.Bottom;
        button.AutoSize = false;
        button.Height = 42;
        button.Click += (_, _) => NavigateSidebar(pageIndex);
        panel.Controls.Add(summary);
        panel.Controls.Add(button);
        return CardWithTitle(title, subtitle, panel);
    }

    private Control BuildTop15Page()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Background };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 105));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        page.Controls.Add(BuildActionToolbar(_previous, _next, _buy,
            CreateAsyncNavigateButton("Actualiser le Top 15", AnalyseAsync)), 0, 0);
        var priority = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor, Padding = new Padding(16, 8, 16, 8) };
        priority.Controls.Add(_priorityDetails);
        priority.Controls.Add(_priorityTitle);
        _priorityTitle.Dock = DockStyle.Top; _priorityTitle.Height = 46;
        page.Controls.Add(priority, 0, 1);
        page.Controls.Add(CardWithTitle("CLASSEMENT COMPLET", "Double-cliquez sur une crypto pour ses données et son graphique", _topGrid), 0, 2);
        page.Controls.Add(CardWithTitle("POURQUOI CE CLASSEMENT ?", "Critères appliqués à la priorité sélectionnée", _whyDecision), 0, 3);
        return page;
    }

    private Control BuildCandidatesPage()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Background };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 230));
        page.Controls.Add(BuildActionToolbar(CreateAsyncNavigateButton("Relancer l’analyse", AnalyseAsync), CreateNavigateButton("Voir le Top 15", () => NavigateSidebar(1))), 0, 0);
        page.Controls.Add(_candidateAuditSummary, 0, 1);
        page.Controls.Add(CardWithTitle("TOUTES LES CRYPTOS ANALYSÉES", "Triées par score ; double-cliquez pour ouvrir la fiche marché", _universeGrid), 0, 2);
        page.Controls.Add(CardWithTitle("5 PRIORITÉS SUIVIES", "Validé, prudent ou observation — aucune ligne vide après analyse", _selectedGrid), 0, 3);
        return page;
    }

    private Control BuildJournalPage()
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = Background };
        var clear = CreateButton("Effacer l’affichage");
        clear.Click += (_, _) => _journalBox.Clear();
        var copy = CreateButton("Copier le journal");
        copy.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_journalBox.Text)) Clipboard.SetText(_journalBox.Text);
            _status.Text = "Journal copié dans le presse-papiers.";
        };
        page.Controls.Add(CardWithTitle("HISTORIQUE DE LA SESSION", "Messages réels du programme, du plus ancien au plus récent", _journalBox));
        page.Controls.Add(BuildActionToolbar(clear, copy));
        return page;
    }

    private Control BuildAnalysisPage()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Background };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 170));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var toolbar = BuildActionToolbar(
            ToolbarLabel("Durée d’une bougie :"), _timeframe,
            ToolbarLabel("Bougies (points d’historique) :"), _candleCount,
            ToolbarLabel("Marchés :"), _scanProducts,
            _analyse, _stop);
        page.Controls.Add(toolbar, 0, 0);
        page.Controls.Add(CardWithTitle("DÉCISION PRIORITAIRE", "Le résultat est expliqué, jamais garanti", BuildPriorityExplanation()), 0, 1);
        page.Controls.Add(CardWithTitle("RÉSULTATS DE L’ANALYSE", "Tous les marchés scannés ; double-cliquez pour les données et le graphique", _universeGrid), 0, 2);
        return page;
    }

    private Control BuildPriorityExplanation()
    {
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = PanelColor };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
        var left = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor, Padding = new Padding(12) };
        left.Controls.Add(_priorityDetails);
        left.Controls.Add(_priorityTitle);
        _priorityTitle.Dock = DockStyle.Top; _priorityTitle.Height = 42;
        split.Controls.Add(left, 0, 0);
        split.Controls.Add(_whyDecision, 1, 0);
        return split;
    }

    private Control BuildSimulationPage()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Background };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 138));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var simulationToolbar = (FlowLayoutPanel)BuildActionToolbar(
            ToolbarLabel("Mode :"), _operatingMode,
            _autoTraining, _pause, _buy, _sell,
            CreateNavigateButton("Détails de la position", OpenSelectedPositionDetails),
            CreateAsyncNavigateButton("Analyser maintenant", AnalyseAsync));
        simulationToolbar.Height = 104;
        simulationToolbar.WrapContents = true;
        simulationToolbar.AutoScroll = false;
        page.Controls.Add(simulationToolbar, 0, 0);
        page.Controls.Add(CardWithTitle("ÉTAT DE L’IA", "Simulation uniquement ; apprentissage validé avant adoption", _trainingLog), 0, 1);
        page.Controls.Add(_portfolioSummary, 0, 2);
        page.Controls.Add(CardWithTitle("POSITIONS FICTIVES", "Santé IA, protections et évolution au double-clic", _portfolioGrid), 0, 3);
        return page;
    }

    private Control BuildPositionsPage()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Background };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var reset = CreateButton("Réinitialiser la simulation…");
        reset.Click += (_, _) => ResetPortfolioWithConfirmation();
        page.Controls.Add(BuildActionToolbar(
            _sell,
            CreateNavigateButton("Détails / graphique", OpenSelectedPositionDetails),
            CreateNavigateButton("Ouvrir une simulation", () => NavigateSidebar(6)),
            reset), 0, 0);
        page.Controls.Add(_portfolioSummary, 0, 1);
        page.Controls.Add(CardWithTitle("PORTEFEUILLE FICTIF", "Double-cliquez sur une position pour l’analyse et le graphique", _portfolioGrid), 0, 2);
        return page;
    }

    private Control BuildEvaluationPage()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Background };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 145));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(BuildActionToolbar(
            ToolbarLabel("Mode :"), _operatingMode,
            _autoTraining, _pause,
            CreateAsyncNavigateButton("Analyser maintenant", AnalyseAsync)), 0, 0);
        page.Controls.Add(CardWithTitle("EXPLICATION DE LA DÉCISION", "Tendance, RSI, liquidité, risque et qualité", _whyDecision), 0, 1);
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Background };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        split.Controls.Add(CardWithTitle("CANDIDATS RETENUS", "Sélection issue du moteur commun", _selectedGrid), 0, 0);
        split.Controls.Add(CardWithTitle("APPRENTISSAGE", "Dernière action automatique", _trainingLog), 1, 0);
        page.Controls.Add(split, 0, 2);
        return page;
    }

    private Control BuildTrainingPage()
    {
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Background
        };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 38));

        var metrics = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            BackColor = Background,
            Padding = new Padding(0, 0, 0, 10)
        };
        for (var index = 0; index < 5; index++)
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        metrics.Controls.Add(TrainingMetricCard("VERSION ACTIVE", _trainingVersionValue, Positive), 0, 0);
        metrics.Controls.Add(TrainingMetricCard("EN ATTENTE (15 MIN)", _trainingPendingValue, Warning), 1, 0);
        metrics.Controls.Add(TrainingMetricCard("RÉSOLUES", _trainingResolvedValue, Foreground), 2, 0);
        metrics.Controls.Add(TrainingMetricCard("PROCHAINE ÉVALUATION", _trainingProgressValue, Accent), 3, 0);
        metrics.Controls.Add(TrainingMetricCard("ERREUR BRIER", _trainingBrierValue, Foreground), 4, 0);
        page.Controls.Add(metrics, 0, 0);
        page.Controls.Add(CardWithTitle(
            "ÉVOLUTION MESURÉE",
            "Expériences arrivées à échéance et erreur hors entraînement — aucune progression simulée",
            _trainingChart), 0, 1);
        page.Controls.Add(CardWithTitle(
            "CE QUE FAIT L’IA",
            "État détaillé, conditions d’adoption et raison d’une éventuelle absence de progrès",
            _trainingLog), 0, 2);
        return page;
    }

    private Control TrainingMetricCard(string title, Label value, Color color)
    {
        var card = CreateCard();
        card.Margin = new Padding(0, 0, 10, 0);
        card.Padding = new Padding(14, 10, 10, 8);
        var caption = new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            Height = 24,
            ForeColor = Muted,
            Font = new Font("Segoe UI Semibold", 8, FontStyle.Bold),
            AutoEllipsis = true
        };
        value.ForeColor = color;
        card.Controls.Add(value);
        card.Controls.Add(caption);
        return card;
    }

    private Control BuildSettingsPage()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Background };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 48));

        var analysisSettings = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(18), BackColor = PanelColor };
        analysisSettings.Controls.Add(SettingRow("Durée d’une bougie", _timeframe));
        analysisSettings.Controls.Add(SettingRow("Bougies (points d’historique)", _candleCount));
        analysisSettings.Controls.Add(SettingRow("Marchés à analyser", _scanProducts));
        analysisSettings.Controls.Add(SettingRow("Montant conseillé (€)", _recommendedOrderAmount));
        analysisSettings.Controls.Add(SettingRow("Stop de protection (%)", _stopLossPercent));
        analysisSettings.Controls.Add(SettingRow("Objectif (%)", _takeProfitPercent));
        analysisSettings.Controls.Add(SettingRow("Rotations maximales / jour", _maximumDailyRotations));
        analysisSettings.Controls.Add(SettingRow("Coût maximal des rotations (€)", _maximumDailyRotationCost));
        analysisSettings.Controls.Add(SettingRow("Corrélation maximale (%)", _maximumCorrelationPercent));
        analysisSettings.Controls.Add(SettingRow("Confirmation d’une rotation (s)", _rotationConfirmationSeconds));
        analysisSettings.Controls.Add(_feeAwareEnabled);
        analysisSettings.Controls.Add(_continuousRotationEnabled);
        analysisSettings.Controls.Add(new Label
        {
            AutoSize = false,
            Width = 700,
            Height = 42,
            ForeColor = Muted,
            Text = "Le premier recul déclenche un contrôle immédiat. Le Bouclier Sentinelle n’autorise la rotation que si le remplaçant surpasse le bruit, le spread et les frais estimés."
        });
        analysisSettings.Controls.Add(_androidCompanionEnabled);
        analysisSettings.Controls.Add(_companionStatus);
        var defaults = CreateButton("Rétablir les réglages conseillés");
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
            _status.Text = "Réglages d’analyse conseillés restaurés.";
        };
        analysisSettings.Controls.Add(defaults);
        page.Controls.Add(CardWithTitle("ANALYSE", "Réglages appliqués au prochain scan", analysisSettings), 0, 0);

        var safety = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor, Padding = new Padding(18) };
        var clearEmergency = CreateButton("Lever l’arrêt d’urgence…");
        clearEmergency.Dock = DockStyle.Bottom; clearEmergency.AutoSize = false; clearEmergency.Height = 42;
        clearEmergency.Click += (_, _) => ClearEmergencyWithConfirmation();
        safety.Controls.Add(_securityDetails);
        safety.Controls.Add(clearEmergency);
        page.Controls.Add(CardWithTitle("SÉCURITÉ", "Le mode réel reste verrouillé", safety), 1, 0);

        page.Controls.Add(CardWithTitle("AFFICHAGE", "Raccourcis disponibles", TextPanel("F11 : activer ou quitter le plein écran\nÉchap : quitter le plein écran\n\nLe thème sombre est fixe dans cette édition afin de conserver une lisibilité stable.")), 0, 1);
        page.Controls.Add(CardWithTitle("DONNÉES", "Comportement et planification", TextPanel("Radar quotidien : 06:45 (heure Windows).\nLes achats fictifs sont bloqués si le cours direct est trop ancien, si le spread est excessif ou si les miroirs se contredisent.\nPortefeuille, alertes et paramètres sont sauvegardés localement.\nAucune clé privée ni fonction de retrait n’est incluse.")), 1, 1);
        return page;
    }

    private Control BuildHelpPage()
    {
        var help = new Label
        {
            Dock = DockStyle.Fill,
            BackColor = PanelColor,
            ForeColor = Foreground,
            Padding = new Padding(30),
            Font = new Font("Segoe UI", 11),
            Text =
                PlainHelpText
        };
        var host = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = PanelColor };
        host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        host.Controls.Add(help, 0, 0);
        var guide = CreateButton("Revoir le guide de démarrage", true);
        guide.Height = 40;
        guide.Click += (_, _) => ShowWelcomeGuideAgain();
        host.Controls.Add(RightButtons(guide), 0, 1);
        return CardWithTitle("MODE D’EMPLOI", "Trader IA expliqué simplement", host);
    }

    private Control BuildActionToolbar(params Control[] controls)
    {
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 66,
            Padding = new Padding(10),
            WrapContents = false,
            AutoScroll = true,
            BackColor = PanelColor
        };
        foreach (var control in controls)
        {
            control.Dock = DockStyle.None;
            if (control is Button button)
            {
                button.AutoSize = true;
                button.Height = 34;
            }
        }
        toolbar.Controls.AddRange(controls);
        return toolbar;
    }

    private Button CreateNavigateButton(string text, Action action)
    {
        var button = CreateButton(text);
        button.Click += (_, _) => action();
        return button;
    }

    private Button CreateAsyncNavigateButton(string text, Func<Task> action)
    {
        var button = CreateButton(text);
        button.Click += async (_, _) => await action();
        return button;
    }

    private Control SettingRow(string label, Control editor)
    {
        var row = new TableLayoutPanel { Width = 380, Height = 48, ColumnCount = 2, BackColor = PanelColor };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        row.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Foreground }, 0, 0);
        editor.Dock = DockStyle.Fill;
        row.Controls.Add(editor, 1, 0);
        return row;
    }

    private Control CardWithTitle(string title, string subtitle, Control content)
    {
        var card = CreateCard();
        card.Margin = new Padding(0, 0, 12, 10);
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 64,
            BackColor = PanelColor,
            Padding = new Padding(16, 7, 10, 3),
            ColumnCount = 1,
            RowCount = 2
        };
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
        header.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            ForeColor = Gold,
            Font = new Font("Segoe UI Semibold", 9, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        }, 0, 0);
        header.Controls.Add(new Label
        {
            Text = subtitle,
            Dock = DockStyle.Fill,
            ForeColor = Muted,
            Font = new Font("Segoe UI", 8),
            TextAlign = ContentAlignment.TopLeft,
            AutoEllipsis = true
        }, 0, 1);
        content.Dock = DockStyle.Fill;
        card.Controls.Add(content);
        card.Controls.Add(header);
        return card;
    }

    private static Panel CreateCard() => new() { Dock = DockStyle.Fill, BackColor = PanelColor, BorderStyle = BorderStyle.FixedSingle };

    private Control TextPanel(string text) => new Label
    {
        Text = text,
        Dock = DockStyle.Fill,
        Padding = new Padding(18),
        ForeColor = Foreground,
        BackColor = PanelColor,
        Font = new Font("Segoe UI", 10),
            AutoEllipsis = false
    };

    private void SetMetric(string key, string value, Color? color = null)
    {
        if (!_metricValues.TryGetValue(key, out var label)) return;
        label.Text = value;
        if (color is { } foreground) label.ForeColor = foreground;
    }

    private void RefreshHeaderClock()
    {
        _clockLabel.Text = $"Uptime : {(DateTimeOffset.Now - _startedAt):hh\\:mm\\:ss}";
        RefreshTopBarStatus();
    }

    private void AppendJournal(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (message.StartsWith("Analyse de ", StringComparison.OrdinalIgnoreCase) && _progress.Value % 25 != 0) return;
        _journalBox.AppendText($"{DateTime.Now:HH:mm:ss}  {message}{Environment.NewLine}");
        if (_journalBox.Lines.Length > 1200)
        {
            var kept = _journalBox.Lines.Skip(_journalBox.Lines.Length - 900).ToArray();
            _journalBox.Lines = kept;
        }
        _journalBox.SelectionStart = _journalBox.TextLength;
        _journalBox.ScrollToCaret();
    }

    private void ConfigureColumns()
    {
        _selectedGrid.RowTemplate.Height = 24;
        _selectedGrid.ColumnHeadersHeight = 26;
        foreach (var grid in new[] { _topGrid, _universeGrid, _selectedGrid })
        {
            AddColumn(grid, "rank", "#", 28, 25); AddColumn(grid, "product", "ACTIF", 70, 60); AddColumn(grid, "price", "PRIX", 70, 60);
            AddColumn(grid, "decision", "DÉCISION", 90, 85); AddColumn(grid, "candidate", "STATUT", 68, 62); AddColumn(grid, "reason", "MOTIF", 155, 135); AddColumn(grid, "signal", "SIGNAL", 64, 55); AddColumn(grid, "probability", "SCORE", 60, 55);
            AddColumn(grid, "confidence", "CONF.", 60, 55); AddColumn(grid, "change", "24H", 60, 55); AddColumn(grid, "regime", "RÉGIME", 65, 58);
            AddColumn(grid, "risk", "RISQUE", 58, 52); AddColumn(grid, "volume", "VOLUME", 78, 68); AddColumn(grid, "quality", "QUALITÉ", 62, 58); AddColumn(grid, "sources", "SOURCES", 65, 60);
        }
        AddColumn(_portfolioGrid, "product", "Crypto", 80, 75); AddColumn(_portfolioGrid, "health", "Santé IA", 120, 112); AddColumn(_portfolioGrid, "advice", "Action conseillée", 180, 155); AddColumn(_portfolioGrid, "positionSignal", "Signal", 75, 65); AddColumn(_portfolioGrid, "positionSources", "Quorum", 80, 70); AddColumn(_portfolioGrid, "quantity", "Quantité", 90, 82); AddColumn(_portfolioGrid, "entry", "Entrée", 78, 70); AddColumn(_portfolioGrid, "current", "Cours", 78, 70); AddColumn(_portfolioGrid, "value", "Valeur", 78, 70); AddColumn(_portfolioGrid, "pl", "Gain / Perte", 88, 80); AddColumn(_portfolioGrid, "plp", "G/P %", 70, 62); AddColumn(_portfolioGrid, "stop", "Stop", 78, 70); AddColumn(_portfolioGrid, "trailing", "Suiveur", 78, 70); AddColumn(_portfolioGrid, "target", "Objectif", 78, 70); AddColumn(_portfolioGrid, "holding", "Durée", 78, 70); AddColumn(_portfolioGrid, "quote", "Source / actualisé", 120, 108); AddColumn(_portfolioGrid, "opened", "Ouverte le", 110, 98);
        AddColumn(_alertsGrid, "alertProduct", "Crypto", 80, 65); AddColumn(_alertsGrid, "alertDirection", "Sens", 70, 60); AddColumn(_alertsGrid, "alertTarget", "Seuil", 90, 75); AddColumn(_alertsGrid, "alertCurrent", "Cours", 90, 75); AddColumn(_alertsGrid, "alertState", "État", 95, 80); AddColumn(_alertsGrid, "alertCreated", "Créée le", 105, 90); AddColumn(_alertsGrid, "alertOrigin", "Origine", 70, 60);
    }

    private static Button CreateButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            Height = 34,
            Margin = new Padding(5, 0, 0, 0),
            Padding = new Padding(9, 1, 9, 1),
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : PanelColor2,
            ForeColor = primary ? Background : Foreground,
            UseVisualStyleBackColor = false,
            Cursor = Cursors.Hand,
            Font = new Font("Segoe UI Semibold", 8.5f)
        };
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        return button;
    }

    private static Label ToolbarLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Padding = new Padding(8, 8, 0, 0),
        ForeColor = Muted
    };

    private static void AddColumn(DataGridView grid, string name, string header, float fillWeight, int minimumWidth) =>
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = name,
            HeaderText = header,
            FillWeight = fillWeight,
            MinimumWidth = minimumWidth,
            SortMode = DataGridViewColumnSortMode.Automatic
        });

    private static DataGridView CreateGrid()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            BackgroundColor = Background,
            BorderStyle = BorderStyle.None,
            GridColor = Border,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeight = 28,
            ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = PanelColor2,
                ForeColor = Foreground,
                SelectionBackColor = PanelColor2,
                Font = new Font("Segoe UI Semibold", 8, FontStyle.Bold)
            },
            DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = PanelColor,
                ForeColor = Foreground,
                SelectionBackColor = Color.FromArgb(27, 67, 89),
                SelectionForeColor = Color.White,
                Font = new Font("Segoe UI", 8.5f),
                Padding = new Padding(3)
            },
            AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Color.FromArgb(5, 20, 33),
                ForeColor = Foreground,
                SelectionBackColor = Color.FromArgb(27, 67, 89),
                SelectionForeColor = Color.White
            }
        };
        grid.RowTemplate.Height = 27;
        return grid;
    }
}
