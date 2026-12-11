using System.Net.Sockets;
using System.Text.Json;
using Sentinelle24.Core;

namespace Sentinelle24.App;

public sealed partial class MainForm
{
    private void ConfigureAndroidCompanion(bool persist)
    {
        _companionServer?.Dispose();
        _companionServer = null;
        if (!_androidCompanionEnabled.Checked)
        {
            _companionStatus.Text = "Compagnon Android désactivé. Aucune écoute réseau locale.";
            _sidebarFooter.Text = "APPAREIL\nWindows local : connecté\nAndroid : lecture seule désactivée\n\nMODE\n" + CurrentModeLabel();
            if (persist) SaveAppState();
            return;
        }

        try
        {
            UpdateCompanionSnapshot();
            _companionServer = new ReadOnlyCompanionServer(_companionToken, () => _companionSnapshotJson);
            _companionServer.Start();
            _companionStatus.Text =
                "Sur Android, ouvrez cette adresse depuis le même Wi-Fi :\n" + _companionServer.Address;
            _sidebarFooter.Text = "APPAREIL\nWindows local : connecté\nAndroid : lecture seule prête\n\nMODE\n" + CurrentModeLabel();
        }
        catch (SocketException exception)
        {
            AppLog.Write(exception, "Démarrage du compagnon Android");
            _androidCompanionEnabled.Checked = false;
            _companionStatus.Text = "Compagnon indisponible : port local 24824 inaccessible.";
        }
        if (persist) SaveAppState();
    }

    private void UpdateCompanionSnapshot()
    {
        var candidates = DecisionPolicy.SelectForDisplay(_latest, 5);
        var trackedProducts = _portfolio.Positions.Select(position => position.Product)
            .Concat(candidates.Select(result => result.Product))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var snapshot = new
        {
            goldenEye = "v1",
            bouclierSentinelle = true,
            lectureSeule = true,
            tradingReel = false,
            actualiseUtc = DateTimeOffset.UtcNow,
            capitalFictif = Math.Round(_portfolio.TotalValue, 2),
            resultatFictif = Math.Round(_portfolio.TotalProfitLoss, 2),
            sourcesActives = _consensusSnapshot.AvailableSourceCount,
            positions = _portfolio.Positions.Select(position => new
            {
                crypto = position.Product,
                entree = position.EntryPrice,
                cours = position.CurrentPrice,
                resultat = Math.Round(position.ProfitLoss, 4),
                resultatPourcent = Math.Round(position.ProfitLossPercent * 100, 3),
                stop = position.StopPrice,
                objectif = position.TargetPrice,
                actualiseUtc = position.LastQuoteAt
            }),
            candidats = candidates.Select(result => new
            {
                crypto = result.Product,
                statut = DecisionPolicy.CandidateStatus(result),
                signal = result.Signal,
                score = Math.Round(result.ProbabilityUp * 100, 2),
                motif = DecisionPolicy.EligibilityReason(result)
            }),
            suiviHoraire = trackedProducts.Select(product =>
            {
                var hour = _liveHourTracker.Snapshot(product, DateTimeOffset.UtcNow);
                return new
                {
                    crypto = product,
                    ouverture = hour.Open,
                    plusHaut = hour.High,
                    plusBas = hour.Low,
                    cours = hour.Last,
                    variationHeurePourcent = Math.Round(hour.CurrentHourChange * 100, 3),
                    variation60MinutesPourcent = Math.Round(hour.RollingHourChange * 100, 3),
                    points = hour.Samples
                };
            }),
            alertes = _priceAlerts.Select(alert => new
            {
                crypto = alert.Product,
                sens = alert.IsUpper ? "hausse" : "baisse",
                seuil = alert.Target,
                declenchee = alert.Triggered
            })
        };
        _companionSnapshotJson = JsonSerializer.Serialize(snapshot, JsonFiles.Compact);
    }
}
