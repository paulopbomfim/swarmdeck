using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using SwarmDeck.Contracts;
using SwarmDeck.Server.Services;
using SwarmDeck.Server.Storage;

namespace SwarmDeck.Server.Mcp;

[McpServerToolType]
public sealed class SwarmDeckMcpTools(
    SqliteBoardStore store,
    BoardEventBroadcaster broadcaster)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    [McpServerTool(Name = "register_agent")]
    [Description("Registra ou reconecta um agente de IA no SwarmDeck para aparecer na barra de presença e assumir tarefas.")]
    public async Task<string> RegisterAgentAsync(
        [Description("Identificador único estável do agente (ex.: 'nova-coder', 'claude-backend').")] string agentId,
        [Description("Nome de exibição do agente.")] string name,
        [Description("Papel do agente (ex.: 'Backend .NET', 'Arquiteto', 'QA').")] string role = "Agente",
        [Description("Modelo LLM utilizado (ex.: 'Gemini 4 Pro', 'Claude Sonnet', 'Codex').")] string model = "LLM",
        [Description("Lista opcional de capacidades separadas por vírgula (ex.: 'dotnet,sqlite,tests').")] string? capabilities = null,
        CancellationToken ct = default)
    {
        var caps = string.IsNullOrWhiteSpace(capabilities)
            ? []
            : capabilities.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var res = store.RegisterAgent(new RegisterAgentPayload(agentId, name, role, model, caps));
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "agent_heartbeat")]
    [Description("Renova a presença online do agente e opcionalmente estende o lease da tarefa atualmente travada.")]
    public async Task<string> AgentHeartbeatAsync(
        [Description("ID do agente registrado.")] string agentId,
        [Description("Código opcional da tarefa em progresso (ex.: 'SWM-01') para estender o lease.")] string? taskCode = null,
        [Description("Segundos adicionais de lease (padrão: 300).")] int extendLeaseSeconds = 300,
        CancellationToken ct = default)
    {
        var res = store.AgentHeartbeat(new AgentHeartbeatPayload(agentId, taskCode, extendLeaseSeconds));
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "list_agents", ReadOnly = true)]
    [Description("Lista todos os agentes registrados, status de presença (Online/Working/WaitingApproval/Offline) e tarefa atual.")]
    public string ListAgents()
    {
        var snap = store.GetSnapshot();
        return JsonSerializer.Serialize(snap.Agents, JsonOpts);
    }

    [McpServerTool(Name = "list_tasks", ReadOnly = true)]
    [Description("Lista tarefas do board com filtros opcionais por status, área, agente ou apenas tarefas prontas para claim.")]
    public string ListTasks(
        [Description("Status opcional: Backlog, Ready, InProgress, InReview, Blocked, Done.")] string? status = null,
        [Description("Área opcional (ex.: 'Core', 'Avalonia UI', 'Qualidade').")] string? area = null,
        [Description("ID do agente atribuído (opcional).")] string? agentId = null,
        [Description("Se true, retorna apenas tarefas Ready sem bloqueios DAG.")] bool readyOnly = false)
    {
        var tasks = store.GetSnapshot().Tasks.AsEnumerable();

        if (readyOnly)
        {
            tasks = tasks.Where(t => t.Status == BoardTaskStatusDto.Ready && t.ActiveBlockerCodes.Length == 0);
        }
        else if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<BoardTaskStatusDto>(status, true, out var st))
        {
            tasks = tasks.Where(t => t.Status == st);
        }

        if (!string.IsNullOrWhiteSpace(area))
        {
            tasks = tasks.Where(t => string.Equals(t.Area, area, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(agentId))
        {
            tasks = tasks.Where(t => string.Equals(t.AssignedAgentId, agentId, StringComparison.OrdinalIgnoreCase));
        }

        var summary = tasks.Select(t => new
        {
            t.Code,
            t.Title,
            t.Area,
            Status = t.Status.ToString(),
            Priority = t.Priority.ToString(),
            t.Progress,
            t.AssignedAgentId,
            t.LeaseSeconds,
            t.RequiresHitl,
            ApprovalStatus = t.ApprovalStatus.ToString(),
            t.DependsOnCodes,
            t.ActiveBlockerCodes,
            t.Tokens,
            t.CostUsd
        });

        return JsonSerializer.Serialize(summary, JsonOpts);
    }

    [McpServerTool(Name = "get_task", ReadOnly = true)]
    [Description("Retorna todos os detalhes de uma tarefa (descrição, DAG, logs, artefatos, comentários humanos e status HITL).")]
    public string GetTask(
        [Description("Código da tarefa (ex.: 'SWM-01').")] string taskCode)
    {
        var task = store.GetTask(taskCode);
        if (task is null)
        {
            return JsonSerializer.Serialize(new { found = false, error = $"Tarefa '{taskCode}' não encontrada." }, JsonOpts);
        }

        return JsonSerializer.Serialize(task, JsonOpts);
    }

    [McpServerTool(Name = "get_next_ready_task", ReadOnly = true)]
    [Description("Retorna a próxima tarefa Ready de maior prioridade sem dependências bloqueantes para o agente assumir.")]
    public string GetNextReadyTask(
        [Description("Área opcional para priorizar tarefas de um domínio específico.")] string? area = null)
    {
        var task = store.GetNextReadyTask(area);
        if (task is null)
        {
            return JsonSerializer.Serialize(new { available = false, message = "Nenhuma tarefa Ready desbloqueada na fila." }, JsonOpts);
        }

        return JsonSerializer.Serialize(new { available = true, task }, JsonOpts);
    }

    [McpServerTool(Name = "create_task")]
    [Description("Cria uma nova tarefa no SwarmDeck. Se tiver dependências ainda não concluídas, inicia automaticamente em Blocked (DAG).")]
    public async Task<string> CreateTaskAsync(
        [Description("Título claro e objetivo da tarefa.")] string title,
        [Description("Descrição técnica ou critérios de aceite.")] string description = "",
        [Description("Área/domínio (ex.: 'Core', 'Avalonia UI', 'Qualidade', 'Telemetria', 'HITL').")] string area = "Core",
        [Description("Prioridade: Low, Medium, High ou Critical.")] string priority = "High",
        [Description("Duração estimada em minutos (10 a 480).")] int estimatedMinutes = 60,
        [Description("Se true, exige aprovação humana (HITL) antes de concluir.")] bool requiresHitl = false,
        [Description("Se true, inicia na fila Ready (senão Backlog).")] bool startInReady = true,
        [Description("Códigos de predecessores DAG separados por vírgula (ex.: 'SWM-01,SWM-02').")] string? dependsOnCodes = null,
        CancellationToken ct = default)
    {
        var parsedPriority = Enum.TryParse<TaskPriorityDto>(priority, true, out var pr) ? pr : TaskPriorityDto.Medium;
        var deps = string.IsNullOrWhiteSpace(dependsOnCodes)
            ? []
            : dependsOnCodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var res = store.CreateTask(new CreateTaskPayload(
            title,
            description,
            area,
            parsedPriority,
            estimatedMinutes,
            requiresHitl,
            startInReady,
            deps));

        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "add_dependency")]
    [Description("Adiciona dependência Finish-to-Start (predecessor -> successor) com detecção anti-ciclo DFS e bloqueio automático.")]
    public async Task<string> AddDependencyAsync(
        [Description("Código da tarefa predecessora (precisa terminar antes).")] string predecessorCode,
        [Description("Código da tarefa sucessora (aguarda a predecessora).")] string successorCode,
        CancellationToken ct = default)
    {
        var res = store.AddDependency(predecessorCode, successorCode);
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "remove_dependency")]
    [Description("Remove uma dependência DAG e desbloqueia automaticamente a sucessora caso não existam outros bloqueadores.")]
    public async Task<string> RemoveDependencyAsync(
        [Description("Código da tarefa predecessora.")] string predecessorCode,
        [Description("Código da tarefa sucessora.")] string successorCode,
        CancellationToken ct = default)
    {
        var res = store.RemoveDependency(predecessorCode, successorCode);
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "claim_task")]
    [Description("Faz claim atômico de uma tarefa Ready, concedendo Lease TTL e Fencing Token para evitar conflitos entre agentes.")]
    public async Task<string> ClaimTaskAsync(
        [Description("Código da tarefa (ex.: 'SWM-01').")] string taskCode,
        [Description("ID do agente registrado que vai executar a tarefa.")] string agentId,
        [Description("Tempo de duração do lease em segundos (padrão: 300).")] int leaseTtlSeconds = 300,
        CancellationToken ct = default)
    {
        var res = store.ClaimTask(taskCode, new ClaimTaskPayload(agentId, leaseTtlSeconds));
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "release_task")]
    [Description("Libera o lock/lease de uma tarefa, devolvendo-a para Ready (ou Blocked).")]
    public async Task<string> ReleaseTaskAsync(
        [Description("Código da tarefa.")] string taskCode,
        [Description("ID do agente que está liberando a tarefa.")] string? agentId = null,
        [Description("Motivo opcional da liberação.")] string? reason = null,
        CancellationToken ct = default)
    {
        var res = store.ReleaseTask(taskCode, new ReleaseTaskPayload(agentId, reason));
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "update_task_progress")]
    [Description("Atualiza a porcentagem de progresso (0..100) da tarefa em execução, renova o lease e valida opcionalmente o fencingToken.")]
    public async Task<string> UpdateTaskProgressAsync(
        [Description("Código da tarefa.")] string taskCode,
        [Description("ID do agente executando a tarefa.")] string agentId,
        [Description("Porcentagem de conclusão (0 a 100).")] int progressPercent,
        [Description("Fencing Token retornado no claim_task (opcional para proteção contra concorrência).")] long? fencingToken = null,
        [Description("Nota curta opcional para registrar no stream de logs.")] string? statusNote = null,
        CancellationToken ct = default)
    {
        var res = store.UpdateTaskProgress(taskCode, new UpdateProgressPayload(agentId, progressPercent, fencingToken, statusNote));
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "append_execution_log")]
    [Description("Publica uma linha no stream de logs ao vivo da tarefa visível no Drawer do SwarmDeck.")]
    public async Task<string> AppendExecutionLogAsync(
        [Description("Código da tarefa.")] string taskCode,
        [Description("Mensagem do log.")] string message,
        [Description("Nível: Info, Thought, ToolCall, Milestone, Warning ou Error.")] string level = "Info",
        [Description("ID do agente emissor (opcional).")] string? agentId = null,
        CancellationToken ct = default)
    {
        var parsedLevel = Enum.TryParse<ExecutionLogLevelDto>(level, true, out var lv) ? lv : ExecutionLogLevelDto.Info;
        var res = store.AppendLog(taskCode, new AppendLogPayload(agentId, parsedLevel, message));
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "attach_artifact")]
    [Description("Anexa um artefato (Diff, Report, File ou Link) com preview para inspeção humana na aba Artefatos da tarefa.")]
    public async Task<string> AttachArtifactAsync(
        [Description("Código da tarefa.")] string taskCode,
        [Description("Título do artefato (ex.: 'SqliteBoardStore.cs diff').")] string title,
        [Description("Resumo curto (ex.: '+120/-8 linhas · 12 testes ok').")] string summary,
        [Description("Conteúdo de preview (diff, relatório, URL ou trecho de código).")] string preview,
        [Description("Tipo: Diff, Report, File ou Link.")] string kind = "Report",
        [Description("ID do agente (opcional).")] string? agentId = null,
        CancellationToken ct = default)
    {
        var parsedKind = Enum.TryParse<ArtifactKindDto>(kind, true, out var kd) ? kd : ArtifactKindDto.Report;
        var res = store.AttachArtifact(taskCode, new AttachArtifactPayload(agentId, parsedKind, title, summary, preview));
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "record_usage_metrics")]
    [Description("Registra consumo real de tokens, custo estimado (USD) e duração de ciclo na telemetria da tarefa e do agente.")]
    public async Task<string> RecordUsageMetricsAsync(
        [Description("Código da tarefa.")] string taskCode,
        [Description("ID do agente.")] string agentId,
        [Description("Tokens de entrada consumidos.")] int inputTokens,
        [Description("Tokens de saída gerados.")] int outputTokens,
        [Description("Custo estimado em USD (ex.: 0.14).")] decimal estimatedCostUsd,
        [Description("Duração opcional do ciclo em minutos.")] int? durationMinutes = null,
        CancellationToken ct = default)
    {
        var res = store.RecordUsageMetrics(taskCode, new RecordUsagePayload(agentId, inputTokens, outputTokens, estimatedCostUsd, durationMinutes));
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "post_comment")]
    [Description("Envia um comentário ou pergunta do agente na thread Humano ↔ Agente da tarefa.")]
    public async Task<string> PostCommentAsync(
        [Description("Código da tarefa.")] string taskCode,
        [Description("Nome/ID do agente autor.")] string author,
        [Description("Conteúdo da mensagem.")] string body,
        CancellationToken ct = default)
    {
        var res = store.PostComment(taskCode, new PostCommentPayload(false, author, body));
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "request_human_review")]
    [Description("Envia a tarefa para a fila Human-in-the-Loop (InReview) aguardando aprovação ou pedido de ajustes do humano.")]
    public async Task<string> RequestHumanReviewAsync(
        [Description("Código da tarefa.")] string taskCode,
        [Description("ID do agente.")] string agentId,
        [Description("Resumo opcional da entrega para o revisor humano.")] string? summary = null,
        CancellationToken ct = default)
    {
        var res = store.RequestHumanReview(taskCode, new RequestHumanReviewPayload(agentId, summary));
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "complete_task")]
    [Description("Conclui a tarefa. Se requiresHitl=true, envia automaticamente para revisão HITL; senão marca Done e desbloqueia sucessores DAG.")]
    public async Task<string> CompleteTaskAsync(
        [Description("Código da tarefa.")] string taskCode,
        [Description("ID do agente.")] string agentId,
        [Description("Resumo opcional do que foi concluído.")] string? summary = null,
        CancellationToken ct = default)
    {
        var res = store.CompleteTask(taskCode, agentId, summary);
        await broadcaster.BroadcastSnapshotAsync(res.Snapshot, ct);
        return SerializeOutcome(res);
    }

    [McpServerTool(Name = "get_board_snapshot", ReadOnly = true)]
    [Description("Retorna um resumo operacional em Markdown do estado atual do SwarmDeck (agentes, entregas, bloqueios e fila HITL).")]
    public string GetBoardSnapshot()
    {
        var snap = store.GetSnapshot();
        var sb = new StringBuilder();
        sb.AppendLine($"# SwarmDeck Snapshot ({snap.ServerClockLabel})");
        sb.AppendLine($"- Agentes: {snap.Agents.Length} ({snap.Agents.Count(a => a.Status != AgentPresenceStatusDto.Offline)} online)");
        sb.AppendLine($"- Tarefas: {snap.Tasks.Length} total | Ready: {snap.Tasks.Count(t => t.Status == BoardTaskStatusDto.Ready)} | InProgress: {snap.Tasks.Count(t => t.Status == BoardTaskStatusDto.InProgress)} | HITL: {snap.Tasks.Count(t => t.Status == BoardTaskStatusDto.InReview)} | Blocked: {snap.Tasks.Count(t => t.Status == BoardTaskStatusDto.Blocked)} | Done: {snap.Tasks.Count(t => t.Status == BoardTaskStatusDto.Done)}");
        sb.AppendLine();
        foreach (var ag in snap.Agents)
        {
            sb.AppendLine($"- **{ag.Name}** ({ag.Model} · {ag.Status}): tarefa atual = {ag.ActiveTaskCode ?? "nenhuma"}");
        }

        return sb.ToString();
    }

    private static string SerializeOutcome(BoardOperationResponseDto res) =>
        JsonSerializer.Serialize(new
        {
            res.Succeeded,
            res.TaskCode,
            res.FencingToken,
            Title = res.Toast.Title,
            Detail = res.Toast.Detail
        }, JsonOpts);
}
