namespace Sentinelle24.App;

/// <summary>
/// Dossier de données de Trader IA (%LOCALAPPDATA%\TraderIA) : comptes fictifs, réglages,
/// apprentissage, journaux. TRADERIA_DATA_DIR le remplace (autotests, essais).
/// Au premier lancement, les fichiers de l'ancien dossier GoldenEye24 sont copiés (jamais déplacés).
/// </summary>
internal static class AppPaths
{
#if NEWUI
    // Trader IA 3 : deuxième appli, ses propres données ; Trader IA n'est jamais modifié.
    public const string ProductName = "Trader IA 3";
    private const string DataFolderName = "TraderIA3";
#else
    public const string ProductName = "Trader IA";
    private const string DataFolderName = "TraderIA";
#endif

    public static string DataRoot
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable("TRADERIA_DATA_DIR");
            return string.IsNullOrWhiteSpace(overridden)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName)
                : overridden;
        }
    }

    public static string LegacyRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GoldenEye24");

#if NEWUI
    /// <summary>Dossier de Trader IA (2.x), lu une seule fois au premier lancement de Trader IA 3.</summary>
    public static string TraderIARoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TraderIA");

    /// <summary>
    /// Premier lancement de Trader IA 3 : copie unique des réglages et comptes fictifs (*.json) de Trader IA.
    /// La clé de l'analyste (analyste.key) n'est jamais copiée. Ensuite chaque appli garde ses données.
    /// </summary>
    public static void MigrateFromTraderIA()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRADERIA_DATA_DIR"))) return;
            if (Directory.Exists(DataRoot) || !Directory.Exists(TraderIARoot)) return;
            Directory.CreateDirectory(DataRoot);
            foreach (var file in Directory.GetFiles(TraderIARoot, "*.json"))
                File.Copy(file, Path.Combine(DataRoot, Path.GetFileName(file)), false);
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Reprise des données de Trader IA");
        }
    }
#endif

    /// <summary>Copie unique des états de GoldenEye24 vers Trader IA, si Trader IA n'a encore rien.</summary>
    public static void MigrateFromGoldenEye24()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRADERIA_DATA_DIR"))) return;
            if (Directory.Exists(DataRoot) || !Directory.Exists(LegacyRoot)) return;
            Directory.CreateDirectory(DataRoot);
            foreach (var file in Directory.GetFiles(LegacyRoot, "*.json"))
                File.Copy(file, Path.Combine(DataRoot, Path.GetFileName(file)), false);
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Reprise des données GoldenEye24");
        }
    }
}
