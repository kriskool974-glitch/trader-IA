namespace Sentinelle24.App;

internal static class Program
{
    // Trader IA a son propre verrou et son propre dossier : il peut tourner à côté de GoldenEye24.
#if NEWUI
    private const string MutexName = @"Local\TraderIA3_Assistant_Secure";
    private const string DataCopyPrefix = "TraderIA3_test_boutons_";
#else
    private const string MutexName = @"Local\TraderIA_Assistant_Secure";
    private const string DataCopyPrefix = "TraderIA_test_boutons_";
#endif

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
        if (args.Length >= 2 && args[0].Equals("--test-boutons", StringComparison.OrdinalIgnoreCase))
        {
            // Test de tous les boutons sur une COPIE des données : rien n'est écrit chez l'utilisateur.
            var copy = Path.Combine(Path.GetTempPath(), DataCopyPrefix + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(copy);
            try
            {
                foreach (var file in Directory.GetFiles(AppPaths.DataRoot, "*.json"))
                    File.Copy(file, Path.Combine(copy, Path.GetFileName(file)), true);
            }
            catch
            {
                // Sans copie, le test part de données vides.
            }
            Environment.SetEnvironmentVariable("TRADERIA_DATA_DIR", copy);
            MainForm.CaptureMode = true;
            MainForm.ButtonTestMode = true;
            MainForm? testForm = null;
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, eventArgs) =>
            {
                AppLog.Write(eventArgs.Exception, "Erreur d'interface non gérée");
            };
            AppLog.Written += text => testForm?.RecordButtonTestError(text);
            testForm = new MainForm();
            testForm.FormClosed += (_, _) => Application.ExitThread();
            testForm.ShowOffscreenWithoutActivation();
            testForm.BeginInvoke(async () =>
            {
                await testForm.RunButtonTestAsync(args[1]);
                testForm.Close();
            });
            Application.Run();
            return;
        }
        using var instanceMutex = new Mutex(true, MutexName, out var firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show(
                AppPaths.ProductName + " est déjà ouvert. Fermez l’autre fenêtre avant de continuer.",
                AppPaths.ProductName,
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
                AppPaths.ProductName + " — erreur",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Application.Exit();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception exception)
                AppLog.Write(exception, "Erreur générale non gérée");
        };

#if NEWUI
        AppPaths.MigrateFromTraderIA();
#else
        AppPaths.MigrateFromGoldenEye24();
#endif
        Application.Run(new MainForm());
        GC.KeepAlive(instanceMutex);
    }
}
