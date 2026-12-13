using System.Collections.ObjectModel;
using SwarmDeck.Desktop.Models;

namespace SwarmDeck.Desktop.Services;

public sealed class InMemoryBoardService : IBoardService
{
    private static readonly string[] AgentPalette =
    [
        "#60A5FA",
        "#A78BFA",
        "#2DD4BF",
        "#FB923C",
        "#F472B6",
        "#38BDF8"
    ];

    private int _nextTaskNumber = 1;

    public ObservableCollection<AgentItem> Agents { get; } = [];
    public ObservableCollection<BoardTaskItem> Tasks { get; } = [];

    public int CurrentTimeMinutes
    {
        get
        {
            var now = DateTime.Now;
            return now.Hour * 60 + now.Minute;
        }
    }

    public string CurrentClockLabel => DateTime.Now.ToString("HH:mm");
    public string ServerUrl => "local://memory";
    public string? ApiKey => null;
    public string McpEndpointUrl => "local://memory";
    public bool IsConnected => true;
    public string ConnectionStatusText => "Local (InMemory)";

    public event Action? BoardChanged;
    public event Action? ConnectionStateChanged { add { } remove { } }
    public event Action<ToastMessage>? NotificationReceived { add { } remove { } }

    public Task ConnectAsync() => Task.CompletedTask;
    public Task ReconnectAsync(string? serverUrl = null, string? apiKey = null) => Task.CompletedTask;
    public Task<ServerProbeResult> ProbeServerAsync(string serverUrl, string? apiKey) =>
        Task.FromResult(new ServerProbeResult(true, true, false, "Modo local ativo."));

    public BoardTaskItem? FindTask(string code) =>
        Tasks.FirstOrDefault(t => string.Equals(t.Code, code, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<BoardTaskItem> GetDependents(string taskCode) =>
        Tasks.Where(t => t.DependsOnCodes.Contains(taskCode)).ToList();

    public IReadOnlyList<DependencyChipItem> GetPredecessorChips(BoardTaskItem task)
    {
        var list = new List<DependencyChipItem>();
        foreach (var depCode in task.DependsOnCodes)
        {
            var dep = FindTask(depCode);
            var status = dep?.Status ?? BoardTaskStatus.Backlog;
            list.Add(new DependencyChipItem(depCode, status, status == BoardTaskStatus.Done));
        }

        return list;
    }

    public IReadOnlyList<DependencyChipItem> GetSuccessorChips(BoardTaskItem task)
    {
        return GetDependents(task.Code)
            .Select(d => new DependencyChipItem(d.Code, d.Status, d.Status == BoardTaskStatus.Done))
            .ToList();
    }

    public IReadOnlySet<string> ComputeCriticalPath()
    {
        var taskByCode = Tasks.ToDictionary(t => t.Code, StringComparer.OrdinalIgnoreCase);
        var memoCost = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var bestPred = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int LongestEndingAt(string code)
        {
            if (memoCost.TryGetValue(code, out var cached))
            {
                return cached;
            }

            if (!taskByCode.TryGetValue(code, out var task) || !visiting.Add(code))
            {
                return 0;
            }

            var duration = Math.Max(15, task.PlannedEndMinutes - task.PlannedStartMinutes);
            var maxPredCost = 0;
            string? chosenPred = null;

            foreach (var depCode in task.DependsOnCodes)
            {
                if (!taskByCode.ContainsKey(depCode))
                {
                    continue;
                }

                var predCost = LongestEndingAt(depCode);
                if (predCost > maxPredCost)
                {
                    maxPredCost = predCost;
                    chosenPred = depCode;
                }
            }

            visiting.Remove(code);
            var total = duration + maxPredCost;
            memoCost[code] = total;
            bestPred[code] = chosenPred;
            return total;
        }

        string? endNode = null;
        var globalMax = -1;

        foreach (var task in Tasks)
        {
            if (task.Status == BoardTaskStatus.Backlog)
            {
                continue;
            }

            var score = LongestEndingAt(task.Code);
            if (score > globalMax)
            {
                globalMax = score;
                endNode = task.Code;
            }
        }

        var path = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (endNode is not null && path.Add(endNode))
        {
            bestPred.TryGetValue(endNode, out endNode);
        }

        return path;
    }

    public OperationResult RegisterAgent(RegisterAgentRequest request)
    {
        var existing = Agents.FirstOrDefault(a => string.Equals(a.Id, request.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.HeartbeatSeconds = 0;
            if (existing.Status == AgentPresenceStatus.Offline)
            {
                existing.Status = AgentPresenceStatus.Online;
            }

            NotifyChanged();
            return new OperationResult(true, new ToastMessage($"{existing.Name} reconectado", "Presença atualizada.", ToastTone.Primary));
        }

        var color = AgentPalette[Agents.Count % AgentPalette.Length];
        var agent = new AgentItem(
            request.Id,
            request.Name,
            string.IsNullOrWhiteSpace(request.Role) ? "Agente" : request.Role,
            string.IsNullOrWhiteSpace(request.Model) ? "Desconhecido" : request.Model,
            color,
            request.Capabilities,
            AgentPresenceStatus.Online,
            heartbeatSeconds: 0,
            tasksDone: 0,
            avgCycleMinutes: 0,
            approvalRate: 100);

        Agents.Add(agent);
        NotifyChanged();

        return new OperationResult(true, new ToastMessage($"{agent.Name} conectado", $"{agent.Role} · {agent.Model}", ToastTone.Success));
    }

    public OperationResult CreateTask(CreateTaskRequest request)
    {
        var cleanTitle = request.Title.Trim();
        if (string.IsNullOrWhiteSpace(cleanTitle))
        {
            return new OperationResult(false, new ToastMessage("Título obrigatório", "Informe um título para criar a tarefa.", ToastTone.Error));
        }

        var code = $"SWM-{_nextTaskNumber++:00}";
        var validDeps = request.DependsOnCodes
            .Where(c => FindTask(c) is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var hasUnfinishedDeps = validDeps.Any(c => FindTask(c)?.Status != BoardTaskStatus.Done);
        var initialStatus = hasUnfinishedDeps
            ? BoardTaskStatus.Blocked
            : (request.StartInReady ? BoardTaskStatus.Ready : BoardTaskStatus.Backlog);

        var est = Math.Clamp(request.EstimatedMinutes, 10, 480);
        var startMin = Math.Clamp(CurrentTimeMinutes, 0, (24 * 60) - est);

        var task = new BoardTaskItem(
            code,
            cleanTitle,
            string.IsNullOrWhiteSpace(request.Description)
                ? "Sem descrição detalhada."
                : request.Description.Trim(),
            string.IsNullOrWhiteSpace(request.Area) ? "Core" : request.Area.Trim(),
            initialStatus,
            request.Priority,
            est)
        {
            RequiresHitl = request.RequiresHitl,
            ApprovalStatus = ApprovalStatus.None,
            PlannedStartMinutes = startMin,
            PlannedEndMinutes = Math.Min(24 * 60 - 1, startMin + est)
        };

        foreach (var dep in validDeps)
        {
            task.DependsOnCodes.Add(dep);
        }

        task.Logs.Add(new ExecutionLogItem(
            CurrentClockLabel,
            ExecutionLogLevel.Info,
            hasUnfinishedDeps
                ? $"Criada e bloqueada automaticamente pelo motor DAG aguardando: {string.Join(", ", validDeps)}."
                : $"Criada na fila {task.StatusLabel}."));

        Tasks.Add(task);
        RefreshAllBlockersAndAgents();
        NotifyChanged();

        return new OperationResult(
            true,
            new ToastMessage(
                $"{code} criada",
                hasUnfinishedDeps
                    ? $"Inserida em Blocked (DAG) aguardando {string.Join(", ", task.ActiveBlockerCodes)}."
                    : $"Inserida na coluna {task.StatusLabel}.",
                hasUnfinishedDeps ? ToastTone.Warning : ToastTone.Success));
    }

    public OperationResult DeleteTask(string taskCode)
    {
        var task = FindTask(taskCode);
        if (task is null)
        {
            return new OperationResult(false, new ToastMessage("Tarefa não encontrada", taskCode, ToastTone.Error));
        }

        Tasks.Remove(task);
        foreach (var other in Tasks)
        {
            other.DependsOnCodes.Remove(taskCode);
        }

        RefreshAllBlockersAndAgents();
        NotifyChanged();

        return new OperationResult(true, new ToastMessage($"{taskCode} removida", "Dependências associadas foram limpas.", ToastTone.Primary));
    }

    public OperationResult RescheduleTask(string taskCode, int plannedStartMinutes, int plannedEndMinutes)
    {
        var task = FindTask(taskCode);
        if (task is null)
        {
            return new OperationResult(false, new ToastMessage("Tarefa não encontrada", taskCode, ToastTone.Error));
        }

        const int minDay = 0;
        const int maxDay = 24 * 60 - 1;

        var start = Math.Clamp(plannedStartMinutes, minDay, maxDay - 15);
        var end = Math.Clamp(plannedEndMinutes, start + 15, maxDay);

        if (task.PlannedStartMinutes == start && task.PlannedEndMinutes == end)
        {
            return new OperationResult(true, new ToastMessage(task.Code, "Janela planejada inalterada.", ToastTone.Primary));
        }

        task.PlannedStartMinutes = start;
        task.PlannedEndMinutes = end;
        task.EstimatedMinutes = end - start;

        task.Logs.Add(new ExecutionLogItem(
            CurrentClockLabel,
            ExecutionLogLevel.Info,
            $"Janela planejada ajustada na Timeline para {FormatMinutes(start)}–{FormatMinutes(end)} (~{task.EstimatedMinutes}m)."));

        NotifyChanged();

        return new OperationResult(
            true,
            new ToastMessage(
                $"{task.Code} reagendada",
                $"Planejado: {FormatMinutes(start)}–{FormatMinutes(end)} (~{task.EstimatedMinutes}m).",
                ToastTone.Primary));
    }

    public MoveValidationResult ValidateMove(string taskCode, BoardTaskStatus targetStatus)
    {
        var task = FindTask(taskCode);
        if (task is null)
        {
            return new MoveValidationResult(false, "Tarefa não encontrada");
        }

        if (task.Status == targetStatus)
        {
            return new MoveValidationResult(true, $"Reordenar em {task.StatusLabel}");
        }

        var unfinishedBlockers = GetUnfinishedBlockers(task);
        if (unfinishedBlockers.Count > 0 &&
            targetStatus is BoardTaskStatus.Ready or BoardTaskStatus.InProgress or BoardTaskStatus.InReview or BoardTaskStatus.Done)
        {
            return new MoveValidationResult(false, $"🔒 Bloqueada por {string.Join(", ", unfinishedBlockers)}");
        }

        var label = targetStatus switch
        {
            BoardTaskStatus.Backlog => "Backlog",
            BoardTaskStatus.Ready => "Ready",
            BoardTaskStatus.InProgress => "In Progress",
            BoardTaskStatus.InReview => "In Review (HITL)",
            BoardTaskStatus.Blocked => "Blocked (DAG)",
            BoardTaskStatus.Done => task.IsHitlPending ? "Done (Aprovar HITL)" : "Done",
            _ => targetStatus.ToString()
        };

        return new MoveValidationResult(true, $"Mover para {label}");
    }

    public OperationResult MoveTaskToStatus(string taskCode, BoardTaskStatus targetStatus, int? targetIndexInColumn = null)
    {
        var task = FindTask(taskCode);
        if (task is null)
        {
            return new OperationResult(false, new ToastMessage("Tarefa não encontrada", taskCode, ToastTone.Error));
        }

        if (task.Status == targetStatus)
        {
            if (targetIndexInColumn.HasValue && ReorderTaskWithinColumn(task, targetStatus, targetIndexInColumn.Value))
            {
                NotifyChanged();
                return new OperationResult(true, new ToastMessage($"{task.Code} reordenada", $"Posição atualizada em {task.StatusLabel}.", ToastTone.Primary));
            }

            return new OperationResult(true, new ToastMessage(task.Code, "Já está nesta posição.", ToastTone.Primary));
        }

        var unfinishedBlockers = GetUnfinishedBlockers(task);

        if (unfinishedBlockers.Count > 0 &&
            targetStatus is BoardTaskStatus.Ready or BoardTaskStatus.InProgress or BoardTaskStatus.InReview or BoardTaskStatus.Done)
        {
            return new OperationResult(
                false,
                new ToastMessage(
                    $"Bloqueio DAG em {task.Code}",
                    $"Não é possível mover para {targetStatus}: aguarda {string.Join(", ", unfinishedBlockers)}.",
                    ToastTone.Error));
        }

        if (targetStatus == BoardTaskStatus.Done)
        {
            var approveResult = ApproveHitl(taskCode);
            if (approveResult.Succeeded && targetIndexInColumn.HasValue)
            {
                ReorderTaskWithinColumn(task, BoardTaskStatus.Done, targetIndexInColumn.Value);
                NotifyChanged();
            }

            return approveResult;
        }

        if (targetStatus == BoardTaskStatus.InProgress)
        {
            var agent = task.AssignedAgent
                        ?? Agents.FirstOrDefault(a => a.Status == AgentPresenceStatus.Online)
                        ?? Agents.FirstOrDefault();

            if (agent is not null)
            {
                var claimResult = ClaimTask(taskCode, agent.Id);
                if (claimResult.Succeeded && targetIndexInColumn.HasValue)
                {
                    ReorderTaskWithinColumn(task, BoardTaskStatus.InProgress, targetIndexInColumn.Value);
                    NotifyChanged();
                }

                return claimResult;
            }

            task.Status = BoardTaskStatus.InProgress;
            task.ActualStartMinutes ??= CurrentTimeMinutes;
            task.ActualEndMinutes = null;
            if (targetIndexInColumn.HasValue)
            {
                ReorderTaskWithinColumn(task, BoardTaskStatus.InProgress, targetIndexInColumn.Value);
            }

            RefreshAllBlockersAndAgents();
            NotifyChanged();
            return new OperationResult(true, new ToastMessage($"{task.Code} → In Progress", "Iniciada manualmente (sem agente conectado).", ToastTone.Primary));
        }

        if (targetStatus == BoardTaskStatus.InReview)
        {
            task.Status = BoardTaskStatus.InReview;
            task.Progress = 100;
            task.LeaseSeconds = null;
            task.ActualEndMinutes ??= CurrentTimeMinutes;
            task.RequiresHitl = true;
            task.ApprovalStatus = ApprovalStatus.Pending;
            task.Logs.Add(new ExecutionLogItem(
                CurrentClockLabel,
                ExecutionLogLevel.Milestone,
                "Movida para In Review (HITL) aguardando aprovação humana."));
            if (targetIndexInColumn.HasValue)
            {
                ReorderTaskWithinColumn(task, BoardTaskStatus.InReview, targetIndexInColumn.Value);
            }

            RefreshAllBlockersAndAgents();
            NotifyChanged();
            return new OperationResult(
                true,
                new ToastMessage($"{task.Code} enviada para HITL", "Aguardando sua revisão humana.", ToastTone.Warning));
        }

        if (targetStatus is BoardTaskStatus.Backlog or BoardTaskStatus.Ready or BoardTaskStatus.Blocked)
        {
            if (task.LeaseSeconds.HasValue)
            {
                task.Logs.Add(new ExecutionLogItem(
                    CurrentClockLabel,
                    ExecutionLogLevel.Warning,
                    $"Lease revogado ao mover para {targetStatus}."));
            }

            task.AssignedAgent = null;
            task.LeaseSeconds = null;
            task.Status = targetStatus;
            if (targetStatus is BoardTaskStatus.Backlog or BoardTaskStatus.Ready)
            {
                task.ApprovalStatus = ApprovalStatus.None;
            }

            if (targetIndexInColumn.HasValue)
            {
                ReorderTaskWithinColumn(task, targetStatus, targetIndexInColumn.Value);
            }

            RefreshAllBlockersAndAgents();
            NotifyChanged();
            return new OperationResult(
                true,
                new ToastMessage($"{task.Code} → {task.StatusLabel}", "Coluna atualizada no fluxo contínuo.", ToastTone.Primary));
        }

        return new OperationResult(false, new ToastMessage("Transição inválida", taskCode, ToastTone.Error));
    }

    public OperationResult ClaimTask(string taskCode, string agentId)
    {
        var task = FindTask(taskCode);
        var agent = Agents.FirstOrDefault(a => a.Id == agentId);
        if (task is null || agent is null)
        {
            return new OperationResult(false, new ToastMessage("Claim inválido", "Tarefa ou agente não encontrado.", ToastTone.Error));
        }

        var blockers = GetUnfinishedBlockers(task);
        if (blockers.Count > 0)
        {
            return new OperationResult(
                false,
                new ToastMessage("Claim recusado pelo motor DAG", $"{task.Code} aguarda: {string.Join(", ", blockers)}.", ToastTone.Error));
        }

        task.AssignedAgent = agent;
        task.Status = BoardTaskStatus.InProgress;
        task.Progress = Math.Max(task.Progress, 5);
        task.LeaseSeconds = 300;
        task.FencingToken += 1;
        task.ActualStartMinutes ??= CurrentTimeMinutes;
        task.ActualEndMinutes = null;
        if (task.ApprovalStatus == ApprovalStatus.Pending)
        {
            task.ApprovalStatus = ApprovalStatus.None;
        }

        task.Logs.Add(new ExecutionLogItem(
            CurrentClockLabel,
            ExecutionLogLevel.Milestone,
            $"Claim atômico concedido para {agent.Name} (Lease 05:00 · Fencing #{task.FencingToken})."));

        RefreshAllBlockersAndAgents();
        NotifyChanged();

        return new OperationResult(
            true,
            new ToastMessage($"{agent.Name} assumiu {task.Code}", $"Lock atômico ativo (Fencing #{task.FencingToken}).", ToastTone.Primary));
    }

    public OperationResult ForceUnlock(string taskCode)
    {
        var task = FindTask(taskCode);
        if (task is null)
        {
            return new OperationResult(false, new ToastMessage("Tarefa não encontrada", taskCode, ToastTone.Error));
        }

        var prevAgent = task.AssignedAgent?.Name ?? "agente";
        task.AssignedAgent = null;
        task.LeaseSeconds = null;
        task.Status = GetUnfinishedBlockers(task).Count > 0
            ? BoardTaskStatus.Blocked
            : BoardTaskStatus.Ready;

        task.Logs.Add(new ExecutionLogItem(
            CurrentClockLabel,
            ExecutionLogLevel.Warning,
            $"Force Unlock humano: lease de {prevAgent} revogado. Tarefa devolvida para {task.StatusLabel}."));

        RefreshAllBlockersAndAgents();
        NotifyChanged();

        return new OperationResult(
            true,
            new ToastMessage($"Lease revogado em {task.Code}", $"Tarefa devolvida à fila ({task.StatusLabel}).", ToastTone.Warning));
    }

    public OperationResult ApproveHitl(string taskCode)
    {
        var task = FindTask(taskCode);
        if (task is null)
        {
            return new OperationResult(false, new ToastMessage("Tarefa não encontrada", taskCode, ToastTone.Error));
        }

        var wasDone = task.Status == BoardTaskStatus.Done;
        task.ApprovalStatus = ApprovalStatus.Approved;
        task.Status = BoardTaskStatus.Done;
        task.Progress = 100;
        task.LeaseSeconds = null;
        task.ActualEndMinutes ??= CurrentTimeMinutes;

        task.Logs.Add(new ExecutionLogItem(
            CurrentClockLabel,
            ExecutionLogLevel.Milestone,
            "Revisão humana APROVADA. Tarefa movida para Done."));

        task.Comments.Add(new TaskCommentItem(
            true,
            "Você",
            CurrentClockLabel,
            "Entrega aprovada via HITL Console."));

        if (!wasDone && task.AssignedAgent is not null)
        {
            task.AssignedAgent.TasksDone += 1;
        }

        var unlocked = RecomputeAutoUnblocks(task.Code);
        RefreshAllBlockersAndAgents();
        NotifyChanged();

        var toast = unlocked.Count > 0
            ? new ToastMessage($"{task.Code} aprovada → Auto-Unblock!", $"{string.Join(", ", unlocked)} transitou automaticamente de Blocked para Ready.", ToastTone.Success)
            : new ToastMessage($"{task.Code} aprovada", "Movida para Done e métricas operacionais atualizadas.", ToastTone.Success);

        return new OperationResult(true, toast);
    }

    public OperationResult RequestHitlChanges(string taskCode, string? feedback)
    {
        var task = FindTask(taskCode);
        if (task is null)
        {
            return new OperationResult(false, new ToastMessage("Tarefa não encontrada", taskCode, ToastTone.Error));
        }

        var note = string.IsNullOrWhiteSpace(feedback)
            ? "Ajustar detalhes apontados na revisão e reenviar artefato."
            : feedback.Trim();

        task.ApprovalStatus = ApprovalStatus.ChangesRequested;
        task.Status = BoardTaskStatus.InProgress;
        task.LeaseSeconds = task.AssignedAgent is not null ? 300 : null;
        task.FencingToken += 1;
        task.ActualEndMinutes = null;

        task.Logs.Add(new ExecutionLogItem(
            CurrentClockLabel,
            ExecutionLogLevel.Warning,
            $"HITL solicitou ajustes: \"{note}\". Tarefa retornou para In Progress (Fencing #{task.FencingToken})."));

        task.Comments.Add(new TaskCommentItem(
            true,
            "Você",
            CurrentClockLabel,
            $"Ajustes solicitados: {note}"));

        RefreshAllBlockersAndAgents();
        NotifyChanged();

        return new OperationResult(
            true,
            new ToastMessage($"Ajustes enviados para {task.Code}", $"{task.AssignedAgent?.Name ?? "Tarefa"} retornou para In Progress.", ToastTone.Warning));
    }

    public OperationResult ToggleQueueReadiness(string taskCode)
    {
        var task = FindTask(taskCode);
        if (task is null)
        {
            return new OperationResult(false, new ToastMessage("Tarefa não encontrada", taskCode, ToastTone.Error));
        }

        if (task.Status == BoardTaskStatus.Backlog)
        {
            var blocked = GetUnfinishedBlockers(task).Count > 0;
            task.Status = blocked ? BoardTaskStatus.Blocked : BoardTaskStatus.Ready;
            task.Logs.Add(new ExecutionLogItem(
                CurrentClockLabel,
                ExecutionLogLevel.Info,
                $"Promovida do Backlog para {task.StatusLabel} no fluxo contínuo."));
            RefreshAllBlockersAndAgents();
            NotifyChanged();
            return new OperationResult(
                true,
                new ToastMessage($"{task.Code} promovida para {task.StatusLabel}", blocked ? "Aguardando dependências." : "Pronta para claim por agentes.", ToastTone.Success));
        }

        if (task.Status == BoardTaskStatus.Ready)
        {
            task.Status = BoardTaskStatus.Backlog;
            RefreshAllBlockersAndAgents();
            NotifyChanged();
            return new OperationResult(true, new ToastMessage($"{task.Code} devolvida ao Backlog", "Retirada da fila Ready.", ToastTone.Primary));
        }

        return new OperationResult(false, new ToastMessage("Ação indisponível", "Disponível apenas para tarefas em Backlog ou Ready.", ToastTone.Warning));
    }

    public OperationResult PostHumanComment(string taskCode, string comment)
    {
        var task = FindTask(taskCode);
        var clean = comment.Trim();
        if (task is null || string.IsNullOrWhiteSpace(clean))
        {
            return new OperationResult(false, new ToastMessage("Comentário vazio", "Digite uma instrução antes de enviar.", ToastTone.Warning));
        }

        task.Comments.Add(new TaskCommentItem(true, "Você", CurrentClockLabel, clean));
        task.Logs.Add(new ExecutionLogItem(
            CurrentClockLabel,
            ExecutionLogLevel.Info,
            "Comentário humano recebido."));
        NotifyChanged();

        return new OperationResult(true, new ToastMessage($"Mensagem enviada em {task.Code}", "Registrada na thread Humano ↔ Agente.", ToastTone.Primary));
    }

    private bool ReorderTaskWithinColumn(BoardTaskItem movedTask, BoardTaskStatus columnStatus, int targetIndexInColumn)
    {
        var peers = Tasks.Where(t => t.Status == columnStatus && t != movedTask).ToList();
        var clamped = Math.Clamp(targetIndexInColumn, 0, peers.Count);

        var oldGlobalIndex = Tasks.IndexOf(movedTask);
        if (oldGlobalIndex < 0)
        {
            return false;
        }

        Tasks.RemoveAt(oldGlobalIndex);

        int newGlobalIndex;
        if (peers.Count == 0)
        {
            newGlobalIndex = Tasks.Count;
        }
        else if (clamped >= peers.Count)
        {
            var lastPeer = peers[^1];
            newGlobalIndex = Tasks.IndexOf(lastPeer) + 1;
        }
        else
        {
            var anchor = peers[clamped];
            newGlobalIndex = Tasks.IndexOf(anchor);
        }

        newGlobalIndex = Math.Clamp(newGlobalIndex, 0, Tasks.Count);
        Tasks.Insert(newGlobalIndex, movedTask);
        return newGlobalIndex != oldGlobalIndex;
    }

    private List<string> GetUnfinishedBlockers(BoardTaskItem task)
    {
        var list = new List<string>();
        foreach (var depCode in task.DependsOnCodes)
        {
            var dep = FindTask(depCode);
            if (dep is not null && dep.Status != BoardTaskStatus.Done)
            {
                list.Add(depCode);
            }
        }

        return list;
    }

    private List<string> RecomputeAutoUnblocks(string completedTaskCode)
    {
        var unlocked = new List<string>();
        foreach (var task in Tasks)
        {
            if (task.Status == BoardTaskStatus.Blocked && task.DependsOnCodes.Contains(completedTaskCode))
            {
                if (GetUnfinishedBlockers(task).Count == 0)
                {
                    task.Status = BoardTaskStatus.Ready;
                    task.Logs.Add(new ExecutionLogItem(
                        CurrentClockLabel,
                        ExecutionLogLevel.Milestone,
                        $"Auto-unblock disparado: predecessor {completedTaskCode} concluído. Status: Blocked → Ready."));
                    unlocked.Add(task.Code);
                }
            }
        }

        return unlocked;
    }

    private void RefreshAllBlockersAndAgents()
    {
        foreach (var task in Tasks)
        {
            task.ActiveBlockerCodes.Clear();
            foreach (var blocker in GetUnfinishedBlockers(task))
            {
                task.ActiveBlockerCodes.Add(blocker);
            }
        }

        foreach (var agent in Agents)
        {
            var working = Tasks.FirstOrDefault(t => t.AssignedAgent?.Id == agent.Id && t.Status == BoardTaskStatus.InProgress);
            var reviewing = Tasks.FirstOrDefault(t => t.AssignedAgent?.Id == agent.Id && t.Status == BoardTaskStatus.InReview);
            if (working is not null)
            {
                agent.Status = AgentPresenceStatus.Working;
                agent.ActiveTaskCode = working.Code;
            }
            else if (reviewing is not null)
            {
                agent.Status = AgentPresenceStatus.WaitingApproval;
                agent.ActiveTaskCode = reviewing.Code;
            }
            else if (agent.Status != AgentPresenceStatus.Offline)
            {
                agent.Status = AgentPresenceStatus.Online;
                agent.ActiveTaskCode = null;
            }
        }
    }

    private void NotifyChanged() => BoardChanged?.Invoke();

    private static string FormatMinutes(int totalMin) =>
        $"{(totalMin / 60) % 24:00}:{totalMin % 60:00}";
}
