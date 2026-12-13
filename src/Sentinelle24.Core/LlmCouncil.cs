using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Sentinelle24.Core;

/// <summary>Fiche d'un fournisseur d'IA du conseil multi-IA (Trader AI V2).</summary>
public sealed record LlmProviderInfo(
    LlmProvider Provider,
    string Label,
    string MemberName,
    bool NeedsKey,
    bool Free,
    string SignupUrl,
    string DefaultModel,
    IReadOnlyList<string> SuggestedModels,
    TimeSpan DefaultInterval,
    int DefaultDailyLimit,
    string Note);

/// <summary>
/// Catalogue des IA du conseil. Les limites par défaut restent sous les offres gratuites connues ;
/// l'utilisateur peut les baisser dans les Paramètres. Les noms de modèles évoluent : on peut en choisir un autre.
/// </summary>
public static class LlmProviderCatalog
{
    public const string MistralBaseUrl = "https://api.mistral.ai/v1/";
    public const string GroqBaseUrl = "https://api.groq.com/openai/v1/";
    public const string OpenRouterBaseUrl = "https://openrouter.ai/api/v1/";
    public const string OllamaDefaultUrl = "http://localhost:11434/";

    public static IReadOnlyList<LlmProviderInfo> All { get; } = new[]
    {
        new LlmProviderInfo(LlmProvider.Gemini, "Google Gemini", "IA Gemini", NeedsKey: true, Free: true,
            "https://aistudio.google.com/apikey", "gemini-2.5-flash", new[] { "gemini-2.5-flash", "gemini-2.5-flash-lite" },
            TimeSpan.FromMinutes(3), 20, "Clé gratuite Google AI Studio ; quotas bas (environ 20 avis par jour)."),
        new LlmProviderInfo(LlmProvider.Mistral, "Mistral AI", "IA Mistral", NeedsKey: true, Free: true,
            "https://console.mistral.ai/api-keys", "mistral-small-latest", new[] { "mistral-small-latest", "open-mistral-nemo", "mistral-large-latest" },
            TimeSpan.FromMinutes(2), 100, "IA française ; offre gratuite « Experiment » limitée en débit."),
        new LlmProviderInfo(LlmProvider.Groq, "Groq", "IA Groq", NeedsKey: true, Free: true,
            "https://console.groq.com/keys", "llama-3.3-70b-versatile", new[] { "llama-3.3-70b-versatile", "llama-3.1-8b-instant" },
            TimeSpan.FromMinutes(1), 200, "Modèles ouverts très rapides ; quotas quotidiens gratuits."),
        // OpenRouter : seulement les modèles « :free » (gratuits, environ 50 requêtes par jour sans crédit acheté).
        new LlmProviderInfo(LlmProvider.OpenRouter, "OpenRouter (modèles gratuits)", "IA OpenRouter", NeedsKey: true, Free: true,
            "https://openrouter.ai/keys", "meta-llama/llama-3.3-70b-instruct:free",
            new[] { "meta-llama/llama-3.3-70b-instruct:free", "deepseek/deepseek-chat-v3-0324:free", "mistralai/mistral-small-3.2-24b-instruct:free" },
            TimeSpan.FromMinutes(3), 40, "Accès à des modèles gratuits (Llama, DeepSeek, Qwen…) ; environ 50 avis par jour."),
        new LlmProviderInfo(LlmProvider.Ollama, "Ollama (IA locale)", "IA locale", NeedsKey: false, Free: true,
            "https://ollama.com/download", "llama3.1:8b", new[] { "llama3.1:8b", "qwen2.5:7b", "mistral:7b" },
            TimeSpan.FromSeconds(30), 2_000, "Tourne sur ton PC, sans compte ni quota ; il faut lancer Ollama et télécharger un modèle."),
        new LlmProviderInfo(LlmProvider.Claude, "Claude (Anthropic)", "IA Claude", NeedsKey: true, Free: false,
            "https://console.anthropic.com/", "claude-haiku-5-5", LlmAnalyst.ClaudeModels.Select(model => model.Id).ToList(),
            TimeSpan.FromMinutes(1), 100, "Payant à l'usage."),
    };

    public static LlmProviderInfo Get(LlmProvider provider) =>
        All.FirstOrDefault(info => info.Provider == provider) ?? throw new ArgumentOutOfRangeException(nameof(provider));

    /// <summary>Crée le client d'un fournisseur. <paramref name="key"/> est ignorée pour Ollama.</summary>
    public static ILlmBackend CreateBackend(LlmProvider provider, string? key, string model, string? ollamaUrl = null) => provider switch
    {
        LlmProvider.Gemini => new GeminiBackend(RequireKey(key, provider), model),
        LlmProvider.Claude => new ClaudeBackend(RequireKey(key, provider), model),
        LlmProvider.Mistral => new OpenAiCompatibleBackend("Mistral", MistralBaseUrl, RequireKey(key, provider), model),
        LlmProvider.Groq => new OpenAiCompatibleBackend("Groq", GroqBaseUrl, RequireKey(key, provider), model),
        LlmProvider.OpenRouter => new OpenAiCompatibleBackend("OpenRouter", OpenRouterBaseUrl, RequireKey(key, provider), RequireFree(model),
            jsonMode: false),
        LlmProvider.Ollama => new OllamaBackend(model, ollamaUrl),
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    /// <summary>OpenRouter : on refuse tout modèle payant (seuls les identifiants finissant par « :free » sont gratuits).</summary>
    public static bool IsFreeOpenRouterModel(string? model) =>
        !string.IsNullOrWhiteSpace(model) && model.Trim().EndsWith(":free", StringComparison.OrdinalIgnoreCase);

    private static string RequireFree(string model) =>
        IsFreeOpenRouterModel(model) ? model.Trim() : throw new ArgumentException("OpenRouter : seuls les modèles gratuits (« :free ») sont acceptés.", nameof(model));

    private static string RequireKey(string? key, LlmProvider provider) =>
        string.IsNullOrWhiteSpace(key) ? throw new ArgumentException($"Clé {Get(provider).Label} manquante.", nameof(key)) : key.Trim();
}

/// <summary>
/// Fournisseurs à l'API « chat/completions » compatible OpenAI : Mistral, Groq et OpenRouter (offres gratuites avec clé).
/// </summary>
public sealed class OpenAiCompatibleBackend : ILlmBackend
{
    private readonly HttpClient _http;
    private readonly string _key;
    private readonly string _baseUrl;
    private readonly bool _jsonMode;

    /// <param name="jsonMode">Demande une réponse JSON stricte (« response_format ») ; désactivé pour OpenRouter,
    /// dont beaucoup de modèles gratuits refusent ce paramètre (la consigne demande déjà du JSON).</param>
    public OpenAiCompatibleBackend(string providerName, string baseUrl, string key, string model, HttpClient? http = null, bool jsonMode = true)
    {
        ProviderName = providerName;
        _jsonMode = jsonMode;
        _baseUrl = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        if (!Uri.TryCreate(_baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("L'adresse du fournisseur doit être en HTTPS.", nameof(baseUrl));
        _key = key.Trim();
        Model = model;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
    }

    public string ProviderName { get; }
    public string Model { get; }

    public static object BuildPayload(string model, string system, string user, bool jsonMode = true)
    {
        var messages = new object[] { new { role = "system", content = system }, new { role = "user", content = user } };
        return jsonMode
            ? new { model, messages, temperature = 0.2, max_tokens = 1024, response_format = new { type = "json_object" } }
            : new { model, messages, temperature = 0.2, max_tokens = 1024 };
    }

    public async Task<string> CompleteAsync(string system, string user, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(BuildPayload(Model, system, user, _jsonMode)), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        ThrowForStatus(ProviderName, response.StatusCode);
        return ParseAnswer(ProviderName, body);
    }

    /// <summary>Liste les modèles accessibles avec la clé (pour le choix dans les Paramètres).</summary>
    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "models");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        ThrowForStatus(ProviderName, response.StatusCode);
        return ParseModelList(body);
    }

    /// <summary>
    /// Vérifie la clé sans consommer d'avis (OpenRouter : GET key ; la liste des modèles y est publique
    /// et ne prouverait pas que la clé est bonne).
    /// </summary>
    public async Task CheckKeyAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "key");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
        ThrowForStatus(ProviderName, response.StatusCode);
    }

    public static IReadOnlyList<string> ParseModelList(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        return data.EnumerateArray()
            .Select(item => item.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "")
            .Where(id => id.Length > 0)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
    }

    public static string ParseAnswer(string providerName, string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
            throw new LlmCallException($"{providerName} n'a rien répondu.");
        var choice = choices[0];
        var text = choice.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var content) &&
                   content.ValueKind == JsonValueKind.String
            ? content.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(text)) throw new LlmCallException($"{providerName} a répondu sans texte.");
        return text;
    }

    public static void ThrowForStatus(string providerName, HttpStatusCode status)
    {
        if ((int)status is >= 200 and < 300) return;
        if (status == HttpStatusCode.TooManyRequests)
            throw new LlmCallException($"Quota gratuit de {providerName} atteint : cette IA se met en pause.", quota: true);
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new LlmCallException($"Clé {providerName} refusée : vérifie-la sur le site du fournisseur.", badKey: true);
        throw new LlmCallException($"{providerName} indisponible (erreur {(int)status}).");
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// IA locale par Ollama : le modèle tourne sur le PC, rien ne sort de la machine, ni clé ni quota.
/// Par sécurité, seule une adresse locale (localhost) est acceptée.
/// </summary>
public sealed class OllamaBackend : ILlmBackend
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;

    public OllamaBackend(string model, string? baseUrl = null, HttpClient? http = null)
    {
        _baseUrl = NormalizeUrl(baseUrl);
        Model = string.IsNullOrWhiteSpace(model) ? throw new ArgumentException("Modèle Ollama manquant.", nameof(model)) : model.Trim();
        // Un modèle local peut être lent au premier appel (chargement en mémoire).
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(4) };
    }

    public string Model { get; }

    public static string NormalizeUrl(string? baseUrl)
    {
        var text = string.IsNullOrWhiteSpace(baseUrl) ? LlmProviderCatalog.OllamaDefaultUrl : baseUrl.Trim();
        if (!text.EndsWith('/')) text += "/";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !uri.IsLoopback)
            throw new ArgumentException("Ollama doit tourner sur ce PC (adresse localhost).", nameof(baseUrl));
        return text;
    }

    public static object BuildPayload(string model, string system, string user) => new
    {
        model,
        messages = new object[] { new { role = "system", content = system }, new { role = "user", content = user } },
        stream = false,
        format = "json",
        options = new { temperature = 0.2 }
    };

    public async Task<string> CompleteAsync(string system, string user, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "api/chat")
            {
                Content = new StringContent(JsonSerializer.Serialize(BuildPayload(Model, system, user)), Encoding.UTF8, "application/json")
            };
            using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new LlmCallException($"Modèle « {Model} » absent d'Ollama : lance « ollama pull {Model} ».", badKey: true);
            if (!response.IsSuccessStatusCode)
                throw new LlmCallException($"Ollama indisponible (erreur {(int)response.StatusCode}).");
            return ParseAnswer(body);
        }
        catch (HttpRequestException exception) when (exception.InnerException is SocketException || exception.StatusCode is null)
        {
            throw new LlmCallException("Ollama ne répond pas : lance l'application Ollama sur ce PC.", inner: exception);
        }
    }

    /// <summary>Modèles déjà téléchargés dans Ollama.</summary>
    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken token)
    {
        try
        {
            using var response = await _http.GetAsync(_baseUrl + "api/tags", token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new LlmCallException($"Ollama indisponible (erreur {(int)response.StatusCode}).");
            return ParseModelList(body);
        }
        catch (HttpRequestException exception)
        {
            throw new LlmCallException("Ollama ne répond pas : lance l'application Ollama sur ce PC.", inner: exception);
        }
    }

    public static IReadOnlyList<string> ParseModelList(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        return models.EnumerateArray()
            .Select(item => item.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "")
            .Where(name => name.Length > 0)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    public static string ParseAnswer(string json)
    {
        using var document = JsonDocument.Parse(json);
        var text = document.RootElement.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var content) &&
                   content.ValueKind == JsonValueKind.String
            ? content.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(text)) throw new LlmCallException("Ollama a répondu sans texte.");
        return text;
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Avis d'un membre du conseil multi-IA, tel qu'affiché et compté.</summary>
public sealed record LlmCouncilMemberView(LlmProvider Provider, string Name, string Model, LlmAdvice? Advice, AgentStance Vote, bool Fresh, string Status);

/// <summary>Verdict du conseil multi-IA pour un marché.</summary>
public sealed record LlmCouncilVerdict(
    string Product,
    AgentStance Stance,
    double Strength,
    double Agreement,
    int Responded,
    int Configured,
    bool Quorum,
    bool Disagreement,
    string Summary,
    IReadOnlyList<LlmCouncilMemberView> Members);

/// <summary>
/// Règles de vote du conseil multi-IA, pures et testables.
/// - un avis compte s'il a moins de <see cref="LlmAnalystPrompt.Validity"/> ; un ACHAT/VENTE sous 40 % de confiance compte « attendre » ;
/// - quorum : au moins 2 IA ayant répondu (1 si une seule IA est configurée) ;
/// - si une IA dit ACHAT et une autre VENTE : désaccord, le conseil dit « attendre » ;
/// - sinon une direction exige la majorité stricte des IA qui ont répondu ; la force vaut la confiance moyenne
///   des IA d'accord multipliée par la part d'IA d'accord (une IA seule ne peut pas entraîner le conseil).
/// Le conseil ne donne qu'UNE voix au conseil des agents, quel que soit le nombre d'IA.
/// </summary>
public static class LlmCouncilVote
{
    public const double MinimumDirectionalConfidence = 0.4;

    public static LlmCouncilVerdict Combine(string product, IReadOnlyList<(LlmProvider Provider, string Name, string Model, LlmAdvice? Advice, string Status)> members,
        DateTimeOffset now)
    {
        var views = members.Select(member =>
        {
            var fresh = member.Advice is not null && now - member.Advice.At <= LlmAnalystPrompt.Validity && now >= member.Advice.At.AddMinutes(-5);
            var vote = !fresh ? AgentStance.Neutral
                : member.Advice!.Stance is AgentStance.Buy or AgentStance.Sell && member.Advice.Confidence < MinimumDirectionalConfidence
                    ? AgentStance.Neutral
                    : member.Advice.Stance == AgentStance.Caution ? AgentStance.Neutral : member.Advice.Stance;
            return new LlmCouncilMemberView(member.Provider, member.Name, member.Model, member.Advice, vote, fresh, member.Status);
        }).ToList();

        var configured = views.Count;
        var voters = views.Where(view => view.Fresh).ToList();
        var responded = voters.Count;
        var quorumSize = Math.Min(2, Math.Max(1, configured));
        if (configured == 0)
            return new LlmCouncilVerdict(product, AgentStance.Neutral, 0, 0, 0, 0, false, false, "Aucune IA configurée.", views);
        if (responded < quorumSize)
            return new LlmCouncilVerdict(product, AgentStance.Neutral, 0, 0, responded, configured, false, false,
                $"En attente : {responded}/{configured} IA ont donné un avis récent (il en faut {quorumSize}).", views);

        var buyers = voters.Where(view => view.Vote == AgentStance.Buy).ToList();
        var sellers = voters.Where(view => view.Vote == AgentStance.Sell).ToList();
        var waiting = responded - buyers.Count - sellers.Count;
        var agreement = Math.Max(Math.Max(buyers.Count, sellers.Count), waiting) / (double)responded;
        var detail = string.Join(", ", voters.Select(view => $"{view.Name} {Label(view.Vote)}" +
            (view.Vote != AgentStance.Neutral ? string.Create(CultureInfo.InvariantCulture, $" {view.Advice!.Confidence * 100:0} %") : "")));

        if (buyers.Count > 0 && sellers.Count > 0)
            return new LlmCouncilVerdict(product, AgentStance.Neutral, 0, agreement, responded, configured, true, true,
                $"Les IA se contredisent ({detail}) : attendre.", views);

        foreach (var (side, group) in new[] { (AgentStance.Buy, buyers), (AgentStance.Sell, sellers) })
        {
            if (group.Count * 2 <= responded) continue;
            var strength = group.Average(view => view.Advice!.Confidence) * group.Count / responded;
            return new LlmCouncilVerdict(product, side, Math.Clamp(strength, 0, 1), agreement, responded, configured, true, false,
                $"{group.Count}/{responded} IA pour {Label(side).ToLowerInvariant()} ({detail}).", views);
        }
        return new LlmCouncilVerdict(product, AgentStance.Neutral, 0, agreement, responded, configured, true, false,
            $"Pas de majorité claire ({detail}) : attendre.", views);
    }

    /// <summary>Voix unique du conseil multi-IA dans le conseil des agents (même nom que l'ancien analyste).</summary>
    public static AgentOpinion ToOpinion(LlmCouncilVerdict verdict)
    {
        if (verdict.Configured == 0)
            return new AgentOpinion(LlmAnalystPrompt.AgentName, AgentStance.Neutral, 0, "Pas d'IA configurée (Paramètres) : le conseil multi-IA ne vote pas.", Abstains: true);
        if (!verdict.Quorum)
            return new AgentOpinion(LlmAnalystPrompt.AgentName, AgentStance.Neutral, 0, verdict.Summary, Abstains: true);
        var risks = verdict.Members.Where(member => member.Fresh && !string.IsNullOrWhiteSpace(member.Advice?.Risk))
            .Select(member => member.Advice!.Risk).Distinct().Take(2).ToList();
        var reason = "Conseil multi-IA : " + verdict.Summary + (risks.Count > 0 ? " Risques : " + string.Join(" ; ", risks) : "");
        return new AgentOpinion(LlmAnalystPrompt.AgentName, verdict.Stance, verdict.Stance == AgentStance.Neutral ? 0 : verdict.Strength, reason);
    }

    public static string Label(AgentStance stance) => stance switch
    {
        AgentStance.Buy => "Achat",
        AgentStance.Sell => "Vente",
        AgentStance.Caution => "Prudence",
        _ => "Attendre"
    };
}

/// <summary>
/// Conseil multi-IA (Trader AI V2) : plusieurs IA (Gemini, Mistral, Groq, IA locale Ollama, Claude…) étudient
/// le même marché, chacune avec sa propre file et son propre limiteur de quotas, puis votent.
/// Conseil seulement, argent fictif : aucun ordre n'est passé.
/// </summary>
public sealed class LlmCouncil : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<LlmProvider, LlmAnalyst> _members = new();

    public event Action<LlmProvider, LlmAdvice>? AdviceReady;

    public IReadOnlyList<LlmProvider> Providers
    {
        get { lock (_gate) return _members.Keys.OrderBy(provider => (int)provider).ToList(); }
    }

    public bool Enabled
    {
        get { lock (_gate) return _members.Values.Any(member => member.Enabled); }
    }

    public LlmAnalyst? Member(LlmProvider provider)
    {
        lock (_gate) return _members.TryGetValue(provider, out var member) ? member : null;
    }

    /// <summary>Ajoute, remplace ou retire (backend null) une IA du conseil.</summary>
    public void Configure(LlmProvider provider, ILlmBackend? backend, TimeSpan? interval = null, int? dailyLimit = null)
    {
        if (provider == LlmProvider.Aucun) throw new ArgumentOutOfRangeException(nameof(provider));
        LlmAnalyst? removed = null;
        lock (_gate)
        {
            if (backend is null)
            {
                _members.Remove(provider, out removed);
            }
            else
            {
                var info = LlmProviderCatalog.Get(provider);
                if (!_members.TryGetValue(provider, out var member))
                {
                    member = new LlmAnalyst(new LlmRateLimiter(interval ?? info.DefaultInterval, dailyLimit ?? info.DefaultDailyLimit));
                    member.AdviceReady += advice => AdviceReady?.Invoke(provider, advice);
                    _members[provider] = member;
                }
                else
                {
                    if (interval is { } chosenInterval) member.Limiter.MinimumInterval = chosenInterval;
                    if (dailyLimit is { } chosenLimit) member.Limiter.DailyLimit = Math.Max(1, chosenLimit);
                }
                member.Configure(provider, backend);
            }
        }
        removed?.Dispose();
    }

    /// <summary>Demande l'avis de toutes les IA du conseil sur un marché.</summary>
    public void Request(string product, Func<LlmMarketBrief?> brief, bool urgent, DateTimeOffset now)
    {
        foreach (var member in Snapshot()) member.Analyst.Request(product, brief, urgent, now);
    }

    /// <summary>Chaque IA traite au plus une demande, en parallèle, sous son propre limiteur.</summary>
    public Task PumpAsync(DateTimeOffset now, CancellationToken token) =>
        Task.WhenAll(Snapshot().Select(member => member.Analyst.PumpAsync(now, token)));

    public LlmCouncilVerdict Verdict(string product, DateTimeOffset now)
    {
        var members = Snapshot().Select(member =>
        {
            var info = LlmProviderCatalog.Get(member.Provider);
            return (member.Provider, info.MemberName, member.Analyst.Model, member.Analyst.Latest(product), member.Analyst.LastStatus);
        }).ToList();
        return LlmCouncilVote.Combine(product, members, now);
    }

    public AgentOpinion OpinionFor(string product, DateTimeOffset now) => LlmCouncilVote.ToOpinion(Verdict(product, now));

    /// <summary>Avis de chaque IA, nommée (« IA Gemini »…), pour l'affichage détaillé ; ne votent pas séparément.</summary>
    public IReadOnlyList<AgentOpinion> MemberOpinions(string product, DateTimeOffset now) =>
        Snapshot().Select(member =>
        {
            var info = LlmProviderCatalog.Get(member.Provider);
            return LlmAnalystPrompt.ToOpinion(member.Analyst.Latest(product), now, member.Analyst.LastStatus, info.MemberName);
        }).ToList();

    public int Pending => Snapshot().Sum(member => member.Analyst.Pending);

    private List<(LlmProvider Provider, LlmAnalyst Analyst)> Snapshot()
    {
        lock (_gate) return _members.OrderBy(pair => (int)pair.Key).Select(pair => (pair.Key, pair.Value)).ToList();
    }

    public void Dispose()
    {
        List<LlmAnalyst> members;
        lock (_gate)
        {
            members = _members.Values.ToList();
            _members.Clear();
        }
        foreach (var member in members) member.Dispose();
    }
}
