namespace SwarmDeck.Contracts;

public sealed record AgentDto(
    string Id,
    string Name,
    string Role,
    string Model,
    string AccentHex,
    string[] Capabilities,
    AgentPresenceStatusDto Status,
    string? ActiveTaskCode,
    int HeartbeatSeconds,
    int TasksDone,
    int AvgCycleMinutes,
    int ApprovalRate);

public sealed record ExecutionLogDto(
    string Time,
    ExecutionLogLevelDto Level,
    string Message);

public sealed record TaskArtifactDto(
    ArtifactKindDto Kind,
    string Title,
    string Summary,
    string Preview);

public sealed record TaskCommentDto(
    bool IsHuman,
    string Author,
    string Time,
    string Body);

public sealed record BoardTaskDto(
    string Code,
    string Title,
    string Description,
    string Area,
    BoardTaskStatusDto Status,
    TaskPriorityDto Priority,
    int EstimatedMinutes,
    int Progress,
    string? AssignedAgentId,
    int? LeaseSeconds,
    long FencingToken,
    bool RequiresHitl,
    ApprovalStatusDto ApprovalStatus,
    int Tokens,
    decimal CostUsd,
    int PlannedStartMinutes,
    int PlannedEndMinutes,
    int? ActualStartMinutes,
    int? ActualEndMinutes,
    string[] DependsOnCodes,
    string[] ActiveBlockerCodes,
    ExecutionLogDto[] Logs,
    TaskArtifactDto[] Artifacts,
    TaskCommentDto[] Comments);

public sealed record BoardSnapshotDto(
    AgentDto[] Agents,
    BoardTaskDto[] Tasks,
    string ServerClockLabel,
    DateTimeOffset GeneratedAtUtc);

public sealed record BoardToastDto(
    string Title,
    string Detail,
    ToastToneDto Tone);

public sealed record BoardOperationResponseDto(
    bool Succeeded,
    BoardToastDto Toast,
    BoardSnapshotDto? Snapshot = null,
    string? TaskCode = null,
    long? FencingToken = null);

// REST Request Payloads
public sealed record RegisterAgentPayload(
    string Id,
    string Name,
    string Role,
    string Model,
    string[] Capabilities);

public sealed record AgentHeartbeatPayload(
    string AgentId,
    string? TaskCode = null,
    int? ExtendLeaseSeconds = null);

public sealed record CreateTaskPayload(
    string Title,
    string Description,
    string Area,
    TaskPriorityDto Priority,
    int EstimatedMinutes,
    bool RequiresHitl,
    bool StartInReady,
    string[] DependsOnCodes);

public sealed record MoveTaskPayload(
    BoardTaskStatusDto TargetStatus,
    int? TargetIndexInColumn = null);

public sealed record RescheduleTaskPayload(
    int PlannedStartMinutes,
    int PlannedEndMinutes);

public sealed record ClaimTaskPayload(
    string AgentId,
    int LeaseTtlSeconds = 300);

public sealed record ReleaseTaskPayload(
    string? AgentId = null,
    string? Reason = null);

public sealed record UpdateProgressPayload(
    string AgentId,
    int ProgressPercent,
    long? FencingToken = null,
    string? StatusNote = null);

public sealed record AppendLogPayload(
    string? AgentId,
    ExecutionLogLevelDto Level,
    string Message);

public sealed record AttachArtifactPayload(
    string? AgentId,
    ArtifactKindDto Kind,
    string Title,
    string Summary,
    string Preview);

public sealed record RecordUsagePayload(
    string AgentId,
    int InputTokens,
    int OutputTokens,
    decimal EstimatedCostUsd,
    int? DurationMinutes = null);

public sealed record PostCommentPayload(
    bool IsHuman,
    string Author,
    string Body);

public sealed record RequestChangesPayload(
    string? Feedback);

public sealed record RequestHumanReviewPayload(
    string AgentId,
    string? Summary = null);

public sealed record AddDependencyPayload(
    string PredecessorCode,
    string SuccessorCode);

public static class BoardHubEvents
{
    public const string HubRoute = "/hubs/board";
    public const string BoardUpdated = "BoardUpdated";
}
