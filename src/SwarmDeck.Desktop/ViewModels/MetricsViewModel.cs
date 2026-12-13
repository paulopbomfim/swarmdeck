using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwarmDeck.Desktop.Models;
using SwarmDeck.Desktop.Services;

namespace SwarmDeck.Desktop.ViewModels;

public sealed partial class MetricsViewModel : ViewModelBase
{
    private const int DailyTokenBudget = 1_200_000;
    private const decimal DailyCostBudgetUsd = 5.00m;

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

    public ObservableCollection<AgentSnapshotItem> AgentSnapshots { get; } = [];
    public ObservableCollection<AgentTelemetryRow> AgentTelemetryRows { get; } = [];
    public ObservableCollection<AreaSpendItem> AreaSpends { get; } = [];
    public ObservableCollection<StatusDistributionItem> StatusDistribution { get; } = [];

    [ObservableProperty]
    private MetricsChartMode _chartMode = MetricsChartMode.Throughput;

    [ObservableProperty]
    private string _workspaceTitle = "SwarmDeck — Fluxo Contínuo";

    [ObservableProperty]
    private string _liveAgentsBadge = "0 Agentes";

    [ObservableProperty]
    private string _clockLabel = DateTime.Now.ToString("HH:mm");

    // KPI 1: Throughput
    [ObservableProperty]
    private int _doneCount;

    [ObservableProperty]
    private int _totalTasks;

    [ObservableProperty]
    private int _activeCount;

    [ObservableProperty]
    private int _donePercent;

    [ObservableProperty]
    private string _throughputDetail = "/ 0 · 0 ativas";

    // KPI 2: Daily Tokens
    [ObservableProperty]
    private string _totalTokensLabel = "0";

    [ObservableProperty]
    private string _tokenBudgetLabel = "/ 1.20M";

    [ObservableProperty]
    private int _tokenPercent;

    // KPI 3: Cost USD
    [ObservableProperty]
    private string _totalCostLabel = "$0.00";

    [ObservableProperty]
    private string _costBudgetLabel = "/ $5.00";

    [ObservableProperty]
    private string _avgCostPerDoneLabel = "~$0.00/task";

    [ObservableProperty]
    private int _costPercent;

    // KPI 4: Health & Bottlenecks
    [ObservableProperty]
    private string _avgCycleLabel = "—";

    [ObservableProperty]
    private string _avgApprovalLabel = "—";

    [ObservableProperty]
    private int _hitlPendingCount;

    [ObservableProperty]
    private int _blockedDagCount;

    [ObservableProperty]
    private string _areaTotalSummary = "0 · $0.00";

    public bool IsThroughputMode => ChartMode == MetricsChartMode.Throughput;
    public bool IsTokensMode => ChartMode == MetricsChartMode.Tokens;
    public bool IsCostMode => ChartMode == MetricsChartMode.CostUsd;
    public bool HasAgents => AgentSnapshots.Count > 0;
    public bool HasAreaSpends => AreaSpends.Count > 0;

    public TelemetrySeriesData CurrentSeries { get; private set; } = new(
        ["08:00", "10:00", "12:00", "13:45", "16:00", "18:00"],
        [0, 2, 4, 6, 8, 10],
        [0, 1, 2, 3],
        10,
        "#4F8CFF",
        string.Empty,
        string.Empty,
        3);

    public event Action? MetricsRebuilt;

    public MetricsViewModel(
        IBoardService boardService,
        Action<BoardTaskItem, int?> openInspector,
        Action<ToastMessage> showToast)
    {
        _boardService = boardService;
        _openInspector = openInspector;
        _showToast = showToast;

        _boardService.BoardChanged += RefreshMetrics;
        RefreshMetrics();
    }

    partial void OnChartModeChanged(MetricsChartMode value)
    {
        OnPropertyChanged(nameof(IsThroughputMode));
        OnPropertyChanged(nameof(IsTokensMode));
        OnPropertyChanged(nameof(IsCostMode));
        RebuildChartSeries();
        MetricsRebuilt?.Invoke();
    }

    [RelayCommand]
    private void SetChartMode(string mode)
    {
        ChartMode = mode.ToLowerInvariant() switch
        {
            "tokens" => MetricsChartMode.Tokens,
            "cost" => MetricsChartMode.CostUsd,
            _ => MetricsChartMode.Throughput
        };
    }

    [RelayCommand]
    private void OpenTask(BoardTaskItem? task)
    {
        if (task is null) return;
        _openInspector(task, task.IsHitlPending ? 3 : 0);
    }

    public string BuildMarkdownSnapshot()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Snapshot Operacional — {WorkspaceTitle} ({ClockLabel})");
        sb.AppendLine();
        sb.AppendLine($"- **Throughput:** {DoneCount}/{TotalTasks} concluídas ({DonePercent}%) · {ActiveCount} ativas");
        sb.AppendLine($"- **Tokens (Hoje):** {TotalTokensLabel} {TokenBudgetLabel} ({TokenPercent}%)");
        sb.AppendLine($"- **Custo Acumulado:** {TotalCostLabel} {CostBudgetLabel} ({AvgCostPerDoneLabel})");
        sb.AppendLine($"- **Saúde:** Ciclo médio {AvgCycleLabel} · {AvgApprovalLabel} · HITL: {HitlPendingCount} · DAG Bloq.: {BlockedDagCount}");
        sb.AppendLine();
        sb.AppendLine("## Agentes");
        if (AgentSnapshots.Count == 0)
        {
            sb.AppendLine("- Nenhum agente conectado no momento.");
        }
        else
        {
            foreach (var snap in AgentSnapshots)
            {
                sb.AppendLine($"- **{snap.AgentName}** ({snap.Role} · {snap.StatusLabel}): Concluiu [{snap.CompletedSummary}] | Agora: {snap.ActiveSummary} | {snap.TelemetrySummary}");
            }
        }

        return sb.ToString();
    }

    public void RefreshClock()
    {
        ClockLabel = _boardService.CurrentClockLabel;
        RebuildChartSeries();
        MetricsRebuilt?.Invoke();
    }

    public void NotifySnapshotCopied()
    {
        _showToast(new ToastMessage(
            "Snapshot copiado em Markdown",
            "Resumo operacional pronto para colar no chat, issue ou PR.",
            ToastTone.Success));
    }

    public void RefreshMetrics()
    {
        var tasks = _boardService.Tasks;
        var agents = _boardService.Agents;

        ClockLabel = _boardService.CurrentClockLabel;
        LiveAgentsBadge = agents.Count == 1 ? "Ao Vivo · 1 Agente" : $"Ao Vivo · {agents.Count} Agentes";

        TotalTasks = tasks.Count;
        DoneCount = tasks.Count(t => t.Status == BoardTaskStatus.Done);
        ActiveCount = tasks.Count(t => t.Status is BoardTaskStatus.InProgress or BoardTaskStatus.InReview);
        DonePercent = TotalTasks > 0 ? (int)Math.Round(DoneCount * 100.0 / TotalTasks) : 0;
        ThroughputDetail = $"/ {TotalTasks} · {ActiveCount} ativas";

        var totalTokens = tasks.Sum(t => t.Tokens);
        TotalTokensLabel = BoardTaskItem.FormatTokens(totalTokens);
        TokenBudgetLabel = $"/ {BoardTaskItem.FormatTokens(DailyTokenBudget)}";
        TokenPercent = Math.Clamp((int)Math.Round(totalTokens * 100.0 / DailyTokenBudget), 0, 100);

        var totalCost = tasks.Sum(t => t.CostUsd);
        TotalCostLabel = $"${totalCost:0.00}";
        CostBudgetLabel = $"/ ${DailyCostBudgetUsd:0.00}";
        CostPercent = Math.Clamp((int)Math.Round((double)(totalCost / DailyCostBudgetUsd) * 100.0), 0, 100);
        var avgCostPerDone = DoneCount > 0 ? totalCost / DoneCount : 0m;
        AvgCostPerDoneLabel = $"~${avgCostPerDone:0.00}/task";

        if (agents.Count > 0)
        {
            var avgCycle = (int)Math.Round(agents.Average(a => a.AvgCycleMinutes));
            var avgApproval = (int)Math.Round(agents.Average(a => a.ApprovalRate));
            AvgCycleLabel = avgCycle > 0 ? $"{avgCycle}m" : "—";
            AvgApprovalLabel = $"{avgApproval}% aprov. 1ª";
        }
        else
        {
            AvgCycleLabel = "—";
            AvgApprovalLabel = "Sem agentes";
        }
        HitlPendingCount = tasks.Count(t => t.IsHitlPending);
        BlockedDagCount = tasks.Count(t => t.Status == BoardTaskStatus.Blocked);

        AreaTotalSummary = $"{TotalTokensLabel} · {TotalCostLabel}";

        // 1. Live Operational Snapshot per Agent
        AgentSnapshots.Clear();
        foreach (var ag in agents)
        {
            var agTasks = tasks.Where(t => t.AssignedAgent?.Id == ag.Id).ToList();
            var doneCodes = agTasks.Where(t => t.Status == BoardTaskStatus.Done).Select(t => t.Code).ToList();
            var wip = agTasks.FirstOrDefault(t => t.Status == BoardTaskStatus.InProgress);
            var rev = agTasks.FirstOrDefault(t => t.Status == BoardTaskStatus.InReview);

            var focusTask = rev ?? wip;
            var activeText = wip is not null
                ? $"{wip.Code} ({wip.Progress}% · {wip.LeaseLabel})"
                : rev is not null
                    ? $"Aguardando revisão humana em {rev.Code}"
                    : "Disponível para próximo claim";

            var agTok = agTasks.Sum(t => t.Tokens);
            var agCost = agTasks.Sum(t => t.CostUsd);

            AgentSnapshots.Add(new AgentSnapshotItem(
                ag.Id,
                ag.Name,
                ag.Role,
                ag.StatusLabel,
                ag.AccentBrush,
                ag.StatusBrush,
                doneCodes.Count > 0 ? string.Join(", ", doneCodes) : "—",
                activeText,
                $"{BoardTaskItem.FormatTokens(agTok)} tok · ${agCost:0.00}",
                focusTask));
        }

        // 2. Agent Telemetry Table
        AgentTelemetryRows.Clear();
        foreach (var ag in agents)
        {
            var agTasks = tasks.Where(t => t.AssignedAgent?.Id == ag.Id).ToList();
            var tok = agTasks.Sum(t => t.Tokens);
            var cost = agTasks.Sum(t => t.CostUsd);
            var costPerTask = ag.TasksDone > 0 ? cost / ag.TasksDone : 0m;

            AgentTelemetryRows.Add(new AgentTelemetryRow(
                ag.Id,
                ag.Name,
                ag.Model,
                ag.AccentBrush,
                ag.TasksDone,
                $"{ag.AvgCycleMinutes}m",
                $"{ag.ApprovalRate}%",
                BoardTaskItem.FormatTokens(tok),
                $"${cost:0.00}",
                $"${costPerTask:0.00}"));
        }

        // 3. Token & Cost Breakdown by Area
        AreaSpends.Clear();
        var areas = tasks.Select(t => t.Area).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var areaComputed = new List<(string Area, int Count, int Tok, decimal Cost, int Pct, string ColorHex)>();
        for (var i = 0; i < areas.Count; i++)
        {
            var area = areas[i];
            var items = tasks.Where(t => string.Equals(t.Area, area, StringComparison.OrdinalIgnoreCase)).ToList();
            var tok = items.Sum(t => t.Tokens);
            var cost = items.Sum(t => t.CostUsd);
            var pct = totalTokens > 0 ? (int)Math.Round(tok * 100.0 / totalTokens) : 0;
            areaComputed.Add((area, items.Count, tok, cost, pct, AreaPalette[i % AreaPalette.Length]));
        }

        foreach (var item in areaComputed.OrderByDescending(a => a.Tok).ThenByDescending(a => a.Count))
        {
            AreaSpends.Add(new AreaSpendItem(
                item.Area,
                item.Count,
                $"{BoardTaskItem.FormatTokens(item.Tok)} · ${item.Cost:0.00} ({item.Pct}%)",
                item.Pct,
                item.Tok > 0 ? Math.Max(item.Pct, 4) : 0,
                new SolidColorBrush(Color.Parse(item.ColorHex))));
        }

        // 4. Status Distribution
        StatusDistribution.Clear();
        var statusDefs = new (BoardTaskStatus Status, string Label, string Hex)[]
        {
            (BoardTaskStatus.Done, "Done", "#22C55E"),
            (BoardTaskStatus.InProgress, "In Progress", "#4F8CFF"),
            (BoardTaskStatus.InReview, "HITL", "#F59E0B"),
            (BoardTaskStatus.Ready, "Ready", "#38BDF8"),
            (BoardTaskStatus.Blocked, "Blocked", "#EF4444"),
            (BoardTaskStatus.Backlog, "Backlog", "#8A96AD")
        };

        foreach (var def in statusDefs)
        {
            var count = tasks.Count(t => t.Status == def.Status);
            var pct = TotalTasks > 0 ? (int)Math.Round(count * 100.0 / TotalTasks) : 0;
            StatusDistribution.Add(new StatusDistributionItem(
                def.Label,
                count,
                pct,
                new SolidColorBrush(Color.Parse(def.Hex))));
        }

        OnPropertyChanged(nameof(HasAgents));
        OnPropertyChanged(nameof(HasAreaSpends));
        RebuildChartSeries();
        MetricsRebuilt?.Invoke();
    }

    private void RebuildChartSeries()
    {
        var tasks = _boardService.Tasks;
        var nowMin = _boardService.CurrentTimeMinutes;
        var startHour = Math.Max(0, (nowMin / 60) - 3);
        var bucketTimes = new int[6];
        var labels = new string[6];

        for (var i = 0; i < 6; i++)
        {
            var m = Math.Min(23 * 60 + 59, (startHour + i) * 60);
            bucketTimes[i] = i == 3 ? nowMin : m;
            labels[i] = i == 3 ? $"{ClockLabel} (Agora)" : $"{(m / 60) % 24:00}:00";
        }

        if (ChartMode == MetricsChartMode.Throughput)
        {
            var maxY = Math.Max(5.0, TotalTasks);
            var baseline = new[] { 0.0, maxY * 0.2, maxY * 0.4, maxY * 0.6, maxY * 0.8, maxY };
            var actual = new double[4];
            for (var i = 0; i < 4; i++)
            {
                var cutoff = bucketTimes[i];
                actual[i] = tasks.Count(t => t.Status == BoardTaskStatus.Done && (t.ActualEndMinutes ?? nowMin) <= cutoff);
            }

            CurrentSeries = new TelemetrySeriesData(labels, baseline, actual, maxY, "#4F8CFF", string.Empty, string.Empty, 3);
        }
        else if (ChartMode == MetricsChartMode.Tokens)
        {
            var budgetK = DailyTokenBudget / 1000.0;
            var totalTokensK = Math.Round(tasks.Sum(t => t.Tokens) / 1000.0);
            var maxY = Math.Max(budgetK, totalTokensK + 100);
            var baseline = new[] { 0.0, budgetK * 0.2, budgetK * 0.4, budgetK * 0.6, budgetK * 0.8, budgetK };
            var actual = new double[4];
            for (var i = 0; i < 4; i++)
            {
                var cutoff = bucketTimes[i];
                var tok = tasks
                    .Where(t => (t.ActualEndMinutes ?? t.ActualStartMinutes ?? nowMin) <= cutoff)
                    .Sum(t => t.Tokens);
                actual[i] = Math.Round(tok / 1000.0);
            }

            CurrentSeries = new TelemetrySeriesData(labels, baseline, actual, maxY, "#A78BFA", "k", string.Empty, 3);
        }
        else
        {
            var budgetUsd = (double)DailyCostBudgetUsd;
            var totalCost = (double)tasks.Sum(t => t.CostUsd);
            var maxY = Math.Max(budgetUsd, Math.Ceiling(totalCost + 0.5));
            var baseline = new[] { 0.0, budgetUsd * 0.2, budgetUsd * 0.4, budgetUsd * 0.6, budgetUsd * 0.8, budgetUsd };
            var actual = new double[4];
            for (var i = 0; i < 4; i++)
            {
                var cutoff = bucketTimes[i];
                var cost = tasks
                    .Where(t => (t.ActualEndMinutes ?? t.ActualStartMinutes ?? nowMin) <= cutoff)
                    .Sum(t => t.CostUsd);
                actual[i] = Math.Round((double)cost, 2);
            }

            CurrentSeries = new TelemetrySeriesData(labels, baseline, actual, maxY, "#22C55E", string.Empty, "$", 3);
        }
    }
}
