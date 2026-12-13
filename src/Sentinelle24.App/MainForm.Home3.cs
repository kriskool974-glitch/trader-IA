#if NEWUI
using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Accueil 3.0, par ordre d'importance : 1) où en est mon argent (tous comptes), 2) mes portefeuilles,
/// 3) mes positions ouvertes, 4) ce que disent les IA (3 meilleures occasions). Rien ne défile.
/// Tout est en argent fictif ; le compte Coinbase réel reste verrouillé.
/// </summary>
public sealed partial class MainForm
{
    private Label? _homeTotal, _homeToday, _homeSince, _homeInvested, _homePilotLine;
    private readonly List<(Label Value, Label Detail)> _homeWallets = new();
    private CardListControl? _homePositions;
    private Label? _homePositionsTitle;
    private readonly List<OpportunityView> _homeOpportunities = new();
    private DateTimeOffset _lastOpportunityRefresh;

    private sealed record OpportunityView(Panel Card, Label Title, Label Verdict, VoteBar Votes, Label VotesText,
        Label Reason, Label Reliability, Button Act)
    {
        public string Product { get; set; } = "";
    }

    private Control BuildPortfolioHomePage()
    {
        // Tient en entier sur un écran 1080 p avec la barre des tâches : marge basse pour ne jamais rogner la ligne du pilote.
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = Background, Padding = new Padding(0, 0, 0, 24) };
        // Le guide en 4 étapes reste dans Aide (« Revoir le guide ») : l'accueil garde la place pour les positions.
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 176));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 246));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));

        // 1 et 2 : l'argent, puis les portefeuilles.
        var money = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Background, Margin = new Padding(0, 0, 12, 8) };
        money.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        money.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        money.Controls.Add(BuildMoneyCard(), 0, 0);
        money.Controls.Add(BuildWalletsCard(), 1, 0);
        body.Controls.Add(money, 0, 1);

        // 3 : toutes les positions ouvertes, tous comptes, en pages.
        var positionsCard = CreateCard();
        positionsCard.Margin = new Padding(0, 0, 12, 8);
        positionsCard.Padding = new Padding(14, 8, 12, 6);
        _homePositions = new CardListControl
        {
            EmptyText = "Aucune position ouverte. « Agir » sur une occasion ci-dessous, ou le Mode rapide, pour en ouvrir une (argent fictif)."
        };
        _homePositions.CardClicked += card =>
        {
            // Clic : la fiche de la position (niveaux, résultat, fermer).
            if (card.Tag is LeveragedPosition leveraged) OpenLeveragedPositionWindow(leveraged);
            else if (card.Tag is PaperPosition spot) OpenPositionDetails(spot);
        };
        _homePositionsTitle = SectionTitle("MES POSITIONS OUVERTES");
        positionsCard.Controls.Add(new PagedHost(_homePositions, CardListControl.RowHeight));
        positionsCard.Controls.Add(_homePositionsTitle);
        body.Controls.Add(positionsCard, 0, 2);

        // 4 : ce que disent les IA.
        body.Controls.Add(BuildOpportunitiesCard(), 0, 3);

        // Pilote, agents, actualiser : une ligne.
        var pilotRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = Background, Margin = new Padding(0, 0, 12, 0) };
        pilotRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pilotRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        pilotRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        _homePilotLine = new Label { Dock = DockStyle.Fill, ForeColor = Foreground, Font = new Font("Segoe UI", 10f), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        _simplePilotButton = CreateButton("");
        _simplePilotButton.Dock = DockStyle.Fill;
        _simplePilotButton.Margin = new Padding(6, 4, 0, 4);
        _simplePilotButton.Click += (_, _) =>
        {
            ToggleAutoTraining();
            UpdateSimpleHome();
        };
        var refresh = CreateButton("⟳  Actualiser l'étude");
        refresh.Dock = DockStyle.Fill;
        refresh.Margin = new Padding(6, 4, 0, 4);
        refresh.Click += async (_, _) => await AnalyseAsync();
        pilotRow.Controls.Add(_homePilotLine, 0, 0);
        pilotRow.Controls.Add(_simplePilotButton, 1, 0);
        pilotRow.Controls.Add(refresh, 2, 0);
        body.Controls.Add(pilotRow, 0, 4);

        _lastOpportunityRefresh = default;
        UpdatePortfolioHome();
        return body;
    }

    private Label SectionTitle(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Top,
        Height = 26,
        ForeColor = Muted,
        Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold)
    };

    private static Label Badge(string text, bool real) => new()
    {
        Text = text,
        AutoSize = true,
        Font = new Font("Segoe UI Semibold", 7.5f, FontStyle.Bold),
        ForeColor = real ? Color.FromArgb(244, 178, 42) : Color.FromArgb(127, 196, 255),
        BackColor = real ? Color.FromArgb(58, 42, 7) : Color.FromArgb(18, 60, 92),
        Padding = new Padding(4, 1, 4, 1),
        Margin = new Padding(6, 3, 0, 0)
    };

    private Control BuildMoneyCard()
    {
        var card = CreateCard();
        card.Margin = new Padding(0, 0, 10, 0);
        card.Padding = new Padding(16, 10, 10, 8);
        var head = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 26, WrapContents = false, BackColor = PanelColor };
        head.Controls.Add(new Label { Text = "MON ARGENT, TOUS COMPTES", AutoSize = true, ForeColor = Muted, Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold), Margin = new Padding(0, 3, 0, 0) });
        head.Controls.Add(Badge("FICTIF", false));
        _homeTotal = new Label { Dock = DockStyle.Top, Height = 50, ForeColor = Gold, Font = new Font("Segoe UI Semibold", 26f, FontStyle.Bold), AutoEllipsis = true };
        _homeToday = new Label { Dock = DockStyle.Top, Height = 24, Font = new Font("Segoe UI", 11f), AutoEllipsis = true };
        _homeSince = new Label { Dock = DockStyle.Top, Height = 24, Font = new Font("Segoe UI", 11f), AutoEllipsis = true };
        _homeInvested = new Label { Dock = DockStyle.Top, Height = 24, ForeColor = Muted, Font = new Font("Segoe UI", 9.5f), AutoEllipsis = true };
        card.Controls.Add(_homeInvested);
        card.Controls.Add(_homeSince);
        card.Controls.Add(_homeToday);
        card.Controls.Add(_homeTotal);
        card.Controls.Add(head);
        return card;
    }

    private Control BuildWalletsCard()
    {
        var card = CreateCard();
        card.Padding = new Padding(14, 10, 10, 8);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, BackColor = PanelColor };
        for (var index = 0; index < 4; index++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        _homeWallets.Clear();
        var wallets = new (string Name, string Tag, bool Real, Action Open)[]
        {
            ("Mon compte", "FICTIF", false, () => ShowPage(7)),
            ("Mon compte à levier", "FICTIF", false, () => { _accountTab = "Démo"; ShowPage(AccountsPageIndex); }),
            ("Agents IA", "FICTIF", false, () => { _accountTab = "Agents IA"; ShowPage(AccountsPageIndex); }),
            ("Coinbase réel", "VERROUILLÉ", true, () => { _accountTab = "Réel"; ShowPage(AccountsPageIndex); })
        };
        for (var index = 0; index < wallets.Length; index++)
        {
            var wallet = wallets[index];
            var tile = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor2, Margin = new Padding(0, 0, 8, 0), Padding = new Padding(10, 8, 6, 6), Cursor = Cursors.Hand };
            var head = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 24, WrapContents = false, BackColor = PanelColor2 };
            head.Controls.Add(new Label { Text = wallet.Name, AutoSize = true, ForeColor = Foreground, Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold), Margin = new Padding(0, 2, 0, 0) });
            head.Controls.Add(Badge(wallet.Tag, wallet.Real));
            var value = new Label { Dock = DockStyle.Top, Height = 36, ForeColor = wallet.Real ? Muted : Foreground, Font = new Font("Segoe UI Semibold", 16f, FontStyle.Bold), AutoEllipsis = true };
            var detail = new Label { Dock = DockStyle.Fill, ForeColor = Muted, Font = new Font("Segoe UI", 9f), AutoEllipsis = true };
            tile.Controls.Add(detail);
            tile.Controls.Add(value);
            tile.Controls.Add(head);
            foreach (var control in new Control[] { tile, head, value, detail }.Concat(head.Controls.Cast<Control>()))
            {
                control.Cursor = Cursors.Hand;
                control.Click += (_, _) => wallet.Open();
            }
            _homeWallets.Add((value, detail));
            grid.Controls.Add(tile, index, 0);
        }
        var hint = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 22,
            ForeColor = Muted,
            Font = new Font("Segoe UI", 8.5f),
            Text = "Clic sur un portefeuille : ses positions, son historique, sa remise à zéro.",
            TextAlign = ContentAlignment.BottomLeft
        };
        card.Controls.Add(grid);
        card.Controls.Add(hint);
        card.Controls.Add(SectionTitle("MES PORTEFEUILLES"));
        return card;
    }

    private Control BuildOpportunitiesCard()
    {
        var card = CreateCard();
        card.Margin = new Padding(0, 0, 12, 6);
        card.Padding = new Padding(14, 8, 12, 10);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = PanelColor };
        for (var index = 0; index < 3; index++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        _homeOpportunities.Clear();
        for (var index = 0; index < 3; index++)
        {
            var tile = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor2, Margin = new Padding(0, 0, 10, 0), Padding = new Padding(14, 8, 10, 8) };
            var accent = new Panel { Dock = DockStyle.Left, Width = 5, BackColor = Muted };
            var title = new Label { Dock = DockStyle.Top, Height = 26, ForeColor = Foreground, Font = new Font("Segoe UI Semibold", 12f, FontStyle.Bold), AutoEllipsis = true, Padding = new Padding(8, 0, 0, 0) };
            var verdict = new Label { Dock = DockStyle.Top, Height = 32, Font = new Font("Segoe UI Semibold", 15f, FontStyle.Bold), AutoEllipsis = true, Padding = new Padding(8, 0, 0, 0) };
            var votes = new VoteBar { Dock = DockStyle.Top, Height = 12, Margin = new Padding(8, 0, 0, 0) };
            var votesText = new Label { Dock = DockStyle.Top, Height = 22, ForeColor = Foreground, Font = new Font("Segoe UI", 9.5f), Padding = new Padding(8, 3, 0, 0), AutoEllipsis = true };
            var reason = new Label { Dock = DockStyle.Fill, ForeColor = Foreground, Font = new Font("Segoe UI", 9.5f), Padding = new Padding(8, 2, 0, 0), AutoEllipsis = true };
            var reliability = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Gold, Font = new Font("Segoe UI", 9f), Padding = new Padding(8, 0, 0, 0), AutoEllipsis = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, BackColor = PanelColor2, Padding = new Padding(6, 4, 0, 0), WrapContents = false };
            // Acheter / Vendre ouvrent la fenêtre « avant d'acheter » (stop, objectif, levier visibles avant de confirmer).
            var act = CreateButton("▲ Acheter", true);
            act.AutoSize = true;
            act.MinimumSize = new Size(0, 32);
            var sell = CreateButton("▼ Vendre");
            sell.AutoSize = true;
            sell.MinimumSize = new Size(0, 32);
            var chart = CreateButton("Graphique");
            chart.AutoSize = true;
            chart.MinimumSize = new Size(0, 32);
            var view = new OpportunityView(tile, title, verdict, votes, votesText, reason, reliability, act);
            act.Click += async (_, _) =>
            {
                if (!string.IsNullOrEmpty(view.Product))
                    await OpenOrderWindowAsync(view.Product, TradeSide.Long, (double)_recommendedOrderAmount.Value, 1);
            };
            sell.Click += async (_, _) =>
            {
                if (!string.IsNullOrEmpty(view.Product))
                    await OpenOrderWindowAsync(view.Product, TradeSide.Short, (double)_recommendedOrderAmount.Value, 1);
            };
            chart.Click += (_, _) =>
            {
                if (string.IsNullOrEmpty(view.Product)) return;
                _quickProduct = view.Product;
                ShowPage(QuickTradePageIndex);
            };
            buttons.Controls.Add(act);
            buttons.Controls.Add(sell);
            buttons.Controls.Add(chart);
            tile.Controls.Add(reason);
            tile.Controls.Add(votesText);
            tile.Controls.Add(votes);
            tile.Controls.Add(verdict);
            tile.Controls.Add(title);
            tile.Controls.Add(reliability);
            tile.Controls.Add(buttons);
            tile.Controls.Add(accent);
            tile.Tag = accent;
            _homeOpportunities.Add(view);
            grid.Controls.Add(tile, index, 0);
        }
        card.Controls.Add(grid);
        card.Controls.Add(SectionTitle("CE QUE DISENT LES IA — LES 3 MEILLEURES OCCASIONS DU MOMENT"));
        return card;
    }

    private void UpdatePortfolioHome()
    {
        if (_homeTotal is null || _homeTotal.IsDisposed) return;
        var culture = CultureInfo.CurrentCulture;
        var today = DateTimeOffset.Now.Date;
        var initial = _portfolio.InitialCash + _demoLeverage.InitialCash + _agentBook.InitialCash;
        var total = _portfolio.TotalValue + _demoLeverage.Equity + _agentBook.Equity;
        var openLeverage = _demoLeverage.Positions.Concat(_agentBook.Positions).Sum(position => position.UnrealizedProfitLoss);
        var closedToday = _demoLeverage.Trades.Concat(_agentBook.Trades)
            .Where(trade => trade.ClosedAt.ToLocalTime().Date == today)
            .Sum(trade => trade.NetProfitLoss);
        var todayResult = _portfolio.DailyProfitLoss + closedToday + openLeverage;
        var since = total - initial;
        _homeTotal.Text = FormatMoney(total);
        _homeToday!.Text = $"Aujourd'hui : {FormatProfitLoss(todayResult)}";
        _homeToday.ForeColor = todayResult >= 0 ? Positive : Negative;
        _homeSince!.Text = $"Depuis le début : {FormatProfitLoss(since)} ({(initial > 0 ? since / initial : 0).ToString("+0.00 %;-0.00 %;0.00 %", culture)})";
        _homeSince.ForeColor = since >= 0 ? Positive : Negative;
        var invested = _portfolio.GrossExposure + _demoLeverage.UsedMargin + _agentBook.UsedMargin;
        _homeInvested!.Text = $"Investi : {FormatMoney(invested)}  •  disponible : {FormatMoney(_portfolio.Cash + _demoLeverage.Cash + _agentBook.Cash)}";

        if (_homeWallets.Count == 4)
        {
            void Wallet(int index, double value, int positions, double result, string what)
            {
                _homeWallets[index].Value.Text = FormatMoney(value);
                _homeWallets[index].Detail.Text = $"{what}\n{positions} position(s)  •  {FormatProfitLoss(result)}";
                _homeWallets[index].Detail.ForeColor = result >= 0 ? Muted : Color.FromArgb(236, 140, 148);
            }
            Wallet(0, _portfolio.TotalValue, _portfolio.Positions.Count, _portfolio.TotalProfitLoss, "Mes achats au comptant");
            Wallet(1, _demoLeverage.Equity, _demoLeverage.Positions.Count, _demoLeverage.Equity - _demoLeverage.InitialCash, "x2 à x10, ventes à découvert");
            Wallet(2, _agentBook.Equity, _agentBook.Positions.Count, _agentBook.Equity - _agentBook.InitialCash,
                _agentTradingEnabled ? "Les agents achètent et vendent seuls" : "Agents à l'arrêt");
            _homeWallets[3].Value.Text = "—";
            _homeWallets[3].Detail.Text = "Aucun ordre réel\nsans ton accord";
        }

        if (_homePositions is not null && !_homePositions.IsDisposed)
        {
            var cards = new List<CardListControl.Card>();
            foreach (var position in _portfolio.Positions)
            {
                var result = position.CurrentPrice * position.Quantity - position.Invested;
                cards.Add(PositionCard(position.Product, "Mon compte", "ACHAT", position.Invested, result,
                    position.StopPrice, (position.StopPrice - position.EntryPrice) * position.Quantity,
                    position.TargetPrice, (position.TargetPrice - position.EntryPrice) * position.Quantity,
                    position.OpenedAt, position));
            }
            foreach (var (book, label) in new[] { (_demoLeverage, "Mon compte à levier"), (_agentBook, "Agents IA") })
                foreach (var position in book.Positions)
                    cards.Add(PositionCard(position.Product, label,
                        (position.Side == TradeSide.Long ? "ACHAT" : "VENTE") + $" x{position.Leverage:0}", position.Margin, position.UnrealizedProfitLoss,
                        position.StopPrice, position.Direction * (position.StopPrice - position.EntryPrice) * position.Quantity,
                        position.TargetPrice, position.Direction * (position.TargetPrice - position.EntryPrice) * position.Quantity,
                        position.OpenedAt, position));
            _homePositions.SetCards(cards);
            if (_homePositionsTitle is not null)
                _homePositionsTitle.Text = $"MES POSITIONS OUVERTES ({cards.Count})  •  clic sur une position : sa fiche (niveaux, résultat, fermer)";
        }

        if (_homePilotLine is not null && !_homePilotLine.IsDisposed)
        {
            var pilot = _emergencyActive ? "⛔ Arrêt d'urgence actif" : _autoTrainingEnabled ? "🤖 Pilote : en marche" : "🤖 Pilote : arrêté";
            var agents = _agentTradingEnabled
                ? $"Agents IA : actifs, mode {(_agentProfile == AgentTraderSettings.ActiveProfile ? "actif" : "prudent")}"
                : "Agents IA : à l'arrêt";
            var nearest = AgentHomeLine().Split('\n').Select(line => line.Trim())
                .FirstOrDefault(line => line.StartsWith("Le plus proche", StringComparison.Ordinal));
            _homePilotLine.Text = $"{pilot}  •  {agents}" + (nearest is null ? "" : "  •  " + nearest);
            _homePilotLine.ForeColor = _emergencyActive ? Negative : Foreground;
        }

        if (_simplePilotButton is not null && !_simplePilotButton.IsDisposed)
        {
            _simplePilotButton.Text = _autoTrainingEnabled ? "■  Arrêter le pilote" : "▶  Démarrer le pilote";
            _simplePilotButton.Enabled = !_emergencyActive;
        }

        if (DateTimeOffset.UtcNow - _lastOpportunityRefresh > TimeSpan.FromSeconds(20)) UpdateOpportunities();
    }

    private Button? _topEmergency;

    /// <summary>Bouton du haut : arrêt d'urgence, ou « lever l'arrêt » quand il est actif.</summary>
    private void RefreshTopEmergency()
    {
        if (_topEmergency is null || _topEmergency.IsDisposed) return;
        _topEmergency.Text = _emergencyActive ? "▶  LEVER L'ARRÊT D'URGENCE" : "■  ARRÊT D'URGENCE";
        _topEmergency.BackColor = _emergencyActive ? Color.FromArgb(150, 40, 50) : Color.FromArgb(104, 34, 43);
    }

    /// <summary>Accueil et bouton d'urgence tenus à jour avec les cours.</summary>
    private void StartPortfolioHomeRefresh()
    {
        _quoteTimer.Tick += (_, _) =>
        {
            RefreshTopEmergency();
            if (_currentPageIndex == SimpleHomePageIndex) UpdatePortfolioHome();
        };
    }

    private CardListControl.Card PositionCard(string product, string account, string side, double stake, double result,
        double stop, double stopResult, double target, double targetResult, DateTimeOffset openedAt, object position)
    {
        var name = AssetDisplayName(product);
        var stopText = stop > 0 ? $"stop {FormatPrice(stop)} € ({FormatProfitLoss(stopResult)})" : "pas de stop";
        var targetText = target > 0 ? $"objectif {FormatPrice(target)} € ({FormatProfitLoss(targetResult)})" : "pas d'objectif";
        // Heure courte à gauche (rien de coupé) ; le compte passe sous le résultat.
        return new CardListControl.Card(
            openedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture),
            $"{name}  •  {side}  •  mise {FormatMoney(stake)}",
            $"{stopText}   •   {targetText}",
            side.StartsWith("ACHAT", StringComparison.Ordinal) ? Positive : Negative,
            FormatProfitLoss(result),
            result >= 0 ? Positive : Negative,
            account,
            position);
    }

    /// <summary>Les 3 marchés où les agents sont le plus d'accord (achetables d'abord, ouverts d'abord).</summary>
    private void UpdateOpportunities()
    {
        if (_homeOpportunities.Count == 0 || _homeOpportunities[0].Card.IsDisposed) return;
        _lastOpportunityRefresh = DateTimeOffset.UtcNow;
        var records = _agentLearning.Records().ToDictionary(record => record.Agent, StringComparer.Ordinal);
        var crypto = _tickers.Where(ticker => ticker.Price > 0 && !DecisionPolicy.IsUsdcOnly(ticker.Product))
            .OrderByDescending(ticker => ticker.Volume24hEuros).Take(AdviceCryptoCount);
        // Occasions : cryptos Coinbase seulement (le reste n'est pas achetable ici).
        var traditional = Enumerable.Empty<MarketTicker>();
        var candidates = new List<(MarketTicker Ticker, AgentVerdict Verdict, bool Open)>();
        foreach (var ticker in crypto.Concat(traditional))
        {
            try
            {
                var verdict = EvaluateAgents(ticker.Product);
                var open = !IsTraditional(ticker.Product) || IsOpenNow(ticker.Product);
                candidates.Add((ticker, verdict, open));
            }
            catch (Exception exception)
            {
                AppLog.Write(exception, $"Occasions de l'accueil {ticker.Product}");
            }
        }
        var best = candidates
            .OrderByDescending(item => item.Open && item.Verdict.Stance != AgentStance.Neutral)
            .ThenByDescending(item => Math.Abs(item.Verdict.Score))
            .Take(3)
            .ToList();
        for (var index = 0; index < _homeOpportunities.Count; index++)
        {
            var view = _homeOpportunities[index];
            if (index >= best.Count)
            {
                view.Product = "";
                view.Title.Text = "En attente des cours…";
                view.Verdict.Text = "";
                view.VotesText.Text = view.Reason.Text = view.Reliability.Text = "";
                view.Act.Enabled = false;
                continue;
            }
            var (ticker, verdict, open) = best[index];
            view.Product = ticker.Product;
            var color = verdict.Stance == AgentStance.Buy ? Positive : verdict.Stance == AgentStance.Sell ? Negative : Muted;
            if (view.Card.Tag is Panel accent) accent.BackColor = color;
            view.Title.Text = $"{AssetDisplayName(ticker.Product)}   {FormatPrice(ticker.Price)} €" + (open ? "" : "   (marché fermé)");
            var word = verdict.Stance switch { AgentStance.Buy => "ACHETER", AgentStance.Sell => "VENDRE", _ => "ATTENDRE" };
            view.Verdict.Text = $"{word}  •  confiance {Math.Clamp(Math.Abs(verdict.Score), 0, 1):P0}";
            view.Verdict.ForeColor = verdict.Stance == AgentStance.Neutral ? Foreground : color;
            var directional = verdict.Opinions
                .Where(opinion => AgentCouncil.DirectionalAgents.Contains(opinion.Agent) && !opinion.Abstains).ToList();
            var buyers = directional.Count(opinion => opinion.Stance == AgentStance.Buy);
            var sellers = directional.Count(opinion => opinion.Stance == AgentStance.Sell);
            var waiting = directional.Count - buyers - sellers;
            view.Votes.Set(buyers, waiting, sellers);
            view.VotesText.Text = $"{buyers} agent(s) achat  •  {waiting} attendre  •  {sellers} vente";
            var reason = verdict.Opinions
                .Where(opinion => opinion.Stance == verdict.Stance && opinion.Stance is AgentStance.Buy or AgentStance.Sell)
                .OrderByDescending(opinion => opinion.Strength)
                .Select(opinion => opinion.Reason)
                .FirstOrDefault();
            if (_lastHierarchy.TryGetValue(ticker.Product, out var hierarchy) && !string.IsNullOrWhiteSpace(hierarchy.Final.Summary))
                reason = hierarchy.Final.Summary + (reason is null ? "" : " " + reason);
            view.Reason.Text = reason ?? "Avis partagés : aucun agent ne voit de signal net.";
            // Fiabilité réelle : bons avis vérifiés 30 min plus tard, des agents qui votent dans ce sens.
            var voters = verdict.Stance == AgentStance.Neutral
                ? directional
                : directional.Where(opinion => opinion.Stance == verdict.Stance).ToList();
            var judged = voters.Select(opinion => records.TryGetValue(opinion.Agent, out var record) ? record : null)
                .Where(record => record is { Judged: > 0 }).Select(record => record!).ToList();
            var count = judged.Sum(record => record.Judged);
            view.Reliability.Text = count == 0
                ? "Fiabilité : pas encore assez d'avis vérifiés"
                : $"Fiabilité des agents qui votent : {judged.Sum(record => record.Correct) / (double)count:P0} de bons avis ({count} vérifiés)";
            view.Act.Enabled = open;
        }
    }

    /// <summary>Barre achat / attendre / vente.</summary>
    private sealed class VoteBar : Control
    {
        private int _buy, _wait, _sell;

        public VoteBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(14, 38, 56);
        }

        public void Set(int buy, int wait, int sell)
        {
            (_buy, _wait, _sell) = (buy, wait, sell);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            var total = Math.Max(1, _buy + _wait + _sell);
            var area = new Rectangle(8, 2, Math.Max(1, Width - 16), Math.Max(1, Height - 4));
            var x = area.Left;
            foreach (var (count, color) in new[] { (_buy, Color.FromArgb(46, 196, 112)), (_wait, Color.FromArgb(86, 101, 110)), (_sell, Color.FromArgb(236, 72, 84)) })
            {
                var width = (int)Math.Round(area.Width * count / (double)total);
                if (width <= 0) continue;
                using var brush = new SolidBrush(color);
                e.Graphics.FillRectangle(brush, x, area.Top, Math.Min(width, area.Right - x), area.Height);
                x += width;
            }
        }
    }
}
#endif
