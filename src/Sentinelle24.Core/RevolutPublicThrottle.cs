namespace Sentinelle24.Core;

/// <summary>
/// Espace les appels publics Revolut X provenant des différents composants.
/// La limite documentée est d'une requête par seconde.
/// </summary>
internal static class RevolutPublicThrottle
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(1_050);
    private static DateTimeOffset _lastRequestStartedUtc = DateTimeOffset.MinValue;

    internal static async Task WaitTurnAsync(CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var remaining = MinimumInterval - (DateTimeOffset.UtcNow - _lastRequestStartedUtc);
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining, token).ConfigureAwait(false);
            _lastRequestStartedUtc = DateTimeOffset.UtcNow;
        }
        finally
        {
            Gate.Release();
        }
    }
}
