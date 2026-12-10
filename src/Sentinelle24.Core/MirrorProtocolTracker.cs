using System.Text.Json;

namespace Sentinelle24.Core;

public sealed record MirrorDailySummary(
    DateOnly Day,
    int Samples,
    int RevolutSamples,
    int CoinbaseSamples,
    int Contradictions,
    double DeviationSum,
    double MaximumDeviation);

public sealed record MirrorProtocolStatus(
    int DaysCovered,
    int TargetDays,
    int Samples,
    int RevolutSamples,
    int CoinbaseSamples,
    int Contradictions,
    double AverageDeviation,
    double MaximumDeviation,
    IReadOnlyList<MirrorDailySummary> Days);

public sealed class MirrorProtocolTracker
{
    private const int TargetDays = 7;
    private readonly object _sync = new();
    private readonly List<MirrorDailySummary> _days = new();

    public void Observe(IEnumerable<MarketQuote> quotes, DateTimeOffset nowUtc)
    {
        lock (_sync)
        {
            var day = DateOnly.FromDateTime(nowUtc.LocalDateTime);
            var current = _days.FirstOrDefault(item => item.Day == day) ??
                          new MirrorDailySummary(day, 0, 0, 0, 0, 0, 0);
            foreach (var quote in quotes)
            {
                if (quote.MirrorSource is null && quote.SecondaryMirrorSource is null) continue;
                var deviation = quote.MirrorDeviationPercent;
                current = current with
                {
                    Samples = current.Samples + 1,
                    RevolutSamples = current.RevolutSamples + (quote.MirrorSource is null ? 0 : 1),
                    CoinbaseSamples = current.CoinbaseSamples + (quote.SecondaryMirrorSource is null ? 0 : 1),
                    Contradictions = current.Contradictions + (deviation > 0.02 ? 1 : 0),
                    DeviationSum = current.DeviationSum + deviation,
                    MaximumDeviation = Math.Max(current.MaximumDeviation, deviation)
                };
            }
            _days.RemoveAll(item => item.Day == day);
            _days.Add(current);
            _days.RemoveAll(item => day.DayNumber - item.Day.DayNumber >= TargetDays);
            _days.Sort((left, right) => left.Day.CompareTo(right.Day));
        }
    }

    public MirrorProtocolStatus Status()
    {
        lock (_sync)
        {
            var samples = _days.Sum(day => day.Samples);
            return new MirrorProtocolStatus(
                _days.Count,
                TargetDays,
                samples,
                _days.Sum(day => day.RevolutSamples),
                _days.Sum(day => day.CoinbaseSamples),
                _days.Sum(day => day.Contradictions),
                samples == 0 ? 0 : _days.Sum(day => day.DeviationSum) / samples,
                _days.Count == 0 ? 0 : _days.Max(day => day.MaximumDeviation),
                _days.ToList());
        }
    }

    public void Save(string path)
    {
        IReadOnlyList<MirrorDailySummary> state;
        lock (_sync) state = _days.ToList();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, true);
    }

    public static MirrorProtocolTracker Load(string path)
    {
        var tracker = new MirrorProtocolTracker();
        try
        {
            if (!File.Exists(path)) return tracker;
            var state = JsonSerializer.Deserialize<List<MirrorDailySummary>>(File.ReadAllText(path));
            if (state is null) return tracker;
            tracker._days.AddRange(state
                .Where(day => day.Samples >= 0 && day.RevolutSamples >= 0 && day.CoinbaseSamples >= 0)
                .OrderBy(day => day.Day)
                .TakeLast(TargetDays));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
        return tracker;
    }
}
