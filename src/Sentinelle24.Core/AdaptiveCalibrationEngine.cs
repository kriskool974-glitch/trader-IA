using System.Text.Json;

namespace Sentinelle24.Core;

public sealed record CalibrationModel(
    double Slope = 1,
    double Bias = 0,
    int Version = 1,
    double ExpertAgreementWeight = 0,
    double MomentumAccelerationWeight = 0,
    double SourceAgreementWeight = 0,
    double BaseRate = double.NaN)
{
    /// <summary>
    /// Le modèle prédit « gain net ≥ seuil (0,6 %) en 15 min », pas « hausse ». Il n'est utilisé
    /// qu'une fois adopté (version ≥ 2) et quand la fréquence réelle de ce gain est connue.
    /// </summary>
    public bool IsTrained => Version > 1 && double.IsFinite(BaseRate) && BaseRate is > 0 and < 1;

    public double Calibrate(double rawProbability)
        => Predict(rawProbability, 0.50, 0, 0.50);

    public double Predict(
        double rawProbability,
        double expertAgreement,
        double momentumAcceleration,
        double sourceAgreement)
    {
        var probability = Math.Clamp(rawProbability, 0.001, 0.999);
        var logit = Math.Log(probability / (1 - probability));
        var expertFeature = Math.Clamp((expertAgreement - 0.50) * 2, -1, 1);
        var momentumFeature = Math.Clamp(momentumAcceleration * 50, -1, 1);
        var sourceFeature = Math.Clamp((sourceAgreement - 0.50) * 2, -1, 1);
        var adaptiveLogit = Bias + Slope * logit +
                            ExpertAgreementWeight * expertFeature +
                            MomentumAccelerationWeight * momentumFeature +
                            SourceAgreementWeight * sourceFeature;
        return 1 / (1 + Math.Exp(-adaptiveLogit));
    }
}

public sealed record LearningStatus(
    int ResolvedObservations,
    int PendingObservations,
    int TrainingObservations,
    int ValidationObservations,
    int ModelVersion,
    double? LastActiveBrier,
    double? LastCandidateBrier,
    DateTimeOffset? LastEvaluationUtc,
    string LastDecision,
    int EvaluationProgress,
    int EvaluationTarget,
    IReadOnlyList<LearningEvolutionPoint> Evolution,
    double ExpertAgreementWeight,
    double MomentumAccelerationWeight,
    double SourceAgreementWeight);

public sealed record LearningEvolutionPoint(
    DateTimeOffset TimestampUtc,
    int ResolvedObservations,
    int TrainingObservations,
    int ValidationObservations,
    int ModelVersion,
    double? ActiveBrier,
    double? CandidateBrier,
    string Event);

public sealed class AdaptiveCalibrationEngine
{
    private const int EvaluationInterval = 200;
    private const double LearningRate = 0.025;
    private readonly object _sync = new();
    private readonly List<PendingPrediction> _pending = new();
    private readonly List<LearningEvolutionPoint> _evolution = new();
    private readonly TimeSpan _horizon;
    private readonly double _minimumNetMove;
    private CalibrationModel _active = new();
    private CalibrationModel _candidate = new();
    private int _resolved;
    private double _successes;
    private int _training;
    private int _validation;
    private int _sinceEvaluation;
    private double _activeBrierSum;
    private double _candidateBrierSum;
    private double? _lastActiveBrier;
    private double? _lastCandidateBrier;
    private DateTimeOffset? _lastEvaluationUtc;
    private string _lastDecision = "En attente d’au moins 200 observations arrivées à échéance.";

    public AdaptiveCalibrationEngine(
        TimeSpan? horizon = null,
        double minimumNetMove = 0.006)
    {
        _horizon = horizon ?? TimeSpan.FromMinutes(15);
        if (_horizon <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(horizon));
        if (!double.IsFinite(minimumNetMove) || minimumNetMove < 0 || minimumNetMove >= 0.25)
            throw new ArgumentOutOfRangeException(nameof(minimumNetMove));
        _minimumNetMove = minimumNetMove;
    }

    public const int MinimumObservationsForBaseRate = 50;

    /// <summary>Modèle actif, avec la fréquence observée des gains nets ≥ seuil (base de comparaison).</summary>
    public CalibrationModel ActiveModel
    {
        get
        {
            lock (_sync)
                return _resolved >= MinimumObservationsForBaseRate
                    ? _active with { BaseRate = Math.Clamp(_successes / _resolved, 0.001, 0.999) }
                    : _active with { BaseRate = double.NaN };
        }
    }

    /// <summary>Part des prédictions arrivées à échéance qui ont réellement gagné le seuil net.</summary>
    public double ObservedSuccessRate
    {
        get { lock (_sync) return _resolved == 0 ? double.NaN : _successes / _resolved; }
    }

    public int Capture(
        IEnumerable<AnalysisResult> analyses,
        IReadOnlyDictionary<string, MarketQuote> quotes,
        DateTimeOffset nowUtc,
        TimeSpan maximumQuoteAge)
    {
        lock (_sync)
        {
            var added = 0;
            foreach (var result in analyses.Where(result =>
                         result.IsValid && result.ForecastReady &&
                         result.SourceCount >= MultiSourceMarketClient.MinimumSourcesForForecast))
            {
                if (_pending.Any(item => item.Product.Equals(
                        result.Product, StringComparison.OrdinalIgnoreCase))) continue;
                if (!quotes.TryGetValue(result.Product, out var quote) ||
                    !quote.IsFresh(nowUtc, maximumQuoteAge) || quote.Ask <= 0) continue;
                _pending.Add(new PendingPrediction(
                    result.Product,
                    nowUtc,
                    quote.Ask,
                    Math.Clamp(result.ProbabilityUp, 0.001, 0.999),
                    result.ExpertAgreement,
                    result.MomentumAcceleration,
                    result.SourceAgreement));
                added++;
            }
            return added;
        }
    }

    public int Resolve(
        IReadOnlyDictionary<string, MarketQuote> quotes,
        DateTimeOffset nowUtc,
        TimeSpan maximumQuoteAge)
    {
        lock (_sync)
        {
            var resolvedNow = 0;
            for (var index = _pending.Count - 1; index >= 0; index--)
            {
                var pending = _pending[index];
                if (nowUtc - pending.PredictedAtUtc < _horizon) continue;
                if (!quotes.TryGetValue(pending.Product, out var quote) ||
                    !quote.IsFresh(nowUtc, maximumQuoteAge) || quote.Bid <= 0) continue;

                var netMove = quote.Bid / pending.EntryAsk - 1;
                var outcome = netMove > _minimumNetMove ? 1d : 0d;
                Learn(pending, outcome, nowUtc);
                _pending.RemoveAt(index);
                resolvedNow++;
            }
            if (resolvedNow > 0) AppendEvolution(nowUtc);
            return resolvedNow;
        }
    }

    public LearningStatus Status()
    {
        lock (_sync)
        {
            return new LearningStatus(
                _resolved,
                _pending.Count,
                _training,
                _validation,
                _active.Version,
                _lastActiveBrier,
                _lastCandidateBrier,
                _lastEvaluationUtc,
                _lastDecision,
                _sinceEvaluation,
                EvaluationInterval,
                _evolution.ToList(),
                _active.ExpertAgreementWeight,
                _active.MomentumAccelerationWeight,
                _active.SourceAgreementWeight);
        }
    }

    public void Save(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Chemin requis.", nameof(path));
        LearningState state;
        lock (_sync)
        {
            state = new LearningState(
                _active,
                _candidate,
                _pending.ToList(),
                _resolved,
                _training,
                _validation,
                _sinceEvaluation,
                _activeBrierSum,
                _candidateBrierSum,
                _lastActiveBrier,
                _lastCandidateBrier,
                _lastEvaluationUtc,
                _lastDecision,
                _evolution.ToList(),
                _successes);
        }
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, true);
    }

    public static AdaptiveCalibrationEngine Load(
        string path,
        TimeSpan? horizon = null,
        double minimumNetMove = 0.006)
    {
        var engine = new AdaptiveCalibrationEngine(horizon, minimumNetMove);
        try
        {
            if (!File.Exists(path)) return engine;
            var state = JsonSerializer.Deserialize<LearningState>(File.ReadAllText(path));
            if (state is null || state.Active is null || state.Candidate is null ||
                state.Pending is null || state.Active.Version < 1 ||
                !ValidModel(state.Active) || !ValidModel(state.Candidate)) return engine;
            engine._active = state.Active;
            engine._candidate = state.Candidate;
            engine._pending.AddRange(state.Pending.Where(item =>
                !string.IsNullOrWhiteSpace(item.Product) &&
                item.PredictedAtUtc > DateTimeOffset.MinValue &&
                double.IsFinite(item.EntryAsk) && item.EntryAsk > 0 &&
                double.IsFinite(item.RawProbability) && item.RawProbability is > 0 and < 1 &&
                double.IsFinite(item.ExpertAgreement) &&
                double.IsFinite(item.MomentumAcceleration) &&
                double.IsFinite(item.SourceAgreement))
                .Take(1_000));
            engine._resolved = Math.Max(0, state.Resolved);
            engine._successes = double.IsFinite(state.Successes)
                ? Math.Clamp(state.Successes, 0, engine._resolved)
                : 0;
            engine._training = Math.Max(0, state.Training);
            engine._validation = Math.Max(0, state.Validation);
            engine._sinceEvaluation = Math.Max(0, state.SinceEvaluation);
            engine._activeBrierSum = NonNegativeOrZero(state.ActiveBrierSum);
            engine._candidateBrierSum = NonNegativeOrZero(state.CandidateBrierSum);
            engine._lastActiveBrier = NonNegativeOrNull(state.LastActiveBrier);
            engine._lastCandidateBrier = NonNegativeOrNull(state.LastCandidateBrier);
            engine._lastEvaluationUtc = state.LastEvaluationUtc;
            engine._lastDecision = string.IsNullOrWhiteSpace(state.LastDecision)
                ? engine._lastDecision
                : state.LastDecision;
            if (state.Evolution is not null)
            {
                engine._evolution.AddRange(state.Evolution
                    .Where(point => point.TimestampUtc > DateTimeOffset.MinValue &&
                                    point.ResolvedObservations >= 0)
                    .TakeLast(500));
            }
        }
        catch (IOException)
        {
            // Un état illisible ne doit jamais empêcher le démarrage.
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (JsonException)
        {
        }
        return engine;
    }

    private void Learn(PendingPrediction pending, double outcome, DateTimeOffset nowUtc)
    {
        _resolved++;
        _successes += outcome;
        _sinceEvaluation++;
        var isValidation = _resolved % 5 == 0;
        if (isValidation)
        {
            var activePrediction = Predict(_active, pending);
            var candidatePrediction = Predict(_candidate, pending);
            _activeBrierSum += Math.Pow(activePrediction - outcome, 2);
            _candidateBrierSum += Math.Pow(candidatePrediction - outcome, 2);
            _validation++;
        }
        else
        {
            var x = Math.Log(pending.RawProbability / (1 - pending.RawProbability));
            var expertFeature = Math.Clamp((pending.ExpertAgreement - 0.50) * 2, -1, 1);
            var momentumFeature = Math.Clamp(pending.MomentumAcceleration * 50, -1, 1);
            var sourceFeature = Math.Clamp((pending.SourceAgreement - 0.50) * 2, -1, 1);
            var prediction = Predict(_candidate, pending);
            var error = outcome - prediction;
            _candidate = _candidate with
            {
                Slope = Math.Clamp(_candidate.Slope + LearningRate * error * x, 0.60, 1.60),
                Bias = Math.Clamp(_candidate.Bias + LearningRate * error, -0.80, 0.80),
                ExpertAgreementWeight = Math.Clamp(
                    _candidate.ExpertAgreementWeight + LearningRate * error * expertFeature,
                    -1.50,
                    1.50),
                MomentumAccelerationWeight = Math.Clamp(
                    _candidate.MomentumAccelerationWeight + LearningRate * error * momentumFeature,
                    -1.50,
                    1.50),
                SourceAgreementWeight = Math.Clamp(
                    _candidate.SourceAgreementWeight + LearningRate * error * sourceFeature,
                    -1.50,
                    1.50)
            };
            _training++;
        }

        if (_sinceEvaluation < EvaluationInterval || _validation < 20) return;
        var activeBrier = _activeBrierSum / _validation;
        var candidateBrier = _candidateBrierSum / _validation;
        _lastActiveBrier = activeBrier;
        _lastCandidateBrier = candidateBrier;
        _lastEvaluationUtc = nowUtc;
        if (candidateBrier <= activeBrier * 0.98)
        {
            _active = _candidate with { Version = _active.Version + 1, BaseRate = double.NaN };
            _candidate = _active;
            _lastDecision =
                $"Version {_active.Version} adoptée : erreur de validation {candidateBrier:N4} contre {activeBrier:N4}.";
        }
        else
        {
            _candidate = _active;
            _lastDecision =
                $"Candidat rejeté : erreur de validation {candidateBrier:N4} contre {activeBrier:N4}.";
        }
        _sinceEvaluation = 0;
        _validation = 0;
        _activeBrierSum = 0;
        _candidateBrierSum = 0;
    }

    private static bool ValidModel(CalibrationModel model) =>
        double.IsFinite(model.Slope) && model.Slope is >= 0.50 and <= 2 &&
        double.IsFinite(model.Bias) && model.Bias is >= -1 and <= 1 &&
        double.IsFinite(model.ExpertAgreementWeight) &&
        Math.Abs(model.ExpertAgreementWeight) <= 2 &&
        double.IsFinite(model.MomentumAccelerationWeight) &&
        Math.Abs(model.MomentumAccelerationWeight) <= 2 &&
        double.IsFinite(model.SourceAgreementWeight) &&
        Math.Abs(model.SourceAgreementWeight) <= 2;

    private static double NonNegativeOrZero(double value) =>
        double.IsFinite(value) && value >= 0 ? value : 0;

    private static double? NonNegativeOrNull(double? value) =>
        value is { } finite && double.IsFinite(finite) && finite >= 0 ? finite : null;

    private static double Predict(CalibrationModel model, PendingPrediction pending) =>
        model.Predict(
            pending.RawProbability,
            pending.ExpertAgreement,
            pending.MomentumAcceleration,
            pending.SourceAgreement);

    private void AppendEvolution(DateTimeOffset nowUtc)
    {
        var activeBrier = _validation > 0
            ? _activeBrierSum / _validation
            : _lastActiveBrier;
        var candidateBrier = _validation > 0
            ? _candidateBrierSum / _validation
            : _lastCandidateBrier;
        var point = new LearningEvolutionPoint(
            nowUtc,
            _resolved,
            _training,
            _validation,
            _active.Version,
            activeBrier,
            candidateBrier,
            _lastDecision);
        if (_evolution.Count > 0 && _evolution[^1].TimestampUtc == nowUtc)
            _evolution[^1] = point;
        else
            _evolution.Add(point);
        if (_evolution.Count > 500) _evolution.RemoveRange(0, _evolution.Count - 500);
    }

    public sealed record PendingPrediction(
        string Product,
        DateTimeOffset PredictedAtUtc,
        double EntryAsk,
        double RawProbability,
        double ExpertAgreement = 0.50,
        double MomentumAcceleration = 0,
        double SourceAgreement = 0.50);

    public sealed record LearningState(
        CalibrationModel Active,
        CalibrationModel Candidate,
        IReadOnlyList<PendingPrediction> Pending,
        int Resolved,
        int Training,
        int Validation,
        int SinceEvaluation,
        double ActiveBrierSum,
        double CandidateBrierSum,
        double? LastActiveBrier,
        double? LastCandidateBrier,
        DateTimeOffset? LastEvaluationUtc,
        string LastDecision,
        IReadOnlyList<LearningEvolutionPoint>? Evolution = null,
        double Successes = 0);
}
