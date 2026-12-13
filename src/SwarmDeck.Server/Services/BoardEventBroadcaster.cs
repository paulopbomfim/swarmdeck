using Microsoft.AspNetCore.SignalR;
using SwarmDeck.Contracts;
using SwarmDeck.Server.Hubs;

namespace SwarmDeck.Server.Services;

public sealed class BoardEventBroadcaster(IHubContext<BoardHub> hubContext)
{
    public Task BroadcastSnapshotAsync(BoardSnapshotDto? snapshot, CancellationToken ct = default)
    {
        if (snapshot is null)
        {
            return Task.CompletedTask;
        }

        return hubContext.Clients.All.SendAsync(BoardHubEvents.BoardUpdated, snapshot, ct);
    }
}
