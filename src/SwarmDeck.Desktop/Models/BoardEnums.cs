namespace SwarmDeck.Desktop.Models;

public enum BoardTaskStatus
{
    Backlog,
    Ready,
    InProgress,
    InReview,
    Blocked,
    Done
}

public enum TaskPriority
{
    Low,
    Medium,
    High,
    Critical
}

public enum ApprovalStatus
{
    None,
    Pending,
    Approved,
    ChangesRequested
}

public enum AgentPresenceStatus
{
    Online,
    Working,
    WaitingApproval,
    Offline
}

public enum ExecutionLogLevel
{
    Info,
    Thought,
    ToolCall,
    Milestone,
    Warning,
    Error
}

public enum ArtifactKind
{
    Diff,
    Report,
    File,
    Link
}

public enum ToastTone
{
    Primary,
    Success,
    Warning,
    Error
}
