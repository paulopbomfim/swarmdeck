using SwarmDeck.Contracts;
using SwarmDeck.Server.Services;
using SwarmDeck.Server.Storage;

namespace SwarmDeck.Server.Endpoints;

public static class BoardRestEndpoints
{
    public static IEndpointRouteBuilder MapBoardRestEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/board", (SqliteBoardStore store) => Results.Ok(store.GetSnapshot()));

        api.MapGet("/tasks/{code}", (string code, SqliteBoardStore store) =>
        {
            var task = store.GetTask(code);
            return task is null ? Results.NotFound() : Results.Ok(task);
        });

        api.MapPost("/agents/register", async (RegisterAgentPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.RegisterAgent(payload), broadcaster, ct));

        api.MapPost("/agents/heartbeat", async (AgentHeartbeatPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.AgentHeartbeat(payload), broadcaster, ct));

        api.MapPost("/tasks", async (CreateTaskPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.CreateTask(payload), broadcaster, ct));

        api.MapDelete("/tasks/{code}", async (string code, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.DeleteTask(code), broadcaster, ct));

        api.MapPost("/tasks/{code}/move", async (string code, MoveTaskPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.MoveTask(code, payload), broadcaster, ct));

        api.MapPost("/tasks/{code}/reschedule", async (string code, RescheduleTaskPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.RescheduleTask(code, payload), broadcaster, ct));

        api.MapPost("/tasks/{code}/claim", async (string code, ClaimTaskPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.ClaimTask(code, payload), broadcaster, ct));

        api.MapPost("/tasks/{code}/release", async (string code, ReleaseTaskPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.ReleaseTask(code, payload), broadcaster, ct));

        api.MapPost("/tasks/{code}/progress", async (string code, UpdateProgressPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.UpdateTaskProgress(code, payload), broadcaster, ct));

        api.MapPost("/tasks/{code}/logs", async (string code, AppendLogPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.AppendLog(code, payload), broadcaster, ct));

        api.MapPost("/tasks/{code}/artifacts", async (string code, AttachArtifactPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.AttachArtifact(code, payload), broadcaster, ct));

        api.MapPost("/tasks/{code}/metrics", async (string code, RecordUsagePayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.RecordUsageMetrics(code, payload), broadcaster, ct));

        api.MapPost("/tasks/{code}/comments", async (string code, PostCommentPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.PostComment(code, payload), broadcaster, ct));

        api.MapPost("/tasks/{code}/hitl/request", async (string code, RequestHumanReviewPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.RequestHumanReview(code, payload), broadcaster, ct));

        api.MapPost("/tasks/{code}/hitl/approve", async (string code, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.ApproveHitl(code), broadcaster, ct));

        api.MapPost("/tasks/{code}/hitl/changes", async (string code, RequestChangesPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.RequestHitlChanges(code, payload.Feedback), broadcaster, ct));

        api.MapPost("/dependencies", async (AddDependencyPayload payload, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.AddDependency(payload.PredecessorCode, payload.SuccessorCode), broadcaster, ct));

        api.MapDelete("/dependencies/{predecessor}/{successor}", async (string predecessor, string successor, SqliteBoardStore store, BoardEventBroadcaster broadcaster, CancellationToken ct) =>
            await ExecuteAndBroadcastAsync(() => store.RemoveDependency(predecessor, successor), broadcaster, ct));

        return app;
    }

    private static async Task<IResult> ExecuteAndBroadcastAsync(
        Func<BoardOperationResponseDto> action,
        BoardEventBroadcaster broadcaster,
        CancellationToken ct)
    {
        var response = action();
        if (response.Succeeded && response.Snapshot is not null)
        {
            await broadcaster.BroadcastSnapshotAsync(response.Snapshot, ct);
        }

        return Results.Ok(response);
    }
}
