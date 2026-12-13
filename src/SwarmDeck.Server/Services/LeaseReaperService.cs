using SwarmDeck.Server.Storage;

namespace SwarmDeck.Server.Services;

public sealed class LeaseReaperService(
    SqliteBoardStore store,
    BoardEventBroadcaster broadcaster,
    ILogger<LeaseReaperService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                if (store.ReapExpiredLeasesAndOfflineAgents(out var snapshot))
                {
                    logger.LogInformation("LeaseReaper liberou leases expirados / atualizou presença offline.");
                    await broadcaster.BroadcastSnapshotAsync(snapshot, stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Erro no LeaseReaperService.");
            }
        }
    }
}
