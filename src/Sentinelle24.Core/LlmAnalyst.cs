using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;

namespace Sentinelle24.Core;

/// <summary>Fournisseur du modèle de langage de l'agent analyste.</summary>
public enum LlmProvider
{
    Aucun,
    Gemini,
    Claude,
    // V2 multi-IA : ajoutés à la fin pour garder la valeur des fournisseurs déjà enregistrés.
    Mistral,
    Groq,
    Ollama,
    OpenRouter
}

/// <summary>Ce que l'agent analyste reçoit pour juger un marché (aucune donnée de compte réel).</summary>
public sealed record LlmMarketBrief(
    string Product,
    string DisplayName,
    string AssetClassLabel,
    double Price,
    double Change24h,
    IReadOnlyList<double> RecentPrices,
    IReadOnlyList<double>? DailyCloses,
    IReadOnlyList<AgentOpinion> Opinions,
    IReadOnlyList<string> Headlines,
    bool MarketOpen,
    double RoundTripCost,
    IReadOnlyList<string>? AgentRecord = null);

/// <summary>Avis rendu par l'agent analyste (conseil seulement, argent fictif).</summary>
public sealed record LlmAdvice(
    string Product,
    AgentStance Stance,
    double Confidence,
    string Summary,
    IReadOnlyList<string> Reasons,
    string Risk,
    DateTimeOffset At,
    string Model);

/// <summary>Prompt, lecture de la réponse et conversion en avis d'agent. Pur et testable.</summary>
public static class LlmAnalystPrompt
{
    public const string AgentName = "Agent analyste IA";

    /// <summary>Durée pendant laquelle un avis reste valable dans le conseil.</summary>
    public static TimeSpan Validity { get; } = TimeSpan.FromMinutes(45);

    /// <summary>Ce que le banc d'essai (2 ans, 6 cryptos, frais du comptant) a montré : rappelé à l'analyste.</summary>
    public const string BenchSummary =
        "Banc d'essai sur 2 ans (6 cryptos, frais compris) : seule la tendance de fond (journalier) a gagné, en achat ET vente ; " +
        "les agents rapides (tendance courte, cassure, oscillateurs, moniteur, consensus, marché global) ne couvrent pas les frais.";

    public const string System =
        "Tu es l'analyste en chef d'une équipe d'agents de trading. Tu analyses UN marché à la fois pour un " +
        "particulier qui trade en argent fictif. Tu reçois les cours récents, la tendance journalière, l'avis chiffré " +
        "des autres agents (calculs) et les titres d'actualité. Ton rôle : un deuxième avis critique et prudent.\n" +
        "Règles :\n" +
        "- Les frais aller-retour sont indiqués : un mouvement attendu plus petit que 2 fois ces frais ne vaut pas un trade.\n" +
        "- Sans avantage clair, réponds ATTENDRE. Ne force jamais un avis.\n" +
        "- Marché fermé : ATTENDRE.\n" +
        "- ACHAT = parier sur la hausse, VENTE = parier sur la baisse (vente à découvert fictive).\n" +
        "- Confiance de 0 à 100 : au-delà de 70 seulement si plusieurs éléments indépendants concordent.\n" +
        "- Écris en français simple, sans jargon, phrases courtes.\n" +
        "Réponds UNIQUEMENT avec un objet JSON de la forme :\n" +
        "{\"avis\":\"ACHAT|VENTE|ATTENDRE\",\"confiance\":0-100,\"resume\":\"une phrase\"," +
        "\"raisons\":[\"2 à 4 raisons courtes\"],\"risque\":\"le principal risque\"}";

    public static string Build(LlmMarketBrief brief)
    {
        ArgumentNullException.ThrowIfNull(brief);
        var culture = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.AppendLine($"Marché : {brief.DisplayName} ({brief.Product}), classe : {brief.AssetClassLabel}.");
        text.AppendLine($"Marché ouvert : {(brief.MarketOpen ? "oui" : "non")}.");
        text.AppendLine(string.Create(culture, $"Prix actuel : {brief.Price:G6} EUR. Variation 24 h : {brief.Change24h * 100:+0.00;-0.00} %."));
        text.AppendLine(string.Create(culture, $"Frais aller-retour estimés : {brief.RoundTripCost * 100:0.00} %."));
        var recent = brief.RecentPrices.Where(price => double.IsFinite(price) && price > 0).ToList();
        if (recent.Count >= 10)
        {
            var sample = Sample(recent, 24);
            text.AppendLine($"Cours récents ({recent.Count} relevés, du plus ancien au plus récent, échantillon) : " +
                            string.Join(" ", sample.Select(price => price.ToString("G6", culture))));
            text.AppendLine(string.Create(culture,
                $"Plus haut / plus bas récents : {recent.Max():G6} / {recent.Min():G6}. RSI 14 : {Rsi(recent, 14):0}."));
        }
        var daily = brief.DailyCloses?.Where(price => double.IsFinite(price) && price > 0).ToList();
        if (daily is { Count: >= 20 })
        {
            var ema20 = Indicators.Ema(daily, 20)[^1];
            var ema50 = daily.Count >= 50 ? Indicators.Ema(daily, 50)[^1] : double.NaN;
            text.AppendLine($"Clôtures journalières (30 derniers jours) : " +
                            string.Join(" ", daily.TakeLast(30).Select(price => price.ToString("G6", culture))));
            text.AppendLine("Moyenne 20 j : " + ema20.ToString("G6", culture) +
                            (double.IsFinite(ema50) ? ", moyenne 50 j : " + ema50.ToString("G6", culture) + "." : "."));
            text.AppendLine(string.Create(culture, $"Performance 30 j : {(daily[^1] / daily[Math.Max(0, daily.Count - 31)] - 1) * 100:+0.0;-0.0} %."));
        }
        if (brief.Opinions.Count > 0)
        {
            text.AppendLine("Avis des agents de calcul :");
            foreach (var opinion in brief.Opinions.Where(opinion => opinion.Agent != AgentName))
                text.AppendLine(string.Create(culture,
                    $"- {opinion.Agent} : {opinion.StanceLabel} ({opinion.Strength * 100:0} %){(opinion.Abstains ? " [sans données]" : "")} — {opinion.Reason}"));
        }
        text.AppendLine("Fiabilité des agents : " + BenchSummary);
        if (brief.AgentRecord is { Count: > 0 })
        {
            text.AppendLine("Bulletin en direct des agents (avis notés chacun sur son horizon, résultat moyen AVANT frais) :");
            foreach (var line in brief.AgentRecord.Take(14)) text.AppendLine("- " + Clip(line, 160));
            text.AppendLine("Donne plus de poids aux agents dont le bulletin est bon, ignore ceux qui sont en pause ou négatifs.");
        }
        if (brief.Headlines.Count > 0)
        {
            text.AppendLine("Actualité récente (titres) :");
            foreach (var headline in brief.Headlines.Take(8)) text.AppendLine("- " + Clip(headline, 160));
        }
        text.AppendLine("Donne ton avis en JSON.");
        return text.ToString();
    }

    /// <summary>Lit la réponse JSON du modèle ; null si elle est inexploitable.</summary>
    public static LlmAdvice? Parse(string product, string? response, DateTimeOffset at, string model)
    {
        if (string.IsNullOrWhiteSpace(response)) return null;
        var start = response.IndexOf('{');
        var end = response.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var document = JsonDocument.Parse(response[start..(end + 1)]);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var avis = Text(root, "avis")?.Trim().ToUpperInvariant() ?? "";
            var stance = avis switch
            {
                var value when value.StartsWith("ACH", StringComparison.Ordinal) || value == "BUY" => AgentStance.Buy,
                var value when value.StartsWith("VEN", StringComparison.Ordinal) || value == "SELL" => AgentStance.Sell,
                var value when value.StartsWith("ATT", StringComparison.Ordinal) || value is "WAIT" or "HOLD" or "NEUTRE" => AgentStance.Neutral,
                _ => (AgentStance?)null
            };
            if (stance is null) return null;
            double confidence = 0;
            // Certaines IA (Llama, Groq) répondent « confidence » en anglais : accepté aussi.
            if (root.TryGetProperty("confiance", out var confidenceElement) || root.TryGetProperty("confidence", out confidenceElement))
            {
                if (confidenceElement.ValueKind == JsonValueKind.Number) confidence = confidenceElement.GetDouble();
                else if (confidenceElement.ValueKind == JsonValueKind.String &&
                         double.TryParse(confidenceElement.GetString()?.Replace("%", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                    confidence = parsed;
            }
            if (!double.IsFinite(confidence)) confidence = 0;
            if (confidence > 1) confidence /= 100;
            confidence = Math.Clamp(confidence, 0, 1);
            var reasons = new List<string>();
            if (root.TryGetProperty("raisons", out var reasonsElement) && reasonsElement.ValueKind == JsonValueKind.Array)
                reasons.AddRange(reasonsElement.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => Clip(item.GetString() ?? "", 200))
                    .Where(item => item.Length > 0)
                    .Take(4));
            var summary = Clip(Text(root, "resume") ?? Text(root, "résumé") ?? reasons.FirstOrDefault() ?? "", 240);
            return new LlmAdvice(product, stance.Value, confidence, summary, reasons, Clip(Text(root, "risque") ?? "", 200), at, model);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Convertit l'avis en voix du conseil ; s'abstient s'il est trop vieux ou absent.</summary>
    public static AgentOpinion ToOpinion(LlmAdvice? advice, DateTimeOffset now, string idleReason, string? agentName = null)
    {
        var name = agentName ?? AgentName;
        if (advice is null)
            return new AgentOpinion(name, AgentStance.Neutral, 0, idleReason, Abstains: true);
        var age = now - advice.At;
        if (age > Validity)
            return new AgentOpinion(name, AgentStance.Neutral, 0,
                $"Dernier avis trop ancien ({age.TotalMinutes:0} min) : nouvel avis en attente.", Abstains: true);
        var reason = string.IsNullOrWhiteSpace(advice.Summary) ? "Analyse du modèle de langage." : advice.Summary;
        if (!string.IsNullOrWhiteSpace(advice.Risk)) reason += " Risque : " + advice.Risk;
        // Un avis directionnel peu convaincu (< 40 %) reste un « attendre » : l'analyste ne doit pas pousser à trader.
        if (advice.Stance is AgentStance.Buy or AgentStance.Sell && advice.Confidence < 0.4)
            return new AgentOpinion(name, AgentStance.Neutral, 0, $"Penche {(advice.Stance == AgentStance.Buy ? "achat" : "vente")} sans conviction ({advice.Confidence:P0}). {reason}");
        return new AgentOpinion(name, advice.Stance, advice.Stance == AgentStance.Neutral ? 0 : advice.Confidence, reason);
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    private static string Clip(string text, int length)
    {
        var clean = text.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return clean.Length <= length ? clean : clean[..(length - 1)] + "…";
    }

    private static List<double> Sample(IReadOnlyList<double> values, int count)
    {
        if (values.Count <= count) return values.ToList();
        var result = new List<double>(count);
        for (var index = 0; index < count; index++)
            result.Add(values[(int)Math.Round(index * (values.Count - 1) / (double)(count - 1))]);
        return result;
    }

    private static double Rsi(IReadOnlyList<double> prices, int period)
    {
        double gain = 0, loss = 0;
        for (var index = Math.Max(1, prices.Count - period); index < prices.Count; index++)
        {
            var change = prices[index] - prices[index - 1];
            if (change > 0) gain += change; else loss -= change;
        }
        return gain + loss <= 0 ? 50 : 100 * gain / (gain + loss);
    }
}

/// <summary>
/// Limiteur de requêtes : un intervalle minimum entre deux appels et un plafond par jour.
/// Pour l'offre gratuite de Gemini (quotas bas, parfois ~20 requêtes par jour), on reste largement dessous.
/// Une erreur 429 (quota atteint) met l'agent en pause.
/// </summary>
public sealed class LlmRateLimiter
{
    private readonly object _gate = new();
    private DateTimeOffset _last = DateTimeOffset.MinValue;
    private DateOnly _day;
    private int _usedToday;
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    public LlmRateLimiter(TimeSpan minimumInterval, int dailyLimit)
    {
        MinimumInterval = minimumInterval;
        DailyLimit = Math.Max(1, dailyLimit);
    }

    public TimeSpan MinimumInterval { get; set; }
    public int DailyLimit { get; set; }

    public int UsedToday
    {
        get { lock (_gate) return _usedToday; }
    }

    public DateTimeOffset PausedUntil
    {
        get { lock (_gate) return _pausedUntil; }
    }

    /// <summary>Réserve une requête si l'intervalle, le plafond du jour et la pause le permettent.</summary>
    public bool TryAcquire(DateTimeOffset now, out string reason)
    {
        lock (_gate)
        {
            Roll(now);
            if (now < _pausedUntil)
            {
                reason = $"en pause jusqu'à {_pausedUntil.ToLocalTime():HH:mm} (quota du fournisseur atteint)";
                return false;
            }
            if (_usedToday >= DailyLimit)
            {
                reason = $"plafond du jour atteint ({DailyLimit} avis)";
                return false;
            }
            if (now - _last < MinimumInterval)
            {
                reason = $"prochain avis possible à {(_last + MinimumInterval).ToLocalTime():HH:mm}";
                return false;
            }
            _last = now;
            _usedToday++;
            reason = "";
            return true;
        }
    }

    public void Pause(DateTimeOffset until)
    {
        lock (_gate) if (until > _pausedUntil) _pausedUntil = until;
    }

    public (string Day, int Used) Export()
    {
        lock (_gate) return (_day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), _usedToday);
    }

    public void Import(string? day, int used, DateTimeOffset now)
    {
        lock (_gate)
        {
            Roll(now);
            if (DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) && parsed == _day)
                _usedToday = Math.Max(_usedToday, Math.Max(0, used));
        }
    }

    private void Roll(DateTimeOffset now)
    {
        // Les quotas gratuits de Google repartent à minuit, heure du Pacifique : on prend le jour UTC−8 (prudent).
        var day = DateOnly.FromDateTime(now.UtcDateTime.AddHours(-8));
        if (day == _day) return;
        _day = day;
        _usedToday = 0;
    }
}

/// <summary>Erreur d'appel au modèle, avec un message en français pour l'utilisateur.</summary>
public sealed class LlmCallException : Exception
{
    public LlmCallException(string message, bool quota = false, bool badKey = false, Exception? inner = null) : base(message, inner)
    {
        Quota = quota;
        BadKey = badKey;
    }

    public bool Quota { get; }
    public bool BadKey { get; }
}

public interface ILlmBackend : IDisposable
{
    string Model { get; }
    Task<string> CompleteAsync(string system, string user, CancellationToken token);
}

/// <summary>Google Gemini (API REST generateContent, clé d'AI Studio, offre gratuite possible).</summary>
public sealed class GeminiBackend : ILlmBackend
{
    public const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta/";
    private readonly HttpClient _http;
    private readonly string _key;

    public GeminiBackend(string key, string model, HttpClient? http = null)
    {
        _key = key.Trim();
        Model = model;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
    }

    public string Model { get; }

    /// <summary>Liste les modèles de la clé qui savent répondre (generateContent).</summary>
    public static async Task<IReadOnlyList<string>> ListModelsAsync(string key, HttpClient http, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "models?pageSize=200");
        request.Headers.Add("x-goog-api-key", key.Trim());
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        ThrowForStatus(response.StatusCode, body);
        return ParseModelList(body);
    }

    public static IReadOnlyList<string> ParseModelList(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        return models.EnumerateArray()
            .Where(model => model.TryGetProperty("supportedGenerationMethods", out var methods) &&
                            methods.ValueKind == JsonValueKind.Array &&
                            methods.EnumerateArray().Any(method => method.GetString() == "generateContent"))
            .Select(model => model.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "")
            .Where(name => name.Length > 0)
            .Select(name => name.StartsWith("models/", StringComparison.Ordinal) ? name["models/".Length..] : name)
            .ToList();
    }

    /// <summary>
    /// Choisit un modèle « flash » stable (rapide, inclus dans l'offre gratuite). Évite les variantes image,
    /// audio, live, TTS et expérimentales ; prend la version la plus récente.
    /// </summary>
    public static string? PickModel(IReadOnlyList<string> models, bool preferLite = false)
    {
        static bool Excluded(string name) =>
            new[] { "image", "audio", "live", "tts", "embedding", "exp", "thinking", "native", "robotics", "computer", "learnlm", "gemma" }
                .Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
        static double Version(string name)
        {
            var parts = name.Split('-');
            return parts.Length > 1 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var version) ? version : 0;
        }
        var candidates = models
            .Where(name => name.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase) &&
                           name.Contains("flash", StringComparison.OrdinalIgnoreCase) && !Excluded(name))
            .ToList();
        if (candidates.Count == 0) return null;
        return candidates
            .OrderByDescending(name => name.Contains("lite", StringComparison.OrdinalIgnoreCase) == preferLite)
            .ThenByDescending(name => !name.Contains("preview", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(name => name.Contains("latest", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(Version)
            .ThenBy(name => name.Length)
            .First();
    }

    public async Task<string> CompleteAsync(string system, string user, CancellationToken token)
    {
        var payload = new
        {
            systemInstruction = new { parts = new[] { new { text = system } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = user } } } },
            generationConfig = new { responseMimeType = "application/json", temperature = 0.2, maxOutputTokens = 4096 }
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "models/" + Uri.EscapeDataString(Model) + ":generateContent")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-goog-api-key", _key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        ThrowForStatus(response.StatusCode, body);
        return ParseAnswer(body);
    }

    public static string ParseAnswer(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
            throw new LlmCallException("Gemini n'a rien répondu (contenu bloqué ou vide).");
        var candidate = candidates[0];
        if (!candidate.TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts))
            throw new LlmCallException("Gemini a répondu sans texte.");
        var text = string.Concat(parts.EnumerateArray()
            .Where(part => !(part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True))
            .Select(part => part.TryGetProperty("text", out var value) ? value.GetString() : ""));
        if (string.IsNullOrWhiteSpace(text)) throw new LlmCallException("Gemini a répondu sans texte.");
        return text;
    }

    private static void ThrowForStatus(HttpStatusCode status, string body)
    {
        if ((int)status is >= 200 and < 300) return;
        if (status == HttpStatusCode.TooManyRequests)
            throw new LlmCallException("Quota gratuit de Gemini atteint : l'agent analyste se met en pause.", quota: true);
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ||
            status == HttpStatusCode.BadRequest && body.Contains("API_KEY_INVALID", StringComparison.Ordinal))
            throw new LlmCallException("Clé Gemini refusée : vérifie-la sur aistudio.google.com.", badKey: true);
        throw new LlmCallException($"Gemini indisponible (erreur {(int)status}).");
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Claude d'Anthropic, par le SDK officiel C#.</summary>
public sealed class ClaudeBackend : ILlmBackend
{
    private readonly AnthropicClient _client;

    public ClaudeBackend(string key, string model)
    {
        Model = model;
        _client = new AnthropicClient { ApiKey = key.Trim() };
    }

    public string Model { get; }

    public async Task<string> CompleteAsync(string system, string user, CancellationToken token)
    {
        try
        {
            // Repli côté serveur activé : si le modèle refuse pour une raison de sécurité, un autre modèle répond.
            var parameters = new MessageCreateParams
            {
                Model = Model,
                MaxTokens = 4096,
                System = system,
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
                Messages = [new BetaUserMessageParam { Content = user }]
            };
            var response = await _client.Beta.Messages.Create(parameters, token).ConfigureAwait(false);
            if (response.StopReason == "refusal")
                throw new LlmCallException("Claude a refusé d'analyser ce marché.");
            var text = string.Concat(response.Content.Select(block => block.TryPickText(out var t) ? t.Text : ""));
            if (string.IsNullOrWhiteSpace(text)) throw new LlmCallException("Claude a répondu sans texte.");
            return text;
        }
        catch (LlmCallException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            var message = exception.Message;
            if (message.Contains("429", StringComparison.Ordinal) || message.Contains("rate", StringComparison.OrdinalIgnoreCase))
                throw new LlmCallException("Limite de Claude atteinte : l'agent analyste se met en pause.", quota: true, inner: exception);
            if (message.Contains("401", StringComparison.Ordinal) || message.Contains("authentication", StringComparison.OrdinalIgnoreCase))
                throw new LlmCallException("Clé Claude refusée : vérifie-la sur console.anthropic.com.", badKey: true, inner: exception);
            if (message.Contains("credit", StringComparison.OrdinalIgnoreCase) || message.Contains("billing", StringComparison.OrdinalIgnoreCase))
                throw new LlmCallException("Compte Claude sans crédit : ajoute du crédit ou passe à Gemini gratuit.", quota: true, inner: exception);
            throw new LlmCallException("Claude indisponible pour l'instant.", inner: exception);
        }
    }

    public void Dispose() => (_client as IDisposable)?.Dispose();
}

/// <summary>
/// Coffre de la clé : chiffrée avec DPAPI (liée à ta session Windows), jamais écrite en clair ni dans le journal.
/// </summary>
public static class LlmKeyStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TraderIA.AgentAnalyste.v1");

    public static void Save(string path, string key)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Coffre de clé disponible sous Windows seulement.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path, protectedBytes);
    }

    public static string? Load(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            var key = Encoding.UTF8.GetString(bytes);
            return string.IsNullOrWhiteSpace(key) ? null : key;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public static void Delete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Forme masquée pour l'affichage : « AIza…x7Q2 ».</summary>
    public static string Mask(string? key) =>
        string.IsNullOrWhiteSpace(key) ? "aucune" : key.Length <= 8 ? "••••" : key[..4] + "…" + key[^4..];
}

/// <summary>
/// Agent analyste IA : un modèle de langage (Gemini gratuit ou Claude) relit les données et l'avis des agents
/// de calcul, puis donne un deuxième avis argumenté. Conseil seulement, argent fictif : il ne passe aucun ordre.
/// Les requêtes passent une par une dans une file, sous le limiteur de quotas.
/// </summary>
public sealed class LlmAnalyst : IDisposable
{
    public static IReadOnlyList<(string Id, string Label)> ClaudeModels { get; } = new[]
    {
        ("claude-opus-5-5", "Claude Opus 5.5 — le plus compétent"),
        ("claude-haiku-5-5", "Claude Haiku 5.5 — très économique")
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, LlmAdvice> _advice = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>File courte : au-delà, les avis arrivaient après leur validité (45 min) avec les quotas gratuits.</summary>
    public const int MaximumQueue = 4;

    private readonly LinkedList<(string Product, Func<LlmMarketBrief?> Brief)> _queue = new();
    private readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);
    private ILlmBackend? _backend;
    private bool _busy;

    public LlmAnalyst(LlmRateLimiter limiter) => Limiter = limiter;

    public LlmRateLimiter Limiter { get; }
    public LlmProvider Provider { get; private set; } = LlmProvider.Aucun;
    public string Model => _backend?.Model ?? "";
    public bool Enabled => _backend is not null;
    public string LastStatus { get; private set; } = "Agent analyste éteint : aucune clé.";
    public DateTimeOffset? LastSuccess { get; private set; }
    public event Action<LlmAdvice>? AdviceReady;

    public void Configure(LlmProvider provider, ILlmBackend? backend)
    {
        lock (_gate)
        {
            _backend?.Dispose();
            _backend = backend;
            Provider = backend is null ? LlmProvider.Aucun : provider;
            _queue.Clear();
            _queued.Clear();
            LastStatus = backend is null ? "Agent analyste éteint : aucune clé." : $"Prêt ({backend.Model}).";
        }
    }

    public LlmAdvice? Latest(string product)
    {
        lock (_gate) return _advice.TryGetValue(product, out var advice) ? advice : null;
    }

    public IReadOnlyList<LlmAdvice> AllAdvice()
    {
        lock (_gate) return _advice.Values.OrderByDescending(advice => advice.At).ToList();
    }

    public AgentOpinion OpinionFor(string product, DateTimeOffset now)
    {
        if (!Enabled)
            return LlmAnalystPrompt.ToOpinion(null, now, "Pas de clé IA (Paramètres) : l'analyste ne vote pas.");
        var advice = Latest(product);
        return LlmAnalystPrompt.ToOpinion(advice, now, "Avis en préparation (une analyse à la fois, quotas respectés).");
    }

    /// <summary>Demande un avis. <paramref name="urgent"/> = marché affiché à l'écran, passe devant la file.</summary>
    public void Request(string product, Func<LlmMarketBrief?> brief, bool urgent, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_backend is null) return;
            if (_advice.TryGetValue(product, out var existing) && now - existing.At < LlmAnalystPrompt.Validity * 0.66) return;
            if (_queued.Contains(product))
            {
                if (!urgent) return;
                var node = _queue.First;
                while (node is not null && !node.Value.Product.Equals(product, StringComparison.OrdinalIgnoreCase)) node = node.Next;
                if (node is not null) { _queue.Remove(node); _queue.AddFirst(node.Value); }
                return;
            }
            if (_queue.Count >= MaximumQueue && !urgent) return;
            _queued.Add(product);
            if (urgent) _queue.AddFirst((product, brief)); else _queue.AddLast((product, brief));
            while (_queue.Count > MaximumQueue)
            {
                _queued.Remove(_queue.Last!.Value.Product);
                _queue.RemoveLast();
            }
        }
    }

    public int Pending
    {
        get { lock (_gate) return _queue.Count; }
    }

    /// <summary>À appeler régulièrement (minuterie) : traite au plus une demande si le limiteur l'autorise.</summary>
    public async Task PumpAsync(DateTimeOffset now, CancellationToken token)
    {
        ILlmBackend backend;
        (string Product, Func<LlmMarketBrief?> Brief) item;
        lock (_gate)
        {
            if (_busy || _backend is null || _queue.Count == 0) return;
            if (!Limiter.TryAcquire(now, out var reason))
            {
                LastStatus = $"{_queue.Count} analyse(s) en file : {reason}.";
                return;
            }
            item = _queue.First!.Value;
            _queue.RemoveFirst();
            _queued.Remove(item.Product);
            backend = _backend;
            _busy = true;
        }
        try
        {
            var brief = item.Brief();
            if (brief is null) return;
            LastStatus = $"Analyse de {brief.DisplayName} en cours…";
            var answer = await backend.CompleteAsync(LlmAnalystPrompt.System, LlmAnalystPrompt.Build(brief), token).ConfigureAwait(false);
            var advice = LlmAnalystPrompt.Parse(item.Product, answer, DateTimeOffset.UtcNow, backend.Model);
            if (advice is null)
            {
                LastStatus = "Réponse illisible du modèle : avis ignoré.";
                return;
            }
            lock (_gate) _advice[item.Product] = advice;
            LastSuccess = advice.At;
            LastStatus = $"Dernier avis : {brief.DisplayName} à {advice.At.ToLocalTime():HH:mm} ({Limiter.UsedToday}/{Limiter.DailyLimit} aujourd'hui).";
            AdviceReady?.Invoke(advice);
        }
        catch (LlmCallException exception)
        {
            LastStatus = exception.Message;
            if (exception.Quota) Limiter.Pause(DateTimeOffset.UtcNow.AddMinutes(30));
            if (exception.BadKey) Limiter.Pause(DateTimeOffset.UtcNow.AddHours(6));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            LastStatus = "Modèle injoignable pour l'instant (réseau).";
        }
        finally
        {
            lock (_gate) _busy = false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _backend?.Dispose();
            _backend = null;
        }
    }
}
