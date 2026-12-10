using System.Text.Json;
using Sentinelle24.Core;

namespace Sentinelle24.App;

public sealed partial class MainForm
{
    private void ApplyTradingSettings(bool persist = true)
    {
        var updated = _riskSettings with
        {
            StopLossFraction = (double)_stopLossPercent.Value / 100d,
            TakeProfitFraction = (double)_takeProfitPercent.Value / 100d,
            MaximumDailyRotations = (int)_maximumDailyRotations.Value,
            MaximumDailyRotationCost = (double)_maximumDailyRotationCost.Value,
            MaximumPositionCorrelation = (double)_maximumCorrelationPercent.Value / 100d,
            RotationConfirmationSeconds = (int)_rotationConfirmationSeconds.Value,
            // Le mode frais réduits coupe la rotation à chaque petite baisse (deux frais à chaque rotation).
            ContinuousRotationOnTickDown = _continuousRotationEnabled.Checked && !_feeAwareEnabled.Checked,
            MakerEntries = _feeAwareEnabled.Checked,
            MakerTakeProfit = _feeAwareEnabled.Checked,
            MinimumHoldingMinutes = _feeAwareEnabled.Checked ? RiskSettings.FeeAware.MinimumHoldingMinutes : 0,
            MinimumNetEdgeFraction = _feeAwareEnabled.Checked ? RiskSettings.FeeAware.MinimumNetEdgeFraction : -1
        };
        updated.Validate();
        _riskSettings = updated;
        _continuousRotationEnabled.Enabled = !_feeAwareEnabled.Checked;
        _maximumDailyRotations.Enabled = !_riskSettings.ContinuousRotationOnTickDown;
        _maximumDailyRotationCost.Enabled = !_riskSettings.ContinuousRotationOnTickDown;
        _rotationConfirmationSeconds.Enabled = !_riskSettings.ContinuousRotationOnTickDown;
        if (_riskSettings.ContinuousRotationOnTickDown)
        {
            _pendingRotationProduct = null;
            _cancelRotation.Enabled = false;
        }
        _automation = new PaperAutomationEngine(
            _portfolio,
            _riskSettings,
            (double)_recommendedOrderAmount.Value,
            _rotationGovernance);
        _buy.Text = $"Acheter {_recommendedOrderAmount.Value:N0} € sur la priorité";
        if (persist)
        {
            SaveAppState();
            _status.Text =
                $"Réglages sauvegardés : montant conseillé {_recommendedOrderAmount.Value:N0} €, " +
                $"stop −{_stopLossPercent.Value:N1} %, objectif +{_takeProfitPercent.Value:N1} %, " +
                $"rotation continue {(_riskSettings.ContinuousRotationOnTickDown ? "active" : "désactivée")}.";
        }
    }

    private void LoadAppState()
    {
        _loadingAppState = true;
        try
        {
            var path = AppStateReadPath();
            if (!File.Exists(path))
            {
                ApplyTradingSettings(false);
                return;
            }
            var state = JsonSerializer.Deserialize<PersistedAppState>(File.ReadAllText(path));
            if (state is null || state.Settings is null || state.Portfolio is null || state.Alerts is null)
            {
                ApplyTradingSettings(false);
                return;
            }

            _candleCount.Value = ClampDecimal(state.Settings.CandleCount, _candleCount.Minimum, _candleCount.Maximum);
            _scanProducts.Value = ClampDecimal(state.Settings.ScanProducts, _scanProducts.Minimum, _scanProducts.Maximum);
            _recommendedOrderAmount.Value = ClampDecimal(state.Settings.RecommendedOrderAmount, _recommendedOrderAmount.Minimum, _recommendedOrderAmount.Maximum);
            _stopLossPercent.Value = ClampDecimal(state.Settings.StopLossPercent, _stopLossPercent.Minimum, _stopLossPercent.Maximum);
            _takeProfitPercent.Value = ClampDecimal(state.Settings.TakeProfitPercent, _takeProfitPercent.Minimum, _takeProfitPercent.Maximum);
            _maximumDailyRotations.Value = ClampDecimal(state.Settings.MaximumDailyRotations, _maximumDailyRotations.Minimum, _maximumDailyRotations.Maximum);
            _maximumDailyRotationCost.Value = ClampDecimal(state.Settings.MaximumDailyRotationCost, _maximumDailyRotationCost.Minimum, _maximumDailyRotationCost.Maximum);
            _maximumCorrelationPercent.Value = ClampDecimal(state.Settings.MaximumCorrelationPercent, _maximumCorrelationPercent.Minimum, _maximumCorrelationPercent.Maximum);
            _rotationConfirmationSeconds.Value = ClampDecimal(state.Settings.RotationConfirmationSeconds, _rotationConfirmationSeconds.Minimum, _rotationConfirmationSeconds.Maximum);
            _continuousRotationEnabled.Checked = state.SchemaVersion < 3 ||
                                                state.Settings.ContinuousRotationOnTickDown;
            _feeAwareEnabled.Checked = state.Settings.FeeAwareMode;
            if (!string.IsNullOrWhiteSpace(state.Settings.CompanionToken) &&
                state.Settings.CompanionToken.Length == 48)
                _companionToken = state.Settings.CompanionToken;
            _androidCompanionEnabled.Checked = state.Settings.AndroidCompanionEnabled;
            for (var index = 0; index < _timeframe.Items.Count; index++)
            {
                if (_timeframe.Items[index] is Tf timeframe && timeframe.Seconds == state.Settings.TimeframeSeconds)
                {
                    _timeframe.SelectedIndex = index;
                    break;
                }
            }
            ApplyTradingSettings(false);
            _portfolio.TryRestore(state.Portfolio);
            if (state.Rotation is not null)
                _rotationGovernance.TryRestore(state.Rotation);
            _priceAlerts.Clear();
            _priceAlerts.AddRange(state.Alerts
                .Where(alert => !string.IsNullOrWhiteSpace(alert.Product) &&
                                double.IsFinite(alert.Target) && alert.Target > 0)
                .Take(500)
                .Select(alert => new PriceAlert(
                    alert.Product,
                    alert.Target,
                    alert.IsUpper,
                    alert.CreatedAt,
                    alert.Triggered,
                    alert.Origin)));
            _lastDailyRadarDate = state.LastDailyRadarDate;
            ConfigureAndroidCompanion(false);
            AppendJournal(
                $"État local restauré : {_portfolio.Positions.Count} position(s), {_priceAlerts.Count} alerte(s), paramètres personnalisés.");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            AppLog.Write(exception, "Chargement de l’état local");
            ApplyTradingSettings(false);
        }
        finally
        {
            _loadingAppState = false;
        }
    }

    private void SaveAppState()
    {
        if (CaptureMode) return;
        try
        {
            var timeframe = _timeframe.SelectedItem as Tf;
            var state = new PersistedAppState(
                4,
                DateTimeOffset.UtcNow,
                _portfolio.ExportState(),
                _priceAlerts.Select(alert => new PersistedPriceAlert(
                    alert.Product,
                    alert.Target,
                    alert.IsUpper,
                    alert.CreatedAt,
                    alert.Triggered,
                    alert.Origin)).ToList(),
                new PersistedSettings(
                    timeframe?.Seconds ?? 300,
                    (int)_candleCount.Value,
                    (int)_scanProducts.Value,
                    _recommendedOrderAmount.Value,
                    _stopLossPercent.Value,
                    _takeProfitPercent.Value,
                    _androidCompanionEnabled.Checked,
                    _companionToken,
                    _maximumDailyRotations.Value,
                    _maximumDailyRotationCost.Value,
                    _maximumCorrelationPercent.Value,
                    _rotationConfirmationSeconds.Value,
                    _continuousRotationEnabled.Checked,
                    _feeAwareEnabled.Checked),
                _lastDailyRadarDate,
                _rotationGovernance.ExportState());
            var path = AppStatePath();
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(
                state,
                new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Write(exception, "Sauvegarde de l’état local");
        }
    }

    private void SaveMirrorProtocol()
    {
        if (CaptureMode) return;
        try
        {
            _mirrorProtocol.Save(MirrorProtocolPath());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Write(exception, "Sauvegarde du protocole miroir");
        }
    }

    private static decimal ClampDecimal(decimal value, decimal minimum, decimal maximum) =>
        Math.Max(minimum, Math.Min(maximum, value));

    private static string AppStatePath() => Path.Combine(
        DataDirectory("GoldenEye24"),
        "app-state-v1.json");

    private static string AppStateReadPath()
    {
        var current = AppStatePath();
        var legacy = Path.Combine(DataDirectory("Sentinelle24"), "app-state-v11.3.json");
        return File.Exists(current) ? current : legacy;
    }

    private sealed record PersistedAppState(
        int SchemaVersion,
        DateTimeOffset SavedAtUtc,
        PaperPortfolioState Portfolio,
        IReadOnlyList<PersistedPriceAlert> Alerts,
        PersistedSettings Settings,
        DateOnly? LastDailyRadarDate,
        RotationGovernanceState? Rotation = null);

    private sealed record PersistedPriceAlert(
        string Product,
        double Target,
        bool IsUpper,
        DateTimeOffset CreatedAt,
        bool Triggered,
        string Origin);

    private sealed record PersistedSettings(
        int TimeframeSeconds,
        int CandleCount,
        int ScanProducts,
        decimal RecommendedOrderAmount,
        decimal StopLossPercent,
        decimal TakeProfitPercent,
        bool AndroidCompanionEnabled = false,
        string CompanionToken = "",
        decimal MaximumDailyRotations = 3,
        decimal MaximumDailyRotationCost = 2,
        decimal MaximumCorrelationPercent = 85,
        decimal RotationConfirmationSeconds = 15,
        bool ContinuousRotationOnTickDown = true,
        bool FeeAwareMode = true);
}
