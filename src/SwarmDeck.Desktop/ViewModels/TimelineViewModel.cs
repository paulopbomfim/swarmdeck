using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwarmDeck.Desktop.Models;
using SwarmDeck.Desktop.Services;

namespace SwarmDeck.Desktop.ViewModels;

public sealed partial class TimelineViewModel : ViewModelBase
{
    private const double GroupRowHeight = 36.0;
    private const double TaskRowHeight = 46.0;

    private static readonly string[] AreaPalette =
    [
        "#60A5FA",
        "#A78BFA",
        "#2DD4BF",
        "#FB923C",
        "#F472B6"
    ];

    private readonly IBoardService _boardService;
    private readonly Action<BoardTaskItem, int?> _openInspector;
    private readonly Action<ToastMessage> _showToast;
    private bool _isRebuildingAgentOptions;

    public ObservableCollection<AgentFilterOption> AgentFilterOptions { get; } = [];
    public ObservableCollection<TimelineRowModel> Rows { get; } = [];
    public ObservableCollection<TimelineTickModel> Ticks { get; } = [];
    public ObservableCollection<TimelineBarModel> Bars { get; } = [];
    public ObservableCollection<TimelineArrowModel> Arrows { get; } = [];

    [ObservableProperty]
    private TimelineGroupBy _groupBy = TimelineGroupBy.Agent;

    [ObservableProperty]
    private TimelineZoomLevel _zoomLevel = TimelineZoomLevel.Hours;

    [ObservableProperty]
    private bool _highlightCriticalPath = true;

    [ObservableProperty]
    private bool _includeBacklog;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _selectedAgentFilter = "all";

    [ObservableProperty]
    private AgentFilterOption? _selectedAgentFilterOption;

    [ObservableProperty]
    private double _chartWidth = 1000;

    [ObservableProperty]
    private double _chartHeight = 360;

    [ObservableProperty]
    private double _nowX;

    [ObservableProperty]
    private bool _isNowVisible;

    [ObservableProperty]
    private string _nowLabel = "AGORA";

    [ObservableProperty]
    private int _visibleTaskCount;

    [ObservableProperty]
    private int _dependencyCount;

    [ObservableProperty]
    private int _criticalPathCount;

    public bool HasRows => Rows.Count > 0;

    public int RangeStartMinutes { get; private set; } = 8 * 60;
    public int RangeEndMinutes { get; private set; } = 18 * 60;
    public double PixelsPerMinute { get; private set; } = 1.9;

    public bool IsGroupByAgent => GroupBy == TimelineGroupBy.Agent;
    public bool IsGroupByArea => GroupBy == TimelineGroupBy.Area;
    public bool IsZoomMinutes => ZoomLevel == TimelineZoomLevel.Minutes;
    public bool IsZoomHours => ZoomLevel == TimelineZoomLevel.Hours;
    public bool IsZoomFullDay => ZoomLevel == TimelineZoomLevel.FullDay;
    public bool HasActiveFilters => SelectedAgentFilter != "all" || !string.IsNullOrWhiteSpace(SearchQuery);

    public event Action? LayoutRebuilt;

    public TimelineViewModel(
        IBoardService boardService,
        Action<BoardTaskItem, int?> openInspector,
        Action<ToastMessage> showToast)
    {
        _boardService = boardService;
        _openInspector = openInspector;
        _showToast = showToast;

        _boardService.BoardChanged += RefreshAll;
        RefreshAll();
    }

    partial void OnGroupByChanged(TimelineGroupBy value)
    {
        OnPropertyChanged(nameof(IsGroupByAgent));
        OnPropertyChanged(nameof(IsGroupByArea));
        RebuildLayout();
    }

    partial void OnZoomLevelChanged(TimelineZoomLevel value)
    {
        OnPropertyChanged(nameof(IsZoomMinutes));
        OnPropertyChanged(nameof(IsZoomHours));
        OnPropertyChanged(nameof(IsZoomFullDay));
        RebuildLayout();
    }

    partial void OnHighlightCriticalPathChanged(bool value) => RebuildLayout();
    partial void OnIncludeBacklogChanged(bool value) => RebuildLayout();

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        RebuildLayout();
    }

    partial void OnSelectedAgentFilterOptionChanged(AgentFilterOption? value)
    {
        if (_isRebuildingAgentOptions || value is null) return;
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
        RebuildLayout();
    }

    [RelayCommand]
    private void SetGroupBy(string mode)
    {
        GroupBy = string.Equals(mode, "area", StringComparison.OrdinalIgnoreCase)
            ? TimelineGroupBy.Area
            : TimelineGroupBy.Agent;
    }

    [RelayCommand]
    private void SetZoom(string level)
    {
        ZoomLevel = level.ToLowerInvariant() switch
        {
            "minutes" => TimelineZoomLevel.Minutes,
            "fullday" => TimelineZoomLevel.FullDay,
            _ => TimelineZoomLevel.Hours
        };
    }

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
    }

    [RelayCommand]
    private void OpenTask(BoardTaskItem? task)
    {
        if (task is null) return;
        _openInspector(task, null);
    }

    public void RescheduleTask(string taskCode, int newStartMinutes, int newEndMinutes)
    {
        var result = _boardService.RescheduleTask(taskCode, newStartMinutes, newEndMinutes);
        if (!result.Succeeded || result.Toast.Detail != "Janela planejada inalterada.")
        {
            _showToast(result.Toast);
        }
    }

    public int SnapMinutesFromDeltaX(int baseMinutes, double deltaX)
    {
        var rawMinutes = baseMinutes + (deltaX / PixelsPerMinute);
        return (int)(Math.Round(rawMinutes / 5.0) * 5);
    }

    public void RefreshClock() => RebuildLayout();

    public void RefreshAll()
    {
        RebuildAgentFilterOptions();
        RebuildLayout();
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

    private void RebuildLayout()
    {
        var filteredTasks = GetFilteredTasks().ToList();
        var criticalSet = _boardService.ComputeCriticalPath();
        VisibleTaskCount = filteredTasks.Count;
        CriticalPathCount = filteredTasks.Count(t => criticalSet.Contains(t.Code));

        // Configure real-time window centered around current local time (and encompassing active tasks)
        var nowMin = _boardService.CurrentTimeMinutes;
        int tickStep;

        switch (ZoomLevel)
        {
            case TimelineZoomLevel.Minutes:
                RangeStartMinutes = Math.Max(0, ((nowMin - 60) / 30) * 30);
                RangeEndMinutes = Math.Min(24 * 60, RangeStartMinutes + 5 * 60);
                tickStep = 30;
                PixelsPerMinute = 3.8;
                break;
            case TimelineZoomLevel.FullDay:
                RangeStartMinutes = 0;
                RangeEndMinutes = 24 * 60;
                tickStep = 120;
                PixelsPerMinute = 1.05;
                break;
            default: // Hours
                RangeStartMinutes = Math.Max(0, ((nowMin - 180) / 60) * 60);
                RangeEndMinutes = Math.Min(24 * 60, RangeStartMinutes + 10 * 60);
                if (RangeEndMinutes - RangeStartMinutes < 8 * 60)
                {
                    RangeStartMinutes = Math.Max(0, RangeEndMinutes - 10 * 60);
                }

                tickStep = 60;
                PixelsPerMinute = 2.05;
                break;
        }

        // Expand range slightly if scheduled tasks fall outside the default Hours/Minutes window
        if (filteredTasks.Count > 0 && ZoomLevel != TimelineZoomLevel.FullDay)
        {
            var minTaskStart = filteredTasks.Min(t => t.ActualStartMinutes ?? t.PlannedStartMinutes);
            var maxTaskEnd = filteredTasks.Max(t => t.ActualEndMinutes ?? t.PlannedEndMinutes);
            RangeStartMinutes = Math.Min(RangeStartMinutes, Math.Max(0, (minTaskStart / 60) * 60));
            RangeEndMinutes = Math.Max(RangeEndMinutes, Math.Min(24 * 60, ((maxTaskEnd + 59) / 60) * 60));
        }

        ChartWidth = Math.Max(820, Math.Round((RangeEndMinutes - RangeStartMinutes) * PixelsPerMinute) + 40);

        // Build time ticks
        Ticks.Clear();
        for (var m = RangeStartMinutes; m <= RangeEndMinutes; m += tickStep)
        {
            Ticks.Add(new TimelineTickModel(
                (m - RangeStartMinutes) * PixelsPerMinute,
                FormatMinutes(m),
                m));
        }

        // NOW cursor
        NowX = (nowMin - RangeStartMinutes) * PixelsPerMinute;
        IsNowVisible = nowMin >= RangeStartMinutes && nowMin <= RangeEndMinutes;
        NowLabel = $"AGORA {FormatMinutes(nowMin)}";

        // Group tasks into swimlanes
        var groups = new List<(string Title, string Subtitle, string AccentHex, List<BoardTaskItem> Items)>();
        if (GroupBy == TimelineGroupBy.Agent)
        {
            foreach (var ag in _boardService.Agents)
            {
                var agTasks = filteredTasks
                    .Where(t => t.AssignedAgent?.Id == ag.Id)
                    .OrderBy(t => t.ActualStartMinutes ?? t.PlannedStartMinutes)
                    .ToList();
                if (agTasks.Count > 0 || SelectedAgentFilter == "all" || SelectedAgentFilter == ag.Id)
                {
                    groups.Add((ag.Name, $"{ag.Role} · {ag.Model}", ExtractColorHex(ag.AccentBrush), agTasks));
                }
            }

            var unassigned = filteredTasks
                .Where(t => t.AssignedAgent is null)
                .OrderBy(t => t.PlannedStartMinutes)
                .ToList();
            if (unassigned.Count > 0)
            {
                groups.Add(("Fila / Aguardando Claim", "Sem agente alocado", "#8A96AD", unassigned));
            }
        }
        else
        {
            var areas = filteredTasks.Select(t => t.Area).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            for (var i = 0; i < areas.Count; i++)
            {
                var area = areas[i];
                var areaTasks = filteredTasks
                    .Where(t => string.Equals(t.Area, area, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(t => t.ActualStartMinutes ?? t.PlannedStartMinutes)
                    .ToList();
                groups.Add(($"Área: {area}", $"{areaTasks.Count} tarefas", AreaPalette[i % AreaPalette.Length], areaTasks));
            }
        }

        // Compute row & bar coordinates
        Rows.Clear();
        Bars.Clear();
        Arrows.Clear();

        var barCoordMap = new Dictionary<string, (double X, double Width, double CenterY, BoardTaskItem Task)>(StringComparer.OrdinalIgnoreCase);
        var cursorY = 0.0;

        foreach (var group in groups)
        {
            Rows.Add(new TimelineRowModel
            {
                IsGroupHeader = true,
                Y = cursorY,
                Height = GroupRowHeight,
                GroupTitle = group.Title,
                GroupSubtitle = group.Subtitle,
                GroupCount = group.Items.Count,
                GroupAccentBrush = new SolidColorBrush(Color.Parse(group.AccentHex))
            });
            cursorY += GroupRowHeight;

            foreach (var task in group.Items)
            {
                var isCrit = criticalSet.Contains(task.Code);
                Rows.Add(new TimelineRowModel
                {
                    IsGroupHeader = false,
                    Y = cursorY,
                    Height = TaskRowHeight,
                    Task = task,
                    IsCriticalPath = isCrit && HighlightCriticalPath,
                    StatusDotBrush = ResolveStatusBrush(task.Status)
                });

                var startMin = Math.Clamp(task.ActualStartMinutes ?? task.PlannedStartMinutes, RangeStartMinutes, RangeEndMinutes - 15);
                var rawEndMin = task.ActualEndMinutes
                                ?? (task.Status == BoardTaskStatus.InProgress
                                    ? Math.Max(nowMin, startMin + 30)
                                    : task.PlannedEndMinutes);
                var endMin = Math.Clamp(Math.Max(startMin + 20, rawEndMin), startMin + 15, RangeEndMinutes);

                var plannedStartClamped = Math.Clamp(task.PlannedStartMinutes, RangeStartMinutes, RangeEndMinutes - 10);
                var plannedEndClamped = Math.Clamp(task.PlannedEndMinutes, plannedStartClamped + 15, RangeEndMinutes);

                var plannedX = (plannedStartClamped - RangeStartMinutes) * PixelsPerMinute;
                var plannedW = Math.Max(28, (plannedEndClamped - plannedStartClamped) * PixelsPerMinute);

                var barX = (startMin - RangeStartMinutes) * PixelsPerMinute;
                var barW = Math.Max(52, (endMin - startMin) * PixelsPerMinute);
                const double barH = 28.0;
                var barY = cursorY + (TaskRowHeight - barH) * 0.5;
                var centerY = cursorY + TaskRowHeight * 0.5;

                var accentHex = task.Status switch
                {
                    BoardTaskStatus.Done => "#22C55E",
                    BoardTaskStatus.InReview => "#F59E0B",
                    BoardTaskStatus.Blocked => "#EF4444",
                    _ => group.AccentHex
                };

                var prefix = task.Status == BoardTaskStatus.Blocked
                    ? "🔒 "
                    : task.IsHitlPending
                        ? "⚑ "
                        : task.Status == BoardTaskStatus.Done
                            ? "✓ "
                            : string.Empty;

                var barLabel = $"{prefix}{task.Code} · {task.Progress}%";
                var tooltip = BuildTooltip(task, isCrit);

                Bars.Add(new TimelineBarModel
                {
                    Task = task,
                    RowY = cursorY,
                    RowHeight = TaskRowHeight,
                    PlannedX = plannedX,
                    PlannedWidth = plannedW,
                    BarX = barX,
                    BarY = barY,
                    BarWidth = barW,
                    BarHeight = barH,
                    ProgressFillWidth = Math.Round(barW * (Math.Clamp(task.Progress, 0, 100) / 100.0)),
                    BarLabel = barLabel,
                    TooltipText = tooltip,
                    AccentHex = accentHex,
                    IsCriticalPath = isCrit && HighlightCriticalPath,
                    IsWorking = task.Status == BoardTaskStatus.InProgress,
                    IsBlocked = task.Status == BoardTaskStatus.Blocked,
                    IsHitlPending = task.IsHitlPending,
                    IsDone = task.Status == BoardTaskStatus.Done
                });

                barCoordMap[task.Code] = (barX, barW, centerY, task);
                cursorY += TaskRowHeight;
            }
        }

        ChartHeight = Math.Max(300, cursorY + 28);

        // Compute DAG Dependency Arrows
        foreach (var succ in filteredTasks)
        {
            if (!barCoordMap.TryGetValue(succ.Code, out var to))
            {
                continue;
            }

            foreach (var predCode in succ.DependsOnCodes)
            {
                if (!barCoordMap.TryGetValue(predCode, out var from))
                {
                    continue;
                }

                var isBlocking = from.Task.Status != BoardTaskStatus.Done;
                var isCritEdge = HighlightCriticalPath &&
                                 criticalSet.Contains(predCode) &&
                                 criticalSet.Contains(succ.Code);

                Arrows.Add(new TimelineArrowModel(
                    predCode,
                    succ.Code,
                    from.X + from.Width,
                    from.CenterY,
                    to.X,
                    to.CenterY,
                    isBlocking,
                    isCritEdge));
            }
        }

        DependencyCount = Arrows.Count;
        OnPropertyChanged(nameof(HasRows));
        LayoutRebuilt?.Invoke();
    }

    private IEnumerable<BoardTaskItem> GetFilteredTasks()
    {
        var query = SearchQuery.Trim();
        return _boardService.Tasks.Where(t =>
        {
            if (!IncludeBacklog && t.Status == BoardTaskStatus.Backlog)
            {
                return false;
            }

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

    private static string BuildTooltip(BoardTaskItem task, bool isCrit)
    {
        var lines = new List<string>
        {
            $"{task.Code} — {task.Title}",
            $"Status: {task.StatusLabel} · Área: {task.Area} · Prioridade: {task.PriorityLabel}",
            $"Agente: {task.AgentDisplayName}",
            $"Planejado: {FormatMinutes(task.PlannedStartMinutes)}–{FormatMinutes(task.PlannedEndMinutes)} (~{task.EstimatedMinutes}m)"
        };

        if (task.ActualStartMinutes.HasValue)
        {
            var actualEnd = task.ActualEndMinutes.HasValue ? FormatMinutes(task.ActualEndMinutes.Value) : "em andamento";
            lines.Add($"Execução real: {FormatMinutes(task.ActualStartMinutes.Value)}–{actualEnd} ({task.Progress}%)");
        }

        if (task.Tokens > 0)
        {
            lines.Add($"Telemetria: {task.TelemetryLabel}");
        }

        if (task.ActiveBlockerCodes.Count > 0)
        {
            lines.Add($"🔒 Bloqueada por: {string.Join(", ", task.ActiveBlockerCodes)}");
        }

        if (isCrit)
        {
            lines.Add("★ Parte do Caminho Crítico");
        }

        if (task.Status != BoardTaskStatus.Done)
        {
            lines.Add("Dica: clique para inspecionar · arraste a barra para reagendar · arraste a borda direita para redimensionar.");
        }

        return string.Join("\n", lines);
    }

    private static IBrush ResolveStatusBrush(BoardTaskStatus status) => status switch
    {
        BoardTaskStatus.Done => new SolidColorBrush(Color.Parse("#22C55E")),
        BoardTaskStatus.InReview => new SolidColorBrush(Color.Parse("#F59E0B")),
        BoardTaskStatus.Blocked => new SolidColorBrush(Color.Parse("#EF4444")),
        BoardTaskStatus.InProgress => new SolidColorBrush(Color.Parse("#4F8CFF")),
        BoardTaskStatus.Ready => new SolidColorBrush(Color.Parse("#38BDF8")),
        _ => new SolidColorBrush(Color.Parse("#8A96AD"))
    };

    private static string ExtractColorHex(IBrush brush) =>
        brush is ISolidColorBrush scb
            ? $"#{scb.Color.R:X2}{scb.Color.G:X2}{scb.Color.B:X2}"
            : "#60A5FA";

    private static string FormatMinutes(int totalMin) =>
        $"{(totalMin / 60) % 24:00}:{totalMin % 60:00}";
}
