namespace Sentinelle24.App;

internal static class Program
{
    private const string MutexName = @"Local\GoldenEye24_Assistant_Secure";
    private const string LegacyMutexName = @"Local\Sentinelle24_Assistant_Secure";

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length >= 2 && args[0].Equals("--captures", StringComparison.OrdinalIgnoreCase))
        {
            // Captures d'écran en lecture seule, hors écran, sans activer la fenêtre.
            MainForm.CaptureMode = true;
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, eventArgs) => AppLog.Write(eventArgs.Exception, "Captures");
            var captureForm = new MainForm();
            captureForm.FormClosed += (_, _) => Application.ExitThread();
            captureForm.ShowOffscreenWithoutActivation();
            captureForm.BeginInvoke(async () =>
            {
                await captureForm.RunCaptureTourAsync(args[1]);
                captureForm.Close();
            });
            Application.Run();
            return;
        }
        using var legacyMutex = new Mutex(false, LegacyMutexName, out var legacyNameWasFree);
        using var instanceMutex = new Mutex(true, MutexName, out var firstInstance);
        if (!firstInstance || !legacyNameWasFree)
        {
            MessageBox.Show(
                "GoldenEye24 est déjà ouvert. Fermez l’autre instance avant de continuer.",
                "GoldenEye24 Command Center",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, eventArgs) =>
        {
            AppLog.Write(eventArgs.Exception, "Erreur d'interface non gérée");
            MessageBox.Show(
                "Une erreur inattendue a été interceptée. Un journal local a été créé, puis l'application va se fermer proprement.",
                "GoldenEye24 — erreur",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Application.Exit();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception exception)
                AppLog.Write(exception, "Erreur générale non gérée");
        };

        Application.Run(new MainForm());
        GC.KeepAlive(legacyMutex);
        GC.KeepAlive(instanceMutex);
    }
}
