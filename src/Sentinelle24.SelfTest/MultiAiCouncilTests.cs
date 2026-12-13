using System.Net;
using System.Net.Http;
using System.Text.Json;
using Sentinelle24.Core;

/// <summary>Autotests du conseil multi-IA (Trader AI V2). Hors connexion : les IA sont simulées.</summary>
static class MultiAiCouncilTests
{
    public static void Run(Action<bool, string> check)
    {
        var at = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
        LlmAdvice Advice(AgentStance stance, double confidence, DateTimeOffset? when = null, string risk = "") =>
            new("BTC-EUR", stance, confidence, "résumé", new[] { "raison" }, risk, when ?? at, "m");
        (LlmProvider, string, string, LlmAdvice?, string) Member(LlmProvider provider, LlmAdvice? advice) =>
            (provider, LlmProviderCatalog.Get(provider).MemberName, "m", advice, "");

        // --- Règles de vote ---
        var empty = LlmCouncilVote.Combine("BTC-EUR", Array.Empty<(LlmProvider, string, string, LlmAdvice?, string)>(), at);
        check(empty.Configured == 0 && empty.Stance == AgentStance.Neutral && LlmCouncilVote.ToOpinion(empty).Abstains,
            "Conseil multi-IA : sans IA configurée, il s'abstient");

        var lonely = LlmCouncilVote.Combine("BTC-EUR", new[]
        {
            Member(LlmProvider.Gemini, Advice(AgentStance.Buy, 0.8)), Member(LlmProvider.Groq, null), Member(LlmProvider.Mistral, null)
        }, at);
        check(!lonely.Quorum && lonely.Stance == AgentStance.Neutral && LlmCouncilVote.ToOpinion(lonely).Abstains,
            "Conseil multi-IA : une seule IA sur trois ne suffit pas (quorum de 2)");

        var single = LlmCouncilVote.Combine("BTC-EUR", new[] { Member(LlmProvider.Gemini, Advice(AgentStance.Buy, 0.7)) }, at);
        check(single.Quorum && single.Stance == AgentStance.Buy && Math.Abs(single.Strength - 0.7) < 1e-9,
            "Conseil multi-IA : avec une seule IA configurée, son avis passe tel quel (comme l'ancien analyste)");

        var majority = LlmCouncilVote.Combine("BTC-EUR", new[]
        {
            Member(LlmProvider.Gemini, Advice(AgentStance.Buy, 0.8)), Member(LlmProvider.Mistral, Advice(AgentStance.Buy, 0.6)),
            Member(LlmProvider.Groq, Advice(AgentStance.Neutral, 0.5)), Member(LlmProvider.Ollama, null)
        }, at);
        check(majority.Stance == AgentStance.Buy && majority.Responded == 3 && Math.Abs(majority.Strength - 0.7 * 2 / 3) < 1e-9 &&
              Math.Abs(majority.Agreement - 2 / 3.0) < 1e-9,
            "Conseil multi-IA : 2 IA sur 3 pour l'achat donnent un achat, de force réduite par les abstentions");

        var split = LlmCouncilVote.Combine("BTC-EUR", new[]
        {
            Member(LlmProvider.Gemini, Advice(AgentStance.Buy, 0.9)), Member(LlmProvider.Mistral, Advice(AgentStance.Buy, 0.8)),
            Member(LlmProvider.Groq, Advice(AgentStance.Sell, 0.5))
        }, at);
        check(split.Disagreement && split.Stance == AgentStance.Neutral && LlmCouncilVote.ToOpinion(split).Strength == 0,
            "Conseil multi-IA : achat contre vente = désaccord, le conseil attend");

        var tie = LlmCouncilVote.Combine("BTC-EUR", new[]
        {
            Member(LlmProvider.Gemini, Advice(AgentStance.Sell, 0.9)), Member(LlmProvider.Mistral, Advice(AgentStance.Neutral, 0.9))
        }, at);
        check(tie.Stance == AgentStance.Neutral && !tie.Disagreement, "Conseil multi-IA : sans majorité stricte, le conseil attend");

        var timid = LlmCouncilVote.Combine("BTC-EUR", new[]
        {
            Member(LlmProvider.Gemini, Advice(AgentStance.Buy, 0.35)), Member(LlmProvider.Mistral, Advice(AgentStance.Buy, 0.3))
        }, at);
        check(timid.Stance == AgentStance.Neutral, "Conseil multi-IA : des achats sous 40 % de confiance comptent comme « attendre »");

        var stale = LlmCouncilVote.Combine("BTC-EUR", new[]
        {
            Member(LlmProvider.Gemini, Advice(AgentStance.Buy, 0.9, at.AddHours(-2))), Member(LlmProvider.Mistral, Advice(AgentStance.Buy, 0.9))
        }, at);
        check(!stale.Quorum && stale.Responded == 1, "Conseil multi-IA : un avis trop ancien ne compte pas");

        var withRisk = LlmCouncilVote.Combine("BTC-EUR", new[]
        {
            Member(LlmProvider.Gemini, Advice(AgentStance.Sell, 0.8, risk: "rebond possible")), Member(LlmProvider.Groq, Advice(AgentStance.Sell, 0.6))
        }, at);
        var voice = LlmCouncilVote.ToOpinion(withRisk);
        check(voice.Agent == LlmAnalystPrompt.AgentName && voice.Stance == AgentStance.Sell && voice.Reason.Contains("rebond possible"),
            "Conseil multi-IA : une seule voix au conseil des agents, avec les risques cités");

        // --- Catalogue et clients ---
        check(LlmProviderCatalog.All.Where(info => info.Free).Select(info => info.Provider).OrderBy(p => p)
                  .SequenceEqual(new[] { LlmProvider.Gemini, LlmProvider.Mistral, LlmProvider.Groq, LlmProvider.Ollama, LlmProvider.OpenRouter }.OrderBy(p => p)) &&
              !LlmProviderCatalog.Get(LlmProvider.Ollama).NeedsKey && LlmProviderCatalog.Get(LlmProvider.OpenRouter).NeedsKey,
            "Conseil multi-IA : Gemini, Mistral, Groq, OpenRouter et Ollama sont gratuits ; Ollama sans clé");

        // --- OpenRouter : uniquement des modèles gratuits ---
        var openRouterInfo = LlmProviderCatalog.Get(LlmProvider.OpenRouter);
        check(LlmProviderCatalog.IsFreeOpenRouterModel(openRouterInfo.DefaultModel) &&
              openRouterInfo.SuggestedModels.All(LlmProviderCatalog.IsFreeOpenRouterModel) &&
              !LlmProviderCatalog.IsFreeOpenRouterModel("openai/gpt-4o") && !LlmProviderCatalog.IsFreeOpenRouterModel(""),
            "OpenRouter : seuls les modèles « :free » sont proposés");
        var paidRefused = false;
        try { LlmProviderCatalog.CreateBackend(LlmProvider.OpenRouter, "sk-or-test", "openai/gpt-4o").Dispose(); }
        catch (ArgumentException) { paidRefused = true; }
        check(paidRefused, "OpenRouter : un modèle payant est refusé");
        var plainPayload = JsonSerializer.Serialize(OpenAiCompatibleBackend.BuildPayload("m:free", "sys", "user", jsonMode: false));
        check(!plainPayload.Contains("response_format") && plainPayload.Contains("\"system\""),
            "OpenRouter : pas de « response_format » (refusé par beaucoup de modèles gratuits)");
        var fixedOpenRouter = LlmCouncilStore.Normalize(new LlmCouncilFileState(LlmCouncilStore.CurrentVersion,
            new[] { new LlmCouncilMemberSettings("OpenRouter", true, "openai/gpt-4o", 40, default, 0) }));
        check(fixedOpenRouter.For(LlmProvider.OpenRouter).Model == openRouterInfo.DefaultModel,
            "OpenRouter : un modèle payant enregistré est remplacé par le modèle gratuit");
        var keyHandler = new CouncilStubHandler(HttpStatusCode.Unauthorized, "{}");
        using (var openRouter = new OpenAiCompatibleBackend("OpenRouter", LlmProviderCatalog.OpenRouterBaseUrl, "sk-or-bad", "m:free",
                   new HttpClient(keyHandler), jsonMode: false))
        {
            var refusedKey = false;
            try { openRouter.CheckKeyAsync(CancellationToken.None).GetAwaiter().GetResult(); }
            catch (LlmCallException exception) { refusedKey = exception.BadKey; }
            check(refusedKey && keyHandler.LastUrl == "https://openrouter.ai/api/v1/key" && keyHandler.LastAuthorization == "Bearer sk-or-bad",
                "OpenRouter : clé vérifiée sur /key sans consommer d'avis ; clé refusée reconnue");
        }

        var payload = JsonSerializer.Serialize(OpenAiCompatibleBackend.BuildPayload("mistral-small-latest", "sys", "user"));
        check(payload.Contains("\"json_object\"") && payload.Contains("\"system\"") && payload.Contains("mistral-small-latest"),
            "Mistral/Groq : réponse JSON demandée avec consigne système");
        check(OpenAiCompatibleBackend.ParseAnswer("Groq", "{\"choices\":[{\"message\":{\"content\":\"{\\\"avis\\\":\\\"ATTENDRE\\\"}\"}}]}") ==
              "{\"avis\":\"ATTENDRE\"}", "Mistral/Groq : lit le texte de la réponse");
        check(OpenAiCompatibleBackend.ParseModelList("{\"data\":[{\"id\":\"b\"},{\"id\":\"a\"}]}").SequenceEqual(new[] { "a", "b" }),
            "Mistral/Groq : liste les modèles de la clé");

        var quotaHandler = new CouncilStubHandler(HttpStatusCode.TooManyRequests, "{}");
        using (var groq = new OpenAiCompatibleBackend("Groq", LlmProviderCatalog.GroqBaseUrl, "gsk_test", "m", new HttpClient(quotaHandler)))
        {
            var quota = false;
            try { groq.CompleteAsync("s", "u", CancellationToken.None).GetAwaiter().GetResult(); }
            catch (LlmCallException exception) { quota = exception.Quota; }
            check(quota && quotaHandler.LastAuthorization == "Bearer gsk_test" && quotaHandler.LastUrl.EndsWith("/openai/v1/chat/completions"),
                "Groq : clé envoyée en Bearer sur chat/completions ; erreur 429 = quota (pause)");
        }
        var badKey = false;
        try { OpenAiCompatibleBackend.ThrowForStatus("Mistral", HttpStatusCode.Unauthorized); }
        catch (LlmCallException exception) { badKey = exception.BadKey; }
        check(badKey, "Mistral : clé refusée reconnue");
        var refusedHttp = false;
        try { _ = new OpenAiCompatibleBackend("X", "http://api.example.com/v1/", "k", "m"); }
        catch (ArgumentException) { refusedHttp = true; }
        check(refusedHttp, "Mistral/Groq : une adresse non chiffrée (http) est refusée pour ne pas exposer la clé");

        var remoteRefused = false;
        try { OllamaBackend.NormalizeUrl("http://192.168.1.20:11434"); }
        catch (ArgumentException) { remoteRefused = true; }
        check(remoteRefused && OllamaBackend.NormalizeUrl(null) == "http://localhost:11434/" &&
              OllamaBackend.NormalizeUrl("http://127.0.0.1:11434") == "http://127.0.0.1:11434/",
            "Ollama : seule une adresse locale (ce PC) est acceptée");
        var ollamaPayload = JsonSerializer.Serialize(OllamaBackend.BuildPayload("llama3.1:8b", "sys", "user"));
        check(ollamaPayload.Contains("\"stream\":false") && ollamaPayload.Contains("\"format\":\"json\""),
            "Ollama : réponse complète en JSON demandée");
        check(OllamaBackend.ParseAnswer("{\"message\":{\"role\":\"assistant\",\"content\":\"{}\"}}") == "{}" &&
              OllamaBackend.ParseModelList("{\"models\":[{\"name\":\"qwen2.5:7b\"},{\"name\":\"llama3.1:8b\"}]}")
                  .SequenceEqual(new[] { "llama3.1:8b", "qwen2.5:7b" }),
            "Ollama : lit la réponse et les modèles téléchargés");
        var missingModel = new CouncilStubHandler(HttpStatusCode.NotFound, "{\"error\":\"model not found\"}");
        using (var ollama = new OllamaBackend("absent:1b", null, new HttpClient(missingModel)))
        {
            var message = "";
            try { ollama.CompleteAsync("s", "u", CancellationToken.None).GetAwaiter().GetResult(); }
            catch (LlmCallException exception) { message = exception.Message; }
            check(message.Contains("ollama pull absent:1b") && missingModel.LastUrl.EndsWith("/api/chat"),
                "Ollama : un modèle absent explique la commande à lancer");
        }

        // --- Conseil complet avec des IA simulées ---
        using var council = new LlmCouncil();
        council.Configure(LlmProvider.Gemini, new CannedBackend("g", "{\"avis\":\"ACHAT\",\"confiance\":80,\"resume\":\"hausse\",\"raisons\":[\"a\"],\"risque\":\"r\"}"),
            TimeSpan.Zero, 10);
        council.Configure(LlmProvider.Mistral, new CannedBackend("mi", "{\"avis\":\"ACHAT\",\"confiance\":60,\"resume\":\"ok\",\"raisons\":[\"b\"],\"risque\":\"\"}"),
            TimeSpan.Zero, 10);
        council.Configure(LlmProvider.Groq, new CannedBackend("gr", null, new LlmCallException("quota", quota: true)), TimeSpan.Zero, 10);
        var received = 0;
        council.AdviceReady += (_, _) => Interlocked.Increment(ref received);
        var brief = new LlmMarketBrief("BTC-EUR", "Bitcoin", "crypto", 100, 0.01, Enumerable.Range(0, 30).Select(i => 100.0 + i).ToList(),
            null, Array.Empty<AgentOpinion>(), Array.Empty<string>(), true, 0.013);
        var now = DateTimeOffset.UtcNow;
        council.Request("BTC-EUR", () => brief, urgent: true, now);
        council.PumpAsync(now, CancellationToken.None).GetAwaiter().GetResult();
        var verdict = council.Verdict("BTC-EUR", DateTimeOffset.UtcNow);
        check(verdict.Configured == 3 && verdict.Responded == 2 && verdict.Stance == AgentStance.Buy && received == 2,
            "Conseil multi-IA : 3 IA interrogées en parallèle, une en panne de quota, les 2 autres votent achat");
        check(council.Member(LlmProvider.Groq)!.Limiter.PausedUntil > DateTimeOffset.UtcNow,
            "Conseil multi-IA : l'IA à court de quota est mise en pause sans bloquer les autres");
        var members = council.MemberOpinions("BTC-EUR", DateTimeOffset.UtcNow);
        check(members.Count == 3 && members.Any(o => o.Agent == "IA Gemini" && o.Stance == AgentStance.Buy) &&
              members.Single(o => o.Agent == "IA Groq").Abstains,
            "Conseil multi-IA : chaque IA a son avis nommé pour l'affichage détaillé");
        council.Configure(LlmProvider.Groq, null);
        check(council.Providers.Count == 2 && council.OpinionFor("BTC-EUR", DateTimeOffset.UtcNow).Stance == AgentStance.Buy,
            "Conseil multi-IA : retirer une IA ne perd pas les avis des autres");
    }
}

sealed class CannedBackend : ILlmBackend
{
    private readonly string? _answer;
    private readonly Exception? _error;
    public CannedBackend(string model, string? answer, Exception? error = null) { Model = model; _answer = answer; _error = error; }
    public string Model { get; }
    public Task<string> CompleteAsync(string system, string user, CancellationToken token) =>
        _error is not null ? Task.FromException<string>(_error) : Task.FromResult(_answer!);
    public void Dispose() { }
}

sealed class CouncilStubHandler : HttpMessageHandler
{
    private readonly HttpStatusCode _status;
    private readonly string _body;
    public CouncilStubHandler(HttpStatusCode status, string body) { _status = status; _body = body; }
    public string LastAuthorization { get; private set; } = string.Empty;
    public string LastUrl { get; private set; } = string.Empty;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastAuthorization = request.Headers.Authorization?.ToString() ?? string.Empty;
        LastUrl = request.RequestUri?.ToString() ?? string.Empty;
        return Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent(_body) });
    }
}
