using System.Diagnostics;
using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Conseil multi-IA (Trader AI V2) : plusieurs modèles de langage (Gemini, Mistral, Groq gratuits, IA locale Ollama,
/// Claude payant) donnent chacun un avis argumenté, puis votent. Le conseil ne vaut qu'UNE voix parmi les agents.
/// Conseil seulement, argent fictif. Chaque clé est collée dans Paramètres, chiffrée par Windows (DPAPI) dans
/// son propre fichier (ia-&lt;fournisseur&gt;.key), jamais affichée en clair ni journalisée.
/// </summary>
public sealed partial class MainForm
{
    private const string OllamaInstallHelp = "Installe Ollama sur ollama.com puis lance : ollama pull llama3.1:8b";

    private readonly LlmCouncil _council = new();
    private readonly Dictionary<LlmProvider, DateTimeOffset?> _councilJournaled = new();
    private readonly Dictionary<LlmProvider, string> _councilNotes = new();
    private readonly HashSet<LlmProvider> _councilTesting = new();
    private readonly Dictionary<LlmProvider, Label> _councilRowStatus = new();
    private LlmCouncilFileState _councilState = LlmCouncilStore.Default();
    private bool _analystLoaded;
    private int _councilSavedUsage = -1;

    private static string CouncilKeyPath(LlmProvider provider) => LlmCouncilStore.KeyPath(AppPaths.DataRoot, provider);

    // ---------------------------------------------------------------- démarrage et sauvegarde

    /// <summary>
    /// Lit le réglage du conseil (conseil-ia-v2.json). Au premier lancement de la V2, l'ancien agent analyste
    /// (analyste-v1.json + analyste.key) est repris automatiquement comme premier membre.
    /// </summary>
    private void LoadAnalyst()
    {
        if (_analystLoaded) return;
        _analystLoaded = true;
        if (CaptureMode) return;
        try
        {
            var firstV2Start = !File.Exists(LlmCouncilStore.StatePath(AppPaths.DataRoot)) &&
                               File.Exists(LlmCouncilStore.LegacyStatePath(AppPaths.DataRoot));
            _councilState = LlmCouncilStore.LoadOrMigrate(AppPaths.DataRoot);
            foreach (var info in LlmProviderCatalog.All) ApplyCouncilMember(info.Provider);
            if (firstV2Start)
            {
                var kept = _councilState.Members.Where(member => member.Enabled)
                    .Select(member => LabelOf(member.Provider)).ToList();
                AppendJournal(kept.Count > 0
                    ? $"Trader AI V2 : ton ancien agent analyste ({string.Join(", ", kept)}) est repris comme premier membre du conseil multi-IA."
                    : "Trader AI V2 : conseil multi-IA prêt. Ajoute des IA gratuites dans Paramètres.");
            }
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Lecture du conseil multi-IA");
        }
    }

    /// <summary>Crée (ou retire) le client d'une IA d'après son réglage et sa clé enregistrée.</summary>
    private void ApplyCouncilMember(LlmProvider provider)
    {
        var settings = _councilState.For(provider);
        var info = LlmProviderCatalog.Get(provider);
        _councilNotes.Remove(provider);
        try
        {
            if (!settings.Enabled)
            {
                _council.Configure(provider, null);
                return;
            }
            var key = info.NeedsKey ? LlmKeyStore.Load(CouncilKeyPath(provider)) : null;
            if (info.NeedsKey && key is null)
            {
                _council.Configure(provider, null);
                _councilNotes[provider] = "clé manquante : colle-la puis « Tester »";
                return;
            }
            var model = string.IsNullOrWhiteSpace(settings.Model) ? info.DefaultModel : settings.Model;
            var backend = LlmProviderCatalog.CreateBackend(provider, key, model, settings.OllamaUrl);
            _council.Configure(provider, backend, info.DefaultInterval, settings.DailyLimit);
            _council.Member(provider)?.Limiter.Import(settings.UsageDay, settings.Used, DateTimeOffset.UtcNow);
        }
        catch (ArgumentException exception)
        {
            _council.Configure(provider, null);
            _councilNotes[provider] = exception.Message;
        }
    }

    /// <summary>Recopie l'usage du jour de chaque IA dans l'état puis l'enregistre.</summary>
    private void SaveCouncilState()
    {
        if (CaptureMode) return;
        try
        {
            foreach (var provider in _council.Providers)
            {
                var member = _council.Member(provider);
                if (member is null) continue;
                var (day, used) = member.Limiter.Export();
                _councilState = _councilState.With(_councilState.For(provider) with
                {
                    UsageDay = day,
                    Used = used,
                    DailyLimit = member.Limiter.DailyLimit
                });
            }
            LlmCouncilStore.Save(AppPaths.DataRoot, _councilState);
            _councilSavedUsage = CouncilUsedToday();
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Sauvegarde du conseil multi-IA");
        }
    }

    private int CouncilUsedToday() =>
        _council.Providers.Sum(provider => _council.Member(provider)?.Limiter.UsedToday ?? 0);

    private void UpdateCouncilSettings(LlmProvider provider, Func<LlmCouncilMemberSettings, LlmCouncilMemberSettings> change, bool reapply)
    {
        if (reapply) SaveCouncilState(); // garde l'usage du jour avant de recréer le client
        _councilState = _councilState.With(change(_councilState.For(provider)));
        if (reapply) ApplyCouncilMember(provider);
        SaveCouncilState();
    }

    private static string LabelOf(string provider) =>
        Enum.TryParse<LlmProvider>(provider, out var parsed) && parsed != LlmProvider.Aucun ? LlmProviderCatalog.Get(parsed).Label : provider;

    // ---------------------------------------------------------------- vote dans le conseil

    /// <summary>Voix unique du conseil multi-IA pour un marché (abstention sans IA ou sans quorum).</summary>
    private AgentOpinion? AnalystOpinion(string product)
    {
        LoadAnalyst();
        return _council.Enabled ? _council.OpinionFor(product, DateTimeOffset.UtcNow) : null;
    }

    /// <summary>
    /// Demande un avis : le marché affiché en Mode rapide passe en premier ; sinon seulement les candidats
    /// (avis des agents déjà marqué ou favori), pour ne pas gaspiller les quotas gratuits.
    /// </summary>
    private void RequestAnalystIfUseful(string product, HierarchyVerdict hierarchy)
    {
        if (!_council.Enabled || CaptureMode || _controlMode == ControlMode.Manual) return;
        if (DecisionPolicy.IsUsdcOnly(product)) return;
        var urgent = _currentPageIndex == QuickTradePageIndex && product.Equals(_quickProduct, StringComparison.OrdinalIgnoreCase);
        // V2 : on ne demande plus d'avis pour chaque marché qui bouge (les files dépassaient 10 analyses et
        // les avis arrivaient trop tard). Seulement : le marché affiché, BTC et ETH (agent trader) et les favoris.
        var candidate = TrendHold.CryptoProducts.Contains(product, StringComparer.OrdinalIgnoreCase) || _favoriteProducts.Contains(product);
        if (!urgent && !candidate) return;
        _council.Request(product, () => BuildAnalystBrief(product), urgent, DateTimeOffset.UtcNow);
    }

    private LlmMarketBrief? BuildAnalystBrief(string product)
    {
        var known = TraditionalMarkets.TryGet(product, out var asset);
        var ticker = _tickers.FirstOrDefault(item => item.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
        var price = _quotes.TryGetValue(product, out var quote) && quote.Bid > 0 && quote.Ask > 0
            ? (quote.Bid + quote.Ask) / 2
            : ticker?.Price ?? 0;
        var history = _priceHistory.TryGetValue(product, out var prices) ? prices.ToList() : new List<double>();
        if (price <= 0 && history.Count > 0) price = history[^1];
        if (price <= 0) return null;
        var name = known ? asset.Name : AssetDisplayName(product);
        var keywords = NewsAgent.Keywords(product, known ? asset.Name : null);
        var headlines = _news
            .Where(item => NewsAgent.Mentions(item, keywords) && DateTimeOffset.UtcNow - item.PublishedUtc < TimeSpan.FromDays(2))
            .OrderByDescending(item => item.PublishedUtc)
            .Select(item => $"{item.Title} ({item.Source}, {item.PublishedUtc.ToLocalTime():dd/MM HH:mm})")
            .Take(8)
            .ToList();
        var opinions = _lastHierarchy.TryGetValue(product, out var hierarchy)
            ? hierarchy.Final.Opinions.Where(opinion => opinion.Agent != AgentCouncil.AnalystAgent).ToList()
            : new List<AgentOpinion>();
        var open = !known || _assetSnapshots.TryGetValue(product, out var snapshot) && snapshot.IsOpen;
        var label = known ? asset.Class switch
        {
            AssetClass.Action => "action",
            AssetClass.Etf => "ETF",
            AssetClass.MatierePremiere => "matière première",
            AssetClass.Forex => "devise (forex)",
            AssetClass.Indice => "indice boursier",
            AssetClass.MiniContrat => "mini-contrat",
            _ => "crypto"
        } : "crypto";
        return new LlmMarketBrief(product, name, label, price, ticker?.Change24hFraction ?? 0, history,
            DailyCloses(product), opinions, headlines, open, _portfolio.Costs.RoundTripRate, AgentRecordLines());
    }

    /// <summary>Bulletin des agents pour les IA : justes / faux et résultat moyen sur leur horizon.</summary>
    private IReadOnlyList<string> AgentRecordLines()
    {
        var culture = CultureInfo.GetCultureInfo("fr-FR");
        return _agentLearning.Records()
            .Where(record => record.Judged > 0 || record.RecentCount > 0)
            .Select(record =>
            {
                var horizon = _agentLearning.HorizonFor(record.Agent);
                var span = horizon.TotalHours >= 1 ? $"{horizon.TotalHours:0} h" : $"{horizon.TotalMinutes:0} min";
                return $"{record.Agent} (noté à {span}) : {record.Correct} justes, {record.Wrong} faux, " +
                       $"résultat moyen {record.RecentGrossAverage.ToString("+0.00 %;-0.00 %", culture)} sur {record.RecentCount} avis" +
                       (record.Paused ? " — EN PAUSE (perd avant frais)" : "");
            })
            .ToList();
    }

    /// <summary>Minuterie : chaque IA traite au plus une demande, en parallèle, sous son propre limiteur.</summary>
    private async Task PumpAnalystAsync()
    {
        LoadAnalyst();
        if (!_council.Enabled) return;
        await _council.PumpAsync(DateTimeOffset.UtcNow, _lifetimeCts.Token);
        foreach (var provider in _council.Providers)
        {
            var member = _council.Member(provider);
            if (member is null || member.LastSuccess is not { } success) continue;
            if (_councilJournaled.TryGetValue(provider, out var done) && done == success) continue;
            _councilJournaled[provider] = success;
            var latest = member.AllAdvice().FirstOrDefault();
            if (latest is not null)
                AppendJournal($"{LlmProviderCatalog.Get(provider).MemberName} ({latest.Model}) : {ShortName(latest.Product)} → " +
                              $"{LlmCouncilVote.Label(latest.Stance).ToUpperInvariant()} ({latest.Confidence:P0}). {latest.Summary}");
        }
        if (CouncilUsedToday() != _councilSavedUsage) SaveCouncilState();
        RefreshCouncilStatusLabels();
    }

    /// <summary>État lisible d'une IA : désactivée, clé manquante, en pause quota, Ollama éteint…</summary>
    private string CouncilMemberState(LlmProvider provider, DateTimeOffset now)
    {
        var settings = _councilState.For(provider);
        if (!settings.Enabled) return "désactivée";
        if (_councilNotes.TryGetValue(provider, out var note)) return note;
        var member = _council.Member(provider);
        if (member is null) return "non démarrée";
        if (member.Limiter.PausedUntil > now)
            return $"en pause jusqu'à {member.Limiter.PausedUntil.ToLocalTime():HH:mm} — {member.LastStatus}";
        if (member.Limiter.UsedToday >= member.Limiter.DailyLimit)
            return $"plafond du jour atteint ({member.Limiter.DailyLimit} avis), reprise demain";
        if (provider == LlmProvider.Ollama && member.LastStatus.Contains("ne répond pas", StringComparison.OrdinalIgnoreCase))
            return "Ollama éteint : lance l'application Ollama sur ce PC";
        return member.LastStatus;
    }

    private string CouncilMemberUsage(LlmProvider provider)
    {
        var member = _council.Member(provider);
        return member is null ? "" : $"{member.Limiter.UsedToday}/{member.Limiter.DailyLimit} avis aujourd'hui • {member.Pending} en file";
    }

    /// <summary>Une ligne pour l'accueil : IA actives et dernier avis.</summary>
    private string CouncilHomeLine()
    {
        var active = _council.Providers;
        if (active.Count == 0) return "";
        var latest = active
            .SelectMany(provider => (_council.Member(provider)?.AllAdvice() ?? Array.Empty<LlmAdvice>()).Take(1)
                .Select(advice => (Provider: provider, Advice: advice)))
            .OrderByDescending(item => item.Advice.At)
            .FirstOrDefault();
        var used = CouncilUsedToday();
        var head = $"\n    Conseil multi-IA : {active.Count} IA ({string.Join(", ", active.Select(provider => LlmProviderCatalog.Get(provider).MemberName))})";
        return latest.Advice is null
            ? head + $" • {used} avis aujourd'hui • premier avis en préparation"
            : head + $" • dernier : {LlmProviderCatalog.Get(latest.Provider).MemberName} sur {ShortName(latest.Advice.Product)} → " +
              $"{LlmCouncilVote.Label(latest.Advice.Stance).ToUpperInvariant()} ({latest.Advice.Confidence:P0}) à {latest.Advice.At.ToLocalTime():HH:mm} • {used} avis aujourd'hui";
    }

    // ---------------------------------------------------------------- encart « Conseil multi-IA » (Mode rapide)

    private Label? _quickCouncilTitle;
    private Label? _quickCouncilBody;
    private Panel? _quickCouncilPanel;

    /// <summary>Encart affiché dans la fiche du marché ouvert en Mode rapide.</summary>
    private Control BuildQuickCouncilPanel()
    {
        _quickCouncilPanel = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = PanelColor, Padding = new Padding(10, 6, 6, 6) };
        _quickCouncilBody = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Foreground,
            Font = new Font("Segoe UI", 9f),
            AutoEllipsis = true,
            Text = "…"
        };
        _quickCouncilTitle = new Label
        {
            Dock = DockStyle.Top,
            Height = 22,
            ForeColor = Gold,
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
            AutoEllipsis = true,
            Text = "CONSEIL MULTI-IA"
        };
        _quickCouncilPanel.Controls.Add(_quickCouncilBody);
        _quickCouncilPanel.Controls.Add(_quickCouncilTitle);
        // La hauteur suit le texte réellement affiché (lignes longues repliées) : plus rien n'est coupé.
        _quickCouncilPanel.Resize += (_, _) => FitQuickCouncilHeight();
        UpdateQuickCouncil();
        return _quickCouncilPanel;
    }

    private void UpdateQuickCouncil()
    {
        if (_quickCouncilPanel is null || _quickCouncilPanel.IsDisposed || _quickCouncilTitle is null || _quickCouncilBody is null) return;
        LoadAnalyst();
        var (title, color, lines) = CouncilCard(_quickProduct, DateTimeOffset.UtcNow);
        _quickCouncilTitle.Text = title;
        _quickCouncilTitle.ForeColor = color;
        _quickCouncilBody.Text = string.Join("\n", lines);
        // Détail complet (résumés et risques entiers) au survol.
        _toolTip.SetToolTip(_quickCouncilBody, string.Join("\n", CouncilCard(_quickProduct, DateTimeOffset.UtcNow, full: true).Lines));
        FitQuickCouncilHeight();
    }

    private void FitQuickCouncilHeight()
    {
        if (_quickCouncilPanel is null || _quickCouncilPanel.IsDisposed || _quickCouncilBody is null) return;
        var width = Math.Max(120, _quickCouncilPanel.ClientSize.Width - _quickCouncilPanel.Padding.Horizontal - 4);
        var text = string.IsNullOrEmpty(_quickCouncilBody.Text) ? " " : _quickCouncilBody.Text;
        var measured = TextRenderer.MeasureText(text, _quickCouncilBody.Font, new Size(width, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        var height = Math.Min(22 + _quickCouncilPanel.Padding.Vertical + measured.Height + 6, 260);
        if (_quickCouncilPanel.Height != height) _quickCouncilPanel.Height = height;
    }

    /// <summary>Titre (verdict), couleur et lignes de l'encart : accord, désaccord, puis une ligne par IA.</summary>
    private (string Title, Color Color, List<string> Lines) CouncilCard(string product, DateTimeOffset now, bool full = false)
    {
        var lines = new List<string>();
        if (!AiAssistVisible)
            return ("CONSEIL MULTI-IA : en retrait (contrôle manuel)", Muted, lines);
        if (!_council.Enabled)
        {
            var waiting = _councilState.Members.Where(member => member.Enabled).ToList();
            lines.Add(waiting.Count == 0
                ? "Aucune IA active. Paramètres → « Conseil multi-IA » : Gemini, Mistral, Groq, OpenRouter ou Ollama, gratuits."
                : string.Join(" • ", waiting.Select(member => $"{LabelOf(member.Provider)} : " +
                    CouncilMemberState(Enum.Parse<LlmProvider>(member.Provider), now))));
            return ("CONSEIL MULTI-IA : éteint", Muted, lines);
        }
        var verdict = _council.Verdict(product, now);
        var culture = CultureInfo.CurrentCulture;
        var title = "CONSEIL MULTI-IA : " + (!verdict.Quorum
            ? "en attente d'avis"
            : verdict.Stance == AgentStance.Neutral
                ? "ATTENDRE"
                : $"{LlmCouncilVote.Label(verdict.Stance).ToUpperInvariant()} (force {verdict.Strength.ToString("P0", culture)})");
        var agreeing = (int)Math.Round(verdict.Agreement * verdict.Responded);
        var accord = verdict.Responded == 0
            ? $"Accord : aucune IA n'a encore donné d'avis récent ({verdict.Configured} active(s))"
            : $"Accord : {agreeing}/{verdict.Responded} IA" +
              (verdict.Configured > verdict.Responded ? $" ({verdict.Configured - verdict.Responded} sans avis récent)" : "");
        if (verdict.Disagreement) accord += " • ⚠ DÉSACCORD : achat contre vente, le conseil attend";
        lines.Add(accord);
        foreach (var member in verdict.Members)
        {
            var name = member.Name;
            var advice = member.Advice;
            if (advice is not null && member.Fresh)
            {
                // Encart compact : résumé court ; le texte entier (avec le risque) est dans l'info-bulle.
                var text = $"• {name} : {LlmCouncilVote.Label(advice.Stance)} {advice.Confidence.ToString("P0", culture)} — {Shorten(advice.Summary, full ? 400 : 60)}";
                if (full && !string.IsNullOrWhiteSpace(advice.Risk)) text += $" • risque : {advice.Risk}";
                lines.Add(text);
            }
            else
            {
                var state = CouncilMemberState(member.Provider, now);
                lines.Add(advice is null
                    ? $"• {name} : {state}"
                    : $"• {name} : avis trop ancien ({advice.At.ToLocalTime():HH:mm}) • {state}");
            }
        }
        var color = !verdict.Quorum || verdict.Stance == AgentStance.Neutral ? (verdict.Disagreement ? Warning : Gold) : StanceColor(verdict.Stance);
        return (title, color, lines);
    }

    private static string Shorten(string text, int length)
    {
        var flat = (text ?? "").Replace('\n', ' ').Trim();
        return flat.Length <= length ? flat : flat[..(length - 1)].TrimEnd() + "…";
    }

    // ---------------------------------------------------------------- Paramètres : une ligne par IA

    private int _settingsTab;

    private Control BuildAnalystSettings()
    {
        LoadAnalyst();
        _councilRowStatus.Clear();
        var host = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = PanelColor, Padding = new Padding(12, 4, 12, 8) };
        var intro = new Label
        {
            Dock = DockStyle.Top,
            Height = 40,
            ForeColor = Muted,
            Text = "Coche les IA à consulter. Chacune donne son avis, puis elles votent : le conseil ne compte que pour UNE voix " +
                   "parmi les agents. Les clés restent chiffrées sur ce PC. Argent fictif, aucun ordre réel."
        };
        // Dock = Top empile à l'envers : on ajoute la dernière IA en premier.
        foreach (var info in LlmProviderCatalog.All.Reverse()) host.Controls.Add(BuildCouncilRow(info));
        host.Controls.Add(intro);
        return host;
    }

    private Control BuildCouncilRow(LlmProviderInfo info)
    {
        var provider = info.Provider;
        var settings = _councilState.For(provider);
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 112,
            ColumnCount = 5,
            RowCount = 3,
            BackColor = PanelColor,
            Padding = new Padding(0, 6, 0, 6),
            Margin = Padding.Empty
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 31));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14));
        row.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        row.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var enabled = new CheckBox
        {
            Text = $"{info.Label} — {(info.Free ? "gratuit" : "payant")}",
            Checked = settings.Enabled,
            ForeColor = info.Free ? Foreground : Warning,
            Font = new Font("Segoe UI Semibold", 9.5f),
            Dock = DockStyle.Fill,
            AutoEllipsis = true
        };
        var model = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, BackColor = PanelColor2, ForeColor = Foreground, FlatStyle = FlatStyle.Flat, Dock = DockStyle.Fill };
        foreach (var suggested in info.SuggestedModels) model.Items.Add(suggested);
        model.Text = string.IsNullOrWhiteSpace(settings.Model) ? info.DefaultModel : settings.Model;
        var limit = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 5_000,
            Value = Math.Clamp(settings.DailyLimit, 1, 5_000),
            BackColor = PanelColor2,
            ForeColor = Foreground,
            Dock = DockStyle.Fill
        };
        var test = CreateButton("Tester", true);
        test.Dock = DockStyle.Fill;
        var clear = CreateButton(info.NeedsKey ? "Effacer la clé" : "Modèles");
        clear.Dock = DockStyle.Fill;

        // Ligne 2 : clé (ou adresse locale d'Ollama) et lien d'inscription.
        var secretLabel = new Label
        {
            Text = info.NeedsKey ? "Clé API" : "Adresse (ce PC)",
            ForeColor = Muted,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        var secret = new TextBox
        {
            BackColor = PanelColor2,
            ForeColor = Foreground,
            BorderStyle = BorderStyle.FixedSingle,
            Dock = DockStyle.Fill
        };
        if (info.NeedsKey)
        {
            secret.UseSystemPasswordChar = true;
            secret.PlaceholderText = LlmKeyStore.Load(CouncilKeyPath(provider)) is { } saved
                ? $"clé enregistrée ({LlmKeyStore.Mask(saved)})"
                : "colle ta clé ici";
        }
        else
        {
            secret.Text = settings.OllamaUrl ?? LlmProviderCatalog.OllamaDefaultUrl;
        }
        var link = new LinkLabel
        {
            Text = info.Free
                ? info.NeedsKey ? "Obtenir une clé gratuite ↗" : "Télécharger Ollama ↗"
                : "Console Anthropic ↗",
            LinkColor = Accent,
            ActiveLinkColor = Gold,
            VisitedLinkColor = Accent,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        link.LinkClicked += (_, _) => OpenExternalLink(info.SignupUrl);

        var status = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Muted,
            AutoEllipsis = true,
            Font = new Font("Segoe UI", 8.5f),
            Text = CouncilRowText(provider)
        };
        _councilRowStatus[provider] = status;

        row.Controls.Add(enabled, 0, 0);
        row.Controls.Add(model, 1, 0);
        row.Controls.Add(limit, 2, 0);
        row.Controls.Add(test, 3, 0);
        row.Controls.Add(clear, 4, 0);
        row.Controls.Add(secretLabel, 0, 1);
        row.Controls.Add(secret, 1, 1);
        row.SetColumnSpan(secret, 2);
        row.Controls.Add(link, 3, 1);
        row.SetColumnSpan(link, 2);
        row.Controls.Add(status, 0, 2);
        row.SetColumnSpan(status, 5);
        var tips = new ToolTip();
        tips.SetToolTip(limit, "Avis maximum par jour pour cette IA (reste sous le quota gratuit).");
        tips.SetToolTip(model, info.Note);

        var loading = true;
        enabled.CheckedChanged += (_, _) =>
        {
            if (loading) return;
            UpdateCouncilSettings(provider, current => current with { Enabled = enabled.Checked }, reapply: true);
            AppendJournal(enabled.Checked
                ? $"Conseil multi-IA : {info.Label} activée (conseil seulement, argent fictif)."
                : $"Conseil multi-IA : {info.Label} désactivée.");
            status.Text = CouncilRowText(provider);
        };
        void ModelChosen()
        {
            if (loading) return;
            var chosen = model.Text.Trim();
            if (chosen.Length == 0 || chosen == _councilState.For(provider).Model) return;
            UpdateCouncilSettings(provider, current => current with { Model = chosen }, reapply: true);
            status.Text = CouncilRowText(provider);
        }
        model.SelectedIndexChanged += (_, _) => ModelChosen();
        model.Leave += (_, _) => ModelChosen();
        limit.ValueChanged += (_, _) =>
        {
            if (loading) return;
            var value = (int)limit.Value;
            if (_council.Member(provider) is { } member) member.Limiter.DailyLimit = value;
            UpdateCouncilSettings(provider, current => current with { DailyLimit = value }, reapply: false);
            status.Text = CouncilRowText(provider);
        };
        if (!info.NeedsKey)
        {
            secret.Leave += (_, _) =>
            {
                if (loading) return;
                try
                {
                    var url = OllamaBackend.NormalizeUrl(secret.Text);
                    if (url == _councilState.For(provider).OllamaUrl) return;
                    UpdateCouncilSettings(provider, current => current with { OllamaUrl = url }, reapply: true);
                    status.Text = CouncilRowText(provider);
                }
                catch (ArgumentException exception)
                {
                    status.Text = "✗ " + exception.Message;
                    status.ForeColor = Negative;
                }
            };
        }

        test.Click += async (_, _) =>
        {
            if (!_councilTesting.Add(provider)) return;
            test.Enabled = false;
            status.ForeColor = Muted;
            status.Text = provider == LlmProvider.Ollama ? "Recherche des modèles installés dans Ollama…" : "Test de la clé en cours…";
            try
            {
                var typed = info.NeedsKey ? secret.Text.Trim() : "";
                var key = info.NeedsKey ? typed.Length > 0 ? typed : LlmKeyStore.Load(CouncilKeyPath(provider)) : null;
                if (info.NeedsKey && string.IsNullOrWhiteSpace(key))
                {
                    status.Text = "Colle d'abord ta clé dans le champ « Clé API » (lien ci-dessus pour en obtenir une).";
                    return;
                }
                var url = provider == LlmProvider.Ollama ? OllamaBackend.NormalizeUrl(secret.Text) : null;
                var (models, chosen, detail) = await TestCouncilMemberAsync(provider, key, model.Text.Trim(), url);
                loading = true;
                model.Items.Clear();
                foreach (var name in models.Count > 0 ? models : info.SuggestedModels) model.Items.Add(name);
                model.Text = chosen;
                loading = false;
                if (info.NeedsKey && typed.Length > 0)
                {
                    LlmKeyStore.Save(CouncilKeyPath(provider), typed);
                    secret.Text = "";
                    secret.PlaceholderText = $"clé enregistrée ({LlmKeyStore.Mask(typed)})";
                }
                UpdateCouncilSettings(provider, current => current with { Enabled = true, Model = chosen, OllamaUrl = url ?? current.OllamaUrl },
                    reapply: true);
                loading = true;
                enabled.Checked = true;
                loading = false;
                AppendJournal($"Conseil multi-IA : {info.Label} testée et activée ({chosen}). Conseil seulement, argent fictif.");
                status.ForeColor = Positive;
                status.Text = "✓ " + detail + " " + CouncilRowText(provider);
            }
            catch (LlmCallException exception)
            {
                status.ForeColor = Negative;
                status.Text = "✗ " + (provider == LlmProvider.Ollama && !exception.BadKey
                    ? "Ollama n'est pas lancé (ou pas installé). " + OllamaInstallHelp
                    : exception.Message);
            }
            catch (ArgumentException exception)
            {
                status.ForeColor = Negative;
                status.Text = "✗ " + exception.Message;
            }
            catch (Exception exception)
            {
                AppLog.Write(exception, $"Test de {info.Label}");
                status.ForeColor = Negative;
                status.Text = provider == LlmProvider.Ollama
                    ? "✗ Ollama ne répond pas. " + OllamaInstallHelp
                    : "✗ Test impossible (réseau ou clé). Vérifie la clé et la connexion.";
            }
            finally
            {
                loading = false;
                _councilTesting.Remove(provider);
                test.Enabled = true;
            }
        };

        clear.Click += (_, _) =>
        {
            if (!info.NeedsKey)
            {
                test.PerformClick(); // Ollama : « Modèles » relit les modèles installés.
                return;
            }
            if (ButtonTestMode)
            {
                status.Text = "Test des boutons : la clé est conservée.";
                return;
            }
            try
            {
                LlmKeyStore.Delete(CouncilKeyPath(provider));
            }
            catch (Exception exception)
            {
                AppLog.Write(exception, $"Effacement de la clé {info.Label}");
            }
            UpdateCouncilSettings(provider, current => current with { Enabled = false }, reapply: true);
            loading = true;
            enabled.Checked = false;
            loading = false;
            secret.Text = "";
            secret.PlaceholderText = "colle ta clé ici";
            status.ForeColor = Muted;
            status.Text = $"Clé {info.Label} effacée de ce PC. IA désactivée.";
        };
        loading = false;
        return row;
    }

    private string CouncilRowText(LlmProvider provider)
    {
        var usage = CouncilMemberUsage(provider);
        var state = CouncilMemberState(provider, DateTimeOffset.UtcNow);
        return usage.Length == 0 ? "État : " + state : $"État : {state}  •  {usage}";
    }

    private void RefreshCouncilStatusLabels()
    {
        foreach (var (provider, label) in _councilRowStatus)
        {
            if (label.IsDisposed || _councilTesting.Contains(provider)) continue;
            if (label.Text.StartsWith("✓", StringComparison.Ordinal) || label.Text.StartsWith("✗", StringComparison.Ordinal)) continue;
            label.Text = CouncilRowText(provider);
        }
        UpdateQuickCouncil();
    }

    /// <summary>
    /// Vérifie une IA sans consommer son quota d'avis quand c'est possible : liste des modèles de la clé
    /// (Gemini, Mistral, Groq) ou des modèles installés (Ollama). Claude : un très court message de test.
    /// Renvoie la liste des modèles, le modèle retenu et un détail à afficher.
    /// </summary>
    private async Task<(IReadOnlyList<string> Models, string Chosen, string Detail)> TestCouncilMemberAsync(
        LlmProvider provider, string? key, string wanted, string? ollamaUrl)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var info = LlmProviderCatalog.Get(provider);
        string Pick(IReadOnlyList<string> models, string? fallback = null) =>
            wanted.Length > 0 && models.Contains(wanted) ? wanted
            : fallback is not null && models.Contains(fallback) ? fallback
            : models.Contains(info.DefaultModel) ? info.DefaultModel
            : models.Count > 0 ? models[0] : wanted.Length > 0 ? wanted : info.DefaultModel;
        switch (provider)
        {
            case LlmProvider.Gemini:
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                var all = await GeminiBackend.ListModelsAsync(key!, http, timeout.Token);
                var models = all.Where(name => name.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)).ToList();
                var chosen = Pick(models, GeminiBackend.PickModel(models));
                return (models, chosen, $"Clé valide, {models.Count} modèle(s) Gemini. Modèle : {chosen}.");
            }
            case LlmProvider.OpenRouter:
            {
                var start = wanted.Length > 0 && LlmProviderCatalog.IsFreeOpenRouterModel(wanted) ? wanted : info.DefaultModel;
                using var backend = (OpenAiCompatibleBackend)LlmProviderCatalog.CreateBackend(provider, key, start);
                await backend.CheckKeyAsync(timeout.Token);
                var models = (await backend.ListModelsAsync(timeout.Token)).Where(LlmProviderCatalog.IsFreeOpenRouterModel).ToList();
                if (models.Count == 0) models = info.SuggestedModels.ToList();
                var chosen = Pick(models);
                return (models, chosen, $"Clé valide, {models.Count} modèle(s) gratuit(s). Modèle : {chosen}.");
            }
            case LlmProvider.Mistral or LlmProvider.Groq:
            {
                using var backend = (OpenAiCompatibleBackend)LlmProviderCatalog.CreateBackend(provider, key, info.DefaultModel);
                var models = await backend.ListModelsAsync(timeout.Token);
                var chosen = Pick(models);
                return (models, chosen, $"Clé valide, {models.Count} modèle(s). Modèle : {chosen}.");
            }
            case LlmProvider.Ollama:
            {
                using var backend = new OllamaBackend(info.DefaultModel, ollamaUrl);
                var models = await backend.ListModelsAsync(timeout.Token);
                if (models.Count == 0)
                    throw new LlmCallException("Ollama tourne mais aucun modèle n'est installé. Lance : ollama pull llama3.1:8b", badKey: true);
                var chosen = Pick(models);
                return (models, chosen, $"Ollama répond, {models.Count} modèle(s) installé(s). Modèle : {chosen}.");
            }
            default:
            {
                var models = LlmAnalyst.ClaudeModels.Select(item => item.Id).ToList();
                var chosen = Pick(models);
                using var backend = new ClaudeBackend(key!, chosen);
                var answer = await backend.CompleteAsync("Tu réponds uniquement en JSON.",
                    "Test de connexion : réponds {\"avis\":\"ATTENDRE\",\"confiance\":0}.", timeout.Token);
                if (LlmAnalystPrompt.Parse("TEST", answer, DateTimeOffset.UtcNow, chosen) is null)
                    throw new LlmCallException("Claude a répondu, mais pas dans le format attendu.");
                return (models, chosen, $"Clé valide. Modèle : {chosen}.");
            }
        }
    }

    private void OpenExternalLink(string url)
    {
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Ouverture d'un lien d'inscription");
        }
    }

    private Control BuildAnalystHelp() => TextPanel(
        "IA GRATUITES — une clé par site (2 minutes chacune) :\n\n" +
        "• Gemini : aistudio.google.com/apikey → « Créer une clé API » (commence par AIza…). Environ 20 avis par jour.\n" +
        "• Mistral : console.mistral.ai → offre « Experiment » gratuite → « API Keys » → « Create new key ».\n" +
        "• Groq : console.groq.com/keys → « Create API Key » (commence par gsk_…).\n" +
        "• OpenRouter : openrouter.ai/keys → « Create Key » (commence par sk-or-…). Seuls les modèles gratuits « :free » sont utilisés, " +
        "environ 50 avis par jour, aucun crédit à acheter.\n" +
        "• Ollama (IA locale, sans compte ni quota) : installe Ollama depuis ollama.com, puis dans un terminal :\n" +
        "   ollama pull llama3.1:8b\n" +
        "   Laisse Ollama lancé, puis « Tester » : les modèles installés apparaissent.\n\n" +
        "Colle la clé, clique « Tester » : l'IA est vérifiée sans consommer d'avis, puis activée. " +
        "Les IA ne reçoivent que des prix, des titres d'actualité et l'avis des agents, jamais tes comptes. " +
        "Avec les offres gratuites, les fournisseurs peuvent utiliser ces échanges pour améliorer leurs produits.\n\n" +
        "Claude (console.anthropic.com) : payant à l'usage, facultatif.\n" +
        "Le conseil conseille seulement : argent fictif, aucun ordre réel.");
}
