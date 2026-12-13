using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Top 15 en cartes (interface Trader IA) : les 15 meilleurs marchés du dernier scan,
/// mis à jour tout seul au démarrage puis toutes les 15 minutes. Clic : mode rapide.
/// </summary>
public sealed partial class MainForm
{
    private const int Top15CardsPageIndex = 19;
    private CardListControl? _top15Cards;
    private Label? _top15Summary;

    private Control BuildTop15CardsPage()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Background };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Background };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        var title = SectionHeader("LES 15 MEILLEURS MARCHÉS DU MOMENT", "");
        _top15Summary = title.Controls.OfType<Label>().Last();
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(RightButtons(CreateAsyncNavigateButton("Actualiser maintenant", AnalyseAsync)), 1, 0);
        layout.Controls.Add(header, 0, 0);

        _top15Cards = new CardListControl
        {
            Dock = DockStyle.Top,
            EmptyText = "Analyse des marchés Coinbase en cours… le Top 15 se remplit tout seul (au démarrage, puis toutes les 15 minutes)."
        };
        _top15Cards.CardClicked += card =>
        {
            if (card.Tag is not AnalysisResult result) return;
            if (result.Product.EndsWith("-USDC", StringComparison.OrdinalIgnoreCase))
            {
                _status.Text = $"{result.Product} n'existe chez Coinbase qu'en USDC : marché analysé (prix convertis en €), " +
                               "pas de ticket en euros pour l'instant.";
                if (_top15Summary is not null) _top15Summary.Text = _status.Text;
                return;
            }
            _quickProduct = result.Product;
            ShowPage(QuickTradePageIndex);
        };
        var scroll = new PagedHost(_top15Cards, CardListControl.RowHeight);
        layout.Controls.Add(scroll, 0, 1);
        RefreshTop15Cards();
        return layout;
    }

    private void RefreshTop15Cards()
    {
        var culture = CultureInfo.CurrentCulture;
        if (_top15Summary is not null && !_top15Summary.IsDisposed)
        {
            _top15Summary.Text = _latest.Count == 0
                ? "Classement des marchés crypto en euros de Coinbase, croisé avec 13 sources de prix."
                : $"{_latest.Count} marchés crypto analysés ({_latest.Count - _lastUsdcConverted} en euros" +
                  (_lastUsdcConverted > 0 ? $" + {_lastUsdcConverted} cotés en USDC, convertis en €" : "") + "), 13 sources croisées • " +
                  (_analysisRefreshInProgress ? "mise à jour en cours…" : $"prochaine mise à jour vers {(_lastAnalysisStarted + BackgroundAnalysisInterval).ToLocalTime():HH:mm}") +
                  " • clic : mode rapide";
        }
        if (_top15Cards is null || _top15Cards.IsDisposed) return;
        _top15Cards.SetCards(_quickDecisions.Take(15).Select((result, index) =>
        {
            var rising = result.ProbabilityUp >= 0.5;
            var validated = DecisionPolicy.IsValidated(result);
            var color = validated ? Gold : rising ? Positive : Negative;
            return new CardListControl.Card(
                $"#{index + 1}",
                $"{result.Product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase)}   •   {result.Decision.ToUpper(culture)}",
                (result.Product.EndsWith("-USDC", StringComparison.OrdinalIgnoreCase)
                    ? "Coté en USDC chez Coinbase (prix convertis en €) : analyse seulement. "
                    : "") + DecisionPolicy.EligibilityReason(result),
                color,
                $"{result.ProbabilityUp:P0} hausse",
                rising ? Positive : Negative,
                $"{FormatPrice(CurrentDisplayPrice(result))} €  •  24 h {result.Change24h:+0.0 %;-0.0 %}  •  " +
                $"gain net estimé {result.EstimatedNetEdgeFraction:+0.00 %;-0.00 %}",
                result);
        }).ToList());
    }

    private FlowLayoutPanel RightButtons(params Button[] buttons)
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Background,
            WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 10, 0, 0)
        };
        foreach (var button in buttons)
        {
            button.Height = 34;
            button.Margin = new Padding(8, 0, 0, 0);
            panel.Controls.Add(button);
        }
        return panel;
    }

    private void UpdateSidebarFooter()
    {
        var pilot = _autoTrainingEnabled ? "en marche" : "à l'arrêt";
        var agents = _agentTradingEnabled
            ? (_agentProfile == AgentTraderSettings.ActiveProfile ? "mode actif" : "mode prudent")
            : "à l'arrêt";
        _sidebarFooter.Text =
            "ARGENT FICTIF\nOrdres réels verrouillés\n\n" +
            $"Pilote : {pilot}\nAgents IA : {agents}";
    }
}

/// <summary>Mes positions du pilote (argent fictif) en cartes, plus les positions des agents IA.</summary>
public sealed partial class MainForm
{
    private CardListControl? _positionCards;

    private Control BuildPositionCardsPage()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, BackColor = Background };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Background };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        header.Controls.Add(SectionHeader("MES POSITIONS",
            "Pilote (comptant, sans levier) et agents IA (compte à levier). Clic sur une position du pilote : fiche, graphique et vente."), 0, 0);
        var reset = CreateButton("Réinitialiser la simulation…");
        reset.Click += (_, _) => ResetPortfolioWithConfirmation();
        header.Controls.Add(RightButtons(reset), 1, 0);
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(_portfolioSummary, 0, 1);

        _positionCards = new CardListControl
        {
            Dock = DockStyle.Top,
            EmptyText = "Aucune position ouverte. Achetez depuis Marchés, le Top 15, le Conseil IA ou le Mode rapide (argent fictif)."
        };
        _positionCards.CardClicked += card =>
        {
            if (card.Tag is PaperPosition position) OpenPositionDetails(position);
#if NEWUI
            else if (card.Tag is LeveragedPosition leveraged) OpenLeveragedPositionWindow(leveraged);
#else
            else if (card.Tag is LeveragedPosition) { _accountTab = "Agents IA"; ShowPage(AccountsPageIndex); }
#endif
        };
        var scroll = new PagedHost(_positionCards, CardListControl.RowHeight);
        layout.Controls.Add(scroll, 0, 2);
        RefreshPositionCards();
        return layout;
    }

    private void RefreshPositionCards()
    {
        if (_positionCards is null || _positionCards.IsDisposed) return;
        var culture = CultureInfo.CurrentCulture;
        var cards = _portfolio.Positions.Select(position => new CardListControl.Card(
            position.OpenedAt.ToLocalTime().ToString("HH:mm", culture),
            $"{position.Product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase)}   •   PILOTE • ACHAT",
            $"entrée {FormatPrice(position.EntryPrice)} €  •  cours {FormatPrice(position.CurrentPrice)} €" +
            (position.StopPrice > 0 ? $"  •  stop {FormatPrice(position.StopPrice)} €" : "") +
            (position.TargetPrice > 0 ? $"  •  objectif {FormatPrice(position.TargetPrice)} €" : ""),
            position.ProfitLoss >= 0 ? Positive : Negative,
            FormatProfitLoss(position.ProfitLoss),
            position.ProfitLoss >= 0 ? Positive : Negative,
            $"{position.ProfitLossPercent:+0.00 %;-0.00 %}  •  investi {FormatMoney(position.Invested)}",
            (object)position)).ToList();
#if NEWUI
        // Trader IA 3 : aussi les positions de « Mon compte à levier ».
        cards.AddRange(_demoLeverage.Positions.Select(position => new CardListControl.Card(
            position.OpenedAt.ToLocalTime().ToString("HH:mm", culture),
            $"{AssetDisplayName(position.Product)}   •   MON COMPTE À LEVIER • " +
            $"{(position.Side == TradeSide.Long ? "ACHAT" : "VENTE")} x{position.Leverage:0}",
            $"entrée {FormatPrice(position.EntryPrice)} €  •  stop {FormatPrice(position.StopPrice)} €  •  objectif {FormatPrice(position.TargetPrice)} €",
            Gold,
            FormatProfitLoss(position.UnrealizedProfitLoss),
            position.UnrealizedProfitLoss >= 0 ? Positive : Negative,
            "compte à levier (fictif)",
            (object)position)));
#endif
        cards.AddRange(_agentBook.Positions.Select(position => new CardListControl.Card(
            position.OpenedAt.ToLocalTime().ToString("HH:mm", culture),
            $"{position.Product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase)}   •   AGENTS IA • " +
            $"{(position.Side == TradeSide.Long ? "ACHAT" : "VENTE")} x{position.Leverage:0}",
            $"entrée {FormatPrice(position.EntryPrice)} €  •  stop {FormatPrice(position.StopPrice)} €  •  objectif {FormatPrice(position.TargetPrice)} €",
            Gold,
            FormatProfitLoss(position.UnrealizedProfitLoss),
            position.UnrealizedProfitLoss >= 0 ? Positive : Negative,
            "compte des agents IA (fictif)",
            (object)position)));
        _positionCards.SetCards(cards);
    }
}
