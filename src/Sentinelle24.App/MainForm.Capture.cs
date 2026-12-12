using System.Runtime.InteropServices;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Visite guidée pour captures d'écran : l'appli s'ouvre hors de l'écran, sans prendre le clavier ni
/// la souris, charge les vrais cours, photographie chaque page puis se ferme. Elle n'écrit aucun
/// fichier d'état (comptes, réglages, apprentissage) : lecture seule.
/// Lancement : TraderIA.exe --captures "C:\dossier"
/// </summary>
public sealed partial class MainForm
{
    internal static bool CaptureMode { get; set; }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    internal void ShowOffscreenWithoutActivation()
    {
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        Location = new Point(-6000, -6000);
        _ = Handle;
        ShowWindow(Handle, 4); // SW_SHOWNOACTIVATE
        Location = new Point(-6000, -6000);
    }

    internal async Task RunCaptureTourAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        try
        {
            await RefreshLiveQuotesAsync(true);
            _quoteTimer.Start();
            await RefreshTickersAsync(true);
            await RefreshAssetsAsync(true);
            await Task.Delay(TimeSpan.FromSeconds(12));

            async Task Shot(string name, int page, Action? prepare = null, int waitMs = 2_500)
            {
                prepare?.Invoke();
                ShowPage(page);
                await Task.Delay(waitMs);
                using var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height);
                DrawToBitmap(bitmap, new Rectangle(Point.Empty, ClientSize));
                bitmap.Save(Path.Combine(directory, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }

            await Shot("1_accueil", 13);
            await Shot("1b_marches_favoris", MarketsPageIndex, () => { _marketScope = MarketScopeFavorites; _marketFilter = "Tous"; }, 6_000);
            await Shot("2_marches_crypto", MarketsPageIndex, () => { _marketScope = MarketScopeClass; _assetClassFilter = AssetClass.Crypto; });
            await Shot("3_marches_actions", MarketsPageIndex, () => _assetClassFilter = AssetClass.Action, 6_000);
            await Shot("4_marches_etf", MarketsPageIndex, () => _assetClassFilter = AssetClass.Etf, 4_000);
            await Shot("5_marches_matieres", MarketsPageIndex, () => _assetClassFilter = AssetClass.MatierePremiere, 4_000);
            await Shot("5b_marches_forex", MarketsPageIndex, () => _assetClassFilter = AssetClass.Forex, 3_000);
            await Shot("5c_marches_indices", MarketsPageIndex, () => _assetClassFilter = AssetClass.Indice, 3_000);
            await Shot("5d_marches_mini_contrats", MarketsPageIndex, () => _assetClassFilter = AssetClass.MiniContrat, 3_000);
            await Shot("5e_marches_24_7", MarketsPageIndex, () => _marketScope = MarketScopeOpen, 3_000);
            await Shot("17_actualite", NewsPageIndex, null, 9_000);
            await Shot("6_mode_rapide", QuickTradePageIndex, () => _quickProduct = "BTC-EUR", 8_000);
            await Shot("7_moniteur_ia", MonitorPageIndex);
            await Shot("10_conseil_ia", AdvicePageIndex, () => _adviceClass = null, 8_000);
            await Shot("11_conseil_ia_crypto", AdvicePageIndex, () => _adviceClass = AssetClass.Crypto, 4_000);
            await Shot("8_comptes_agents", AccountsPageIndex, () => _accountTab = "Agents IA");
            await Shot("9_comptes_reel", AccountsPageIndex, () => _accountTab = "Réel");
            await Shot("12_mes_positions", 7);
            await Shot("15_alertes", 3);
            await Shot("16_parametres", 11);
            await Shot("16b_parametres_analyste", 11, null, 0);
            if (_settingsScroll is { IsDisposed: false } settingsScroll)
            {
                settingsScroll.AutoScrollPosition = new Point(0, 5_000);
                await Task.Delay(1_500);
                using var analystShot = new Bitmap(ClientSize.Width, ClientSize.Height);
                DrawToBitmap(analystShot, new Rectangle(Point.Empty, ClientSize));
                analystShot.Save(Path.Combine(directory, "16b_parametres_analyste.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            ShowPage(Top15CardsPageIndex);
            await AnalyseAsync();
            await Shot("13_top15", Top15CardsPageIndex);
            await Shot("14_accueil_apres_analyse", 13);
            await Shot("18_equipe_ia", TeamPageIndex);
            if (_pageHost?.Controls.Count > 0 && _pageHost.Controls[0] is ScrollableControl teamScroll)
            {
                teamScroll.AutoScrollPosition = new Point(0, 10_000);
                await Task.Delay(800);
                using var bulletin = new Bitmap(ClientSize.Width, ClientSize.Height);
                DrawToBitmap(bulletin, new Rectangle(Point.Empty, ClientSize));
                bulletin.Save(Path.Combine(directory, "18b_bulletin_agents.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Visite guidée des captures");
        }
    }
}
