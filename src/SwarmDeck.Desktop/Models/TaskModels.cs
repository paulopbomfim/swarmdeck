using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SwarmDeck.Desktop.Models;

public sealed record ExecutionLogItem(
    string Time,
    ExecutionLogLevel Level,
    string Message)
{
    public string LevelLabel => Level.ToString();

    public IBrush LevelBrush => Level switch
    {
        ExecutionLogLevel.Milestone => new SolidColorBrush(Color.Parse("#22C55E")),
        ExecutionLogLevel.ToolCall => new SolidColorBrush(Color.Parse("#4F8CFF")),
        ExecutionLogLevel.Thought => new SolidColorBrush(Color.Parse("#A78BFA")),
        ExecutionLogLevel.Warning => new SolidColorBrush(Color.Parse("#F59E0B")),
        ExecutionLogLevel.Error => new SolidColorBrush(Color.Parse("#EF4444")),
        _ => new SolidColorBrush(Color.Parse("#8A96AD"))
    };
}

public sealed record TaskArtifactItem(
    ArtifactKind Kind,
    string Title,
    string Summary,
    string Preview)
{
    public string KindLabel => Kind.ToString();
}

public sealed record TaskCommentItem(
    bool IsHuman,
    string Author,
    string Time,
    string Body);

public sealed record DependencyChipItem(
    string Code,
    BoardTaskStatus Status,
    bool IsResolved)
{
    public string DisplayLabel => IsResolved
        ? $"✓ {Code} ({Status})"
        : $"🔒 {Code} ({Status})";

    public IBrush AccentBrush => IsResolved
        ? new SolidColorBrush(Color.Parse("#22C55E"))
        : new SolidColorBrush(Color.Parse("#EF4444"));
}

public sealed record ToastMessage(
    string Title,
    string Detail,
    ToastTone Tone);

public sealed partial class BoardTaskItem : ObservableObject
{
    public string Code { get; }

    [ObservableProperty]
    private string _title;

    [ObservableProperty]
    private string _description;

    [ObservableProperty]
    private string _area;

    [ObservableProperty]
    private BoardTaskStatus _status;

    [ObservableProperty]
    private TaskPriority _priority;

    [ObservableProperty]
    private int _estimatedMinutes;

    [ObservableProperty]
    private int _progress;

    [ObservableProperty]
    private AgentItem? _assignedAgent;

    [ObservableProperty]
    private int? _leaseSeconds;

    [ObservableProperty]
    private long _fencingToken;

    [ObservableProperty]
    private bool _requiresHitl;

    [ObservableProperty]
    private ApprovalStatus _approvalStatus;

    [ObservableProperty]
    private int _tokens;

    [ObservableProperty]
    private decimal _costUsd;

    [ObservableProperty]
    private bool _isBeingDragged;

    public int PlannedStartMinutes { get; set; }
    public int PlannedEndMinutes { get; set; }
    public int? ActualStartMinutes { get; set; }
    public int? ActualEndMinutes { get; set; }

    public ObservableCollection<string> DependsOnCodes { get; } = [];
    public ObservableCollection<string> ActiveBlockerCodes { get; } = [];
    public ObservableCollection<ExecutionLogItem> Logs { get; } = [];
    public ObservableCollection<TaskArtifactItem> Artifacts { get; } = [];
    public ObservableCollection<TaskCommentItem> Comments { get; } = [];

    public string EstimatedLabel => $"~{EstimatedMinutes}m";
    public string ProgressLabel => $"{Progress}%";
    public bool IsWorking => Status == BoardTaskStatus.InProgress;
    public bool IsHitlPending => Status == BoardTaskStatus.InReview && ApprovalStatus == ApprovalStatus.Pending;
    public bool HasActiveBlockers => ActiveBlockerCodes.Count > 0;
    public bool HasLease => LeaseSeconds.HasValue;
    public bool HasArtifacts => Artifacts.Count > 0;
    public bool HasTokens => Tokens > 0;
    public bool HasAgent => AssignedAgent is not null;

    public string LeaseLabel => LeaseSeconds.HasValue
        ? $"⏱ {LeaseSeconds.Value / 60:00}:{LeaseSeconds.Value % 60:00}"
        : string.Empty;

    public string LeaseAndFencingLabel => LeaseSeconds.HasValue
        ? $"⏱ {LeaseSeconds.Value / 60:00}:{LeaseSeconds.Value % 60:00} · #{FencingToken}"
        : (FencingToken > 0 ? $"Finalizado (#{FencingToken})" : "Sem lock");

    public string TokensLabel => FormatTokens(Tokens);
    public string ArtifactsLabel => $"📎 {Artifacts.Count}";
    public string TelemetryLabel => $"{FormatTokens(Tokens)} tok · ${CostUsd:0.00}";
    public string StatusAndAreaLabel => $"{StatusLabel} · {Area}";
    public string AgentDisplayName => AssignedAgent?.Name ?? "Livre para claim";

    public string StatusLabel => Status switch
    {
        BoardTaskStatus.Backlog => "Backlog",
        BoardTaskStatus.Ready => "Ready",
        BoardTaskStatus.InProgress => "In Progress",
        BoardTaskStatus.InReview => "In Review (HITL)",
        BoardTaskStatus.Blocked => "Blocked (DAG)",
        BoardTaskStatus.Done => "Done",
        _ => Status.ToString()
    };

    public string PriorityLabel => Priority switch
    {
        TaskPriority.Critical => "Crítica",
        TaskPriority.High => "Alta",
        TaskPriority.Medium => "Média",
        _ => "Baixa"
    };

    public IBrush PriorityDotBrush => Priority switch
    {
        TaskPriority.Critical => new SolidColorBrush(Color.Parse("#EF4444")),
        TaskPriority.High => new SolidColorBrush(Color.Parse("#F59E0B")),
        TaskPriority.Medium => new SolidColorBrush(Color.Parse("#4F8CFF")),
        _ => new SolidColorBrush(Color.Parse("#8A96AD"))
    };

    public IBrush AgentAccentBrush => AssignedAgent?.AccentBrush
        ?? new SolidColorBrush(Color.Parse("#4F8CFF"));

    public IBrush CardBorderBrush => IsHitlPending
        ? new SolidColorBrush(Color.Parse("#F59E0B"))
        : IsWorking
            ? new SolidColorBrush(Color.Parse("#4F8CFF"))
            : new SolidColorBrush(Color.Parse("#263044"));

    public BoardTaskItem(
        string code,
        string title,
        string description,
        string area,
        BoardTaskStatus status,
        TaskPriority priority,
        int estimatedMinutes)
    {
        Code = code;
        _title = title;
        _description = description;
        _area = area;
        _status = status;
        _priority = priority;
        _estimatedMinutes = estimatedMinutes;

        ActiveBlockerCodes.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasActiveBlockers));
        Artifacts.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasArtifacts));
            OnPropertyChanged(nameof(ArtifactsLabel));
        };
    }

    public static string FormatTokens(int count)
    {
        if (count <= 0) return "0";
        if (count >= 1_000_000) return $"{count / 1_000_000.0:0.00}M";
        if (count >= 1_000) return $"{Math.Round(count / 1000.0):0}k";
        return count.ToString();
    }

    partial void OnStatusChanged(BoardTaskStatus value)
    {
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(IsHitlPending));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusAndAreaLabel));
        OnPropertyChanged(nameof(CardBorderBrush));
    }

    partial void OnApprovalStatusChanged(ApprovalStatus value)
    {
        OnPropertyChanged(nameof(IsHitlPending));
        OnPropertyChanged(nameof(CardBorderBrush));
    }

    partial void OnPriorityChanged(TaskPriority value)
    {
        OnPropertyChanged(nameof(PriorityLabel));
        OnPropertyChanged(nameof(PriorityDotBrush));
    }

    partial void OnEstimatedMinutesChanged(int value) => OnPropertyChanged(nameof(EstimatedLabel));
    partial void OnProgressChanged(int value) => OnPropertyChanged(nameof(ProgressLabel));

    partial void OnAssignedAgentChanged(AgentItem? value)
    {
        OnPropertyChanged(nameof(HasAgent));
        OnPropertyChanged(nameof(AgentDisplayName));
        OnPropertyChanged(nameof(AgentAccentBrush));
    }

    partial void OnLeaseSecondsChanged(int? value)
    {
        OnPropertyChanged(nameof(HasLease));
        OnPropertyChanged(nameof(LeaseLabel));
        OnPropertyChanged(nameof(LeaseAndFencingLabel));
    }

    partial void OnFencingTokenChanged(long value) => OnPropertyChanged(nameof(LeaseAndFencingLabel));

    partial void OnTokensChanged(int value)
    {
        OnPropertyChanged(nameof(HasTokens));
        OnPropertyChanged(nameof(TokensLabel));
        OnPropertyChanged(nameof(TelemetryLabel));
    }

    partial void OnCostUsdChanged(decimal value) => OnPropertyChanged(nameof(TelemetryLabel));
    partial void OnAreaChanged(string value) => OnPropertyChanged(nameof(StatusAndAreaLabel));
}
