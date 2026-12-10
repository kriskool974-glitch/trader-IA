using System.Text;

namespace Sentinelle24.App;

internal static class AppLog
{
    private const long MaximumLogSize = 1_000_000;
    private static readonly object Sync = new();

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GoldenEye24",
        "logs",
        "goldeneye24.log");

    public static void Write(Exception exception, string context)
    {
        try
        {
            lock (Sync)
            {
                var path = LogPath;
                var directory = Path.GetDirectoryName(path)!;
                Directory.CreateDirectory(directory);
                if (File.Exists(path) && new FileInfo(path).Length > MaximumLogSize)
                    File.Move(path, path + ".old", true);

                var text = new StringBuilder()
                    .AppendLine($"[{DateTimeOffset.Now:O}] {context}")
                    .AppendLine(exception.ToString())
                    .AppendLine(new string('-', 72))
                    .ToString();
                File.AppendAllText(path, text, Encoding.UTF8);
            }
        }
        catch
        {
            // Un journal ne doit jamais provoquer une seconde panne.
        }
    }
}
