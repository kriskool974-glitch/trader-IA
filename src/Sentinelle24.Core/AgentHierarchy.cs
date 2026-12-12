using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Sentinelle24.Core;

/// <summary>Un titre d'actualité financière (flux RSS public).</summary>
public sealed record NewsItem(string Title, string Source, string Link, DateTimeOffset PublishedUtc)
{
    /// <summary>Ton du titre : +1 positif, −1 négatif, 0 neutre (mots-clés français et anglais).</summary>
    public int Tone => NewsAgent.Tone(Title);
}

/// <summary>
/// Agent actualité : lit les titres récents qui parlent du marché et en tire un ton.
/// Il s'abstient s'il ne trouve rien de récent sur ce marché.
/// </summary>
public static class NewsAgent
{
    public const string Name = "Agent actualité";

    private static readonly string[] Positive =
    {
        "hausse", "bondit", "grimpe", " record", "envol", "rebond", "progresse", "s'apprécie", "optimis", " achat",
        "rebondit", " monte", " gagne", "flambe", "remonte", "s'envole", "surge", "soar", "rally", " jump", " gain", "record high", "bullish", " beat", "upgrade", " rise", " rises", "climb"
    };

    private static readonly string[] Negative =
    {
        "baisse", "chute", "plonge", "recul", "effondr", "krach", "crash", "inquiét", "craint", "inquiè", "sous pression", " lâche", " perd", "repli", "dégringol", "pessimis", "vente massive",
        "plunge", "slump", " fall", " falls", " drop", "tumble", "bearish", "downgrade", "selloff", "sell-off", " fear", " hack", "lawsuit"
    };

    /// <summary>Mots qui désignent un marché dans un titre (code, nom, et quelques synonymes connus).</summary>
    public static IReadOnlyList<string> Keywords(string product, string? displayName)
    {
        var code = product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase).ToUpperInvariant();
        // Codes ambigus en français (« or », « argent » = monnaie) : seulement leurs synonymes.
        var ambiguous = code is "OR" or "ARGENT";
        var words = ambiguous ? new List<string>() : new List<string> { code };
        var synonyms = code switch
        {
            "BTC" => new[] { "bitcoin" },
            "ETH" => new[] { "ethereum", "ether" },
            "SOL" => new[] { "solana" },
            "XRP" => new[] { "ripple", "xrp" },
            "ADA" => new[] { "cardano" },
            "DOGE" => new[] { "dogecoin" },
            "OR" or "MGC" or "GLD" => new[] { "gold", "l'or", "prix de l'or", "once d'or" },
            "ARGENT" or "SIL" => new[] { "silver", "métal argent" },
            "PETROLE" or "BRENT" or "MCL" => new[] { "pétrole", "oil", "brut", "opep", "opec" },
            "CAC40" => new[] { "cac 40", "cac40", "bourse de paris" },
            "DAX" => new[] { "dax" },
            "ESTX50" => new[] { "euro stoxx", "stoxx" },
            "SP500" or "MES" or "SPY" => new[] { "s&p", "wall street" },
            "NAS100" or "MNQ" or "QQQ" => new[] { "nasdaq" },
            "DOW" or "MYM" => new[] { "dow jones", "wall street" },
            "USD" => new[] { "dollar", "fed", "euro-dollar" },
            "GBP" => new[] { "livre sterling", "sterling", "pound" },
            "JPY" => new[] { "yen", "banque du japon" },
            "CHF" => new[] { "franc suisse" },
            _ => Array.Empty<string>()
        };
        words.AddRange(synonyms);
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            var first = displayName.Split(new[] { ' ', '(' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!ambiguous && first is { Length: >= 4 } && !first.Equals("ETF", StringComparison.OrdinalIgnoreCase) &&
                !first.Equals("Dollar", StringComparison.OrdinalIgnoreCase) && !first.Equals("Micro", StringComparison.OrdinalIgnoreCase))
                words.Add(first);
        }
        return words.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static int Tone(string title)
    {
        var text = " " + title.ToLowerInvariant() + " ";
        var positive = Positive.Count(word => text.Contains(word, StringComparison.Ordinal));
        var negative = Negative.Count(word => text.Contains(word, StringComparison.Ordinal));
        return Math.Sign(positive - negative);
    }

    public static bool Mentions(NewsItem item, IReadOnlyList<string> keywords)
    {
        var text = " " + item.Title + " ";
        foreach (var keyword in keywords)
        {
            if (keyword.Length <= 4 && keyword.All(char.IsLetterOrDigit))
            {
                // Code court : mot entier uniquement. Un code en majuscules (SOL, DOT) doit rester en
                // majuscules, pour ne pas confondre avec « le sol » ou « dot » ; un synonyme (yen, dax) non.
                var options = keyword.Any(char.IsLower) ? RegexOptions.IgnoreCase : RegexOptions.None;
                if (Regex.IsMatch(text, $@"\b{Regex.Escape(keyword)}\b", options)) return true;
            }
            else if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static AgentOpinion Evaluate(string product, string? displayName, IReadOnlyList<NewsItem> news, DateTimeOffset now)
    {
        var keywords = Keywords(product, displayName);
        var recent = news.Where(item => now - item.PublishedUtc <= TimeSpan.FromHours(24) && Mentions(item, keywords)).ToList();
        if (recent.Count == 0)
            return new AgentOpinion(Name, AgentStance.Neutral, 0, "Aucune actualité récente sur ce marché.", true);
        var positive = recent.Count(item => item.Tone > 0);
        var negative = recent.Count(item => item.Tone < 0);
        var balance = (positive - negative) / (double)recent.Count;
        var latest = recent.OrderByDescending(item => item.PublishedUtc).First().Title;
        if (latest.Length > 90) latest = latest[..87] + "…";
        if (Math.Abs(balance) < 0.2 || positive + negative == 0)
            return new AgentOpinion(Name, AgentStance.Neutral, 0, $"{recent.Count} titre(s) récents, ton partagé : « {latest} »");
        var strength = Math.Clamp(0.3 + Math.Abs(balance) * 0.5, 0.3, 0.8);
        return balance > 0
            ? new AgentOpinion(Name, AgentStance.Buy, strength, $"Actualité plutôt positive ({positive}/{recent.Count}) : « {latest} »")
            : new AgentOpinion(Name, AgentStance.Sell, strength, $"Actualité plutôt négative ({negative}/{recent.Count}) : « {latest} »");
    }
}

/// <summary>Lecture des flux RSS publics (Yahoo Finance, Google Actualités) — titres seulement.</summary>
public static class NewsFeeds
{
    public static IReadOnlyList<string> DefaultFeeds { get; } = new[]
    {
        "https://feeds.finance.yahoo.com/rss/2.0/headline?s=BTC-USD,ETH-USD,SOL-USD,XRP-USD,%5EGSPC,%5EFCHI,%5EGDAXI,GC=F,CL=F,EURUSD=X&region=FR&lang=fr-FR",
        "https://news.google.com/rss/search?q=bitcoin+OR+crypto+OR+ethereum&hl=fr&gl=FR&ceid=FR:fr",
        "https://news.google.com/rss/search?q=bourse+OR+CAC+40+OR+Wall+Street+OR+Nasdaq&hl=fr&gl=FR&ceid=FR:fr",
        "https://news.google.com/rss/search?q=p%C3%A9trole+OR+or+OR+euro+dollar+OR+BCE+OR+Fed&hl=fr&gl=FR&ceid=FR:fr"
    };

    public static IReadOnlyList<NewsItem> Parse(string xml, string fallbackSource)
    {
        // Flux externe : pas de DTD ni d'entités externes.
        using var reader = System.Xml.XmlReader.Create(new StringReader(xml),
            new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null });
        var document = XDocument.Load(reader);
        var items = new List<NewsItem>();
        foreach (var item in document.Descendants("item"))
        {
            var title = WebUtility.HtmlDecode(item.Element("title")?.Value ?? "").Trim();
            if (string.IsNullOrWhiteSpace(title)) continue;
            var link = item.Element("link")?.Value?.Trim() ?? "";
            var source = item.Element("source")?.Value?.Trim();
            // Google Actualités : « Titre - Journal ».
            var dash = title.LastIndexOf(" - ", StringComparison.Ordinal);
            if (string.IsNullOrWhiteSpace(source) && dash > 20)
                source = title[(dash + 3)..];
            if (dash > 20 && source is not null && title.EndsWith(source, StringComparison.Ordinal))
                title = title[..dash];
            var published = DateTimeOffset.TryParse(item.Element("pubDate")?.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var date)
                ? date.ToUniversalTime()
                : DateTimeOffset.UtcNow;
            items.Add(new NewsItem(title, string.IsNullOrWhiteSpace(source) ? fallbackSource : source!, link, published));
        }
        return items;
    }

    public static async Task<IReadOnlyList<NewsItem>> FetchAsync(HttpClient client, IEnumerable<string> feeds, CancellationToken token)
    {
        var all = new List<NewsItem>();
        foreach (var feed in feeds)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, feed);
                request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) TraderIA");
                using var response = await client.SendAsync(request, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) continue;
                var xml = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                all.AddRange(Parse(xml, feed.Contains("yahoo", StringComparison.OrdinalIgnoreCase) ? "Yahoo Finance" : "Google Actualités"));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Un flux indisponible n'empêche pas les autres.
            }
        }
        return all
            .GroupBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.PublishedUtc).First())
            .OrderByDescending(item => item.PublishedUtc)
            .Take(200)
            .ToList();
    }
}

/// <summary>Chef d'une classe d'actifs : il sait quels spécialistes écouter pour ce type de marché.</summary>
public sealed record ChiefProfile(string Name, AssetClass Class, string Focus, IReadOnlyDictionary<string, double> Weights);

/// <summary>Décision complète de la pyramide d'agents, niveau par niveau.</summary>
public sealed record HierarchyVerdict(
    AgentVerdict Council,
    AgentOpinion News,
    ChiefProfile Chief,
    double ChiefScore,
    string ChiefReason,
    double FinalScore,
    string StrategistReason,
    bool RiskVeto,
    string RiskReason,
    AgentVerdict Final);

/// <summary>
/// Pyramide d'agents IA :
/// 1. spécialistes (tendance, carnet, moniteur, consensus, oscillateurs, marché global, tendance de fond, cassure, actualité,
///    et l'analyste IA quand une clé Gemini ou Claude est enregistrée) ;
/// 2. un chef par classe d'actifs qui pondère les spécialistes utiles à ce type de marché ;
/// 3. un stratège qui vérifie l'accord avec le conseil, l'ouverture du marché, et tranche ;
/// 4. au-dessus, le gardien du risque et l'agent frais peuvent freiner ou bloquer (contre-pouvoir).
/// L'apprentissage (poids selon la réussite mesurée) remonte à chaque niveau.
/// </summary>
public static class AgentHierarchy
{
    public const string StrategistName = "Agent stratège";
    public const string RiskGuardName = "Gardien du risque";

    private static Dictionary<string, double> W(params (string Agent, double Weight)[] weights) =>
        weights.ToDictionary(item => item.Agent, item => item.Weight, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<ChiefProfile> Chiefs { get; } = new[]
    {
        new ChiefProfile("Chef crypto", AssetClass.Crypto, "carnet d'ordres, consensus 13 sources, mouvements rapides",
            W((AgentCouncil.BookAgent, 1.4), (AgentCouncil.ConsensusAgent, 1.4), (AgentCouncil.MonitorAgent, 1.2),
              (AgentCouncil.TrendAgent, 1.0), (AgentCouncil.OscillatorAgent, 0.8), (AgentCouncil.MarketAgent, 1.0),
              (AgentCouncil.DeepTrendAgent, 1.2), (NewsAgent.Name, 0.8), (AgentCouncil.BreakoutAgent, 1.1), (AgentCouncil.AnalystAgent, 1.3),
              (AgentCouncil.FearGreedAgent, 0.8), (AgentCouncil.FundingAgent, 0.8))),
        new ChiefProfile("Chef actions", AssetClass.Action, "tendance de fond, climat du marché, actualité des sociétés",
            W((AgentCouncil.DeepTrendAgent, 1.5), (AgentCouncil.TrendAgent, 1.2), (AgentCouncil.MarketAgent, 1.2),
              (NewsAgent.Name, 1.3), (AgentCouncil.BreakoutAgent, 0.9), (AgentCouncil.AnalystAgent, 1.3), (AgentCouncil.OscillatorAgent, 0.8), (AgentCouncil.MonitorAgent, 0.8))),
        new ChiefProfile("Chef ETF", AssetClass.Etf, "tendance de fond et climat général",
            W((AgentCouncil.DeepTrendAgent, 1.6), (AgentCouncil.MarketAgent, 1.3), (AgentCouncil.TrendAgent, 1.0),
              (NewsAgent.Name, 0.8), (AgentCouncil.BreakoutAgent, 0.8), (AgentCouncil.AnalystAgent, 1.3), (AgentCouncil.OscillatorAgent, 0.7), (AgentCouncil.MonitorAgent, 0.6))),
        new ChiefProfile("Chef matières premières", AssetClass.MatierePremiere, "tendance de fond, actualité (OPEP, banques centrales)",
            W((AgentCouncil.DeepTrendAgent, 1.5), (AgentCouncil.TrendAgent, 1.2), (NewsAgent.Name, 1.2), (AgentCouncil.BreakoutAgent, 1.0), (AgentCouncil.AnalystAgent, 1.3),
              (AgentCouncil.OscillatorAgent, 1.0), (AgentCouncil.MonitorAgent, 0.9), (AgentCouncil.MarketAgent, 0.6))),
        new ChiefProfile("Chef forex", AssetClass.Forex, "tendance, oscillateurs (retours à la moyenne), banques centrales",
            W((AgentCouncil.TrendAgent, 1.3), (AgentCouncil.OscillatorAgent, 1.3), (AgentCouncil.DeepTrendAgent, 1.2),
              (NewsAgent.Name, 1.0), (AgentCouncil.BreakoutAgent, 0.9), (AgentCouncil.AnalystAgent, 1.3), (AgentCouncil.MonitorAgent, 0.8), (AgentCouncil.MarketAgent, 0.5))),
        new ChiefProfile("Chef indices", AssetClass.Indice, "tendance de fond, climat global, actualité macro",
            W((AgentCouncil.DeepTrendAgent, 1.4), (AgentCouncil.MarketAgent, 1.4), (AgentCouncil.TrendAgent, 1.1),
              (NewsAgent.Name, 1.1), (AgentCouncil.BreakoutAgent, 0.9), (AgentCouncil.AnalystAgent, 1.3), (AgentCouncil.OscillatorAgent, 0.8), (AgentCouncil.MonitorAgent, 0.9))),
        new ChiefProfile("Chef mini-contrats", AssetClass.MiniContrat, "tendance courte et mouvements rapides (levier élevé)",
            W((AgentCouncil.TrendAgent, 1.4), (AgentCouncil.MonitorAgent, 1.3), (AgentCouncil.DeepTrendAgent, 1.1),
              (AgentCouncil.OscillatorAgent, 1.0), (NewsAgent.Name, 0.9), (AgentCouncil.BreakoutAgent, 1.2), (AgentCouncil.AnalystAgent, 1.3), (AgentCouncil.MarketAgent, 0.8)))
    };

    public static ChiefProfile ChiefFor(AssetClass assetClass) =>
        Chiefs.FirstOrDefault(chief => chief.Class == assetClass) ?? Chiefs[0];

    public static HierarchyVerdict Decide(
        AgentVerdict council,
        AssetClass assetClass,
        AgentOpinion news,
        bool marketOpen,
        IReadOnlyDictionary<string, double>? learnedWeights = null)
    {
        ArgumentNullException.ThrowIfNull(council);
        ArgumentNullException.ThrowIfNull(news);
        var chief = ChiefFor(assetClass);
        double Learned(string agent) =>
            learnedWeights is not null && learnedWeights.TryGetValue(agent, out var weight) && double.IsFinite(weight)
                ? weight <= 0 ? 0 : Math.Clamp(weight, 0.1, 3)
                : 1;

        // Niveau 2 : le chef de classe pondère les spécialistes qui comptent pour ce marché.
        var specialists = council.Opinions
            .Where(opinion => AgentCouncil.DirectionalAgents.Contains(opinion.Agent))
            .Append(news)
            .Where(opinion => !opinion.Abstains && chief.Weights.TryGetValue(opinion.Agent, out var w) && w > 0 && Learned(opinion.Agent) > 0)
            .ToList();
        var activeNames = specialists.Select(opinion => opinion.Agent).ToList();
        double Share(string agent) => AgentCouncil.FamilyShare(agent, activeNames);
        var total = specialists.Sum(opinion => chief.Weights[opinion.Agent] * Learned(opinion.Agent) * Share(opinion.Agent) * AgentCouncil.VoteShare(opinion));
        var chiefScore = total <= 0
            ? 0
            : specialists.Sum(opinion => chief.Weights[opinion.Agent] * Learned(opinion.Agent) * Share(opinion.Agent) * (opinion.Stance switch
            {
                AgentStance.Buy => opinion.Strength,
                AgentStance.Sell => -opinion.Strength,
                _ => 0
            })) / total;
        var leaders = specialists
            .Where(opinion => opinion.Stance is AgentStance.Buy or AgentStance.Sell)
            .OrderByDescending(opinion => chief.Weights[opinion.Agent] * opinion.Strength)
            .Take(2)
            .Select(opinion => $"{opinion.Agent.Replace("Agent ", "")} ({opinion.StanceLabel.ToLowerInvariant()})")
            .ToList();
        var chiefReason = $"{chief.Name} écoute surtout : {chief.Focus}." +
                          (leaders.Count > 0 ? $" Voix principales : {string.Join(", ", leaders)}." : " Aucun spécialiste n'a d'avis net.");

        // Niveau 3 : le stratège croise le chef et le conseil, et tient compte de l'ouverture du marché.
        var final = chiefScore;
        string strategist;
        if (Math.Sign(chiefScore) != 0 && Math.Sign(council.Score) != 0 && Math.Sign(chiefScore) != Math.Sign(council.Score))
        {
            final *= 0.5;
            strategist = "Le chef et le conseil ne sont pas d'accord : conviction divisée par deux.";
        }
        else
        {
            final = 0.75 * chiefScore + 0.25 * council.Score;
            strategist = "Le chef et le conseil vont dans le même sens.";
        }
        if (!marketOpen)
        {
            strategist += " Marché fermé : aucune entrée avant la réouverture.";
        }

        // Niveau 4 : contre-pouvoir. Le gardien du risque et l'agent frais freinent ou bloquent.
        var risk = council.Opinions.FirstOrDefault(opinion => opinion.Agent == AgentCouncil.RiskAgent);
        var fees = council.Opinions.FirstOrDefault(opinion => opinion.Agent == AgentCouncil.FeeAgent);
        var veto = false;
        var riskReason = "Rien à signaler.";
        if (risk is { Stance: AgentStance.Caution })
        {
            veto = risk.Strength >= 0.6;
            final *= veto ? 0.3 : 1 - 0.5 * risk.Strength;
            riskReason = (veto ? "VETO : " : "Frein : ") + risk.Reason;
        }
        if (fees is { Stance: AgentStance.Caution })
        {
            final *= 1 - 0.6 * fees.Strength;
            riskReason = (riskReason == "Rien à signaler." ? "" : riskReason + " ") + fees.Reason;
        }
        final = Math.Clamp(final, -1, 1);
        // Marché fermé ou veto du risque : aucune nouvelle entrée possible, quel que soit l'avis de départ
        // (les seuils d'entrée commencent à 25 %). Une position ouverte peut toujours être fermée.
        if (!marketOpen || veto) final = Math.Clamp(final, -0.24, 0.24);

        // Avis affiché dès 15 % ; le veto du risque ou un marché fermé le ramènent à « attendre ».
        var stance = veto || !marketOpen ? AgentStance.Neutral
            : final >= AgentCouncil.AdviceThreshold ? AgentStance.Buy
            : final <= -AgentCouncil.AdviceThreshold ? AgentStance.Sell : AgentStance.Neutral;
        var summary = stance switch
        {
            AgentStance.Buy => $"Avis des agents : ACHETER (confiance {final:P0}).",
            AgentStance.Sell => $"Avis des agents : VENDRE (confiance {-final:P0}).",
            _ => "Avis des agents : ATTENDRE."
        };
        if (!marketOpen) summary += " Marché fermé pour l'instant.";
        if (veto) summary += " Aucune entrée : risque trop élevé (veto du gardien du risque).";
        var opinions = council.Opinions.Append(news).ToList();
        return new HierarchyVerdict(council, news, chief, chiefScore, chiefReason, final, strategist, veto, riskReason,
            new AgentVerdict(opinions, stance, final, summary, veto || !marketOpen));
    }
}
