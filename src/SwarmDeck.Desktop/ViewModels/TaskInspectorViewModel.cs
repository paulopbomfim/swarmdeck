using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwarmDeck.Desktop.Models;
using SwarmDeck.Desktop.Services;

namespace SwarmDeck.Desktop.ViewModels;

public sealed partial class TaskInspectorViewModel : ViewModelBase
{
    private readonly IBoardService _boardService;
    private readonly Action<ToastMessage> _showToast;

    public ObservableCollection<AgentItem> ClaimableAgents => _boardService.Agents;
    public ObservableCollection<DependencyChipItem> PredecessorChips { get; } = [];
    public ObservableCollection<DependencyChipItem> SuccessorChips { get; } = [];
    public ObservableCollection<ExecutionLogItem> ReversedLogs { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private BoardTaskItem? _task;

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private string _hitlFeedbackText = string.Empty;

    [ObservableProperty]
    private string _newCommentText = string.Empty;

    public bool IsOverviewTab => SelectedTabIndex == 0;
    public bool IsLogsTab => SelectedTabIndex == 1;
    public bool IsArtifactsTab => SelectedTabIndex == 2;
    public bool IsHitlTab => SelectedTabIndex == 3;

    public bool HasPredecessors => PredecessorChips.Count > 0;
    public bool HasSuccessors => SuccessorChips.Count > 0;
    public bool HasLogs => ReversedLogs.Count > 0;
    public bool HasArtifacts => Task is not null && Task.Artifacts.Count > 0;
    public bool HasComments => Task is not null && Task.Comments.Count > 0;

    public bool CanClaim => Task is not null && Task.Status == BoardTaskStatus.Ready && ClaimableAgents.Count > 0;
    public bool ShowNoAgentsClaimHint => Task is not null && Task.Status == BoardTaskStatus.Ready && ClaimableAgents.Count == 0;
    public bool CanForceUnlock => Task is not null && Task.Status == BoardTaskStatus.InProgress && Task.HasLease;
    public bool CanApproveHitl => Task is not null && Task.IsHitlPending;
    public bool CanToggleQueue => Task is not null && (Task.Status == BoardTaskStatus.Backlog || Task.Status == BoardTaskStatus.Ready);
    public string QueueToggleLabel => Task?.Status == BoardTaskStatus.Backlog ? "+ Promover para Ready" : "Devolver ao Backlog";

    public string LogsTabLabel => $"Logs ({Task?.Logs.Count ?? 0})";
    public string ArtifactsTabLabel => $"Artefatos ({Task?.Artifacts.Count ?? 0})";
    public string HitlTabLabel => Task?.IsHitlPending == true ? "HITL ●" : $"Revisão ({Task?.Comments.Count ?? 0})";
    public string ApprovalStatusLabel => Task?.ApprovalStatus.ToString() ?? "None";

    public string HitlApprovalHint
    {
        get
        {
            if (Task is null) return string.Empty;
            var dependents = _boardService.GetDependents(Task.Code);
            return dependents.Count > 0
                ? $"Aprovar esta entrega concluirá {Task.Code} e desbloqueará automaticamente: {string.Join(", ", dependents.Select(d => d.Code))}."
                : $"Aprovar concluirá {Task.Code} e atualizará as métricas de throughput e telemetria.";
        }
    }

    public TaskInspectorViewModel(
        IBoardService boardService,
        Action<ToastMessage> showToast)
    {
        _boardService = boardService;
        _showToast = showToast;
        _boardService.BoardChanged += OnBoardChanged;
    }

    public void Open(BoardTaskItem task, int? initialTab = null)
    {
        Task = task;
        HitlFeedbackText = string.Empty;
        NewCommentText = string.Empty;
        SelectedTabIndex = initialTab ?? (task.IsHitlPending ? 3 : 0);
        RefreshDerivedState();
        IsOpen = true;
    }

    [RelayCommand]
    private void Close()
    {
        IsOpen = false;
        Task = null;
    }

    [RelayCommand]
    private void SelectTab(string indexText)
    {
        if (int.TryParse(indexText, out var idx))
        {
            SelectedTabIndex = idx;
        }
    }

    [RelayCommand]
    private void OpenRelatedTask(string code)
    {
        var related = _boardService.FindTask(code);
        if (related is not null)
        {
            Open(related, 0);
        }
    }

    [RelayCommand]
    private void ClaimForAgent(string agentId)
    {
        if (Task is null) return;
        var res = _boardService.ClaimTask(Task.Code, agentId);
        _showToast(res.Toast);
    }

    [RelayCommand]
    private void ForceUnlock()
    {
        if (Task is null) return;
        var res = _boardService.ForceUnlock(Task.Code);
        _showToast(res.Toast);
    }

    [RelayCommand]
    private void ApproveHitl()
    {
        if (Task is null) return;
        var res = _boardService.ApproveHitl(Task.Code);
        _showToast(res.Toast);
    }

    [RelayCommand]
    private void RequestChanges()
    {
        if (Task is null) return;
        var res = _boardService.RequestHitlChanges(Task.Code, HitlFeedbackText);
        HitlFeedbackText = string.Empty;
        _showToast(res.Toast);
    }

    [RelayCommand]
    private void ToggleQueue()
    {
        if (Task is null) return;
        var res = _boardService.ToggleQueueReadiness(Task.Code);
        _showToast(res.Toast);
    }

    [RelayCommand]
    private void DeleteTask()
    {
        if (Task is null) return;
        var code = Task.Code;
        Close();
        var res = _boardService.DeleteTask(code);
        _showToast(res.Toast);
    }

    [RelayCommand]
    private void PostComment()
    {
        if (Task is null || string.IsNullOrWhiteSpace(NewCommentText)) return;
        var res = _boardService.PostHumanComment(Task.Code, NewCommentText);
        if (res.Succeeded)
        {
            NewCommentText = string.Empty;
        }

        _showToast(res.Toast);
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsOverviewTab));
        OnPropertyChanged(nameof(IsLogsTab));
        OnPropertyChanged(nameof(IsArtifactsTab));
        OnPropertyChanged(nameof(IsHitlTab));
    }

    private void OnBoardChanged()
    {
        if (!IsOpen || Task is null) return;
        if (_boardService.FindTask(Task.Code) is null)
        {
            Close();
            return;
        }

        RefreshDerivedState();
    }

    private void RefreshDerivedState()
    {
        PredecessorChips.Clear();
        SuccessorChips.Clear();
        ReversedLogs.Clear();

        if (Task is not null)
        {
            foreach (var p in _boardService.GetPredecessorChips(Task))
                PredecessorChips.Add(p);

            foreach (var s in _boardService.GetSuccessorChips(Task))
                SuccessorChips.Add(s);

            for (var i = Task.Logs.Count - 1; i >= 0; i--)
                ReversedLogs.Add(Task.Logs[i]);
        }

        OnPropertyChanged(nameof(HasPredecessors));
        OnPropertyChanged(nameof(HasSuccessors));
        OnPropertyChanged(nameof(HasLogs));
        OnPropertyChanged(nameof(HasArtifacts));
        OnPropertyChanged(nameof(HasComments));
        OnPropertyChanged(nameof(CanClaim));
        OnPropertyChanged(nameof(ShowNoAgentsClaimHint));
        OnPropertyChanged(nameof(CanForceUnlock));
        OnPropertyChanged(nameof(CanApproveHitl));
        OnPropertyChanged(nameof(CanToggleQueue));
        OnPropertyChanged(nameof(QueueToggleLabel));
        OnPropertyChanged(nameof(LogsTabLabel));
        OnPropertyChanged(nameof(ArtifactsTabLabel));
        OnPropertyChanged(nameof(HitlTabLabel));
        OnPropertyChanged(nameof(ApprovalStatusLabel));
        OnPropertyChanged(nameof(HitlApprovalHint));
    }
}
