namespace SwarmDeck.Contracts;

public enum BoardTaskStatusDto
{
    Backlog,
    Ready,
    InProgress,
    InReview,
    Blocked,
    Done
}

public enum TaskPriorityDto
{
    Low,
    Medium,
    High,
    Critical
}

public enum ApprovalStatusDto
{
    None,
    Pending,
    Approved,
    ChangesRequested
}

public enum AgentPresenceStatusDto
{
    Online,
    Working,
    WaitingApproval,
    Offline
}

public enum ExecutionLogLevelDto
{
    Info,
    Thought,
    ToolCall,
    Milestone,
    Warning,
    Error
}

public enum ArtifactKindDto
{
    Diff,
    Report,
    File,
    Link
}

public enum ToastToneDto
{
    Primary,
    Success,
    Warning,
    Error
}
