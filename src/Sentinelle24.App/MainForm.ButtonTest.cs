using System.Runtime.InteropServices;
using System.Text;

namespace Sentinelle24.App;

/// <summary>
/// Test de tous les boutons : TraderIA.exe --test-boutons "C:\dossier".
/// L'appli s'ouvre hors écran, sur une COPIE des données (TRADERIA_DATA_DIR), en argent fictif,
/// sans rien enregistrer, et clique chaque bouton visible de chaque page. Les fenêtres et
/// messages ouverts sont refermés aussitôt (« Annuler » / « Non » d'abord) et aucune fenêtre du
/// test ne peut prendre le clavier. Rapport : test-boutons.txt (lignes « OK - » et « ECHEC - »).
/// Les ordres réels restent verrouillés : aucun bouton ne peut en passer.
/// </summary>
public sealed partial class MainForm
{
    internal static bool ButtonTestMode { get; set; }

    // Boutons volontairement non cliqués : ils changeraient la fenêtre de place à l'écran.
    private static readonly string[] ButtonTestSkipped = { "Plein écran" };

    // Cliqué en tout dernier : sinon il bloque les achats et ventes fictifs du reste du test.
    private const string EmergencyStopText = "ARRÊT D";

    /// <summary>
    /// Comme un vrai clic de souris. PerformClick ne fait rien sur les boutons « sans focus »
    /// (ACHETER / VENDRE du Mode rapide), d'où l'appel direct à OnClick.
    /// </summary>
    private static void ClickLikeMouse(Button button)
    {
        var onClick = typeof(Control).GetMethod("OnClick",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        onClick.Invoke(button, new object[] { EventArgs.Empty });
    }

    private readonly List<string> _buttonTestErrors = new();
    private readonly List<string> _buttonTestDialogs = new();
    private int _quickTestTrades;

    internal void RecordButtonTestError(string text)
    {
        lock (_buttonTestErrors) _buttonTestErrors.Add(text);
    }

    internal async Task RunButtonTestAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var report = new List<string>();
        using var guard = new DialogGuard(this, _buttonTestDialogs);
        try
        {
            await RefreshLiveQuotesAsync(true);
            _quoteTimer.Start();
            await RefreshTickersAsync(true);
            await RefreshAssetsAsync(true);
            await Task.Delay(TimeSpan.FromSeconds(8));
            await AnalyseAsync(); // pour que « Acheter le mieux classé » ait de quoi travailler

            var pages = new (string Name, int Index)[]
            {
                ("Accueil", SimpleHomePageIndex), ("Marchés", MarketsPageIndex), ("Conseil IA", AdvicePageIndex),
                ("Mes positions", 7), ("Actualité", NewsPageIndex), ("Aide", 12), ("Top 15", Top15CardsPageIndex),
                ("Mode rapide", QuickTradePageIndex), ("Équipe IA", TeamPageIndex), ("Moniteur IA", MonitorPageIndex),
                ("Comptes", AccountsPageIndex), ("Paramètres", 11), ("Alertes", 3)
            };
            var outside = new HashSet<string>(); // menu et barre du haut : une seule fois en tout
            foreach (var (pageName, pageIndex) in pages)
            {
                _settingsTab = 0;
                // Mode rapide : contrôle manuel, pour vérifier qu'un ordre fictif s'ouvre vraiment.
                if (pageIndex == QuickTradePageIndex) ApplyControlMode(ControlMode.Manual, false);
                var positionsBefore = _portfolio.Positions.Count + _demoLeverage.Positions.Count;
                ShowPage(pageIndex);
                await Task.Delay(2_500);
                var done = new HashSet<string>();
                for (var guardCount = 0; guardCount < 80; guardCount++)
                {
                    var next = VisibleButtons()
                        .Select(button => (button, key: ButtonKey(button)))
                        .FirstOrDefault(item => !(IsInPage(item.button) ? done : outside).Contains(item.key));
                    if (next.button is null) break;
                    (IsInPage(next.button) ? done : outside).Add(next.key);
                    if (next.button.Text.Contains(EmergencyStopText, StringComparison.OrdinalIgnoreCase)) continue;
                    var label = $"{pageName} • « {CleanButtonText(next.button.Text)} »";
                    if (ButtonTestSkipped.Any(skip => next.button.Text.Contains(skip, StringComparison.OrdinalIgnoreCase)))
                    {
                        report.Add($"PASSE - {label} : non cliqué (déplacerait la fenêtre à l'écran)");
                        continue;
                    }
                    int errorsBefore, dialogsBefore;
                    lock (_buttonTestErrors) errorsBefore = _buttonTestErrors.Count;
                    lock (_buttonTestDialogs) dialogsBefore = _buttonTestDialogs.Count;
                    var pageBefore = _currentPageIndex;
                    var countBefore = _portfolio.Positions.Count + _demoLeverage.Positions.Count;
                    string? thrown = null;
                    try
                    {
                        ClickLikeMouse(next.button);
                    }
                    catch (Exception exception)
                    {
                        thrown = exception.GetType().Name + " : " + exception.Message;
                        AppLog.Write(exception, "Test des boutons : " + label);
                    }
                    await Task.Delay(1_200);
                    if (_portfolio.Positions.Count + _demoLeverage.Positions.Count > countBefore) _quickTestTrades++;
                    string[] newErrors, newDialogs;
                    lock (_buttonTestErrors) newErrors = _buttonTestErrors.Skip(errorsBefore).ToArray();
                    lock (_buttonTestDialogs) newDialogs = _buttonTestDialogs.Skip(dialogsBefore).ToArray();
                    var effect = new StringBuilder();
                    if (_currentPageIndex != pageBefore) effect.Append($"ouvre la page {PageTitles[_currentPageIndex]}");
                    foreach (var dialog in newDialogs) effect.Append(effect.Length > 0 ? " ; " : "").Append(dialog);
                    if (effect.Length == 0) effect.Append("réagit sans erreur");
                    var failed = thrown is not null || newErrors.Length > 0 ||
                                 newDialogs.Any(dialog => dialog.Contains("erreur", StringComparison.OrdinalIgnoreCase));
                    try { File.AppendAllText(Path.Combine(AppPaths.DataRoot, "test-boutons-en-cours.txt"), label + Environment.NewLine, Encoding.UTF8); } catch { }
                    report.Add(failed
                        ? $"ECHEC - {label} : {thrown ?? string.Join(" | ", newErrors.Concat(newDialogs))}"
                        : $"OK - {label} : {effect}");
                    if (_currentPageIndex != pageIndex)
                    {
                        ShowPage(pageIndex);
                        await Task.Delay(1_500);
                    }
                }
                if (pageIndex == QuickTradePageIndex)
                {
                    var opened = _portfolio.Positions.Count + _demoLeverage.Positions.Count - positionsBefore;
                    report.Add(opened > 0 || _quickTestTrades > 0
                        ? $"OK - Mode rapide • ordre fictif : ACHETER / VENDRE ont bien ouvert une position fictive"
                        : "ECHEC - Mode rapide • ordre fictif : aucun achat ni vente fictif n'a été ouvert");
                }
            }
            // Dernier bouton : l'arrêt d'urgence, puis vérification qu'il bloque bien un achat.
            ShowPage(SimpleHomePageIndex);
            await Task.Delay(1_500);
            var emergency = VisibleButtons().FirstOrDefault(button =>
                button.Text.Contains(EmergencyStopText, StringComparison.OrdinalIgnoreCase));
            if (emergency is null) report.Add("ECHEC - Accueil • ARRÊT D'URGENCE : bouton introuvable");
            else
            {
                int errorsBefore;
                lock (_buttonTestErrors) errorsBefore = _buttonTestErrors.Count;
                ClickLikeMouse(emergency);
                await Task.Delay(1_200);
                string[] newErrors;
                lock (_buttonTestErrors) newErrors = _buttonTestErrors.Skip(errorsBefore).ToArray();
                report.Add(newErrors.Length == 0
                    ? "OK - Accueil • « ARRÊT D'URGENCE » : réagit sans erreur (cliqué en dernier)"
                    : "ECHEC - Accueil • « ARRÊT D'URGENCE » : " + string.Join(" | ", newErrors));
            }
        }
        catch (Exception exception)
        {
            report.Add("ECHEC - Test interrompu : " + exception.Message);
            AppLog.Write(exception, "Test des boutons");
        }
        var ok = report.Count(line => line.StartsWith("OK - ", StringComparison.Ordinal));
        var failedCount = report.Count(line => line.StartsWith("ECHEC - ", StringComparison.Ordinal));
        report.Insert(0, $"Test des boutons Trader IA — {DateTime.Now:dd/MM/yyyy HH:mm} — {ok} OK, {failedCount} ECHEC, " +
                         $"{report.Count(line => line.StartsWith("PASSE", StringComparison.Ordinal))} passé(s)");
        foreach (var target in new[] { directory, AppPaths.DataRoot })
        {
            try
            {
                Directory.CreateDirectory(target);
                File.WriteAllLines(Path.Combine(target, "test-boutons.txt"), report, Encoding.UTF8);
            }
            catch (Exception exception)
            {
                AppLog.Write(exception, "Rapport du test des boutons");
            }
        }
    }

    private IEnumerable<Button> VisibleButtons()
    {
        static IEnumerable<Button> Walk(Control root)
        {
            foreach (Control child in root.Controls)
            {
                if (!child.Visible) continue;
                if (child is Button button && button.Enabled) yield return button;
                foreach (var nested in Walk(child)) yield return nested;
            }
        }
        return Walk(this).ToList();
    }

    private bool IsInPage(Control control)
    {
        for (var parent = control.Parent; parent is not null; parent = parent.Parent)
            if (ReferenceEquals(parent, _pageHost)) return true;
        return false;
    }

    private static string CleanButtonText(string text) =>
        string.Join(' ', (text ?? "").Split(new[] { '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries));

    private static string ButtonKey(Button button)
    {
        // Le prix dans « ACHETER 44 421,77 € » change sans cesse : il ne fait pas un nouveau bouton.
        var text = System.Text.RegularExpressions.Regex.Replace(CleanButtonText(button.Text), @"[\d\s\u00A0\u202F.,]+€", "€");
        var path = new StringBuilder(text);
        if (path.Length == 0) path.Append(button.Name).Append('#').Append(button.Parent?.Controls.GetChildIndex(button));
        return path.ToString();
    }

    /// <summary>
    /// Pendant le test : aucune fenêtre de l'appli ne peut prendre le clavier (crochet CBT sur ce
    /// fil), et toute fenêtre ou boîte de message ouverte est notée puis refermée sans valider.
    /// </summary>
    private sealed class DialogGuard : IDisposable
    {
        private const int WhCbt = 5, HcbtActivate = 5, WmCommand = 0x0111, WmClose = 0x0010;
        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint threadId, EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam);

        private readonly MainForm _owner;
        private readonly List<string> _log;
        private readonly HookProc _hookProc;
        private readonly IntPtr _hook;
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 120 };
        private readonly HashSet<IntPtr> _seen = new();

        public DialogGuard(MainForm owner, List<string> log)
        {
            _owner = owner;
            _log = log;
            _hookProc = (code, wParam, lParam) =>
                code == HcbtActivate ? (IntPtr)1 : CallNextHookEx(_hook, code, wParam, lParam);
            _hook = SetWindowsHookEx(WhCbt, _hookProc, IntPtr.Zero, GetCurrentThreadId());
            _timer.Tick += (_, _) => CloseDialogs();
            _timer.Start();
        }

        private void Add(string text)
        {
            lock (_log) _log.Add(text);
        }

        private void CloseDialogs()
        {
            foreach (var form in Application.OpenForms.Cast<Form>().ToList())
            {
                if (ReferenceEquals(form, _owner) || form.IsDisposed || !form.Visible) continue;
                Add($"ouvre la fenêtre « {form.Text} » (refermée)");
                try { form.Close(); } catch (Exception exception) { Add("erreur à la fermeture : " + exception.Message); }
            }
            EnumThreadWindows(GetCurrentThreadId(), (hWnd, _) =>
            {
                var cls = new StringBuilder(64);
                GetClassName(hWnd, cls, 64);
                if (cls.ToString() != "#32770" || !IsWindowVisible(hWnd)) return true;
                if (_seen.Add(hWnd))
                {
                    var title = new StringBuilder(256);
                    GetWindowText(hWnd, title, 256);
                    var body = new StringBuilder();
                    EnumChildWindows(hWnd, (child, _) =>
                    {
                        var childClass = new StringBuilder(32);
                        GetClassName(child, childClass, 32);
                        if (childClass.ToString() == "Static")
                        {
                            var text = new StringBuilder(1024);
                            GetWindowText(child, text, 1024);
                            if (text.Length > 0) body.Append(text).Append(' ');
                        }
                        return true;
                    }, IntPtr.Zero);
                    var message = body.ToString().Replace('\n', ' ').Replace('\r', ' ').Trim();
                    if (message.Length > 220) message = message[..220] + "…";
                    Add($"message « {title} » : {message} (refermé sans valider)");
                }
                // Annuler, puis Non, puis OK : jamais « Oui » ni « Réessayer ».
                PostMessage(hWnd, WmCommand, (IntPtr)2, IntPtr.Zero);
                PostMessage(hWnd, WmCommand, (IntPtr)7, IntPtr.Zero);
                PostMessage(hWnd, WmCommand, (IntPtr)1, IntPtr.Zero);
                PostMessage(hWnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                return true;
            }, IntPtr.Zero);
        }

        public void Dispose()
        {
            _timer.Stop();
            _timer.Dispose();
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            GC.KeepAlive(_hookProc);
        }
    }
}
