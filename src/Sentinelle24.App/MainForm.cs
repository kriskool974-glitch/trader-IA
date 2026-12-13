using Sentinelle24.Core;

namespace Sentinelle24.App;

public sealed partial class MainForm : Form
{
    private static readonly Color Background = Color.FromArgb(3, 14, 25);
    private static readonly Color PanelColor = Color.FromArgb(7, 25, 40);
    private static readonly Color PanelColor2 = Color.FromArgb(12, 34, 52);
    private static readonly Color Foreground = Color.FromArgb(238, 241, 238);
    private static readonly Color Muted = Color.FromArgb(180, 190, 187);
    private static readonly Color Accent = Color.FromArgb(238, 171, 34);
    private static readonly Color Positive = Color.FromArgb(75, 210, 124);
    private static readonly Color Negative = Color.FromArgb(241, 90, 96);
    private static readonly Color Warning = Color.FromArgb(238, 184, 72);

    private readonly DataGridView _topGrid = CreateGrid();
    private readonly DataGridView _universeGrid = CreateGrid();
    private readonly DataGridView _selectedGrid = CreateGrid();
    private readonly DataGridView _portfolioGrid = CreateGrid();
    private readonly Label _status = new()
    {
        Dock = DockStyle.Bottom,
        Height = 34,
        Text = "Prêt. Lancez une analyse pour construire le Top 15.",
        Padding = new Padding(10, 7, 10, 0),
        BackColor = PanelColor,
        ForeColor = Foreground
    };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Bottom, Height = 16 };
    private readonly Button _analyse = CreateButton("Démarrer l'analyse", true);
    private readonly Button _stop = CreateButton("Arrêter");
    private readonly Button _fullscreen = CreateButton("Plein écran (F11)");
    private readonly Button _pause = CreateButton("⏸ Mettre en pause");
    private readonly Button _emergency = CreateButton("ARRÊT D'URGENCE");
    private readonly Button _autoTraining = CreateButton("Démarrer l’IA autonome", true);
    private readonly Button _buy = CreateButton("Acheter 20 € sur la priorité", true);
    private readonly Button _sell = CreateButton("Vendre la position sélectionnée");
    private readonly Button _previous = CreateButton("◀ Précédente");
    private readonly Button _next = CreateButton("Suivante ▶", true);
    private readonly ComboBox _timeframe = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 120,
        BackColor = PanelColor2,
        ForeColor = Foreground,
        FlatStyle = FlatStyle.Flat
    };
    private readonly NumericUpDown _candleCount = new()
    {
        Minimum = 100,
        Maximum = 300,
        Value = 200,
        Width = 70,
        BackColor = PanelColor2,
        ForeColor = Foreground
    };
    private readonly NumericUpDown _scanProducts = new()
    {
        Minimum = 15,
        Maximum = 250,
        Value = 250,
        Width = 70,
        BackColor = PanelColor2,
        ForeColor = Foreground
    };
    private readonly NumericUpDown _recommendedOrderAmount = new()
    {
        Minimum = 20,
        Maximum = 250,
        Value = 20,
        DecimalPlaces = 0,
        Increment = 5,
        Width = 90,
        BackColor = PanelColor2,
        ForeColor = Foreground
    };
    private readonly NumericUpDown _stopLossPercent = new()
    {
        Minimum = 0.5M,
        Maximum = 10,
        Value = 1.5M,
        DecimalPlaces = 1,
        Increment = 0.1M,
        Width = 90,
        BackColor = PanelColor2,
        ForeColor = Foreground
    };
    private readonly NumericUpDown _takeProfitPercent = new()
    {
        Minimum = 0.5M,
        Maximum = 25,
        Value = 4.5M,
        DecimalPlaces = 1,
        Increment = 0.1M,
        Width = 90,
        BackColor = PanelColor2,
        ForeColor = Foreground
    };
    private readonly NumericUpDown _maximumDailyRotations = new()
    {
        Minimum = 0,
        Maximum = 20,
        Value = 1,
        Width = 90,
        BackColor = PanelColor2,
        ForeColor = Foreground
    };
    private readonly NumericUpDown _maximumDailyRotationCost = new()
    {
        Minimum = 0,
        Maximum = 100,
        Value = 2,
        DecimalPlaces = 2,
        Increment = 0.25M,
        Width = 90,
        BackColor = PanelColor2,
        ForeColor = Foreground
    };
    private readonly NumericUpDown _maximumCorrelationPercent = new()
    {
        Minimum = 50,
        Maximum = 99,
        Value = 85,
        Width = 90,
        BackColor = PanelColor2,
        ForeColor = Foreground
    };
    private readonly NumericUpDown _rotationConfirmationSeconds = new()
    {
        Minimum = 5,
        Maximum = 60,
        Value = 15,
        Width = 90,
        BackColor = PanelColor2,
        ForeColor = Foreground
    };
    private readonly CheckBox _feeAwareEnabled = new()
    {
        AutoSize = false,
        Width = 370,
        Height = 44,
        Checked = true,
        Text = "Mode frais réduits : achats en ordre limite, détention 2 h minimum, entrée seulement si le gain dépasse les frais",
        ForeColor = Color.FromArgb(120, 220, 150),
        BackColor = PanelColor
    };
    private readonly CheckBox _continuousRotationEnabled = new()
    {
        AutoSize = false,
        Width = 370,
        Height = 44,
        Checked = false,
        Text = "Rotation intelligente : réagir au premier recul, après contrôle des coûts",
        ForeColor = Warning,
        BackColor = PanelColor
    };
    private readonly CheckBox _androidCompanionEnabled = new()
    {
        AutoSize = true,
        Text = "Activer le compagnon Android en lecture seule",
        ForeColor = Foreground,
        BackColor = PanelColor
    };
    private readonly Label _companionStatus = new()
    {
        AutoSize = false,
        Width = 700,
        Height = 48,
        ForeColor = Muted,
        Text = "Compagnon Android désactivé."
    };
    private readonly ComboBox _operatingMode = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 285,
        BackColor = PanelColor2,
        ForeColor = Foreground,
        FlatStyle = FlatStyle.Flat
    };
    private readonly Label _priorityTitle = new()
    {
        Dock = DockStyle.Fill,
        Font = new Font("Segoe UI Semibold", 17, FontStyle.Bold),
        ForeColor = Foreground,
        Text = "Priorité actuelle : en attente d'analyse",
        TextAlign = ContentAlignment.BottomLeft,
        AutoEllipsis = true
    };
    private readonly Label _priorityDetails = new()
    {
        Dock = DockStyle.Fill,
        Font = new Font("Segoe UI", 9),
        ForeColor = Muted,
        Text = "Le bouton Suivante permettra de parcourir les 15 décisions rapides.",
        TextAlign = ContentAlignment.TopLeft,
        AutoEllipsis = false
    };
    private readonly Label _portfolioSummary = new()
    {
        Dock = DockStyle.Top,
        Height = 40,
        Padding = new Padding(10, 10, 0, 0),
        BackColor = PanelColor,
        ForeColor = Foreground
    };
    private readonly Label _sourceStatus = new()
    {
        AutoSize = true,
        Padding = new Padding(12, 7, 8, 0),
        ForeColor = Warning,
        Text = "Cours directs : connexion…"
    };
    private readonly Label _majorReferences = new()
    {
        Dock = DockStyle.Fill,
        Font = new Font("Segoe UI Semibold", 9, FontStyle.Bold),
        ForeColor = Muted,
        Text = "Repères majeurs — BTC : en attente  •  ETH : en attente  •  SOL : en attente",
        TextAlign = ContentAlignment.BottomLeft,
        AutoEllipsis = false
    };
    private readonly Label _modeStatus = new()
    {
        AutoSize = true,
        Padding = new Padding(10, 7, 4, 0),
        Font = new Font("Segoe UI Semibold", 9, FontStyle.Bold),
        ForeColor = Positive,
        Text = "MODE : ENTRAÎNEMENT"
    };
    private readonly Label _cockpitMetrics = new()
    {
        Dock = DockStyle.Top,
        Height = 36,
        Padding = new Padding(10, 9, 0, 0),
        BackColor = PanelColor,
        ForeColor = Foreground,
        Text = "Sources 0/12   •   Validation dès 5 sources dont 3 directes   •   Analyses 0/250   •   Positions 0/5   •   Capital 10 000,00 €"
    };
    private readonly Dictionary<string, Label> _metricValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Button> _navButtons = new();
    private readonly Label _pageTitle = new()
    {
        AutoSize = false,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Foreground,
        Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold),
        Text = "COMMAND CENTER"
    };
    private readonly Label _pageSubtitle = new()
    {
        AutoSize = false,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.TopLeft,
        ForeColor = Muted,
        Font = new Font("Segoe UI", 8),
        Text = "L'essentiel, sans surcharge",
        AutoEllipsis = true
    };
    private readonly RichTextBox _journalBox = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        BackColor = PanelColor,
        ForeColor = Foreground,
        Font = new Font("Consolas", 9),
        DetectUrls = false
    };
    private readonly Label _homeAnalysisSummary = DashboardSummaryLabel();
    private readonly Label _candidateAuditSummary = DashboardSummaryLabel();
    private readonly Label _homePositionsSummary = DashboardSummaryLabel();
    private readonly Label _homeAlertsSummary = DashboardSummaryLabel();
    private readonly Label _homeSafetySummary = DashboardSummaryLabel();
    private readonly Label _decisionPerformanceSummary = DashboardSummaryLabel();
    private readonly Label _rotationGovernanceSummary = DashboardSummaryLabel();
    private readonly Label _rotationCountdown = DashboardSummaryLabel();
    private readonly MirrorComparisonChart _mirrorComparisonChart = new() { Dock = DockStyle.Fill };
    private readonly Button _cancelRotation = CreateButton("Annuler la rotation");
    private string? _pendingRotationProduct;
    private readonly Button _notificationButton = CreateButton("Alertes : 0");
    private readonly Label _liveNotificationText = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true,
        Padding = new Padding(14, 0, 10, 0),
        ForeColor = Foreground,
        Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold)
    };
    private TableLayoutPanel? _rootLayout;
    private Panel? _liveNotificationBanner;
    private readonly Label _clockLabel = new() { AutoSize = true, ForeColor = Muted, Text = "Uptime : 00:00:00" };
    private readonly Label _updateLabel = new() { AutoSize = true, ForeColor = Muted, Text = "Dernière mise à jour : —" };
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private Panel? _pageHost;
    private readonly Label _whyDecision = new()
    {
        Dock = DockStyle.Fill,
        Padding = new Padding(12, 8, 12, 8),
        BackColor = PanelColor,
        ForeColor = Muted,
        Text = "Pourquoi Trader IA agit ainsi : lancez une analyse puis sélectionnez une crypto."
    };
    private readonly RichTextBox _sourceDetails = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        BackColor = PanelColor,
        ForeColor = Foreground,
        Font = new Font("Segoe UI", 11),
        DetectUrls = false,
        Text = "Les 12 sources publiques sont en attente du premier contrôle."
    };
    private readonly RichTextBox _trainingLog = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        BackColor = PanelColor,
        ForeColor = Foreground,
        DetectUrls = false,
        WordWrap = true,
        ScrollBars = RichTextBoxScrollBars.Vertical,
        Text = "IA autonome arrêtée. L’apprentissage attend des prévisions arrivées à échéance avant d’évaluer et d’adapter le modèle."
    };
    private readonly TrainingEvolutionChart _trainingChart = new() { Dock = DockStyle.Fill };
    private readonly Label _trainingVersionValue = TrainingMetricLabel();
    private readonly Label _trainingPendingValue = TrainingMetricLabel();
    private readonly Label _trainingResolvedValue = TrainingMetricLabel();
    private readonly Label _trainingProgressValue = TrainingMetricLabel();
    private readonly Label _trainingBrierValue = TrainingMetricLabel();
    private readonly Label _securityDetails = new()
    {
        Dock = DockStyle.Fill,
        Padding = new Padding(18),
        BackColor = PanelColor,
        ForeColor = Foreground,
        Font = new Font("Segoe UI", 11),
        Text = "MODE RÉEL VERROUILLÉ\n\nAucune clé API enregistrée. Aucun ordre réel possible.\nRetraits et transferts absents du programme."
    };
    private readonly DataGridView _alertsGrid = CreateGrid();
    private readonly TextBox _alertProduct = new() { Width = 120, Text = "BTC-EUR" };
    private readonly NumericUpDown _alertPrice = new()
    {
        Width = 130,
        DecimalPlaces = 8,
        Maximum = 100_000_000,
        Minimum = 0.00000001M,
        Value = 1
    };
    private readonly List<PriceAlert> _priceAlerts = new();
    private readonly List<PositionAlert> _positionAlerts = new();
    private readonly List<Label> _selectionCards = new();
    private readonly List<Label> _homeCandidateCards = new();
    private readonly Label _sidebarFooter = new()
    {
        Dock = DockStyle.Fill,
        ForeColor = Muted,
        Font = new Font("Segoe UI", 8.5f),
        Text = "APPAREIL\nWindows local : connecté\n\nMODE\nIA + humain — simulation"
    };
    private readonly ToolTip _toolTip = new();
    private readonly List<AnalysisResult> _latest = new();
    private readonly List<AnalysisResult> _technicalLatest = new();
    private readonly List<AnalysisResult> _quickDecisions = new();
    private readonly Dictionary<string, IReadOnlyList<double>> _recentReturns =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly PaperPortfolio _portfolio = new(10_000, TradingCosts.CoinbaseMakerPaper);
    private readonly RotationGovernance _rotationGovernance = new();
    private RiskSettings _riskSettings = RiskSettings.FeeAware;
    // Prototype de l'enveloppe que l'humain devra confirmer avant toute future
    // activation réelle. L'objet est immuable et n'est jamais exposé au moteur IA.
    private readonly HumanRiskLimits _humanRiskLimits = new(
        maximumOrderAmount: 250,
        maximumDailyLossAmount: 100,
        maximumTotalExposureAmount: 1_000,
        maximumOpenPositions: 3,
        lockedAtUtc: DateTimeOffset.UtcNow);
    private readonly AdaptiveCalibrationEngine _learning =
        AdaptiveCalibrationEngine.Load(LearningStateReadPath());
    private PaperAutomationEngine _automation;
    private readonly MarketDataHub _marketDataHub = new();
    private readonly LiveHourTracker _liveHourTracker = new();
    private readonly MirrorProtocolTracker _mirrorProtocol =
        MirrorProtocolTracker.Load(MirrorProtocolReadPath());
    private readonly MultiSourceMarketClient _multiSourceClient = new();
    private readonly System.Windows.Forms.Timer _quoteTimer = new() { Interval = 5_000 };
    private readonly System.Windows.Forms.Timer _analysisTimer = new() { Interval = 60_000 };
    private readonly SemaphoreSlim _quoteRefreshGate = new(1, 1);
    private readonly SemaphoreSlim _consensusRefreshGate = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCts = new();
    private IReadOnlyDictionary<string, MarketQuote> _quotes =
        new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastQuoteRefresh;
    private DateTimeOffset _lastConsensusRefresh;
    private DateTimeOffset _lastMirrorProtocolSave;
    private MarketConsensusSnapshot _consensusSnapshot = MarketConsensusSnapshot.Empty;
    private bool _paused;
    private bool _emergencyActive;
    private bool _autoTrainingEnabled;
    private bool _analysisRefreshInProgress;
    private DateOnly? _lastDailyRadarDate;
    private ReadOnlyCompanionServer? _companionServer;
    private string _companionToken = Convert.ToHexString(
        System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
    private string _companionSnapshotJson = "{}";
    private bool _changingMode;
    private bool _loadingAppState;
    private OperatingMode _currentMode = OperatingMode.AssistedPaper;

    private CancellationTokenSource? _cts;
    private int _priorityIndex;
    private int _currentPageIndex;
    private bool _syncingPriority;
    private bool _fullScreen;
    private bool _closeRequested;
    private Rectangle _previousBounds;
    private FormWindowState _previousWindowState;

    public MainForm()
    {
        _automation = new PaperAutomationEngine(
            _portfolio,
            _riskSettings,
            (double)_recommendedOrderAmount.Value,
            _rotationGovernance);
        Text = AppPaths.ProductName + " — crypto, actions, ETF, forex, indices, mini-contrats • agents IA • argent fictif";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* icône par défaut */ }
        Width = 1660;
        Height = 1000;
        MinimumSize = new Size(1180, 760);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);
        BackColor = Background;
        ForeColor = Foreground;
        KeyPreview = true;
        DoubleBuffered = true;

        _timeframe.Items.AddRange(new object[]
        {
            new Tf("1 minute", 60),
            new Tf("5 minutes", 300),
            new Tf("15 minutes", 900),
            new Tf("1 heure", 3600),
            new Tf("6 heures", 21600),
            new Tf("1 jour", 86400)
        });
        _timeframe.SelectedIndex = 1;
        _operatingMode.Items.AddRange(new object[]
        {
            new ModeChoice(OperatingMode.AiPaperAutonomous, "IA autonome — argent fictif"),
            new ModeChoice(OperatingMode.AssistedPaper, "IA + humain — argent fictif"),
            new ModeChoice(OperatingMode.AiLiveLocked, "IA autonome — argent réel (verrouillé)"),
            new ModeChoice(OperatingMode.ManualLiveLocked, "Humain — argent réel (verrouillé)")
        });
        _operatingMode.SelectedIndex = 1;
        _stop.Enabled = false;
        _previous.Enabled = false;
        _next.Enabled = false;

        BuildUi();
        LoadAppState();
        _toolTip.SetToolTip(
            _candleCount,
            "Une bougie résume l’ouverture, le plus haut, le plus bas, la clôture et le volume pendant une période.");
        _toolTip.SetToolTip(
            _timeframe,
            "Durée couverte par chaque bougie : 1 minute, 5 minutes, 15 minutes, etc.");
        _status.TextChanged += (_, _) => AppendJournal(_status.Text);
        _analyse.Click += async (_, _) => await AnalyseAsync();
        _stop.Click += (_, _) => _cts?.Cancel();
        _pause.Click += (_, _) => TogglePause();
        _emergency.Click += (_, _) => EmergencyStop();
        _autoTraining.Click += (_, _) => ToggleAutoTraining();
        _operatingMode.SelectedIndexChanged += (_, _) => ChangeOperatingMode();
        _recommendedOrderAmount.ValueChanged += (_, _) => ApplyTradingSettings(!_loadingAppState);
        _stopLossPercent.ValueChanged += (_, _) => ApplyTradingSettings(!_loadingAppState);
        _takeProfitPercent.ValueChanged += (_, _) => ApplyTradingSettings(!_loadingAppState);
        _maximumDailyRotations.ValueChanged += (_, _) => ApplyTradingSettings(!_loadingAppState);
        _maximumDailyRotationCost.ValueChanged += (_, _) => ApplyTradingSettings(!_loadingAppState);
        _maximumCorrelationPercent.ValueChanged += (_, _) => ApplyTradingSettings(!_loadingAppState);
        _rotationConfirmationSeconds.ValueChanged += (_, _) => ApplyTradingSettings(!_loadingAppState);
        _continuousRotationEnabled.CheckedChanged += (_, _) => ApplyTradingSettings(!_loadingAppState);
        _feeAwareEnabled.CheckedChanged += (_, _) => ApplyTradingSettings(!_loadingAppState);
        _androidCompanionEnabled.CheckedChanged += (_, _) => ConfigureAndroidCompanion(true);
        _fullscreen.Click += (_, _) => ToggleFullScreen();
        _previous.Click += (_, _) => MovePriority(-1);
        _next.Click += (_, _) => MovePriority(1);
        _buy.Click += async (_, _) => await BuyCurrentPriorityAsync();
        _sell.Click += async (_, _) => await SellSelectedPositionAsync();
        _topGrid.SelectionChanged += (_, _) => SyncPriorityFromGrid();
        _topGrid.CellDoubleClick += (_, eventArgs) =>
            OpenAnalysisDetailsFromGrid(_topGrid, eventArgs.RowIndex);
        _universeGrid.CellDoubleClick += (_, eventArgs) =>
            OpenAnalysisDetailsFromGrid(_universeGrid, eventArgs.RowIndex);
        _selectedGrid.CellDoubleClick += (_, eventArgs) =>
            OpenAnalysisDetailsFromGrid(_selectedGrid, eventArgs.RowIndex);
        _portfolioGrid.CellDoubleClick += (_, eventArgs) =>
        {
            if (eventArgs.RowIndex >= 0 &&
                _portfolioGrid.Rows[eventArgs.RowIndex].Tag is PaperPosition position)
                OpenPositionDetails(position);
        };
        _alertsGrid.CellDoubleClick += (_, eventArgs) =>
            OpenAlertProductDetails(eventArgs.RowIndex);
        _quoteTimer.Tick += async (_, _) => await RefreshLiveQuotesAsync(false);
        _quoteTimer.Tick += async (_, _) => await RefreshConsensusAsync(false);
        _quoteTimer.Tick += (_, _) => RefreshHeaderClock();
        _analysisTimer.Tick += async (_, _) => await RunAutonomousAnalysisAsync();
        _quoteTimer.Tick += async (_, _) => await RunDailyRadarIfDueAsync();
        _quoteTimer.Tick += async (_, _) => await RunBackgroundAnalysisIfStaleAsync();
        _quoteTimer.Tick += async (_, _) => await RefreshNewsIfDueAsync();
        _quoteTimer.Tick += async (_, _) => await PumpAnalystAsync();
        _quoteTimer.Tick += (_, _) => TextFit.AttachAll(this);
#if NEWUI
        StartPortfolioHomeRefresh();
#endif
        Shown += async (_, _) =>
        {
            RestoreControlMode();
            await RefreshLiveQuotesAsync(true);
            _quoteTimer.Start();
        };
        InitializeTrading();
        KeyDown += OnKeyDown;
        FormClosing += OnFormClosing;
        RefreshPortfolio();
        AppendJournal("Trader IA démarré. Bouclier Sentinelle actif, rotations intelligentes après coûts et modes réels verrouillés.");
    }

    private void SetBusy(bool busy)
    {
        _analyse.Enabled = !busy;
        _stop.Enabled = busy;
        _timeframe.Enabled = !busy;
        _candleCount.Enabled = !busy;
        _scanProducts.Enabled = !busy;
        _analyse.Text = busy ? "Analyse en cours…" : "Démarrer l'analyse";
    }

    // Fenêtre lancée réduite (ou changement d'écran / d'échelle) : la mise en page faite à taille minuscule
    // restait figée au retour (textes « Cons… », chiffres rognés). On la refait en entier à la restauration.
    private FormWindowState _lastSeenWindowState = FormWindowState.Normal;

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        var wasMinimized = _lastSeenWindowState == FormWindowState.Minimized;
        _lastSeenWindowState = WindowState;
        if (wasMinimized && WindowState != FormWindowState.Minimized && IsHandleCreated)
            BeginInvoke(RefreshWholeLayout);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsHandleCreated) BeginInvoke(RefreshWholeLayout);
    }

    private void RefreshWholeLayout()
    {
        if (IsDisposed || WindowState == FormWindowState.Minimized) return;
        try
        {
            // Sans reconstruire la page : les saisies en cours (mise, stop, objectif, réglages) sont gardées.
            void Relayout(Control control)
            {
                foreach (Control child in control.Controls) Relayout(child);
                control.PerformLayout();
            }
            Relayout(this);
            TextFit.RefitAll(this);
            Invalidate(true);
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Remise en page après restauration de la fenêtre");
        }
    }

    private void ToggleFullScreen()
    {
        if (!_fullScreen)
        {
            _previousBounds = Bounds;
            _previousWindowState = WindowState;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
            _fullscreen.Text = "Quitter plein écran";
            _fullScreen = true;
            return;
        }

        WindowState = FormWindowState.Normal;
        FormBorderStyle = FormBorderStyle.Sizable;
        Bounds = _previousBounds;
        if (_previousWindowState == FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
        _fullscreen.Text = "Plein écran (F11)";
        _fullScreen = false;
    }

    private void OnKeyDown(object? sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode == Keys.F11)
        {
            ToggleFullScreen();
            eventArgs.Handled = true;
        }
        else if (eventArgs.KeyCode == Keys.Escape && _fullScreen)
        {
            ToggleFullScreen();
            eventArgs.Handled = true;
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs eventArgs)
    {
        SaveAppState();
        SaveMirrorProtocol();
        _quoteTimer.Stop();
        if (_cts is null) return;
        eventArgs.Cancel = true;
        _closeRequested = true;
        _status.Text = "Arrêt sécurisé de l'analyse avant fermeture…";
        _cts.Cancel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _quoteTimer.Dispose();
            _analysisTimer.Dispose();
            _analyst.Dispose();
            _lifetimeCts.Cancel();
            _lifetimeCts.Dispose();
            _quoteRefreshGate.Dispose();
            _consensusRefreshGate.Dispose();
            _marketDataHub.Dispose();
            _multiSourceClient.Dispose();
            _toolTip.Dispose();
            _newsClient.Dispose();
            _companionServer?.Dispose();
            DisposeTrading();
        }
        base.Dispose(disposing);
    }

    private sealed record Tf(string Label, int Seconds)
    {
        public override string ToString() => Label;
    }

    private enum OperatingMode
    {
        AiPaperAutonomous,
        AssistedPaper,
        AiLiveLocked,
        ManualLiveLocked
    }

    private sealed record ModeChoice(OperatingMode Mode, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record PriceAlert(
        string Product,
        double Target,
        bool IsUpper,
        DateTimeOffset CreatedAt,
        bool Triggered = false,
        string Origin = "Humain");

    private sealed record PositionAlert(
        string Product,
        string Message,
        AutomationSeverity Severity,
        DateTimeOffset CreatedAt);

    private static Label DashboardSummaryLabel() => new()
    {
        Dock = DockStyle.Fill,
        Padding = new Padding(16, 12, 16, 8),
        BackColor = PanelColor,
        ForeColor = Foreground,
        Font = new Font("Segoe UI", 10),
        TextAlign = ContentAlignment.TopLeft,
        AutoEllipsis = true
    };

    private static Label TrainingMetricLabel() => new()
    {
        Dock = DockStyle.Fill,
        ForeColor = Foreground,
        Font = new Font("Segoe UI Semibold", 19, FontStyle.Bold),
        TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true,
        Text = "—"
    };

    private static string DataDirectory(string product) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        product);

    private static string LearningStatePath() => Path.Combine(
        AppPaths.DataRoot,
        "learning-state-v1.json");

    private static string LearningStateReadPath()
    {
        var current = LearningStatePath();
        var legacy = Path.Combine(DataDirectory("Sentinelle24"), "learning-state-v11.1.json");
        return File.Exists(current) ? current : legacy;
    }

    private static string MirrorProtocolPath() => Path.Combine(
        AppPaths.DataRoot,
        "mirror-protocol-v1.json");

    private static string MirrorProtocolReadPath()
    {
        var current = MirrorProtocolPath();
        var legacy = Path.Combine(DataDirectory("Sentinelle24"), "mirror-protocol-v11.3.json");
        return File.Exists(current) ? current : legacy;
    }
}
