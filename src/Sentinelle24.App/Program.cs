namespace Sentinelle24.App;

internal static class Program
{
    // Trader IA a son propre verrou et son propre dossier : il peut tourner à côté de GoldenEye24.
    private const string MutexName = @"Local\TraderIA_Assistant_Secure";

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
        using var instanceMutex = new Mutex(true, MutexName, out var firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show(
                "Trader IA est déjà ouvert. Fermez l’autre fenêtre avant de continuer.",
                "Trader IA",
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
                "Trader IA — erreur",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Application.Exit();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception exception)
                AppLog.Write(exception, "Erreur générale non gérée");
        };

        AppPaths.MigrateFromGoldenEye24();
        Application.Run(new MainForm());
        GC.KeepAlive(instanceMutex);
    }
}
