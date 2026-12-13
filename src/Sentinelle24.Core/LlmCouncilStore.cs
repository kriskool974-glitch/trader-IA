using System.Text.Json;

namespace Sentinelle24.Core;

/// <summary>Réglage enregistré d'une IA du conseil (jamais la clé : elle est dans son propre fichier chiffré).</summary>
public sealed record LlmCouncilMemberSettings(
    string Provider,
    bool Enabled,
    string? Model,
    int DailyLimit,
    string? UsageDay,
    int Used,
    string? OllamaUrl = null);

/// <summary>Contenu du fichier « conseil-ia-v2.json ».</summary>
public sealed record LlmCouncilFileState(int Version, IReadOnlyList<LlmCouncilMemberSettings> Members, bool MigratedFromV1 = false)
{
    public LlmCouncilMemberSettings For(LlmProvider provider) =>
        Members.FirstOrDefault(member => member.Provider == provider.ToString()) ?? LlmCouncilStore.DefaultMember(provider);

    public LlmCouncilFileState With(LlmCouncilMemberSettings member) =>
        this with { Members = Members.Where(item => item.Provider != member.Provider).Append(member).OrderBy(Order).ToList() };

    private static int Order(LlmCouncilMemberSettings member) =>
        Enum.TryParse<LlmProvider>(member.Provider, out var provider) ? LlmProviderCatalog.All.ToList().FindIndex(info => info.Provider == provider) : 99;
}

/// <summary>
/// Sauvegarde et lecture de l'état du conseil multi-IA, et reprise automatique de l'ancien réglage
/// de l'agent analyste (analyste-v1.json + analyste.key) pour ne rien perdre lors du passage à la V2.
/// Les clés restent chiffrées (DPAPI) : la reprise copie le fichier chiffré tel quel, sans jamais le lire en clair.
/// </summary>
public static class LlmCouncilStore
{
    public const int CurrentVersion = 2;
    public const string StateFileName = "conseil-ia-v2.json";
    public const string LegacyStateFileName = "analyste-v1.json";
    public const string LegacyKeyFileName = "analyste.key";

    private sealed record LegacyAnalystState(string? Provider, string? Model, int DailyLimit, bool PreferLite, string? UsageDay, int Used);

    public static string StatePath(string dataRoot) => Path.Combine(dataRoot, StateFileName);
    public static string LegacyStatePath(string dataRoot) => Path.Combine(dataRoot, LegacyStateFileName);
    public static string LegacyKeyPath(string dataRoot) => Path.Combine(dataRoot, LegacyKeyFileName);

    /// <summary>Fichier de clé chiffrée d'une IA : « ia-gemini.key », « ia-mistral.key »…</summary>
    public static string KeyPath(string dataRoot, LlmProvider provider) =>
        Path.Combine(dataRoot, $"ia-{provider.ToString().ToLowerInvariant()}.key");

    public static LlmCouncilMemberSettings DefaultMember(LlmProvider provider)
    {
        var info = LlmProviderCatalog.Get(provider);
        return new LlmCouncilMemberSettings(provider.ToString(), false, info.DefaultModel, info.DefaultDailyLimit, null, 0,
            provider == LlmProvider.Ollama ? LlmProviderCatalog.OllamaDefaultUrl : null);
    }

    public static LlmCouncilFileState Default() =>
        new(CurrentVersion, LlmProviderCatalog.All.Select(info => DefaultMember(info.Provider)).ToList());

    /// <summary>Complète et nettoie un état lu : une ligne par IA du catalogue, limites et modèles valides.</summary>
    public static LlmCouncilFileState Normalize(LlmCouncilFileState? state)
    {
        var members = new List<LlmCouncilMemberSettings>();
        foreach (var info in LlmProviderCatalog.All)
        {
            var saved = state?.Members?.FirstOrDefault(member =>
                member is not null && string.Equals(member.Provider, info.Provider.ToString(), StringComparison.OrdinalIgnoreCase));
            if (saved is null)
            {
                members.Add(DefaultMember(info.Provider));
                continue;
            }
            string? url = null;
            if (info.Provider == LlmProvider.Ollama)
            {
                try { url = OllamaBackend.NormalizeUrl(saved.OllamaUrl); }
                catch (ArgumentException) { url = LlmProviderCatalog.OllamaDefaultUrl; }
            }
            var model = string.IsNullOrWhiteSpace(saved.Model) ? info.DefaultModel : saved.Model.Trim();
            // OpenRouter : jamais de modèle payant, même si le fichier a été modifié à la main.
            if (info.Provider == LlmProvider.OpenRouter && !LlmProviderCatalog.IsFreeOpenRouterModel(model)) model = info.DefaultModel;
            members.Add(new LlmCouncilMemberSettings(
                info.Provider.ToString(),
                saved.Enabled,
                model,
                Math.Clamp(saved.DailyLimit <= 0 ? info.DefaultDailyLimit : saved.DailyLimit, 1, 5_000),
                saved.UsageDay,
                Math.Max(0, saved.Used),
                url));
        }
        return new LlmCouncilFileState(CurrentVersion, members, state?.MigratedFromV1 ?? false);
    }

    /// <summary>
    /// Convertit l'ancien réglage (un seul analyste, Gemini ou Claude) en état du conseil : l'ancienne IA devient
    /// le premier membre, avec son modèle, sa limite et l'usage du jour. Renvoie null si le texte est illisible.
    /// </summary>
    public static LlmCouncilFileState? FromLegacy(string legacyJson)
    {
        LegacyAnalystState? legacy;
        try
        {
            legacy = JsonSerializer.Deserialize<LegacyAnalystState>(legacyJson, JsonFiles.Compact);
        }
        catch (JsonException)
        {
            return null;
        }
        if (legacy is null) return null;
        var state = Default() with { MigratedFromV1 = true };
        if (!Enum.TryParse<LlmProvider>(legacy.Provider, out var provider) || provider == LlmProvider.Aucun) return state;
        var info = LlmProviderCatalog.Get(provider);
        var model = string.IsNullOrWhiteSpace(legacy.Model)
            ? provider == LlmProvider.Gemini && legacy.PreferLite ? "gemini-2.5-flash-lite" : info.DefaultModel
            : legacy.Model.Trim();
        return Normalize(state.With(new LlmCouncilMemberSettings(provider.ToString(), true, model,
            legacy.DailyLimit <= 0 ? info.DefaultDailyLimit : legacy.DailyLimit, legacy.UsageDay, legacy.Used)) with { MigratedFromV1 = true });
    }

    public static LlmCouncilFileState? Parse(string json)
    {
        try
        {
            var state = JsonSerializer.Deserialize<LlmCouncilFileState>(json, JsonFiles.Compact);
            return state is null ? null : Normalize(state);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Serialize(LlmCouncilFileState state) => JsonSerializer.Serialize(Normalize(state), JsonFiles.Indented);

    /// <summary>Écrit l'état (fichier temporaire puis remplacement, pour ne jamais laisser un fichier à moitié écrit).</summary>
    public static void Save(string dataRoot, LlmCouncilFileState state)
    {
        Directory.CreateDirectory(dataRoot);
        var path = StatePath(dataRoot);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, Serialize(state));
        File.Move(temporary, path, true);
    }

    /// <summary>
    /// Lit l'état du conseil. Au premier lancement de la V2, reprend l'ancien réglage : l'état est converti,
    /// la clé chiffrée « analyste.key » est copiée vers « ia-&lt;fournisseur&gt;.key », puis l'état V2 est enregistré.
    /// Les anciens fichiers ne sont ni modifiés ni supprimés.
    /// </summary>
    public static LlmCouncilFileState LoadOrMigrate(string dataRoot)
    {
        var path = StatePath(dataRoot);
        if (File.Exists(path))
        {
            var parsed = Parse(File.ReadAllText(path));
            if (parsed is not null) return parsed;
            // Fichier abîmé : on le garde de côté plutôt que de l'écraser sans trace.
            File.Copy(path, path + ".illisible", true);
        }
        var legacyPath = LegacyStatePath(dataRoot);
        if (!File.Exists(legacyPath)) return Default();
        var migrated = FromLegacy(File.ReadAllText(legacyPath)) ?? Default();
        var first = migrated.Members.FirstOrDefault(member => member.Enabled);
        if (first is not null && Enum.TryParse<LlmProvider>(first.Provider, out var provider) && LlmProviderCatalog.Get(provider).NeedsKey)
        {
            var legacyKey = LegacyKeyPath(dataRoot);
            var newKey = KeyPath(dataRoot, provider);
            if (File.Exists(legacyKey) && !File.Exists(newKey)) File.Copy(legacyKey, newKey);
        }
        Save(dataRoot, migrated);
        return migrated;
    }
}
