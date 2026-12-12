using System.Diagnostics;
using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Actualité (flux RSS publics, titres seulement) et page « Équipe IA » : la pyramide d'agents
/// (spécialistes → chefs de classe → stratège → gardien du risque).
/// </summary>
public sealed partial class MainForm
{
    private const int NewsPageIndex = 20;
    private const int TeamPageIndex = 21;
    private static readonly TimeSpan NewsRefreshInterval = TimeSpan.FromMinutes(10);

    private readonly HttpClient _newsClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private IReadOnlyList<NewsItem> _news = Array.Empty<NewsItem>();
    private DateTimeOffset _newsAt;
    private DateTimeOffset _newsAttemptAt;
    private bool _newsLoading;
    private readonly Dictionary<string, HierarchyVerdict> _lastHierarchy = new(StringComparer.OrdinalIgnoreCase);
    private CardListControl? _newsCards;
    private Label? _newsSummary;

    private async Task RefreshNewsIfDueAsync(bool force = false)
    {
        var now = DateTimeOffset.UtcNow;
        if (_newsLoading || !force && now - _newsAttemptAt < NewsRefreshInterval) return;
        _newsLoading = true;
        _newsAttemptAt = now;
        try
        {
            var items = await NewsFeeds.FetchAsync(_newsClient, NewsFeeds.DefaultFeeds, _lifetimeCts.Token);
            if (items.Count > 0)
            {
                _news = items;
                _newsAt = DateTimeOffset.UtcNow;
            }
            RefreshNewsCards();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Actualité");
        }
        finally
        {
            _newsLoading = false;
        }
    }

    /// <summary>Marchés cités par un titre (codes connus), pour relier l'actualité aux cours.</summary>
    private IEnumerable<string> MarketsMentioned(NewsItem item)
    {
        var products = _tickers.Take(40).Select(ticker => ticker.Product)
            .Concat(TraditionalMarkets.Catalog.Select(asset => asset.Product));
        foreach (var product in products.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = TraditionalMarkets.TryGet(product, out var asset) ? asset.Name : null;
            if (NewsAgent.Mentions(item, NewsAgent.Keywords(product, name))) yield return product;
        }
    }

    private Control BuildNewsPage()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Background };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Background };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        var title = SectionHeader("ACTUALITÉ DES MARCHÉS", "");
        _newsSummary = title.Controls.OfType<Label>().Last();
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(RightButtons(CreateAsyncNavigateButton("Actualiser", () => RefreshNewsIfDueAsync(true))), 1, 0);
        layout.Controls.Add(header, 0, 0);

        _newsCards = new CardListControl
        {
            Dock = DockStyle.Top,
            EmptyText = "Chargement de l'actualité (Yahoo Finance, Google Actualités)…"
        };
        _newsCards.CardClicked += card =>
        {
            if (card.Tag is not NewsItem item || !Uri.TryCreate(item.Link, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return;
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception exception)
            {
                AppLog.Write(exception, "Ouverture d'un article");
            }
        };
        var scroll = new PagedHost(_newsCards, CardListControl.RowHeight);
        layout.Controls.Add(scroll, 0, 1);
        RefreshNewsCards();
        if (_news.Count == 0) _ = RefreshNewsIfDueAsync(true);
        return layout;
    }

    private void RefreshNewsCards()
    {
        if (_newsSummary is not null && !_newsSummary.IsDisposed)
            _newsSummary.Text = _newsAt == default
                ? "Titres des dernières heures, lus aussi par l'agent actualité. Clic : ouvrir l'article dans le navigateur."
                : $"{_news.Count} titres • mis à jour {_newsAt.ToLocalTime():HH:mm} • l'agent actualité en tire un ton par marché • clic : ouvrir l'article";
        if (_newsCards is null || _newsCards.IsDisposed) return;
        var culture = CultureInfo.CurrentCulture;
        _newsCards.SetCards(_news.Take(120).Select(item =>
        {
            var markets = MarketsMentioned(item).Take(4).Select(ShortName).ToList();
            var tone = item.Tone;
            var color = tone > 0 ? Positive : tone < 0 ? Negative : Muted;
            return new CardListControl.Card(
                item.PublishedUtc.ToLocalTime().Date == DateTime.Today
                    ? item.PublishedUtc.ToLocalTime().ToString("HH:mm", culture)
                    : item.PublishedUtc.ToLocalTime().ToString("dd/MM", culture),
                item.Title,
                markets.Count > 0 ? "Marchés : " + string.Join(", ", markets) : item.Source,
                color,
                tone > 0 ? "▲ positif" : tone < 0 ? "▼ négatif" : "neutre",
                color,
                item.Source,
                item);
        }).ToList());
    }

    // ---------------------------------------------------------------- équipe IA (pyramide)

    private Control BuildTeamPage()
    {
        // Sans barre de défilement : la pyramide à gauche, le bulletin des spécialistes (en pages) à droite.
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Background };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Background };
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        body.Controls.Add(SectionHeader("ÉQUIPE IA — PYRAMIDE DE DÉCISION",
            "Les spécialistes analysent, chaque chef de classe pondère ceux qui comptent pour son marché, le stratège tranche, le gardien du risque peut bloquer. Tous apprennent de leurs résultats."), 0, 0);

        var hierarchies = _lastHierarchy.Values.ToList();
        var buys = hierarchies.Count(h => h.Final.Stance == AgentStance.Buy);
        var sells = hierarchies.Count(h => h.Final.Stance == AgentStance.Sell);
        var vetoes = hierarchies.Count(h => h.RiskVeto);
        var top = _lastHierarchy.OrderByDescending(pair => Math.Abs(pair.Value.FinalScore)).Select(pair => (KeyValuePair<string, HierarchyVerdict>?)pair).FirstOrDefault();

        // Niveau 4 et 3 : direction.
        var direction = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Background };
        direction.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        direction.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        direction.Controls.Add(TeamCard("▲ NIVEAU 4 — GARDIEN DU RISQUE + AGENT FRAIS",
            $"Contre-pouvoir : freine quand le risque monte, bloque (veto) quand la liquidation, l'agitation ou les frais rendent le trade mauvais.\n" +
            $"En ce moment : {vetoes} veto(s) sur {hierarchies.Count} marchés suivis.", vetoes > 0 ? Warning : Positive), 0, 0);
        direction.Controls.Add(TeamCard("▲ NIVEAU 3 — AGENT STRATÈGE",
            $"Croise l'avis du chef et du conseil, attend la réouverture des marchés fermés, et décide.\n" +
            $"En ce moment : {buys} achat(s), {sells} vente(s), {hierarchies.Count - buys - sells} attente(s)" +
            (top is not { } best ? "." : $". Avis le plus fort : {ShortName(best.Key)} {StanceWord(best.Value.Final.Stance)} ({Math.Abs(best.Value.FinalScore):P0})."),
            Gold), 1, 0);
        body.Controls.Add(direction, 0, 1);

        var mode = _agentProfile == AgentTraderSettings.ActiveProfile ? "mode actif (entrée dès 30 %, stops adaptés)" : "mode prudent (entrée à 45 %)";
        body.Controls.Add(TeamCard("▲ EXÉCUTION — AGENTS TRADERS (ARGENT FICTIF)",
            $"Appliquent la décision du stratège sur le compte Agents IA : {(_agentTradingEnabled ? "actifs, " + mode : "à l'arrêt")}. " +
            $"{_agentBook.Positions.Count} position(s) ouverte(s), capital {FormatMoney(_agentBook.Equity)}. Ordres réels verrouillés.",
            _agentTradingEnabled ? Positive : Muted), 0, 2);

        // Niveau 2 : chefs de classe.
        var chiefs = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, BackColor = Background };
        for (var index = 0; index < 4; index++) chiefs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        chiefs.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        chiefs.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var position = 0;
        foreach (var chief in AgentHierarchy.Chiefs)
        {
            var mine = hierarchies.Where(h => h.Chief.Class == chief.Class).ToList();
            var chiefBuys = mine.Count(h => h.Final.Stance == AgentStance.Buy);
            var chiefSells = mine.Count(h => h.Final.Stance == AgentStance.Sell);
            var average = mine.Count == 0 ? 0 : mine.Average(h => h.ChiefScore);
            chiefs.Controls.Add(TeamCard($"NIVEAU 2 — {chief.Name.ToUpperInvariant()}",
                $"Écoute : {chief.Focus}.\n" +
                (mine.Count == 0
                    ? "Pas encore de marché évalué."
                    : $"{mine.Count} marché(s) : {chiefBuys} achat, {chiefSells} vente"),
                average > 0.1 ? Positive : average < -0.1 ? Negative : Foreground), position % 4, position / 4);
            position++;
        }
        chiefs.Controls.Add(TeamCard("NIVEAU 2 — AGENT COACH",
            _agentLearning.CoachSummary(), Gold), 3, 1);
        body.Controls.Add(chiefs, 0, 3);

        // Niveau 1 : spécialistes, avec leur bulletin (gains, pertes, réussite, résultat net) et la pause automatique.
        page.Controls.Add(body, 0, 0);
        page.Controls.Add(BuildAgentReportCard(), 1, 0);
        return page;
    }

    private static IReadOnlyList<string> ReportAgents =>
        AgentCouncil.DirectionalAgents.Append(NewsAgent.Name).ToList();


    /// <summary>Bulletin des agents : chaque avis est vérifié 30 min plus tard ; un agent qui se trompe de sens est mis en pause.</summary>
    private Control BuildAgentReportCard()
    {
        var host = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Background };
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var cost = _portfolio.Costs.RoundTripRate;
        host.Controls.Add(SectionHeader("NIVEAU 1 — BULLETIN DES SPÉCIALISTES",
            $"Chaque avis est vérifié 30 min plus tard. Résultat : si on avait suivi ses {AgentTrackRecord.RecentWindow} derniers avis avec 100 € chacun, frais ({cost:P1}) déduits. " +
            $"Pause automatique si, sur {AgentTrackRecord.MinimumForPause} avis ou plus, il se trompe de sens en moyenne."), 0, 0);
        var list = new CardListControl { Cursor = Cursors.Default };
        var records = _agentLearning.Records().ToDictionary(record => record.Agent, StringComparer.Ordinal);
        list.SetCards(ReportAgents.Select(name =>
        {
            records.TryGetValue(name, out var record);
            record ??= new AgentTrackRecord(name, 0, 0);
            var net = record.RecentNetEuros(cost);
            var status = record.Paused ? "⏸ EN PAUSE" : record.RecentCount < AgentTrackRecord.MinimumForPause ? "en rodage" : "actif";
            var detail = record.Judged == 0
                ? "Pas encore d'avis vérifié."
                : $"{record.Correct} gagnés • {record.Wrong} perdus • {record.HitRate:P0} de réussite • poids ×{record.Weight:0.00}";
            return new CardListControl.Card(
                status,
                name.Replace("Agent ", "", StringComparison.Ordinal),
                detail,
                record.Paused ? Negative : record.Judged == 0 ? Muted : record.HitRate >= 0.5 ? Positive : Warning,
                record.RecentCount == 0 ? "—" : FormatProfitLoss(net),
                record.RecentCount == 0 ? Muted : net >= 0 ? Positive : Negative,
                record.RecentCount == 0 ? "résultat net" : $"sur {record.RecentCount} avis, net");
        }).ToList());
        host.Controls.Add(new PagedHost(list, CardListControl.RowHeight), 0, 1);
        return host;
    }

    private static string StanceWord(AgentStance stance) => stance switch
    {
        AgentStance.Buy => "achat",
        AgentStance.Sell => "vente",
        _ => "attente"
    };

    private Control TeamCard(string title, string text, Color accent)
    {
        var card = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor, Margin = new Padding(0, 0, 10, 10), Padding = new Padding(14, 10, 10, 8) };
        var bar = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = accent };
        var label = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Foreground,
            Font = new Font("Segoe UI", 9.5f),
            Text = text,
            Padding = new Padding(10, 26, 0, 0),
            AutoEllipsis = true
        };
        var heading = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            ForeColor = Gold,
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
            Text = title,
            Padding = new Padding(10, 0, 0, 0),
            AutoEllipsis = true
        };
        card.Controls.Add(label);
        card.Controls.Add(heading);
        card.Controls.Add(bar);
        return card;
    }
}
