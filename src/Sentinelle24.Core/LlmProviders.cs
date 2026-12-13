using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sentinelle24.Core;

/// <summary>Fiche d'un fournisseur d'IA : nom affiché, gratuité, adresse de la clé et rythme par défaut.</summary>
public sealed record LlmProviderInfo(
    LlmProvider Provider,
    string Label,
    bool HasFreeTier,
    string KeyUrl,
    TimeSpan MinimumInterval,
    int DefaultDailyLimit,
    string CompetentLabel,
    string EconomicalLabel);

/// <summary>Catalogue des fournisseurs proposés à l'agent analyste (multi-IA).</summary>
public static class LlmProviders
{
    public static IReadOnlyList<LlmProviderInfo> All { get; } = new[]
    {
        new LlmProviderInfo(LlmProvider.Gemini, "Google Gemini — gratuit", true, "aistudio.google.com",
            TimeSpan.FromMinutes(3), 20, "Flash — le plus compétent du gratuit", "Flash-Lite — plus d'avis gratuits par jour"),
        new LlmProviderInfo(LlmProvider.Claude, "Claude (Anthropic) — payant", false, "console.anthropic.com",
            TimeSpan.FromMinutes(1), 100, "Claude Opus 5.5 — le plus compétent", "Claude Haiku 5.5 — très économique"),
        new LlmProviderInfo(LlmProvider.OpenAI, "ChatGPT (OpenAI) — payant", false, "platform.openai.com/api-keys",
            TimeSpan.FromMinutes(1), 100, "Le plus récent — le plus compétent", "Version « mini » — économique"),
        new LlmProviderInfo(LlmProvider.Mistral, "Mistral AI (français) — gratuit possible", true, "console.mistral.ai/api-keys",
            TimeSpan.FromMinutes(2), 50, "Mistral Large — le plus compétent", "Mistral Small — rapide et économique"),
        new LlmProviderInfo(LlmProvider.Groq, "Groq (Llama…) — gratuit", true, "console.groq.com/keys",
            TimeSpan.FromMinutes(1), 100, "Grand modèle — le plus compétent", "Petit modèle — le plus rapide"),
        new LlmProviderInfo(LlmProvider.DeepSeek, "DeepSeek — payant, très bon marché", false, "platform.deepseek.com/api_keys",
            TimeSpan.FromMinutes(1), 100, "DeepSeek Chat", "DeepSeek Chat"),
        new LlmProviderInfo(LlmProvider.OpenRouter, "OpenRouter (modèles gratuits) — gratuit", true, "openrouter.ai/keys",
            TimeSpan.FromMinutes(3), 20, "Plus grand modèle gratuit", "Plus petit modèle gratuit")
    };

    public static LlmProviderInfo? Get(LlmProvider provider) => All.FirstOrDefault(info => info.Provider == provider);

    public static string Name(LlmProvider provider) => provider switch
    {
        LlmProvider.Gemini => "Gemini",
        LlmProvider.Claude => "Claude",
        LlmProvider.OpenAI => "ChatGPT",
        LlmProvider.Mistral => "Mistral",
        LlmProvider.Groq => "Groq",
        LlmProvider.DeepSeek => "DeepSeek",
        LlmProvider.OpenRouter => "OpenRouter",
        _ => "aucun"
    };

    /// <summary>Vrai pour les fournisseurs servis par <see cref="OpenAiCompatibleBackend"/>.</summary>
    public static bool IsOpenAiCompatible(LlmProvider provider) =>
        provider is LlmProvider.OpenAI or LlmProvider.Mistral or LlmProvider.Groq or LlmProvider.DeepSeek or LlmProvider.OpenRouter;
}

/// <summary>
/// Fournisseurs qui parlent le format OpenAI (/models et /chat/completions) : OpenAI, Mistral, Groq, DeepSeek, OpenRouter.
/// La clé part seulement dans l'en-tête Authorization, jamais dans l'adresse ni dans le journal.
/// </summary>
public sealed class OpenAiCompatibleBackend : ILlmBackend
{
    private static readonly string[] ExcludedWords =
    {
        "embed", "audio", "realtime", "tts", "transcribe", "whisper", "image", "dall-e", "moderation", "search",
        "davinci", "babbage", "codex", "guard", "ocr", "vision", "speech", "computer", "pixtral", "codestral", "devstral"
    };

    private readonly HttpClient _http;
    private readonly string _key;

    public OpenAiCompatibleBackend(LlmProvider provider, string key, string model, HttpClient? http = null)
    {
        if (!LlmProviders.IsOpenAiCompatible(provider))
            throw new ArgumentException("Fournisseur non compatible OpenAI.", nameof(provider));
        Provider = provider;
        _key = key.Trim();
        Model = model;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
    }

    public LlmProvider Provider { get; }
    public string Model { get; }

    public static string BaseUrl(LlmProvider provider) => provider switch
    {
        LlmProvider.OpenAI => "https://api.openai.com/v1/",
        LlmProvider.Mistral => "https://api.mistral.ai/v1/",
        LlmProvider.Groq => "https://api.groq.com/openai/v1/",
        LlmProvider.DeepSeek => "https://api.deepseek.com/v1/",
        LlmProvider.OpenRouter => "https://openrouter.ai/api/v1/",
        _ => throw new ArgumentException("Fournisseur non compatible OpenAI.", nameof(provider))
    };

    /// <summary>Liste les modèles de la clé (ne consomme aucun avis).</summary>
    public static async Task<IReadOnlyList<string>> ListModelsAsync(LlmProvider provider, string key, HttpClient http, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl(provider) + "models");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        ThrowForStatus(provider, response.StatusCode);
        return ParseModelList(body);
    }

    public static IReadOnlyList<string> ParseModelList(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        return data.EnumerateArray()
            .Select(model => model.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() ?? "" : "")
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Choisit un modèle de discussion parmi ceux de la clé. <paramref name="economical"/> = petit modèle
    /// (moins cher, plus d'avis par jour). Null si aucun modèle adapté.
    /// </summary>
    public static string? PickModel(LlmProvider provider, IReadOnlyList<string> models, bool economical = false)
    {
        static bool Excluded(string id) => ExcludedWords.Any(word => id.Contains(word, StringComparison.OrdinalIgnoreCase));
        static bool Dated(string id) => Regex.IsMatch(id, @"-20\d\d-?\d\d|-\d{4}$");
        static double Size(string id)
        {
            var match = Regex.Match(id, @"(\d+(?:\.\d+)?)b\b", RegexOptions.IgnoreCase);
            return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) ? size : 0;
        }
        static double GptVersion(string id)
        {
            var match = Regex.Match(id, @"^gpt-(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
            return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var version) ? version : 0;
        }
        static bool Small(string id) => id.Contains("mini", StringComparison.OrdinalIgnoreCase) || id.Contains("nano", StringComparison.OrdinalIgnoreCase);

        var usable = models.Where(id => !Excluded(id)).ToList();
        switch (provider)
        {
            case LlmProvider.OpenAI:
            {
                var gpt = usable.Where(id => GptVersion(id) > 0 && !Dated(id) && !id.Contains("preview", StringComparison.OrdinalIgnoreCase)
                                             && !id.Contains("nano", StringComparison.OrdinalIgnoreCase)
                                             && !id.Contains("instruct", StringComparison.OrdinalIgnoreCase)
                                             && !id.Contains("chat-latest", StringComparison.OrdinalIgnoreCase)).ToList();
                var wanted = gpt.Where(id => Small(id) == economical).ToList();
                return (wanted.Count > 0 ? wanted : gpt)
                    .OrderByDescending(GptVersion).ThenBy(id => id.Length).FirstOrDefault();
            }
            case LlmProvider.Mistral:
            {
                var preferred = economical ? "mistral-small-latest" : "mistral-large-latest";
                if (usable.Contains(preferred, StringComparer.OrdinalIgnoreCase)) return preferred;
                var family = economical ? "small" : "large";
                return usable.Where(id => id.StartsWith("mistral-", StringComparison.OrdinalIgnoreCase) &&
                                          id.Contains(family, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(id => id.EndsWith("-latest", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(id => id, StringComparer.Ordinal).FirstOrDefault()
                    ?? usable.FirstOrDefault(id => id.EndsWith("-latest", StringComparison.OrdinalIgnoreCase) &&
                                                   id.StartsWith("mistral-", StringComparison.OrdinalIgnoreCase));
            }
            case LlmProvider.DeepSeek:
                return usable.FirstOrDefault(id => id.Equals("deepseek-chat", StringComparison.OrdinalIgnoreCase))
                       ?? usable.FirstOrDefault(id => id.StartsWith("deepseek", StringComparison.OrdinalIgnoreCase) &&
                                                      !id.Contains("reasoner", StringComparison.OrdinalIgnoreCase));
            case LlmProvider.Groq:
            case LlmProvider.OpenRouter:
            {
                var candidates = usable.Where(id => Size(id) > 0).ToList();
                if (provider == LlmProvider.OpenRouter)
                    candidates = candidates.Where(id => id.EndsWith(":free", StringComparison.OrdinalIgnoreCase)).ToList();
                if (candidates.Count == 0) return null;
                var ordered = economical ? candidates.OrderBy(Size) : candidates.OrderByDescending(Size);
                return ordered.ThenByDescending(id => id.Contains("versatile", StringComparison.OrdinalIgnoreCase) ||
                                                      id.Contains("instruct", StringComparison.OrdinalIgnoreCase) ||
                                                      id.Contains("instant", StringComparison.OrdinalIgnoreCase))
                    .ThenBy(id => id, StringComparer.Ordinal).First();
            }
            default:
                return null;
        }
    }

    /// <summary>Corps de la requête /chat/completions, adapté aux particularités de chaque fournisseur.</summary>
    public static string BuildRequestBody(LlmProvider provider, string model, string system, string user)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = new object[]
            {
                new Dictionary<string, string> { ["role"] = "system", ["content"] = system },
                new Dictionary<string, string> { ["role"] = "user", ["content"] = user }
            }
        };
        if (provider == LlmProvider.OpenAI)
        {
            // Les modèles de raisonnement d'OpenAI refusent « temperature » et « max_tokens ».
            body["max_completion_tokens"] = 4096;
        }
        else
        {
            body["temperature"] = 0.2;
            body["max_tokens"] = 4096;
        }
        // Le mode JSON n'est pas garanti sur tous les modèles d'OpenRouter : la consigne du prompt suffit.
        if (provider != LlmProvider.OpenRouter)
            body["response_format"] = new Dictionary<string, string> { ["type"] = "json_object" };
        return JsonSerializer.Serialize(body);
    }

    public async Task<string> CompleteAsync(string system, string user, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl(Provider) + "chat/completions")
        {
            Content = new StringContent(BuildRequestBody(Provider, Model, system, user), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (Provider == LlmProvider.OpenRouter) request.Headers.Add("X-Title", "Trader IA");
        using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        ThrowForStatus(Provider, response.StatusCode);
        return ParseAnswer(Provider, body);
    }

    public static string ParseAnswer(LlmProvider provider, string json)
    {
        var name = LlmProviders.Name(provider);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.TryGetProperty("error", out _))
            throw new LlmCallException($"{name} a renvoyé une erreur.");
        if (!document.RootElement.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
            throw new LlmCallException($"{name} n'a rien répondu.");
        var choice = choices[0];
        if (choice.TryGetProperty("finish_reason", out var finish) && finish.GetString() == "content_filter")
            throw new LlmCallException($"{name} a refusé d'analyser ce marché.");
        if (!choice.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content))
            throw new LlmCallException($"{name} a répondu sans texte.");
        var text = content.ValueKind switch
        {
            JsonValueKind.String => content.GetString(),
            // Mistral peut renvoyer une liste de morceaux de texte.
            JsonValueKind.Array => string.Concat(content.EnumerateArray()
                .Select(part => part.ValueKind == JsonValueKind.String ? part.GetString()
                    : part.TryGetProperty("text", out var value) ? value.GetString() : "")),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(text)) throw new LlmCallException($"{name} a répondu sans texte.");
        return text;
    }

    public static void ThrowForStatus(LlmProvider provider, HttpStatusCode status)
    {
        if ((int)status is >= 200 and < 300) return;
        var name = LlmProviders.Name(provider);
        var where = LlmProviders.Get(provider)?.KeyUrl ?? "le site du fournisseur";
        if (status == HttpStatusCode.TooManyRequests)
            throw new LlmCallException($"Quota de {name} atteint : l'agent analyste se met en pause.", quota: true);
        if (status == HttpStatusCode.PaymentRequired)
            throw new LlmCallException($"Compte {name} sans crédit : ajoute du crédit ou choisis un fournisseur gratuit.", quota: true);
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new LlmCallException($"Clé {name} refusée : vérifie-la sur {where}.", badKey: true);
        throw new LlmCallException($"{name} indisponible (erreur {(int)status}).");
    }

    public void Dispose() => _http.Dispose();
}
