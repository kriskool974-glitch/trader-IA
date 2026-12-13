namespace Sentinelle24.App;

/// <summary>
/// Dossier de données de Trader IA (%LOCALAPPDATA%\TraderIA) : comptes fictifs, réglages,
/// apprentissage, journaux. TRADERIA_DATA_DIR le remplace (autotests, essais).
/// Au premier lancement, les fichiers de l'ancien dossier GoldenEye24 sont copiés (jamais déplacés).
/// </summary>
internal static class AppPaths
{
    /// <summary>Nom affiché (V2). L'exécutable reste TraderIA.exe et le dossier de données reste TraderIA.</summary>
    public const string ProductName = "Trader AI V2 multi AI";

    public static string DataRoot
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable("TRADERIA_DATA_DIR");
            return string.IsNullOrWhiteSpace(overridden)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TraderIA")
                : overridden;
        }
    }

    public static string LegacyRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GoldenEye24");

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
