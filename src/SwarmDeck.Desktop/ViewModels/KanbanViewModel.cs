using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwarmDeck.Desktop.Models;
using SwarmDeck.Desktop.Services;

namespace SwarmDeck.Desktop.ViewModels;

public sealed partial class KanbanViewModel : ViewModelBase
{
    private readonly IBoardService _boardService;
    private readonly Action<BoardTaskItem, int?> _openInspector;
    private readonly Action<ToastMessage> _showToast;
    private bool _isRebuildingAgentOptions;

    public ObservableCollection<KanbanColumnViewModel> Columns { get; } = [];
    public ObservableCollection<AgentFilterOption> AgentFilterOptions { get; } = [];
    public ObservableCollection<SelectableDependencyItem> AvailableDependencies { get; } = [];

    public IReadOnlyList<string> PriorityFilterOptions { get; } =
    [
        "Prioridade: Todas",
        "Crítica",
        "Alta",
        "Média",
        "Baixa"
    ];

    public IReadOnlyList<string> CreatePriorityOptions { get; } =
    [
        "Baixa",
        "Média",
        "Alta",
        "Crítica"
    ];

    public IReadOnlyList<string> AreaSuggestions { get; } =
    [
        "Core",
        "Avalonia UI",
        "Qualidade",
        "Telemetria",
        "HITL"
    ];

    [ObservableProperty]
    private string _selectedAgentFilter = "all";

    [ObservableProperty]
    private AgentFilterOption? _selectedAgentFilterOption;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private int _selectedPriorityFilterIndex;

    [ObservableProperty]
    private int _visibleTaskCount;

    public bool HasAvailableDependencies => AvailableDependencies.Count > 0;

    // Floating Drag & Drop Preview state
    [ObservableProperty]
    private BoardTaskItem? _draggedTask;

    [ObservableProperty]
    private string _dragFeedbackText = string.Empty;

    [ObservableProperty]
    private bool _isDragTargetValid = true;

    public bool IsDraggingCard => DraggedTask is not null;
    public bool HasDragFeedback => !string.IsNullOrEmpty(DragFeedbackText);
    public bool HasActiveFilters =>
        SelectedAgentFilter != "all" ||
        !string.IsNullOrWhiteSpace(SearchQuery) ||
        SelectedPriorityFilterIndex > 0;

    // Create Task Modal state
    [ObservableProperty]
    private bool _isCreateModalOpen;

    [ObservableProperty]
    private string _newTaskTitle = string.Empty;

    [ObservableProperty]
    private string _newTaskDescription = string.Empty;

    [ObservableProperty]
    private string _newTaskArea = "Core";

    [ObservableProperty]
    private int _newTaskPriorityIndex = 2; // Alta

    [ObservableProperty]
    private decimal? _newTaskEstimatedMinutes = 60m;

    [ObservableProperty]
    private bool _newTaskRequiresHitl = true;

    [ObservableProperty]
    private bool _newTaskStartInReady = true;

    public KanbanViewModel(
        IBoardService boardService,
        Action<BoardTaskItem, int?> openInspector,
        Action<ToastMessage> showToast)
    {
        _boardService = boardService;
        _openInspector = openInspector;
        _showToast = showToast;

        Columns.Add(new KanbanColumnViewModel(BoardTaskStatus.Backlog, "BACKLOG", "#8A96AD"));
        Columns.Add(new KanbanColumnViewModel(BoardTaskStatus.Ready, "READY", "#38BDF8"));
        Columns.Add(new KanbanColumnViewModel(BoardTaskStatus.InProgress, "IN PROGRESS", "#4F8CFF", wipLimit: 4));
        Columns.Add(new KanbanColumnViewModel(BoardTaskStatus.InReview, "IN REVIEW (HITL)", "#F59E0B", wipLimit: 3));
        Columns.Add(new KanbanColumnViewModel(BoardTaskStatus.Blocked, "BLOCKED (DAG)", "#EF4444"));
        Columns.Add(new KanbanColumnViewModel(BoardTaskStatus.Done, "DONE", "#22C55E"));

        _boardService.BoardChanged += RefreshBoard;
        RefreshBoard();
    }

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        RefreshColumnsOnly();
    }

    partial void OnSelectedPriorityFilterIndexChanged(int value)
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        RefreshColumnsOnly();
    }

    partial void OnSelectedAgentFilterOptionChanged(AgentFilterOption? value)
    {
        if (_isRebuildingAgentOptions || value is null)
        {
            return;
        }

        if (SelectedAgentFilter != value.FilterKey)
        {
            SelectedAgentFilter = value.FilterKey;
        }
    }

    partial void OnSelectedAgentFilterChanged(string value)
    {
        var matching = AgentFilterOptions.FirstOrDefault(o => o.FilterKey == value);
        if (matching is not null && SelectedAgentFilterOption != matching)
        {
            _isRebuildingAgentOptions = true;
            SelectedAgentFilterOption = matching;
            _isRebuildingAgentOptions = false;
        }

        OnPropertyChanged(nameof(HasActiveFilters));
        RefreshColumnsOnly();
    }

    partial void OnDraggedTaskChanged(BoardTaskItem? value) => OnPropertyChanged(nameof(IsDraggingCard));
    partial void OnDragFeedbackTextChanged(string value) => OnPropertyChanged(nameof(HasDragFeedback));

    [RelayCommand]
    private void SelectAgentFilter(string filterKey)
    {
        SelectedAgentFilter = SelectedAgentFilter == filterKey && filterKey != "all"
            ? "all"
            : filterKey;
    }

    [RelayCommand]
    private void ClearFilters()
    {
        SelectedAgentFilter = "all";
        SearchQuery = string.Empty;
        SelectedPriorityFilterIndex = 0;
    }

    [RelayCommand]
    private void OpenTask(BoardTaskItem? task)
    {
        if (task is null) return;
        _openInspector(task, null);
    }

    [RelayCommand]
    private void OpenCreateModal()
    {
        NewTaskTitle = string.Empty;
        NewTaskDescription = string.Empty;
        NewTaskArea = "Core";
        NewTaskPriorityIndex = 2;
        NewTaskEstimatedMinutes = 60m;
        NewTaskRequiresHitl = true;
        NewTaskStartInReady = true;

        AvailableDependencies.Clear();
        foreach (var task in _boardService.Tasks.Where(t => t.Status != BoardTaskStatus.Done))
        {
            AvailableDependencies.Add(new SelectableDependencyItem(task.Code, $"{task.Code} · {task.Title}"));
        }

        OnPropertyChanged(nameof(HasAvailableDependencies));
        IsCreateModalOpen = true;
    }

    [RelayCommand]
    private void CancelCreateTask()
    {
        IsCreateModalOpen = false;
    }

    [RelayCommand]
    private void ConfirmCreateTask()
    {
        var priority = NewTaskPriorityIndex switch
        {
            0 => TaskPriority.Low,
            1 => TaskPriority.Medium,
            2 => TaskPriority.High,
            _ => TaskPriority.Critical
        };

        var selectedDeps = AvailableDependencies
            .Where(d => d.IsSelected)
            .Select(d => d.Code)
            .ToList();

        var result = _boardService.CreateTask(new CreateTaskRequest(
            NewTaskTitle,
            NewTaskDescription,
            NewTaskArea,
            priority,
            (int)(NewTaskEstimatedMinutes ?? 60m),
            NewTaskRequiresHitl,
            NewTaskStartInReady,
            selectedDeps));

        _showToast(result.Toast);
        if (result.Succeeded)
        {
            IsCreateModalOpen = false;
        }
    }

    public void BeginDrag(BoardTaskItem task)
    {
        task.IsBeingDragged = true;
        DraggedTask = task;
        IsDragTargetValid = true;
        DragFeedbackText = string.Empty;
    }

    public MoveValidationResult UpdateDragTarget(KanbanColumnViewModel? hoveredColumn)
    {
        foreach (var col in Columns)
        {
            col.IsDropTarget = false;
            col.IsInvalidDropTarget = false;
        }

        if (DraggedTask is null || hoveredColumn is null)
        {
            DragFeedbackText = string.Empty;
            IsDragTargetValid = true;
            return new MoveValidationResult(false, string.Empty);
        }

        var validation = _boardService.ValidateMove(DraggedTask.Code, hoveredColumn.Status);
        IsDragTargetValid = validation.IsAllowed;
        DragFeedbackText = validation.FeedbackText;

        if (validation.IsAllowed)
        {
            hoveredColumn.IsDropTarget = true;
        }
        else
        {
            hoveredColumn.IsInvalidDropTarget = true;
        }

        return validation;
    }

    public void CompleteDrag(KanbanColumnViewModel? targetColumn, int? targetIndexInColumn)
    {
        var task = DraggedTask;
        CancelDrag();

        if (task is null || targetColumn is null)
        {
            return;
        }

        var result = _boardService.MoveTaskToStatus(task.Code, targetColumn.Status, targetIndexInColumn);
        // Avoid noisy toast when dropping card back in its exact unchanged spot
        if (!result.Succeeded || result.Toast.Detail != "Já está nesta posição.")
        {
            _showToast(result.Toast);
        }
    }

    public void CancelDrag()
    {
        if (DraggedTask is not null)
        {
            DraggedTask.IsBeingDragged = false;
            DraggedTask = null;
        }

        DragFeedbackText = string.Empty;
        IsDragTargetValid = true;

        foreach (var col in Columns)
        {
            col.IsDropTarget = false;
            col.IsInvalidDropTarget = false;
        }
    }

    public void RefreshBoard()
    {
        RebuildAgentFilterOptions();
        RefreshColumnsOnly();
    }

    private void RebuildAgentFilterOptions()
    {
        _isRebuildingAgentOptions = true;
        try
        {
            AgentFilterOptions.Clear();
            AgentFilterOptions.Add(new AgentFilterOption(
                "all",
                "Todos os agentes",
                $"{_boardService.Tasks.Count} tarefas",
                null));

            foreach (var agent in _boardService.Agents)
            {
                var count = _boardService.Tasks.Count(t => t.AssignedAgent?.Id == agent.Id);
                AgentFilterOptions.Add(new AgentFilterOption(
                    agent.Id,
                    agent.Name,
                    $"{agent.StatusLabel} · {count}",
                    agent.AccentBrush));
            }

            var unassignedCount = _boardService.Tasks.Count(t => t.AssignedAgent is null);
            AgentFilterOptions.Add(new AgentFilterOption(
                "unassigned",
                "Sem dono",
                $"{unassignedCount} livres",
                null));

            SelectedAgentFilterOption =
                AgentFilterOptions.FirstOrDefault(o => o.FilterKey == SelectedAgentFilter)
                ?? AgentFilterOptions[0];
        }
        finally
        {
            _isRebuildingAgentOptions = false;
        }
    }

    private void RefreshColumnsOnly()
    {
        var filtered = GetFilteredTasks().ToList();
        VisibleTaskCount = filtered.Count;

        foreach (var column in Columns)
        {
            column.RefreshTasks(filtered.Where(t => t.Status == column.Status));
        }
    }

    private IEnumerable<BoardTaskItem> GetFilteredTasks()
    {
        var query = SearchQuery.Trim();
        return _boardService.Tasks.Where(t =>
        {
            if (SelectedAgentFilter != "all")
            {
                if (SelectedAgentFilter == "unassigned")
                {
                    if (t.AssignedAgent is not null) return false;
                }
                else if (t.AssignedAgent?.Id != SelectedAgentFilter)
                {
                    return false;
                }
            }

            if (SelectedPriorityFilterIndex > 0)
            {
                var targetPriority = SelectedPriorityFilterIndex switch
                {
                    1 => TaskPriority.Critical,
                    2 => TaskPriority.High,
                    3 => TaskPriority.Medium,
                    _ => TaskPriority.Low
                };
                if (t.Priority != targetPriority) return false;
            }

            if (!string.IsNullOrEmpty(query))
            {
                var match = t.Code.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || t.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || t.Area.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || (t.AssignedAgent?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
                if (!match) return false;
            }

            return true;
        });
    }
}
