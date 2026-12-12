using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Fil en direct des agents traders (argent fictif) : ce que chaque agent pense des marchés
/// surveillés, pourquoi il n'entre pas, et le prochain déclencheur. Choix du mode Prudent / Actif.
/// </summary>
public sealed partial class MainForm
{
    private CardListControl? _agentFeedCards;
    private Label? _agentFeedSummary;

    private void SetAgentProfile(string? profile, bool announce)
    {
        var settings = AgentTraderSettings.ForProfile(profile);
        var name = ReferenceEquals(settings, AgentTraderSettings.Active)
            ? AgentTraderSettings.ActiveProfile
            : AgentTraderSettings.PrudentProfile;
        if (name == _agentProfile && ReferenceEquals(settings, _agentTraderSettings)) return;
        _agentProfile = name;
        _agentTraderSettings = settings;
        if (!announce) return;
        AppendJournal($"Agents IA : mode {AgentProfileLabel()} (argent fictif).");
        SaveLeverageState();
    }

    private string AgentProfileLabel() =>
        _agentProfile == AgentTraderSettings.ActiveProfile
            ? $"ACTIF — entrée dès {_agentTraderSettings.EntryScore:P0}, achat et vente à découvert, {_agentTraderSettings.MaximumPositions} positions max"
            : $"PRUDENT — entrée seulement à {_agentTraderSettings.EntryScore:P0} de conviction, {_agentTraderSettings.MaximumPositions} positions max";

    /// <summary>Une phrase pour l'accueil : état des agents et marché le plus proche d'un déclenchement.</summary>
    private string AgentHomeLine()
    {
        var state = _agentTradingEnabled ? "actifs" : "à l'arrêt (observation)";
        var mode = _agentProfile == AgentTraderSettings.ActiveProfile ? "mode actif" : "mode prudent";
        var line = $"🤖 Agents IA {state}, {mode} : {_agentBook.Positions.Count} position(s), capital {FormatMoney(_agentBook.Equity)} (fictif).";
        var closest = _agentStatuses.Values.Where(status => !status.InPosition).OrderBy(status => status.Gap).FirstOrDefault();
        if (closest is not null)
            line += $"\n    Le plus proche : {ShortName(closest.Product)} — {closest.Detail}";
        else
            line += "\n    Les agents lisent les cours des marchés ouverts : premier avis dans moins d'une minute.";
        if (_analyst.Enabled)
        {
            var latest = _analyst.AllAdvice().FirstOrDefault();
            line += latest is null
                ? $"\n    Analyste IA ({_analyst.Model}) : {_analyst.LastStatus}"
                : $"\n    Analyste IA : {ShortName(latest.Product)} → {(latest.Stance == AgentStance.Buy ? "ACHAT" : latest.Stance == AgentStance.Sell ? "VENTE" : "ATTENDRE")} " +
                  $"({latest.Confidence:P0}) à {latest.At.ToLocalTime():HH:mm} • {_analyst.Limiter.UsedToday}/{_analyst.Limiter.DailyLimit} avis aujourd'hui";
        }
        return line;
    }

    private static string ShortName(string product) =>
        product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase);

    private Control BuildAgentFeedHeader()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Background };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        var header = SectionHeader("AGENTS IA EN DIRECT", "");
        _agentFeedSummary = header.Controls.OfType<Label>().Last();
        panel.Controls.Add(header, 0, 0);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Background,
            WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 10, 0, 0)
        };
        foreach (var (profile, text) in new[]
                 {
                     (AgentTraderSettings.ActiveProfile, "Mode actif"),
                     (AgentTraderSettings.PrudentProfile, "Mode prudent")
                 })
        {
            var button = CreateButton((_agentProfile == profile ? "✓ " : "") + text, _agentProfile == profile);
            button.Height = 34;
            button.Margin = new Padding(8, 0, 0, 0);
            button.Click += (_, _) =>
            {
                SetAgentProfile(profile, true);
                ShowPage(_currentPageIndex);
            };
            buttons.Controls.Add(button);
        }
        panel.Controls.Add(buttons, 1, 0);
        return panel;
    }

    private Control BuildAgentFeedList()
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Background };
        _agentFeedCards = new CardListControl
        {
            Dock = DockStyle.Top,
            EmptyText = "Les agents analysent les marchés surveillés (favoris et plus gros volumes)… premier passage dans quelques secondes."
        };
        _agentFeedCards.CardClicked += card =>
        {
            if (card.Tag is not AgentWatchStatus status) return;
            _quickProduct = status.Product;
            ShowPage(QuickTradePageIndex);
        };
        scroll.Controls.Add(_agentFeedCards);
        RefreshAgentLiveFeed();
        return scroll;
    }

    private void RefreshAgentLiveFeed()
    {
        if (_currentPageIndex == SimpleHomePageIndex) UpdateSimpleHome();
        UpdateSidebarFooter();
        if (_currentPageIndex == 7) RefreshPositionCards();
        if (_agentFeedSummary is not null && !_agentFeedSummary.IsDisposed)
        {
            var state = _agentTradingEnabled
                ? _emergencyActive || _paused ? "en pause (arrêt d'urgence ou pause sûre)" : "traders actifs"
                : "à l'arrêt : ils observent sans trader (Comptes › Agents IA pour les lancer)";
            var at = _agentStatusesAt == default
                ? ""
                : " • mis à jour " + _agentStatusesAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
            _agentFeedSummary.Text = $"Agents {state}. Mode {AgentProfileLabel()}. Argent fictif{at}.";
        }
        if (_agentFeedCards is null || _agentFeedCards.IsDisposed) return;
        _agentFeedCards.SetCards(_agentStatuses.Values
            .OrderByDescending(status => status.InPosition)
            .ThenBy(status => status.Gap)
            .Select(status =>
            {
                var color = status.InPosition || status.Ready
                    ? Gold
                    : status.Score >= 0 ? Positive : Negative;
                var value = status.InPosition
                    ? "EN COURS"
                    : status.Gap <= 0 ? "PRÊT" : $"−{status.Gap * 100:0} pts";
                return new CardListControl.Card(
                    _agentStatusesAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture),
                    $"{ShortName(status.Product)}   •   {status.Headline}",
                    status.Detail,
                    color,
                    value,
                    status.InPosition || status.Ready ? Gold : Foreground,
                    "Déclencheur : " + status.NextTrigger,
                    status);
            }).ToList());
    }
}
