using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Écrans de trading inspirés des applis mobiles : liste des marchés Vendre / Acheter,
/// ticket d'ordre avec stop loss / take profit, mode rapide et moniteur IA.
/// Tout reste en argent fictif : aucune route d'ordre Coinbase n'existe dans ce code.
/// </summary>
public sealed partial class MainForm
{
    private const int MarketsPageIndex = 14;
    private const int QuickTradePageIndex = 15;
    private const int MonitorPageIndex = 16;
    private static readonly TimeSpan TickerRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LimitOrderValidity = TimeSpan.FromHours(24);

    private readonly CoinbasePublicClient _tradingClient = new();
    private readonly PaperLimitOrderBook _limitOrders = new();
    private readonly MarketMoveMonitor _moveMonitor = new();
    private readonly HashSet<string> _favoriteProducts = new(StringComparer.OrdinalIgnoreCase)
    {
        "BTC-EUR", "ETH-EUR", "SOL-EUR", "XRP-EUR", "ADA-EUR", "DOGE-EUR"
    };
    private IReadOnlyList<MarketTicker> _tickers = Array.Empty<MarketTicker>();
    private DateTimeOffset _lastTickerRefresh;
    private bool _tickerRefreshRunning;
    private string _marketFilter = "Tous";
    private const string MarketScopeFavorites = "Favoris";
    private const string MarketScopeOpen = "24/7";
    private const string MarketScopeClass = "Classe";
    // Favoris d'abord : c'est la catégorie ouverte par défaut, comme dans XTrend.
    private string _marketScope = MarketScopeFavorites;
    private static readonly AssetClass[] MarketClasses =
    {
        AssetClass.Crypto, AssetClass.Action, AssetClass.Etf, AssetClass.MatierePremiere,
        AssetClass.Forex, AssetClass.Indice, AssetClass.MiniContrat
    };
    private string _marketSearch = "";
    private MarketListControl? _marketList;
    private Label? _marketStatus;

    private readonly System.Windows.Forms.Timer _fastTimer = new() { Interval = 1_000 };
    private readonly TickChart _tickChart = new() { Dock = DockStyle.Fill, Period = ChartPeriods.Find("1 min") };
    private string _quickProduct = "BTC-EUR";
    private MarketQuote? _quickQuote;
    private bool _fastTickRunning;
    private Label? _quickPrice;
    private Label? _quickPosition;
    private Button? _quickBuy;
    private Button? _quickSell;
    private NumericUpDown? _quickAmount;
    private NumericUpDown? _quickStop;
    private NumericUpDown? _quickTarget;
    private ComboBox? _quickProductBox;
    private readonly List<Button> _intervalButtons = new();


    private void InitializeTrading()
    {
        _fastTimer.Tick += async (_, _) => await FastTickAsync();
        _quoteTimer.Tick += async (_, _) => await RefreshTickersAsync(false);
        _quoteTimer.Tick += async (_, _) => await RefreshAssetsAsync(false);
        LoadLeverageState();
    }

    private void DisposeTrading()
    {
        SaveLeverageState();
        _fastTimer.Dispose();
        _tradingClient.Dispose();
        DisposeAssets();
    }

    // ---------------------------------------------------------------- données

    private bool _historySeeded;

    /// <summary>
    /// Au démarrage, les agents reçoivent tout de suite 2 h de cours (bougies 1 min) au lieu d'attendre
    /// que l'historique se remplisse : ils donnent un vrai avis dès l'ouverture de l'appli.
    /// </summary>
    private async Task SeedCryptoHistoryAsync(IReadOnlyList<string> products)
    {
        foreach (var product in products)
        {
            try
            {
                if (_priceHistory.TryGetValue(product, out var existing) && existing.Count >= 60) continue;
                // Coinbase a dit « trop de requêtes » : on attend la fin de la pause, puis on continue doucement.
                await WaitForCoinbaseHistoryAsync(_lifetimeCts.Token);
                IReadOnlyList<Candle> candles;
                try
                {
                    candles = await _tradingClient.GetCandlesAsync(product, 60, 120, _lifetimeCts.Token);
                }
                catch (Exception exception) when (IsCoinbaseLimit(exception))
                {
                    PauseCoinbaseHistory();
                    await WaitForCoinbaseHistoryAsync(_lifetimeCts.Token);
                    candles = await _tradingClient.GetCandlesAsync(product, 60, 120, _lifetimeCts.Token);
                }
                if (candles.Count < 10) continue;
                var live = _priceHistory.TryGetValue(product, out var current) ? current.ToList() : new List<double>();
                var seeded = candles.Select(candle => candle.Close).Where(close => close > 0).Concat(live).TakeLast(MaximumPriceHistory).ToList();
                _priceHistory[product] = seeded;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception) when (IsCoinbaseLimit(exception))
            {
                // Toujours refusé après la pause : ce marché sera repris au prochain passage, sans alerte.
                PauseCoinbaseHistory();
            }
            catch (Exception exception)
            {
                AppLog.Write(exception, $"Historique de départ des agents {product}");
            }
            await Task.Delay(150, _lifetimeCts.Token).ContinueWith(_ => { }, TaskScheduler.Default);
        }
        if (_currentPageIndex == AdvicePageIndex) RefreshAdviceList();
        RefreshMarketList();
    }

    private async Task RefreshTickersAsync(bool force)
    {
        if (_tickerRefreshRunning) return;
        var now = DateTimeOffset.UtcNow;
        if (!force && now - _lastTickerRefresh < TickerRefreshInterval) return;
        _tickerRefreshRunning = true;
        try
        {
            var tickers = await _tradingClient.GetEurTickersAsync(_lifetimeCts.Token);
            if (tickers.Count == 0) return;
            _tickers = tickers;
            _lastTickerRefresh = DateTimeOffset.UtcNow;
            var moves = new List<MarketMoveEvent>();
            foreach (var ticker in tickers)
            {
                moves.AddRange(_moveMonitor.Observe(ticker.Product, ticker.Price, _lastTickerRefresh));
                RecordPrice(ticker.Product, ticker.Price);
            }
            HandleMarketMoves(moves);
            if (!_historySeeded)
            {
                _historySeeded = true;
                _ = SeedCryptoHistoryAsync(tickers.Select(ticker => ticker.Product).ToList());
            }
            RefreshMarketList();
            if (_currentPageIndex == AdvicePageIndex) RefreshAdviceList();
            RefreshMonitorGrids();
            ResolveAgentCalls();
            await RunAgentTradersAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Liste des marchés Coinbase");
            if (_marketStatus is not null)
            {
                _marketStatus.Text = "Liste Coinbase indisponible pour le moment — nouvel essai automatique.";
                _marketStatus.ForeColor = Negative;
            }
        }
        finally
        {
            _tickerRefreshRunning = false;
        }
    }

    /// <summary>Appelé après chaque actualisation des cours directs (protection + ordres limités).</summary>
    private void OnLiveQuotesRefreshed(IReadOnlyDictionary<string, MarketQuote> quotes)
    {
        EvaluateLimitOrders(quotes);
        MarkLeverageBooks(quotes);
        if (_currentPageIndex == MarketsPageIndex) RefreshMarketList();
    }

    private IEnumerable<string> TradingFocusProducts() =>
        _limitOrders.Orders.Select(order => order.Product)
            .Concat(LeverageFocusProducts())
            .Concat(_currentPageIndex == QuickTradePageIndex ? new[] { _quickProduct } : Array.Empty<string>());

    private void HandleMarketMoves(IReadOnlyList<MarketMoveEvent> moves)
    {
        foreach (var move in moves)
        {
            var held = _portfolio.Positions.Any(position =>
                position.Product.Equals(move.Product, StringComparison.OrdinalIgnoreCase));
            if (!held && !_favoriteProducts.Contains(move.Product)) continue;
            var text =
                $"Moniteur IA : {move.Label} sur {move.Product} ({move.ChangeFraction.ToString("+0.00 %;-0.00 %", CultureInfo.CurrentCulture)}).";
            AppendJournal(text);
            if (held && move.Kind is MarketMoveKind.RapidDrop or MarketMoveKind.PullbackFromHigh)
                ShowImmediateNotification(text + " Vous détenez cette crypto (argent fictif).", AutomationSeverity.Warning);
        }
    }

    private void EvaluateLimitOrders(IReadOnlyDictionary<string, MarketQuote> quotes)
    {
        if (_limitOrders.Orders.Count == 0) return;
        var now = DateTimeOffset.UtcNow;
        var (triggered, expired) = _limitOrders.Evaluate(quotes, now, MaximumQuoteAge);
        foreach (var order in expired)
            AppendJournal($"Ordre limité expiré sans exécution : {order.Product} à {FormatPrice(order.LimitPrice)} €.");
        foreach (var order in triggered)
        {
            var quote = quotes[order.Product];
            if (_paused || _emergencyActive)
            {
                AppendJournal($"Ordre limité {order.Product} annulé : pause sûre ou arrêt d'urgence actif.");
                continue;
            }
            if (order.Amount > _portfolio.Cash || !_portfolio.Buy(
                    order.Product, order.Amount, quote.Ask, quote.TimestampUtc, quote.Source,
                    order.StopLossFraction, order.TakeProfitFraction, order.TrailingStopFraction,
                    DecisionOrigin.Human))
            {
                AppendJournal($"Ordre limité {order.Product} annulé : argent fictif insuffisant au moment du déclenchement.");
                continue;
            }
            _portfolio.UpdatePrice(order.Product, quote.Bid, quote.TimestampUtc, quote.Source, order.TrailingStopFraction);
            var message =
                $"Ordre limité exécuté (fictif) : {order.Amount.ToString("N2", CultureInfo.CurrentCulture)} € de {order.Product} " +
                $"à {FormatPrice(quote.Ask)} € (limite {FormatPrice(order.LimitPrice)} €).";
            AppendJournal(message);
            ShowImmediateNotification(message, AutomationSeverity.Information);
        }
        if (triggered.Count > 0 || expired.Count > 0)
        {
            RefreshPortfolio();
            SaveAppState();
            RefreshMonitorGrids();
        }
    }

    private async Task<MarketQuote?> FetchTradingQuoteAsync(string product, CancellationToken token)
    {
        if (IsTraditional(product)) return await FetchAssetQuoteAsync(product, token);
        try
        {
            var quotes = await _tradingClient.GetBookQuotesAsync(new[] { product }, token);
            return quotes.TryGetValue(product, out var quote) ? quote : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, $"Cours direct {product}");
            return null;
        }
    }

    private async Task<OrderBookDepth?> FetchDepthAsync(string product, CancellationToken token)
    {
        if (IsTraditional(product)) return null;
        // Coinbase a dit « trop de demandes » : on laisse souffler 60 s au lieu d'insister.
        if (DateTimeOffset.UtcNow < _depthPauseUntil) return null;
        try
        {
            return await _tradingClient.GetBookDepthAsync(product, 250, token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception.Message.Contains("429", StringComparison.Ordinal))
        {
            _depthPauseUntil = DateTimeOffset.UtcNow.AddSeconds(60);
            return null;
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, $"Carnet {product}");
            return null;
        }
    }

    private DateTimeOffset _depthPauseUntil;

    // Pause commune des historiques Coinbase (bougies) après un refus 429 « trop de requêtes ».
    private DateTimeOffset _coinbaseHistoryPauseUntil;

    private static bool IsCoinbaseLimit(Exception exception) =>
        exception.Message.Contains("429", StringComparison.Ordinal);

    private bool CoinbaseHistoryPaused => DateTimeOffset.UtcNow < _coinbaseHistoryPauseUntil;

    private void PauseCoinbaseHistory() => _coinbaseHistoryPauseUntil = DateTimeOffset.UtcNow.AddSeconds(60);

    private async Task WaitForCoinbaseHistoryAsync(CancellationToken token)
    {
        var wait = _coinbaseHistoryPauseUntil - DateTimeOffset.UtcNow;
        if (wait > TimeSpan.Zero) await Task.Delay(wait, token);
    }

    // ---------------------------------------------------------------- ordres

    /// <summary>
    /// Trader IA 3 : on trade sur Coinbase uniquement. Actions, ETF, forex, indices et matières premières
    /// restent affichés pour information (et pour l'ambiance générale), mais ne s'achètent pas, même en fictif.
    /// </summary>
    private static bool TradableHere(string product) =>
#if NEWUI
        !IsTraditional(product);
#else
        true;
#endif

    private bool ManualTradingAllowed(string? product = null)
    {
        if (product is not null && !TradableHere(product))
        {
            MessageBox.Show(
                $"{AssetDisplayName(product)} n'est pas sur Coinbase : affiché pour information seulement. " +
                "Trader IA 3 n'achète et ne vend que des cryptos Coinbase.",
                AppPaths.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        if (_paused || _emergencyActive)
        {
            MessageBox.Show(
                "Les nouvelles positions sont bloquées pendant la pause sûre ou l'arrêt d'urgence.",
                "Trader IA", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (_currentMode != OperatingMode.AssistedPaper)
        {
            MessageBox.Show(
                "Mode « IA autonome » : ce sont les agents IA qui achètent et vendent. " +
                "Choisissez « Contrôle manuel » ou « Manuel + assistance IA » en haut de l'écran pour passer vos propres ordres.",
                "Trader IA — mode actuel", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        return true;
    }

    private async Task OpenTradeTicketAsync(string product, TradeSide side = TradeSide.Long)
    {
        if (!ManualTradingAllowed(product)) return;
        var quote = await FetchTradingQuoteAsync(product, _lifetimeCts.Token);
        var traditional = TraditionalMarkets.TryGet(product, out var tradAsset);
        var ticker = traditional
            ? AssetTickers(tradAsset.Class).FirstOrDefault(item => item.Product.Equals(product, StringComparison.OrdinalIgnoreCase))
            : _tickers.FirstOrDefault(item => item.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
        if (traditional && (quote is null || !quote.IsFresh(DateTimeOffset.UtcNow, MaximumQuoteAge)))
        {
            MessageBox.Show(
                $"{tradAsset.Name} : {AssetMarketState(product)}. Les ordres fictifs ne passent que pendant l'ouverture du marché.",
                "Trader IA", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var ticket = new TradeTicketForm(
            product,
            quote,
            ticker,
            _portfolio.Costs,
            _portfolio.Cash,
            _riskSettings.MinimumOrderAmount,
            (double)_recommendedOrderAmount.Value,
            _riskSettings.StopLossFraction,
            _riskSettings.TakeProfitFraction,
            _riskSettings.TrailingStopFraction,
            token => FetchTradingQuoteAsync(product, token),
            token => FetchDepthAsync(product, token),
            traditional ? _demoLeverage.Settings with { MaximumLeverage = 1 } : _demoLeverage.Settings,
            _demoLeverage.Cash,
            depth => EvaluateAgents(product, depth),
            side);
        if (ticket.ShowDialog(this) != DialogResult.OK) return;
        if (ticket.ConfirmedLeveragePlan is { } leveragePlan)
        {
            var fresh = await FetchTradingQuoteAsync(product, _lifetimeCts.Token);
            if (fresh is null || !fresh.IsFresh(DateTimeOffset.UtcNow, MaximumQuoteAge))
            {
                MessageBox.Show("Position bloquée : aucun cours Coinbase frais.", "Trader IA",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ExecuteLeveragedTicket(product, leveragePlan, fresh, _demoLeverage, "Démo");
            return;
        }
        if (ticket.ConfirmedPlan is not { } plan || ticket.ConfirmedRequest is not { } request) return;
        await ExecuteTicketAsync(request, plan, ticket.ConfirmedTrailingFraction);
    }

    private async Task<bool> ExecuteTicketAsync(TradeTicketRequest request, TradeTicketPlan plan, double trailingFraction)
    {
        var product = request.Product;
        var isNewPosition = !_portfolio.Positions.Any(position =>
            position.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
        if (isNewPosition && _portfolio.Positions.Count >= _riskSettings.MaximumOpenPositions)
        {
            MessageBox.Show(
                $"Limite de {_riskSettings.MaximumOpenPositions} positions ouvertes atteinte. Vendez une position avant d'en ouvrir une autre.",
                "Trader IA — protection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (request.OrderType == TicketOrderType.Limit)
        {
            if (!_limitOrders.TryAdd(product, request.Amount, request.LimitPrice ?? 0,
                    plan.StopLossFraction, plan.TakeProfitFraction, trailingFraction,
                    DateTimeOffset.UtcNow, LimitOrderValidity, out var order) || order is null)
            {
                MessageBox.Show("Ordre limité refusé (trop d'ordres en attente ou valeurs invalides).",
                    "Trader IA", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            var text =
                $"Ordre limité fictif placé : {request.Amount.ToString("N2", CultureInfo.CurrentCulture)} € de {product} " +
                $"si le prix vendeur atteint {FormatPrice(order.LimitPrice)} € (valable 24 h, tant que l'appli est ouverte).";
            AppendJournal(text);
            _status.Text = text;
            RefreshMonitorGrids();
            return true;
        }

        var quote = await FetchTradingQuoteAsync(product, _lifetimeCts.Token);
        if (quote is null || !quote.IsFresh(DateTimeOffset.UtcNow, MaximumQuoteAge))
        {
            MessageBox.Show("Achat simulé bloqué : aucun cours acheteur/vendeur Coinbase frais.",
                "Trader IA — sécurité des données", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (quote.SpreadPercent > 0.015)
        {
            MessageBox.Show($"Achat simulé bloqué : spread excessif ({quote.SpreadPercent:P2}).",
                "Trader IA — liquidité insuffisante", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (_quotes.TryGetValue(product, out var checkedQuote) && checkedQuote.MirrorDeviationPercent > 0.02)
        {
            MessageBox.Show(
                $"Achat simulé bloqué : écart de {checkedQuote.MirrorDeviationPercent:P2} entre Coinbase, Revolut X et/ou Bitvavo.",
                "Trader IA — sources incohérentes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        // Les seuils choisis en prix restent ces prix-là, même si le cours a bougé depuis l'ouverture du ticket.
        var fill = _portfolio.Costs.BuyFill(quote.Ask);
        var stopFraction = plan.StopPrice > 0 ? 1 - plan.StopPrice / fill : 0;
        var targetFraction = plan.TargetPrice > 0 ? plan.TargetPrice / fill - 1 : 0;
        if (plan.StopPrice > 0 && stopFraction <= 0 || plan.TargetPrice > 0 && targetFraction <= 0)
        {
            MessageBox.Show(
                "Le prix a franchi votre stop loss ou votre take profit pendant la saisie. Ouvrez un nouveau ticket.",
                "Trader IA", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (!_portfolio.Buy(product, request.Amount, quote.Ask, quote.TimestampUtc, quote.Source,
                Math.Clamp(stopFraction, 0, 0.99), Math.Max(0, targetFraction), trailingFraction, DecisionOrigin.Human))
        {
            MessageBox.Show("Achat simulé impossible. Vérifiez l'argent fictif disponible.",
                "Trader IA", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        _portfolio.UpdatePrice(product, quote.Bid, quote.TimestampUtc, quote.Source, trailingFraction);
        RefreshPortfolio();
        SaveAppState();
        var message =
            $"Achat fictif : {request.Amount.ToString("N2", CultureInfo.CurrentCulture)} € de {product} à {FormatPrice(quote.Ask)} €" +
            (plan.StopPrice > 0 ? $", stop loss {FormatPrice(plan.StopPrice)} €" : ", sans stop loss") +
            (plan.TargetPrice > 0 ? $", take profit {FormatPrice(plan.TargetPrice)} €" : "") +
            ". Aucun ordre réel envoyé.";
        AppendJournal(message);
        _status.Text = message;
        if (_currentPageIndex == MarketsPageIndex) RefreshMarketList();
        UpdateQuickPosition();
        return true;
    }

    private async Task SellProductAsync(string product, bool confirm)
    {
        var position = _portfolio.Positions.FirstOrDefault(item =>
            item.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
        if (position is null)
        {
            // Sans crypto détenue, « Vendre » ouvre une vente à découvert dans le compte Démo à levier.
            await OpenTradeTicketAsync(product, TradeSide.Short);
            return;
        }
        var quote = await FetchTradingQuoteAsync(product, _lifetimeCts.Token);
        if (quote is null || !quote.IsFresh(DateTimeOffset.UtcNow, MaximumQuoteAge))
        {
            MessageBox.Show("Vente simulée bloquée : le prix acheteur Coinbase n'est pas assez récent.",
                "Trader IA — sécurité des données", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (confirm && MessageBox.Show(
                $"Vendre toute la position {product} au prix acheteur {FormatPrice(quote.Bid)} € (argent fictif) ?",
                "Trader IA — vente", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (!_portfolio.SellAll(product, quote.Bid, out var proceeds, out var profitLoss, PaperExitReason.Manual, quote.TimestampUtc))
            return;
        _positionAlerts.RemoveAll(alert => alert.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
        RefreshPortfolio();
        SaveAppState();
        var message = $"Vente fictive de {product} : {FormatMoney(proceeds)}, résultat {FormatProfitLoss(profitLoss)}.";
        AppendJournal(message);
        _status.Text = message;
        if (_currentPageIndex == MarketsPageIndex) RefreshMarketList();
        UpdateQuickPosition();
    }

    // ---------------------------------------------------------------- page Marchés

    private Control BuildMarketsPage()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Background };
        var showRecommended = _marketScope == MarketScopeFavorites && RecommendedFavorites().Count > 0;
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, showRecommended ? 196 : 150));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var top = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, BackColor = Background };
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, showRecommended ? 46 : 0));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        if (showRecommended) top.Controls.Add(BuildRecommendedFavoritesBar(), 0, 2);
        // Ligne 1 : catégories, Favoris en premier (comme XTrend), puis 24/7 et les classes d'actifs.
        var categories = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Background, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        Button Chip(string text, bool selected, Action onClick, string help = "")
        {
            var chip = CreateButton(text, selected);
            if (help.Length > 0) _toolTip.SetToolTip(chip, help);
            chip.Height = 36;
            chip.Margin = new Padding(0, 0, 8, 0);
            chip.Click += (_, _) => onClick();
            categories.Controls.Add(chip);
            return chip;
        }
        Chip("★  FAVORIS", _marketScope == MarketScopeFavorites, () => SelectMarketScope(MarketScopeFavorites, _assetClassFilter), "Les marchés que tu suis (clique l'étoile ☆ d'un marché pour l'ajouter)");
        Chip("24/7  OUVERTS", _marketScope == MarketScopeOpen, () => SelectMarketScope(MarketScopeOpen, _assetClassFilter), "Tout ce qu'on peut acheter maintenant : les cryptos jour et nuit, plus les marchés ouverts");
        foreach (var assetClass in MarketClasses)
        {
            var label = TraditionalMarkets.ClassLabel(assetClass).ToUpperInvariant();
            Chip(label, _marketScope == MarketScopeClass && assetClass == _assetClassFilter,
                () => SelectMarketScope(MarketScopeClass, assetClass), assetClass switch
                {
                    AssetClass.Crypto => "Bitcoin, Ethereum et les autres cryptos, en euros (Coinbase)",
                    AssetClass.Action => "Actions de grandes entreprises (Apple, LVMH, Airbus…)",
                    AssetClass.Etf => "Paniers d'actions tout prêts (S&P 500, MSCI World…)",
                    AssetClass.MatierePremiere => "Or, argent, pétrole…",
                    AssetClass.Forex => "Devises : combien vaut 1 dollar, 1 livre, 1 yen… en euros",
                    AssetClass.Indice => "Indices boursiers : CAC 40, DAX, S&P 500, Nasdaq…",
                    _ => "Petits contrats sur les indices, l'or ou le pétrole"
                });
        }
#if !NEWUI
        Chip("📰  ACTUALITÉ", false, () => NavigateSidebar(NewsPageIndex), "Les nouvelles des marchés");
#endif
        top.Controls.Add(categories, 0, 0);

        // Ligne 2 : tri et recherche dans la catégorie choisie.
        var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Background, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
        foreach (var filter in new[] { "Tous", "Hausses", "Baisses", "Mes positions" })
        {
            var button = CreateButton(filter, filter == _marketFilter);
            button.Height = 34;
            button.Margin = new Padding(0, 0, 8, 0);
            button.Click += (_, _) =>
            {
                _marketFilter = filter;
                ShowPage(MarketsPageIndex);
            };
            filters.Controls.Add(button);
        }
        var search = new TextBox
        {
            Width = 220,
            Text = _marketSearch,
            PlaceholderText = "Rechercher (ex. DOT)",
            BackColor = PanelColor2,
            ForeColor = Foreground,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 11),
            Margin = new Padding(14, 2, 0, 0)
        };
        search.TextChanged += (_, _) =>
        {
            _marketSearch = search.Text.Trim();
            RefreshMarketList();
        };
        filters.Controls.Add(search);
        top.Controls.Add(filters, 0, 1);

        _marketStatus = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Muted,
            Font = new Font("Segoe UI", 9.5f),
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "Cliquez sur « Acheter » pour ouvrir le ticket d'ordre (stop loss, take profit). " +
           "« Vendre » revend ce que vous détenez, ou ouvre une vente à découvert. ★ = favori. Pastille IA = avis des agents."
        };
        top.Controls.Add(_marketStatus, 0, 3);
        layout.Controls.Add(top, 0, 0);

        _marketList = new MarketListControl { Dock = DockStyle.Top };
        _marketList.BuyClicked += async product => await OpenTradeTicketAsync(product);
        _marketList.SellClicked += async product => await SellProductAsync(product, true);
        _marketList.RowClicked += product =>
        {
            _quickProduct = product;
            ShowPage(QuickTradePageIndex);
        };
        _marketList.FavoriteToggled += product =>
        {
            if (!_favoriteProducts.Remove(product)) _favoriteProducts.Add(product);
            SaveLeverageState();
            RefreshMarketList();
        };
        var scroll = new PagedHost(_marketList, MarketListControl.RowHeight);
        layout.Controls.Add(scroll, 0, 1);

        RefreshMarketList();
        if (DateTimeOffset.UtcNow - _lastTickerRefresh > TimeSpan.FromSeconds(10))
            _ = RefreshTickersAsync(true);
        return layout;
    }

    private void SelectMarketScope(string scope, AssetClass assetClass)
    {
        _marketScope = scope;
        _assetClassFilter = assetClass;
        ShowPage(MarketsPageIndex);
        if (MarketPageNeedsCatalog)
            _ = RefreshAssetsAsync(DateTimeOffset.UtcNow - _lastAssetCatalogRefresh > TimeSpan.FromSeconds(20));
    }

    /// <summary>Vrai quand la page Marchés montre des actifs hors crypto (cours Yahoo à rafraîchir).</summary>
    private bool MarketPageNeedsCatalog => _marketScope != MarketScopeClass || _assetClassFilter != AssetClass.Crypto;

    private bool MarketScopeIsCryptoOnly => _marketScope == MarketScopeClass && _assetClassFilter == AssetClass.Crypto;

    private bool IsOpenNow(string product) =>
        !IsTraditional(product) || _assetSnapshots.TryGetValue(product, out var snapshot) && snapshot.IsOpen;

    private IEnumerable<MarketTicker> AllMarketTickers() => _tickers.Concat(MarketClasses
        .Where(assetClass => assetClass != AssetClass.Crypto)
        .SelectMany(AssetTickers));

    private IEnumerable<MarketTicker> MarketScopeTickers(HashSet<string> held)
    {
        var everything = AllMarketTickers();
        return _marketScope switch
        {
            MarketScopeFavorites => everything.Where(ticker =>
                _favoriteProducts.Contains(ticker.Product) || held.Contains(ticker.Product)).ToList(),
            MarketScopeOpen => everything.Where(ticker => IsOpenNow(ticker.Product) && ticker.Price > 0).ToList(),
            _ => _assetClassFilter == AssetClass.Crypto ? _tickers : AssetTickers(_assetClassFilter).ToList()
        };
    }

    private void RefreshMarketList()
    {
        if (_marketList is null || _marketList.IsDisposed) return;
        var now = DateTimeOffset.UtcNow;
        var held = _portfolio.Positions.Select(position => position.Product)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        held.UnionWith(_demoLeverage.Positions.Select(position => position.Product));
        held.UnionWith(_agentBook.Positions.Select(position => position.Product));
        // « Mes positions » montre toutes les positions ouvertes (mes achats, démo, agents),
        // quelle que soit la classe choisie : sinon l'onglet Actions paraît vide.
        var source = _marketFilter == "Mes positions"
            ? AllMarketTickers().DistinctBy(ticker => ticker.Product, StringComparer.OrdinalIgnoreCase)
            : MarketScopeTickers(held);
        source = _marketFilter switch
        {
            "Hausses" => source.Where(ticker => ticker.Change24hFraction > 0).OrderByDescending(ticker => ticker.Change24hFraction),
            "Baisses" => source.Where(ticker => ticker.Change24hFraction < 0).OrderBy(ticker => ticker.Change24hFraction),
            "Mes positions" => source.Where(ticker => held.Contains(ticker.Product)),
            _ => source
        };
        if (!string.IsNullOrWhiteSpace(_marketSearch))
            source = source.Where(ticker => ticker.Product.Contains(_marketSearch, StringComparison.OrdinalIgnoreCase) ||
                                            AssetDisplayName(ticker.Product).Contains(_marketSearch, StringComparison.OrdinalIgnoreCase));
        var rows = source.Take(400).Select(ticker =>
        {
            var live = _quotes.TryGetValue(ticker.Product, out var quote) && quote.IsFresh(now, MaximumQuoteAge)
                ? quote
                : null;
            var verdict = EvaluateAgents(ticker.Product);
            return new MarketListControl.Row(
                ticker.Product, ticker.Price, ticker.Change24hFraction, ticker.Volume24hEuros,
                live?.Bid ?? 0, live?.Ask ?? 0,
                held.Contains(ticker.Product) || _demoLeverage.Positions.Any(position => position.Product.Equals(ticker.Product, StringComparison.OrdinalIgnoreCase)),
                _favoriteProducts.Contains(ticker.Product),
                verdict.Stance switch
                {
                    AgentStance.Buy => "IA : achat",
                    AgentStance.Sell => "IA : vente",
                    _ => "IA : attendre"
                },
                StanceColor(verdict.Stance),
                IsTraditional(ticker.Product) ? $"{AssetDisplayName(ticker.Product)}  •  {AssetMarketState(ticker.Product)}" : "");
        }).ToList();
        var loadingTraditional = MarketPageNeedsCatalog && _lastAssetCatalogRefresh == default;
        _marketList.EmptyText = _marketScope switch
        {
            _ when _marketFilter == "Mes positions" =>
                "Aucune position ouverte pour l'instant (ni vous, ni le compte démo, ni les agents). " +
                "Achetez ou vendez depuis une carte : la position apparaîtra ici.",
            MarketScopeFavorites when !loadingTraditional =>
                "Aucun favori dans ce filtre. Cliquez sur l'étoile ☆ d'un marché (crypto, action, forex…) pour l'ajouter ici.",
            _ when MarketScopeIsCryptoOnly && _tickers.Count == 0 => "Chargement des marchés Coinbase en euros…",
            _ when loadingTraditional => "Chargement des cours (Yahoo Finance)…",
            _ => "Aucun marché ne correspond à ce filtre."
        };
        _marketList.SetRows(rows);
        if (_marketStatus is null) return;
        _marketStatus.ForeColor = Muted;
        var openCount = rows.Count(row => IsOpenNow(row.Product));
        var updated = _lastAssetCatalogRefresh == default ? "" : $" • actions/forex/indices mis à jour {_lastAssetCatalogRefresh.ToLocalTime():HH:mm:ss}";
        if (_marketFilter == "Mes positions")
        {
            _marketStatus.Text = $"{rows.Count} position(s) ouverte(s), toutes classes confondues (vous, démo et agents){updated} • argent fictif";
        }
        else if (_marketScope == MarketScopeFavorites)
        {
            _marketStatus.Text = $"★ {rows.Count} favori(s) et position(s), toutes classes confondues • {openCount} ouvert(s) maintenant{updated} • " +
                                 "cliquez l'étoile pour ajouter ou retirer • argent fictif";
        }
        else if (_marketScope == MarketScopeOpen)
        {
            var crypto = rows.Count(row => !IsTraditional(row.Product));
            _marketStatus.Text = $"24/7 : {rows.Count} marché(s) négociables maintenant • {crypto} crypto (ouvertes jour et nuit) + " +
                                 $"{rows.Count - crypto} forex, indices, contrats ou actions ouverts{updated} • argent fictif";
        }
        else if (_assetClassFilter != AssetClass.Crypto)
        {
            _marketStatus.Text = _lastAssetCatalogRefresh == default
                ? $"Chargement des cours {TraditionalMarkets.ClassLabel(_assetClassFilter).ToLowerInvariant()} (Yahoo Finance)…"
                : $"{rows.Count} marché(s) {TraditionalMarkets.ClassLabel(_assetClassFilter).ToLowerInvariant()} affichés en euros • {openCount} ouvert(s) • " +
                  $"mis à jour {_lastAssetCatalogRefresh.ToLocalTime():HH:mm:ss} • cours Yahoo Finance (parfois différés de 15 min) • " +
                  "ordres fictifs seulement marché ouvert • argent fictif";
        }
        else if (_lastTickerRefresh != default)
        {
            _marketStatus.Text =
                $"{rows.Count} marché(s) Coinbase en euros • mis à jour {_lastTickerRefresh.ToLocalTime():HH:mm:ss} • " +
                "« Acheter » / « Vendre » ouvrent le ticket (levier, stop loss, take profit) • pastille IA = avis des agents • argent fictif";
        }
    }

    // ---------------------------------------------------------------- Mode rapide

    private Control BuildQuickTradePage()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, BackColor = Background };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, QuickOrderBarHeight));

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Background };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _quickProductBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = PanelColor2,
            ForeColor = Foreground,
            Font = new Font("Segoe UI Semibold", 13, FontStyle.Bold),
            Width = 200,
            Margin = new Padding(0, 14, 0, 0)
        };
        foreach (var product in QuickProductChoices()) _quickProductBox.Items.Add(product);
        _quickProductBox.SelectedItem = _quickProduct;
        _quickProductBox.SelectedIndexChanged += async (_, _) =>
        {
            if (_quickProductBox.SelectedItem is string product && product != _quickProduct)
            {
                _quickProduct = product;
                await StartQuickProductAsync();
            }
        };
        header.Controls.Add(_quickProductBox, 0, 0);
        _quickPrice = new Label
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 15, FontStyle.Bold),
            ForeColor = Foreground,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "…"
        };
        header.Controls.Add(_quickPrice, 1, 0);
        layout.Controls.Add(header, 0, 0);

        // Boutons du graphique = durée affichée : 1 min (dernière minute, en direct) … 1 an (dernière année).
        var intervals = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Background, Padding = new Padding(0, 2, 0, 0) };
        _intervalButtons.Clear();
        foreach (var period in ChartPeriods.All)
        {
            var button = CreateButton(period.Label, _tickChart.Period.Label == period.Label);
            button.AutoSize = false;
            button.Size = new Size(period.Label.Length > 6 ? 92 : 66, 32);
            button.Padding = Padding.Empty;
            button.Margin = new Padding(0, 0, 6, 0);
            button.Tag = period;
            button.Click += async (_, _) => await SelectChartPeriodAsync(period);
            _intervalButtons.Add(button);
            intervals.Controls.Add(button);
        }
        layout.Controls.Add(intervals, 0, 1);

        var middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Background };
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 540));
        var chartCard = CreateCard();
        if (_tickChart.Parent is not null) _tickChart.Parent.Controls.Remove(_tickChart);
        chartCard.Controls.Add(_tickChart);
        middle.Controls.Add(chartCard, 0, 0);
        var agentsHost = new Panel { Dock = DockStyle.Fill, BackColor = Background, Padding = new Padding(10, 0, 0, 0), AutoScroll = false };
        _quickAgentCards = new CardListControl { Dock = DockStyle.Top, Cursor = Cursors.Default, ItemHeight = 96, WrapSubtitle = true };
        _quickAgentSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 64,
            ForeColor = Gold,
            Font = new Font("Segoe UI Semibold", 12.5f, FontStyle.Bold),
            Text = "🤖 Agents IA : lecture du marché…",
            Padding = new Padding(4, 4, 4, 4),
            AutoEllipsis = true
        };
        _quickMarketSheet = new Label
        {
            Dock = DockStyle.Top,
            Height = 162,
            ForeColor = Foreground,
            BackColor = PanelColor,
            Font = new Font("Segoe UI", 9.5f),
            AutoEllipsis = true,
            Text = "TENDANCE DU MOMENT\nPrix repère : en calcul…",
            Padding = new Padding(10, 8, 6, 6),
            Margin = new Padding(0, 0, 0, 8)
        };
        agentsHost.Controls.Add(new PagedHost(_quickAgentCards, _quickAgentCards.ItemHeight));
        agentsHost.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8, BackColor = Background });
        agentsHost.Controls.Add(_quickMarketSheet);
        agentsHost.Controls.Add(_quickAgentSummary);
        middle.Controls.Add(agentsHost, 1, 0);
        layout.Controls.Add(middle, 0, 2);

        layout.Controls.Add(BuildQuickOrderBar(), 0, 3);

        _ = StartQuickProductAsync();
        return layout;
    }

    private IEnumerable<string> QuickProductChoices() =>
        new[] { _quickProduct }
            .Concat(_portfolio.Positions.Select(position => position.Product))
            .Concat(_favoriteProducts.OrderBy(product => product))
            .Concat(_tickers.Take(40).Select(ticker => ticker.Product))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private const int QuickOrderBarHeight = 318;
    private static readonly int[] QuickLeverageChoices = { 1, 2, 3, 5, 10 };
    private double _quickLeverageValue = 1;
    private readonly List<Button> _leverageButtons = new();
    private ComboBox? _quickProtectUnit;
    private Label? _quickPlan;
    private Label? _quickStopLabel;
    private Label? _quickTargetLabel;
    private ProtectionUnit _quickUnit = ProtectionUnit.Percent;

    private Control BuildQuickOrderBar()
    {
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 3, BackColor = PanelColor, Padding = new Padding(12, 8, 12, 6) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 430));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        bar.RowStyles.Add(new RowStyle(SizeType.Absolute, 186));
        bar.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var settings = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, BackColor = PanelColor };
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var row = 0; row < 5; row++) settings.RowStyles.Add(new RowStyle(SizeType.Percent, 20));
        _quickAmount = QuickNumeric(2, 1, 1_000_000, Math.Max(_riskSettings.MinimumOrderAmount, (double)_recommendedOrderAmount.Value));
        _quickTarget = QuickNumeric(2, 0.01, 100, _riskSettings.TakeProfitFraction * 100);
        _quickStop = QuickNumeric(2, 0.01, 50, _riskSettings.StopLossFraction * 100);
        _quickUnit = ProtectionUnit.Percent;
        settings.Controls.Add(QuickLabel("Mise (€)", Foreground), 0, 0);
        settings.Controls.Add(_quickAmount, 1, 0);

        // Effet de levier : choix direct x1, x2, x3, x5, x10 (argent fictif).
        var leverage = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = PanelColor, Margin = Padding.Empty, Padding = new Padding(0, 2, 0, 0) };
        _leverageButtons.Clear();
        foreach (var multiple in QuickLeverageChoices.Where(multiple => multiple <= _demoLeverage.Settings.MaximumLeverage))
        {
            var button = CreateButton($"x{multiple}", Math.Abs(_quickLeverageValue - multiple) < 0.01);
            button.AutoSize = false;
            button.Size = new Size(48, 28);
            button.Padding = Padding.Empty;
            button.Margin = new Padding(0, 0, 4, 0);
            button.Tag = multiple;
            _toolTip.SetToolTip(button, multiple == 1
                ? "x1 : achat comptant, sans emprunt. Vous ne pouvez pas perdre plus que la mise."
                : $"x{multiple} : la position vaut {multiple} fois la mise. Gains et pertes sont multipliés par {multiple}.");
            button.Click += (_, _) => SelectQuickLeverage(multiple);
            _leverageButtons.Add(button);
            leverage.Controls.Add(button);
        }
        settings.Controls.Add(QuickLabel("Effet de levier", Gold), 0, 1);
        settings.Controls.Add(leverage, 1, 1);

        _quickProtectUnit = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = PanelColor2,
            ForeColor = Foreground,
            Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold)
        };
        _quickProtectUnit.Items.AddRange(new object[] { "en % du prix", "en prix (€)", "en euros gagnés / perdus" });
        _quickProtectUnit.SelectedIndex = 0;
        _quickProtectUnit.SelectedIndexChanged += (_, _) => ChangeQuickProtectionUnit();
        settings.Controls.Add(QuickLabel("Stop / objectif", Foreground), 0, 2);
        settings.Controls.Add(_quickProtectUnit, 1, 2);
        _quickStopLabel = QuickLabel("Stop loss (−%)", Negative);
        _quickTargetLabel = QuickLabel("Take profit (+%)", Positive);
        settings.Controls.Add(_quickStopLabel, 0, 3);
        settings.Controls.Add(_quickStop, 1, 3);
        settings.Controls.Add(_quickTargetLabel, 0, 4);
        settings.Controls.Add(_quickTarget, 1, 4);
        foreach (var numeric in new[] { _quickAmount, _quickStop, _quickTarget })
            numeric.ValueChanged += (_, _) => UpdateQuickPlan();
        bar.Controls.Add(settings, 0, 0);

        _quickSell = BigTradeButton("VENDRE", Color.FromArgb(196, 52, 64));
        _quickSell.Click += async (_, _) => await QuickSellAsync();
        _quickBuy = BigTradeButton("ACHETER", Color.FromArgb(34, 160, 92));
        _quickBuy.Click += async (_, _) => await QuickBuyAsync();
        bar.Controls.Add(_quickSell, 1, 0);
        bar.Controls.Add(_quickBuy, 2, 0);
        var side = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, BackColor = PanelColor, Margin = new Padding(8, 0, 0, 0) };
        for (var row = 0; row < 3; row++) side.RowStyles.Add(new RowStyle(SizeType.Percent, 33.3f));
        var aiPlan = CreateButton("✦ Plan des agents IA");
        aiPlan.Dock = DockStyle.Fill;
        aiPlan.AutoSize = false;
        aiPlan.Margin = new Padding(0, 0, 0, 4);
        aiPlan.Enabled = AiAssistVisible;
        _toolTip.SetToolTip(aiPlan, "Remplit stop loss et take profit avec les niveaux que proposent les agents (volatilité du marché, frais compris).");
        aiPlan.Click += (_, _) => ApplyAgentProtectionPlan();
        var ticket = CreateButton("Ticket complet…");
        ticket.Dock = DockStyle.Fill;
        ticket.AutoSize = false;
        ticket.Margin = new Padding(0, 2, 0, 2);
        ticket.Click += async (_, _) => await OpenTradeTicketAsync(_quickProduct);
        var closeAll = CreateButton("Fermer ma position");
        closeAll.Dock = DockStyle.Fill;
        closeAll.AutoSize = false;
        closeAll.Margin = new Padding(0, 4, 0, 0);
        closeAll.Click += async (_, _) => await QuickCloseAsync();
        side.Controls.Add(aiPlan, 0, 0);
        side.Controls.Add(ticket, 0, 1);
        side.Controls.Add(closeAll, 0, 2);
        bar.Controls.Add(side, 3, 0);

        _quickPlan = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Foreground,
            BackColor = PanelColor2,
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Padding(8, 4, 4, 2),
            Text = "Calcul du plan dès le premier cours…",
            AutoEllipsis = true
        };
        bar.Controls.Add(_quickPlan, 0, 1);
        bar.SetColumnSpan(_quickPlan, 4);

        _quickPosition = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Muted,
            Font = new Font("Segoe UI", 10.5f),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        bar.Controls.Add(_quickPosition, 0, 2);
        bar.SetColumnSpan(_quickPosition, 4);
        return bar;
    }

    private void SelectQuickLeverage(int multiple)
    {
        _quickLeverageValue = multiple;
        foreach (var button in _leverageButtons)
        {
            var active = button.Tag is int value && value == multiple;
            button.BackColor = active ? Accent : PanelColor2;
            button.ForeColor = active ? Background : Foreground;
        }
        UpdateQuickPlan();
    }

    private ProtectionInput QuickProtection(bool stop)
    {
        var value = (double)(stop ? _quickStop!.Value : _quickTarget!.Value);
        return new ProtectionInput(true, _quickUnit, _quickUnit == ProtectionUnit.Percent ? value / 100d : value);
    }

    /// <summary>Change l'unité du stop loss et du take profit en gardant les mêmes niveaux (convertis au cours actuel).</summary>
    private void ChangeQuickProtectionUnit()
    {
        if (_quickProtectUnit is null || _quickStop is null || _quickTarget is null) return;
        var unit = _quickProtectUnit.SelectedIndex switch { 1 => ProtectionUnit.Price, 2 => ProtectionUnit.Euros, _ => ProtectionUnit.Percent };
        if (unit == _quickUnit) return;
        var plan = QuickPlan(TradeSide.Long);
        _quickUnit = unit;
        void Set(NumericUpDown numeric, decimal minimum, decimal maximum, int decimals, double value)
        {
            numeric.DecimalPlaces = decimals;
            numeric.Minimum = minimum;
            numeric.Maximum = maximum;
            numeric.Increment = decimals >= 2 ? (decimal)Math.Pow(10, -Math.Min(decimals, 4)) * 10 : 1;
            if (double.IsFinite(value) && value > 0)
                numeric.Value = Math.Clamp((decimal)Math.Round(value, decimals), minimum, maximum);
        }
        var price = plan?.Entry ?? 0;
        var decimalsForPrice = price >= 1000 ? 2 : price >= 1 ? 4 : 8;
        switch (unit)
        {
            case ProtectionUnit.Price:
                Set(_quickStop, 0.00000001m, 100_000_000m, decimalsForPrice, plan?.Stop ?? 0);
                Set(_quickTarget, 0.00000001m, 100_000_000m, decimalsForPrice, plan?.Target ?? 0);
                break;
            case ProtectionUnit.Euros:
                Set(_quickStop, 0.01m, 1_000_000m, 2, Math.Abs(plan?.Loss ?? 0));
                Set(_quickTarget, 0.01m, 1_000_000m, 2, plan?.Gain ?? 0);
                break;
            default:
                Set(_quickStop, 0.01m, 50m, 2, price > 0 && plan is not null ? (1 - plan.Stop / price) * 100 : 2);
                Set(_quickTarget, 0.01m, 100m, 2, price > 0 && plan is not null ? (plan.Target / price - 1) * 100 : 4);
                break;
        }
        if (_quickStopLabel is not null)
            _quickStopLabel.Text = unit switch { ProtectionUnit.Price => "Stop loss (prix €)", ProtectionUnit.Euros => "Stop loss (perte €)", _ => "Stop loss (−%)" };
        if (_quickTargetLabel is not null)
            _quickTargetLabel.Text = unit switch { ProtectionUnit.Price => "Take profit (prix €)", ProtectionUnit.Euros => "Take profit (gain €)", _ => "Take profit (+%)" };
        UpdateQuickPlan();
    }

    private sealed record QuickPlanView(double Entry, double Stop, double Target, double Loss, double Gain, double Exposure,
        double Liquidation, IReadOnlyList<string> Errors);

    /// <summary>Plan chiffré d'un achat (Long) ou d'une vente à découvert (Short) avec les réglages actuels.</summary>
    private QuickPlanView? QuickPlan(TradeSide side)
    {
        if (_quickQuote is not { Bid: > 0, Ask: > 0 } quote || _quickAmount is null || _quickStop is null || _quickTarget is null) return null;
        var amount = (double)_quickAmount.Value;
        if (_quickLeverageValue <= 1 && side == TradeSide.Long)
        {
            var request = new TradeTicketRequest(_quickProduct, TicketOrderType.Market, amount, quote.Ask, quote.Bid, null,
                QuickProtection(true), QuickProtection(false));
            var spot = TradeTicketCalculator.Plan(request, _portfolio.Costs, Math.Max(_portfolio.Cash, amount), _riskSettings.MinimumOrderAmount);
            return new QuickPlanView(spot.EstimatedFill, spot.StopPrice, spot.TargetPrice, spot.LossAtStop, spot.GainAtTarget, amount, 0, spot.Errors);
        }
        var plan = LeverageTicketCalculator.Plan(side, amount, _quickLeverageValue, quote.Bid, quote.Ask,
            QuickProtection(true), QuickProtection(false), _demoLeverage.Settings, Math.Max(_demoLeverage.Cash, amount),
            _riskSettings.MinimumOrderAmount);
        return new QuickPlanView(plan.EntryPrice, plan.StopPrice, plan.TargetPrice, plan.LossAtStop, plan.GainAtTarget,
            plan.Exposure, plan.LiquidationPrice, plan.Errors);
    }

    /// <summary>Résumé lisible : mise, exposition, liquidation, et pour chaque sens le stop et l'objectif en prix, % et €.</summary>
    private void UpdateQuickPlan()
    {
        if (_quickPlan is null || _quickPlan.IsDisposed) return;
        var culture = CultureInfo.CurrentCulture;
        string Line(TradeSide side)
        {
            var plan = QuickPlan(side);
            var label = side == TradeSide.Long ? "ACHAT" : "VENTE";
            if (plan is null) return $"{label} : en attente du cours…";
            if (plan.Errors.Count > 0) return $"{label} : {plan.Errors[0]}";
            string Pct(double price) => (price / plan.Entry - 1).ToString("+0.00 %;-0.00 %", culture);
            var liquidation = plan.Liquidation > 0
                ? $" • liquidation ≈ {FormatPrice(plan.Liquidation)} € ({Pct(plan.Liquidation)})"
                : "";
            return $"{label} x{_quickLeverageValue:0} à {FormatPrice(plan.Entry)} € : position {plan.Exposure:N2} €{liquidation}  |  " +
                   $"stop {FormatPrice(plan.Stop)} € ({Pct(plan.Stop)}) ⇒ {plan.Loss:+0.00;-0.00} €  |  " +
                   $"objectif {FormatPrice(plan.Target)} € ({Pct(plan.Target)}) ⇒ {plan.Gain:+0.00;-0.00} €";
        }
        var margin = _quickAmount is null ? 0 : (double)_quickAmount.Value;
        _quickPlan.Text = Line(TradeSide.Long) + "\n" + Line(TradeSide.Short) + "\n" +
                          $"Mise {margin:N2} € × levier x{_quickLeverageValue:0} • gains et pertes estimés frais d'achat et de revente compris • argent fictif";
    }

    /// <summary>Assistance IA : stop loss et take profit des agents (volatilité journalière, objectif ≥ 2 × perte nette).</summary>
    private void ApplyAgentProtectionPlan()
    {
        if (!AiAssistVisible || _quickStop is null || _quickTarget is null || _quickProtectUnit is null) return;
        var settings = AgentTraderSettings.ForProfile(_agentProfile);
        var (stop, target) = settings.ProtectionFor(DailyVolatility(_quickProduct), _portfolio.Costs.RoundTripRate);
        _quickProtectUnit.SelectedIndex = 0;
        _quickStop.Value = Math.Clamp((decimal)Math.Round(stop * 100, 2), _quickStop.Minimum, _quickStop.Maximum);
        _quickTarget.Value = Math.Clamp((decimal)Math.Round(target * 100, 2), _quickTarget.Minimum, _quickTarget.Maximum);
        _status.Text = $"Plan des agents appliqué sur {_quickProduct} : stop loss −{stop:P1}, take profit +{target:P1} (selon la volatilité du marché, frais compris).";
        UpdateQuickPlan();
    }

    private static NumericUpDown QuickNumeric(int decimals, double minimum, double maximum, double value)
    {
        var numeric = new NumericUpDown
        {
            Dock = DockStyle.Fill,
            DecimalPlaces = decimals,
            Minimum = (decimal)minimum,
            Maximum = (decimal)maximum,
            Increment = decimals > 0 ? 0.1m : 1m,
            BackColor = PanelColor2,
            ForeColor = Foreground,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
            ThousandsSeparator = true
        };
        numeric.Value = Math.Clamp((decimal)Math.Round(value, decimals), numeric.Minimum, numeric.Maximum);
        return numeric;
    }

    private static Label QuickLabel(string text, Color color) => new()
    {
        Text = text,
        Dock = DockStyle.Fill,
        ForeColor = color,
        TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold)
    };

    private static Button BigTradeButton(string text, Color color)
    {
        // Bouton jamais « focusable » : une frappe clavier ne peut pas déclencher un achat ou une vente.
        var button = new NoFocusButton
        {
            Text = text,
            Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat,
            BackColor = color,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 14, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(8, 0, 0, 0),
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }

    private async Task StartQuickProductAsync()
    {
        _fastTimer.Stop();
        _quickQuote = null;
        _tickChart.Reset(_quickProduct);
        UpdateQuickPosition();
        try
        {
            if (IsTraditional(_quickProduct))
            {
                var product = _quickProduct;
                await FetchAssetQuoteAsync(product, _lifetimeCts.Token);
                if (_tickChart.Product == product && _assetSnapshots.TryGetValue(product, out var snapshot))
                {
                    var count = snapshot.RecentEuros.Count;
                    _tickChart.Seed(snapshot.RecentEuros.Select((price, index) =>
                        (snapshot.LastTradeUtc.AddMinutes(-5 * (count - 1 - index)), price)));
                }
                if (_currentPageIndex == QuickTradePageIndex) _fastTimer.Start();
                // Les vraies bougies de la période choisie (sinon on voyait les points toutes les 5 min).
                _ = LoadChartCandlesAsync(_tickChart.Period);
                await FastTickAsync();
                return;
            }
#if !NEWUI
            // (Trader IA 3 : inutile, les bougies de la période sont chargées juste après.)
            await WaitForCoinbaseHistoryAsync(_lifetimeCts.Token);
            var candles = await _tradingClient.GetCandlesAsync(_quickProduct, 60, 180, _lifetimeCts.Token);
            if (_tickChart.Product == _quickProduct)
                _tickChart.Seed(candles.Select(candle =>
                    (DateTimeOffset.FromUnixTimeSeconds(candle.UnixTime), candle.Close)));
#endif
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception) when (IsCoinbaseLimit(exception))
        {
            // Trop de demandes : pause commune, le graphique se remplit avec les cours en direct.
            PauseCoinbaseHistory();
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, $"Historique mode rapide {_quickProduct}");
        }
        if (_currentPageIndex == QuickTradePageIndex) _fastTimer.Start();
#if NEWUI
        // Aussi en direct : les bougies de 1 min donnent le point de départ de la fenêtre.
        _ = LoadChartCandlesAsync(_tickChart.Period);
#else
        if (!_tickChart.Period.Live) _ = LoadChartCandlesAsync(_tickChart.Period);
#endif
        await FastTickAsync();
    }

    private async Task SelectChartPeriodAsync(ChartPeriod period)
    {
        _tickChart.Period = period;
        foreach (var other in _intervalButtons)
        {
            var active = other.Tag is ChartPeriod value && value.Label == period.Label;
            other.BackColor = active ? Accent : PanelColor2;
            other.ForeColor = active ? Background : Foreground;
#if NEWUI
            other.FlatAppearance.BorderColor = active ? Accent : Border;
#endif
        }
#if NEWUI
        await LoadChartCandlesAsync(period);
#else
        if (!period.Live || IsTraditional(_quickProduct)) await LoadChartCandlesAsync(period);
#endif
    }

    /// <summary>
    /// Bougies de la période choisie, en euros. Crypto : Coinbase (regroupées pour 4 h, semaine, mois, année),
    /// Yahoo pour les longues périodes quand il connaît la paire. Autres marchés : Yahoo converti en euros.
    /// </summary>
    private async Task LoadChartCandlesAsync(ChartPeriod period)
    {
        var product = _quickProduct;
        _tickChart.Loading = true;
        _tickChart.SetCandles(Array.Empty<Candle>());
        _tickChart.Loading = true;
#if NEWUI
        _tickChart.EndsAtLastCandle = IsTraditional(product);
#endif
        _tickChart.Invalidate();
        try
        {
            IReadOnlyList<Candle> candles = Array.Empty<Candle>();
            if (IsTraditional(product) && TraditionalMarkets.TryGet(product, out var asset))
            {
                var (currency, raw) = await _assetClient.GetCandlesAsync(asset.Symbol, period.YahooInterval, period.YahooRange, _lifetimeCts.Token);
                candles = raw.Select(candle => ToEurosCandle(candle, currency)).Where(candle => candle is not null).Select(candle => candle!).ToList();
                if (ChartPeriods.NeedsYahooAggregation(period)) candles = ChartPeriods.Aggregate(candles, period);
            }
            else
            {
                if (period.Bucket >= TimeSpan.FromDays(7))
                {
                    // Plus de 600 jours d'historique : Yahoo connaît les grandes paires en euros (BTC-EUR…).
#if NEWUI
                    // Yahoo lent ou muet : au bout de 8 s on passe à Coinbase (fini les « Chargement… » qui durent).
                    try
                    {
                        using var yahooTimeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                        yahooTimeout.CancelAfter(TimeSpan.FromSeconds(8));
                        var (currency, raw) = await _assetClient.GetCandlesAsync(product, period.YahooInterval, period.YahooRange, yahooTimeout.Token);
                        if (currency.Equals("EUR", StringComparison.OrdinalIgnoreCase) && raw.Count >= 2)
                            candles = ChartPeriods.NeedsYahooAggregation(period) ? ChartPeriods.Aggregate(raw, period) : raw;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException || !_lifetimeCts.IsCancellationRequested)
                    {
                        // Yahoo indisponible : bougies Coinbase juste en dessous, sans fenêtre d'erreur.
                    }
#else
                    var (currency, raw) = await _assetClient.GetCandlesAsync(product, period.YahooInterval, period.YahooRange, _lifetimeCts.Token);
                    if (currency.Equals("EUR", StringComparison.OrdinalIgnoreCase) && raw.Count >= 2)
                        candles = ChartPeriods.NeedsYahooAggregation(period) ? ChartPeriods.Aggregate(raw, period) : raw;
#endif
                }
                if (candles.Count < 2)
                {
#if NEWUI
                    // Coinbase en pause (trop de demandes) : on le dit et on réessaie seul, au lieu de « pas assez d'historique ».
                    IReadOnlyList<Candle> raw = Array.Empty<Candle>();
                    for (var attempt = 0; attempt < 2; attempt++)
                    {
                        if (CoinbaseHistoryPaused)
                        {
                            _tickChart.LoadingText = "Coinbase demande une courte pause : le graphique revient tout seul dans un instant…";
                            _tickChart.Invalidate();
                            await WaitForCoinbaseHistoryAsync(_lifetimeCts.Token);
                            if (product != _quickProduct || _tickChart.Period.Label != period.Label) return;
                        }
                        try
                        {
                            raw = await _tradingClient.GetCandlesAsync(product, period.CoinbaseGranularity, period.CoinbaseCount, _lifetimeCts.Token);
                            break;
                        }
                        catch (Exception exception) when (attempt == 0 && IsCoinbaseLimit(exception))
                        {
                            PauseCoinbaseHistory();
                        }
                    }
#else
                    var raw = await _tradingClient.GetCandlesAsync(product, period.CoinbaseGranularity, period.CoinbaseCount, _lifetimeCts.Token);
#endif
                    candles = ChartPeriods.NeedsCoinbaseAggregation(period) ? ChartPeriods.Aggregate(raw, period) : raw;
                }
            }
            if (product == _quickProduct && _tickChart.Period.Label == period.Label)
            {
                _tickChart.SetCandles(candles);
                UpdateQuickPosition();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, $"Bougies {period.Label} {product}");
            if (product == _quickProduct && _tickChart.Period.Label == period.Label)
            {
                _tickChart.SetCandles(Array.Empty<Candle>());
#if NEWUI
                _tickChart.EmptyText = "Graphique indisponible pour l'instant (Coinbase ne répond pas) : rechoisis la période dans un moment.";
                _tickChart.Invalidate();
#endif
            }
        }
    }

    private Candle? ToEurosCandle(Candle candle, string currency)
    {
        double Convert(double value) => TraditionalMarkets.ToEuros(value, currency, _eurUsd);
        var close = Convert(candle.Close);
        if (!double.IsFinite(close) || close <= 0) return null;
        return candle with { Open = Convert(candle.Open), High = Convert(candle.High), Low = Convert(candle.Low), Close = close };
    }

    private async Task FastTickAsync()
    {
        if (_currentPageIndex != QuickTradePageIndex)
        {
            _fastTimer.Stop();
            return;
        }
        if (_fastTickRunning) return;
        _fastTickRunning = true;
        try
        {
            var product = _quickProduct;
            var quote = await FetchTradingQuoteAsync(product, _lifetimeCts.Token);
            if (quote is null || product != _quickProduct) return;
            _quickQuote = quote;
            _tickChart.AddTick(quote.TimestampUtc, quote.Mid);
            var merged = new Dictionary<string, MarketQuote>(_quotes, StringComparer.OrdinalIgnoreCase);
            if (_quotes.TryGetValue(product, out var existing))
                quote = quote with
                {
                    MirrorMid = existing.MirrorMid,
                    MirrorSource = existing.MirrorSource,
                    SecondaryMirrorMid = existing.SecondaryMirrorMid,
                    SecondaryMirrorSource = existing.SecondaryMirrorSource
                };
            merged[product] = quote;
            _quotes = merged;
            RecordPrice(product, quote.Mid);
            EvaluateLimitOrders(merged);
            MarkLeverageBooks(merged);
            if (DateTimeOffset.UtcNow.Second % 20 == 0) await RefreshDepthIfStaleAsync(product);
            UpdateQuickAgents();
            UpdateQuickPrice();
            UpdateQuickPosition();
            UpdateQuickPlan();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Mode rapide");
        }
        finally
        {
            _fastTickRunning = false;
        }
    }

    private void UpdateQuickPrice()
    {
        if (_quickPrice is null || _quickPrice.IsDisposed || _quickQuote is null) return;
        var ticker = _tickers.FirstOrDefault(item => item.Product.Equals(_quickProduct, StringComparison.OrdinalIgnoreCase));
        var change = ticker is null ? "" : "   " + ticker.Change24hFraction.ToString("+0.00 %;-0.00 %;0.00 %", CultureInfo.CurrentCulture) + " (24 h)";
        // Cours ancien (marché fermé, week-end) : jour et heure du dernier cours, pas une heure trompeuse.
        var quoteTime = _quickQuote.TimestampUtc.ToLocalTime();
        var closed = IsTraditional(_quickProduct) && !IsOpenNow(_quickProduct);
        var when = DateTimeOffset.Now - quoteTime > TimeSpan.FromMinutes(30) || closed
            ? (closed ? "marché fermé • " : "") + "dernier cours " +
              (quoteTime.Date == DateTime.Now.Date ? $"à {quoteTime:HH:mm}" : quoteTime.ToString("ddd d MMM 'à' HH:mm", CultureInfo.CurrentCulture))
            : quoteTime.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        _quickPrice.Text = $"{FormatPrice(_quickQuote.Mid)} €{change}   •   {when}";
        _tickChart.ClosedNote = closed ? "Marché fermé" : null;
        _quickPrice.ForeColor = ticker is null || ticker.Change24hFraction >= 0 ? Positive : Negative;
        if (_quickBuy is not null) _quickBuy.Text = $"ACHETER\n{FormatPrice(_quickQuote.Ask)} €";
        if (_quickSell is not null) _quickSell.Text = $"VENDRE\n{FormatPrice(_quickQuote.Bid)} €";
    }

    private void UpdateQuickPosition()
    {
        var position = _portfolio.Positions.FirstOrDefault(item =>
            item.Product.Equals(_quickProduct, StringComparison.OrdinalIgnoreCase));
        var leveraged = _demoLeverage.Positions.FirstOrDefault(item =>
            item.Product.Equals(_quickProduct, StringComparison.OrdinalIgnoreCase));
        _tickChart.EntryPrice = position?.EntryPrice ?? leveraged?.EntryPrice ?? 0;
        _tickChart.StopPrice = position?.StopPrice ?? leveraged?.StopPrice ?? 0;
        _tickChart.TargetPrice = position?.TargetPrice ?? leveraged?.TargetPrice ?? 0;
        _tickChart.Invalidate();
        if (_quickPosition is null || _quickPosition.IsDisposed) return;
        if (position is null && leveraged is not null)
        {
            _quickPosition.Text =
                $"Position {(leveraged.Side == TradeSide.Long ? "ACHAT" : "VENTE")} x{leveraged.Leverage:0} : mise {FormatMoney(leveraged.Margin)}, " +
                $"entrée {FormatPrice(leveraged.EntryPrice)} €  •  résultat latent {FormatProfitLoss(leveraged.UnrealizedProfitLoss)}  •  " +
                $"liquidation {FormatPrice(leveraged.LiquidationPrice)} €  •  « Fermer ma position » pour clôturer.";
            _quickPosition.ForeColor = leveraged.UnrealizedProfitLoss >= 0 ? Positive : Negative;
            return;
        }
        if (position is null)
        {
            _quickPosition.Text =
                $"Aucune position sur {_quickProduct}  •  argent fictif disponible : {FormatMoney(_portfolio.Cash)}  •  " +
                "ACHETER ou VENDRE ouvre la position tout de suite.";
            _quickPosition.ForeColor = Muted;
            return;
        }
        var bid = _quickQuote?.Bid ?? position.CurrentPrice;
        var debit = position.Quantity * position.EntryPrice + position.EntryFee;
        var result = TradeTicketCalculator.NetResult(bid, position.Quantity, debit, _portfolio.Costs);
        _quickPosition.Text =
            $"Position : {position.Quantity.ToString("0.########", CultureInfo.CurrentCulture)} {_quickProduct.Split('-')[0]} " +
            $"achetée {FormatPrice(position.EntryPrice)} €  •  résultat net si vente maintenant : {FormatProfitLoss(result)}  •  " +
            $"stop {FormatPrice(position.StopPrice)} €  •  objectif {FormatPrice(position.TargetPrice)} €  •  VENDRE ferme la position.";
        _quickPosition.ForeColor = result >= 0 ? Positive : Negative;
    }

    private void UpdateQuickAgents()
    {
        if (_quickAgentCards is null || _quickAgentCards.IsDisposed) return;
        if (!AiAssistVisible)
        {
            // Contrôle manuel : aucun avis des agents, vous décidez seul.
            _quickAgentCards.SetCards(Array.Empty<CardListControl.Card>());
            UpdateQuickMarketSheet();
            if (_quickAgentSummary is not null)
            {
                _quickAgentSummary.Text = "✋ Contrôle manuel : les agents IA restent en retrait. " +
                                          "Choisissez « Manuel + assistance IA » en haut pour voir leur avis.";
                _quickAgentSummary.ForeColor = Muted;
            }
            return;
        }
        var verdict = EvaluateAgents(_quickProduct);
        _quickAgentCards.SetCards(AgentCards(verdict));
        UpdateQuickMarketSheet();
        if (_quickAgentSummary is not null)
        {
            _quickAgentSummary.Text = "🤖 " + verdict.Summary;
            _quickAgentSummary.ForeColor = StanceColor(verdict.Stance) == Muted ? Gold : StanceColor(verdict.Stance);
        }
    }

    private double QuickLeverage => _quickLeverageValue;

    private async Task QuickLeveragedAsync(TradeSide side)
    {
        if (!ManualTradingAllowed(_quickProduct) || _quickAmount is null || _quickStop is null || _quickTarget is null) return;
        var quote = await FetchTradingQuoteAsync(_quickProduct, _lifetimeCts.Token);
        if (quote is null || !quote.IsFresh(DateTimeOffset.UtcNow, MaximumQuoteAge))
        {
            MessageBox.Show("Cours Coinbase indisponible pour le moment.", "Trader IA", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var plan = LeverageTicketCalculator.Plan(side, (double)_quickAmount.Value, QuickLeverage, quote.Bid, quote.Ask,
            QuickProtection(true), QuickProtection(false),
            _demoLeverage.Settings, _demoLeverage.Cash, _riskSettings.MinimumOrderAmount);
        if (!plan.IsValid)
        {
            MessageBox.Show(string.Join("\n", plan.Errors), "Trader IA — ordre refusé", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        ExecuteLeveragedTicket(_quickProduct, plan, quote, _demoLeverage, "Démo");
    }

    private async Task QuickSellAsync()
    {
        var holdsSpot = _portfolio.Positions.Any(position => position.Product.Equals(_quickProduct, StringComparison.OrdinalIgnoreCase));
        if (holdsSpot && QuickLeverage <= 1)
        {
            await SellProductAsync(_quickProduct, false);
            return;
        }
#if NEWUI
        await OpenQuickOrderWindowAsync(TradeSide.Short);
        return;
#else
        await QuickLeveragedAsync(TradeSide.Short);
#endif
    }

    private async Task QuickCloseAsync()
    {
        var leveraged = _demoLeverage.Positions
            .Where(position => position.Product.Equals(_quickProduct, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var position in leveraged) await CloseLeveragedAsync(_demoLeverage, position, false);
        if (_portfolio.Positions.Any(position => position.Product.Equals(_quickProduct, StringComparison.OrdinalIgnoreCase)))
            await SellProductAsync(_quickProduct, false);
        else if (leveraged.Count == 0)
            _status.Text = $"Aucune position ouverte sur {_quickProduct}.";
    }

    private async Task QuickBuyAsync()
    {
#if NEWUI
        // Trader IA 3 : fenêtre « avant d'acheter » avec l'effet du stop, de l'objectif et du levier.
        await OpenQuickOrderWindowAsync(TradeSide.Long);
#else
        if (QuickLeverage > 1)
        {
            await QuickLeveragedAsync(TradeSide.Long);
            return;
        }
        if (!ManualTradingAllowed(_quickProduct) || _quickAmount is null || _quickStop is null || _quickTarget is null) return;
        var quote = _quickQuote ?? await FetchTradingQuoteAsync(_quickProduct, _lifetimeCts.Token);
        if (quote is null)
        {
            MessageBox.Show("Cours Coinbase indisponible pour le moment.", "Trader IA",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var request = new TradeTicketRequest(
            _quickProduct, TicketOrderType.Market, (double)_quickAmount.Value, quote.Ask, quote.Bid, null,
            QuickProtection(true), QuickProtection(false));
        var plan = TradeTicketCalculator.Plan(request, _portfolio.Costs, _portfolio.Cash, _riskSettings.MinimumOrderAmount);
        if (!plan.IsValid)
        {
            MessageBox.Show(string.Join("\n", plan.Errors), "Trader IA — ordre refusé",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        await ExecuteTicketAsync(request, plan, 0);
#endif
    }

    // ---------------------------------------------------------------- Moniteur IA

    private Control BuildMonitorPage()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 6, ColumnCount = 1, BackColor = Background };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 20));

        layout.Controls.Add(BuildAgentFeedHeader(), 0, 0);
        layout.Controls.Add(BuildAgentFeedList(), 0, 1);

        layout.Controls.Add(SectionHeader(
            "MOUVEMENTS RAPIDES",
            "Chutes et hausses de plus de 1,5 % en 15 min, rebonds et replis, sur tous les marchés Coinbase en euros. Clic : mode rapide."), 0, 2);
        _monitorCards = new CardListControl
        {
            Dock = DockStyle.Top,
            EmptyText = "Aucun mouvement rapide depuis l’ouverture. Le moniteur surveille tous les marchés en continu."
        };
        _monitorCards.CardClicked += card =>
        {
            if (card.Tag is not MarketMoveEvent move) return;
            _quickProduct = move.Product;
            ShowPage(QuickTradePageIndex);
        };
        var movesScroll = new PagedHost(_monitorCards, CardListControl.RowHeight);
        layout.Controls.Add(movesScroll, 0, 3);

        layout.Controls.Add(SectionHeader(
            "ORDRES LIMITÉS EN ATTENTE",
            "Argent fictif. Exécutés quand le prix vendeur atteint la limite ; valables 24 h, appli ouverte. Clic : annuler."), 0, 4);
        _limitOrderCards = new CardListControl
        {
            Dock = DockStyle.Top,
            EmptyText = "Aucun ordre limité. Créez-en un depuis le ticket d’ordre (onglet « Ordre limité »)."
        };
        _limitOrderCards.CardClicked += card =>
        {
            if (card.Tag is not PaperLimitOrder order) return;
            if (MessageBox.Show(
                    $"Annuler l’ordre limité {order.Product} à {FormatPrice(order.LimitPrice)} € ?",
                    "Trader IA — ordre limité", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _limitOrders.Cancel(order.Id);
            AppendJournal($"Ordre limité annulé : {order.Product} à {FormatPrice(order.LimitPrice)} €.");
            RefreshMonitorGrids();
        };
        var ordersScroll = new PagedHost(_limitOrderCards, CardListControl.RowHeight);
        layout.Controls.Add(ordersScroll, 0, 5);

        RefreshMonitorGrids();
        return layout;
    }

    private Control SectionHeader(string title, string subtitle)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Background, Padding = new Padding(4, 4, 0, 0) };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            ForeColor = Gold,
            Font = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold)
        }, 0, 0);
        panel.Controls.Add(new Label
        {
            Text = subtitle,
            Dock = DockStyle.Fill,
            ForeColor = Muted,
            Font = new Font("Segoe UI", 9f),
            AutoEllipsis = true
        }, 0, 1);
        return panel;
    }

    private CardListControl? _monitorCards;
    private CardListControl? _limitOrderCards;

    private void RefreshMonitorGrids()
    {
        var culture = CultureInfo.CurrentCulture;
        if (_monitorCards is not null && !_monitorCards.IsDisposed)
        {
            var held = _portfolio.Positions.Select(position => position.Product).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _monitorCards.SetCards(_moveMonitor.Events.Take(200).Select(move =>
            {
                var falling = move.Kind is MarketMoveKind.RapidDrop or MarketMoveKind.PullbackFromHigh;
                var color = falling ? Negative : Positive;
                return new CardListControl.Card(
                    move.At.ToLocalTime().ToString("HH:mm:ss", culture),
                    move.Product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase) +
                    (held.Contains(move.Product) ? "   •   en position" : ""),
                    move.Label,
                    color,
                    move.ChangeFraction.ToString("+0.00 %;-0.00 %", culture),
                    color,
                    $"prix {FormatPrice(move.Price)} €",
                    move);
            }).ToList());
        }
        if (_limitOrderCards is not null && !_limitOrderCards.IsDisposed)
        {
            _limitOrderCards.SetCards(_limitOrders.Orders.Select(order => new CardListControl.Card(
                order.CreatedAt.ToLocalTime().ToString("HH:mm:ss", culture),
                order.Product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase) + "   •   " + FormatMoney(order.Amount),
                "Achat si le prix descend à " + FormatPrice(order.LimitPrice) + " €",
                Gold,
                FormatPrice(order.LimitPrice) + " €",
                Foreground,
                (order.StopLossFraction > 0 ? "stop −" + order.StopLossFraction.ToString("P2", culture) : "sans stop") +
                "  •  " +
                (order.TakeProfitFraction > 0 ? "objectif +" + order.TakeProfitFraction.ToString("P2", culture) : "sans objectif") +
                "  •  expire " + order.ExpiresAt.ToLocalTime().ToString("dd/MM HH:mm", culture),
                order)).ToList());
        }
    }
}

/// <summary>Bouton qui ne prend jamais le focus clavier (ACHETER / VENDRE du mode rapide).</summary>
internal sealed class NoFocusButton : Button
{
    public NoFocusButton()
    {
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    protected override bool ProcessMnemonic(char charCode) => false;
}
