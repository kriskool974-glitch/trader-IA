using Sentinelle24.Core;
using Sentinelle24.App;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;

var failures = new List<string>();
// Les autotests écrivent dans un dossier temporaire, jamais dans les vraies données de Trader IA.
var selfTestData = Path.Combine(Path.GetTempPath(), "TraderIA_autotests_" + Environment.ProcessId);
Environment.SetEnvironmentVariable("TRADERIA_DATA_DIR", selfTestData);

void Check(bool condition, string name)
{
    Console.WriteLine($"{(condition ? "OK" : "ECHEC")} - {name}");
    if (!condition) failures.Add(name);
}

void CheckClose(
    double actual,
    double expected,
    double tolerance,
    string name) =>
    Check(Math.Abs(actual - expected) <= tolerance, name);

void CheckThrows<TException>(Action action, string name)
    where TException : Exception
{
    try
    {
        action();
        Check(false, name);
    }
    catch (TException)
    {
        Check(true, name);
    }
}

Console.WriteLine(
    "GoldenEye24 v1 - autotests hors connexion\n");

var risingCloses = Enumerable.Range(1, 100)
    .Select(index => 100.0 + index)
    .ToArray();
var risingRsi = Indicators.Rsi(risingCloses, 14);
Check(risingRsi.Length == 100, "RSI conserve la longueur");
Check(risingRsi[^1] > 90, "RSI détecte une forte hausse");

var flatRsi = Indicators.Rsi(
    Enumerable.Repeat(100d, 100).ToArray(),
    14);
CheckClose(
    flatRsi[^1],
    50,
    0.0001,
    "RSI d'un marché stable vaut 50");
CheckThrows<ArgumentOutOfRangeException>(
    () => Indicators.Ema(risingCloses, 0),
    "Période EMA invalide rejetée");
CheckThrows<ArgumentException>(
    () => Indicators.Atr(
        new[] { 1d },
        new[] { 1d, 2d },
        new[] { 1d },
        14),
    "Séries ATR incohérentes rejetées");

var now = DateTimeOffset.UtcNow;
var start = now.AddHours(-119);
var risingCandles = Enumerable.Range(0, 120)
    .Select(index =>
    {
        var close = 100d + index;
        return new Candle(
            start.AddHours(index).ToUnixTimeSeconds(),
            close - 1,
            close + 1,
            close - 0.5,
            close,
            1000 + index);
    })
    .ToList();
// La logique de sélection est testée avec l'ancien barème réduit (0,25 % + 0,05 %),
// indépendamment des frais de la plateforme ; l'effet des frais Coinbase est testé à part.
var logicCosts = new TradingCosts(0.0025, 0.0005);
var engine = new PredictionEngine(logicCosts);
var risingResult =
    engine.Analyse("TEST-EUR", risingCandles, 3600, now);
Check(risingResult.IsValid, "Moteur accepte un historique valide");
Check(
    risingResult.ProbabilityUp is >= 0 and <= 1,
    "Indice haussier borné");
Check(
    risingResult.DataQuality > 0.95,
    "Qualité élevée sur série complète et fraîche");
Check(
    risingResult.QuoteVolume24h > 0,
    "Liquidité EUR calculée");
Check(
    risingResult.ProbabilityUp < 0.95,
    "Indice haussier recalibré sans saturation artificielle");
Check(
    risingResult.StrategyProfile == GoldenEyeIntelligence.ProfileName &&
    risingResult.ExpertAgreement is >= 0 and <= 1 &&
    risingResult.ExpectedMoveFraction > 0 &&
    double.IsFinite(risingResult.EstimatedNetEdgeFraction) &&
    !string.IsNullOrWhiteSpace(risingResult.IntelligenceSummary),
    "Ensemble GoldenEye expose accord, mouvement, marge après coûts et explication");

var fallingCandles = Enumerable.Range(0, 120)
    .Select(index =>
    {
        var close = 300d - index;
        return new Candle(
            start.AddHours(index).ToUnixTimeSeconds(),
            close - 1,
            close + 1,
            close + 0.5,
            close,
            1000 + index);
    })
    .ToList();
var fallingResult =
    engine.Analyse("DOWN-EUR", fallingCandles, 3600, now);
Check(
    fallingResult.IsValid,
    "Moteur accepte une série baissière valide");
Check(
    risingResult.ProbabilityUp > fallingResult.ProbabilityUp,
    "Hausse classée devant baisse");

var staleResult =
    engine.Analyse("STALE-EUR", risingCandles, 3600, now.AddDays(10));
Check(
    staleResult.DataQuality < risingResult.DataQuality,
    "Données anciennes pénalisées");
Check(
    !engine.Analyse(
        "SHORT-EUR",
        risingCandles.Take(20).ToList(),
        3600,
        now).IsValid,
    "Historique trop court rejeté");

var ranked = DecisionPolicy.Rank(new[]
{
    fallingResult,
    AnalysisResult.FromError("ERR-EUR", "test"),
    risingResult
});
Check(
    ranked[0].Product == risingResult.Product,
    "Politique place le meilleur résultat en premier");
Check(
    ranked[^1].Product == "ERR-EUR",
    "Politique place les erreurs en dernier");
var tenSources = Enumerable.Range(1, 10).Select(index => $"Source {index}").ToList();
var readyConsensus = new MarketConsensus(
    "TEST-EUR", 10, 0.03, 0.80, 0.005, 0.90, now, tenSources, 8, 2);
var readyRisingResult = engine.ApplyConsensus(risingResult, readyConsensus);
var coinbaseEngine = new PredictionEngine();
var coinbaseRisingResult = coinbaseEngine.ApplyConsensus(
    coinbaseEngine.Analyse("TEST-EUR", risingCandles, 3600, now),
    readyConsensus);
Check(
    coinbaseEngine.Costs == TradingCosts.ConservativePaper &&
    coinbaseRisingResult.EstimatedNetEdgeFraction < readyRisingResult.EstimatedNetEdgeFraction &&
    !DecisionPolicy.IsValidated(coinbaseRisingResult),
    "Frais Coinbase : une hausse trop faible pour couvrir l’aller-retour n’est pas validée");
var selection = DecisionPolicy.SelectTop(
    new[] { readyRisingResult, fallingResult },
    1);
Check(
    selection.Count == 1,
    "Sélection respecte le nombre demandé");
Check(
    selection.Count > 0 && selection[0].Signal != "BAISSE",
    "Sélection exclut un signal baissier");
Check(
    !DecisionPolicy.IsEligible(risingResult),
    "Une prévision sans consensus multi-source est bloquée");
var fourSourceConsensus = readyConsensus with
{
    SourceCount = 4,
    VenueSourceCount = 3,
    ReferenceSourceCount = 1,
    Sources = tenSources.Take(4).ToList()
};
Check(
    !engine.ApplyConsensus(risingResult, fourSourceConsensus).ForecastReady,
    "Quatre sources déclenchent seulement la surveillance");
var fiveSourceConsensus = readyConsensus with
{
    SourceCount = 5,
    VenueSourceCount = 3,
    ReferenceSourceCount = 2,
    DirectionAgreement = 1,
    Quality = 0.72,
    Sources = tenSources.Take(5).ToList()
};
var tierBResult = engine.ApplyConsensus(risingResult, fiveSourceConsensus);
Check(
    tierBResult.ForecastReady && tierBResult.SourceTier == "B" &&
    DecisionPolicy.PositionSizeFactor(tierBResult) == 0.5,
    "Cinq sources cohérentes dont trois directes valident le quorum B à taille réduite");
var insufficientVenues = fiveSourceConsensus with { VenueSourceCount = 2, ReferenceSourceCount = 3 };
Check(
    !engine.ApplyConsensus(risingResult, insufficientVenues).ForecastReady,
    "Deux marchés directs restent insuffisants malgré cinq sources");
Check(
    readyRisingResult.ForecastReady && readyRisingResult.SourceTier == "A",
    "Dix sources cohérentes autorisent le quorum A");
// --- Correctif moteur : le score appris (gain net ≥ 0,6 % en 15 min) a ses propres seuils ---
var learnedFavourable = new CalibrationModel(Slope: 1, Bias: -2, Version: 2, BaseRate: 0.08);
var learnedUnfavourable = learnedFavourable with { BaseRate = 0.30 };
var learnedUntrained = learnedFavourable with { Version = 1 };
var withFavourable = engine.ApplyConsensus(risingResult, readyConsensus, learnedFavourable);
var withUnfavourable = engine.ApplyConsensus(risingResult, readyConsensus, learnedUnfavourable);
var withUntrained = engine.ApplyConsensus(risingResult, readyConsensus, learnedUntrained);
Check(
    Math.Abs(withFavourable.ProbabilityUp - readyRisingResult.ProbabilityUp) < 1e-12 &&
    withFavourable.Signal == readyRisingResult.Signal &&
    withFavourable.HasLearnedScore && withFavourable.LearnedSuccessProbability < 0.54 &&
    withFavourable.LearnedLift >= LearnedScorePolicy.ValidatedLift &&
    DecisionPolicy.IsValidated(withFavourable) == DecisionPolicy.IsValidated(readyRisingResult) &&
    DecisionPolicy.IsEligible(withFavourable) == DecisionPolicy.IsEligible(readyRisingResult),
    "Correctif IA : le score appris ne remplace plus la probabilité de hausse (17 % de chances de +0,6 % n'empêche plus d'acheter)");
Check(
    withUnfavourable.HasLearnedScore && withUnfavourable.LearnedLift < LearnedScorePolicy.PrudentLift &&
    !DecisionPolicy.IsEligible(withUnfavourable) &&
    DecisionPolicy.EligibilityReason(withUnfavourable).Contains("Score appris", StringComparison.Ordinal),
    "Correctif IA : le score appris bloque quand il est sous la fréquence habituelle, avec une raison claire");
Check(
    !withUntrained.HasLearnedScore && !withUntrained.IsProbabilityCalibrated &&
    DecisionPolicy.IsEligible(withUntrained) == DecisionPolicy.IsEligible(readyRisingResult) &&
    !new CalibrationModel(Version: 3).IsTrained,
    "Correctif IA : sans modèle adopté ni fréquence observée, le score appris ne bloque rien");
var prudentResult = readyRisingResult with
{
    Product = "PRUDENT-EUR",
    ProbabilityUp = 0.55,
    Confidence = 0.07,
    Signal = "NEUTRE",
    DataQuality = 0.70,
    QuoteVolume24h = 150_000,
    Change24h = 0.03,
    Decision = "Attendre"
};
Check(
    DecisionPolicy.IsPrudent(prudentResult) &&
    DecisionPolicy.PositionSizeFactor(prudentResult) == 0.35,
    "Candidat prudent autorisé uniquement à 35 % en quorum A");
Check(
    DecisionPolicy.SelectForDisplay(new[] { fallingResult, prudentResult }, 2).Count == 2 &&
    DecisionPolicy.SelectTop(new[] { fallingResult, prudentResult }, 2).Count == 1,
    "Le suivi peut montrer une observation sans l’autoriser à l’achat");

var liquidMajor = new AnalysisResult(
    "BTC-EUR", true, 100_000, 0.62, 0.25, "HAUSSE", "Haussier", "Modéré",
    1.2, now, null, 58, 0.04, 50_000_000, 1, "Candidat simulation");
var pumpedMicro = new AnalysisResult(
    "MICRO-EUR", true, 0.01, 0.90, 0.70, "HAUSSE", "Haussier", "Élevé",
    8, now, null, 75, 0.30, 10_000, 1, "Attendre");
Check(
    DecisionPolicy.Rank(new[] { pumpedMicro, liquidMajor })[0].Product == "BTC-EUR",
    "Classement pénalise une micro-cap peu liquide en hausse extrême");
var accelerating = readyRisingResult with
{
    Product = "FAST-EUR",
    Momentum1 = 0.012,
    Momentum3 = 0.020,
    MomentumAcceleration = 0.005
};
var decelerating = accelerating with
{
    Product = "SLOW-EUR",
    Momentum1 = -0.006,
    MomentumAcceleration = -0.012
};
Check(
    DecisionPolicy.SelectionScore(accelerating) > DecisionPolicy.SelectionScore(decelerating),
    "Classement réactif privilégie le momentum court terme qui accélère");
var majorReferences = DecisionPolicy.MajorMarketReferences(new[]
{
    new AnalysisResult("SOL-EUR", true, 1, 0.5, 0, "NEUTRE", "Latéral", "Modéré", 0, now),
    liquidMajor
});
Check(
    majorReferences.Count == 2 && majorReferences[0].Product == "BTC-EUR",
    "BTC et SOL restent accessibles dans les repères majeurs");

var portfolio = new PaperPortfolio();
Check(
    portfolio.Buy("BTC-EUR", 100, 50_000),
    "Premier achat simulation");
Check(
    portfolio.Buy("BTC-EUR", 100, 40_000),
    "Second achat simulation");
Check(
    portfolio.Positions.Count == 1,
    "Achats identiques regroupés");
CheckClose(
    portfolio.Cash,
    9_800,
    0.01,
    "Débit du capital fictif");
portfolio.UpdatePrice("BTC-EUR", 60_000);
Check(
    portfolio.SellAll(
        "BTC-EUR",
        60_000,
        out var proceeds,
        out var profitLoss),
    "Vente simulation");
CheckClose(
    proceeds,
    270,
    0.01,
    "Produit de vente exact");
CheckClose(
    profitLoss,
    70,
    0.01,
    "Gain réalisé exact");
CheckClose(
    portfolio.TotalValue,
    10_070,
    0.01,
    "Valeur totale après vente");
portfolio.Reset();
CheckClose(
    portfolio.Cash,
    10_000,
    0.01,
    "Réinitialisation du capital");
Check(
    portfolio.Positions.Count == 0,
    "Réinitialisation des positions");
Check(
    !portfolio.Buy("BTC-EUR", -1, 50_000),
    "Montant négatif rejeté");
var savedPortfolio = new PaperPortfolio(1_000, TradingCosts.ConservativePaper);
savedPortfolio.Buy("ETH-EUR", 20, 2_000, now, "Test", 0.015, 0.045, 0.018);
var restoredPortfolio = new PaperPortfolio(1_000, TradingCosts.ConservativePaper);
Check(
    restoredPortfolio.TryRestore(savedPortfolio.ExportState()) &&
    restoredPortfolio.Positions.Count == 1 && restoredPortfolio.Cash < 1_000,
    "Portefeuille fictif sauvegardable et restaurable");
var savedPortfolioState = savedPortfolio.ExportState();
Check(
    !restoredPortfolio.TryRestore(savedPortfolioState with
    {
        InitialCash = double.NaN
    }) &&
    !restoredPortfolio.TryRestore(savedPortfolioState with
    {
        Positions = new[]
        {
            savedPortfolioState.Positions[0] with { EstimatedExitFee = double.PositiveInfinity }
        }
    }) &&
    !restoredPortfolio.TryRestore(savedPortfolioState with
    {
        Trades = new[]
        {
            new PaperTrade(
                "BTC-EUR", now, now, 1, 100, 100, 0, 0,
                double.NaN, PaperExitReason.Manual)
        }
    }),
    "Restauration du portefeuille rejette les montants non finis");
Check(
    RiskSettings.Conservative.StopLossFraction == 0.015 &&
    RiskSettings.Conservative.TakeProfitFraction == 0.045,
    "Stop conseillé à -1,5 % et objectif à +4,5 %");

var spreadPortfolio = new PaperPortfolio(1_000);
spreadPortfolio.Buy("SOL-EUR", 100, 101, now, "Bitvavo");
spreadPortfolio.UpdatePrice("SOL-EUR", 100, now, "Bitvavo");
Check(
    spreadPortfolio.TotalProfitLoss < 0,
    "Spread acheteur-vendeur visible immédiatement dans Gain/Perte");
var quote = new MarketQuote(
    "BTC-EUR", 99, 101, 100, now, "Bitvavo", 100.5, "Revolut X");
Check(
    quote.IsFresh(now.AddSeconds(10), TimeSpan.FromSeconds(20)),
    "Cotation récente acceptée");
Check(
    !quote.IsFresh(now.AddSeconds(30), TimeSpan.FromSeconds(20)),
    "Cotation périmée rejetée");
Check(
    !(quote with { TimestampUtc = now.AddSeconds(1) })
        .IsFresh(now, TimeSpan.FromSeconds(20)),
    "Cotation future rejetée");
Check(
    quote.MirrorDeviationPercent < 0.01,
    "Écart entre sources correctement calculé");
var contradictoryQuote = quote with
{
    MirrorMid = 100,
    MirrorSource = "Revolut X",
    SecondaryMirrorMid = 104,
    SecondaryMirrorSource = "Coinbase public"
};
Check(
    contradictoryQuote.MirrorDeviationPercent > 0.039,
    "Contradiction Revolut X / Coinbase détectée autour du cours Bitvavo");

using (var bitvavoJson = JsonDocument.Parse(
           "[{\"market\":\"BTC-EUR\",\"open\":\"100\",\"last\":\"102\",\"volume\":\"50\"}]"))
{
    var parsed = MultiSourceMarketClient.ParseBitvavo(bitvavoJson.RootElement, now);
    Check(
        parsed.Count == 1 && Math.Abs(parsed[0].Change24h - 0.02) < 0.0001,
        "Parser Bitvavo calcule une variation 24 h exploitable");
}
using (var revolutJson = JsonDocument.Parse(
           "{\"data\":[{\"symbol\":\"BTC/USD\",\"last_price\":\"119980\",\"price_change_24h\":\"2480\",\"volume_24h\":\"135.42\"}],\"metadata\":{\"timestamp\":1785313433816}}"))
{
    var parsed = MultiSourceMarketClient.ParseRevolut(revolutJson.RootElement, now);
    Check(
        parsed.Count == 1 && parsed[0].Change24h is > 0.02 and < 0.022,
        "Parser Revolut X convertit la variation absolue en pourcentage");
}
using (var coinbaseProducts = JsonDocument.Parse(
           "{\"products\":[{\"product_id\":\"BTC-EUR\",\"price\":\"54321.10\"},{\"product_id\":\"ETH-USD\",\"price\":\"2000\"}]}"))
{
    var parsed = CoinbasePublicClient.ParseProducts(coinbaseProducts.RootElement, now);
    Check(
        parsed.Count == 1 && parsed["BTC-EUR"].Source == "Coinbase public",
        "Coinbase public rejoint le miroir EUR sans clé privée");
}
using (var coinbaseCandles = JsonDocument.Parse(
           "[[1786827600,99,103,100,102,12.5],[1786824000,98,101,99,100,8.0]]"))
{
    var parsed = CoinbasePublicClient.ParseCandles(coinbaseCandles.RootElement);
Check(
    parsed.Count == 2 && parsed[0].Close == 100,
    "Ancien historique Coinbase reste lisible pour compatibilité");
}
var legacyCoinbaseHandler = new LegacyCoinbaseHandler();
using (var legacyCoinbase = new CoinbasePublicClient(legacyCoinbaseHandler))
{
    var historicalCandles = await legacyCoinbase.GetCandlesAsync(
        "BTC-EUR", 60, 500, CancellationToken.None);
    Check(
        legacyCoinbaseHandler.Calls == 2 && historicalCandles.Count == 500,
        "Pagination Coinbase conserve le format historique");
}
using (var coinbaseCandles = JsonDocument.Parse(
           "{\"candles\":[{\"start\":\"1786827600\",\"low\":\"99\",\"high\":\"103\",\"open\":\"100\",\"close\":\"102\",\"volume\":\"12.5\"}]}"))
{
    var parsed = CoinbasePublicClient.ParseCandles(coinbaseCandles.RootElement);
    Check(
        parsed.Count == 1 && parsed[0].Close == 102,
        "API publique Coinbase actuelle alimente le graphique");
}
using (var coinbaseEurProducts = JsonDocument.Parse(
           "{\"products\":[" +
           "{\"product_id\":\"ETH-EUR\",\"base_currency_id\":\"ETH\",\"quote_currency_id\":\"EUR\",\"status\":\"online\",\"price\":\"2000\",\"volume_24h\":\"10\"}," +
           "{\"product_id\":\"BTC-EUR\",\"base_currency_id\":\"BTC\",\"quote_currency_id\":\"EUR\",\"status\":\"online\",\"price\":\"50000\",\"approximate_quote_24h_volume\":\"900000\"}," +
           "{\"product_id\":\"PEPE-EUR\",\"base_currency_id\":\"PEPE\",\"quote_currency_id\":\"EUR\",\"status\":\"online\",\"price\":\"0.00001\",\"trading_disabled\":true}," +
           "{\"product_id\":\"USDC-EUR\",\"base_currency_id\":\"USDC\",\"quote_currency_id\":\"EUR\",\"status\":\"online\",\"price\":\"0.92\"}," +
           "{\"product_id\":\"BTC-USD\",\"base_currency_id\":\"BTC\",\"quote_currency_id\":\"USD\",\"status\":\"online\",\"price\":\"60000\"}," +
           "{\"product_id\":\"OLD-EUR\",\"base_currency_id\":\"OLD\",\"quote_currency_id\":\"EUR\",\"status\":\"delisted\",\"price\":\"1\"}]}"))
{
    var parsed = CoinbasePublicClient.ParseEurProducts(coinbaseEurProducts.RootElement);
    Check(
        parsed.Count == 2 && parsed[0].Id == "BTC-EUR" && parsed[1].Id == "ETH-EUR" &&
        parsed[0].ReferenceVolume24h == 900_000 && parsed[1].ReferenceVolume24h == 20_000,
        "Coinbase : seuls les marchés EUR ouverts au trading sont analysés, majeures d’abord");
}
using (var coinbaseBook = JsonDocument.Parse(
           "{\"pricebook\":{\"product_id\":\"BTC-EUR\",\"bids\":[{\"price\":\"49990\",\"size\":\"0.1\"}],\"asks\":[{\"price\":\"50010\",\"size\":\"0.2\"}],\"time\":\"2026-12-08T22:00:00Z\"},\"last\":\"50000\"}"))
{
    var bookQuote = CoinbasePublicClient.ParseProductBook(coinbaseBook.RootElement, now);
    Check(
        bookQuote is not null && bookQuote.Bid == 49_990 && bookQuote.Ask == 50_010 &&
        bookQuote.Source == "Coinbase" && bookQuote.IsFresh(now, TimeSpan.FromSeconds(20)) &&
        bookQuote.SpreadPercent is > 0.0003 and < 0.0005,
        "Coinbase : carnet public converti en prix acheteur / vendeur frais");
}
using (var crossedBook = JsonDocument.Parse(
           "{\"pricebook\":{\"product_id\":\"BTC-EUR\",\"bids\":[{\"price\":\"50020\",\"size\":\"1\"}],\"asks\":[{\"price\":\"50010\",\"size\":\"1\"}]}}"))
{
    Check(
        CoinbasePublicClient.ParseProductBook(crossedBook.RootElement, now) is null,
        "Coinbase : carnet incohérent rejeté, aucune cotation inventée");
}
Check(
    new MarketQuote("SOL-EUR", 0, 0, 150, now, "Coinbase").IsFresh(now, TimeSpan.FromSeconds(20)) == false,
    "Coinbase : un dernier prix sans carnet ne suffit jamais pour acheter");
Check(
    TradingCosts.ConservativePaper.TakerFeeRate >= 0.005 &&
    TradingCosts.ConservativePaper.RoundTripRate >= 0.011,
    "Frais simulés alignés sur Coinbase (au moins 0,5 % par ordre)");
using (var coinbaseConsensus = JsonDocument.Parse(
           "{\"products\":[{\"product_id\":\"BTC-EUR\",\"price\":\"50000\",\"price_percentage_change_24h\":\"2.5\",\"volume_24h\":\"10\"}]}"))
{
    var parsed = MultiSourceMarketClient.ParseCoinbase(coinbaseConsensus.RootElement, now);
    Check(
        parsed.Count == 1 && parsed[0].Source == "Coinbase" && parsed[0].Change24h is > 0.0249 and < 0.0251 &&
        MultiSourceMarketClient.ConfiguredSourceCount == 13,
        "Coinbase participe aussi au consensus multi-source (13 sources)");
}
// --- Étape 3 : ticket d'ordre style « mode rapide », ordres limités, moniteur, carnet ---
{
    var ticketCosts = TradingCosts.ConservativePaper;
    var pctPlan = TradeTicketCalculator.Plan(
        new TradeTicketRequest("BTC-EUR", TicketOrderType.Market, 100, 50_010, 49_990, null,
            new ProtectionInput(true, ProtectionUnit.Percent, 0.02),
            new ProtectionInput(true, ProtectionUnit.Percent, 0.05)),
        ticketCosts, 1_000);
    Check(
        pctPlan.IsValid && pctPlan.StopPrice < pctPlan.EstimatedFill && pctPlan.TargetPrice > pctPlan.EstimatedFill &&
        Math.Abs(pctPlan.StopLossFraction - 0.02) < 1e-9 && Math.Abs(pctPlan.TakeProfitFraction - 0.05) < 1e-9 &&
        pctPlan.LossAtStop < -2 && pctPlan.GainAtTarget > 3 && pctPlan.BreakEvenPrice > pctPlan.EstimatedFill,
        "Ticket : stop loss et take profit en % donnent des prix et des euros cohérents, frais compris");

    var euroPlan = TradeTicketCalculator.Plan(
        new TradeTicketRequest("BTC-EUR", TicketOrderType.Market, 100, 50_010, 49_990, null,
            new ProtectionInput(true, ProtectionUnit.Euros, 5),
            new ProtectionInput(true, ProtectionUnit.Euros, 10)),
        ticketCosts, 1_000);
    Check(
        euroPlan.IsValid && Math.Abs(euroPlan.LossAtStop + 5) < 0.0001 && Math.Abs(euroPlan.GainAtTarget - 10) < 0.0001 &&
        Math.Abs(euroPlan.RewardToRisk - 2) < 0.0001,
        "Ticket : perte maximale 5 € et gain visé 10 € tombent exactement sur ces montants nets");

    var pricePlan = TradeTicketCalculator.Plan(
        new TradeTicketRequest("BTC-EUR", TicketOrderType.Market, 100, 50_010, 49_990, null,
            new ProtectionInput(true, ProtectionUnit.Price, 49_000),
            new ProtectionInput(true, ProtectionUnit.Price, 50_100)),
        ticketCosts, 1_000);
    Check(
        pricePlan.IsValid && pricePlan.StopPrice == 49_000 && pricePlan.TargetPrice == 50_100 &&
        pricePlan.Warnings.Any(warning => warning.Contains("ne couvre pas les frais")),
        "Ticket : un take profit trop proche est signalé comme perdant après frais");

    var badStop = TradeTicketCalculator.Plan(
        new TradeTicketRequest("BTC-EUR", TicketOrderType.Market, 100, 50_010, 49_990, null,
            new ProtectionInput(true, ProtectionUnit.Price, 51_000), ProtectionInput.Off),
        ticketCosts, 1_000);
    var tooBig = TradeTicketCalculator.Plan(
        new TradeTicketRequest("BTC-EUR", TicketOrderType.Market, 2_000, 50_010, 49_990, null,
            ProtectionInput.Off, ProtectionInput.Off),
        ticketCosts, 1_000);
    var hugeLoss = TradeTicketCalculator.Plan(
        new TradeTicketRequest("BTC-EUR", TicketOrderType.Market, 100, 50_010, 49_990, null,
            new ProtectionInput(true, ProtectionUnit.Euros, 150), ProtectionInput.Off),
        ticketCosts, 1_000);
    Check(
        !badStop.IsValid && !tooBig.IsValid && !hugeLoss.IsValid,
        "Ticket : stop au-dessus du prix, montant supérieur au capital et perte > mise sont refusés");

    var noStop = TradeTicketCalculator.Plan(
        new TradeTicketRequest("BTC-EUR", TicketOrderType.Market, 100, 50_010, 49_990, null,
            ProtectionInput.Off, ProtectionInput.Off),
        ticketCosts, 1_000);
    Check(
        noStop.IsValid && noStop.Warnings.Any(warning => warning.Contains("Aucun stop loss")),
        "Ticket : l'absence de stop loss est toujours signalée");

    var limitPlan = TradeTicketCalculator.Plan(
        new TradeTicketRequest("BTC-EUR", TicketOrderType.Limit, 100, 50_010, 49_990, 49_500,
            new ProtectionInput(true, ProtectionUnit.Percent, 0.02), ProtectionInput.Off),
        ticketCosts, 1_000);
    Check(
        limitPlan.IsValid && limitPlan.ReferencePrice == 49_500 && limitPlan.EstimatedFill < 50_010,
        "Ticket : l'ordre limité se calcule sur le prix limite");
    Check(
        TradeTicketCalculator.AmountFromShare(1_000, 0.5) == 500 &&
        TradeTicketCalculator.AmountFromShare(1_000, 0.9) == 900 &&
        TradeTicketCalculator.AmountFromShare(0, 0.5) == 0,
        "Ticket : raccourcis 10/20/50/90 % du capital");

    var limitBook = new PaperLimitOrderBook();
    var limitNow = DateTimeOffset.UtcNow;
    Check(
        limitBook.TryAdd("BTC-EUR", 100, 49_500, 0.02, 0.05, 0, limitNow, TimeSpan.FromHours(24), out var pending) &&
        pending is not null && limitBook.ReservedAmount == 100 &&
        !limitBook.TryAdd("BTC-EUR", 100, 49_500, 1.5, 0, 0, limitNow, TimeSpan.FromHours(24), out _),
        "Ordres limités : ajout valide, fraction de stop absurde refusée");
    var notYet = limitBook.Evaluate(
        new Dictionary<string, MarketQuote> { ["BTC-EUR"] = new("BTC-EUR", 49_900, 49_920, 49_910, limitNow, "Coinbase") },
        limitNow, TimeSpan.FromSeconds(20));
    var staleQuote = limitBook.Evaluate(
        new Dictionary<string, MarketQuote> { ["BTC-EUR"] = new("BTC-EUR", 49_000, 49_100, 49_050, limitNow.AddMinutes(-5), "Coinbase") },
        limitNow, TimeSpan.FromSeconds(20));
    var filled = limitBook.Evaluate(
        new Dictionary<string, MarketQuote> { ["BTC-EUR"] = new("BTC-EUR", 49_400, 49_450, 49_425, limitNow, "Coinbase") },
        limitNow, TimeSpan.FromSeconds(20));
    Check(
        notYet.Triggered.Count == 0 && staleQuote.Triggered.Count == 0 && filled.Triggered.Count == 1 &&
        limitBook.Orders.Count == 0,
        "Ordres limités : déclenchés seulement par un cours frais au niveau de la limite");
    limitBook.TryAdd("ETH-EUR", 50, 1_000, 0, 0, 0, limitNow, TimeSpan.FromMinutes(1), out _);
    var expiredOrders = limitBook.Evaluate(new Dictionary<string, MarketQuote>(), limitNow.AddMinutes(2), TimeSpan.FromSeconds(20));
    Check(
        expiredOrders.Expired.Count == 1 && limitBook.Orders.Count == 0,
        "Ordres limités : un ordre expiré est retiré");

    var monitor = new MarketMoveMonitor(new MarketMoveSettings(TimeSpan.FromMinutes(15), 0.015, 0.006, TimeSpan.FromMinutes(10)));
    var t0 = DateTimeOffset.UtcNow;
    monitor.Observe("DOT-EUR", 10.00, t0);
    monitor.Observe("DOT-EUR", 9.95, t0.AddMinutes(1));
    var drop = monitor.Observe("DOT-EUR", 9.80, t0.AddMinutes(2));
    var dropAgain = monitor.Observe("DOT-EUR", 9.79, t0.AddMinutes(3));
    var rebound = monitor.Observe("DOT-EUR", 9.88, t0.AddMinutes(4));
    Check(
        drop.Any(move => move.Kind == MarketMoveKind.RapidDrop) &&
        !dropAgain.Any(move => move.Kind == MarketMoveKind.RapidDrop) &&
        rebound.Any(move => move.Kind == MarketMoveKind.ReboundFromLow) &&
        monitor.Events[0].Label == "Rebond depuis le bas",
        "Moniteur IA : chute rapide signalée une fois, puis rebond depuis le bas");
    var calm = new MarketMoveMonitor();
    calm.Observe("BTC-EUR", 50_000, t0);
    Check(
        calm.Observe("BTC-EUR", 50_200, t0.AddMinutes(1)).Count == 0,
        "Moniteur IA : un petit mouvement ne déclenche rien");

    using (var depthJson = JsonDocument.Parse(
               "{\"pricebook\":{\"product_id\":\"BTC-EUR\"," +
               "\"bids\":[{\"price\":\"49990\",\"size\":\"0.3\"},{\"price\":\"49900\",\"size\":\"0.1\"},{\"price\":\"40000\",\"size\":\"50\"}]," +
               "\"asks\":[{\"price\":\"50010\",\"size\":\"0.1\"},{\"price\":\"50100\",\"size\":\"0.1\"}]}}"))
    {
        var depth = CoinbasePublicClient.ParseBookDepth(depthJson.RootElement, t0);
        var sentiment = depth is null ? null : BookSentiment.FromDepth(depth);
        Check(
            depth is not null && depth.Bids.Count == 3 && depth.Asks.Count == 2 && depth.BestBid == 49_990 &&
            sentiment is not null && sentiment.BuyerShare is > 0.66 and < 0.67 &&
            Math.Abs(sentiment.BuyerShare + sentiment.SellerShare - 1) < 1e-9,
            "Carnet Coinbase : profondeur lue et sentiment acheteurs/vendeurs à ±1 % du prix");
    }
    using (var tickerJson = JsonDocument.Parse(
               "{\"products\":[" +
               "{\"product_id\":\"ETH-EUR\",\"base_currency_id\":\"ETH\",\"quote_currency_id\":\"EUR\",\"status\":\"online\",\"price\":\"2000\",\"price_percentage_change_24h\":\"-1.5\",\"volume_24h\":\"10\"}," +
               "{\"product_id\":\"BTC-EUR\",\"base_currency_id\":\"BTC\",\"quote_currency_id\":\"EUR\",\"status\":\"online\",\"price\":\"50000\",\"price_percentage_change_24h\":\"2\",\"approximate_quote_24h_volume\":\"900000\"}," +
               "{\"product_id\":\"USDC-EUR\",\"base_currency_id\":\"USDC\",\"quote_currency_id\":\"EUR\",\"status\":\"online\",\"price\":\"0.92\"}]}"))
    {
        var tickers = CoinbasePublicClient.ParseEurTickers(tickerJson.RootElement);
        Check(
            tickers.Count == 2 && tickers[0].Product == "BTC-EUR" && Math.Abs(tickers[0].Change24hFraction - 0.02) < 1e-9 &&
            Math.Abs(tickers[1].Change24hFraction + 0.015) < 1e-9 && tickers[1].Volume24hEuros == 20_000,
            "Liste des marchés Coinbase : prix, variation 24 h et volume en euros");
    }
}
// --- Étape 3b : levier fictif, vente à découvert, agents IA ---
{
    var levNow = DateTimeOffset.UtcNow;
    var levSettings = new LeverageSettings(10, 0.0005, 0, 0.005, 0);
    var demo = new LeveragedPaperBook("Démo", 1_000, levSettings);
    Check(
        demo.TryOpen("BTC-EUR", TradeSide.Long, 100, 5, 49_990, 50_000, 49_000, 52_000, levNow, "Démo", out var longPos, out _) &&
        longPos is not null && Math.Abs(longPos.Quantity - 0.01) < 1e-9 && Math.Abs(longPos.LiquidationPrice - 40_250) < 0.01 &&
        Math.Abs(demo.Cash - (1_000 - 100 - 0.25)) < 1e-9,
        "Levier x5 : marge 100 € = 500 € exposés, liquidation calculée, frais débités");
    var longClose = demo.Mark(new Dictionary<string, MarketQuote> { ["BTC-EUR"] = new("BTC-EUR", 52_100, 52_110, 52_105, levNow, "Coinbase") }, levNow);
    Check(
        longClose.Count == 1 && longClose[0].Reason == LeveragedExitReason.TakeProfit &&
        Math.Abs(longClose[0].NetProfitLoss - (0.01 * 2_100 - 0.25 - 0.01 * 52_100 * 0.0005)) < 1e-6 &&
        Math.Abs(demo.Cash - (1_000 + longClose[0].NetProfitLoss)) < 1e-6,
        "Levier : take profit d'un achat déclenché, gain net = écart × quantité − frais");

    Check(
        demo.TryOpen("ETH-EUR", TradeSide.Short, 100, 10, 2_000, 2_001, 2_050, 1_900, levNow, "Démo", out var shortPos, out _) &&
        shortPos is not null && shortPos.LiquidationPrice > 2_000 && shortPos.LiquidationPrice < 2_200,
        "Vente à découvert x10 : liquidation au-dessus du prix d'entrée");
    var cashBefore = demo.Cash;
    var liquidation = demo.Mark(new Dictionary<string, MarketQuote> { ["ETH-EUR"] = new("ETH-EUR", 2_300, 2_301, 2_300.5, levNow, "Coinbase") }, levNow);
    Check(
        liquidation.Count == 1 && liquidation[0].Reason == LeveragedExitReason.Liquidation &&
        Math.Abs(liquidation[0].NetProfitLoss + 100 - -(shortPos!.EntryFee) ) < 1e-6 && Math.Abs(demo.Cash - cashBefore) < 1e-9,
        "Liquidation : la perte s'arrête à la mise, le compte fictif ne devient jamais négatif");
    demo.TryOpen("SOL-EUR", TradeSide.Short, 100, 2, 100, 100.1, 103, 95, levNow, "Démo", out var solShort, out _);
    var shortStop = demo.Mark(new Dictionary<string, MarketQuote> { ["SOL-EUR"] = new("SOL-EUR", 103.0, 103.2, 103.1, levNow, "Coinbase") }, levNow);
    Check(
        shortStop.Count == 1 && shortStop[0].Reason == LeveragedExitReason.StopLoss && shortStop[0].NetProfitLoss < 0,
        "Vente à découvert : le stop loss au-dessus du prix coupe la perte");
    Check(
        !demo.TryOpen("BTC-EUR", TradeSide.Long, 100, 20, 49_990, 50_000, 0, 0, levNow, "Démo", out _, out var levError) && levError.Contains("x10") &&
        !demo.TryOpen("BTC-EUR", TradeSide.Long, 100, 2, 49_990, 50_000, 51_000, 0, levNow, "Démo", out _, out _) &&
        !demo.TryOpen("BTC-EUR", TradeSide.Short, 100, 2, 49_990, 50_000, 49_000, 0, levNow, "Démo", out _, out _) &&
        !demo.TryOpen("BTC-EUR", TradeSide.Long, 5_000, 2, 49_990, 50_000, 0, 0, levNow, "Démo", out _, out _),
        "Levier : x20, stops du mauvais côté et marge supérieure au capital refusés");
    var funded = new LeveragedPaperBook("Agents IA", 1_000, new LeverageSettings(10, 0, 0, 0.005, 0.0001));
    funded.TryOpen("BTC-EUR", TradeSide.Long, 100, 10, 50_000, 50_000, 0, 0, levNow, "Agents", out _, out _);
    funded.Mark(new Dictionary<string, MarketQuote> { ["BTC-EUR"] = new("BTC-EUR", 50_000, 50_000, 50_000, levNow.AddHours(10), "Coinbase") }, levNow.AddHours(10));
    Check(
        Math.Abs(funded.Positions[0].FundingPaid - 1_000 * 0.0001 * 10) < 1e-6,
        "Levier : frais de financement comptés à l'heure");
    var exported = funded.Export();
    var restored = new LeveragedPaperBook("Agents IA", 1);
    Check(restored.TryRestore(exported) && restored.Positions.Count == 1 && Math.Abs(restored.Cash - funded.Cash) < 1e-9,
        "Levier : compte fictif sauvegardé et restauré");

    var rising = Enumerable.Range(0, 60).Select(index => 100 + index * 0.2).ToList();
    var bullish = AgentCouncil.Evaluate(new AgentContext(
        "SOL-EUR", rising, new BookSentiment(0.75, 0.25, 7_500, 2_500),
        new MarketQuote("SOL-EUR", 111.79, 111.81, 111.8, levNow, "Coinbase"), null,
        new[] { new MarketMoveEvent(levNow, "SOL-EUR", MarketMoveKind.RapidRise, 0.02, 111.8) }, 0.04));
    Check(
        bullish.Stance == AgentStance.Buy && bullish.Opinions.Count == AgentCouncil.AllAgents.Count - 1 &&
        bullish.Opinions.Single(opinion => opinion.Agent == AgentCouncil.TrendAgent).Stance == AgentStance.Buy &&
        bullish.Opinions.Single(opinion => opinion.Agent == AgentCouncil.BookAgent).Stance == AgentStance.Buy,
        "Agents IA : tendance, carnet et moniteur haussiers donnent un avis d'achat");
    var falling = Enumerable.Range(0, 60).Select(index => 100 - index * 0.2).ToList();
    var bearish = AgentCouncil.Evaluate(new AgentContext(
        "SOL-EUR", falling, new BookSentiment(0.2, 0.8, 2_000, 8_000), null, null,
        new[] { new MarketMoveEvent(levNow, "SOL-EUR", MarketMoveKind.RapidDrop, -0.02, 88) }, -0.04));
    var quiet = AgentCouncil.Evaluate(new AgentContext(
        "BTC-EUR", Enumerable.Repeat(50_000d, 60).ToList(), new BookSentiment(0.5, 0.5, 1, 1), null, null,
        Array.Empty<MarketMoveEvent>(), 0));
    Check(bearish.Stance == AgentStance.Sell && quiet.Stance == AgentStance.Neutral,
        "Agents IA : marché baissier → vente ; marché calme → attendre");
    var riskyBook = new LeveragedPaperBook("Démo", 1_000, levSettings);
    riskyBook.TryOpen("SOL-EUR", TradeSide.Long, 100, 10, 100, 100, 0, 0, levNow, "Démo", out var risky, out _);
    var riskView = AgentCouncil.Evaluate(new AgentContext(
        "SOL-EUR", rising, null, null, null, Array.Empty<MarketMoveEvent>(), 0, risky! with { MarkPrice = 91 }));
    Check(
        riskView.Opinions.Single(opinion => opinion.Agent == AgentCouncil.RiskAgent).Stance == AgentStance.Caution &&
        riskView.Summary.Contains("liquidation proche"),
        "Agent risque : alerte quand la liquidation approche et sans stop loss");
    // Depuis la 2.9.10 l'agent trader suit seulement l'agent tendance de fond.
    AgentVerdict DeepVerdict(AgentStance deep, double score, bool blocked = false) => new(new[]
    {
        new AgentOpinion(AgentCouncil.DeepTrendAgent, deep, deep == AgentStance.Neutral ? 0 : 0.5, "fond"),
        new AgentOpinion(AgentCouncil.TrendAgent, score >= 0 ? AgentStance.Buy : AgentStance.Sell, Math.Abs(score), "court terme")
    }, AgentStance.Neutral, score, "test", blocked);
    var t910Up = DeepVerdict(AgentStance.Buy, -0.9);
    var t910Down = DeepVerdict(AgentStance.Sell, 0.9);
    var agentBook = new LeveragedPaperBook("Agents IA", 1_000, levSettings);
    var intent = AgentTrader.Decide(t910Up, "SOL-EUR", agentBook, new AgentTraderSettings(), levNow, null);
    var cooled = AgentTrader.Decide(t910Up, "SOL-EUR", agentBook, new AgentTraderSettings(), levNow, levNow.AddMinutes(-2));
    agentBook.TryOpen("SOL-EUR", TradeSide.Long, 100, 2, 111.79, 111.81, 0, 0, levNow, "Agents", out _, out _);
    var keep = AgentTrader.Decide(DeepVerdict(AgentStance.Neutral, -0.9), "SOL-EUR", agentBook, new AgentTraderSettings(), levNow, null);
    var flip = AgentTrader.Decide(t910Down, "SOL-EUR", agentBook, new AgentTraderSettings(), levNow, null);
    Check(
        intent is { Side: TradeSide.Long, Close: false } && cooled is null && keep is null && flip is { Close: true },
        "Agent trader : suit la tendance de fond (même contre les autres agents), respecte la pause, ferme seulement quand elle se retourne");
    var emptyBook = new LeveragedPaperBook("Agents IA", 1_000, levSettings);
    var othersOnly = AgentTrader.Decide(bullish, "SOL-EUR", emptyBook, AgentTraderSettings.Active, levNow, null);
    var maxOthers = AgentTrader.Decide(DeepVerdict(AgentStance.Neutral, 1), "BTC-EUR", emptyBook, AgentTraderSettings.Active, levNow, null);
    var blockedEntry = AgentTrader.Decide(DeepVerdict(AgentStance.Buy, 0.2, blocked: true), "BTC-EUR", emptyBook, AgentTraderSettings.Active, levNow, null);
    var activeShort = AgentTrader.Decide(t910Down, "BTC-EUR", emptyBook, AgentTraderSettings.Active, levNow, null);
    var waiting = AgentTrader.Explain(DeepVerdict(AgentStance.Neutral, -0.31), "BTC-EUR", emptyBook, AgentTraderSettings.Prudent, levNow, null, true);
    var activeReady = AgentTrader.Explain(t910Down, "BTC-EUR", emptyBook, AgentTraderSettings.Active, levNow, null, true);
    var blockedView = AgentTrader.Explain(DeepVerdict(AgentStance.Buy, 0.2, blocked: true), "BTC-EUR", emptyBook, AgentTraderSettings.Active, levNow, null, true);
    var observing = AgentTrader.Explain(t910Down, "BTC-EUR", emptyBook, AgentTraderSettings.Active, levNow, null, false);
    var holding = AgentTrader.Explain(t910Down, "SOL-EUR", agentBook, AgentTraderSettings.Prudent, levNow, null, true);
    Check(
        othersOnly is null && maxOthers is null && blockedEntry is null &&
        activeShort is { Side: TradeSide.Short, Close: false } &&
        waiting is { Headline: "ATTEND", Ready: false } && waiting.Detail.Contains("Tendance de fond indécise") &&
        waiting.Detail.Contains("info seulement") &&
        activeReady is { Headline: "ENTRE EN VENTE", Ready: true } && blockedView.Headline == "BLOQUÉ" &&
        observing.Headline == "OBSERVATION" && holding.InPosition &&
        AgentTraderSettings.ForProfile("Actif") == AgentTraderSettings.Active &&
        AgentTraderSettings.ForProfile(null) == AgentTraderSettings.Prudent,
        "Agent trader 2.9.10 : les autres agents (même à 100 %) ne déclenchent plus rien ; veto ou marché fermé bloquent ; le fil explique");

    // --- Agents spécialisés qui se notent et s'améliorent ---
    var oversold = Enumerable.Range(0, 40).Select(index => 120 - index * 0.5).Append(100.6).ToList();
    var oscillator = AgentCouncil.Oscillator(new AgentContext("ETH-EUR", oversold, null, null, null, Array.Empty<MarketMoveEvent>(), 0));
    var breadthUp = AgentCouncil.Market(new AgentContext("ETH-EUR", rising, null, null, null, Array.Empty<MarketMoveEvent>(), 0, MarketBreadth: 0.8));
    var flat = Enumerable.Range(0, 60).Select(index => 100 + (index % 2) * 0.05).ToList();
    var feeGuard = AgentCouncil.Evaluate(new AgentContext("ETH-EUR", flat, new BookSentiment(0.9, 0.1, 9, 1), null, null,
        Array.Empty<MarketMoveEvent>(), 0, RoundTripCost: 0.013));
    Check(oscillator.Stance == AgentStance.Buy && breadthUp.Stance == AgentStance.Buy &&
          feeGuard.Opinions.Single(opinion => opinion.Agent == AgentCouncil.FeeAgent).Stance == AgentStance.Caution &&
          feeGuard.Score < 0.3 &&
          feeGuard.Summary.Contains("Frais", StringComparison.Ordinal),
        "Agents spécialisés : RSI de survente, climat des marchés, et agent frais qui freine un trade trop petit");

    // --- Sauvegarde de l'apprentissage avec un score pas encore appris (NaN) ---
    var nanLearningPath = Path.Combine(selfTestData, "learning-nan-test.json");
    Directory.CreateDirectory(selfTestData);
    var nanSaved = false;
    try
    {
        new AdaptiveCalibrationEngine().Save(nanLearningPath);
        nanSaved = File.ReadAllText(nanLearningPath).Contains("NaN", StringComparison.Ordinal);
    }
    catch (Exception)
    {
        nanSaved = false;
    }
    Check(nanSaved && AdaptiveCalibrationEngine.Load(nanLearningPath) is not null,
        "Apprentissage : sauvegarde et relecture même quand le taux de base n'est pas encore appris (NaN)");

    // --- Agent tendance de fond + laboratoire de stratégies ---
    var dailyUp = Enumerable.Range(0, 90).Select(index => 100 * Math.Pow(1.01, index)).ToList();
    var dailyDown = Enumerable.Range(0, 90).Select(index => 100 * Math.Pow(0.99, index)).ToList();
    var deepUp = AgentCouncil.DeepTrend(new AgentContext("BTC-EUR", rising, null, null, null, Array.Empty<MarketMoveEvent>(), 0, DailyCloses: dailyUp));
    var deepDown = AgentCouncil.DeepTrend(new AgentContext("BTC-EUR", rising, null, null, null, Array.Empty<MarketMoveEvent>(), 0, DailyCloses: dailyDown));
    var deepNone = AgentCouncil.DeepTrend(new AgentContext("BTC-EUR", rising, null, null, null, Array.Empty<MarketMoveEvent>(), 0));
    Check(deepUp.Stance == AgentStance.Buy && deepDown.Stance == AgentStance.Sell && deepNone.Stance == AgentStance.Neutral &&
          AgentCouncil.DirectionalAgents.Contains(AgentCouncil.DeepTrendAgent),
        "Agent tendance de fond : journalier haussier → achat, baissier → vente, sans historique → neutre");

    var labStart = 1_700_000_000L;
    var labUp = Enumerable.Range(0, 400).Select(index =>
    {
        var price = 100 * Math.Pow(1.002, index);
        return new Candle(labStart + index * 3_600L, price * 0.999, price * 1.001, price, price * 1.0005, 1);
    }).ToList();
    var always = StrategyLab.Simulate("toujours", "TEST", labUp, Enumerable.Repeat(1, labUp.Count).ToArray(), LabCosts.MakerEntry);
    var expected = labUp[^1].Close * (1 - 0.0005) / (labUp[1].Open * 1.0005) * (1 - 0.004) * (1 - 0.006) - 1;
    var shortLoss = StrategyLab.Simulate("vendeur", "TEST", labUp, Enumerable.Repeat(-1, labUp.Count).ToArray(), LabCosts.MakerEntry);
    var churn = StrategyLab.Simulate("aller-retour", "TEST", labUp, Enumerable.Range(0, labUp.Count).Select(i => i % 2).ToArray(), LabCosts.Taker);
    Check(always.Trades == 1 && Math.Abs(always.NetReturn - expected) < 1e-9 && shortLoss.NetReturn < 0 &&
          churn.Trades > 150 && churn.NetReturn < always.NetReturn && !churn.IsRobust,
        "Laboratoire : frais maker/preneur exacts, vente à découvert perdante en hausse, aller-retours punis par les frais");

    var learning = new AgentPerformanceTracker(TimeSpan.FromMinutes(30), 0.005, TimeSpan.FromMinutes(5));
    var learnStart = levNow;
    for (var round = 0; round < 30; round++)
    {
        var at = learnStart.AddMinutes(round * 10);
        var calls = new AgentVerdict(new[]
        {
            new AgentOpinion(AgentCouncil.TrendAgent, AgentStance.Buy, 1, "t"),
            new AgentOpinion(AgentCouncil.BookAgent, AgentStance.Sell, 1, "b"),
            new AgentOpinion(AgentCouncil.RiskAgent, AgentStance.Caution, 1, "r")
        }, AgentStance.Neutral, 0, "");
        learning.Record("BTC-EUR", calls, 100, at);
    }
    var duplicate = learning.Record("BTC-EUR", bullish, 100, learnStart.AddMinutes(1));
    var judgedCalls = learning.Resolve(_ => 102, learnStart.AddMinutes(300));
    var weights = learning.Weights();
    var restoredLearning = new AgentPerformanceTracker();
    var restoredOk = restoredLearning.TryRestore(learning.Export()) &&
                     Math.Abs(restoredLearning.Weights()[AgentCouncil.TrendAgent] - weights[AgentCouncil.TrendAgent]) < 1e-12;
    Check(!duplicate && judgedCalls > 0 && weights[AgentCouncil.TrendAgent] > 1.3 && weights[AgentCouncil.BookAgent] < 0.7 &&
          weights[AgentCouncil.RiskAgent] == 1,
        "Agents qui apprennent : l'agent qui a eu raison pèse plus, celui qui s'est trompé pèse moins");
    Check(restoredOk && learning.CoachSummary().Contains(AgentCouncil.TrendAgent, StringComparison.Ordinal),
        "Agents qui apprennent : bilan sauvegardé et restauré, l'agent coach nomme le plus fiable");

    var mixed = new AgentContext("SOL-EUR", rising, new BookSentiment(0.2, 0.8, 2_000, 8_000), null, null,
        Array.Empty<MarketMoveEvent>(), 0);
    var trustTrend = AgentCouncil.Evaluate(mixed, new Dictionary<string, double> { [AgentCouncil.TrendAgent] = 2, [AgentCouncil.BookAgent] = 0.25 });
    var trustBook = AgentCouncil.Evaluate(mixed, new Dictionary<string, double> { [AgentCouncil.TrendAgent] = 0.25, [AgentCouncil.BookAgent] = 2 });
    Check(trustTrend.Score > trustBook.Score,
        "Agents qui apprennent : le conseil suit davantage l'agent le plus fiable");
}
{
    var ticketSettings = new LeverageSettings(10, 0.0005, 0, 0.005, 0);
    var shortPlan = LeverageTicketCalculator.Plan(TradeSide.Short, 100, 5, 50_000, 50_010,
        new ProtectionInput(true, ProtectionUnit.Percent, 0.02), new ProtectionInput(true, ProtectionUnit.Euros, 20),
        ticketSettings, 1_000);
    Check(
        shortPlan.IsValid && shortPlan.StopPrice > shortPlan.EntryPrice && shortPlan.TargetPrice < shortPlan.EntryPrice &&
        Math.Abs(shortPlan.Exposure - 500) < 1e-9 && shortPlan.LiquidationPrice > shortPlan.StopPrice &&
        shortPlan.Warnings.Any(warning => warning.Contains("découvert")),
        "Ticket à levier : vente à découvert avec stop au-dessus, objectif en dessous, liquidation plus loin");
    var wrongStop = LeverageTicketCalculator.Plan(TradeSide.Long, 100, 3, 50_000, 50_010,
        new ProtectionInput(true, ProtectionUnit.Price, 51_000), ProtectionInput.Off, ticketSettings, 1_000);
    Check(!wrongStop.IsValid, "Ticket à levier : stop loss du mauvais côté refusé");
}
// --- Multi-actifs : actions, ETF, matières premières (Yahoo Finance, en euros) ---
{
    var chartNow = new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.Zero);
    var chartJson = JsonDocument.Parse(
        "{\"chart\":{\"result\":[{\"meta\":{\"currency\":\"USD\",\"symbol\":\"AAPL\",\"regularMarketPrice\":220.5," +
        "\"chartPreviousClose\":218.0,\"regularMarketTime\":" + chartNow.AddMinutes(-1).ToUnixTimeSeconds() + "," +
        "\"currentTradingPeriod\":{\"regular\":{\"start\":" + chartNow.AddHours(-1).ToUnixTimeSeconds() +
        ",\"end\":" + chartNow.AddHours(5).ToUnixTimeSeconds() + "}}}," +
        "\"indicators\":{\"quote\":[{\"close\":[219.0,null,220.0,220.5]}]}}],\"error\":null}}");
    var chartData = YahooChartClient.ParseChart(chartJson.RootElement);
    TraditionalMarkets.TryGet("AAPL-EUR", out var apple);
    var openSnapshot = chartData is null ? null : YahooChartClient.ToSnapshot(apple, chartData, 1.10, chartNow);
    var openQuote = openSnapshot?.ToQuote();
    Check(chartData is { Price: 220.5, Currency: "USD" } && chartData.Closes.Count == 3 &&
          openSnapshot is { IsOpen: true } && Math.Abs(openSnapshot.PriceEuros - 220.5 / 1.10) < 1e-9 &&
          Math.Abs(openSnapshot.Change24h - (220.5 / 218.0 - 1)) < 1e-9 &&
          openQuote is not null && openQuote.IsFresh(chartNow, TimeSpan.FromSeconds(20)) && openQuote.Ask > openQuote.Bid,
        "Multi-actifs : cours Yahoo lu, converti en euros, cotation fraîche quand le marché est ouvert");
    var closedSnapshot = YahooChartClient.ToSnapshot(apple, chartData! with { LastTradeUtc = chartNow.AddHours(-16) }, 1.10, chartNow);
    Check(closedSnapshot is { IsOpen: false } && !closedSnapshot.ToQuote().IsFresh(chartNow, TimeSpan.FromSeconds(20)),
        "Multi-actifs : marché fermé = cotation périmée, donc aucun ordre fictif possible");
    Check(TraditionalMarkets.Catalog.Select(asset => asset.Product).Distinct(StringComparer.OrdinalIgnoreCase).Count() == TraditionalMarkets.Catalog.Count &&
          TraditionalMarkets.Catalog.Any(asset => asset.Class == AssetClass.Action) &&
          TraditionalMarkets.Catalog.Any(asset => asset.Class == AssetClass.Etf) &&
          TraditionalMarkets.Catalog.Any(asset => asset.Class == AssetClass.MatierePremiere) &&
          !TraditionalMarkets.IsTraditional("BTC-EUR") && TraditionalMarkets.IsTraditional("OR-EUR") &&
          double.IsNaN(TraditionalMarkets.ToEuros(10, "JPY", 1.1)) && TraditionalMarkets.ToEuros(10, "EUR", 1.1) == 10,
        "Multi-actifs : catalogue actions / ETF / matières premières sans doublon, devises non gérées refusées");
}
// --- Trader IA 2.2 : forex, indices, mini-contrats, actualité, pyramide des agents ---
{
    Check(TraditionalMarkets.Catalog.Any(asset => asset.Class == AssetClass.Forex) &&
          TraditionalMarkets.Catalog.Any(asset => asset.Class == AssetClass.Indice) &&
          TraditionalMarkets.Catalog.Any(asset => asset.Class == AssetClass.MiniContrat) &&
          TraditionalMarkets.ClassLabel(AssetClass.Forex) == "Forex" &&
          TraditionalMarkets.ClassLabel(AssetClass.MiniContrat) == "Mini-contrats" &&
          AgentHierarchy.Chiefs.Select(chief => chief.Class).Distinct().Count() == 7,
        "Catégories XTrend : forex, indices, mini-contrats, avec un chef d'agents par classe");

    var newsNow = new DateTimeOffset(2026, 12, 11, 18, 0, 0, TimeSpan.Zero);
    const string rss = "<?xml version=\"1.0\"?><rss><channel>" +
                       "<item><title>Le bitcoin bondit après la Fed - Les Echos</title><link>https://example.com/a</link><pubDate>Thu, 11 Dec 2026 17:00:00 GMT</pubDate></item>" +
                       "<item><title>Bitcoin : nouveau record historique</title><link>https://example.com/b</link><pubDate>Thu, 11 Dec 2026 16:00:00 GMT</pubDate><source>Boursier</source></item>" +
                       "<item><title>Le pétrole chute, l'OPEP inquiète</title><link>https://example.com/c</link><pubDate>Thu, 11 Dec 2026 15:00:00 GMT</pubDate></item>" +
                       "<item><title>Travaux : le sol se dérobe sous un immeuble</title><link>https://example.com/d</link><pubDate>Thu, 11 Dec 2026 15:00:00 GMT</pubDate></item>" +
                       "</channel></rss>";
    var parsed = NewsFeeds.Parse(rss, "Test");
    Check(parsed.Count == 4 && parsed[0].Title == "Le bitcoin bondit après la Fed" && parsed[0].Source == "Les Echos" &&
          parsed[1].Source == "Boursier" && parsed[0].Tone > 0 && parsed[2].Tone < 0,
        "Actualité : flux RSS lu (titre, source, date) et ton positif / négatif reconnu");
    var btcNews = NewsAgent.Evaluate("BTC-EUR", null, parsed, newsNow);
    var oilNews = NewsAgent.Evaluate("PETROLE-EUR", "Pétrole WTI", parsed, newsNow);
    var solNews = NewsAgent.Evaluate("SOL-EUR", null, parsed, newsNow);
    var staleNews = NewsAgent.Evaluate("BTC-EUR", null, parsed, newsNow.AddDays(3));
    Check(btcNews.Stance == AgentStance.Buy && !btcNews.Abstains && oilNews.Stance == AgentStance.Sell &&
          solNews.Abstains && staleNews.Abstains &&
          !NewsAgent.Mentions(new NewsItem("Bitcoin or Ethereum?", "x", "", newsNow), NewsAgent.Keywords("OR-EUR", "Or (once)")),
        "Agent actualité : achat sur bonnes nouvelles, vente sur mauvaises, s'abstient sans titre récent (pas de confusion « le sol » / « or »)");

    AgentOpinion Op(string agent, AgentStance stance, double strength) => new(agent, stance, strength, "test");
    AgentVerdict Council(params AgentOpinion[] opinions) => new(opinions, AgentStance.Neutral, 0.4, "conseil");
    var neutralNews = new AgentOpinion(NewsAgent.Name, AgentStance.Neutral, 0, "rien", true);
    var bullishCouncil = Council(
        Op(AgentCouncil.BookAgent, AgentStance.Buy, 0.8), Op(AgentCouncil.ConsensusAgent, AgentStance.Buy, 0.7),
        Op(AgentCouncil.TrendAgent, AgentStance.Buy, 0.6), Op(AgentCouncil.RiskAgent, AgentStance.Neutral, 0),
        Op(AgentCouncil.FeeAgent, AgentStance.Neutral, 0));
    var go = AgentHierarchy.Decide(bullishCouncil, AssetClass.Crypto, neutralNews, true);
    var closed = AgentHierarchy.Decide(bullishCouncil, AssetClass.Action, neutralNews, false);
    var vetoed = AgentHierarchy.Decide(Council(
        Op(AgentCouncil.BookAgent, AgentStance.Buy, 0.8), Op(AgentCouncil.ConsensusAgent, AgentStance.Buy, 0.7),
        Op(AgentCouncil.TrendAgent, AgentStance.Buy, 0.6), Op(AgentCouncil.RiskAgent, AgentStance.Caution, 0.8),
        Op(AgentCouncil.FeeAgent, AgentStance.Neutral, 0)), AssetClass.Crypto, neutralNews, true);
    Check(go.Chief.Class == AssetClass.Crypto && go.Final.Stance == AgentStance.Buy && go.FinalScore > 0.5 &&
          go.Final.Opinions.Any(opinion => opinion.Agent == NewsAgent.Name),
        "Pyramide : le chef crypto suit ses spécialistes et le stratège confirme l'achat");
    Check(closed.Chief.Class == AssetClass.Action && closed.Final.Stance == AgentStance.Neutral && Math.Abs(closed.FinalScore) <= 0.24,
        "Pyramide : marché fermé, le stratège attend la réouverture");
    Check(vetoed.RiskVeto && vetoed.Final.Stance == AgentStance.Neutral && vetoed.RiskReason.StartsWith("VETO", StringComparison.Ordinal),
        "Pyramide : le gardien du risque peut bloquer une décision (veto)");
    var split = AgentHierarchy.Decide(new AgentVerdict(bullishCouncil.Opinions, AgentStance.Sell, -0.5, "conseil"),
        AssetClass.Crypto, neutralNews, true);
    Check(split.FinalScore < go.FinalScore && split.StrategistReason.Contains("pas d'accord", StringComparison.Ordinal),
        "Pyramide : désaccord chef / conseil = conviction réduite");
}
// --- Trader IA 2.3 : point clé (signal haussier / baissier) ---
{
    var closes = new[] { 100.0, 104, 98, 102, 101 };
    var above = KeyLevels.Compute(closes, 106);
    var below = KeyLevels.Compute(closes, 95);
    Check(above is not null && below is not null && Math.Abs(above.Pivot - (104 + 98 + 101) / 3.0) < 1e-9 &&
          above.Resistance > above.Pivot && above.Support < above.Pivot &&
          above.Bias == 1 && below.Bias == -1 && KeyLevels.Compute(new[] { 100.0 }, 100) is null,
        "Point clé : pivot, résistance, support, biais haussier au-dessus et baissier en dessous");
}
// --- Trader IA 2.5 : stops adaptés à l'agitation, détention minimum, bulletin et pause des agents ---
{
    var active = AgentTraderSettings.Active;
    var calm = active.ProtectionFor(0.01, 0.011);
    var agitated = active.ProtectionFor(0.04, 0.011);
    var extreme = active.ProtectionFor(0.30, 0.011);
    Check(Math.Abs(calm.Stop - 0.025) < 1e-12 && Math.Abs(agitated.Stop - 0.04) < 1e-12 && Math.Abs(extreme.Stop - 0.08) < 1e-12 &&
          calm.Target >= 2 * calm.Stop + 0.011 - 1e-12 && agitated.Target >= 2 * agitated.Stop + 0.011 - 1e-12 &&
          AgentTraderSettings.Prudent.ProtectionFor(0.05, 0.011).Stop == AgentTraderSettings.Prudent.StopFraction,
        "Mode actif : stop d'au moins 2,5 %, plus large quand le marché s'agite (max 8 %), objectif ≥ 2 × stop + frais");

    var holdNow = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    var holdBook = new LeveragedPaperBook("Agents IA", 1_000, new LeverageSettings(10, 0.0005, 0, 0.005, 0));
    holdBook.TryOpen("BTC-EUR", TradeSide.Long, 100, 2, 99.9, 100.1, 95, 110, holdNow, "Agents", out _, out _);
    var against = new AgentVerdict(new[] { new AgentOpinion(AgentCouncil.DeepTrendAgent, AgentStance.Sell, 0.5, "fond") },
        AgentStance.Sell, -0.6, "baisse");
    Check(AgentTrader.Decide(against, "BTC-EUR", holdBook, active, holdNow.AddMinutes(30), null) is null &&
          AgentTrader.Decide(against, "BTC-EUR", holdBook, active, holdNow.AddHours(3), null) is { Close: true } &&
          active.EffectiveCooldown >= TimeSpan.FromHours(1) && active.MaximumPositions <= 4,
        "Mode actif : pas de sortie sur changement d'avis avant 2 h, 1 h de pause par marché, 4 positions max");

    var tracker = new AgentPerformanceTracker(TimeSpan.FromMinutes(30), 0.0065, TimeSpan.Zero, 0.011);
    var t0 = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
    for (var index = 0; index < 35; index++)
    {
        var at = t0.AddMinutes(index * 40);
        // Le « mauvais » agent dit achat, le bon dit vente, et le prix baisse de 1 % à chaque fois.
        tracker.Record($"M{index}", new AgentVerdict(new[]
        {
            new AgentOpinion(AgentCouncil.TrendAgent, AgentStance.Buy, 0.6, "hausse"),
            new AgentOpinion(AgentCouncil.BookAgent, AgentStance.Sell, 0.6, "baisse")
        }, AgentStance.Neutral, 0, "test"), 100, at);
        tracker.Resolve(_ => 99, at.AddMinutes(31));
    }
    var report = tracker.Records().ToDictionary(record => record.Agent);
    var weights = tracker.Weights();
    var muted = AgentCouncil.Evaluate(new AgentContext("ETH-EUR", Enumerable.Range(0, 60).Select(index => 100 + index * 0.5).ToList(),
        null, null, null, Array.Empty<MarketMoveEvent>(), 0), weights);
    Check(report[AgentCouncil.TrendAgent].Paused && weights[AgentCouncil.TrendAgent] == 0 &&
          !report[AgentCouncil.BookAgent].Paused && report[AgentCouncil.BookAgent].RecentGrossAverage > 0 &&
          report[AgentCouncil.TrendAgent].RecentNetEuros(0.011) < 0 && report[AgentCouncil.BookAgent].Wrong == 0 &&
          muted.Opinions.Any(opinion => opinion.Agent == AgentCouncil.TrendAgent) &&
          tracker.CoachSummary().Contains("En pause", StringComparison.Ordinal),
        "Bulletin des agents : gains, pertes, résultat net après frais ; l'agent qui se trompe de sens est mis en pause (poids 0)");
    var restored = new AgentPerformanceTracker();
    Check(restored.TryRestore(tracker.Export()) && restored.Records().Single(record => record.Agent == AgentCouncil.TrendAgent).Paused,
        "Bulletin des agents : la pause et l'historique récent sont conservés à la fermeture de l'appli");
}
// --- Trader IA 2.6 (audit) : vrai veto du risque, tendance de fond notée sur 24 h ---
{
    AgentOpinion Op(string agent, AgentStance stance, double strength) => new(agent, stance, strength, "test");
    var a26NoNews = new AgentOpinion(NewsAgent.Name, AgentStance.Neutral, 0, "rien", true);
    var a26MaxBull = new AgentVerdict(new[]
    {
        Op(AgentCouncil.BookAgent, AgentStance.Buy, 1), Op(AgentCouncil.ConsensusAgent, AgentStance.Buy, 1),
        Op(AgentCouncil.TrendAgent, AgentStance.Buy, 1), Op(AgentCouncil.MonitorAgent, AgentStance.Buy, 1),
        Op(AgentCouncil.RiskAgent, AgentStance.Caution, 1), Op(AgentCouncil.FeeAgent, AgentStance.Neutral, 0),
        Op(AgentCouncil.DeepTrendAgent, AgentStance.Buy, 1)
    }, AgentStance.Buy, 1, "conseil");
    var a26Blocked = AgentHierarchy.Decide(a26MaxBull, AssetClass.Crypto, a26NoNews, true);
    var a26VetoNow = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    var a26EmptyBook = new LeveragedPaperBook("Agents IA", 10_000);
    Check(a26Blocked.RiskVeto && a26Blocked.Final.EntryBlocked && Math.Abs(a26Blocked.FinalScore) < 0.25 && a26Blocked.Final.Stance == AgentStance.Neutral &&
          AgentTrader.Decide(a26Blocked.Final, "BTC-EUR", a26EmptyBook, AgentTraderSettings.Active, a26VetoNow, null) is null,
        "Veto du risque : aucune entrée même quand tous les agents sont à 100 % (mode actif compris)");

    var a26Learn = new AgentPerformanceTracker(TimeSpan.FromMinutes(30), 0.0065, TimeSpan.FromMinutes(5));
    var a26Start = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
    var a26Calls = new AgentVerdict(new[]
    {
        Op(AgentCouncil.TrendAgent, AgentStance.Buy, 0.6), Op(AgentCouncil.DeepTrendAgent, AgentStance.Buy, 0.5)
    }, AgentStance.Buy, 0.5, "test");
    var a26First = a26Learn.Record("BTC-EUR", a26Calls, 100, a26Start);
    var a26Again = a26Learn.Record("BTC-EUR", a26Calls, 100, a26Start.AddMinutes(10));
    var a26PendingAfter = a26Learn.PendingCount;
    // À 30 min, le prix a baissé (la tendance courte a tort) ; la tendance de fond n'est pas encore notée.
    a26Learn.Resolve(_ => 99, a26Start.AddMinutes(41));
    var a26Early = a26Learn.Records().ToDictionary(r => r.Agent);
    // À 24 h, le prix a monté de 3 % : la tendance de fond a raison.
    a26Learn.Resolve(_ => 103, a26Start.AddHours(24.5));
    var a26Late = a26Learn.Records().ToDictionary(r => r.Agent);
    var a26RestoredHorizon = new AgentPerformanceTracker();
    a26RestoredHorizon.TryRestore(a26Learn.Export());
    Check(a26First && a26Again && a26PendingAfter == 3 && a26Learn.HorizonFor(AgentCouncil.DeepTrendAgent) == TimeSpan.FromHours(24) &&
          a26Early[AgentCouncil.TrendAgent].Wrong == 2 && a26Early[AgentCouncil.DeepTrendAgent].Judged == 0 &&
          a26Late[AgentCouncil.DeepTrendAgent].Correct == 1 && a26Late[AgentCouncil.DeepTrendAgent].Wrong == 0 &&
          a26Learn.PendingCount == 0,
        "Notation : tendance de fond jugée à 24 h (une fois par jour), les agents rapides à 30 min");
    var a26Reloaded = new AgentPerformanceTracker();
    a26Learn.Record("ETH-EUR", a26Calls, 100, a26Start.AddDays(2));
    Check(a26Reloaded.TryRestore(a26Learn.Export()) && a26Reloaded.Export().Pending.Any(p => p.Horizon == TimeSpan.FromHours(24)),
        "Notation : l'horizon de 24 h est conservé à la fermeture de l'appli");
}
// --- Trader IA 2.7 (audit Gemini) : objectif net ≥ 2 × perte nette, validation glissante frais du comptant ---
{
    var g27Plan = AgentTraderSettings.Active.ProtectionFor(0.01, 0.013);
    var g27NetGain = g27Plan.Target - 0.013;
    var g27NetLoss = g27Plan.Stop + 0.013;
    Check(Math.Abs(g27Plan.Stop - 0.025) < 1e-12 && g27NetGain >= 2 * g27NetLoss - 1e-12 && Math.Abs(g27Plan.Target - 0.089) < 1e-9,
        "Objectif : gain net à l'objectif ≥ 2 × perte nette au stop, frais du comptant compris (stop 2,5 % → objectif 8,9 %)");

    var g27Daily = Enumerable.Range(0, 700).Select(i =>
    {
        var close = 100 * Math.Pow(1.002, i) * (1 + 0.01 * Math.Sin(i / 9.0));
        return new Candle(1_700_000_000L + i * 86_400L, close * 0.99, close * 1.01, close, close, 1);
    }).ToList();
    var g27Wf = StrategyLab.WalkForwardDailyTrend("TEST", g27Daily, LabCosts.Taker, false);
    Check(g27Wf.Trades >= 1 && g27Wf.Exposure <= (700 - 365) / 699.0 + 1e-9 && g27Wf.FirstHalfReturn <= 0.001 &&
          StrategyLab.RunAll("TEST", g27Daily.SelectMany(d => Enumerable.Range(0, 24).Select(h =>
              new Candle(d.UnixTime + h * 3600L, d.Low, d.High, d.Open, d.Close, 1))).ToList(), LabCosts.Taker)
              .Any(r => r.Strategy.StartsWith("Validation glissante", StringComparison.Ordinal)),
        "Labo : validation glissante (choix sur 1 an, test sur les 90 jours suivants), aucun trade avant la 1re fenêtre");
}
// --- Banc d'essai des agents (rejoués heure par heure, frais du comptant) ---
{
    Check(AgentLab.Hold(new[] { 0, 1, 0, 0, -1, 0, 1 }, false).SequenceEqual(new[] { 0, 1, 1, 1, 0, 0, 1 }) &&
          AgentLab.Hold(new[] { 0, 1, 0, -1, 0 }, true).SequenceEqual(new[] { 0, 1, 1, -1, -1 }),
        "Banc des agents : on suit l'avis d'achat jusqu'à un avis contraire (un avis neutre ne fait pas sortir)");
    var benchCandles = new Dictionary<string, IReadOnlyList<Candle>>();
    foreach (var (name, drift) in new[] { ("A-EUR", 1.0004), ("B-EUR", 0.9997), ("C-EUR", 1.0001) })
        benchCandles[name] = Enumerable.Range(0, 24 * 90).Select(i =>
        {
            var close = 100 * Math.Pow(drift, i) * (1 + 0.02 * Math.Sin(i / 17.0));
            return new Candle(1_700_000_000L + i * 3600L, close * 0.998, close * 1.002, close, close, 1);
        }).ToList();
    var bench = AgentLab.Run(benchCandles, LabCosts.Taker);
    Check(bench.Count == 3 * AgentLab.TestedAgents.Count &&
          bench.Any(r => r.Agent == AgentCouncil.TrendAgent && r.BuyCalls > 0 && r.SellCalls > 0) &&
          bench.Any(r => r.Agent == AgentCouncil.MarketAgent && r.BuyCalls + r.SellCalls > 0) &&
          bench.Any(r => r.Agent == AgentCouncil.DeepTrendAgent && r.BuyCalls > 0) &&
          bench.All(r => double.IsFinite(r.Baseline24h)),
        "Banc des agents : chaque agent rejouable donne des avis sur l'historique et est comparé au hasard");
}
// --- Trader IA 2.9.11 : humeur de la foule, familles d'agents, horizons, taille selon le stop, bulletin pour l'analyste ---
{
    var c11Fg = CrowdSources.ParseFearGreed("{\"data\":[{\"value\":\"7\",\"timestamp\":\"1797033600\"},{\"value\":\"55\",\"timestamp\":\"1796947200\"},{\"value\":\"x\",\"timestamp\":\"1\"}]}");
    var c11Now = CrowdSources.ParseFundingNow("[{\"symbol\":\"BTCUSDT\",\"lastFundingRate\":\"0.00040000\"},{\"symbol\":\"ETHBTC\",\"lastFundingRate\":\"0.1\"}]");
    var c11Hist = CrowdSources.ParseFundingHistory("[{\"fundingTime\":1796976000001,\"fundingRate\":\"-0.0002\"}]");
    Check(c11Fg.Count == 2 && c11Fg[0].Value == 55 && c11Fg[1].Value == 7 &&
          c11Now.Count == 1 && Math.Abs(c11Now["BTC-EUR"] - 0.0004) < 1e-12 &&
          c11Hist.Count == 1 && c11Hist[0].UnixTime == 1796976000 &&
          CrowdSources.BinanceSymbol("SOL-EUR") == "SOLUSDT" &&
          CrowdSources.ValueAt(c11Fg, 1797033599, 86_400 * 2) == 55 && CrowdSources.ValueAt(c11Fg, 1796947199, 86_400) is null &&
          CrowdSources.ValueAt(c11Fg, 1797033600 + 86_400 * 3, 86_400) is null,
        "Humeur de la foule : peur/avidité et financement lus, jamais une valeur du futur ni trop vieille");
    var c11Prices = Enumerable.Repeat(100d, 60).ToList();
    AgentContext Crowd(double? fg, double? funding) =>
        new("BTC-EUR", c11Prices, null, null, null, Array.Empty<MarketMoveEvent>(), 0, FearGreed: fg, FundingRate: funding);
    Check(AgentCouncil.FearGreed(Crowd(10, null)).Stance == AgentStance.Buy &&
          AgentCouncil.FearGreed(Crowd(90, null)).Stance == AgentStance.Sell &&
          AgentCouncil.FearGreed(Crowd(50, null)).Stance == AgentStance.Neutral &&
          AgentCouncil.FearGreed(Crowd(null, null)).Abstains &&
          AgentCouncil.Funding(Crowd(null, 0.0005)).Stance == AgentStance.Sell &&
          AgentCouncil.Funding(Crowd(null, -0.0003)).Stance == AgentStance.Buy &&
          AgentCouncil.Funding(Crowd(null, 0.0001)).Stance == AgentStance.Neutral &&
          AgentCouncil.Funding(Crowd(null, null)).Abstains &&
          AgentCouncil.Evaluate(Crowd(10, -0.0003)).Opinions.Any(o => o.Agent == AgentCouncil.FundingAgent && !o.Abstains),
        "Agents peur/avidité et financement : à contre-courant de la foule, muets sans données (actions, ETF…)");
    var c11Active = new[] { AgentCouncil.TrendAgent, AgentCouncil.BreakoutAgent, AgentCouncil.MonitorAgent, AgentCouncil.DeepTrendAgent };
    AgentOpinion C11(string agent, AgentStance stance) => new(agent, stance, 0.5, "test");
    var c11Echo = AgentCouncil.Evaluate(Crowd(null, null)); // juste pour vérifier que l'évaluation tourne
    Check(Math.Abs(AgentCouncil.FamilyShare(AgentCouncil.TrendAgent, c11Active) - 1d / 3) < 1e-12 &&
          AgentCouncil.FamilyShare(AgentCouncil.DeepTrendAgent, c11Active) == 1 &&
          AgentCouncil.FamilyShare(AgentCouncil.TrendAgent, new[] { AgentCouncil.TrendAgent }) == 1 &&
          c11Echo.Opinions.Count >= 12,
        "Familles d'agents : tendance courte, cassure, moniteur et consensus se partagent une seule voix");
    var c11Echoes = AgentHierarchy.Decide(new AgentVerdict(new[]
    {
        C11(AgentCouncil.TrendAgent, AgentStance.Buy), C11(AgentCouncil.BreakoutAgent, AgentStance.Buy),
        C11(AgentCouncil.MonitorAgent, AgentStance.Buy), C11(AgentCouncil.ConsensusAgent, AgentStance.Buy),
        C11(AgentCouncil.DeepTrendAgent, AgentStance.Sell)
    }, AgentStance.Buy, 0.3, "conseil"), AssetClass.Crypto, new AgentOpinion(NewsAgent.Name, AgentStance.Neutral, 0, "rien", true), true);
    Check(c11Echoes.ChiefScore < 0.3,
        "Familles d'agents : quatre agents d'élan d'accord ne valent plus quatre voix face à la tendance de fond");
    var c11Tracker = new AgentPerformanceTracker(perAgentHorizons: true);
    var c11Plain = new AgentPerformanceTracker();
    Check(c11Tracker.HorizonFor(AgentCouncil.BookAgent) == TimeSpan.FromHours(1) &&
          c11Tracker.HorizonFor(AgentCouncil.TrendAgent) == TimeSpan.FromHours(4) &&
          c11Tracker.HorizonFor(AgentCouncil.FearGreedAgent) == TimeSpan.FromHours(24) &&
          c11Tracker.HorizonFor(AgentCouncil.DeepTrendAgent) == TimeSpan.FromHours(24) &&
          c11Plain.HorizonFor(AgentCouncil.TrendAgent) == c11Plain.Horizon &&
          AgentCouncil.DirectionalAgents.All(agent => AgentPerformanceTracker.AgentHorizons.ContainsKey(agent)),
        "Notation : chaque agent est noté sur son propre horizon (1 h, 4 h ou 24 h)");
    var c11T0 = new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
    c11Tracker.Record("BTC-EUR", new AgentVerdict(new[] { C11(AgentCouncil.BookAgent, AgentStance.Buy), C11(AgentCouncil.TrendAgent, AgentStance.Buy) },
        AgentStance.Buy, 0.5, "x"), 100, c11T0);
    var c11At1h = c11Tracker.Resolve(_ => 102, c11T0.AddMinutes(61));
    var c11At4h = c11Tracker.Resolve(_ => 102, c11T0.AddHours(4).AddMinutes(1));
    Check(c11At1h == 1 && c11At4h == 1,
        "Notation : l'agent carnet est jugé après 1 h, l'agent tendance après 4 h");
    var c11Active2 = AgentTraderSettings.Active;
    var c11Narrow = c11Active2.MarginFor(1_000, 0.025, 0.013);
    var c11Wide = c11Active2.MarginFor(1_000, 0.08, 0.013);
    Check(c11Narrow > c11Wide && c11Wide >= 20 && c11Narrow <= c11Active2.MarginPerTrade * 2 &&
          Math.Abs(c11Wide * c11Active2.Leverage * (0.08 + 0.013) - 10) < 0.1 &&
          AgentTraderSettings.Prudent.MarginFor(1_000, 0.05, 0.013) == AgentTraderSettings.Prudent.MarginPerTrade,
        "Taille de position : perte au stop ≈ 1 % du capital (stop large = petite mise), bornée");
    var c11Prompt = LlmAnalystPrompt.Build(new LlmMarketBrief("BTC-EUR", "Bitcoin", "crypto", 100, 0, c11Prices, null,
        Array.Empty<AgentOpinion>(), Array.Empty<string>(), true, 0.013,
        new[] { "Agent tendance (noté à 4 h) : 3 justes, 9 faux, résultat moyen -0,20 % sur 12 avis — EN PAUSE" }));
    Check(c11Prompt.Contains("Bulletin en direct des agents") && c11Prompt.Contains("EN PAUSE") &&
          c11Prompt.Contains("seule la tendance de fond"),
        "Analyste IA : reçoit le bulletin des agents et le résultat du banc d'essai");
}
// --- Étape 4 : barrière réelle Coinbase (verrouillée), signature JWT, bulletin des agents ---
{
    var gateNow = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    using var ecKey = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
    var pem = ecKey.ExportECPrivateKeyPem();
    var keyJson = JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = "organizations/test/apiKeys/abc123", ["privateKey"] = pem });
    Check(CoinbaseCredentials.TryParseKeyFile(keyJson, out var creds, out var credError) && creds is not null && credError.Length == 0 &&
          !creds.ToString().Contains("PRIVATE", StringComparison.Ordinal),
        "Clé Coinbase : fichier JSON lu, le secret n'apparaît jamais à l'affichage");
    Check(!CoinbaseCredentials.TryParseKeyFile("{\"name\":\"x\",\"privateKey\":\"pas une clé\"}", out _, out var badError) && badError.Length > 0,
        "Clé Coinbase : clé illisible refusée avec un message clair");

    var jwt = CoinbaseJwt.Create(creds!, "post", "/api/v3/brokerage/orders?x=1", gateNow, "abcd");
    var parts = jwt.Split('.');
    var jwtHeader = JsonDocument.Parse(CoinbaseJwt.FromBase64Url(parts[0])).RootElement;
    var jwtPayload = JsonDocument.Parse(CoinbaseJwt.FromBase64Url(parts[1])).RootElement;
    Check(parts.Length == 3 && jwtHeader.GetProperty("alg").GetString() == "ES256" &&
          jwtHeader.GetProperty("kid").GetString() == "organizations/test/apiKeys/abc123" &&
          jwtPayload.GetProperty("iss").GetString() == "cdp" &&
          jwtPayload.GetProperty("uri").GetString() == "POST api.coinbase.com/api/v3/brokerage/orders" &&
          jwtPayload.GetProperty("exp").GetInt64() - jwtPayload.GetProperty("nbf").GetInt64() == 120 &&
          creds!.Verify(parts[0] + "." + parts[1], CoinbaseJwt.FromBase64Url(parts[2])),
        "JWT Coinbase : ES256, uri sans paramètres, validité 2 min, signature vérifiable");

    var gate = new LiveExecutionGate(new LiveTradingSettings(LiveTradingMode.Live, 25, 60, 2));
    var safeKey = new CoinbaseKeyPermissions(true, true, false, "p1", "DEFAULT");
    var buy = new LiveOrderIntent("BTC-EUR", LiveOrderSide.Buy, 20, 0, "Agent tendance", "test");
    var locked = gate.Evaluate(buy, safeKey, 0, 0, gateNow);
    Check(!gate.RealTradingUnlocked && gate.EffectiveMode == LiveTradingMode.Paper && locked.Outcome == LiveGateOutcome.PaperOnly &&
          gate.Authorize(locked, true, gateNow) is null,
        "Barrière réelle : verrouillée d'usine, même réglée sur Réel tout reste en fictif");
    Check(new LiveExecutionGate().EffectiveMode == LiveTradingMode.Paper, "Barrière réelle : mode par défaut = argent fictif");

    var bad = false;
    try { gate.Unlock(false); } catch (InvalidOperationException) { bad = true; }
    Check(bad && !gate.RealTradingUnlocked, "Barrière réelle : impossible de déverrouiller sans confirmation humaine");

    gate.Unlock(true);
    Check(gate.Evaluate(buy with { QuoteEuros = 30 }, safeKey, 0, 0, gateNow).Outcome == LiveGateOutcome.Refused &&
          gate.Evaluate(buy, new CoinbaseKeyPermissions(true, true, true, "p", "DEFAULT"), 0, 0, gateNow).Outcome == LiveGateOutcome.Refused &&
          gate.Evaluate(buy, null, 0, 0, gateNow).Outcome == LiveGateOutcome.Refused &&
          gate.Evaluate(buy with { Leverage = 3 }, safeKey, 0, 0, gateNow).Outcome == LiveGateOutcome.Refused &&
          gate.Evaluate(buy with { Product = "BTC-USD" }, safeKey, 0, 0, gateNow).Outcome == LiveGateOutcome.Refused &&
          gate.Evaluate(buy, safeKey, 2, 0, gateNow).Outcome == LiveGateOutcome.Refused &&
          gate.Evaluate(new LiveOrderIntent("BTC-EUR", LiveOrderSide.Sell, 0, 0.5, "Agent", "t"), safeKey, 0, 0.1, gateNow).Outcome == LiveGateOutcome.Refused,
        "Barrière réelle : refuse dépassement, clé avec retraits, clé non vérifiée, levier, hors euros, trop de positions, vente non détenue");

    var first = gate.Evaluate(buy, safeKey, 0, 0, gateNow);
    var ticket1 = gate.Authorize(first, false, gateNow);
    var ticket2 = gate.Authorize(gate.Evaluate(buy, safeKey, 0, 0, gateNow), false, gateNow);
    var overBudget = gate.Evaluate(buy with { QuoteEuros = 25 }, safeKey, 0, 0, gateNow);
    Check(first.Outcome == LiveGateOutcome.Approved && ticket1 is not null && ticket2 is not null &&
          ticket1.ClientOrderId != ticket2.ClientOrderId && Math.Abs(gate.SpentToday(gateNow) - 40) < 1e-9 &&
          overBudget.Outcome == LiveGateOutcome.Refused,
        "Barrière réelle : budget du jour décompté, ticket unique par ordre, refus au-delà du budget");

    gate.TriggerEmergencyStop();
    Check(gate.EffectiveMode == LiveTradingMode.Off && gate.Evaluate(buy with { QuoteEuros = 5 }, safeKey, 0, 0, gateNow.AddDays(1)).Outcome == LiveGateOutcome.Refused,
        "Barrière réelle : l'arrêt d'urgence bloque tout");
    gate.ResetEmergencyStop();
    gate.Configure(new LiveTradingSettings(LiveTradingMode.Assisted, 25, 60, 2));
    var assisted = gate.Evaluate(buy with { QuoteEuros = 5 }, safeKey, 0, 0, gateNow.AddDays(1));
    Check(assisted.Outcome == LiveGateOutcome.NeedsConfirmation && gate.Authorize(assisted, false, gateNow.AddDays(1)) is null &&
          gate.Authorize(assisted, true, gateNow.AddDays(1)) is { ConfirmedByHuman: true },
        "Barrière réelle : en mode Assisté, rien ne part sans ton clic");

    var rules = new CoinbaseProductRules("BTC-EUR", 0.00000001, 0.01, 1, false, false, false);
    var body = JsonDocument.Parse(CoinbaseTradingClient.BuildMarketOrderBody("cid", "BTC-EUR", LiveOrderSide.Buy, 12.349, rules)).RootElement;
    var sellBody = JsonDocument.Parse(CoinbaseTradingClient.BuildMarketOrderBody(null, "BTC-EUR", LiveOrderSide.Sell, 0.123456789, rules)).RootElement;
    Check(body.GetProperty("side").GetString() == "BUY" &&
          body.GetProperty("order_configuration").GetProperty("market_market_ioc").GetProperty("quote_size").GetString() == "12.34" &&
          sellBody.GetProperty("order_configuration").GetProperty("market_market_ioc").GetProperty("base_size").GetString() == "0.12345678" &&
          !sellBody.TryGetProperty("client_order_id", out _),
        "Ordre Coinbase : corps au marché, montant arrondi vers le bas au pas autorisé");

    var preview = CoinbaseTradingClient.ParsePreview(JsonDocument.Parse(
        "{\"order_total\":\"12.41\",\"commission_total\":\"0.07\",\"quote_size\":\"12.34\",\"base_size\":\"0.00013\",\"best_bid\":\"94000\",\"best_ask\":\"94010\",\"errs\":[],\"warning\":[\"UNKNOWN\"],\"preview_id\":\"pv\"}").RootElement);
    var rejected = CoinbaseTradingClient.ParseOrderResult(JsonDocument.Parse(
        "{\"success\":false,\"error_response\":{\"error\":\"INSUFFICIENT_FUND\",\"message\":\"Insufficient balance\"}}").RootElement, "cid");
    var accepted = CoinbaseTradingClient.ParseOrderResult(JsonDocument.Parse(
        "{\"success\":true,\"success_response\":{\"order_id\":\"o1\",\"client_order_id\":\"cid\"}}").RootElement, "cid");
    var perms = CoinbaseTradingClient.ParsePermissions(JsonDocument.Parse(
        "{\"can_view\":true,\"can_trade\":true,\"can_transfer\":false,\"portfolio_uuid\":\"u\",\"portfolio_type\":\"DEFAULT\"}").RootElement);
    var balances = CoinbaseTradingClient.ParseBalances(JsonDocument.Parse(
        "{\"accounts\":[{\"currency\":\"EUR\",\"available_balance\":{\"value\":\"150.5\",\"currency\":\"EUR\"},\"hold\":{\"value\":\"0\"}}]}").RootElement);
    Check(preview.Ok && Math.Abs(preview.Commission - 0.07) < 1e-9 && preview.Warnings.Count == 0 &&
          !rejected.Success && rejected.Error.Contains("INSUFFICIENT_FUND", StringComparison.Ordinal) &&
          accepted.Success && accepted.OrderId == "o1" && perms.SafeForAgents &&
          balances.Count == 1 && Math.Abs(balances[0].Available - 150.5) < 1e-9,
        "Réponses Coinbase : aperçu, ordre refusé/accepté, permissions et soldes lus");

    var unauthorizedHandler = new StubHandler(System.Net.HttpStatusCode.Unauthorized, "{}");
    using var tradingClient = new CoinbaseTradingClient(creds!, unauthorizedHandler, () => gateNow);
    var unauthorizedMessage = string.Empty;
    try { tradingClient.GetPermissionsAsync(CancellationToken.None).GetAwaiter().GetResult(); }
    catch (HttpRequestException exception) { unauthorizedMessage = exception.Message; }
    Check(unauthorizedMessage.Contains("401", StringComparison.Ordinal) &&
          unauthorizedHandler.LastAuthorization.StartsWith("Bearer ", StringComparison.Ordinal) &&
          unauthorizedHandler.LastPath == "/api/v3/brokerage/key_permissions",
        "Client Coinbase : jeton Bearer envoyé, refus 401 expliqué en français");
    Check(typeof(CoinbaseTradingClient).GetMethods().All(method =>
            !method.Name.Contains("Withdraw", StringComparison.OrdinalIgnoreCase) &&
            !method.Name.Contains("Transfer", StringComparison.OrdinalIgnoreCase) &&
            !method.Name.Contains("Convert", StringComparison.OrdinalIgnoreCase)),
        "Client Coinbase : aucune méthode de retrait, transfert ou conversion");

    // Compte miroir du réel : 120 achats sur 40 jours, +3 % (gagnant) ou −2,5 % (perdant) avant frais,
    // plus des ventes à découvert très gagnantes qui ne doivent PAS compter (impossibles en réel).
    var t0 = gateNow.AddDays(-40);
    var sampleTrades = Enumerable.Range(0, 120).Select(i => new LeveragedTrade(
        i % 2 == 0 ? "BTC-EUR" : "ETH-EUR", TradeSide.Long, 2, 100, 100, i % 3 == 0 ? 97.5 : 103,
        i % 3 == 0 ? -5 : 6, i % 3 == 0 ? LeveragedExitReason.StopLoss : LeveragedExitReason.TakeProfit,
        t0.AddHours(i * 7), t0.AddHours(i * 7 + 2), "Agents IA")).ToList();
    var shorts = Enumerable.Range(0, 10).Select(i => new LeveragedTrade("SOL-EUR", TradeSide.Short, 2, 100, 100, 90, 20,
        LeveragedExitReason.TakeProfit, t0.AddHours(i), t0.AddHours(i + 1), "Agents IA")).ToList();
    var card = AgentScorecard.Compute(sampleTrades.Concat(shorts).ToList(), gateNow);
    var emptyCard = AgentScorecard.Compute(Array.Empty<LeveragedTrade>(), gateNow);
    // 80 gagnants à +3 % − 1,3 % = +1,70 €, 40 perdants à −2,5 % − 1,3 % = −3,80 € (mise 100 €).
    Check(card.Trades == 120 && card.Wins == 80 && card.IgnoredShorts == 10 &&
          Math.Abs(card.NetProfitLoss - (80 * 1.7 - 40 * 3.8)) < 1e-6 && !card.ReadyForReal &&
          card.Criteria.Count == 7 && !emptyCard.ReadyForReal && emptyCard.Verdict.StartsWith("Pas encore", StringComparison.Ordinal),
        "Bulletin (miroir du réel) : achats seulement, frais du comptant 1,3 % : un trade à +3 % ne rapporte que 1,70 €");
    var fewTrades = AgentScorecard.Compute(sampleTrades.Take(32).Select(t => t with { ExitPrice = 106 }).ToList(), gateNow);
    Check(!fewTrades.ReadyForReal && fewTrades.NetProfitLoss > 0 &&
          fewTrades.Criteria.Any(c => !c.Passed && c.Label.Contains("100 achats", StringComparison.Ordinal)),
        "Bulletin (miroir du réel) : 32 trades gagnants ne suffisent plus (100 achats et 30 jours exigés)");
    var good = AgentScorecard.Compute(sampleTrades.Select(t => t with { ExitPrice = t.ExitPrice > 100 ? 105 : 98 }).ToList(), gateNow);
    Check(good.ReadyForReal && good.AverageNetFraction >= AgentScorecard.MinimumAverageNet,
        "Bulletin (miroir du réel) : rempli seulement avec un vrai gain moyen après frais du comptant");
    var futuresOnly = AgentScorecard.Compute(shorts, gateNow);
    Check(futuresOnly.Trades == 0 && !futuresOnly.ReadyForReal,
        "Bulletin (miroir du réel) : des ventes à découvert gagnantes ne permettent pas de passer au réel");
    var liquidated = sampleTrades.Append(sampleTrades[0] with { NetProfitLoss = -100, Reason = LeveragedExitReason.Liquidation }).ToList();
    Check(!AgentScorecard.Compute(liquidated.Select(t => t with { ExitPrice = t.ExitPrice > 100 ? 105 : 98 }).ToList(), gateNow).ReadyForReal,
        "Bulletin des agents : une liquidation suffit à refuser le réel");
}

var mirrorTracker = new MirrorProtocolTracker();
for (var day = 0; day < 8; day++)
{
    mirrorTracker.Observe(
        new[] { contradictoryQuote with { TimestampUtc = now.AddDays(day) } },
        now.AddDays(day));
}
var mirrorStatus = mirrorTracker.Status();
Check(
    mirrorStatus.DaysCovered == 7 && mirrorStatus.CoinbaseSamples == 7 &&
    mirrorStatus.RevolutSamples == 7 && mirrorStatus.Contradictions == 7,
    "Protocole miroir conserve sept jours et compte les contradictions");

using (var companionSecurity = new ReadOnlyCompanionServer(
           new string('A', 48),
           () => "{}"))
{
    Check(
        companionSecurity.Address.Contains("#" + new string('A', 48), StringComparison.Ordinal) &&
        !companionSecurity.Address.Contains("?token=", StringComparison.OrdinalIgnoreCase),
        "Jeton Android 192 bits conservé dans le fragment, jamais dans la requête");
}

var learner = new AdaptiveCalibrationEngine(TimeSpan.FromMilliseconds(1));
var learningQuotes = new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
{
    ["TEST-EUR"] = new MarketQuote("TEST-EUR", 99, 100, 99.5, now, "Test")
};
Check(
    learner.Capture(new[] { readyRisingResult }, learningQuotes, now, TimeSpan.FromSeconds(20)) == 1,
    "Apprentissage capture une prévision validée");
var resolvedQuotes = new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
{
    ["TEST-EUR"] = new MarketQuote("TEST-EUR", 102, 103, 102.5, now.AddSeconds(1), "Test")
};
Check(
    learner.Resolve(resolvedQuotes, now.AddSeconds(1), TimeSpan.FromSeconds(20)) == 1 &&
    learner.Status().ResolvedObservations == 1 && learner.Status().Evolution.Count == 1,
    "Apprentissage attend l’échéance puis mesure le résultat réel");
Check(
    learner.Status().EvaluationProgress == 1 && learner.Status().EvaluationTarget == 200,
    "Progression vers la prochaine évaluation IA exposée");
var incompleteLearningPath = Path.Combine(
    Path.GetTempPath(),
    $"goldeneye24-learning-{Guid.NewGuid():N}.json");
try
{
    File.WriteAllText(incompleteLearningPath, "{\"active\":null}");
    Check(
        AdaptiveCalibrationEngine.Load(incompleteLearningPath).Status().PendingObservations == 0,
        "État d’apprentissage incomplet ignoré sans bloquer le démarrage");
}
finally
{
    if (File.Exists(incompleteLearningPath)) File.Delete(incompleteLearningPath);
}
var adaptiveFeatureModel = new CalibrationModel(
    ExpertAgreementWeight: 0.8,
    MomentumAccelerationWeight: 0.5,
    SourceAgreementWeight: 0.8);
Check(
    adaptiveFeatureModel.Predict(0.55, 0.90, 0.01, 0.90) >
    adaptiveFeatureModel.Predict(0.55, 0.40, -0.01, 0.40),
    "Apprentissage évolutif pondère experts, accélération et accord des sources");

Check(
    !risingResult.IsProbabilityCalibrated,
    "Indice directionnel explicitement marqué comme non calibré");

var costPortfolio = new PaperPortfolio(1_000, TradingCosts.ConservativePaper);
Check(
    costPortfolio.Buy("BTC-EUR", 100, 100, now, "Test"),
    "Achat avec coûts réalistes simulés");
Check(
    costPortfolio.SellAll("BTC-EUR", 100, out _, out var flatMarketLoss),
    "Vente avec coûts réalistes simulés");
Check(
    flatMarketLoss < -0.50 && costPortfolio.TotalFees > 0,
    "Aller-retour à prix constant reste déficitaire après frais et slippage");

// --- Frais réduits : ordres limites maker, take profit limite, filtre de gain net ---
{
    var makerSettings = RiskSettings.FeeAware with { CooldownMinutes = 0 };
    var makerPortfolio = new PaperPortfolio(1_000, TradingCosts.CoinbaseMakerPaper);
    var makerEngine = new PaperAutomationEngine(makerPortfolio, makerSettings);
    var makerResult = readyRisingResult with { Product = "MAKER-EUR", EstimatedNetEdgeFraction = 0.01 };
    Check(DecisionPolicy.IsEligible(makerResult), "Frais réduits : candidat de test éligible");
    IReadOnlyDictionary<string, MarketQuote> MakerQuotes(double bid, double ask, double last, DateTimeOffset at) =>
        new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase) { ["MAKER-EUR"] = new("MAKER-EUR", bid, ask, last, at, "Test") };
    var placed = makerEngine.Process(new[] { makerResult }, MakerQuotes(100, 100.1, 100.05, now), now, TimeSpan.FromSeconds(20), true, false);
    var waiting = makerEngine.Process(new[] { makerResult }, MakerQuotes(100.1, 100.2, 100.15, now.AddSeconds(5)), now.AddSeconds(5), TimeSpan.FromSeconds(20), true, false);
    Check(placed.Any(action => action.Action == "ORDRE LIMITE") && makerPortfolio.Positions.Count == 0 &&
          waiting.All(action => action.Action != "ACHAT SIMULÉ") && makerEngine.PendingMakerEntries.Count == 1,
        "Frais réduits : achat par ordre limite au prix acheteur, pas d'achat au marché");
    var makerFill = makerEngine.Process(new[] { makerResult }, MakerQuotes(99.8, 99.95, 99.9, now.AddSeconds(10)), now.AddSeconds(10), TimeSpan.FromSeconds(20), true, false);
    var makerPosition = makerPortfolio.Positions.SingleOrDefault();
    Check(makerFill.Any(action => action.Action == "ACHAT SIMULÉ") && makerPosition is not null &&
          Math.Abs(makerPosition.EntryPrice - 100) < 1e-9 &&
          Math.Abs(makerPortfolio.TotalFees - makerPosition.Quantity * 100 * 0.004) < 1e-9,
        "Frais réduits : ordre limite exécuté au prix limite avec frais maker 0,40 % et sans glissement");
    var target = makerPosition!.TargetPrice;
    makerEngine.Process(new[] { makerResult }, MakerQuotes(target + 0.5, target + 0.6, target + 0.55, now.AddMinutes(5)), now.AddMinutes(5), TimeSpan.FromSeconds(20), false, false);
    var makerTrade = makerPortfolio.Trades.LastOrDefault();
    Check(makerTrade is not null && makerTrade.ExitReason == PaperExitReason.TakeProfit && Math.Abs(makerTrade.ExitPrice - target) < 1e-9 &&
          Math.Abs(makerTrade.ExitFee - makerTrade.Quantity * target * 0.004) < 1e-9,
        "Frais réduits : take profit en ordre limite maker au prix objectif");

    var slowPortfolio = new PaperPortfolio(1_000, TradingCosts.CoinbaseMakerPaper);
    var slowEngine = new PaperAutomationEngine(slowPortfolio, makerSettings);
    var slowResult = makerResult with { Product = "SLOW-EUR" };
    IReadOnlyDictionary<string, MarketQuote> SlowQuotes(DateTimeOffset at) =>
        new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase) { ["SLOW-EUR"] = new("SLOW-EUR", 100, 100.1, 100.05, at, "Test") };
    slowEngine.Process(new[] { slowResult }, SlowQuotes(now), now, TimeSpan.FromSeconds(20), true, false);
    var expired = slowEngine.Process(new[] { slowResult }, SlowQuotes(now.AddSeconds(181)), now.AddSeconds(181), TimeSpan.FromSeconds(20), true, false);
    Check(expired.Any(action => action.Action == "ORDRE LIMITE ANNULÉ") && slowPortfolio.Positions.Count == 0 &&
          slowEngine.PendingMakerEntries.Count == 0 && Math.Abs(slowPortfolio.Cash - 1_000) < 1e-9,
        "Frais réduits : ordre limite non exécuté annulé après 3 min, sans repli au marché");

    var thinPortfolio = new PaperPortfolio(1_000, TradingCosts.CoinbaseMakerPaper);
    var thinEngine = new PaperAutomationEngine(thinPortfolio, makerSettings);
    var thin = thinEngine.Process(new[] { makerResult with { EstimatedNetEdgeFraction = 0.0005 } }, MakerQuotes(100, 100.1, 100.05, now), now, TimeSpan.FromSeconds(20), true, false);
    Check(thin.All(action => action.Action != "ORDRE LIMITE") && thinEngine.PendingMakerEntries.Count == 0 &&
          TradingCosts.CoinbaseMakerPaper.MakerEntryRoundTripRate < TradingCosts.CoinbaseMakerPaper.RoundTripRate &&
          !RiskSettings.FeeAware.ContinuousRotationOnTickDown && RiskSettings.FeeAware.MaximumDailyRotations == 1,
        "Frais réduits : pas d'entrée si le gain attendu ne dépasse pas les frais de 0,10 % ; rotation à chaque baisse coupée");
}
var conservativeRisk = RiskSettings.Conservative;
var riskAmount = RiskManager.ComputeOrderAmount(
    10_000,
    10_000,
    0,
    100,
    97.5,
    conservativeRisk);
CheckClose(
    riskAmount,
    1_500,
    0.01,
    "Dimensionnement plafonné à 15 % malgré le budget de risque");
Check(
    RiskManager.EntryBlockReason(0.11, 0, 10_000, 0, conservativeRisk) is not null,
    "Nouvelles entrées bloquées après drawdown maximal");
Check(
    RiskManager.EntryBlockReason(0, -201, 10_000, 0, conservativeRisk) is not null,
    "Nouvelles entrées bloquées après perte journalière maximale");

var humanLimits = new HumanRiskLimits(250, 100, 1_000, 3, now);
Check(
    humanLimits.MaximumOrderAmount == 250 &&
    humanLimits.MaximumDailyLossAmount == 100 &&
    humanLimits.MaximumTotalExposureAmount == 1_000 &&
    humanLimits.MaximumOpenPositions == 3 &&
    !humanLimits.WithdrawalsAllowed &&
    !humanLimits.LeverageAllowed,
    "Limites humaines immuables, sans retrait ni levier");
CheckThrows<ArgumentOutOfRangeException>(
    () => new HumanRiskLimits(1_500, 100, 1_000, 3, now),
    "Enveloppe humaine invalide refusée");

var monitoredPortfolio = new PaperPortfolio(1_000, TradingCosts.None);
monitoredPortfolio.Buy(
    "WATCH-EUR", 100, 100, now.AddMinutes(-5), "Test", 0.025, 0.05, 0.018);
monitoredPortfolio.UpdatePrice("WATCH-EUR", 99.2, now, "Test", 0.018);
var monitoredAnalysis = readyRisingResult with
{
    Product = "WATCH-EUR",
    LastPrice = 99.2,
    ConsensusUtc = now,
    SourceTier = "A",
    VenueSourceCount = 8
};
var monitorAutomation = new PaperAutomationEngine(monitoredPortfolio, conservativeRisk);
var watchActions = monitorAutomation.Process(
    new[] { monitoredAnalysis },
    new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
    {
        ["WATCH-EUR"] = new MarketQuote("WATCH-EUR", 99.2, 99.3, 99.25, now, "Test")
    },
    now,
    TimeSpan.FromSeconds(20),
    false);
Check(
    watchActions.Any(action => action.Action == "ALERTE IA" && action.NotifyHuman),
    "Baisse au-delà des coûts signalée automatiquement à l'humain");

monitoredPortfolio.UpdatePrice("WATCH-EUR", 98.4, now.AddMinutes(1), "Test", 0.018);
var protectiveActions = monitorAutomation.Process(
    new[] { monitoredAnalysis with { ConsensusUtc = now.AddMinutes(1) } },
    new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
    {
        ["WATCH-EUR"] = new MarketQuote("WATCH-EUR", 98.4, 98.5, 98.45, now.AddMinutes(1), "Test")
    },
    now.AddMinutes(1),
    TimeSpan.FromSeconds(20),
    false);
Check(
    protectiveActions.Any(action => action.Action == "ROTATION EN ATTENTE" && action.CountdownSeconds > 0) &&
    monitoredPortfolio.Positions.Count == 1,
    "Compte à rebours visible avant une rotation autonome");
for (var seconds = 5; seconds <= 16; seconds += seconds == 10 ? 6 : 5)
{
    var observedAt = now.AddMinutes(1).AddSeconds(seconds);
    protectiveActions = monitorAutomation.Process(
        new[] { monitoredAnalysis with { ConsensusUtc = observedAt } },
        new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
        {
            ["WATCH-EUR"] = new MarketQuote("WATCH-EUR", 98.4, 98.5, 98.45, observedAt, "Test")
        },
        observedAt,
        TimeSpan.FromSeconds(20),
        false);
}
Check(
    monitoredPortfolio.Positions.Count == 0 &&
    protectiveActions.Any(action => action.Action == "VENTE SIMULÉE" && action.NotifyHuman),
    "Protection IA vend une position fortement dégradée et prévient l'humain");

var assistedPortfolio = new PaperPortfolio(1_000, TradingCosts.None);
assistedPortfolio.Buy("HUMAN-EUR", 100, 100, now.AddMinutes(-5), "Test", 0.025, 0.05, 0.018);
assistedPortfolio.UpdatePrice("HUMAN-EUR", 98.4, now, "Test", 0.018);
var assistedAutomation = new PaperAutomationEngine(assistedPortfolio, conservativeRisk);
var assistedActions = assistedAutomation.Process(
    new[] { monitoredAnalysis with { Product = "HUMAN-EUR" } },
    new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
    {
        ["HUMAN-EUR"] = new MarketQuote("HUMAN-EUR", 98.4, 98.5, 98.45, now, "Test")
    },
    now,
    TimeSpan.FromSeconds(20),
    false,
    false);
Check(
    assistedPortfolio.Positions.Count == 1 &&
    assistedActions.Any(action => action.Action == "RECOMMANDATION IA" && action.NotifyHuman),
    "Mode IA + humain recommande la vente sans remplacer la décision humaine");

var rotationPortfolio = new PaperPortfolio(1_000, TradingCosts.None);
rotationPortfolio.Buy("OLD-EUR", 100, 100, now.AddMinutes(-5), "Test", 0.025, 0.05, 0.018);
rotationPortfolio.UpdatePrice("OLD-EUR", 98.4, now, "Test", 0.018);
var rotationAutomation = new PaperAutomationEngine(rotationPortfolio, conservativeRisk);
var replacementAnalysis = readyRisingResult with
{
    Product = "NEW-EUR",
    Score = readyRisingResult.Score + 2,
    ProbabilityUp = Math.Max(0.65, readyRisingResult.ProbabilityUp),
    ConsensusUtc = now,
    SourceTier = "A",
    VenueSourceCount = 8
};
var rotationActions = rotationAutomation.Process(
    new[]
    {
        monitoredAnalysis with { Product = "OLD-EUR", ConsensusUtc = now },
        replacementAnalysis
    },
    new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
    {
        ["OLD-EUR"] = new MarketQuote("OLD-EUR", 98.4, 98.5, 98.45, now, "Test"),
        ["NEW-EUR"] = new MarketQuote("NEW-EUR", 100, 100.1, 100.05, now, "Test")
    },
    now,
    TimeSpan.FromSeconds(20),
    true,
    true);
for (var seconds = 5; seconds <= 16; seconds += seconds == 10 ? 6 : 5)
{
    var observedAt = now.AddSeconds(seconds);
    rotationActions = rotationAutomation.Process(
        new[]
        {
            monitoredAnalysis with { Product = "OLD-EUR", ConsensusUtc = observedAt },
            replacementAnalysis with { ConsensusUtc = observedAt }
        },
        new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
        {
            ["OLD-EUR"] = new MarketQuote("OLD-EUR", 98.4, 98.5, 98.45, observedAt, "Test"),
            ["NEW-EUR"] = new MarketQuote("NEW-EUR", 100, 100.1, 100.05, observedAt, "Test")
        },
        observedAt,
        TimeSpan.FromSeconds(20),
        true,
        true);
}
Check(
    rotationPortfolio.Positions.Any(position => position.Product == "NEW-EUR") &&
    rotationActions.Any(action => action.Product == "OLD-EUR" && action.Action == "VENTE SIMULÉE") &&
    rotationActions.Any(action => action.Product == "NEW-EUR" && action.Action == "ACHAT SIMULÉ" && action.Amount <= 20.001),
    "Mode IA autonome remplace une position fortement dégradée par un candidat validé");
Check(
    rotationPortfolio.Positions.Single(position => position.Product == "NEW-EUR").Origin == DecisionOrigin.Ai &&
    rotationAutomation.Governance.Rotations.Count == 1,
    "Rotation autonome attribuée à l’IA et journalisée");
var comparisonAt = now.AddMinutes(2);
rotationAutomation.Governance.Observe(
    new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
    {
        ["OLD-EUR"] = new MarketQuote("OLD-EUR", 101, 101.1, 101.05, comparisonAt, "Test"),
        ["NEW-EUR"] = new MarketQuote("NEW-EUR", 99, 99.1, 99.05, comparisonAt, "Test")
    },
    rotationPortfolio,
    comparisonAt);
Check(
    rotationAutomation.Governance.Rotations[^1].RotationAdvantage < 0,
    "Après rotation, la conservation de l’ancienne position reste comparée au remplacement");
Check(
    !rotationAutomation.Governance.CanRotate(
        comparisonAt,
        0,
        conservativeRisk with { MaximumDailyRotations = 1 },
        out var rotationLimitReason) &&
    rotationLimitReason.Contains("plafond"),
    "Plafond quotidien de rotations appliqué");
Check(
    !rotationAutomation.Governance.CanRotate(
        comparisonAt,
        0.01,
        conservativeRisk with { MaximumDailyRotations = 10, MaximumDailyRotationCost = 0 },
        out var rotationCostReason) &&
    rotationCostReason.Contains("budget"),
    "Budget quotidien de coût des rotations appliqué");

var continuousPortfolio = new PaperPortfolio(1_000, TradingCosts.None);
continuousPortfolio.Buy(
    "CONTINU-OLD-EUR", 100, 100, now.AddMinutes(-2), "Test", 0.015, 0.045, 0.018,
    DecisionOrigin.Ai);
var continuousAt = now.AddMinutes(3);
var continuousSettings = conservativeRisk with
{
    ContinuousRotationOnTickDown = true,
    MaximumDailyRotations = 0,
    MaximumDailyRotationCost = 0
};
var continuousAutomation = new PaperAutomationEngine(
    continuousPortfolio,
    continuousSettings,
    20,
    new RotationGovernance());
var continuousReplacement = replacementAnalysis with
{
    Product = "CONTINU-NEW-EUR",
    ProbabilityUp = Math.Max(0.72, replacementAnalysis.ProbabilityUp),
    Confidence = Math.Max(0.30, replacementAnalysis.Confidence),
    Momentum1 = Math.Max(0.02, replacementAnalysis.Momentum1),
    Momentum3 = Math.Max(0.03, replacementAnalysis.Momentum3),
    MomentumAcceleration = Math.Max(0.01, replacementAnalysis.MomentumAcceleration),
    ExpertAgreement = Math.Max(0.85, replacementAnalysis.ExpertAgreement),
    ExpectedMoveFraction = Math.Max(0.02, replacementAnalysis.ExpectedMoveFraction),
    EstimatedNetEdgeFraction = Math.Max(0.014, replacementAnalysis.EstimatedNetEdgeFraction),
    ConsensusUtc = continuousAt
};
var continuousActions = continuousAutomation.Process(
    new[]
    {
        monitoredAnalysis with { Product = "CONTINU-OLD-EUR", ConsensusUtc = continuousAt },
        continuousReplacement
    },
    new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
    {
        ["CONTINU-OLD-EUR"] = new MarketQuote("CONTINU-OLD-EUR", 99.94, 99.96, 99.95, continuousAt, "Test"),
        ["CONTINU-NEW-EUR"] = new MarketQuote("CONTINU-NEW-EUR", 101, 101.02, 101.01, continuousAt, "Test")
    },
    continuousAt,
    TimeSpan.FromSeconds(20),
    true,
    true);
Check(
    continuousActions.Any(action =>
        action.Product == "CONTINU-OLD-EUR" &&
        action.Action == "VENTE SIMULÉE" &&
        action.Reason.Contains("rotation intelligente")) &&
    continuousActions.Any(action =>
        action.Product == "CONTINU-NEW-EUR" && action.Action == "ACHAT SIMULÉ") &&
    continuousPortfolio.Positions.Any(position => position.Product == "CONTINU-NEW-EUR") &&
    continuousPortfolio.Positions.All(position => position.Product != "CONTINU-OLD-EUR"),
    "Mode réactif remplace au premier recul significatif avec avantage après coûts");
Check(
    continuousAutomation.Governance.Rotations.Count == 1,
    "Mode réactif autorise les rotations justifiées malgré les anciens plafonds");
var restoredGovernance = new RotationGovernance();
Check(
    !restoredGovernance.TryRestore(new RotationGovernanceState(new[]
    {
        new RotationAudit(
            Guid.NewGuid(), continuousAt, "OLD-EUR", "NEW-EUR", 1, 100, 99,
            -1, double.NaN, DecisionOrigin.Ai)
    })),
    "Restauration des rotations rejette les montants non finis");

var noiseEvaluation = SmartRotationPolicy.Evaluate(
    new PaperPosition(
        "NOISE-OLD-EUR", 1, 100, 100, continuousAt.AddMinutes(-2), continuousAt,
        "Test"),
    monitoredAnalysis with { Product = "NOISE-OLD-EUR" },
    continuousReplacement with { Product = "NOISE-NEW-EUR" },
    new MarketQuote("NOISE-OLD-EUR", 99.99, 100.01, 100, continuousAt, "Test"),
    TradingCosts.None);
Check(
    !noiseEvaluation.ShouldRotate && noiseEvaluation.Reason.Contains("bruit"),
    "Bouclier Sentinelle bloque un micro-recul inférieur au bruit");

var hourTracker = new LiveHourTracker();
var trackedNow = new DateTimeOffset(2026, 8, 17, 12, 40, 0, TimeSpan.Zero);
hourTracker.Observe(new[]
{
    new MarketQuote("HOUR-EUR", 99.9, 100.1, 100, trackedNow.AddMinutes(-35), "Test"),
    new MarketQuote("HOUR-EUR", 102.9, 103.1, 103, trackedNow.AddMinutes(-15), "Test"),
    new MarketQuote("HOUR-EUR", 101.9, 102.1, 102, trackedNow, "Test")
});
var hourSnapshot = hourTracker.Snapshot("HOUR-EUR", trackedNow);
Check(
    hourSnapshot.Samples == 3 &&
    Math.Abs(hourSnapshot.Open - 100) < 0.0001 &&
    Math.Abs(hourSnapshot.High - 103) < 0.0001 &&
    Math.Abs(hourSnapshot.Low - 100) < 0.0001 &&
    Math.Abs(hourSnapshot.CurrentHourChange - 0.02) < 0.0001 &&
    Math.Abs(hourSnapshot.RollingHourChange - 0.02) < 0.0001,
    "Suivi temps réel calcule l’heure en cours et les 60 minutes glissantes");

var assistedTickPortfolio = new PaperPortfolio(1_000, TradingCosts.None);
assistedTickPortfolio.Buy("ASSIST-TICK-EUR", 100, 100, now, "Test", 0.015, 0.045, 0.018);
var assistedTickAutomation = new PaperAutomationEngine(assistedTickPortfolio, continuousSettings);
var assistedTickActions = assistedTickAutomation.Process(
    new[]
    {
        monitoredAnalysis with { Product = "ASSIST-TICK-EUR", ConsensusUtc = continuousAt },
        continuousReplacement
    },
    new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
    {
        ["ASSIST-TICK-EUR"] = new MarketQuote("ASSIST-TICK-EUR", 99.99, 100.01, 100, continuousAt, "Test"),
        ["CONTINU-NEW-EUR"] = new MarketQuote("CONTINU-NEW-EUR", 101, 101.02, 101.01, continuousAt, "Test")
    },
    continuousAt,
    TimeSpan.FromSeconds(20),
    false,
    false);
Check(
    assistedTickPortfolio.Positions.Any(position => position.Product == "ASSIST-TICK-EUR") &&
    assistedTickActions.Any(action => action.Action == "ALERTE IA" && action.NotifyHuman),
    "Mode assisté avertit au premier recul sans remplacer la position humaine");

var commonReturns = Enumerable.Range(0, 40).Select(index => Math.Sin(index / 3d) / 100d).ToArray();
var correlationSeries = new Dictionary<string, IReadOnlyList<double>>(StringComparer.OrdinalIgnoreCase)
{
    ["A-EUR"] = commonReturns,
    ["B-EUR"] = commonReturns.Select(value => value * 1.02).ToArray(),
    ["C-EUR"] = commonReturns.Select((value, index) => index % 2 == 0 ? value : -value).ToArray()
};
Check(
    PositionCorrelation.FindStrongest(
        "B-EUR", new[] { "A-EUR" }, correlationSeries, 0.85) is { Correlation: > 0.99 },
    "Position fortement corrélée détectée et bloquable");
Check(
    PositionCorrelation.FindStrongest(
        "C-EUR", new[] { "A-EUR" }, correlationSeries, 0.85) is null,
    "Position non corrélée conserve sa capacité de diversification");

var originPortfolio = new PaperPortfolio(1_000, TradingCosts.None);
originPortfolio.Buy("AI-EUR", 50, 10, now, "Test", origin: DecisionOrigin.Ai);
originPortfolio.SellAll("AI-EUR", 11, out _, out _, quoteAt: now.AddMinutes(1));
originPortfolio.Buy("HUMAN2-EUR", 50, 10, now, "Test", origin: DecisionOrigin.Human);
var originPerformance = DecisionPerformanceCalculator.Calculate(originPortfolio);
Check(
    originPerformance.Single(item => item.Origin == DecisionOrigin.Ai).ClosedTrades == 1 &&
    originPerformance.Single(item => item.Origin == DecisionOrigin.Human).OpenProfitLoss == 0,
    "Performances IA, humaines et hybrides calculées séparément");
var restoredOriginPortfolio = new PaperPortfolio(1_000, TradingCosts.None);
Check(
    restoredOriginPortfolio.TryRestore(originPortfolio.ExportState()) &&
    restoredOriginPortfolio.Trades[0].Origin == DecisionOrigin.Ai &&
    restoredOriginPortfolio.Positions[0].Origin == DecisionOrigin.Human,
    "Origine des décisions conservée dans la sauvegarde locale");

var automaticPortfolio = new PaperPortfolio(1_000, TradingCosts.None);
automaticPortfolio.Buy(
    "TEST-EUR", 100, 100, now, "Test", 0.025, 0.05, 0.018);
var automation = new PaperAutomationEngine(automaticPortfolio, conservativeRisk);
var stopQuote = new MarketQuote(
    "TEST-EUR", 96, 96.1, 96.05, now, "Test");
var stopActions = automation.Process(
    Array.Empty<AnalysisResult>(),
    new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
    {
        ["TEST-EUR"] = stopQuote
    },
    now,
    TimeSpan.FromSeconds(20),
    false);
Check(
    automaticPortfolio.Positions.Count == 0 &&
    stopActions.Any(action => action.Reason.Contains("stop de protection")),
    "Sortie automatique déclenchée par le stop de protection");
var eligibleAfterStop = new AnalysisResult(
    "TEST-EUR", true, 100, 0.62, 0.25, "HAUSSE", "Haussier", "Modéré",
    1.2, now, null, 58, 0.04, 50_000_000, 1, "Candidat simulation");
var quoteAfterStop = new MarketQuote(
    "TEST-EUR", 99.9, 100, 99.95, now.AddMinutes(1), "Test");
automation.Process(
    new[] { eligibleAfterStop },
    new Dictionary<string, MarketQuote>(StringComparer.OrdinalIgnoreCase)
    {
        ["TEST-EUR"] = quoteAfterStop
    },
    now.AddMinutes(1),
    TimeSpan.FromSeconds(20),
    true);
Check(
    automaticPortfolio.Positions.Count == 0,
    "Délai de refroidissement empêche une réentrée immédiate après stop");

List<Candle> SyntheticCandles(int count, bool collision = false)
{
    var first = now.AddHours(-(count - 1));
    var values = new List<Candle>(count);
    for (var index = 0; index < count; index++)
    {
        var close = 100 + index * 0.025 + Math.Sin(index / 9d) * 0.8;
        var open = index == 0 ? close : values[^1].Close;
        var low = Math.Min(open, close) - 0.4;
        var high = Math.Max(open, close) + 0.4;
        if (collision && index == 101)
        {
            open = 100;
            close = 100;
            low = 94;
            high = 107;
        }
        values.Add(new Candle(
            first.AddHours(index).ToUnixTimeSeconds(),
            low,
            high,
            open,
            close,
            2_000_000));
    }
    return values;
}

var backtestRisk = conservativeRisk with
{
    StopLossFraction = 0.10,
    TakeProfitFraction = 0.20,
    TrailingStopFraction = 0,
    MaximumHoldingHours = 20
};
var backtestCandles = SyntheticCandles(650);
var backtester = new BacktestEngine();
var noCostBacktest = backtester.Run(
    "TEST-EUR",
    backtestCandles,
    new BacktestSettings { Costs = TradingCosts.None, Risk = backtestRisk },
    _ => true);
var costBacktest = backtester.Run(
    "TEST-EUR",
    backtestCandles,
    new BacktestSettings { Costs = TradingCosts.ConservativePaper, Risk = backtestRisk },
    _ => true);
Check(
    costBacktest.Metrics.TradeCount > 5,
    "Backtest génère plusieurs transactions vérifiables");
Check(
    costBacktest.Metrics.TotalReturn < noCostBacktest.Metrics.TotalReturn,
    "Frais et slippage dégradent bien le résultat du backtest");
Check(
    costBacktest.ExecutionConvention.Contains("ouverture suivante"),
    "Convention sans anticipation documentée dans le résultat");
var learnedSeen = false;
var backtestNoModel = backtester.Run(
    "TEST-EUR",
    backtestCandles,
    new BacktestSettings { Costs = TradingCosts.None, Risk = backtestRisk },
    analysis => LearnedScorePolicy.Passes(analysis, LearnedScorePolicy.PrudentLift));
var backtestBlockingModel = backtester.Run(
    "TEST-EUR",
    backtestCandles,
    new BacktestSettings
    {
        Costs = TradingCosts.None,
        Risk = backtestRisk,
        Calibration = new CalibrationModel(Bias: -1, Version: 2, BaseRate: 0.95)
    },
    analysis =>
    {
        learnedSeen |= analysis.HasLearnedScore;
        return LearnedScorePolicy.Passes(analysis, LearnedScorePolicy.PrudentLift);
    });
Check(
    backtestNoModel.Metrics.TradeCount > 5 && learnedSeen && backtestBlockingModel.Metrics.TradeCount == 0,
    "Correctif IA : le backtest applique le même score appris que le direct");

var collisionRisk = conservativeRisk with
{
    StopLossFraction = 0.025,
    TakeProfitFraction = 0.05,
    TrailingStopFraction = 0,
    MaximumHoldingHours = 20
};
var collisionBacktest = backtester.Run(
    "COLLISION-EUR",
    SyntheticCandles(140, true),
    new BacktestSettings { Costs = TradingCosts.None, Risk = collisionRisk },
    _ => true);
Check(
    collisionBacktest.Trades.Count > 0 &&
    collisionBacktest.Trades[0].ExitReason == PaperExitReason.StopLoss,
    "Collision intrabougie résolue pessimiste : stop avant objectif");

var walkForward = backtester.RunWalkForward(
    "TEST-EUR",
    backtestCandles,
    3,
    300,
    new BacktestSettings { Costs = TradingCosts.ConservativePaper, Risk = backtestRisk },
    _ => true);
Check(
    walkForward.Folds.Count == 3 &&
    walkForward.Folds.All(fold => fold.ValidationStartUtc > fold.TrainingEndUtc),
    "Validation walk-forward utilise trois fenêtres chronologiques séparées");

try
{
    var detailsPosition = new PaperPosition(
        "TEST-EUR", 1, 100, 99, now.AddHours(-2), now, "Test",
        StopPrice: 97.5, TargetPrice: 105, TrailingStopPrice: 98, HighestPrice: 101);
    using (var detailsForm = new PositionDetailsForm(
               "TEST-EUR",
               () => detailsPosition,
               () => readyRisingResult with { Product = "TEST-EUR" },
               false))
    {
        var periodSelector = AllControls(detailsForm).OfType<ComboBox>().FirstOrDefault();
        Check(
            periodSelector is not null && periodSelector.Items.Count == 5,
            "Fiche position propose heure, jour, semaine, mois et année");
        Check(
            AllControls(detailsForm).OfType<Button>().Any(button => button.Text == "Recharger"),
            "Fiche position permet de relancer explicitement le graphique");
        var chartField = typeof(PositionDetailsForm).GetField(
            "_chart",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var chart = chartField?.GetValue(detailsForm);
        var setData = chart?.GetType().GetMethod("SetData", BindingFlags.Instance | BindingFlags.Public);
        setData?.Invoke(chart, new object[] { SyntheticCandles(120), detailsPosition, "1 jour", "Bitvavo OHLCV" });
        var refreshDetails = typeof(PositionDetailsForm).GetMethod(
            "RefreshDetails",
            BindingFlags.Instance | BindingFlags.NonPublic);
        refreshDetails?.Invoke(detailsForm, null);
        Check(setData is not null && refreshDetails is not null, "Graphique position alimenté par un historique OHLCV");

        var positionCapturePath = Environment.GetEnvironmentVariable("S24_POSITION_CAPTURE_PATH");
        if (!string.IsNullOrWhiteSpace(positionCapturePath))
        {
            detailsForm.ClientSize = new System.Drawing.Size(1180, 740);
            detailsForm.Show();
            Application.DoEvents();
            detailsForm.PerformLayout();
            foreach (var control in AllControls(detailsForm)) control.PerformLayout();
            using var bitmap = new System.Drawing.Bitmap(detailsForm.ClientSize.Width, detailsForm.ClientSize.Height);
            detailsForm.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, detailsForm.ClientSize));
            var captureDirectory = Path.GetDirectoryName(positionCapturePath);
            if (!string.IsNullOrWhiteSpace(captureDirectory)) Directory.CreateDirectory(captureDirectory);
            bitmap.Save(positionCapturePath, System.Drawing.Imaging.ImageFormat.Png);
            Check(File.Exists(positionCapturePath), "Capture visuelle de la fiche position générée");
            detailsForm.Hide();
        }
    }

    var marketQuote = new MarketQuote("TEST-EUR", 98.9, 99.1, 99, now, "Bitvavo", 99.02, "Revolut X");
    using (var marketForm = new PositionDetailsForm(
               "TEST-EUR",
               () => null,
               () => readyRisingResult with { Product = "TEST-EUR" },
               false,
               () => marketQuote))
    {
        var refreshMarket = typeof(PositionDetailsForm).GetMethod(
            "RefreshDetails",
            BindingFlags.Instance | BindingFlags.NonPublic);
        refreshMarket?.Invoke(marketForm, null);
        var headline = typeof(PositionDetailsForm).GetField(
            "_headline",
            BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(marketForm) as Label;
        var marketDetails = typeof(PositionDetailsForm).GetField(
            "_positionDetails",
            BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(marketForm) as Label;
        Check(
            headline?.Text.Contains("FICHE MARCHÉ", StringComparison.Ordinal) == true &&
            marketDetails?.Text.Contains("Cours direct", StringComparison.Ordinal) == true,
            "Double-clic crypto ouvre une fiche marché même sans position");
        var marketCapturePath = Environment.GetEnvironmentVariable("S24_MARKET_CAPTURE_PATH");
        if (!string.IsNullOrWhiteSpace(marketCapturePath))
        {
            var marketChart = typeof(PositionDetailsForm).GetField(
                "_chart",
                BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(marketForm);
            marketChart?.GetType().GetMethod("SetData", BindingFlags.Instance | BindingFlags.Public)
                ?.Invoke(marketChart, new object[] { SyntheticCandles(120), null!, "1 jour", "Bitvavo OHLCV" });
            marketForm.ClientSize = new System.Drawing.Size(1180, 740);
            marketForm.Show();
            Application.DoEvents();
            marketForm.PerformLayout();
            foreach (var control in AllControls(marketForm)) control.PerformLayout();
            using var bitmap = new System.Drawing.Bitmap(marketForm.ClientSize.Width, marketForm.ClientSize.Height);
            marketForm.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, marketForm.ClientSize));
            var captureDirectory = Path.GetDirectoryName(marketCapturePath);
            if (!string.IsNullOrWhiteSpace(captureDirectory)) Directory.CreateDirectory(captureDirectory);
            bitmap.Save(marketCapturePath, System.Drawing.Imaging.ImageFormat.Png);
            Check(File.Exists(marketCapturePath), "Capture visuelle de la fiche marché sans position générée");
            marketForm.Hide();
        }
    }

    using var form = new MainForm();
    form.ClientSize = new System.Drawing.Size(1920, 1020);
    form.CreateControl();
    var showPage = typeof(MainForm).GetMethod(
        "ShowPage",
        BindingFlags.Instance | BindingFlags.NonPublic);
    var statusField = typeof(MainForm).GetField(
        "_status",
        BindingFlags.Instance | BindingFlags.NonPublic);
    var homeCandidatesField = typeof(MainForm).GetField(
        "_homeCandidateCards",
        BindingFlags.Instance | BindingFlags.NonPublic);
    var pageHostField = typeof(MainForm).GetField(
        "_pageHost",
        BindingFlags.Instance | BindingFlags.NonPublic);
    Check(showPage is not null, "Navigation interne disponible");
    Check(
        typeof(MainForm).GetMethod("OpenAnalysisDetailsFromGrid", BindingFlags.Instance | BindingFlags.NonPublic) is not null &&
        typeof(MainForm).GetMethod("OpenCryptoDetails", BindingFlags.Instance | BindingFlags.NonPublic) is not null,
        "Top 15, candidats et cryptos analysées partagent la fiche au double-clic");
    var showNotification = typeof(MainForm).GetMethod(
        "ShowImmediateNotification",
        BindingFlags.Instance | BindingFlags.NonPublic);
    showNotification?.Invoke(form, new object[] { "ALERTE IA TEST-EUR : baisse détectée", AutomationSeverity.Warning });
    var notificationText = typeof(MainForm).GetField(
        "_liveNotificationText",
        BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(form) as Label;
    var rootLayout = typeof(MainForm).GetField(
        "_rootLayout",
        BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(form) as TableLayoutPanel;
    Check(
        notificationText?.Text.Contains("baisse détectée", StringComparison.OrdinalIgnoreCase) == true &&
        rootLayout?.RowStyles[1].Height >= 50,
        "Notification sonore doublée d’une bannière visible immédiatement");
    Check(statusField is not null, "État de l’interface disponible");
    if (showPage is not null && statusField?.GetValue(form) is Label status)
    {
        Check(
            typeof(MainForm).GetField("_currentPageIndex", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is int startPage && startPage == 13,
            "L’application s’ouvre sur l’accueil simple");
        for (var pageIndex = 0; pageIndex < 22; pageIndex++)
        {
            showPage.Invoke(form, new object[] { pageIndex });
            Check(
                !status.Text.Contains("n’a pas pu être ouverte", StringComparison.OrdinalIgnoreCase),
                $"Page {pageIndex + 1}/22 construite sans erreur");
        }
        var assetFilterField = typeof(MainForm).GetField("_assetClassFilter", BindingFlags.Instance | BindingFlags.NonPublic);
        var assetPagesOk = assetFilterField is not null;
        foreach (var assetClass in new[] { AssetClass.Action, AssetClass.Etf, AssetClass.MatierePremiere, AssetClass.Crypto })
        {
            assetFilterField?.SetValue(form, assetClass);
            showPage.Invoke(form, new object[] { 14 });
            assetPagesOk &= !status.Text.Contains("n’a pas pu être ouverte", StringComparison.OrdinalIgnoreCase);
        }
        Check(assetPagesOk, "Marchés : onglets Crypto, Actions, ETF et Matières premières s'ouvrent sans erreur");
        var accountTabField = typeof(MainForm).GetField("_accountTab", BindingFlags.Instance | BindingFlags.NonPublic);
        var liveGateField = typeof(MainForm).GetField("_liveGate", BindingFlags.Instance | BindingFlags.NonPublic);
        var accountTabsOk = accountTabField is not null;
        foreach (var accountTab in new[] { "Agents IA", "Réel", "Démo" })
        {
            accountTabField?.SetValue(form, accountTab);
            showPage.Invoke(form, new object[] { 17 });
            accountTabsOk &= !status.Text.Contains("n’a pas pu être ouverte", StringComparison.OrdinalIgnoreCase);
        }
        Check(accountTabsOk && liveGateField?.GetValue(form) is LiveExecutionGate liveGate &&
              !liveGate.RealTradingUnlocked && liveGate.EffectiveMode == LiveTradingMode.Paper,
            "Comptes : bulletin des agents et compte réel verrouillé affichés, barrière en argent fictif");
        // Conseil IA : avis du conseil sur chaque marché, achats d'abord triés par force.
        var tickersField = typeof(MainForm).GetField("_tickers", BindingFlags.Instance | BindingFlags.NonPublic);
        var previousTickers = tickersField?.GetValue(form);
        tickersField?.SetValue(form, (IReadOnlyList<MarketTicker>)new[]
        {
            new MarketTicker("BTC-EUR", "BTC", 50_000, 0.02, 9_000_000),
            new MarketTicker("ETH-EUR", "ETH", 3_000, -0.03, 5_000_000),
            new MarketTicker("SOL-EUR", "SOL", 150, 0.01, 1_000_000)
        });
        typeof(MainForm).GetField("_adviceClass", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(form, (AssetClass?)AssetClass.Crypto);
        showPage.Invoke(form, new object[] { 18 });
        var adviceList = typeof(MainForm).GetField("_adviceList", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(form) as AdviceListControl;
        Check(!status.Text.Contains("n’a pas pu être ouverte", StringComparison.OrdinalIgnoreCase) &&
              adviceList is not null && adviceList.Rows.Count == 3 &&
              adviceList.Rows.All(row => !string.IsNullOrWhiteSpace(row.Reasons) && row.Plan.StartsWith("Plan proposé", StringComparison.Ordinal) &&
                                         row.Buyers + row.Sellers + row.Waiting >= 6 && row.Tradable),
            "Conseil IA : un avis par marché avec raisons, vote des agents et plan (stop loss / take profit)");
        typeof(MainForm).GetField("_adviceClass", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(form, null);
        // Moniteur IA : fil en direct des agents (pourquoi ils n'entrent pas, prochain déclencheur).
        var statuses = typeof(MainForm).GetField("_agentStatuses", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(form) as Dictionary<string, AgentWatchStatus>;
        statuses?.Clear();
        statuses?.Add("BTC-EUR", AgentTrader.Explain(new AgentVerdict(new[] { new AgentOpinion(AgentCouncil.DeepTrendAgent, AgentStance.Neutral, 0, "fond") },
            AgentStance.Sell, -0.31, "baisse"),
            "BTC-EUR", new LeveragedPaperBook("Agents IA", 1_000), AgentTraderSettings.Prudent, DateTimeOffset.UtcNow, null, false));
        showPage.Invoke(form, new object[] { 16 });
        var feedCards = typeof(MainForm).GetField("_agentFeedCards", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(form) as CardListControl;
        var feedSummary = typeof(MainForm).GetField("_agentFeedSummary", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(form) as Label;
        Check(!status.Text.Contains("n’a pas pu être ouverte", StringComparison.OrdinalIgnoreCase) &&
              feedCards is not null && feedCards.Cards.Count == 1 && feedCards.Cards[0].Subtitle.Contains("Tendance de fond indécise") &&
              feedSummary?.Text.Contains("Mode PRUDENT", StringComparison.Ordinal) == true,
            "Moniteur IA : fil en direct des agents avec l'écart au seuil et le mode choisi");
        statuses?.Clear();
        tickersField?.SetValue(form, previousTickers);
        // Captures hors écran (aucune fenêtre affichée, aucun vol du clavier) : GE24_CAPTURE_DIR=dossier
        var captureDir = Environment.GetEnvironmentVariable("GE24_CAPTURE_DIR");
        if (!string.IsNullOrWhiteSpace(captureDir))
        {
            Directory.CreateDirectory(captureDir);
            // Fenêtre affichée hors de l'écran SANS activation (SW_SHOWNOACTIVATE) : le clavier de l'utilisateur
            // reste dans son application, rien n'apparaît devant lui.
            form.StartPosition = FormStartPosition.Manual;
            form.ShowInTaskbar = false;
            form.Location = new System.Drawing.Point(-6000, -6000);
            NativeCapture.ShowWindow(form.Handle, 4);
            form.Location = new System.Drawing.Point(-6000, -6000);
            Application.DoEvents();
            void Capture(string name, int page, Action? prepare = null)
            {
                prepare?.Invoke();
                showPage.Invoke(form, new object[] { page });
                for (var pump = 0; pump < 5; pump++) { Application.DoEvents(); Thread.Sleep(40); }
                using var shot = new System.Drawing.Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                form.DrawToBitmap(shot, new System.Drawing.Rectangle(System.Drawing.Point.Empty, form.ClientSize));
                shot.Save(Path.Combine(captureDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            Capture("1_accueil", 13);
            Capture("2_marches_crypto", 14, () => assetFilterField?.SetValue(form, AssetClass.Crypto));
            Capture("3_marches_actions", 14, () => assetFilterField?.SetValue(form, AssetClass.Action));
            Capture("4_marches_matieres", 14, () => assetFilterField?.SetValue(form, AssetClass.MatierePremiere));
            Capture("5_mode_rapide", 15);
            Capture("6_moniteur_ia", 16);
            Capture("7_comptes_agents", 17, () => accountTabField?.SetValue(form, "Agents IA"));
            Capture("8_comptes_reel", 17, () => accountTabField?.SetValue(form, "Réel"));
            assetFilterField?.SetValue(form, AssetClass.Crypto);
            accountTabField?.SetValue(form, "Démo");
            NativeCapture.ShowWindow(form.Handle, 0);
            Check(Directory.GetFiles(captureDir, "*.png").Length >= 8, "Captures d'écran hors écran générées");
        }
        Check(
            typeof(MainForm).GetField("_simpleHomeStatus", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is Label simpleStatus &&
            simpleStatus.Text.Contains("argent fictif", StringComparison.OrdinalIgnoreCase) &&
            simpleStatus.Text.Contains("Coinbase", StringComparison.OrdinalIgnoreCase),
            "Accueil simple : pilote, cours Coinbase et frais expliqués en clair");
        Check(
            typeof(MainForm).GetField("_simpleNavButtons", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is List<Button> simpleButtons && simpleButtons.Count == 12 && simpleButtons.Any(button => button.Text.Contains("TOP 15")) && simpleButtons.Any(button => button.Text.Contains("ACTUALITÉ")) && simpleButtons.Any(button => button.Text.Contains("ÉQUIPE IA")) && simpleButtons.Any(button => button.Text.Contains("COMPTES")) &&
            simpleButtons.Any(button => button.Text.Contains("CONSEIL IA")) &&
            simpleButtons.Any(button => button.Text.Contains("MARCHÉS")) &&
            simpleButtons.Any(button => button.Text.Contains("MODE RAPIDE")) &&
            simpleButtons.Any(button => button.Text.Contains("MONITEUR IA")),
            "Menu simple : accueil, marchés, mode rapide, conseil IA, moniteur IA, comptes, positions, paramètres, aide");
        var ticketQuote = new MarketQuote("BTC-EUR", 49_990, 50_010, 50_000, DateTimeOffset.UtcNow, "Coinbase");
        using (var ticketForm = new TradeTicketForm(
                   "BTC-EUR", ticketQuote, null, TradingCosts.ConservativePaper, 1_000, 5, 100,
                   0.015, 0.045, 0.018,
                   _ => Task.FromResult<MarketQuote?>(ticketQuote),
                   _ => Task.FromResult<OrderBookDepth?>(null)))
        {
            var ticketSummary = typeof(TradeTicketForm).GetField("_summary", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(ticketForm) as Label;
            var ticketConfirm = typeof(TradeTicketForm).GetField("_confirm", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(ticketForm) as Button;
            Check(
                ticketSummary?.Text.Contains("Stop loss à", StringComparison.Ordinal) == true &&
                ticketSummary.Text.Contains("Take profit à", StringComparison.Ordinal) &&
                ticketSummary.Text.Contains("aucun ordre n'est envoyé", StringComparison.OrdinalIgnoreCase) &&
                ticketConfirm?.Enabled == true && ticketConfirm.Text.StartsWith("ACHETER", StringComparison.Ordinal),
                "Ticket d'ordre : stop loss, take profit et rappel argent fictif affichés, bouton Acheter actif");
        }
        using (var marketList = new MarketListControl())
        {
            marketList.SetRows(new[]
            {
                new MarketListControl.Row("BTC-EUR", 50_000, 0.02, 1_000_000, 49_990, 50_010, false, true),
                new MarketListControl.Row("ETH-EUR", 2_000, -0.01, 500_000, 0, 0, true, false)
            });
            Check(marketList.Rows.Count == 2 && marketList.Height >= 128,
                "Liste des marchés : une ligne Vendre / Acheter par marché");
        }
        showPage.Invoke(form, new object[] { 0 });
        form.PerformLayout();
        Check(
            homeCandidatesField?.GetValue(form) is List<Label> homeCards && homeCards.Count == 5,
            "Les cinq emplacements candidats restent visibles dans le Command Center");
        var navigationButtonsField = typeof(MainForm).GetField(
            "_navButtons",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Check(
            navigationButtonsField?.GetValue(form) is List<Button> navigationButtons &&
            navigationButtons.Count == 15 &&
            navigationButtons.All(button =>
                !button.Text.Contains("ANALYSE MANUELLE", StringComparison.OrdinalIgnoreCase) &&
                !button.Text.Contains("ÉVALUATION SOURCES", StringComparison.OrdinalIgnoreCase) &&
                !button.Text.Equals("ÉVALUATION IA", StringComparison.OrdinalIgnoreCase)),
            "Menu avancé : dix onglets historiques + marchés, mode rapide, conseil IA, moniteur IA et comptes");
        Check(
            pageHostField?.GetValue(form) is Panel pageHost && !pageHost.AutoScroll,
            "Aucune barre de défilement : chaque page tient dans la fenêtre (listes en pages)");
        var universeField = typeof(MainForm).GetField(
            "_universeGrid",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var latestForUniverseField = typeof(MainForm).GetField(
            "_latest",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var displayResults = typeof(MainForm).GetMethod(
            "DisplayResults",
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (universeField?.GetValue(form) is DataGridView universeGrid &&
            latestForUniverseField?.GetValue(form) is List<AnalysisResult> universeResults &&
            displayResults is not null)
        {
            universeResults.Clear();
            universeResults.AddRange(Enumerable.Range(1, 130).Select(index =>
                readyRisingResult with { Product = $"TEST{index:D3}-EUR" }));
            displayResults.Invoke(form, null);
            Check(
                universeGrid.Rows.Count == 130 && universeGrid.Columns.Contains("reason"),
                "Toutes les cryptos analysées et leur motif sont affichés sans limite à 100");
        }
        var trainingChartField = typeof(MainForm).GetField(
            "_trainingChart",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Check(
            trainingChartField?.GetValue(form) is Control,
            "Onglet Entraînement IA équipé d’un graphique d’évolution");
        Check(
            typeof(MainForm).GetMethod("SaveAppState", BindingFlags.Instance | BindingFlags.NonPublic) is not null &&
            typeof(MainForm).GetMethod("RunDailyRadarIfDueAsync", BindingFlags.Instance | BindingFlags.NonPublic) is not null,
            "Sauvegarde locale et radar quotidien de 06:45 intégrés");
        var companionField = typeof(MainForm).GetField(
            "_androidCompanionEnabled",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Check(
            companionField?.GetValue(form) is CheckBox,
            "Compagnon Android local disponible en lecture seule et désactivable");
        Check(
            typeof(MainForm).GetField("_mirrorComparisonChart", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is Control &&
            typeof(MainForm).GetField("_decisionPerformanceSummary", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is Label &&
            typeof(MainForm).GetField("_rotationGovernanceSummary", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is Label,
            "Command Center affiche comparatif des plateformes et attribution des performances");
        Check(
            typeof(MainForm).GetField("_maximumDailyRotations", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is NumericUpDown &&
            typeof(MainForm).GetField("_maximumDailyRotationCost", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is NumericUpDown &&
            typeof(MainForm).GetField("_maximumCorrelationPercent", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is NumericUpDown &&
            typeof(MainForm).GetField("_rotationConfirmationSeconds", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is NumericUpDown,
            "Limites de rotation, coût, corrélation et délai réglables par l’humain");
        Check(
            typeof(MainForm).GetField("_continuousRotationEnabled", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(form) is CheckBox &&
            RiskSettings.Conservative.ContinuousRotationOnTickDown,
            "Rotation continue visible, réglable, sauvegardable et activée par défaut");
        Check(
            PositionMonitoringPolicy.WarningLossFraction == -0.0035 &&
            PositionMonitoringPolicy.RotationLossFraction == -0.0060 &&
            PositionMonitoringPolicy.RequiredConsecutiveConfirmations == 3,
            "Mode réactif : alerte à -0,35 %, rotation à -0,60 % après trois confirmations");
        var trainingCapturePath = Environment.GetEnvironmentVariable("S24_TRAINING_CAPTURE_PATH");
        if (!string.IsNullOrWhiteSpace(trainingCapturePath) &&
            trainingChartField?.GetValue(form) is Control trainingChart)
        {
            var setData = trainingChart.GetType().GetMethod("SetData", BindingFlags.Instance | BindingFlags.Public);
            var evolution = Enumerable.Range(0, 12).Select(index =>
                new LearningEvolutionPoint(
                    now.AddMinutes(index * 15),
                    (index + 1) * 18,
                    (index + 1) * 14,
                    (index + 1) * 4,
                    index < 10 ? 1 : 2,
                    0.245 - index * 0.004,
                    0.248 - index * 0.006,
                    index < 10 ? "Apprentissage en cours" : "Version 2 adoptée"))
                .ToList();
            showPage.Invoke(form, new object[] { 10 });
            var trainingSubtitle = AllControls(form)
                .OfType<Label>()
                .FirstOrDefault(label => label.Text.Contains("aucune progression simulée", StringComparison.OrdinalIgnoreCase));
            if (trainingSubtitle is not null)
                trainingSubtitle.Text = "Données de démonstration pour contrôler la lisibilité du graphique";
            var trainingMetricValues = new Dictionary<string, string>
            {
                ["_trainingVersionValue"] = "v2",
                ["_trainingPendingValue"] = "6",
                ["_trainingResolvedValue"] = "216",
                ["_trainingProgressValue"] = "16 / 200",
                ["_trainingBrierValue"] = "0,2010"
            };
            foreach (var (fieldName, value) in trainingMetricValues)
            {
                if (typeof(MainForm).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(form) is Label metric)
                    metric.Text = value;
            }
            if (typeof(MainForm).GetField("_trainingLog", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(form) is RichTextBox trainingLog)
                trainingLog.Text =
                    "MODE ACTUEL\nMODE : IA + HUMAIN — FICTIF\n\n" +
                    "APPRENTISSAGE RÉEL ET MESURÉ\n" +
                    "Version active : 2 • prévisions résolues : 216 • en attente (horizon 15 min) : 6\n" +
                    "Observations d’entraînement : 168 • validation réservée : 48 • erreur Brier active : 0,2010\n" +
                    "Progression de l’évaluation : 16/200\n" +
                    "Dernière décision : version 2 adoptée après amélioration hors entraînement.";
            setData?.Invoke(trainingChart, new object[] { evolution });
            SaveControlCapture(form, trainingCapturePath);
            Check(File.Exists(trainingCapturePath), "Capture visuelle de l’entraînement IA générée");
        }
        var candidatesCapturePath = Environment.GetEnvironmentVariable("S24_CANDIDATES_CAPTURE_PATH");
        if (!string.IsNullOrWhiteSpace(candidatesCapturePath))
        {
            showPage.Invoke(form, new object[] { 2 });
            SaveControlCapture(form, candidatesCapturePath);
            Check(File.Exists(candidatesCapturePath), "Capture visuelle de toutes les cryptos analysées générée");
        }
        showPage.Invoke(form, new object[] { 0 });
        var settingsButton = AllControls(form)
            .OfType<Button>()
            .FirstOrDefault(button => button.Text == "⛶  Plein écran");
        Check(
            settingsButton is not null &&
            settingsButton.ClientSize.Width >=
            TextRenderer.MeasureText(settingsButton.Text, settingsButton.Font).Width +
            settingsButton.Padding.Horizontal,
            "Barre du haut : le bouton Plein écran n’est pas tronqué");
        var simulationCapturePath = Environment.GetEnvironmentVariable("S24_SIMULATION_CAPTURE_PATH");
        if (!string.IsNullOrWhiteSpace(simulationCapturePath))
        {
            var portfolioField = typeof(MainForm).GetField(
                "_portfolio",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var latestField = typeof(MainForm).GetField(
                "_latest",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var refreshPortfolio = typeof(MainForm).GetMethod(
                "RefreshPortfolio",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (portfolioField?.GetValue(form) is PaperPortfolio uiPortfolio &&
                latestField?.GetValue(form) is List<AnalysisResult> uiLatest &&
                refreshPortfolio is not null)
            {
                var samples = new[]
                {
                    ("LINK-EUR", 99.2),
                    ("CSPR-EUR", 98.8),
                    ("ACU-EUR", 100.5),
                    ("ONG-EUR", 98.4)
                };
                foreach (var (product, price) in samples)
                {
                    uiPortfolio.Buy(product, 100, 100, now.AddMinutes(-12), "Bitvavo", 0.025, 0.05, 0.018);
                    uiPortfolio.UpdatePrice(product, price, now, "Bitvavo", 0.018);
                    uiLatest.Add(readyRisingResult with
                    {
                        Product = product,
                        LastPrice = price,
                        ConsensusUtc = now,
                        SourceTier = product == "CSPR-EUR" ? "B" : "A",
                        SourceCount = product == "CSPR-EUR" ? 8 : 10,
                        VenueSourceCount = product == "CSPR-EUR" ? 6 : 8
                    });
                }
                refreshPortfolio.Invoke(form, null);
                showPage.Invoke(form, new object[] { 6 });
                form.Show();
                Application.DoEvents();
                form.PerformLayout();
                foreach (var control in AllControls(form)) control.PerformLayout();
                using var bitmap = new System.Drawing.Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, form.ClientSize));
                var captureDirectory = Path.GetDirectoryName(simulationCapturePath);
                if (!string.IsNullOrWhiteSpace(captureDirectory)) Directory.CreateDirectory(captureDirectory);
                bitmap.Save(simulationCapturePath, System.Drawing.Imaging.ImageFormat.Png);
                Check(File.Exists(simulationCapturePath), "Capture visuelle du suivi enrichi générée");
                uiPortfolio.Reset();
                uiLatest.Clear();
                showPage.Invoke(form, new object[] { 0 });
            }
        }
        var capturePath = Environment.GetEnvironmentVariable("S24_CAPTURE_PATH");
        if (!string.IsNullOrWhiteSpace(capturePath))
        {
            if (typeof(MainForm).GetField("_mirrorComparisonChart", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(form) is Control mirrorChart)
            {
                mirrorChart.GetType().GetMethod("SetProduct")?.Invoke(mirrorChart, new object?[] { "TEST001-EUR" });
                var observe = mirrorChart.GetType().GetMethod("Observe");
                for (var index = 0; index < 24; index++)
                {
                    var sampleAt = now.AddSeconds(index * 5);
                    var price = 100 + Math.Sin(index / 4d) * 0.6 + index * 0.025;
                    observe?.Invoke(mirrorChart, new object[]
                    {
                        "TEST001-EUR",
                        new MarketQuote(
                            "TEST001-EUR", price - 0.02, price + 0.02, price, sampleAt, "Bitvavo",
                            price * (1 + Math.Sin(index / 5d) * 0.0008), "Revolut X",
                            price * (1 - Math.Cos(index / 6d) * 0.0006), "Coinbase")
                    });
                }
            }
            form.Show();
            Application.DoEvents();
            form.PerformLayout();
            foreach (var control in AllControls(form)) control.PerformLayout();
            using var bitmap = new System.Drawing.Bitmap(form.ClientSize.Width, form.ClientSize.Height);
            form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, form.ClientSize));
            var captureDirectory = Path.GetDirectoryName(capturePath);
            if (!string.IsNullOrWhiteSpace(captureDirectory)) Directory.CreateDirectory(captureDirectory);
            bitmap.Save(capturePath, System.Drawing.Imaging.ImageFormat.Png);
            Check(File.Exists(capturePath), "Capture visuelle du Command Center générée");
        }
    }
}
catch (Exception exception)
{
    Console.WriteLine(exception);
    Check(false, "Construction complète du Command Center");
}

// ---------------------------------------------------------------- 2.8 : périodes, sources, avis, USDC
{
    var v28Hours = Enumerable.Range(0, 48).Select(index =>
        new Candle(1_765_411_200 + index * 3600L, 99 - index * 0.1, 101 + index, 100 + index, 100.5 + index, 2)).ToList();
    var v28FourHours = ChartPeriods.Aggregate(v28Hours, ChartPeriods.Find("1 mois")); // bougies de 4 h
    Check(v28FourHours.Count == 12 && v28FourHours[0].Open == 100 && v28FourHours[0].Close == 103.5 &&
          v28FourHours[0].High == 104 && Math.Abs(v28FourHours[0].Volume - 8) < 1e-9,
        "Graphique 4 h : quatre bougies d'une heure deviennent une bougie (ouverture, clôture, plus haut, volume)");
    var v28Days = Enumerable.Range(0, 800).Select(index =>
        new Candle(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(index).ToUnixTimeSeconds(), 90, 110, 100, 100 + index, 1)).ToList();
    var v28Weeks = ChartPeriods.Aggregate(v28Days, new ChartPeriod("s", TimeSpan.FromDays(7), false, 86400, 600, "1wk", "5y", "dd/MM/yy"));
    var v28Months = ChartPeriods.Aggregate(v28Days, new ChartPeriod("m", TimeSpan.FromDays(30), false, 86400, 600, "1mo", "max", "MM/yyyy"));
    var v28Years = ChartPeriods.Aggregate(v28Days, new ChartPeriod("a", TimeSpan.FromDays(365), false, 86400, 600, "1mo", "max", "yyyy"));
    Check(v28Weeks.All(candle => candle.UtcTime.DayOfWeek == DayOfWeek.Monday) && v28Months.Count == 27 &&
          v28Years.Count == 3 && v28Years[0].Close == 100 + 365,
        "Graphique semaine / mois / année : bougies calées sur le lundi, le mois et l'année");
    Check(ChartPeriods.All.Select(period => period.Label).SequenceEqual(new[]
          { "1 min", "5 min", "15 min", "30 min", "1 h", "4 h", "1 jour", "1 semaine", "1 mois", "1 an" }) &&
          ChartPeriods.All.Where(period => !period.Live).All(period => period.CoinbaseGranularity is 60 or 300 or 900 or 1800 or 3600 or 86400) &&
          ChartPeriods.All.All(period => period.Span.TotalSeconds / period.Bucket.TotalSeconds is >= 12 and <= 400) &&
          ChartPeriods.All.Where(period => !period.Live).All(period =>
              period.CoinbaseCount * period.CoinbaseGranularity >= period.Span.TotalSeconds),
        "Périodes du graphique : le bouton est la durée affichée (1 min = dernière minute … 1 an = dernière année), granularités valides");
    var v29Minutes = Enumerable.Range(0, 200).Select(index => new Candle(1_765_411_200 + index * 60L, 1, 2, 1, 1.5, 1)).ToList();
    var v29Hour = ChartPeriods.InWindow(v29Minutes, ChartPeriods.Find("1 h"));
    Check(v29Hour.Count == 60 && v29Hour[^1].UnixTime == v29Minutes[^1].UnixTime,
        "Fenêtre « 1 h » : exactement la dernière heure, jusqu'au dernier cours");
    using var v28Yahoo = JsonDocument.Parse("{\"chart\":{\"result\":[{\"meta\":{\"currency\":\"USD\"},\"timestamp\":[1,2,3]," +
        "\"indicators\":{\"quote\":[{\"open\":[10,11,null],\"high\":[12,13,null],\"low\":[9,10,null],\"close\":[11,12,null],\"volume\":[5,6,null]}]}}]}}");
    var (v28Currency, v28Candles) = ChartPeriods.ParseYahooCandles(v28Yahoo.RootElement);
    Check(v28Currency == "USD" && v28Candles.Count == 2 && v28Candles[1].High == 13,
        "Bougies Yahoo : devise lue, bougies vides ignorées");

    using var v28Ecb = JsonDocument.Parse("{\"amount\":1.0,\"base\":\"EUR\",\"rates\":{\"USD\":1.082,\"GBP\":0.835}}");
    var v28Rates = SecondaryMarketSources.ParseEcbRates(v28Ecb.RootElement);
    Check(v28Rates.Count == 2 && Math.Abs(SecondaryMarketSources.EurosPerUnit(v28Rates, "USD")!.Value - 1 / 1.082) < 1e-12,
        "Source BCE : taux lus et convertis en euros pour une unité");
    using var v28Nasdaq = JsonDocument.Parse("{\"data\":{\"primaryData\":{\"lastSalePrice\":\"$1,339.24\",\"percentageChange\":\"+0.23%\"," +
        "\"bidPrice\":\"$339.18\",\"askPrice\":\"N/A\"}}}");
    var v28Quote = SecondaryMarketSources.ParseNasdaq(v28Nasdaq.RootElement);
    Check(v28Quote is { Last: 1339.24, Bid: 339.18, Ask: 0 } && Math.Abs(v28Quote.ChangeFraction - 0.0023) < 1e-12 &&
          SecondaryMarketSources.IsNasdaqSymbol("AAPL") && !SecondaryMarketSources.IsNasdaqSymbol("MC.PA") &&
          !SecondaryMarketSources.IsNasdaqSymbol("^GSPC") && !SecondaryMarketSources.IsNasdaqSymbol("GC=F"),
        "Source Nasdaq : cours en dollars lus, seulement pour les symboles américains");

    using var v28Products = JsonDocument.Parse("{\"products\":[" +
        "{\"product_id\":\"BTC-EUR\",\"base_currency_id\":\"BTC\",\"quote_currency_id\":\"EUR\",\"status\":\"online\"}," +
        "{\"product_id\":\"BTC-USDC\",\"base_currency_id\":\"BTC\",\"quote_currency_id\":\"USDC\",\"status\":\"online\"}," +
        "{\"product_id\":\"PEPE-USDC\",\"base_currency_id\":\"PEPE\",\"quote_currency_id\":\"USDC\",\"status\":\"online\",\"approximate_quote_24h_volume\":\"5000000\"}," +
        "{\"product_id\":\"USDT-USDC\",\"base_currency_id\":\"USDT\",\"quote_currency_id\":\"USDC\",\"status\":\"online\"}]}");
    var v28Usdc = CoinbasePublicClient.ParseUsdcOnlyProducts(v28Products.RootElement);
    Check(v28Usdc.Count == 1 && v28Usdc[0].Id == "PEPE-USDC" && v28Usdc[0].QuoteCurrency == "USDC",
        "Analyse élargie : cryptos seulement cotées en USDC ajoutées, sans doublon des paires en euros ni stablecoins");
    Check(DecisionPolicy.IsUsdcOnly("PEPE-USDC") && !DecisionPolicy.IsUsdcOnly("BTC-EUR"),
        "Marchés USDC : repérés pour n'être jamais achetés automatiquement");

    var v28Mild = AgentCouncil.Evaluate(new AgentContext(
        "SOL-EUR", Enumerable.Range(0, 60).Select(index => 100 - index * 0.2).ToList(), new BookSentiment(0.5, 0.5, 1, 1), null, null,
        Array.Empty<MarketMoveEvent>(), 0));
    Check(AgentCouncil.AdviceThreshold < 0.25 &&
          (v28Mild.Score > -AgentCouncil.AdviceThreshold || v28Mild.Stance == AgentStance.Sell),
        "Conseil IA : un avis net dès 15 % donne VENTE ou ACHAT au lieu d'ATTENDRE");
}

// --- 3.0 multi-IA : ChatGPT, Mistral, Groq, DeepSeek et OpenRouter en plus de Gemini et Claude ---
{
    Check(LlmProviders.All.Select(info => info.Provider).Distinct().Count() == LlmProviders.All.Count &&
          LlmProviders.All.Count == 7 && LlmProviders.Get(LlmProvider.Aucun) is null &&
          LlmProviders.All.All(info => info.DefaultDailyLimit > 0 && info.MinimumInterval >= TimeSpan.FromMinutes(1)) &&
          LlmProviders.All.Where(info => LlmProviders.IsOpenAiCompatible(info.Provider))
              .All(info => OpenAiCompatibleBackend.BaseUrl(info.Provider).StartsWith("https://", StringComparison.Ordinal)) &&
          !LlmProviders.IsOpenAiCompatible(LlmProvider.Gemini) && !LlmProviders.IsOpenAiCompatible(LlmProvider.Claude) &&
          Enum.TryParse<LlmProvider>("Claude", out var savedClaude30) && savedClaude30 == LlmProvider.Claude,
        "Multi-IA : 7 fournisseurs, adresses HTTPS, anciens réglages Gemini/Claude toujours lus");

    var openAiModels30 = OpenAiCompatibleBackend.ParseModelList(
        "{\"data\":[{\"id\":\"gpt-4.1\"},{\"id\":\"gpt-4.1-mini\"},{\"id\":\"gpt-5\"},{\"id\":\"gpt-5-mini\"},{\"id\":\"gpt-5-nano\"}," +
        "{\"id\":\"gpt-5-2025-08-07\"},{\"id\":\"gpt-4o-realtime-preview\"},{\"id\":\"gpt-4o-audio-preview\"},{\"id\":\"text-embedding-3-large\"}," +
        "{\"id\":\"gpt-image-1\"},{\"id\":\"whisper-1\"},{\"id\":\"gpt-5\"}]}");
    Check(openAiModels30.Count == 11 &&
          OpenAiCompatibleBackend.PickModel(LlmProvider.OpenAI, openAiModels30) == "gpt-5" &&
          OpenAiCompatibleBackend.PickModel(LlmProvider.OpenAI, openAiModels30, economical: true) == "gpt-5-mini" &&
          OpenAiCompatibleBackend.PickModel(LlmProvider.OpenAI, new[] { "whisper-1", "text-embedding-3-small" }) is null,
        "Multi-IA : choisit un modèle ChatGPT de discussion (pas audio, image, embedding ni version datée)");

    var mistral30 = new[] { "mistral-large-latest", "mistral-small-latest", "codestral-latest", "mistral-embed", "pixtral-large-latest" };
    var groq30 = new[] { "llama-3.3-70b-versatile", "llama-3.1-8b-instant", "whisper-large-v3", "llama-guard-4-12b" };
    var router30 = new[] { "meta-llama/llama-3.3-70b-instruct:free", "mistralai/mistral-7b-instruct:free", "openai/gpt-5", "qwen/qwen3-235b-a22b" };
    Check(OpenAiCompatibleBackend.PickModel(LlmProvider.Mistral, mistral30) == "mistral-large-latest" &&
          OpenAiCompatibleBackend.PickModel(LlmProvider.Mistral, mistral30, economical: true) == "mistral-small-latest" &&
          OpenAiCompatibleBackend.PickModel(LlmProvider.Groq, groq30) == "llama-3.3-70b-versatile" &&
          OpenAiCompatibleBackend.PickModel(LlmProvider.Groq, groq30, economical: true) == "llama-3.1-8b-instant" &&
          OpenAiCompatibleBackend.PickModel(LlmProvider.DeepSeek, new[] { "deepseek-reasoner", "deepseek-chat" }) == "deepseek-chat" &&
          OpenAiCompatibleBackend.PickModel(LlmProvider.OpenRouter, router30) == "meta-llama/llama-3.3-70b-instruct:free" &&
          OpenAiCompatibleBackend.PickModel(LlmProvider.OpenRouter, router30, economical: true) == "mistralai/mistral-7b-instruct:free" &&
          OpenAiCompatibleBackend.PickModel(LlmProvider.OpenRouter, new[] { "openai/gpt-5" }) is null,
        "Multi-IA : choix du modèle Mistral, Groq, DeepSeek et OpenRouter (seulement les modèles gratuits « :free »)");

    using (var openAiBody30 = JsonDocument.Parse(OpenAiCompatibleBackend.BuildRequestBody(LlmProvider.OpenAI, "gpt-5", "sys", "user")))
    using (var groqBody30 = JsonDocument.Parse(OpenAiCompatibleBackend.BuildRequestBody(LlmProvider.Groq, "llama", "sys", "user")))
    using (var routerBody30 = JsonDocument.Parse(OpenAiCompatibleBackend.BuildRequestBody(LlmProvider.OpenRouter, "x:free", "sys", "user")))
    {
        var openAi30 = openAiBody30.RootElement;
        var groq30Root = groqBody30.RootElement;
        Check(openAi30.GetProperty("messages").GetArrayLength() == 2 &&
              openAi30.GetProperty("messages")[0].GetProperty("role").GetString() == "system" &&
              openAi30.TryGetProperty("max_completion_tokens", out _) && !openAi30.TryGetProperty("temperature", out _) &&
              groq30Root.TryGetProperty("max_tokens", out _) && groq30Root.TryGetProperty("temperature", out _) &&
              groq30Root.GetProperty("response_format").GetProperty("type").GetString() == "json_object" &&
              !routerBody30.RootElement.TryGetProperty("response_format", out _),
            "Multi-IA : requête adaptée à chaque fournisseur (raisonnement OpenAI, mode JSON)");
    }

    var reply30 = OpenAiCompatibleBackend.ParseAnswer(LlmProvider.Mistral,
        "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"{\\\"avis\\\":\\\"ACHAT\\\",\\\"confiance\\\":0.7}\"}}]}");
    var chunks30 = OpenAiCompatibleBackend.ParseAnswer(LlmProvider.Mistral,
        "{\"choices\":[{\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"{\\\"avis\\\":\"},{\"type\":\"text\",\"text\":\"\\\"VENTE\\\"}\"}]}}]}");
    Check(LlmAnalystPrompt.Parse("BTC-EUR", reply30, DateTimeOffset.UtcNow, "m")?.Stance == AgentStance.Buy &&
          LlmAnalystPrompt.Parse("BTC-EUR", chunks30, DateTimeOffset.UtcNow, "m")?.Stance == AgentStance.Sell,
        "Multi-IA : lit la réponse au format OpenAI (texte simple ou en morceaux)");

    bool ThrowsLlm30(Action action, Func<LlmCallException, bool> expected)
    {
        try { action(); return false; }
        catch (LlmCallException exception) { return expected(exception); }
    }
    Check(ThrowsLlm30(() => OpenAiCompatibleBackend.ParseAnswer(LlmProvider.Groq, "{\"choices\":[]}"), _ => true) &&
          ThrowsLlm30(() => OpenAiCompatibleBackend.ParseAnswer(LlmProvider.OpenAI,
              "{\"choices\":[{\"finish_reason\":\"content_filter\",\"message\":{\"content\":null}}]}"), e => e.Message.Contains("refusé")) &&
          ThrowsLlm30(() => OpenAiCompatibleBackend.ThrowForStatus(LlmProvider.Groq, HttpStatusCode.TooManyRequests), e => e.Quota) &&
          ThrowsLlm30(() => OpenAiCompatibleBackend.ThrowForStatus(LlmProvider.DeepSeek, HttpStatusCode.PaymentRequired), e => e.Quota) &&
          ThrowsLlm30(() => OpenAiCompatibleBackend.ThrowForStatus(LlmProvider.Mistral, HttpStatusCode.Unauthorized),
              e => e.BadKey && e.Message.Contains("console.mistral.ai")),
        "Multi-IA : quota, crédit épuisé et clé refusée mettent l'analyste en pause avec un message clair");

    var stub30 = new StubHandler(HttpStatusCode.OK,
        "{\"choices\":[{\"message\":{\"content\":\"{\\\"avis\\\":\\\"ATTENDRE\\\"}\"}}]}");
    using (var backend30 = new OpenAiCompatibleBackend(LlmProvider.Groq, " gsk_secret1234 ", "llama-3.3-70b-versatile", new HttpClient(stub30)))
    {
        var answer30 = backend30.CompleteAsync("sys", "user", CancellationToken.None).GetAwaiter().GetResult();
        Check(answer30.Contains("ATTENDRE") && stub30.LastPath == "/openai/v1/chat/completions" &&
              stub30.LastAuthorization == "Bearer gsk_secret1234",
            "Multi-IA : appel Groq sur la bonne adresse, clé seulement dans l'en-tête Authorization");
    }
    var stubModels30 = new StubHandler(HttpStatusCode.OK, "{\"data\":[{\"id\":\"mistral-small-latest\"}]}");
    using (var http30 = new HttpClient(stubModels30))
    {
        var listed30 = OpenAiCompatibleBackend.ListModelsAsync(LlmProvider.Mistral, "k", http30, CancellationToken.None).GetAwaiter().GetResult();
        Check(listed30.SequenceEqual(new[] { "mistral-small-latest" }) && stubModels30.LastPath == "/v1/models" &&
              OpenAiCompatibleBackend.PickModel(LlmProvider.Mistral, listed30) == "mistral-small-latest",
            "Multi-IA : test de clé par la liste des modèles (aucun avis consommé), repli sur le modèle disponible");
    }
    CheckThrows<ArgumentException>(() => new OpenAiCompatibleBackend(LlmProvider.Gemini, "k", "m").Dispose(),
        "Multi-IA : Gemini et Claude gardent leur propre branchement");
}

// --- v2.9 : agent analyste IA (Gemini gratuit ou Claude) et agents de calcul renforcés ---
{
    var at29 = new DateTimeOffset(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);
    var parsed29 = LlmAnalystPrompt.Parse("BTC-EUR",
        "Voici mon avis : {\"avis\":\"ACHAT\",\"confiance\":72,\"resume\":\"Tendance solide.\",\"raisons\":[\"EMA 20 > 50\",\"carnet acheteur\"],\"risque\":\"actualité\"}",
        at29, "gemini-test");
    var parsedSell29 = LlmAnalystPrompt.Parse("BTC-EUR", "{\"avis\":\"vente\",\"confiance\":\"0.55\"}", at29, "m");
    Check(parsed29 is { Stance: AgentStance.Buy, Reasons.Count: 2 } && Math.Abs(parsed29.Confidence - 0.72) < 1e-9 &&
          parsedSell29 is { Stance: AgentStance.Sell } && Math.Abs(parsedSell29.Confidence - 0.55) < 1e-9 &&
          LlmAnalystPrompt.Parse("BTC-EUR", "pas de json", at29, "m") is null &&
          LlmAnalystPrompt.Parse("BTC-EUR", "{\"avis\":\"PEUT-ÊTRE\"}", at29, "m") is null,
        "Analyste IA : lit la réponse JSON (avis, confiance, raisons) et rejette une réponse illisible");
    var fresh29 = LlmAnalystPrompt.ToOpinion(parsed29, at29.AddMinutes(10), "x");
    var stale29 = LlmAnalystPrompt.ToOpinion(parsed29, at29.AddHours(2), "x");
    var none29 = LlmAnalystPrompt.ToOpinion(null, at29, "Pas de clé");
    var timid29 = LlmAnalystPrompt.ToOpinion(parsed29! with { Confidence = 0.3 }, at29, "x");
    Check(fresh29 is { Stance: AgentStance.Buy, Abstains: false } && Math.Abs(fresh29.Strength - 0.72) < 1e-9 &&
          stale29.Abstains && none29.Abstains && timid29.Stance == AgentStance.Neutral && !timid29.Abstains,
        "Analyste IA : avis frais = un vote, avis trop vieux ou sans clé = abstention, avis timide = attendre");
    var limiter29 = new LlmRateLimiter(TimeSpan.FromMinutes(3), 2);
    var first29 = limiter29.TryAcquire(at29, out _);
    var tooSoon29 = limiter29.TryAcquire(at29.AddMinutes(1), out var soonReason29);
    var second29 = limiter29.TryAcquire(at29.AddMinutes(4), out _);
    var capped29 = limiter29.TryAcquire(at29.AddMinutes(10), out var capReason29);
    var nextDay29 = limiter29.TryAcquire(at29.AddDays(1), out _);
    limiter29.Pause(at29.AddDays(1).AddMinutes(30));
    var paused29 = limiter29.TryAcquire(at29.AddDays(1).AddMinutes(10), out var pauseReason29);
    Check(first29 && !tooSoon29 && soonReason29.Contains("prochain") && second29 && !capped29 && capReason29.Contains("plafond") &&
          nextDay29 && !paused29 && pauseReason29.Contains("pause"),
        "Analyste IA : quotas respectés (intervalle, plafond du jour, pause après un refus 429)");
    var models29 = GeminiBackend.ParseModelList(
        "{\"models\":[{\"name\":\"models/gemini-2.5-pro\",\"supportedGenerationMethods\":[\"generateContent\"]}," +
        "{\"name\":\"models/gemini-2.5-flash\",\"supportedGenerationMethods\":[\"generateContent\",\"countTokens\"]}," +
        "{\"name\":\"models/gemini-3.0-flash-preview\",\"supportedGenerationMethods\":[\"generateContent\"]}," +
        "{\"name\":\"models/gemini-2.5-flash-image\",\"supportedGenerationMethods\":[\"generateContent\"]}," +
        "{\"name\":\"models/gemini-2.5-flash-lite\",\"supportedGenerationMethods\":[\"generateContent\"]}," +
        "{\"name\":\"models/text-embedding-004\",\"supportedGenerationMethods\":[\"embedContent\"]}]}");
    Check(models29.Count == 5 && GeminiBackend.PickModel(models29) == "gemini-2.5-flash" &&
          GeminiBackend.PickModel(models29, preferLite: true) == "gemini-2.5-flash-lite" &&
          GeminiBackend.PickModel(new[] { "gemini-2.5-pro" }) is null,
        "Analyste IA : choisit un modèle Gemini « flash » stable parmi ceux de la clé");
    var answer29 = GeminiBackend.ParseAnswer(
        "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"pensée\",\"thought\":true},{\"text\":\"{\\\"avis\\\":\\\"ATTENDRE\\\"}\"}]}}]}");
    Check(answer29 == "{\"avis\":\"ATTENDRE\"}" && LlmKeyStore.Mask("AIzaSyABCDEFGH1234") == "AIza…1234" && LlmKeyStore.Mask(null) == "aucune",
        "Analyste IA : lit la réponse Gemini sans les pensées ; la clé n'est affichée que masquée");
    var brief29 = LlmAnalystPrompt.Build(new LlmMarketBrief("BTC-EUR", "Bitcoin", "crypto", 90_000, 0.021,
        Enumerable.Range(0, 120).Select(index => 89_000 + index * 10d).ToList(),
        Enumerable.Range(0, 80).Select(index => 80_000 + index * 120d).ToList(),
        new[] { new AgentOpinion(AgentCouncil.TrendAgent, AgentStance.Buy, 0.6, "Moyenne courte au-dessus.") },
        new[] { "Bitcoin progresse" }, true, 0.012));
    Check(brief29.Contains("Bitcoin (BTC-EUR)") && brief29.Contains("Frais aller-retour estimés : 1.20 %") &&
          brief29.Contains("Agent tendance : Achat (60 %)") && brief29.Contains("Moyenne 20 j") && brief29.Contains("Bitcoin progresse"),
        "Analyste IA : la fiche envoyée contient prix, frais, tendance journalière, avis des agents et actualité");

    var calm29 = Enumerable.Range(0, 60).Select(index => 100 + Math.Sin(index) * 2).ToList();
    calm29.AddRange(Enumerable.Range(0, 35).Select(index => 100 + Math.Sin(index) * 0.2));
    calm29.Add(101.5);
    var breakout29 = AgentCouncil.Breakout(new AgentContext("SOL-EUR", calm29, null, null, null, Array.Empty<MarketMoveEvent>(), 0));
    var inside29 = AgentCouncil.Breakout(new AgentContext("SOL-EUR", calm29.Take(95).ToList(), null, null, null, Array.Empty<MarketMoveEvent>(), 0));
    var short29 = AgentCouncil.Breakout(new AgentContext("SOL-EUR", calm29.Take(20).ToList(), null, null, null, Array.Empty<MarketMoveEvent>(), 0));
    Check(breakout29.Stance == AgentStance.Buy && breakout29.Reason.Contains("période calme") &&
          inside29.Stance == AgentStance.Neutral && short29.Abstains,
        "Agent cassure : sortie par le haut après une période calme = achat ; dans la fourchette = attendre");
    var straight29 = Enumerable.Range(0, 40).Select(index => 100 + index * 0.3).ToList();
    var choppy29 = Enumerable.Range(0, 40).Select(index => 100 + index * 0.05 + (index % 2 == 0 ? 1 : -1)).ToList();
    Check(AgentCouncil.EfficiencyRatio(straight29, 30) > 0.99 && AgentCouncil.EfficiencyRatio(choppy29, 30) < 0.1,
        "Agent tendance : distingue une vraie tendance d'un marché qui hache (efficacité de Kaufman)");
    var withAnalyst29 = AgentCouncil.Evaluate(new AgentContext("BTC-EUR", Enumerable.Repeat(50_000d, 60).ToList(),
        new BookSentiment(0.5, 0.5, 1, 1), null, null, Array.Empty<MarketMoveEvent>(), 0,
        Analyst: new AgentOpinion(AgentCouncil.AnalystAgent, AgentStance.Sell, 0.8, "Baisse attendue.")));
    var chief29 = AgentHierarchy.Decide(withAnalyst29, AssetClass.Crypto,
        new AgentOpinion(NewsAgent.Name, AgentStance.Neutral, 0, "rien"), true);
    Check(withAnalyst29.Opinions.Any(opinion => opinion.Agent == AgentCouncil.AnalystAgent) && withAnalyst29.Score < 0 &&
          chief29.ChiefScore < 0 && AgentCouncil.DirectionalAgents.Contains(AgentCouncil.AnalystAgent) &&
          AgentCouncil.DirectionalAgents.Contains(AgentCouncil.BreakoutAgent),
        "Pyramide : l'analyste IA vote dans le conseil et chez le chef de classe quand il a un avis");
    var share29 = AgentCouncil.VoteShare(new AgentOpinion("x", AgentStance.Neutral, 0, "")) == 0.5 &&
                  AgentCouncil.VoteShare(new AgentOpinion("x", AgentStance.Sell, 0.4, "")) == 1;
    var diluted29 = AgentHierarchy.Decide(new AgentVerdict(new[]
    {
        new AgentOpinion(AgentCouncil.TrendAgent, AgentStance.Buy, 0.6, "t"), new AgentOpinion(AgentCouncil.BookAgent, AgentStance.Buy, 0.6, "t"),
        new AgentOpinion(AgentCouncil.ConsensusAgent, AgentStance.Neutral, 0, "t"), new AgentOpinion(AgentCouncil.MonitorAgent, AgentStance.Neutral, 0, "t"),
        new AgentOpinion(AgentCouncil.OscillatorAgent, AgentStance.Neutral, 0, "t"), new AgentOpinion(AgentCouncil.MarketAgent, AgentStance.Neutral, 0, "t"),
        new AgentOpinion(AgentCouncil.RiskAgent, AgentStance.Neutral, 0, "t"), new AgentOpinion(AgentCouncil.FeeAgent, AgentStance.Neutral, 0, "t")
    }, AgentStance.Neutral, 0.2, "c"), AssetClass.Crypto, new AgentOpinion(NewsAgent.Name, AgentStance.Neutral, 0, "rien", true), true);
    Check(share29 && diluted29.ChiefScore > 0.3,
        "Agents : un agent sans signal compte pour moitié, il ne noie plus l'avis de ceux qui voient quelque chose");
}

if (failures.Count > 0)
{
    Console.WriteLine(
        $"\n{failures.Count} test(s) en échec.");
    Environment.Exit(1);
}

Console.WriteLine(
    "\nTous les autotests GoldenEye24 v1 sont réussis.");

static IEnumerable<Control> AllControls(Control root)
{
    foreach (Control child in root.Controls)
    {
        yield return child;
        foreach (var descendant in AllControls(child)) yield return descendant;
    }
}

static void SaveControlCapture(Control control, string path)
{
    control.Show();
    Application.DoEvents();
    control.PerformLayout();
    foreach (var child in AllControls(control)) child.PerformLayout();
    using var bitmap = new System.Drawing.Bitmap(control.ClientSize.Width, control.ClientSize.Height);
    control.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, control.ClientSize));
    var directory = Path.GetDirectoryName(path);
    if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
}

sealed class LegacyCoinbaseHandler : HttpMessageHandler
{
    public int Calls { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var offset = Calls++ * 350;
        var rows = Enumerable.Range(0, 350)
            .Select(index => new object[]
            {
                1_700_000_000L - (offset + index) * 60L,
                99d,
                103d,
                100d,
                102d,
                12.5d
            })
            .ToArray();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(rows))
        });
    }
}

sealed class StubHandler : HttpMessageHandler
{
    private readonly System.Net.HttpStatusCode _status;
    private readonly string _body;
    public StubHandler(System.Net.HttpStatusCode status, string body) { _status = status; _body = body; }
    public string LastAuthorization { get; private set; } = string.Empty;
    public string LastPath { get; private set; } = string.Empty;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastAuthorization = request.Headers.Authorization?.ToString() ?? string.Empty;
        LastPath = request.RequestUri?.AbsolutePath ?? string.Empty;
        return Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent(_body) });
    }
}

static class NativeCapture
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
