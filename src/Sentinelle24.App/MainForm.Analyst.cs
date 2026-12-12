using System.Text.Json;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Agent analyste IA : un vrai modèle de langage (Google Gemini, gratuit, ou Claude) donne un deuxième avis
/// argumenté sur les marchés regardés et sur les meilleurs candidats. Conseil seulement, argent fictif.
/// La clé est collée par l'utilisateur dans Paramètres, chiffrée par Windows (DPAPI), jamais affichée ni journalisée.
/// </summary>
public sealed partial class MainForm
{
    private sealed record AnalystFileState(string? Provider, string? Model, int DailyLimit, bool PreferLite, string? UsageDay, int Used);

    private static readonly TimeSpan GeminiInterval = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ClaudeInterval = TimeSpan.FromMinutes(1);
    private const int GeminiDefaultDailyLimit = 20;
    private const int ClaudeDefaultDailyLimit = 100;

    private readonly LlmAnalyst _analyst = new(new LlmRateLimiter(GeminiInterval, GeminiDefaultDailyLimit));
    private LlmProvider _analystProvider = LlmProvider.Aucun;
    private string _analystModel = "";
    private bool _analystPreferLite;
    private bool _analystLoaded;
    private bool _analystTesting;

    private static string AnalystStatePath => Path.Combine(AppPaths.DataRoot, "analyste-v1.json");
    private static string AnalystKeyPath => Path.Combine(AppPaths.DataRoot, "analyste.key");

    // ---------------------------------------------------------------- démarrage et sauvegarde

    private void LoadAnalyst()
    {
        if (_analystLoaded) return;
        _analystLoaded = true;
        if (CaptureMode) return;
        try
        {
            if (!File.Exists(AnalystStatePath)) return;
            var state = JsonSerializer.Deserialize<AnalystFileState>(File.ReadAllText(AnalystStatePath), JsonFiles.Compact);
            if (state is null) return;
            _analystProvider = Enum.TryParse<LlmProvider>(state.Provider, out var provider) ? provider : LlmProvider.Aucun;
            _analystModel = state.Model ?? "";
            _analystPreferLite = state.PreferLite;
            ApplyAnalystLimits(state.DailyLimit);
            _analyst.Limiter.Import(state.UsageDay, state.Used, DateTimeOffset.UtcNow);
            var key = LlmKeyStore.Load(AnalystKeyPath);
            if (key is not null && _analystProvider != LlmProvider.Aucun && _analystModel.Length > 0)
                _analyst.Configure(_analystProvider, CreateAnalystBackend(_analystProvider, key, _analystModel));
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Lecture de l'agent analyste");
        }
    }

    private void SaveAnalystState()
    {
        if (CaptureMode) return;
        try
        {
            Directory.CreateDirectory(AppPaths.DataRoot);
            var (day, used) = _analyst.Limiter.Export();
            var state = new AnalystFileState(_analystProvider.ToString(), _analystModel, _analyst.Limiter.DailyLimit, _analystPreferLite, day, used);
            var temporary = AnalystStatePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(state, JsonFiles.Indented));
            File.Move(temporary, AnalystStatePath, true);
        }
        catch (Exception exception)
        {
            AppLog.Write(exception, "Sauvegarde de l'agent analyste");
        }
    }

    private void ApplyAnalystLimits(int dailyLimit)
    {
        _analyst.Limiter.MinimumInterval = _analystProvider == LlmProvider.Claude ? ClaudeInterval : GeminiInterval;
        _analyst.Limiter.DailyLimit = Math.Clamp(dailyLimit <= 0
            ? _analystProvider == LlmProvider.Claude ? ClaudeDefaultDailyLimit : GeminiDefaultDailyLimit
            : dailyLimit, 1, 1_000);
    }

    private static ILlmBackend CreateAnalystBackend(LlmProvider provider, string key, string model) =>
        provider == LlmProvider.Claude ? new ClaudeBackend(key, model) : new GeminiBackend(key, model);

    // ---------------------------------------------------------------- vote dans le conseil

    /// <summary>Voix de l'analyste pour un marché (abstention sans clé ou sans avis récent).</summary>
    private AgentOpinion? AnalystOpinion(string product)
    {
        LoadAnalyst();
        return _analyst.Enabled ? _analyst.OpinionFor(product, DateTimeOffset.UtcNow) : null;
    }

    /// <summary>
    /// Demande un avis : le marché affiché en Mode rapide passe en premier ; sinon seulement les candidats
    /// (avis des agents déjà marqué ou favori), pour ne pas gaspiller le quota gratuit.
    /// </summary>
    private void RequestAnalystIfUseful(string product, HierarchyVerdict hierarchy)
    {
        if (!_analyst.Enabled || CaptureMode || _controlMode == ControlMode.Manual) return;
        if (DecisionPolicy.IsUsdcOnly(product)) return;
        var urgent = _currentPageIndex == QuickTradePageIndex && product.Equals(_quickProduct, StringComparison.OrdinalIgnoreCase);
        var candidate = Math.Abs(hierarchy.FinalScore) >= 0.10 || _favoriteProducts.Contains(product);
        if (!urgent && !candidate) return;
        _analyst.Request(product, () => BuildAnalystBrief(product), urgent, DateTimeOffset.UtcNow);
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

    /// <summary>Bulletin des agents pour l'analyste IA : justes / faux et résultat moyen sur leur horizon.</summary>
    private IReadOnlyList<string> AgentRecordLines()
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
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

    private async Task PumpAnalystAsync()
    {
        LoadAnalyst();
        if (!_analyst.Enabled) return;
        var before = _analyst.LastSuccess;
        await _analyst.PumpAsync(DateTimeOffset.UtcNow, _lifetimeCts.Token);
        if (_analyst.LastSuccess != before)
        {
            SaveAnalystState();
            var latest = _analyst.AllAdvice().FirstOrDefault();
            if (latest is not null)
                AppendJournal($"Agent analyste IA ({latest.Model}) : {ShortName(latest.Product)} → " +
                              $"{(latest.Stance == AgentStance.Buy ? "ACHAT" : latest.Stance == AgentStance.Sell ? "VENTE" : "ATTENDRE")} " +
                              $"({latest.Confidence:P0}). {latest.Summary}");
        }
        if (_analystStatus is { IsDisposed: false }) _analystStatus.Text = AnalystStatusText();
    }

    private string AnalystStatusText()
    {
        if (!_analyst.Enabled) return "Analyste éteint : aucune clé enregistrée.";
        return $"{(_analystProvider == LlmProvider.Claude ? "Claude" : "Gemini")} • {_analyst.Model} • " +
               $"{_analyst.Limiter.UsedToday}/{_analyst.Limiter.DailyLimit} avis aujourd'hui • {_analyst.Pending} en file\n{_analyst.LastStatus}";
    }

    // ---------------------------------------------------------------- carte Paramètres

    private Label? _analystStatus;
    private int _settingsTab;

    private Control BuildAnalystSettings()
    {
        LoadAnalyst();
        var column = SettingsColumn();
        column.Padding = new Padding(16, 8, 10, 8);

        var provider = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = PanelColor2, ForeColor = Foreground, FlatStyle = FlatStyle.Flat };
        provider.Items.AddRange(new object[] { "Aucun (analyste éteint)", "Google Gemini — gratuit", "Claude (Anthropic) — payant" });
        provider.SelectedIndex = _analystProvider switch { LlmProvider.Gemini => 1, LlmProvider.Claude => 2, _ => 0 };

        var model = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = PanelColor2, ForeColor = Foreground, FlatStyle = FlatStyle.Flat };
        void FillModels()
        {
            model.Items.Clear();
            if (provider.SelectedIndex == 2)
            {
                foreach (var (_, label) in LlmAnalyst.ClaudeModels) model.Items.Add(label);
                var index = LlmAnalyst.ClaudeModels.ToList().FindIndex(item => item.Id == _analystModel);
                model.SelectedIndex = index >= 0 ? index : 0;
            }
            else
            {
                model.Items.Add("Flash — le plus compétent du gratuit");
                model.Items.Add("Flash-Lite — plus d'avis gratuits par jour");
                model.SelectedIndex = _analystPreferLite ? 1 : 0;
            }
            model.Enabled = provider.SelectedIndex != 0;
        }
        FillModels();
        provider.SelectedIndexChanged += (_, _) => FillModels();

        var key = new TextBox
        {
            UseSystemPasswordChar = true,
            BackColor = PanelColor2,
            ForeColor = Foreground,
            BorderStyle = BorderStyle.FixedSingle,
            PlaceholderText = LlmKeyStore.Load(AnalystKeyPath) is { } saved ? $"clé enregistrée ({LlmKeyStore.Mask(saved)})" : "colle ta clé ici"
        };
        var limit = new NumericUpDown { Minimum = 1, Maximum = 1_000, Value = _analyst.Limiter.DailyLimit, BackColor = PanelColor2, ForeColor = Foreground };

        column.Controls.Add(SettingRow("Fournisseur", provider));
        column.Controls.Add(SettingRow("Modèle", model));
        column.Controls.Add(SettingRow("Clé API", key));
        column.Controls.Add(SettingRow("Avis maximum par jour", limit));

        var buttons = new FlowLayoutPanel { Width = 380, Height = 42, BackColor = PanelColor, Margin = new Padding(0, 6, 0, 0), WrapContents = false };
        var save = CreateButton("Enregistrer et tester", true);
        var clear = CreateButton("Effacer la clé");
        buttons.Controls.Add(save);
        buttons.Controls.Add(clear);
        column.Controls.Add(buttons);

        _analystStatus = new Label
        {
            AutoSize = false,
            Width = 380,
            Height = 64,
            ForeColor = Muted,
            Margin = new Padding(0, 6, 0, 0),
            Text = AnalystStatusText()
        };
        column.Controls.Add(_analystStatus);

        save.Click += async (_, _) =>
        {
            if (_analystTesting) return;
            var chosen = provider.SelectedIndex switch { 1 => LlmProvider.Gemini, 2 => LlmProvider.Claude, _ => LlmProvider.Aucun };
            if (chosen == LlmProvider.Aucun)
            {
                _analystProvider = LlmProvider.Aucun;
                _analyst.Configure(LlmProvider.Aucun, null);
                SaveAnalystState();
                _analystStatus.Text = "Analyste éteint. La clé reste enregistrée (bouton « Effacer la clé » pour la supprimer).";
                return;
            }
            var typed = key.Text.Trim();
            var secret = typed.Length > 0 ? typed : LlmKeyStore.Load(AnalystKeyPath);
            if (string.IsNullOrWhiteSpace(secret))
            {
                _analystStatus.Text = "Colle d'abord ta clé API dans le champ « Clé API ».";
                return;
            }
            _analystTesting = true;
            save.Enabled = false;
            _analystStatus.Text = "Test de la clé en cours…";
            try
            {
                var (backend, detail) = await TestAnalystKeyAsync(chosen, secret, model.SelectedIndex);
                LlmKeyStore.Save(AnalystKeyPath, secret);
                key.Text = "";
                key.PlaceholderText = $"clé enregistrée ({LlmKeyStore.Mask(secret)})";
                _analystProvider = chosen;
                _analystModel = backend.Model;
                _analystPreferLite = chosen == LlmProvider.Gemini && model.SelectedIndex == 1;
                ApplyAnalystLimits((int)limit.Value);
                _analyst.Configure(chosen, backend);
                SaveAnalystState();
                AppendJournal($"Agent analyste IA activé ({(chosen == LlmProvider.Claude ? "Claude" : "Gemini")}, {backend.Model}). Conseil seulement, argent fictif.");
                _analystStatus.Text = "✓ Clé valide. " + detail + "\n" + AnalystStatusText();
            }
            catch (LlmCallException exception)
            {
                _analystStatus.Text = "✗ " + exception.Message;
            }
            catch (Exception exception)
            {
                AppLog.Write(exception, "Test de la clé de l'agent analyste");
                _analystStatus.Text = "✗ Test impossible (réseau ou clé). Vérifie la clé et la connexion.";
            }
            finally
            {
                _analystTesting = false;
                save.Enabled = true;
            }
        };
        limit.ValueChanged += (_, _) =>
        {
            ApplyAnalystLimits((int)limit.Value);
            SaveAnalystState();
        };
        clear.Click += (_, _) =>
        {
            try
            {
                LlmKeyStore.Delete(AnalystKeyPath);
            }
            catch (Exception exception)
            {
                AppLog.Write(exception, "Effacement de la clé de l'agent analyste");
            }
            _analystProvider = LlmProvider.Aucun;
            _analyst.Configure(LlmProvider.Aucun, null);
            SaveAnalystState();
            key.Text = "";
            key.PlaceholderText = "colle ta clé ici";
            provider.SelectedIndex = 0;
            _analystStatus.Text = "Clé effacée de ce PC. Analyste éteint.";
        };
        return column;
    }

    /// <summary>
    /// Vérifie la clé. Gemini : liste les modèles de la clé (ne consomme pas le quota d'avis) et choisit un « flash ».
    /// Claude : un très court message de test.
    /// </summary>
    private async Task<(ILlmBackend Backend, string Detail)> TestAnalystKeyAsync(LlmProvider provider, string key, int modelIndex)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        if (provider == LlmProvider.Gemini)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            var models = await GeminiBackend.ListModelsAsync(key, http, timeout.Token);
            var chosen = GeminiBackend.PickModel(models, preferLite: modelIndex == 1)
                         ?? throw new LlmCallException("Aucun modèle Gemini « flash » disponible avec cette clé.");
            return (new GeminiBackend(key, chosen), $"Modèle choisi : {chosen}.");
        }
        var model = LlmAnalyst.ClaudeModels[Math.Clamp(modelIndex, 0, LlmAnalyst.ClaudeModels.Count - 1)].Id;
        var backend = new ClaudeBackend(key, model);
        try
        {
            var answer = await backend.CompleteAsync("Tu réponds uniquement en JSON.", "Test de connexion : réponds {\"avis\":\"ATTENDRE\",\"confiance\":0}.", timeout.Token);
            if (LlmAnalystPrompt.Parse("TEST", answer, DateTimeOffset.UtcNow, model) is null)
                throw new LlmCallException("Claude a répondu, mais pas dans le format attendu.");
            return (backend, $"Modèle : {model}.");
        }
        catch
        {
            backend.Dispose();
            throw;
        }
    }

    private Control BuildAnalystHelp() => TextPanel(
        "Obtenir une clé Gemini GRATUITE (2 minutes) :\n" +
        "1. Va sur aistudio.google.com et connecte-toi avec ton compte Google.\n" +
        "2. Clique sur « Get API key » puis « Créer une clé API ».\n" +
        "3. Copie la clé (elle commence par AIza…).\n" +
        "4. Ici : Fournisseur = Google Gemini, colle la clé, « Enregistrer et tester ».\n\n" +
        "L'offre gratuite a des quotas bas : l'analyste demande au plus 1 avis toutes les 3 minutes et " +
        "s'arrête au plafond du jour (20 par défaut). Il analyse d'abord le marché ouvert en Mode rapide, puis " +
        "les meilleurs candidats. Il ne reçoit que des prix, des titres d'actualité et l'avis des agents, " +
        "jamais tes comptes. Avec l'offre gratuite, Google peut utiliser ces échanges pour améliorer ses produits.\n\n" +
        "Claude (console.anthropic.com) : payant à l'usage, plus de quotas.\n" +
        "L'analyste conseille seulement : aucun ordre réel, argent fictif.");
}
