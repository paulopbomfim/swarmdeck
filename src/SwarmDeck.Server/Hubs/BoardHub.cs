using Microsoft.AspNetCore.SignalR;
using SwarmDeck.Contracts;
using SwarmDeck.Server.Storage;

namespace SwarmDeck.Server.Hubs;

public sealed class BoardHub(SqliteBoardStore store) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var snapshot = store.GetSnapshot();
        await Clients.Caller.SendAsync(BoardHubEvents.BoardUpdated, snapshot);
        await base.OnConnectedAsync();
    }

    public Task<BoardSnapshotDto> GetSnapshot() => Task.FromResult(store.GetSnapshot());
}
