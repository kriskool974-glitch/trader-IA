using System.Globalization;
using System.Text.Json;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Levier fictif (achat / vente à découvert), comptes Réel / Démo / Agents IA,
/// agents IA sur chaque écran et copie des positions des agents. Argent fictif uniquement.
/// </summary>
public sealed partial class MainForm
{
    private const int AccountsPageIndex = 17;
    private const int MaximumPriceHistory = 240;
    private static readonly TimeSpan DepthCacheAge = TimeSpan.FromSeconds(60);

    private readonly LeveragedPaperBook _demoLeverage = new("Démo", 10_000);
    private readonly LeveragedPaperBook _agentBook = new("Agents IA", 10_000);
    private AgentTraderSettings _agentTraderSettings = AgentTraderSettings.Prudent;
    private string _agentProfile = AgentTraderSettings.PrudentProfile;
    // Fil en direct : ce que l'agent trader pense de chaque marché surveillé, même s'il n'entre pas.
    private readonly Dictionary<string, AgentWatchStatus> _agentStatuses = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _agentStatusesAt;
    // Barrière vers le vrai compte Coinbase : verrouillée, mode fictif (décision : fictif d'abord, réel plus tard).
    private readonly LiveExecutionGate _liveGate = new();
    private readonly Dictionary<string, DateTimeOffset> _agentLastTrade = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<double>> _priceHistory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (OrderBookDepth Depth, DateTimeOffset At)> _depthCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _agentTradingEnabled;
    private bool _agentCycleRunning;
    private string _accountTab = "Démo";
    private CardListControl? _quickAgentCards;
    private Label? _quickAgentSummary;

    private static string LeverageStatePath => Path.Combine(
        AppPaths.DataRoot, "leverage-v1.json");

    // Trader AI V2 : droit de veto des IA en observation (ne change aucun ordre).
    private static string VetoJournalPath => Path.Combine(AppPaths.DataRoot, "veto-ia-observation.json");
    private readonly AiVetoJournal _vetoJournal = new();

    private void LoadVetoJournal()
    {
        try
        {
            if (File.Exists(VetoJournalPath))
                _vetoJournal.Import(JsonSerializer.Deserialize<List<ShadowVetoEntry>>(File.ReadAllText(VetoJournalPath), JsonFiles.Compact));
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Lecture du veto des IA (observation)");
        }
    }

    private void SaveVetoJournal()
    {
        if (CaptureMode) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(VetoJournalPath)!);
            var temporary = VetoJournalPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_vetoJournal.Export(), JsonFiles.Indented));
            File.Move(temporary, VetoJournalPath, true);
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Sauvegarde du veto des IA (observation)");
        }
    }

    /// <summary>
    /// Veto en observation : complète l'avis des IA sur les achats récents et le résultat des achats revendus,
    /// et l'écrit dans le journal. Les ordres de l'agent trader ne changent pas.
    /// </summary>
    private void UpdateVetoObservation(DateTimeOffset now)
    {
        var changed = false;
        foreach (var product in _vetoJournal.PendingProducts.ToList())
        {
            var verdict = _council.Enabled ? _council.Verdict(product, now) : null;
            foreach (var entry in _vetoJournal.ResolveAdvice(product, verdict, now))
            {
                changed = true;
                AppendJournal(entry.Advice switch
                {
                    ShadowVetoAdvice.Veto => $"Veto des IA (observation) : les IA auraient BLOQUÉ l'achat {entry.Product} à {FormatPrice(entry.EntryPrice)} € — {entry.AiSummary}",
                    ShadowVetoAdvice.NoVeto => $"Veto des IA (observation) : les IA n'auraient pas bloqué l'achat {entry.Product} — {entry.AiSummary}",
                    _ => $"Veto des IA (observation) : pas d'avis des IA à temps pour l'achat {entry.Product} (non compté)."
                });
            }
        }
        foreach (var entry in _vetoJournal.Reconcile(_agentBook.Trades))
        {
            changed = true;
            if (entry.Advice == ShadowVetoAdvice.Veto)
                AppendJournal($"Veto des IA (observation) : l'achat {entry.Product} que les IA auraient bloqué est revendu, " +
                              $"résultat {FormatProfitLoss(entry.NetProfitLoss ?? 0)} ({((entry.NetProfitLoss ?? 0) < 0 ? "veto utile" : "veto nuisible")}). " +
                              _vetoJournal.Describe());
        }
        if (changed) SaveVetoJournal();
    }

    private sealed record LeverageFileState(LeveragedBookState Demo, LeveragedBookState Agents, bool AgentTradingEnabled,
        AgentLearningState? Learning = null, string? AgentProfile = null, List<string>? Favorites = null, bool GuideSeen = false,
        string? ControlMode = null);

    // Les agents se notent eux-mêmes : chaque avis est vérifié 30 min plus tard et change leur poids.
    private readonly AgentPerformanceTracker _agentLearning = new(perAgentHorizons: true);

    private void LoadLeverageState()
    {
        try
        {
            if (!File.Exists(LeverageStatePath)) return;
            var state = JsonSerializer.Deserialize<LeverageFileState>(File.ReadAllText(LeverageStatePath), JsonFiles.Compact);
            if (state is null) return;
            _demoLeverage.TryRestore(state.Demo);
            _agentBook.TryRestore(state.Agents);
            _agentTradingEnabled = state.AgentTradingEnabled;
            _agentLearning.TryRestore(state.Learning);
            SetAgentProfile(state.AgentProfile, false);
            _guideSeen = state.GuideSeen;
            _savedControlMode = state.ControlMode;
            if (state.Favorites is { Count: > 0 } favorites)
            {
                _favoriteProducts.Clear();
                foreach (var product in favorites.Where(product => !string.IsNullOrWhiteSpace(product)).Take(200))
                    _favoriteProducts.Add(product.Trim());
            }
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Lecture des comptes à levier");
        }
    }

    private void SaveLeverageState()
    {
        if (CaptureMode) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LeverageStatePath)!);
            var state = new LeverageFileState(_demoLeverage.Export(), _agentBook.Export(), _agentTradingEnabled,
                _agentLearning.Export(), _agentProfile, _favoriteProducts.OrderBy(product => product).ToList(), _guideSeen,
                _controlMode.ToString());
            var temporary = LeverageStatePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(state, JsonFiles.Indented));
            File.Move(temporary, LeverageStatePath, true);
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Sauvegarde des comptes à levier");
        }
    }

    // ---------------------------------------------------------------- données des agents

    private void RecordPrice(string product, double price)
    {
        if (!double.IsFinite(price) || price <= 0) return;
        if (!_priceHistory.TryGetValue(product, out var history))
            _priceHistory[product] = history = new List<double>();
        history.Add(price);
        if (history.Count > MaximumPriceHistory) history.RemoveRange(0, history.Count - MaximumPriceHistory);
    }

    private AgentVerdict EvaluateAgents(string product, OrderBookDepth? depth = null)
    {
        if (depth is not null) _depthCache[product] = (depth, DateTimeOffset.UtcNow);
        var cachedDepth = _depthCache.TryGetValue(product, out var cached) &&
                          DateTimeOffset.UtcNow - cached.At < DepthCacheAge * 3
            ? cached.Depth
            : null;
        var ticker = _tickers.FirstOrDefault(item => item.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
        var crowd = CrowdData(product);
        var context = new AgentContext(
            product,
            _priceHistory.TryGetValue(product, out var history) ? history.ToList() : Array.Empty<double>(),
            cachedDepth is null ? null : BookSentiment.FromDepth(cachedDepth),
            _quotes.TryGetValue(product, out var quote) ? quote : null,
            _latest.FirstOrDefault(result => result.Product.Equals(product, StringComparison.OrdinalIgnoreCase)),
            _moveMonitor.Events,
            ticker?.Change24hFraction ?? 0,
            _demoLeverage.Positions.FirstOrDefault(position => position.Product.Equals(product, StringComparison.OrdinalIgnoreCase)),
            _portfolio.Positions.FirstOrDefault(position => position.Product.Equals(product, StringComparison.OrdinalIgnoreCase)),
            _portfolio.Costs.RoundTripRate,
            MarketBreadth(),
            DailyCloses(product),
            AnalystOpinion(product),
            crowd.FearGreed,
            crowd.Funding,
            TrendHoldFor(product));
        var weights = _agentLearning.Weights();
        var council = AgentCouncil.Evaluate(context, weights);
        // Pyramide : spécialistes → chef de la classe d'actifs → stratège → gardien du risque.
        var known = TraditionalMarkets.TryGet(product, out var asset);
        var assetClass = known ? asset.Class : AssetClass.Crypto;
        var news = NewsAgent.Evaluate(product, known ? asset.Name : null, _news, DateTimeOffset.UtcNow);
        var open = !known || _assetSnapshots.TryGetValue(product, out var snapshot) && snapshot.IsOpen;
        var hierarchy = AgentHierarchy.Decide(council, assetClass, news, open, weights);
        _lastHierarchy[product] = hierarchy;
        RequestAnalystIfUseful(product, hierarchy);
        var verdict = hierarchy.Final;
        if (quote is not null && quote.Bid > 0 && quote.Ask > 0)
            _agentLearning.Record(product, verdict, (quote.Bid + quote.Ask) / 2, DateTimeOffset.UtcNow);
        return verdict;
    }

    private readonly Dictionary<string, (IReadOnlyList<double> Closes, DateTimeOffset At)> _dailyCloses =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dailyLoading = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (IReadOnlyList<Candle> Candles, DateTimeOffset At)> _trendCandles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _trendLoading = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, (TrendHoldState? State, DateTimeOffset CandlesAt, DateTimeOffset At)> _trendStates =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Règle V2 : état de la détention filtrée sur les bougies closes. BTC / ETH : bougies de 6 h publiques Coinbase
    /// (~500 jours, rechargées toutes les 30 min). Actions, ETF, indices validés : bougies d'un jour Yahoo (5 ans,
    /// rechargées toutes les 2 h). Le calcul (choix des réglages) est gardé 5 min : il ne change qu'à chaque nouvelle bougie.
    /// </summary>
    private TrendHoldState? TrendHoldFor(string product)
    {
        if (!TrendHold.IsValidated(product)) return null;
        var now = DateTimeOffset.UtcNow;
        var cached = _trendCandles.TryGetValue(product, out var entry) ? entry : default;
        var refresh = TrendHold.IsDaily(product) ? TimeSpan.FromHours(2) : TimeSpan.FromMinutes(30);
        if ((cached.Candles is null || now - cached.At > refresh) && _trendLoading.Add(product))
            _ = LoadTrendCandlesAsync(product);
        if (cached.Candles is null) return null;
        if (_trendStates.TryGetValue(product, out var state) && state.CandlesAt == cached.At && now - state.At < TimeSpan.FromMinutes(5))
            return state.State;
        var evaluated = TrendHold.Evaluate(product, cached.Candles, now);
        _trendStates[product] = (evaluated, cached.At, now);
        return evaluated;
    }

    private async Task LoadTrendCandlesAsync(string product)
    {
        try
        {
            IReadOnlyList<Candle> candles;
            if (TrendHold.IsDaily(product))
            {
                if (!TraditionalMarkets.TryGet(product, out var asset)) return;
                // Cours dans la devise de cotation : la règle compare la clôture à sa propre moyenne, la devise ne change rien.
                candles = (await _assetClient.GetCandlesAsync(asset.Symbol, "1d", TrendHold.DailyHistoryRange, _lifetimeCts.Token)).Candles;
            }
            else
            {
                var to = DateTimeOffset.UtcNow;
                candles = await _tradingClient.GetCandleHistoryAsync(product, TrendHold.GranularitySeconds,
                    to.AddDays(-TrendHold.HistoryDays), to, _lifetimeCts.Token);
            }
            if (candles.Count >= TrendHold.MinimumCandles) _trendCandles[product] = (candles, DateTimeOffset.UtcNow);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AppLog.Write(exception, "Historique de la règle de tendance " + product);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _trendLoading.Remove(product);
        }
    }

    /// <summary>
    /// Clôtures journalières pour l'agent tendance de fond : renvoie le cache (6 h) et lance le
    /// chargement en arrière-plan s'il manque. Coinbase pour la crypto, Yahoo pour le reste.
    /// </summary>
    /// <summary>Agitation du marché : écart-type des variations journalières sur 20 jours (null si inconnu).</summary>
    private double? DailyVolatility(string product)
    {
        var closes = DailyCloses(product);
        if (closes is null || closes.Count < 8) return null;
        var recent = closes.Where(close => double.IsFinite(close) && close > 0).TakeLast(21).ToList();
        var returns = recent.Zip(recent.Skip(1), (previous, next) => next / previous - 1).ToList();
        if (returns.Count < 5) return null;
        var mean = returns.Average();
        return Math.Sqrt(returns.Sum(value => (value - mean) * (value - mean)) / (returns.Count - 1));
    }

    private IReadOnlyList<double>? DailyCloses(string product)
    {
        var now = DateTimeOffset.UtcNow;
        var cached = _dailyCloses.TryGetValue(product, out var entry) ? entry : default;
        if ((cached.Closes is null || now - cached.At > TimeSpan.FromHours(6)) && _dailyLoading.Add(product))
            _ = LoadDailyClosesAsync(product);
        return cached.Closes;
    }

    private async Task LoadDailyClosesAsync(string product)
    {
        try
        {
            IReadOnlyList<double> closes;
            if (TraditionalMarkets.TryGet(product, out var asset))
                closes = await _assetClient.GetDailyClosesAsync(asset.Symbol, _lifetimeCts.Token);
            else
                closes = (await _tradingClient.GetCandlesAsync(product, 86_400, 120, _lifetimeCts.Token))
                    .OrderBy(candle => candle.UnixTime).Select(candle => candle.Close).ToList();
            if (closes.Count >= 60) _dailyCloses[product] = (closes, DateTimeOffset.UtcNow);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AppLog.Write(exception, "Historique journalier " + product);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _dailyLoading.Remove(product);
        }
    }

    /// <summary>Part des marchés en euros qui montent sur 24 h (vue d'ensemble pour l'agent marché global).</summary>
    private double? MarketBreadth()
    {
        var usable = _tickers.Where(ticker => double.IsFinite(ticker.Change24hFraction) && ticker.Volume24hEuros > 0).ToList();
        return usable.Count < 10 ? null : usable.Count(ticker => ticker.Change24hFraction > 0) / (double)usable.Count;
    }

    /// <summary>Note les avis des agents arrivés à échéance avec les derniers cours connus.</summary>
    private void ResolveAgentCalls()
    {
        var judged = _agentLearning.Resolve(product =>
        {
            if (_quotes.TryGetValue(product, out var quote) && quote.Bid > 0 && quote.Ask > 0) return (quote.Bid + quote.Ask) / 2;
            var ticker = _tickers.FirstOrDefault(item => item.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
            return ticker is { Price: > 0 } ? ticker.Price : null;
        }, DateTimeOffset.UtcNow);
        if (judged > 0) SaveLeverageState();
    }

    /// <summary>Fiabilité de chaque agent, pour l'onglet Agents IA.</summary>
    private List<CardListControl.Card> AgentTrackRecordCards()
    {
        var cards = new List<CardListControl.Card>
        {
            new("IA", "AGENTS QUI APPRENNENT", _agentLearning.CoachSummary(), Muted,
                $"{_agentLearning.PendingCount} avis", Gold, "vérifiés 30 min après", "coach")
        };
        cards.AddRange(_agentLearning.Records().Select(record => new CardListControl.Card(
            "IA",
            record.Agent,
            record.Judged == 0
                ? "Pas encore noté : ses avis seront vérifiés au fil de l'eau."
                : $"{record.Correct} avis justes sur {record.Judged} ({(double)record.Correct / record.Judged:P0})",
            Muted,
            $"poids ×{record.Weight:0.00}",
            record.Weight > 1.05 ? Positive : record.Weight < 0.95 ? Warning : Foreground,
            record.Weight > 1.05 ? "écouté davantage" : record.Weight < 0.95 ? "écouté moins" : "poids normal",
            record)));
        return cards;
    }

    private async Task RefreshDepthIfStaleAsync(string product)
    {
        if (_depthCache.TryGetValue(product, out var cached) && DateTimeOffset.UtcNow - cached.At < DepthCacheAge) return;
        var depth = await FetchDepthAsync(product, _lifetimeCts.Token);
        if (depth is not null) _depthCache[product] = (depth, DateTimeOffset.UtcNow);
    }

    private IEnumerable<string> LeverageFocusProducts() =>
        _demoLeverage.Positions.Select(position => position.Product)
            .Concat(_agentBook.Positions.Select(position => position.Product))
            .Concat(_agentTradingEnabled ? AgentWatchList().Take(20) : Array.Empty<string>());

    /// <summary>
    /// Marchés surveillés par les agents traders : seulement des marchés OUVERTS (sinon, la nuit, les favoris
    /// actions / indices fermés prenaient toutes les places et les agents ne regardaient plus rien).
    /// Favoris ouverts, puis les marchés où la pyramide voit déjà quelque chose, puis les cryptos les plus échangées.
    /// </summary>
    private IEnumerable<string> AgentWatchList()
    {
        bool Open(string product) =>
            !product.EndsWith("-USDC", StringComparison.OrdinalIgnoreCase) &&
            (!TraditionalMarkets.TryGet(product, out _) || TrendHold.IsValidated(product) ||
             _assetSnapshots.TryGetValue(product, out var snapshot) && snapshot.IsOpen);
        var promising = _lastHierarchy
            .Where(pair => Math.Abs(pair.Value.FinalScore) >= 0.12)
            .OrderByDescending(pair => Math.Abs(pair.Value.FinalScore))
            .Select(pair => pair.Key)
            .Take(4);
        // Marchés validés d'abord (BTC, ETH, puis actions / ETF / indices ouverts) : ce sont les seuls où l'agent trader achète.
        return TrendHold.ValidatedProducts
            .Concat(_favoriteProducts.OrderBy(product => TraditionalMarkets.TryGet(product, out _) ? 1 : 0))
            .Concat(promising)
            .Concat(_tickers.OrderByDescending(ticker => ticker.Volume24hEuros).Take(10).Select(ticker => ticker.Product))
            .Where(Open)
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Marque les comptes à levier sur les derniers cours ; stops, objectifs et liquidations.</summary>
    private void MarkLeverageBooks(IReadOnlyDictionary<string, MarketQuote> quotes)
    {
        var now = DateTimeOffset.UtcNow;
        var fresh = quotes.Where(pair => pair.Value.IsFresh(now, QuoteAgeFor(pair.Key)))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        var closed = _demoLeverage.Mark(fresh, now).Select(trade => (Book: "Démo", Trade: trade))
            .Concat(_agentBook.Mark(fresh, now).Select(trade => (Book: "Agents IA", Trade: trade)))
            .ToList();
        foreach (var (book, trade) in closed)
        {
            var reason = trade.Reason switch
            {
                LeveragedExitReason.Liquidation => "LIQUIDATION",
                LeveragedExitReason.StopLoss => "stop loss",
                LeveragedExitReason.TakeProfit => "take profit",
                _ => "fermeture"
            };
            var message =
                $"Compte {book} : {SideLabel(trade.Side)} x{trade.Leverage:0} {trade.Product} fermée ({reason}), " +
                $"résultat {FormatProfitLoss(trade.NetProfitLoss)} (fictif).";
            AppendJournal(message);
            if (book == "Démo")
                ShowImmediateNotification(message,
                    trade.Reason == LeveragedExitReason.Liquidation ? AutomationSeverity.Critical : AutomationSeverity.Information);
        }
        if (closed.Count > 0) SaveLeverageState();
        if (_currentPageIndex == AccountsPageIndex && closed.Count > 0) ShowPage(AccountsPageIndex);
    }

    /// <summary>
    /// Actions / ETF / indices : cours Yahoo rechargés toutes les 60 s. Avant la 2.12.3, l'agent trader exigeait un cours
    /// de moins de 20 s comme pour les cryptos, et ignorait donc ces marchés les deux tiers du temps.
    /// </summary>
    private static readonly TimeSpan AssetQuoteMaximumAge = TimeSpan.FromMinutes(3);

    private static TimeSpan QuoteAgeFor(string product) =>
        TraditionalMarkets.IsTraditional(product) ? AssetQuoteMaximumAge : MaximumQuoteAge;

    private AgentWatchStatus ClosedMarketStatus(string product)
    {
        var held = _agentBook.Positions.Any(position => position.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
        var state = TrendHoldFor(product);
        var rule = state is null
            ? "Historique de la règle en cours de chargement."
            : state.InMarket
                ? $"Règle du jour : ACHAT (clôture {state.Gap:+0.0 %;-0.0 %} au-dessus de sa moyenne)."
                : $"Règle du jour : hors marché (clôture {state.Gap:+0.0 %;-0.0 %} par rapport à sa moyenne).";
        var loaded = _assetSnapshots.ContainsKey(product);
        var next = held ? "position gardée ; décision à la réouverture"
            : state?.InMarket == true ? "achat à l'ouverture de la bourse" : "aucun achat tant que la tendance est cassée";
        return new AgentWatchStatus(product, 0, loaded ? "BOURSE FERMÉE" : "COURS EN CHARGEMENT",
            $"{rule} L'agent n'achète que pendant les heures d'ouverture.", next, held, false, state?.InMarket == true ? 0.5 : 1);
    }

    private async Task RunAgentTradersAsync()
    {
        if (_agentCycleRunning) return;
        // Agents à l'arrêt, pause ou arrêt d'urgence : ils continuent d'observer (fil en direct) sans trader.
        var trading = _agentTradingEnabled && !_emergencyActive && !_paused;
        _agentCycleRunning = true;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var watched = AgentWatchList().Take(20).ToList();
            foreach (var stale in _agentStatuses.Keys.Except(watched, StringComparer.OrdinalIgnoreCase).ToList())
                _agentStatuses.Remove(stale);
            foreach (var product in watched)
            {
                var isAsset = TraditionalMarkets.TryGet(product, out _);
                if (isAsset && !(_assetSnapshots.TryGetValue(product, out var assetSnapshot) && assetSnapshot.IsOpen))
                {
                    // Bourse fermée (ou cours pas encore chargé) : rien n'est acheté, mais le fil dit ce qui se passera à l'ouverture.
                    _agentStatuses[product] = ClosedMarketStatus(product);
                    continue;
                }
                if (trading && !isAsset) await RefreshDepthIfStaleAsync(product);
                if (!_quotes.TryGetValue(product, out var quote) || !quote.IsFresh(now, QuoteAgeFor(product))) continue;
                var verdict = EvaluateAgents(product);
                DateTimeOffset? lastTrade = _agentLastTrade.TryGetValue(product, out var last) ? last : null;
                _agentStatuses[product] = AgentTrader.Explain(verdict, product, _agentBook, _agentTraderSettings, now,
                    lastTrade, trading);
                if (!trading) continue;
                var intent = AgentTrader.Decide(verdict, product, _agentBook, _agentTraderSettings, now, lastTrade);
                if (intent is null) continue;
                if (intent.Close)
                {
                    var trade = _agentBook.Close(intent.PositionId, quote.Bid, quote.Ask, LeveragedExitReason.AgentDecision, now);
                    if (trade is not null)
                        AppendJournal($"Agents IA : fermeture {SideLabel(trade.Side)} {product} ({intent.Reason}), résultat {FormatProfitLoss(trade.NetProfitLoss)} (fictif).");
                }
                else
                {
                    if (TrendHold.IsValidated(product))
                    {
                        // Règle telle que validée : achat sans levier, sans objectif ni stop ; sortie quand la tendance casse.
                        // Mise : un huitième du capital fictif du compte (au plus le disponible), 8 positions au plus.
                        var holdMargin = Math.Round(Math.Min(_agentBook.Cash * 0.95, Math.Max(20, _agentBook.Equity * TrendHold.PositionFraction)), 2);
                        if (_agentBook.TryOpen(product, TradeSide.Long, holdMargin, 1, quote.Bid, quote.Ask, 0, 0, now,
                                "Agents IA", out var held, out _) && held is not null)
                        {
                            // Veto en observation : on note l'avis des IA ; sans avis récent, on leur en demande un tout de suite.
                            var aiVerdict = _council.Enabled ? _council.Verdict(product, now) : null;
                            var noted = _vetoJournal.RecordEntry(product, held.OpenedAt, held.EntryPrice, aiVerdict);
                            if (noted.Advice == ShadowVetoAdvice.Pending && _council.Enabled)
                                _council.Request(product, () => BuildAnalystBrief(product), true, now);
                            SaveVetoJournal();
                            AppendJournal($"Agents IA : achat x1 {product} à {FormatPrice(held.EntryPrice)} €, mise {FormatMoney(holdMargin)}, " +
                                          $"sans objectif ni stop (règle {TrendHold.CandleLabel(product)} : sortie quand la tendance casse) — {intent.Reason}");
                        }
                    }
                    else
                    {
                        var entry = intent.Side == TradeSide.Long ? quote.Ask : quote.Bid;
                        var direction = intent.Side == TradeSide.Long ? 1 : -1;
                        var (stopFraction, targetFraction) = _agentTraderSettings.ProtectionFor(DailyVolatility(product), _portfolio.Costs.RoundTripRate);
                        var stop = entry * (1 - direction * stopFraction);
                        var target = entry * (1 + direction * targetFraction);
                        var margin = _agentTraderSettings.MarginFor(_agentBook.Equity, stopFraction, _portfolio.Costs.RoundTripRate);
                        if (_agentBook.TryOpen(product, intent.Side, margin, _agentTraderSettings.Leverage,
                                quote.Bid, quote.Ask, stop, target, now, "Agents IA", out var opened, out _) && opened is not null)
                            AppendJournal($"Agents IA : {SideLabel(intent.Side)} x{opened.Leverage:0} {product} à {FormatPrice(opened.EntryPrice)} €, mise {FormatMoney(margin)}, stop {stopFraction:P1}, objectif {targetFraction:P1} — {intent.Reason}");
                    }
                }
                _agentLastTrade[product] = now;
                _agentStatuses[product] = AgentTrader.Explain(EvaluateAgents(product), product, _agentBook,
                    _agentTraderSettings, now, now, trading);
                SaveLeverageState();
            }
            UpdateVetoObservation(now);
            _agentStatusesAt = now;
            RefreshAgentLiveFeed();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Agents IA traders");
        }
        finally
        {
            _agentCycleRunning = false;
        }
    }

    private static string SideLabel(TradeSide side) => side == TradeSide.Long ? "achat" : "vente à découvert";

    // ---------------------------------------------------------------- ordres à levier

    private bool ExecuteLeveragedTicket(string product, LeverageTicketPlan plan, MarketQuote quote, LeveragedPaperBook book, string owner)
    {
        if (_paused || _emergencyActive)
        {
            MessageBox.Show("Pause sûre ou arrêt d'urgence actif : aucune nouvelle position.", "Trader IA",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (!book.TryOpen(product, plan.Side, plan.Margin, plan.Leverage, quote.Bid, quote.Ask,
                plan.StopPrice, plan.TargetPrice, DateTimeOffset.UtcNow, owner, out var position, out var error) ||
            position is null)
        {
            MessageBox.Show("Position refusée : " + error, "Trader IA", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        SaveLeverageState();
        var message =
            $"Compte {book.Name} : {SideLabel(plan.Side)} x{plan.Leverage:0} {product}, mise {FormatMoney(plan.Margin)} " +
            $"à {FormatPrice(position.EntryPrice)} €, liquidation {FormatPrice(position.LiquidationPrice)} €" +
            (position.StopPrice > 0 ? $", stop {FormatPrice(position.StopPrice)} €" : ", sans stop") +
            (position.TargetPrice > 0 ? $", objectif {FormatPrice(position.TargetPrice)} €" : "") + ". Argent fictif.";
        AppendJournal(message);
        _status.Text = message;
        UpdateQuickPosition();
        return true;
    }

    private async Task CloseLeveragedAsync(LeveragedPaperBook book, LeveragedPosition position, bool confirm)
    {
        var quote = await FetchTradingQuoteAsync(position.Product, _lifetimeCts.Token);
        if (quote is null)
        {
            MessageBox.Show("Cours Coinbase indisponible : fermeture impossible pour le moment.", "Trader IA",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (confirm && MessageBox.Show(
                $"Fermer {SideLabel(position.Side)} x{position.Leverage:0} {position.Product} (compte {book.Name}) ?",
                "Trader IA", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        var trade = book.Close(position.Id, quote.Bid, quote.Ask, LeveragedExitReason.Manual, DateTimeOffset.UtcNow);
        if (trade is null) return;
        SaveLeverageState();
        var message = $"Compte {book.Name} : {SideLabel(trade.Side)} {trade.Product} fermée, résultat {FormatProfitLoss(trade.NetProfitLoss)} (fictif).";
        AppendJournal(message);
        _status.Text = message;
        UpdateQuickPosition();
        if (_currentPageIndex == AccountsPageIndex) ShowPage(AccountsPageIndex);
    }

    private async Task CopyAgentPositionAsync(LeveragedPosition position)
    {
        if (!ManualTradingAllowed()) return;
        var quote = await FetchTradingQuoteAsync(position.Product, _lifetimeCts.Token);
        if (quote is null) return;
        var margin = Math.Min(position.Margin, Math.Floor(_demoLeverage.Cash));
        if (MessageBox.Show(
                $"Copier la position de l'agent dans ton compte Démo ?\n\n{SideLabel(position.Side)} x{position.Leverage:0} {position.Product}, " +
                $"mise {FormatMoney(margin)}, mêmes stop loss et take profit. Argent fictif.",
                "Trader IA — copier l'agent", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        var plan = LeverageTicketCalculator.Plan(position.Side, margin, position.Leverage, quote.Bid, quote.Ask,
            position.StopPrice > 0 ? new ProtectionInput(true, ProtectionUnit.Price, position.StopPrice) : ProtectionInput.Off,
            position.TargetPrice > 0 ? new ProtectionInput(true, ProtectionUnit.Price, position.TargetPrice) : ProtectionInput.Off,
            _demoLeverage.Settings, _demoLeverage.Cash, _riskSettings.MinimumOrderAmount);
        if (!plan.IsValid)
        {
            MessageBox.Show("Copie impossible : " + string.Join(" ", plan.Errors), "Trader IA",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (ExecuteLeveragedTicket(position.Product, plan, quote, _demoLeverage, "Copie agents IA"))
            ShowPage(AccountsPageIndex);
    }

    // ---------------------------------------------------------------- cartes d'agents

    private static List<CardListControl.Card> AgentCards(AgentVerdict verdict) =>
        verdict.Opinions.Select(opinion => new CardListControl.Card(
            "IA",
            opinion.Agent,
            opinion.Reason,
            StanceColor(opinion.Stance),
            opinion.StanceLabel,
            StanceColor(opinion.Stance),
            opinion.Strength > 0 ? $"force {opinion.Strength:P0}" : "")).ToList();

    private static Color StanceColor(AgentStance stance) => stance switch
    {
        AgentStance.Buy => Positive,
        AgentStance.Sell => Negative,
        AgentStance.Caution => Warning,
        _ => Muted
    };

    // ---------------------------------------------------------------- page Comptes

    private Control BuildAccountsPage()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, BackColor = Background };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 128));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var tabs = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Background, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        foreach (var tab in new[] { "Réel", "Démo", "Agents IA" })
        {
            var button = CreateButton(tab == "Réel" ? "Compte réel (verrouillé)" : tab == "Démo" ? "Compte démo" : "Compte agents IA", tab == _accountTab);
            button.Height = 38;
            button.Margin = new Padding(0, 0, 10, 0);
            button.Click += (_, _) =>
            {
                _accountTab = tab;
                ShowPage(AccountsPageIndex);
            };
            tabs.Controls.Add(button);
        }
        if (_accountTab == "Agents IA")
        {
            var toggle = CreateButton(_agentTradingEnabled ? "■ Arrêter les agents traders" : "▶ Laisser les agents trader (fictif)", !_agentTradingEnabled);
            toggle.Height = 38;
            toggle.Margin = new Padding(30, 0, 0, 0);
            toggle.Click += (_, _) =>
            {
                _agentTradingEnabled = !_agentTradingEnabled;
                AppendJournal(_agentTradingEnabled
                    ? "Agents IA traders activés sur le compte Agents IA (argent fictif)."
                    : "Agents IA traders arrêtés.");
                SaveLeverageState();
                ShowPage(AccountsPageIndex);
            };
            tabs.Controls.Add(toggle);
            var active = _agentProfile == AgentTraderSettings.ActiveProfile;
            var mode = CreateButton(active ? "Mode actif ✓  (passer en prudent)" : "Mode prudent ✓  (passer en actif)", false);
            mode.Height = 38;
            mode.AutoSize = true;
            mode.Margin = new Padding(10, 0, 0, 0);
            mode.Click += (_, _) =>
            {
                SetAgentProfile(active ? AgentTraderSettings.PrudentProfile : AgentTraderSettings.ActiveProfile, true);
                ShowPage(AccountsPageIndex);
            };
            tabs.Controls.Add(mode);
        }
        layout.Controls.Add(tabs, 0, 0);

        if (_accountTab == "Réel")
        {
            var scorecard = AgentScorecard.Compute(_agentBook.Trades, DateTimeOffset.Now);
            var locked = TextPanel(
                "COMPTE RÉEL COINBASE — VERROUILLÉ\n\n" +
                $"Mode actuel : {LiveModeLabel(_liveGate.EffectiveMode)}. Les agents IA achètent et vendent en argent fictif " +
                "sur les vrais prix Coinbase ; rien n'est envoyé à ton compte.\n\n" +
                "Le branchement réel est prêt mais fermé. Quand tu le décideras, il fonctionnera ainsi :\n" +
                "• une clé Coinbase « Voir + Trader » saisie par toi (toute clé qui autorise les retraits est refusée) ;\n" +
                "• mode Assisté (tu confirmes chaque ordre) ou Autonome (dans un budget) ;\n" +
                $"• au plus {_liveGate.Settings.MaximumOrderEuros:0} € par ordre, {_liveGate.Settings.DailyBudgetEuros:0} € par jour, " +
                $"{_liveGate.Settings.MaximumOpenPositions} positions ouvertes ;\n" +
                "• aperçu Coinbase (frais et prix réels) avant chaque ordre, comptant en euros uniquement, sans levier ;\n" +
                "• bouton d'arrêt d'urgence.\n\n" +
                "Bulletin des agents (compte miroir du réel : achats seulement, 100 € par achat, frais du comptant " +
                $"{scorecard.RoundTripCost:P1} l'aller-retour) : {scorecard.Verdict}\n" +
                string.Join("\n", scorecard.Criteria.Select(criterion =>
                    $"{(criterion.Passed ? "✓" : "✗")} {criterion.Label} — {criterion.Detail}")));
            layout.Controls.Add(locked, 0, 1);
            layout.SetRowSpan(locked, 2);
            return layout;
        }

        var book = _accountTab == "Démo" ? _demoLeverage : _agentBook;
        var metrics = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, BackColor = Background };
        for (var index = 0; index < 4; index++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        var unrealized = book.Positions.Sum(position => position.UnrealizedProfitLoss);
        if (_accountTab == "Démo")
        {
            metrics.Controls.Add(CreateMetric("acc_spot", "COMPTANT (x1)", FormatMoney(_portfolio.TotalValue), Gold), 0, 0);
            metrics.Controls.Add(CreateMetric("acc_lev", "COMPTE À LEVIER", FormatMoney(book.Equity), Gold), 1, 0);
        }
        else
        {
            metrics.Controls.Add(CreateMetric("acc_lev", "CAPITAL DES AGENTS", FormatMoney(book.Equity), Gold), 0, 0);
            metrics.Controls.Add(CreateMetric("acc_state", "AGENTS TRADERS", _agentTradingEnabled ? "ACTIFS" : "À L'ARRÊT",
                _agentTradingEnabled ? Positive : Muted), 1, 0);
        }
        metrics.Controls.Add(CreateMetric("acc_margin", "MARGE UTILISÉE", FormatMoney(book.UsedMargin), Foreground), 2, 0);
        var total = book.RealizedProfitLoss + unrealized;
        metrics.Controls.Add(CreateMetric("acc_pnl", "GAIN / PERTE LEVIER", FormatProfitLoss(total), total < 0 ? Negative : Positive), 3, 0);
        layout.Controls.Add(metrics, 0, 1);

        var cards = new CardListControl
        {
            Dock = DockStyle.Top,
            EmptyText = _accountTab == "Démo"
                ? "Aucune position. Ouvre-en une depuis Marchés, le Mode rapide ou le ticket d'ordre."
                : _agentTradingEnabled
                    ? "Les agents surveillent tes favoris et les marchés les plus actifs ; ils ouvriront une position dans le sens de la tendance de fond (journalier). Pourquoi ils attendent : page MONITEUR IA."
                    : "Les agents sont à l'arrêt. Clique sur « Laisser les agents trader » pour les voir travailler (argent fictif)."
        };
        var list = new List<CardListControl.Card>();
        if (_accountTab == "Agents IA")
        {
            list.AddRange(ScorecardCards(AgentScorecard.Compute(_agentBook.Trades, DateTimeOffset.Now)));
            list.AddRange(AgentTrackRecordCards());
        }
        foreach (var position in book.Positions)
        {
            var color = position.UnrealizedProfitLoss >= 0 ? Positive : Negative;
            list.Add(new CardListControl.Card(
                position.OpenedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture),
                $"{position.Product.Replace("-EUR", "")}   •   {(position.Side == TradeSide.Long ? "ACHAT" : "VENTE")} x{position.Leverage:0}",
                $"entrée {FormatPrice(position.EntryPrice)} €  •  liquidation {FormatPrice(position.LiquidationPrice)} €  •  " +
                $"stop {FormatPrice(position.StopPrice)} €  •  objectif {FormatPrice(position.TargetPrice)} €",
                position.Side == TradeSide.Long ? Positive : Negative,
                FormatProfitLoss(position.UnrealizedProfitLoss),
                color,
                _accountTab == "Démo" ? "clic : fermer la position" : "clic : copier dans mon compte Démo",
                position));
        }
        if (_accountTab == "Démo")
        {
            foreach (var spot in _portfolio.Positions)
            {
                list.Add(new CardListControl.Card(
                    spot.OpenedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture),
                    $"{spot.Product.Replace("-EUR", "")}   •   COMPTANT x1",
                    $"entrée {FormatPrice(spot.EntryPrice)} €  •  stop {FormatPrice(spot.StopPrice)} €  •  objectif {FormatPrice(spot.TargetPrice)} €",
                    Gold,
                    FormatProfitLoss(spot.ProfitLoss),
                    spot.ProfitLoss >= 0 ? Positive : Negative,
                    "clic : vendre",
                    spot));
            }
        }
        foreach (var trade in book.Trades.AsEnumerable().Reverse().Take(30))
        {
            list.Add(new CardListControl.Card(
                trade.ClosedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture),
                $"{trade.Product.Replace("-EUR", "")}   •   {(trade.Side == TradeSide.Long ? "achat" : "vente")} x{trade.Leverage:0} — fermée",
                trade.Reason switch
                {
                    LeveragedExitReason.Liquidation => "Liquidation : mise perdue",
                    LeveragedExitReason.StopLoss => "Stop loss",
                    LeveragedExitReason.TakeProfit => "Take profit atteint",
                    LeveragedExitReason.AgentDecision => "Fermée par les agents",
                    _ => "Fermée à la main"
                },
                Muted,
                FormatProfitLoss(trade.NetProfitLoss),
                trade.NetProfitLoss >= 0 ? Positive : Negative,
                "historique"));
        }
        cards.SetCards(list);
        cards.CardClicked += async card =>
        {
            switch (card.Tag)
            {
                case LeveragedPosition position when _accountTab == "Démo":
                    await CloseLeveragedAsync(_demoLeverage, position, true);
                    break;
                case LeveragedPosition position:
                    await CopyAgentPositionAsync(position);
                    break;
                case PaperPosition spot:
                    await SellProductAsync(spot.Product, true);
                    ShowPage(AccountsPageIndex);
                    break;
            }
        };
        layout.Controls.Add(new PagedHost(cards, CardListControl.RowHeight), 0, 2);
        return layout;
    }

    private static string LiveModeLabel(LiveTradingMode mode) => mode switch
    {
        LiveTradingMode.Off => "arrêté",
        LiveTradingMode.Paper => "argent fictif",
        LiveTradingMode.Assisted => "réel assisté",
        _ => "réel autonome"
    };

    /// <summary>Bulletin des agents : de quoi juger s'ils méritent un jour l'argent réel.</summary>
    private static List<CardListControl.Card> ScorecardCards(AgentScorecard scorecard)
    {
        var cards = new List<CardListControl.Card>
        {
            new("IA", "BULLETIN DES AGENTS",
                (scorecard.Trades == 0
                    ? "Aucun achat terminé pour l'instant."
                    : $"{scorecard.Trades} achats rejoués comme en réel (100 € chacun, frais du comptant {scorecard.RoundTripCost:P1}) • " +
                      $"réussite {scorecard.WinRate:P0} • gain moyen {FormatProfitLoss(scorecard.AverageWin)} • " +
                      $"perte moyenne {FormatProfitLoss(scorecard.AverageLoss)} • pire baisse {scorecard.MaximumDrawdownFraction:P1}") +
                (scorecard.IgnoredShorts > 0 ? $" • {scorecard.IgnoredShorts} vente(s) à découvert non comptée(s) : impossibles en réel" : ""),
                Muted,
                FormatProfitLoss(scorecard.NetProfitLoss),
                scorecard.NetProfitLoss < 0 ? Negative : Positive,
                scorecard.Verdict,
                scorecard)
        };
        cards.AddRange(scorecard.Criteria.Select(criterion => new CardListControl.Card(
            criterion.Passed ? "✓" : "✗",
            criterion.Label,
            "Critère pour envisager l'argent réel",
            Muted,
            criterion.Detail,
            criterion.Passed ? Positive : Warning,
            criterion.Passed ? "rempli" : "pas encore",
            criterion)));
        return cards;
    }
}
