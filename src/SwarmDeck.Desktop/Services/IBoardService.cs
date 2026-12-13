using System.Collections.ObjectModel;
using SwarmDeck.Desktop.Models;

namespace SwarmDeck.Desktop.Services;

public sealed record OperationResult(bool Succeeded, ToastMessage Toast);

public sealed record MoveValidationResult(bool IsAllowed, string FeedbackText);

public sealed record ServerProbeResult(bool Reachable, bool Authenticated, bool AuthRequired, string Message);

public sealed record CreateTaskRequest(
    string Title,
    string Description,
    string Area,
    TaskPriority Priority,
    int EstimatedMinutes,
    bool RequiresHitl,
    bool StartInReady,
    IReadOnlyList<string> DependsOnCodes);

public sealed record RegisterAgentRequest(
    string Id,
    string Name,
    string Role,
    string Model,
    string[] Capabilities);

public interface IBoardService
{
    ObservableCollection<AgentItem> Agents { get; }
    ObservableCollection<BoardTaskItem> Tasks { get; }
    int CurrentTimeMinutes { get; }
    string CurrentClockLabel { get; }
    string ServerUrl { get; }
    string? ApiKey { get; }
    string McpEndpointUrl { get; }
    bool IsConnected { get; }
    string ConnectionStatusText { get; }

    event Action? BoardChanged;
    event Action? ConnectionStateChanged;
    event Action<ToastMessage>? NotificationReceived;

    Task ConnectAsync();
    Task ReconnectAsync(string? serverUrl = null, string? apiKey = null);
    Task<ServerProbeResult> ProbeServerAsync(string serverUrl, string? apiKey);

    BoardTaskItem? FindTask(string code);
    IReadOnlyList<BoardTaskItem> GetDependents(string taskCode);
    IReadOnlyList<DependencyChipItem> GetPredecessorChips(BoardTaskItem task);
    IReadOnlyList<DependencyChipItem> GetSuccessorChips(BoardTaskItem task);
    IReadOnlySet<string> ComputeCriticalPath();

    OperationResult RegisterAgent(RegisterAgentRequest request);
    OperationResult CreateTask(CreateTaskRequest request);
    OperationResult DeleteTask(string taskCode);
    OperationResult RescheduleTask(string taskCode, int plannedStartMinutes, int plannedEndMinutes);
    MoveValidationResult ValidateMove(string taskCode, BoardTaskStatus targetStatus);
    OperationResult MoveTaskToStatus(string taskCode, BoardTaskStatus targetStatus, int? targetIndexInColumn = null);
    OperationResult ClaimTask(string taskCode, string agentId);
    OperationResult ForceUnlock(string taskCode);
    OperationResult ApproveHitl(string taskCode);
    OperationResult RequestHitlChanges(string taskCode, string? feedback);
    OperationResult ToggleQueueReadiness(string taskCode);
    OperationResult PostHumanComment(string taskCode, string comment);
}
