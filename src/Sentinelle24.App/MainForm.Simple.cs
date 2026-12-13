using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Trader IA en simple : une phrase « que faire maintenant », un guide de premier lancement
/// en 4 étapes et des explications au survol, sans jargon.
/// </summary>
public sealed partial class MainForm
{
    private bool _guideSeen;
    private Label? _whatToDoHeadline;
    private Label? _whatToDoDetail;
    private Label? _simpleMoreLabel;

    private static readonly Dictionary<int, string> MenuHelp = new()
    {
        [13] = "Le résumé : ton argent fictif et ce que conseillent les agents.",
        [14] = "Tous les marchés (crypto, actions, forex…) : acheter ou vendre en un clic, en argent fictif.",
        [18] = "Pour chaque marché : acheter, vendre ou attendre, avec les raisons en clair.",
        [7] = "Ce que tu possèdes (toi et les agents) et combien tu gagnes ou perds.",
        [20] = "Les nouvelles des marchés. Un clic ouvre l'article.",
        [12] = "Le mode d'emploi en quelques lignes.",
        [19] = "Les 15 cryptos les mieux classées en ce moment.",
        [15] = "Graphique en direct pour acheter ou vendre très vite.",
        [21] = "Comment les agents IA s'organisent pour décider.",
        [16] = "Ce que les agents surveillent en direct et pourquoi ils attendent.",
        [17] = "Compte démo, compte des agents IA et compte réel (verrouillé).",
        [11] = "Réglages : montant des ordres, agents, sécurité."
    };

    private static string Plain(AgentStance stance) => stance switch
    {
        AgentStance.Buy => "ACHETER",
        AgentStance.Sell => "VENDRE",
        _ => "ATTENDRE"
    };

    /// <summary>La phrase principale de l'accueil : ce que conseillent les agents, en clair.</summary>
    private (string Headline, string Detail, Color Color) WhatToDo()
    {
        if (_emergencyActive)
            return ("Arrêt d'urgence actif : plus aucun achat.", "Les positions restent surveillées. Désactive l'arrêt d'urgence dans Paramètres pour reprendre.", Negative);
        var held = _portfolio.Positions.Select(position => position.Product)
            .Concat(_demoLeverage.Positions.Select(position => position.Product))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var verdicts = _lastHierarchy.ToList();
        var sellHeld = verdicts
            .Where(pair => held.Contains(pair.Key) && pair.Value.Final.Stance == AgentStance.Sell)
            .OrderByDescending(pair => -pair.Value.FinalScore)
            .FirstOrDefault();
        string positions = held.Count == 0
            ? "Tu n'as aucune position ouverte."
            : $"Tu as {held.Count} position(s) ouverte(s).";
        const string fictitious = " Argent fictif.";
        if (sellHeld.Key is not null)
            return ($"Conseil des agents : VENDRE {AssetDisplayName(sellHeld.Key)}",
                "Tu possèdes ce marché et les agents pensent qu'il va baisser. Ouvre « Mes positions » pour vendre." + fictitious, Negative);
        var bestBuy = verdicts
            .Where(pair => pair.Value.Final.Stance == AgentStance.Buy)
            .OrderByDescending(pair => pair.Value.FinalScore)
            .FirstOrDefault();
        if (bestBuy.Key is not null)
            return ($"Conseil des agents : ACHETER {AssetDisplayName(bestBuy.Key)}",
                $"Confiance {bestBuy.Value.FinalScore:P0}. {positions} « Voir le conseil » explique pourquoi." + fictitious, Positive);
        if (verdicts.Count == 0)
            return ("Les agents étudient les marchés…", "Le premier avis arrive dans une minute environ." + fictitious, Gold);
        return ("Conseil des agents : ATTENDRE",
            $"Aucun marché n'est assez sûr pour l'instant. {positions}", Gold);
    }

    private Control BuildWhatToDoCard()
    {
        var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = PanelColor, Margin = new Padding(0, 6, 12, 6), Padding = new Padding(18, 10, 12, 8) };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 380));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "QUE FAIRE MAINTENANT ?",
            ForeColor = Muted,
            Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold)
        }, 0, 0);
        var text = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor };
        _whatToDoDetail = new Label { Dock = DockStyle.Fill, ForeColor = Foreground, Font = new Font("Segoe UI", 11f), Padding = new Padding(0, 6, 0, 0) };
        _whatToDoHeadline = new Label { Dock = DockStyle.Top, Height = 40, Font = new Font("Segoe UI Semibold", 16f, FontStyle.Bold), AutoEllipsis = true };
        text.Controls.Add(_whatToDoDetail);
        text.Controls.Add(_whatToDoHeadline);
        card.Controls.Add(text, 0, 1);
        var advice = CreateButton("◆  Voir le conseil", true);
        advice.Height = 40;
        advice.Click += (_, _) => NavigateSidebar(AdvicePageIndex);
        var markets = CreateButton("⇅  Ouvrir les marchés", false);
        markets.Height = 40;
        markets.Click += (_, _) => NavigateSidebar(MarketsPageIndex);
        var buttons = RightButtons(markets, advice);
        card.Controls.Add(buttons, 1, 1);
        UpdateWhatToDo();
        return card;
    }

    private void UpdateWhatToDo()
    {
        if (_whatToDoHeadline is null || _whatToDoHeadline.IsDisposed || _whatToDoDetail is null) return;
        var (headline, detail, color) = WhatToDo();
        _whatToDoHeadline.Text = headline;
        _whatToDoHeadline.ForeColor = color;
        _whatToDoDetail.Text = detail;
    }

    private Control BuildWelcomeGuide()
    {
        var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 2, BackColor = Color.FromArgb(20, 30, 22), Margin = new Padding(0, 6, 12, 6), Padding = new Padding(16, 8, 12, 8) };
        for (var index = 0; index < 4; index++) card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var title = new Label { Dock = DockStyle.Fill, Text = "BIENVENUE — TRADER IA EN 4 ÉTAPES", ForeColor = Gold, Font = new Font("Segoe UI Semibold", 11f, FontStyle.Bold) };
        card.Controls.Add(title, 0, 0);
        card.SetColumnSpan(title, 5);
        var steps = new[]
        {
            "1. Regarde la phrase « Que faire maintenant ? » : c'est l'avis des agents IA.",
            "2. Va dans MARCHÉS, onglet ★ FAVORIS : clique l'étoile pour suivre un marché.",
            "3. Pour essayer, clique ACHETER ou VENDRE : tout est en argent fictif.",
            "4. Suis tes gains et pertes dans MES POSITIONS. Le compte réel reste verrouillé."
        };
        for (var index = 0; index < steps.Length; index++)
            card.Controls.Add(new Label { Dock = DockStyle.Fill, Text = steps[index], ForeColor = Foreground, Font = new Font("Segoe UI", 10.5f), Padding = new Padding(0, 2, 12, 0) }, index, 1);
        var ok = CreateButton("J'ai compris", true);
        ok.Height = 40;
        ok.Click += (_, _) =>
        {
            _guideSeen = true;
            SaveLeverageState();
            ShowPage(SimpleHomePageIndex);
        };
        card.Controls.Add(RightButtons(ok), 4, 1);
        return card;
    }

    private void ShowWelcomeGuideAgain()
    {
#if NEWUI
        // Trader IA 3 : le guide s'ouvre ici, l'accueil garde sa place pour l'argent et les positions.
        if (ButtonTestMode) return;
        MessageBox.Show(this,
            "1. ACCUEIL : ton argent sur tous les comptes, tes portefeuilles et tes positions ouvertes.\n\n" +
            "2. Plus bas, les 3 meilleures occasions selon les agents IA, avec leurs votes et leur fiabilité.\n\n" +
            "3. Clique Acheter ou Vendre : une fenêtre montre la mise, le levier, le stop loss et le take profit avant de confirmer.\n\n" +
            "4. Clique une position pour voir sa fiche et la fermer.\n\n" +
            "Tout est en argent fictif. Le compte Coinbase réel reste verrouillé.",
            "Trader IA 3 en 4 étapes", MessageBoxButtons.OK, MessageBoxIcon.Information);
#else
        _guideSeen = false;
        ShowPage(SimpleHomePageIndex);
#endif
    }

    private void ApplyMenuHelp()
    {
        foreach (var button in _simpleNavButtons)
            if (button.Tag is int page && MenuHelp.TryGetValue(page, out var help))
                _toolTip.SetToolTip(button, help);
    }

    private const string PlainHelpText =
        "TRADER IA EN 4 ÉTAPES\n\n" +
        "1. L'ACCUEIL te dit en une phrase ce que conseillent les agents IA : acheter, vendre ou attendre.\n" +
        "2. MARCHÉS montre tous les marchés. Clique l'étoile ☆ pour mettre un marché dans tes FAVORIS.\n" +
        "3. ACHETER ou VENDRE ouvre une position en argent fictif. Le stop loss coupe la perte, le take profit encaisse le gain.\n" +
        "4. MES POSITIONS montre ce que tu possèdes et combien tu gagnes ou perds.\n\n" +
        "LES MOTS UTILES\n\n" +
        "• Argent fictif : de l'argent pour s'entraîner, sur les vrais prix. Aucun vrai euro n'est utilisé.\n" +
        "• Agents IA : de petits programmes qui étudient chacun un indice (tendance, acheteurs/vendeurs, actualité…) puis votent.\n" +
        "• Confiance : à quel point les agents sont d'accord entre eux (0 à 100 %).\n" +
        "• Prix repère : au-dessus, le marché a plutôt tendance à monter ; en dessous, à baisser.\n" +
        "• 24/7 : les marchés qu'on peut acheter maintenant (les cryptos sont ouvertes jour et nuit).\n" +
        "• Mini-contrats : de petits contrats sur les indices, l'or ou le pétrole.\n\n" +
        "POUR ALLER PLUS LOIN\n\n" +
        "Top 15, Mode rapide, Équipe IA, Moniteur IA, Comptes et Paramètres sont en bas du menu, sous « Plus d'outils ». Tu n'en as pas besoin pour commencer.\n" +
        "Passe la souris sur un bouton du menu pour savoir à quoi il sert.\n\n" +
        "SÉCURITÉ\n\n" +
        "Aucun ordre réel n'est envoyé : le compte réel reste verrouillé tant que tu ne le décides pas. Un avis des agents n'est jamais une garantie.";
}
