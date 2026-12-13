using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>Qui décide : vous seul, vous avec l'aide des agents IA, ou les agents IA seuls (toujours en argent fictif).</summary>
public enum ControlMode
{
    Manual,
    ManualAssisted,
    Autonomous
}

/// <summary>
/// Les trois choix de pilotage, visibles en haut de chaque page :
/// • Contrôle manuel : vous passez vos ordres, les agents ne proposent rien et ne tradent pas.
/// • Manuel + assistance IA : vous passez vos ordres, les agents donnent leur avis et proposent stop loss / take profit.
/// • IA autonome : le pilote et les agents achètent et vendent seuls ; vos ordres manuels sont en pause.
/// </summary>
public sealed partial class MainForm
{
    private ControlMode _controlMode = ControlMode.ManualAssisted;
    private string? _savedControlMode;
    private readonly List<Button> _controlModeButtons = new();

    internal static string ControlModeLabel(ControlMode mode) => mode switch
    {
        ControlMode.Manual => "Contrôle manuel",
        ControlMode.ManualAssisted => "Manuel + assistance IA",
        _ => "IA autonome"
    };

    internal static string ControlModeHelp(ControlMode mode) => mode switch
    {
        ControlMode.Manual => "Vous décidez seul : les agents IA ne proposent rien et ne passent aucun ordre.",
        ControlMode.ManualAssisted => "Vous décidez, les agents IA conseillent : avis acheter / vendre / attendre et stop loss / take profit proposés.",
        _ => "Les agents IA et le pilote achètent et vendent seuls (argent fictif). Vos ordres manuels sont en pause."
    };

    private bool AiAssistVisible => _controlMode != ControlMode.Manual;

    /// <summary>Au démarrage : le choix enregistré, sinon déduit de l'état du pilote et des agents.</summary>
    private void RestoreControlMode()
    {
        _controlMode = Enum.TryParse<ControlMode>(_savedControlMode, out var saved)
            ? saved
            : _agentTradingEnabled || _autoTrainingEnabled ? ControlMode.Autonomous : ControlMode.ManualAssisted;
        // Captures d'écran : on montre le choix sans démarrer le pilote.
        if (CaptureMode) return;
        ApplyControlMode(_controlMode, false);
    }

    private bool _applyingControlMode;

    /// <summary>Le bouton du pilote (accueil, ancien menu) reste cohérent avec les trois choix.</summary>
    private void SyncControlModeFromPilot()
    {
        if (_applyingControlMode) return;
        if (_autoTrainingEnabled) _controlMode = ControlMode.Autonomous;
        else if (_controlMode == ControlMode.Autonomous) _controlMode = ControlMode.ManualAssisted;
        foreach (var button in _controlModeButtons.Where(button => !button.IsDisposed))
        {
            var active = button.Tag is ControlMode value && value == _controlMode;
            button.BackColor = active ? Accent : PanelColor2;
            button.ForeColor = active ? Background : Foreground;
        }
    }

    private Control BuildControlModeSelector(Color back)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = back, WrapContents = false, Padding = new Padding(0, 2, 0, 0) };
        _controlModeButtons.RemoveAll(button => button.IsDisposed);
        foreach (var mode in Enum.GetValues<ControlMode>())
        {
            var button = CreateButton(ControlModeLabel(mode), mode == _controlMode);
#if NEWUI
            // Largeur selon le texte : jamais coupé, même avec la mise à l'échelle de Windows.
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.MinimumSize = new Size(0, 32);
            button.Padding = new Padding(8, 0, 8, 0);
#else
            button.AutoSize = false;
            button.Size = new Size(mode == ControlMode.ManualAssisted ? 200 : 150, 32);
#endif
#if !NEWUI
            button.Padding = Padding.Empty;
#endif
            button.Margin = new Padding(0, 0, 6, 0);
            button.Tag = mode;
            _toolTip.SetToolTip(button, ControlModeHelp(mode));
            button.Click += (_, _) => ApplyControlMode(mode, true);
            _controlModeButtons.Add(button);
            panel.Controls.Add(button);
        }
        return panel;
    }

    private void ApplyControlMode(ControlMode mode, bool announce)
    {
        var previous = _controlMode;
        _controlMode = mode;
        var autonomous = mode == ControlMode.Autonomous;
        _applyingControlMode = true;
        try
        {
            if (_autoTrainingEnabled != autonomous && !_emergencyActive) ToggleAutoTraining();
        }
        finally
        {
            _applyingControlMode = false;
        }
        if (!autonomous) _currentMode = OperatingMode.AssistedPaper;
        _agentTradingEnabled = autonomous;
        foreach (var button in _controlModeButtons.Where(button => !button.IsDisposed))
        {
            var active = button.Tag is ControlMode value && value == mode;
            button.BackColor = active ? Accent : PanelColor2;
            button.ForeColor = active ? Background : Foreground;
        }
        UpdateSidebarFooter();
        RefreshTopBarStatus();
        if (!announce) return;
        SaveLeverageState();
        if (previous != mode) AppendJournal($"Pilotage : {ControlModeLabel(mode)} — {ControlModeHelp(mode)}");
        _status.Text = $"{ControlModeLabel(mode)} : {ControlModeHelp(mode)}";
        if (_currentPageIndex == QuickTradePageIndex) UpdateQuickAgents();
        ShowPage(_currentPageIndex);
    }
}
