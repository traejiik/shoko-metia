using Microsoft.Extensions.Hosting;

namespace Metia.History;

// This database belongs to Metia and can open before Shoko's library database.
// Never query the library or initialize the import baseline during host startup.
internal sealed class HistoryMaintenance(NotificationHistoryStore history, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        try
        {
            do
            {
                if (!history.IsAvailable)
                    return;
                history.Prune(clock.GetUtcNow());
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (InvalidOperationException) when (!history.IsAvailable)
        {
            // The store has already logged the failure and entered protected mode.
        }
    }
}
