using Sentinelle24.Core;

/// <summary>
/// Autotests de la sauvegarde du conseil multi-IA (conseil-ia-v2.json) et de la reprise de l'ancien
/// réglage de l'agent analyste (analyste-v1.json + analyste.key). Dossier temporaire, aucune vraie clé.
/// </summary>
static class CouncilStoreTests
{
    public static void Run(Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "traderia-conseil-" + Guid.NewGuid().ToString("N"));
        try
        {
            RunIn(root, check);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static void RunIn(string root, Action<bool, string> check)
    {
        // --- Sans aucun fichier : état par défaut, rien d'activé ---
        var fresh = Path.Combine(root, "vide");
        var empty = LlmCouncilStore.LoadOrMigrate(fresh);
        check(empty.Members.Count == LlmProviderCatalog.All.Count && empty.Members.All(member => !member.Enabled) &&
              !File.Exists(LlmCouncilStore.StatePath(fresh)),
            "Conseil multi-IA (sauvegarde) : sans ancien réglage, toutes les IA sont éteintes et rien n'est écrit");

        // --- Reprise de l'ancien réglage Gemini ---
        var legacy = Path.Combine(root, "v1");
        Directory.CreateDirectory(legacy);
        var today = DateTimeOffset.UtcNow.AddHours(-8).ToString("yyyy-MM-dd");
        File.WriteAllText(LlmCouncilStore.LegacyStatePath(legacy),
            $"{{\"Provider\":\"Gemini\",\"Model\":\"gemini-2.5-flash-lite\",\"DailyLimit\":15,\"PreferLite\":true,\"UsageDay\":\"{today}\",\"Used\":7}}");
        var fakeEncryptedKey = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        File.WriteAllBytes(LlmCouncilStore.LegacyKeyPath(legacy), fakeEncryptedKey);

        var migrated = LlmCouncilStore.LoadOrMigrate(legacy);
        var gemini = migrated.For(LlmProvider.Gemini);
        check(migrated.MigratedFromV1 && gemini.Enabled && gemini.Model == "gemini-2.5-flash-lite" && gemini.DailyLimit == 15 &&
              gemini.UsageDay == today && gemini.Used == 7,
            "Conseil multi-IA (reprise) : l'ancien analyste Gemini devient le premier membre (modèle, limite, usage du jour)");
        check(migrated.Members.Count(member => member.Enabled) == 1,
            "Conseil multi-IA (reprise) : seules les IA déjà réglées sont activées");
        var newKey = LlmCouncilStore.KeyPath(legacy, LlmProvider.Gemini);
        check(Path.GetFileName(newKey) == "ia-gemini.key" && File.Exists(newKey) && File.ReadAllBytes(newKey).SequenceEqual(fakeEncryptedKey),
            "Conseil multi-IA (reprise) : la clé chiffrée est copiée telle quelle vers ia-gemini.key");
        check(File.Exists(LlmCouncilStore.LegacyStatePath(legacy)) && File.Exists(LlmCouncilStore.LegacyKeyPath(legacy)) &&
              File.Exists(LlmCouncilStore.StatePath(legacy)),
            "Conseil multi-IA (reprise) : les anciens fichiers restent en place et conseil-ia-v2.json est créé");

        // La reprise ne se refait pas : le fichier V2 est prioritaire, même si l'ancien change.
        File.WriteAllText(LlmCouncilStore.LegacyStatePath(legacy), "{\"Provider\":\"Claude\",\"Model\":\"claude-haiku-5-5\",\"DailyLimit\":3}");
        var again = LlmCouncilStore.LoadOrMigrate(legacy);
        check(again.For(LlmProvider.Gemini).Enabled && !again.For(LlmProvider.Claude).Enabled,
            "Conseil multi-IA (reprise) : faite une seule fois, le réglage V2 est ensuite prioritaire");

        // Ancien réglage Claude, sans modèle : modèle par défaut du catalogue.
        var claude = LlmCouncilStore.FromLegacy("{\"Provider\":\"Claude\",\"DailyLimit\":0}");
        check(claude is not null && claude.For(LlmProvider.Claude).Enabled &&
              claude.For(LlmProvider.Claude).Model == LlmProviderCatalog.Get(LlmProvider.Claude).DefaultModel &&
              claude.For(LlmProvider.Claude).DailyLimit == LlmProviderCatalog.Get(LlmProvider.Claude).DefaultDailyLimit,
            "Conseil multi-IA (reprise) : un ancien réglage Claude incomplet reçoit le modèle et la limite par défaut");
        var off = LlmCouncilStore.FromLegacy("{\"Provider\":\"Aucun\"}");
        check(off is not null && off.Members.All(member => !member.Enabled),
            "Conseil multi-IA (reprise) : un ancien analyste éteint ne réveille aucune IA");
        check(LlmCouncilStore.FromLegacy("pas du json") is null, "Conseil multi-IA (reprise) : un ancien fichier illisible est ignoré");

        // --- Sauvegarde puis lecture ---
        var saved = Path.Combine(root, "v2");
        var state = LlmCouncilStore.Default()
            .With(new LlmCouncilMemberSettings("Mistral", true, "open-mistral-nemo", 40, today, 12))
            .With(new LlmCouncilMemberSettings("Ollama", true, "qwen2.5:7b", 500, today, 3, "http://127.0.0.1:11434"));
        LlmCouncilStore.Save(saved, state);
        var read = LlmCouncilStore.LoadOrMigrate(saved);
        var mistral = read.For(LlmProvider.Mistral);
        var ollama = read.For(LlmProvider.Ollama);
        check(mistral.Enabled && mistral.Model == "open-mistral-nemo" && mistral.DailyLimit == 40 && mistral.Used == 12 && mistral.UsageDay == today,
            "Conseil multi-IA (sauvegarde) : modèle, limite et usage du jour de chaque IA sont relus à l'identique");
        check(ollama.Enabled && ollama.Model == "qwen2.5:7b" && ollama.OllamaUrl == "http://127.0.0.1:11434/",
            "Conseil multi-IA (sauvegarde) : l'adresse locale d'Ollama est conservée");
        check(read.Members.Select(member => member.Provider).SequenceEqual(LlmProviderCatalog.All.Select(info => info.Provider.ToString())),
            "Conseil multi-IA (sauvegarde) : une ligne par IA du catalogue, dans l'ordre");
        var text = File.ReadAllText(LlmCouncilStore.StatePath(saved));
        check(!text.Contains("key", StringComparison.OrdinalIgnoreCase) && !text.Contains("clé", StringComparison.OrdinalIgnoreCase),
            "Conseil multi-IA (sauvegarde) : aucune clé dans conseil-ia-v2.json");

        // Valeurs abîmées : corrigées à la lecture.
        var fixedUp = LlmCouncilStore.Parse(
            "{\"Version\":2,\"Members\":[{\"Provider\":\"Groq\",\"Enabled\":true,\"Model\":\"\",\"DailyLimit\":-4,\"Used\":-2}," +
            "{\"Provider\":\"Ollama\",\"Enabled\":true,\"Model\":\"llama3.1:8b\",\"DailyLimit\":10,\"OllamaUrl\":\"http://exemple.com:11434\"}]}");
        check(fixedUp is not null && fixedUp.For(LlmProvider.Groq).Model == LlmProviderCatalog.Get(LlmProvider.Groq).DefaultModel &&
              fixedUp.For(LlmProvider.Groq).DailyLimit == LlmProviderCatalog.Get(LlmProvider.Groq).DefaultDailyLimit &&
              fixedUp.For(LlmProvider.Groq).Used == 0 && fixedUp.For(LlmProvider.Ollama).OllamaUrl == LlmProviderCatalog.OllamaDefaultUrl,
            "Conseil multi-IA (sauvegarde) : valeurs invalides corrigées, Ollama ramené sur ce PC (localhost)");

        // Fichier V2 abîmé : mis de côté, l'ancien réglage est repris à la place.
        var broken = Path.Combine(root, "abime");
        Directory.CreateDirectory(broken);
        File.WriteAllText(LlmCouncilStore.StatePath(broken), "{ abîmé");
        File.WriteAllText(LlmCouncilStore.LegacyStatePath(broken), "{\"Provider\":\"Gemini\",\"Model\":\"gemini-2.5-flash\",\"DailyLimit\":20}");
        var recovered = LlmCouncilStore.LoadOrMigrate(broken);
        check(recovered.For(LlmProvider.Gemini).Enabled && File.Exists(LlmCouncilStore.StatePath(broken) + ".illisible"),
            "Conseil multi-IA (sauvegarde) : un fichier abîmé est mis de côté et l'ancien réglage repris");

        // Le limiteur reprend l'usage du jour enregistré.
        var limiter = new LlmRateLimiter(TimeSpan.Zero, mistral.DailyLimit);
        limiter.Import(mistral.UsageDay, mistral.Used, DateTimeOffset.UtcNow);
        check(limiter.UsedToday == 12, "Conseil multi-IA (sauvegarde) : l'usage du jour relu est rendu au limiteur");
    }
}
