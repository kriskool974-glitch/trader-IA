namespace Sentinelle24.App;

public sealed partial class MainForm
{
    private static readonly TimeSpan DailyRadarTime = new(6, 45, 0);

    private async Task RunDailyRadarIfDueAsync()
    {
        var now = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(now.DateTime);
        if (now.TimeOfDay < DailyRadarTime || _lastDailyRadarDate == today || _cts is not null)
            return;

        _lastDailyRadarDate = today;
        SaveAppState();
        AppendJournal("Radar quotidien de 06:45 déclenché automatiquement.");
        _status.Text = "Radar quotidien de 06:45 : analyse multi-source en cours…";
        await AnalyseAsync();
    }

    private string NextDailyRadarText()
    {
        var now = DateTimeOffset.Now;
        var scheduled = now.Date.Add(DailyRadarTime);
        if (scheduled <= now.DateTime || _lastDailyRadarDate == DateOnly.FromDateTime(now.DateTime))
            scheduled = scheduled.AddDays(1);
        return scheduled.ToString("dd/MM à HH:mm");
    }
}
