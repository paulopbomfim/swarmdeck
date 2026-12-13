using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SwarmDeck.Contracts;

namespace SwarmDeck.Server.Storage;

public sealed class SqliteBoardStore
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

    private readonly string _connectionString;
    private readonly object _sync = new();

    public string DatabasePath { get; }

    public SqliteBoardStore(string? databasePath = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            var envPath = Environment.GetEnvironmentVariable("SWARMDECK_DB_PATH");
            if (!string.IsNullOrWhiteSpace(envPath))
            {
                databasePath = envPath;
            }
            else
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                databasePath = Path.Combine(appData, "SwarmDeck", "swarmdeck.db");
            }
        }

        DatabasePath = Path.GetFullPath(databasePath);
        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    public BoardSnapshotDto GetSnapshot()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            return BuildSnapshotLocked(conn);
        }
    }

    public BoardTaskDto? GetTask(string code)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            var snapshot = BuildSnapshotLocked(conn);
            return snapshot.Tasks.FirstOrDefault(t => string.Equals(t.Code, code, StringComparison.OrdinalIgnoreCase));
        }
    }

    public BoardTaskDto? GetNextReadyTask(string? area = null)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            var snapshot = BuildSnapshotLocked(conn);
            return snapshot.Tasks
                .Where(t => t.Status == BoardTaskStatusDto.Ready &&
                            t.ActiveBlockerCodes.Length == 0 &&
                            (string.IsNullOrWhiteSpace(area) || string.Equals(t.Area, area, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(t => (int)t.Priority)
                .FirstOrDefault();
        }
    }

    public BoardOperationResponseDto RegisterAgent(RegisterAgentPayload payload)
    {
        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(payload.Id) || string.IsNullOrWhiteSpace(payload.Name))
            {
                return Fail("Dados inválidos", "Id e Name do agente são obrigatórios.");
            }

            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var nowIso = DateTimeOffset.UtcNow.ToString("O");
            var capsJson = JsonSerializer.Serialize(payload.Capabilities ?? []);

            var exists = ExecuteScalarInt(conn, tx, "SELECT COUNT(1) FROM agents WHERE id = $id", ("$id", payload.Id)) > 0;
            if (exists)
            {
                ExecuteNonQuery(conn, tx, """
                    UPDATE agents
                    SET name = $name,
                        role = $role,
                        model = $model,
                        capabilities_json = $caps,
                        status = CASE WHEN status = 'Offline' THEN 'Online' ELSE status END,
                        last_heartbeat_utc = $now
                    WHERE id = $id
                    """,
                    ("$id", payload.Id),
                    ("$name", payload.Name.Trim()),
                    ("$role", string.IsNullOrWhiteSpace(payload.Role) ? "Agente" : payload.Role.Trim()),
                    ("$model", string.IsNullOrWhiteSpace(payload.Model) ? "Desconhecido" : payload.Model.Trim()),
                    ("$caps", capsJson),
                    ("$now", nowIso));

                tx.Commit();
                var snap = BuildSnapshotLocked(conn);
                return Ok($"{payload.Name} reconectado", "Presença MCP atualizada.", ToastToneDto.Primary, snap);
            }

            var agentCount = ExecuteScalarInt(conn, tx, "SELECT COUNT(1) FROM agents");
            var accentHex = AgentPalette[agentCount % AgentPalette.Length];

            ExecuteNonQuery(conn, tx, """
                INSERT INTO agents (id, name, role, model, accent_hex, capabilities_json, status, last_heartbeat_utc, tasks_done, avg_cycle_minutes, approval_rate)
                VALUES ($id, $name, $role, $model, $accent, $caps, 'Online', $now, 0, 0, 100)
                """,
                ("$id", payload.Id.Trim()),
                ("$name", payload.Name.Trim()),
                ("$role", string.IsNullOrWhiteSpace(payload.Role) ? "Agente" : payload.Role.Trim()),
                ("$model", string.IsNullOrWhiteSpace(payload.Model) ? "Desconhecido" : payload.Model.Trim()),
                ("$accent", accentHex),
                ("$caps", capsJson),
                ("$now", nowIso));

            tx.Commit();
            var snapshot = BuildSnapshotLocked(conn);
            return Ok($"{payload.Name} conectado", $"{payload.Role} · {payload.Model}", ToastToneDto.Success, snapshot);
        }
    }

    public BoardOperationResponseDto AgentHeartbeat(AgentHeartbeatPayload payload)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var nowUtc = DateTimeOffset.UtcNow;
            var updated = ExecuteNonQuery(conn, tx, """
                UPDATE agents
                SET last_heartbeat_utc = $now,
                    status = CASE WHEN status = 'Offline' THEN 'Online' ELSE status END
                WHERE id = $id
                """,
                ("$id", payload.AgentId),
                ("$now", nowUtc.ToString("O")));

            if (updated == 0)
            {
                return Fail("Agente não registrado", $"Registre '{payload.AgentId}' via register_agent primeiro.");
            }

            if (!string.IsNullOrWhiteSpace(payload.TaskCode))
            {
                var extendSec = Math.Clamp(payload.ExtendLeaseSeconds ?? 300, 30, 3600);
                ExecuteNonQuery(conn, tx, """
                    UPDATE tasks
                    SET lease_expires_utc = $lease
                    WHERE code = $code AND assigned_agent_id = $agentId AND status = 'InProgress'
                    """,
                    ("$lease", nowUtc.AddSeconds(extendSec).ToString("O")),
                    ("$code", payload.TaskCode.ToUpperInvariant()),
                    ("$agentId", payload.AgentId));
            }

            tx.Commit();
            return Ok("Heartbeat recebido", $"{payload.AgentId} online.", ToastToneDto.Primary, BuildSnapshotLocked(conn));
        }
    }

    public BoardOperationResponseDto CreateTask(CreateTaskPayload payload)
    {
        lock (_sync)
        {
            var cleanTitle = payload.Title?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(cleanTitle))
            {
                return Fail("Título obrigatório", "Informe um título para criar a tarefa.");
            }

            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var nextNum = GetAndIncrementNextTaskNumber(conn, tx);
            var code = $"SWM-{nextNum:00}";

            var validDeps = (payload.DependsOnCodes ?? [])
                .Select(c => c.Trim().ToUpperInvariant())
                .Where(c => !string.IsNullOrEmpty(c) && TaskExists(conn, tx, c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var unfinishedDeps = validDeps
                .Where(c => !string.Equals(GetTaskStatus(conn, tx, c), nameof(BoardTaskStatusDto.Done), StringComparison.OrdinalIgnoreCase))
                .ToList();

            var initialStatus = unfinishedDeps.Count > 0
                ? BoardTaskStatusDto.Blocked
                : (payload.StartInReady ? BoardTaskStatusDto.Ready : BoardTaskStatusDto.Backlog);

            var est = Math.Clamp(payload.EstimatedMinutes <= 0 ? 60 : payload.EstimatedMinutes, 10, 480);
            var nowMin = CurrentLocalMinutes();
            var startMin = Math.Clamp(nowMin, 0, (24 * 60) - est);
            var endMin = Math.Min(24 * 60 - 1, startMin + est);
            var nextOrder = ExecuteScalarInt(conn, tx, "SELECT COALESCE(MAX(sort_order), 0) + 1 FROM tasks");

            ExecuteNonQuery(conn, tx, """
                INSERT INTO tasks (
                    code, sort_order, title, description, area, status, priority,
                    estimated_minutes, progress, assigned_agent_id, lease_expires_utc,
                    fencing_token, requires_hitl, approval_status, tokens, cost_usd,
                    planned_start_min, planned_end_min, actual_start_min, actual_end_min, created_utc)
                VALUES (
                    $code, $order, $title, $desc, $area, $status, $priority,
                    $est, 0, NULL, NULL,
                    0, $hitl, 'None', 0, 0,
                    $pStart, $pEnd, NULL, NULL, $created)
                """,
                ("$code", code),
                ("$order", nextOrder),
                ("$title", cleanTitle),
                ("$desc", string.IsNullOrWhiteSpace(payload.Description) ? "Sem descrição detalhada." : payload.Description.Trim()),
                ("$area", string.IsNullOrWhiteSpace(payload.Area) ? "Core" : payload.Area.Trim()),
                ("$status", initialStatus.ToString()),
                ("$priority", payload.Priority.ToString()),
                ("$est", est),
                ("$hitl", payload.RequiresHitl ? 1 : 0),
                ("$pStart", startMin),
                ("$pEnd", endMin),
                ("$created", DateTimeOffset.UtcNow.ToString("O")));

            foreach (var dep in validDeps)
            {
                ExecuteNonQuery(conn, tx,
                    "INSERT OR IGNORE INTO task_dependencies (predecessor_code, successor_code) VALUES ($pred, $succ)",
                    ("$pred", dep),
                    ("$succ", code));
            }

            InsertLog(conn, tx, code, ExecutionLogLevelDto.Info,
                unfinishedDeps.Count > 0
                    ? $"Criada e bloqueada automaticamente pelo motor DAG aguardando: {string.Join(", ", unfinishedDeps)}."
                    : $"Criada na fila {initialStatus}.");

            tx.Commit();

            var snapshot = BuildSnapshotLocked(conn);
            return Ok(
                $"{code} criada",
                unfinishedDeps.Count > 0
                    ? $"Inserida em Blocked (DAG) aguardando {string.Join(", ", unfinishedDeps)}."
                    : $"Inserida na coluna {initialStatus}.",
                unfinishedDeps.Count > 0 ? ToastToneDto.Warning : ToastToneDto.Success,
                snapshot,
                taskCode: code);
        }
    }

    public BoardOperationResponseDto DeleteTask(string taskCode)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var dependents = GetDirectDependents(conn, tx, code);
            var deleted = ExecuteNonQuery(conn, tx, "DELETE FROM tasks WHERE code = $code", ("$code", code));
            if (deleted == 0)
            {
                return Fail("Tarefa não encontrada", code);
            }

            foreach (var depCode in dependents)
            {
                TryAutoUnblockTask(conn, tx, depCode, $"predecessor {code} removido");
            }

            RefreshAgentStatusesLocked(conn, tx);
            tx.Commit();

            return Ok($"{code} removida", "Dependências associadas foram limpas.", ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto AddDependency(string predecessorCode, string successorCode)
    {
        lock (_sync)
        {
            var pred = predecessorCode.Trim().ToUpperInvariant();
            var succ = successorCode.Trim().ToUpperInvariant();

            if (string.Equals(pred, succ, StringComparison.OrdinalIgnoreCase))
            {
                return Fail("Ciclo detectado", "Uma tarefa não pode depender de si mesma.");
            }

            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            if (!TaskExists(conn, tx, pred) || !TaskExists(conn, tx, succ))
            {
                return Fail("Dependência inválida", $"Verifique se '{pred}' e '{succ}' existem.");
            }

            // DFS cycle check: if pred is reachable from succ, adding pred -> succ creates a cycle
            if (CreatesCycle(conn, tx, pred, succ))
            {
                return Fail("Ciclo DAG recusado", $"Adicionar {pred} → {succ} criaria uma dependência circular.");
            }

            ExecuteNonQuery(conn, tx,
                "INSERT OR IGNORE INTO task_dependencies (predecessor_code, successor_code) VALUES ($pred, $succ)",
                ("$pred", pred),
                ("$succ", succ));

            var predStatus = GetTaskStatus(conn, tx, pred);
            var succStatus = GetTaskStatus(conn, tx, succ);
            if (!string.Equals(predStatus, nameof(BoardTaskStatusDto.Done), StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(succStatus, nameof(BoardTaskStatusDto.Done), StringComparison.OrdinalIgnoreCase))
            {
                ExecuteNonQuery(conn, tx,
                    "UPDATE tasks SET status = 'Blocked', assigned_agent_id = NULL, lease_expires_utc = NULL WHERE code = $code",
                    ("$code", succ));
                InsertLog(conn, tx, succ, ExecutionLogLevelDto.Warning,
                    $"Bloqueada automaticamente pelo motor DAG após vincular dependência {pred}.");
            }

            RefreshAgentStatusesLocked(conn, tx);
            tx.Commit();

            return Ok("Dependência adicionada", $"{succ} agora depende de {pred}.", ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: succ);
        }
    }

    public BoardOperationResponseDto RemoveDependency(string predecessorCode, string successorCode)
    {
        lock (_sync)
        {
            var pred = predecessorCode.Trim().ToUpperInvariant();
            var succ = successorCode.Trim().ToUpperInvariant();

            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            ExecuteNonQuery(conn, tx,
                "DELETE FROM task_dependencies WHERE predecessor_code = $pred AND successor_code = $succ",
                ("$pred", pred),
                ("$succ", succ));

            TryAutoUnblockTask(conn, tx, succ, $"dependência {pred} removida");
            RefreshAgentStatusesLocked(conn, tx);
            tx.Commit();

            return Ok("Dependência removida", $"{pred} → {succ} desvinculada.", ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: succ);
        }
    }

    public BoardOperationResponseDto ClaimTask(string taskCode, ClaimTaskPayload payload)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            if (!TaskExists(conn, tx, code))
            {
                return Fail("Tarefa não encontrada", code);
            }

            var agentExists = ExecuteScalarInt(conn, tx, "SELECT COUNT(1) FROM agents WHERE id = $id", ("$id", payload.AgentId)) > 0;
            if (!agentExists)
            {
                return Fail("Agente não registrado", $"Registre '{payload.AgentId}' via register_agent antes de fazer claim.");
            }

            var blockers = GetUnfinishedBlockers(conn, tx, code);
            if (blockers.Count > 0)
            {
                return Fail("Claim recusado pelo motor DAG", $"{code} aguarda: {string.Join(", ", blockers)}.");
            }

            var current = ReadTaskHeader(conn, tx, code);
            if (current is null)
            {
                return Fail("Tarefa não encontrada", code);
            }

            var nowUtc = DateTimeOffset.UtcNow;
            if (current.LeaseExpiresUtc.HasValue &&
                current.LeaseExpiresUtc.Value > nowUtc &&
                !string.Equals(current.AssignedAgentId, payload.AgentId, StringComparison.OrdinalIgnoreCase))
            {
                return Fail("Conflito de Lease", $"{code} já está travada por '{current.AssignedAgentId}'.");
            }

            var ttl = Math.Clamp(payload.LeaseTtlSeconds <= 0 ? 300 : payload.LeaseTtlSeconds, 30, 3600);
            var newFencing = current.FencingToken + 1;
            var newProgress = Math.Max(current.Progress, 5);
            var nowMin = CurrentLocalMinutes();

            ExecuteNonQuery(conn, tx, """
                UPDATE tasks
                SET status = 'InProgress',
                    assigned_agent_id = $agentId,
                    lease_expires_utc = $lease,
                    fencing_token = $fencing,
                    progress = $progress,
                    actual_start_min = COALESCE(actual_start_min, $nowMin),
                    actual_end_min = NULL,
                    approval_status = CASE WHEN approval_status = 'Pending' THEN 'None' ELSE approval_status END
                WHERE code = $code
                """,
                ("$agentId", payload.AgentId),
                ("$lease", nowUtc.AddSeconds(ttl).ToString("O")),
                ("$fencing", newFencing),
                ("$progress", newProgress),
                ("$nowMin", nowMin),
                ("$code", code));

            TouchAgentHeartbeat(conn, tx, payload.AgentId, nowUtc);
            var agentName = GetAgentName(conn, tx, payload.AgentId) ?? payload.AgentId;
            InsertLog(conn, tx, code, ExecutionLogLevelDto.Milestone,
                $"Claim atômico concedido para {agentName} (Lease {ttl / 60:00}:{ttl % 60:00} · Fencing #{newFencing}).");

            RefreshAgentStatusesLocked(conn, tx);
            tx.Commit();

            return Ok(
                $"{agentName} assumiu {code}",
                $"Lock atômico ativo (Fencing #{newFencing}).",
                ToastToneDto.Primary,
                BuildSnapshotLocked(conn),
                taskCode: code,
                fencingToken: newFencing);
        }
    }

    public BoardOperationResponseDto ReleaseTask(string taskCode, ReleaseTaskPayload payload)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var current = ReadTaskHeader(conn, tx, code);
            if (current is null)
            {
                return Fail("Tarefa não encontrada", code);
            }

            var prevAgent = current.AssignedAgentId is not null
                ? (GetAgentName(conn, tx, current.AssignedAgentId) ?? current.AssignedAgentId)
                : "agente";

            var blockers = GetUnfinishedBlockers(conn, tx, code);
            var targetStatus = blockers.Count > 0 ? BoardTaskStatusDto.Blocked : BoardTaskStatusDto.Ready;

            ExecuteNonQuery(conn, tx, """
                UPDATE tasks
                SET status = $status,
                    assigned_agent_id = NULL,
                    lease_expires_utc = NULL
                WHERE code = $code
                """,
                ("$status", targetStatus.ToString()),
                ("$code", code));

            var reasonText = string.IsNullOrWhiteSpace(payload.Reason)
                ? $"Lease de {prevAgent} revogado. Tarefa devolvida para {targetStatus}."
                : $"Lease de {prevAgent} liberado ({payload.Reason.Trim()}). Status: {targetStatus}.";

            InsertLog(conn, tx, code, ExecutionLogLevelDto.Warning, reasonText);
            RefreshAgentStatusesLocked(conn, tx);
            tx.Commit();

            return Ok($"Lease liberado em {code}", $"Tarefa devolvida à fila ({targetStatus}).", ToastToneDto.Warning, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto UpdateTaskProgress(string taskCode, UpdateProgressPayload payload)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var current = ReadTaskHeader(conn, tx, code);
            if (current is null)
            {
                return Fail("Tarefa não encontrada", code);
            }

            if (payload.FencingToken.HasValue && payload.FencingToken.Value != current.FencingToken)
            {
                return Fail("Fencing Token inválido", $"Token recebido (#{payload.FencingToken}) difere do lock atual (#{current.FencingToken}).");
            }

            var pct = Math.Clamp(payload.ProgressPercent, 0, 100);
            var nowUtc = DateTimeOffset.UtcNow;

            ExecuteNonQuery(conn, tx, """
                UPDATE tasks
                SET progress = $pct,
                    lease_expires_utc = CASE WHEN status = 'InProgress' THEN $lease ELSE lease_expires_utc END
                WHERE code = $code
                """,
                ("$pct", pct),
                ("$lease", nowUtc.AddSeconds(300).ToString("O")),
                ("$code", code));

            TouchAgentHeartbeat(conn, tx, payload.AgentId, nowUtc);
            if (!string.IsNullOrWhiteSpace(payload.StatusNote))
            {
                InsertLog(conn, tx, code, ExecutionLogLevelDto.Info, $"[{pct}%] {payload.StatusNote.Trim()}");
            }

            tx.Commit();
            return Ok($"{code} atualizada ({pct}%)", payload.StatusNote ?? "Progresso atualizado.", ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto AppendLog(string taskCode, AppendLogPayload payload)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            if (!TaskExists(conn, tx, code))
            {
                return Fail("Tarefa não encontrada", code);
            }

            if (!string.IsNullOrWhiteSpace(payload.AgentId))
            {
                TouchAgentHeartbeat(conn, tx, payload.AgentId, DateTimeOffset.UtcNow);
            }

            InsertLog(conn, tx, code, payload.Level, payload.Message.Trim());
            tx.Commit();

            return Ok($"Log registrado em {code}", payload.Level.ToString(), ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto AttachArtifact(string taskCode, AttachArtifactPayload payload)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            if (!TaskExists(conn, tx, code))
            {
                return Fail("Tarefa não encontrada", code);
            }

            if (!string.IsNullOrWhiteSpace(payload.AgentId))
            {
                TouchAgentHeartbeat(conn, tx, payload.AgentId, DateTimeOffset.UtcNow);
            }

            ExecuteNonQuery(conn, tx, """
                INSERT INTO task_artifacts (task_code, kind, title, summary, preview, created_utc)
                VALUES ($code, $kind, $title, $summary, $preview, $now)
                """,
                ("$code", code),
                ("$kind", payload.Kind.ToString()),
                ("$title", payload.Title.Trim()),
                ("$summary", payload.Summary?.Trim() ?? string.Empty),
                ("$preview", payload.Preview ?? string.Empty),
                ("$now", DateTimeOffset.UtcNow.ToString("O")));

            InsertLog(conn, tx, code, ExecutionLogLevelDto.ToolCall, $"attach_artifact({payload.Kind}: {payload.Title.Trim()})");
            tx.Commit();

            return Ok($"Artefato anexado em {code}", payload.Title.Trim(), ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto RecordUsageMetrics(string taskCode, RecordUsagePayload payload)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            if (!TaskExists(conn, tx, code))
            {
                return Fail("Tarefa não encontrada", code);
            }

            var addedTokens = Math.Max(0, payload.InputTokens) + Math.Max(0, payload.OutputTokens);
            var addedCost = Math.Max(0m, payload.EstimatedCostUsd);

            ExecuteNonQuery(conn, tx, """
                UPDATE tasks
                SET tokens = tokens + $tok,
                    cost_usd = ROUND(cost_usd + $cost, 4)
                WHERE code = $code
                """,
                ("$tok", addedTokens),
                ("$cost", (double)addedCost),
                ("$code", code));

            if (!string.IsNullOrWhiteSpace(payload.AgentId))
            {
                TouchAgentHeartbeat(conn, tx, payload.AgentId, DateTimeOffset.UtcNow);
                if (payload.DurationMinutes.HasValue && payload.DurationMinutes.Value > 0)
                {
                    ExecuteNonQuery(conn, tx, """
                        UPDATE agents
                        SET avg_cycle_minutes = CASE
                            WHEN avg_cycle_minutes = 0 THEN $dur
                            ELSE CAST(ROUND((avg_cycle_minutes + $dur) / 2.0) AS INTEGER)
                        END
                        WHERE id = $agentId
                        """,
                        ("$dur", payload.DurationMinutes.Value),
                        ("$agentId", payload.AgentId));
                }
            }

            tx.Commit();
            return Ok($"Telemetria registrada em {code}", $"+{addedTokens} tok · +${addedCost:0.00}", ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto PostComment(string taskCode, PostCommentPayload payload)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            var body = payload.Body?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(body))
            {
                return Fail("Comentário vazio", "Digite uma mensagem antes de enviar.");
            }

            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            if (!TaskExists(conn, tx, code))
            {
                return Fail("Tarefa não encontrada", code);
            }

            ExecuteNonQuery(conn, tx, """
                INSERT INTO task_comments (task_code, is_human, author, time_label, body, created_utc)
                VALUES ($code, $human, $author, $time, $body, $now)
                """,
                ("$code", code),
                ("$human", payload.IsHuman ? 1 : 0),
                ("$author", string.IsNullOrWhiteSpace(payload.Author) ? (payload.IsHuman ? "Você" : "Agente") : payload.Author.Trim()),
                ("$time", DateTime.Now.ToString("HH:mm")),
                ("$body", body),
                ("$now", DateTimeOffset.UtcNow.ToString("O")));

            InsertLog(conn, tx, code, ExecutionLogLevelDto.Info,
                payload.IsHuman ? "Comentário humano registrado." : $"Comentário do agente {payload.Author}.");

            tx.Commit();
            return Ok($"Mensagem enviada em {code}", "Registrada na thread Humano ↔ Agente.", ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto RequestHumanReview(string taskCode, RequestHumanReviewPayload payload)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            if (!TaskExists(conn, tx, code))
            {
                return Fail("Tarefa não encontrada", code);
            }

            var nowUtc = DateTimeOffset.UtcNow;
            var nowMin = CurrentLocalMinutes();

            ExecuteNonQuery(conn, tx, """
                UPDATE tasks
                SET status = 'InReview',
                    progress = 100,
                    lease_expires_utc = NULL,
                    requires_hitl = 1,
                    approval_status = 'Pending',
                    actual_end_min = COALESCE(actual_end_min, $nowMin)
                WHERE code = $code
                """,
                ("$nowMin", nowMin),
                ("$code", code));

            if (!string.IsNullOrWhiteSpace(payload.AgentId))
            {
                TouchAgentHeartbeat(conn, tx, payload.AgentId, nowUtc);
            }

            var agentName = !string.IsNullOrWhiteSpace(payload.AgentId)
                ? (GetAgentName(conn, tx, payload.AgentId) ?? payload.AgentId)
                : "Agente";

            if (!string.IsNullOrWhiteSpace(payload.Summary))
            {
                ExecuteNonQuery(conn, tx, """
                    INSERT INTO task_comments (task_code, is_human, author, time_label, body, created_utc)
                    VALUES ($code, 0, $author, $time, $body, $now)
                    """,
                    ("$code", code),
                    ("$author", agentName),
                    ("$time", DateTime.Now.ToString("HH:mm")),
                    ("$body", payload.Summary.Trim()),
                    ("$now", nowUtc.ToString("O")));
            }

            InsertLog(conn, tx, code, ExecutionLogLevelDto.Milestone,
                $"request_human_review() disparado por {agentName} — aguardando aprovação humana (HITL).");

            RefreshAgentStatusesLocked(conn, tx);
            tx.Commit();

            return Ok($"{code} aguarda revisão (HITL)", $"{agentName} enviou a entrega para aprovação.", ToastToneDto.Warning, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto CompleteTask(string taskCode, string agentId, string? summary)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var header = ReadTaskHeader(conn, tx, code);
            if (header is null)
            {
                return Fail("Tarefa não encontrada", code);
            }

            if (header.RequiresHitl)
            {
                tx.Rollback();
                return RequestHumanReview(code, new RequestHumanReviewPayload(agentId, summary));
            }

            var wasDone = string.Equals(header.Status, nameof(BoardTaskStatusDto.Done), StringComparison.OrdinalIgnoreCase);
            var nowUtc = DateTimeOffset.UtcNow;
            var nowMin = CurrentLocalMinutes();

            ExecuteNonQuery(conn, tx, """
                UPDATE tasks
                SET status = 'Done',
                    progress = 100,
                    lease_expires_utc = NULL,
                    approval_status = 'Approved',
                    actual_end_min = COALESCE(actual_end_min, $nowMin)
                WHERE code = $code
                """,
                ("$nowMin", nowMin),
                ("$code", code));

            if (!string.IsNullOrWhiteSpace(agentId))
            {
                TouchAgentHeartbeat(conn, tx, agentId, nowUtc);
                if (!wasDone)
                {
                    ExecuteNonQuery(conn, tx, "UPDATE agents SET tasks_done = tasks_done + 1 WHERE id = $id", ("$id", agentId));
                }
            }

            InsertLog(conn, tx, code, ExecutionLogLevelDto.Milestone,
                string.IsNullOrWhiteSpace(summary) ? "Tarefa concluída com sucesso." : $"Concluída: {summary.Trim()}");

            var unlocked = UnblockDependents(conn, tx, code);
            RefreshAgentStatusesLocked(conn, tx);
            tx.Commit();

            var detail = unlocked.Count > 0
                ? $"Auto-unblock: {string.Join(", ", unlocked)} transitou para Ready."
                : "Métricas operacionais atualizadas.";
            return Ok($"{code} concluída", detail, ToastToneDto.Success, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto ApproveHitl(string taskCode)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var header = ReadTaskHeader(conn, tx, code);
            if (header is null)
            {
                return Fail("Tarefa não encontrada", code);
            }

            var wasDone = string.Equals(header.Status, nameof(BoardTaskStatusDto.Done), StringComparison.OrdinalIgnoreCase);
            var nowMin = CurrentLocalMinutes();

            ExecuteNonQuery(conn, tx, """
                UPDATE tasks
                SET status = 'Done',
                    progress = 100,
                    lease_expires_utc = NULL,
                    approval_status = 'Approved',
                    actual_end_min = COALESCE(actual_end_min, $nowMin)
                WHERE code = $code
                """,
                ("$nowMin", nowMin),
                ("$code", code));

            if (!wasDone && !string.IsNullOrWhiteSpace(header.AssignedAgentId))
            {
                ExecuteNonQuery(conn, tx, "UPDATE agents SET tasks_done = tasks_done + 1 WHERE id = $id", ("$id", header.AssignedAgentId));
            }

            InsertLog(conn, tx, code, ExecutionLogLevelDto.Milestone, "Revisão humana APROVADA. Tarefa movida para Done.");
            ExecuteNonQuery(conn, tx, """
                INSERT INTO task_comments (task_code, is_human, author, time_label, body, created_utc)
                VALUES ($code, 1, 'Você', $time, 'Entrega aprovada via HITL Console.', $now)
                """,
                ("$code", code),
                ("$time", DateTime.Now.ToString("HH:mm")),
                ("$now", DateTimeOffset.UtcNow.ToString("O")));

            var unlocked = UnblockDependents(conn, tx, code);
            RefreshAgentStatusesLocked(conn, tx);
            tx.Commit();

            var toastTitle = unlocked.Count > 0 ? $"{code} aprovada → Auto-Unblock!" : $"{code} aprovada";
            var toastDetail = unlocked.Count > 0
                ? $"{string.Join(", ", unlocked)} transitou automaticamente de Blocked para Ready."
                : "Movida para Done e métricas operacionais atualizadas.";

            return Ok(toastTitle, toastDetail, ToastToneDto.Success, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto RequestHitlChanges(string taskCode, string? feedback)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var header = ReadTaskHeader(conn, tx, code);
            if (header is null)
            {
                return Fail("Tarefa não encontrada", code);
            }

            var note = string.IsNullOrWhiteSpace(feedback)
                ? "Ajustar detalhes apontados na revisão e reenviar artefato."
                : feedback.Trim();

            var newFencing = header.FencingToken + 1;
            var newLease = header.AssignedAgentId is not null
                ? DateTimeOffset.UtcNow.AddSeconds(300).ToString("O")
                : null;

            ExecuteNonQuery(conn, tx, """
                UPDATE tasks
                SET status = 'InProgress',
                    approval_status = 'ChangesRequested',
                    fencing_token = $fencing,
                    lease_expires_utc = $lease,
                    actual_end_min = NULL
                WHERE code = $code
                """,
                ("$fencing", newFencing),
                ("$lease", (object?)newLease ?? DBNull.Value),
                ("$code", code));

            if (!string.IsNullOrWhiteSpace(header.AssignedAgentId))
            {
                ExecuteNonQuery(conn, tx,
                    "UPDATE agents SET approval_rate = MAX(50, approval_rate - 4) WHERE id = $id",
                    ("$id", header.AssignedAgentId));
            }

            InsertLog(conn, tx, code, ExecutionLogLevelDto.Warning,
                $"HITL solicitou ajustes: \"{note}\". Tarefa retornou para In Progress (Fencing #{newFencing}).");

            ExecuteNonQuery(conn, tx, """
                INSERT INTO task_comments (task_code, is_human, author, time_label, body, created_utc)
                VALUES ($code, 1, 'Você', $time, $body, $now)
                """,
                ("$code", code),
                ("$time", DateTime.Now.ToString("HH:mm")),
                ("$body", $"Ajustes solicitados: {note}"),
                ("$now", DateTimeOffset.UtcNow.ToString("O")));

            RefreshAgentStatusesLocked(conn, tx);
            tx.Commit();

            return Ok($"Ajustes enviados para {code}", "Tarefa retornou para In Progress.", ToastToneDto.Warning, BuildSnapshotLocked(conn), taskCode: code, fencingToken: newFencing);
        }
    }

    public BoardOperationResponseDto RescheduleTask(string taskCode, RescheduleTaskPayload payload)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            if (!TaskExists(conn, tx, code))
            {
                return Fail("Tarefa não encontrada", code);
            }

            var start = Math.Clamp(payload.PlannedStartMinutes, 0, 24 * 60 - 16);
            var end = Math.Clamp(payload.PlannedEndMinutes, start + 15, 24 * 60 - 1);
            var est = end - start;

            ExecuteNonQuery(conn, tx, """
                UPDATE tasks
                SET planned_start_min = $start,
                    planned_end_min = $end,
                    estimated_minutes = $est
                WHERE code = $code
                """,
                ("$start", start),
                ("$end", end),
                ("$est", est),
                ("$code", code));

            InsertLog(conn, tx, code, ExecutionLogLevelDto.Info,
                $"Janela planejada ajustada na Timeline para {FormatMinutes(start)}–{FormatMinutes(end)} (~{est}m).");

            tx.Commit();
            return Ok($"{code} reagendada", $"Planejado: {FormatMinutes(start)}–{FormatMinutes(end)} (~{est}m).", ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public BoardOperationResponseDto MoveTask(string taskCode, MoveTaskPayload payload)
    {
        lock (_sync)
        {
            var code = taskCode.Trim().ToUpperInvariant();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var header = ReadTaskHeader(conn, tx, code);
            if (header is null)
            {
                return Fail("Tarefa não encontrada", code);
            }

            var currentStatus = Enum.Parse<BoardTaskStatusDto>(header.Status);
            if (currentStatus == payload.TargetStatus)
            {
                if (payload.TargetIndexInColumn.HasValue && ReorderColumn(conn, tx, code, payload.TargetStatus, payload.TargetIndexInColumn.Value))
                {
                    tx.Commit();
                    return Ok($"{code} reordenada", $"Posição atualizada em {payload.TargetStatus}.", ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: code);
                }

                return Ok(code, "Já está nesta posição.", ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: code);
            }

            var blockers = GetUnfinishedBlockers(conn, tx, code);
            if (blockers.Count > 0 &&
                payload.TargetStatus is BoardTaskStatusDto.Ready or BoardTaskStatusDto.InProgress or BoardTaskStatusDto.InReview or BoardTaskStatusDto.Done)
            {
                return Fail($"Bloqueio DAG em {code}", $"Não é possível mover para {payload.TargetStatus}: aguarda {string.Join(", ", blockers)}.");
            }

            if (payload.TargetStatus == BoardTaskStatusDto.Done)
            {
                tx.Rollback();
                var res = ApproveHitl(code);
                if (res.Succeeded && payload.TargetIndexInColumn.HasValue)
                {
                    using var conn2 = OpenConnection();
                    using var tx2 = conn2.BeginTransaction();
                    ReorderColumn(conn2, tx2, code, BoardTaskStatusDto.Done, payload.TargetIndexInColumn.Value);
                    tx2.Commit();
                    return res with { Snapshot = BuildSnapshotLocked(conn2) };
                }

                return res;
            }

            if (payload.TargetStatus == BoardTaskStatusDto.InProgress)
            {
                var availableAgentId = header.AssignedAgentId ?? FindFirstOnlineAgentId(conn, tx);
                if (availableAgentId is not null)
                {
                    tx.Rollback();
                    var claimRes = ClaimTask(code, new ClaimTaskPayload(availableAgentId));
                    if (claimRes.Succeeded && payload.TargetIndexInColumn.HasValue)
                    {
                        using var conn2 = OpenConnection();
                        using var tx2 = conn2.BeginTransaction();
                        ReorderColumn(conn2, tx2, code, BoardTaskStatusDto.InProgress, payload.TargetIndexInColumn.Value);
                        tx2.Commit();
                        return claimRes with { Snapshot = BuildSnapshotLocked(conn2) };
                    }

                    return claimRes;
                }

                ExecuteNonQuery(conn, tx, """
                    UPDATE tasks
                    SET status = 'InProgress',
                        actual_start_min = COALESCE(actual_start_min, $nowMin),
                        actual_end_min = NULL
                    WHERE code = $code
                    """,
                    ("$nowMin", CurrentLocalMinutes()),
                    ("$code", code));
            }
            else if (payload.TargetStatus == BoardTaskStatusDto.InReview)
            {
                ExecuteNonQuery(conn, tx, """
                    UPDATE tasks
                    SET status = 'InReview',
                        progress = 100,
                        lease_expires_utc = NULL,
                        requires_hitl = 1,
                        approval_status = 'Pending',
                        actual_end_min = COALESCE(actual_end_min, $nowMin)
                    WHERE code = $code
                    """,
                    ("$nowMin", CurrentLocalMinutes()),
                    ("$code", code));
                InsertLog(conn, tx, code, ExecutionLogLevelDto.Milestone, "Movida para In Review (HITL) aguardando aprovação humana.");
            }
            else
            {
                ExecuteNonQuery(conn, tx, """
                    UPDATE tasks
                    SET status = $status,
                        assigned_agent_id = NULL,
                        lease_expires_utc = NULL,
                        approval_status = CASE WHEN $status IN ('Backlog', 'Ready') THEN 'None' ELSE approval_status END
                    WHERE code = $code
                    """,
                    ("$status", payload.TargetStatus.ToString()),
                    ("$code", code));
            }

            if (payload.TargetIndexInColumn.HasValue)
            {
                ReorderColumn(conn, tx, code, payload.TargetStatus, payload.TargetIndexInColumn.Value);
            }

            RefreshAgentStatusesLocked(conn, tx);
            tx.Commit();

            return Ok($"{code} → {payload.TargetStatus}", "Coluna atualizada no fluxo contínuo.", ToastToneDto.Primary, BuildSnapshotLocked(conn), taskCode: code);
        }
    }

    public bool ReapExpiredLeasesAndOfflineAgents(out BoardSnapshotDto? updatedSnapshot)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var nowUtc = DateTimeOffset.UtcNow;
            var changed = false;

            // 1. Mark silent agents offline (> 120s without heartbeat)
            var cutoffIso = nowUtc.AddSeconds(-120).ToString("O");
            var offlineCount = ExecuteNonQuery(conn, tx, """
                UPDATE agents
                SET status = 'Offline'
                WHERE status != 'Offline' AND last_heartbeat_utc < $cutoff
                """,
                ("$cutoff", cutoffIso));
            if (offlineCount > 0) changed = true;

            // 2. Release expired task leases
            var expiredCodes = new List<(string Code, string? AgentId)>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT code, assigned_agent_id
                    FROM tasks
                    WHERE status = 'InProgress'
                      AND lease_expires_utc IS NOT NULL
                      AND lease_expires_utc < $now
                    """;
                cmd.Parameters.AddWithValue("$now", nowUtc.ToString("O"));
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    expiredCodes.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
                }
            }

            foreach (var (code, agentId) in expiredCodes)
            {
                var blockers = GetUnfinishedBlockers(conn, tx, code);
                var nextStatus = blockers.Count > 0 ? BoardTaskStatusDto.Blocked : BoardTaskStatusDto.Ready;

                ExecuteNonQuery(conn, tx, """
                    UPDATE tasks
                    SET status = $status,
                        assigned_agent_id = NULL,
                        lease_expires_utc = NULL
                    WHERE code = $code
                    """,
                    ("$status", nextStatus.ToString()),
                    ("$code", code));

                InsertLog(conn, tx, code, ExecutionLogLevelDto.Warning,
                    $"Lease de '{agentId ?? "agente"}' expirou automaticamente (Lease Reaper). Tarefa devolvida para {nextStatus}.");
                changed = true;
            }

            if (changed)
            {
                RefreshAgentStatusesLocked(conn, tx);
                tx.Commit();
                updatedSnapshot = BuildSnapshotLocked(conn);
                return true;
            }

            updatedSnapshot = null;
            return false;
        }
    }

    // ============================================================
    // INTERNAL SQLITE HELPERS
    // ============================================================
    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS meta (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                INSERT OR IGNORE INTO meta (key, value) VALUES ('next_task_number', '1');

                CREATE TABLE IF NOT EXISTS agents (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    role TEXT NOT NULL,
                    model TEXT NOT NULL,
                    accent_hex TEXT NOT NULL,
                    capabilities_json TEXT NOT NULL,
                    status TEXT NOT NULL,
                    last_heartbeat_utc TEXT NOT NULL,
                    tasks_done INTEGER NOT NULL DEFAULT 0,
                    avg_cycle_minutes INTEGER NOT NULL DEFAULT 0,
                    approval_rate INTEGER NOT NULL DEFAULT 100
                );

                CREATE TABLE IF NOT EXISTS tasks (
                    code TEXT PRIMARY KEY,
                    sort_order INTEGER NOT NULL,
                    title TEXT NOT NULL,
                    description TEXT NOT NULL,
                    area TEXT NOT NULL,
                    status TEXT NOT NULL,
                    priority TEXT NOT NULL,
                    estimated_minutes INTEGER NOT NULL,
                    progress INTEGER NOT NULL DEFAULT 0,
                    assigned_agent_id TEXT NULL REFERENCES agents(id) ON DELETE SET NULL,
                    lease_expires_utc TEXT NULL,
                    fencing_token INTEGER NOT NULL DEFAULT 0,
                    requires_hitl INTEGER NOT NULL DEFAULT 0,
                    approval_status TEXT NOT NULL DEFAULT 'None',
                    tokens INTEGER NOT NULL DEFAULT 0,
                    cost_usd REAL NOT NULL DEFAULT 0,
                    planned_start_min INTEGER NOT NULL,
                    planned_end_min INTEGER NOT NULL,
                    actual_start_min INTEGER NULL,
                    actual_end_min INTEGER NULL,
                    created_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS task_dependencies (
                    predecessor_code TEXT NOT NULL REFERENCES tasks(code) ON DELETE CASCADE,
                    successor_code TEXT NOT NULL REFERENCES tasks(code) ON DELETE CASCADE,
                    PRIMARY KEY (predecessor_code, successor_code)
                );

                CREATE TABLE IF NOT EXISTS execution_logs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    task_code TEXT NOT NULL REFERENCES tasks(code) ON DELETE CASCADE,
                    time_label TEXT NOT NULL,
                    level TEXT NOT NULL,
                    message TEXT NOT NULL,
                    created_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS task_artifacts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    task_code TEXT NOT NULL REFERENCES tasks(code) ON DELETE CASCADE,
                    kind TEXT NOT NULL,
                    title TEXT NOT NULL,
                    summary TEXT NOT NULL,
                    preview TEXT NOT NULL,
                    created_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS task_comments (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    task_code TEXT NOT NULL REFERENCES tasks(code) ON DELETE CASCADE,
                    is_human INTEGER NOT NULL,
                    author TEXT NOT NULL,
                    time_label TEXT NOT NULL,
                    body TEXT NOT NULL,
                    created_utc TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    private BoardSnapshotDto BuildSnapshotLocked(SqliteConnection conn)
    {
        var nowUtc = DateTimeOffset.UtcNow;

        // Dependencies map: successor -> predecessors
        var depsBySuccessor = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT predecessor_code, successor_code FROM task_dependencies ORDER BY predecessor_code";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var pred = r.GetString(0);
                var succ = r.GetString(1);
                if (!depsBySuccessor.TryGetValue(succ, out var list))
                {
                    list = [];
                    depsBySuccessor[succ] = list;
                }

                list.Add(pred);
            }
        }

        // Logs map
        var logsByTask = new Dictionary<string, List<ExecutionLogDto>>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT task_code, time_label, level, message FROM execution_logs ORDER BY id ASC";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var code = r.GetString(0);
                if (!logsByTask.TryGetValue(code, out var list))
                {
                    list = [];
                    logsByTask[code] = list;
                }

                var level = Enum.TryParse<ExecutionLogLevelDto>(r.GetString(2), out var lv) ? lv : ExecutionLogLevelDto.Info;
                list.Add(new ExecutionLogDto(r.GetString(1), level, r.GetString(3)));
            }
        }

        // Artifacts map
        var artifactsByTask = new Dictionary<string, List<TaskArtifactDto>>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT task_code, kind, title, summary, preview FROM task_artifacts ORDER BY id ASC";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var code = r.GetString(0);
                if (!artifactsByTask.TryGetValue(code, out var list))
                {
                    list = [];
                    artifactsByTask[code] = list;
                }

                var kind = Enum.TryParse<ArtifactKindDto>(r.GetString(1), out var kd) ? kd : ArtifactKindDto.Report;
                list.Add(new TaskArtifactDto(kind, r.GetString(2), r.GetString(3), r.GetString(4)));
            }
        }

        // Comments map
        var commentsByTask = new Dictionary<string, List<TaskCommentDto>>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT task_code, is_human, author, time_label, body FROM task_comments ORDER BY id ASC";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var code = r.GetString(0);
                if (!commentsByTask.TryGetValue(code, out var list))
                {
                    list = [];
                    commentsByTask[code] = list;
                }

                list.Add(new TaskCommentDto(r.GetInt32(1) != 0, r.GetString(2), r.GetString(3), r.GetString(4)));
            }
        }

        // Raw tasks first so we know statuses for ActiveBlockerCodes & ActiveTaskCode
        var rawTasks = new List<(
            string Code, string Title, string Description, string Area, BoardTaskStatusDto Status,
            TaskPriorityDto Priority, int EstMin, int Progress, string? AgentId, int? LeaseSec,
            long Fencing, bool Hitl, ApprovalStatusDto Approval, int Tokens, decimal CostUsd,
            int PStart, int PEnd, int? AStart, int? AEnd)>();

        var statusByCode = new Dictionary<string, BoardTaskStatusDto>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT code, title, description, area, status, priority, estimated_minutes,
                       progress, assigned_agent_id, lease_expires_utc, fencing_token,
                       requires_hitl, approval_status, tokens, cost_usd,
                       planned_start_min, planned_end_min, actual_start_min, actual_end_min
                FROM tasks
                ORDER BY sort_order ASC, code ASC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var code = r.GetString(0);
                var status = Enum.TryParse<BoardTaskStatusDto>(r.GetString(4), out var st) ? st : BoardTaskStatusDto.Backlog;
                var priority = Enum.TryParse<TaskPriorityDto>(r.GetString(5), out var pr) ? pr : TaskPriorityDto.Medium;
                var approval = Enum.TryParse<ApprovalStatusDto>(r.GetString(12), out var ap) ? ap : ApprovalStatusDto.None;
                int? leaseSec = null;
                if (!r.IsDBNull(9) && DateTimeOffset.TryParse(r.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var leaseExp))
                {
                    var rem = (int)Math.Ceiling((leaseExp - nowUtc).TotalSeconds);
                    if (rem > 0) leaseSec = rem;
                }

                statusByCode[code] = status;
                rawTasks.Add((
                    code,
                    r.GetString(1),
                    r.GetString(2),
                    r.GetString(3),
                    status,
                    priority,
                    r.GetInt32(6),
                    r.GetInt32(7),
                    r.IsDBNull(8) ? null : r.GetString(8),
                    leaseSec,
                    r.GetInt64(10),
                    r.GetInt32(11) != 0,
                    approval,
                    r.GetInt32(13),
                    Math.Round(Convert.ToDecimal(r.GetDouble(14)), 4),
                    r.GetInt32(15),
                    r.GetInt32(16),
                    r.IsDBNull(17) ? null : r.GetInt32(17),
                    r.IsDBNull(18) ? null : r.GetInt32(18)));
            }
        }

        var taskDtos = new List<BoardTaskDto>(rawTasks.Count);
        foreach (var t in rawTasks)
        {
            var deps = depsBySuccessor.TryGetValue(t.Code, out var dl) ? dl.ToArray() : [];
            var blockers = deps
                .Where(d => statusByCode.TryGetValue(d, out var ds) && ds != BoardTaskStatusDto.Done)
                .ToArray();

            taskDtos.Add(new BoardTaskDto(
                t.Code,
                t.Title,
                t.Description,
                t.Area,
                t.Status,
                t.Priority,
                t.EstMin,
                t.Progress,
                t.AgentId,
                t.LeaseSec,
                t.Fencing,
                t.Hitl,
                t.Approval,
                t.Tokens,
                t.CostUsd,
                t.PStart,
                t.PEnd,
                t.AStart,
                t.AEnd,
                deps,
                blockers,
                logsByTask.TryGetValue(t.Code, out var lg) ? lg.ToArray() : [],
                artifactsByTask.TryGetValue(t.Code, out var ar) ? ar.ToArray() : [],
                commentsByTask.TryGetValue(t.Code, out var cm) ? cm.ToArray() : []));
        }

        // Agents
        var agentDtos = new List<AgentDto>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id, name, role, model, accent_hex, capabilities_json, status,
                       last_heartbeat_utc, tasks_done, avg_cycle_minutes, approval_rate
                FROM agents
                ORDER BY name ASC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetString(0);
                var status = Enum.TryParse<AgentPresenceStatusDto>(r.GetString(6), out var st) ? st : AgentPresenceStatusDto.Online;
                var caps = JsonSerializer.Deserialize<string[]>(r.GetString(5)) ?? [];
                var hbAge = 0;
                if (DateTimeOffset.TryParse(r.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var hbTime))
                {
                    hbAge = Math.Max(0, (int)Math.Floor((nowUtc - hbTime).TotalSeconds));
                }

                var activeTask = taskDtos.FirstOrDefault(t =>
                    string.Equals(t.AssignedAgentId, id, StringComparison.OrdinalIgnoreCase) &&
                    t.Status is BoardTaskStatusDto.InProgress or BoardTaskStatusDto.InReview);

                agentDtos.Add(new AgentDto(
                    id,
                    r.GetString(1),
                    r.GetString(2),
                    r.GetString(3),
                    r.GetString(4),
                    caps,
                    status,
                    activeTask?.Code,
                    hbAge,
                    r.GetInt32(8),
                    r.GetInt32(9),
                    r.GetInt32(10)));
            }
        }

        return new BoardSnapshotDto(
            agentDtos.ToArray(),
            taskDtos.ToArray(),
            DateTime.Now.ToString("HH:mm"),
            nowUtc);
    }

    private sealed record TaskHeaderRow(
        string Code,
        string Status,
        string? AssignedAgentId,
        DateTimeOffset? LeaseExpiresUtc,
        long FencingToken,
        int Progress,
        bool RequiresHitl);

    private static TaskHeaderRow? ReadTaskHeader(SqliteConnection conn, SqliteTransaction tx, string code)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT code, status, assigned_agent_id, lease_expires_utc, fencing_token, progress, requires_hitl
            FROM tasks WHERE code = $code
            """;
        cmd.Parameters.AddWithValue("$code", code);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        DateTimeOffset? lease = null;
        if (!r.IsDBNull(3) && DateTimeOffset.TryParse(r.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
        {
            lease = dt;
        }

        return new TaskHeaderRow(
            r.GetString(0),
            r.GetString(1),
            r.IsDBNull(2) ? null : r.GetString(2),
            lease,
            r.GetInt64(4),
            r.GetInt32(5),
            r.GetInt32(6) != 0);
    }

    private static bool TaskExists(SqliteConnection conn, SqliteTransaction tx, string code) =>
        ExecuteScalarInt(conn, tx, "SELECT COUNT(1) FROM tasks WHERE code = $code", ("$code", code)) > 0;

    private static string? GetTaskStatus(SqliteConnection conn, SqliteTransaction tx, string code)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT status FROM tasks WHERE code = $code";
        cmd.Parameters.AddWithValue("$code", code);
        return cmd.ExecuteScalar() as string;
    }

    private static string? GetAgentName(SqliteConnection conn, SqliteTransaction tx, string agentId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT name FROM agents WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", agentId);
        return cmd.ExecuteScalar() as string;
    }

    private static string? FindFirstOnlineAgentId(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id FROM agents WHERE status = 'Online' ORDER BY name ASC LIMIT 1";
        return cmd.ExecuteScalar() as string;
    }

    private static void TouchAgentHeartbeat(SqliteConnection conn, SqliteTransaction tx, string agentId, DateTimeOffset nowUtc)
    {
        ExecuteNonQuery(conn, tx, """
            UPDATE agents
            SET last_heartbeat_utc = $now,
                status = CASE WHEN status = 'Offline' THEN 'Online' ELSE status END
            WHERE id = $id
            """,
            ("$now", nowUtc.ToString("O")),
            ("$id", agentId));
    }

    private static List<string> GetUnfinishedBlockers(SqliteConnection conn, SqliteTransaction tx, string successorCode)
    {
        var list = new List<string>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT d.predecessor_code
            FROM task_dependencies d
            JOIN tasks t ON t.code = d.predecessor_code
            WHERE d.successor_code = $succ AND t.status != 'Done'
            ORDER BY d.predecessor_code
            """;
        cmd.Parameters.AddWithValue("$succ", successorCode);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private static List<string> GetDirectDependents(SqliteConnection conn, SqliteTransaction tx, string predecessorCode)
    {
        var list = new List<string>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT successor_code FROM task_dependencies WHERE predecessor_code = $pred";
        cmd.Parameters.AddWithValue("$pred", predecessorCode);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private static bool CreatesCycle(SqliteConnection conn, SqliteTransaction tx, string pred, string succ)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        stack.Push(succ);

        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (string.Equals(cur, pred, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!visited.Add(cur)) continue;

            foreach (var next in GetDirectDependents(conn, tx, cur))
            {
                stack.Push(next);
            }
        }

        return false;
    }

    private static List<string> UnblockDependents(SqliteConnection conn, SqliteTransaction tx, string completedCode)
    {
        var unlocked = new List<string>();
        foreach (var dep in GetDirectDependents(conn, tx, completedCode))
        {
            if (TryAutoUnblockTask(conn, tx, dep, $"predecessor {completedCode} concluído"))
            {
                unlocked.Add(dep);
            }
        }

        return unlocked;
    }

    private static bool TryAutoUnblockTask(SqliteConnection conn, SqliteTransaction tx, string taskCode, string reason)
    {
        var status = GetTaskStatus(conn, tx, taskCode);
        if (!string.Equals(status, nameof(BoardTaskStatusDto.Blocked), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (GetUnfinishedBlockers(conn, tx, taskCode).Count > 0)
        {
            return false;
        }

        ExecuteNonQuery(conn, tx, "UPDATE tasks SET status = 'Ready' WHERE code = $code", ("$code", taskCode));
        InsertLog(conn, tx, taskCode, ExecutionLogLevelDto.Milestone,
            $"Auto-unblock disparado ({reason}). Status: Blocked → Ready.");
        return true;
    }

    private static void RefreshAgentStatusesLocked(SqliteConnection conn, SqliteTransaction tx)
    {
        var agentIds = new List<(string Id, string Status)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT id, status FROM agents";
            using var r = cmd.ExecuteReader();
            while (r.Read()) agentIds.Add((r.GetString(0), r.GetString(1)));
        }

        foreach (var (id, currentStatus) in agentIds)
        {
            var hasWorking = ExecuteScalarInt(conn, tx,
                "SELECT COUNT(1) FROM tasks WHERE assigned_agent_id = $id AND status = 'InProgress'",
                ("$id", id)) > 0;
            var hasReviewing = ExecuteScalarInt(conn, tx,
                "SELECT COUNT(1) FROM tasks WHERE assigned_agent_id = $id AND status = 'InReview'",
                ("$id", id)) > 0;

            string next;
            if (hasWorking) next = nameof(AgentPresenceStatusDto.Working);
            else if (hasReviewing) next = nameof(AgentPresenceStatusDto.WaitingApproval);
            else if (string.Equals(currentStatus, nameof(AgentPresenceStatusDto.Offline), StringComparison.OrdinalIgnoreCase)) next = nameof(AgentPresenceStatusDto.Offline);
            else next = nameof(AgentPresenceStatusDto.Online);

            if (!string.Equals(next, currentStatus, StringComparison.OrdinalIgnoreCase))
            {
                ExecuteNonQuery(conn, tx, "UPDATE agents SET status = $st WHERE id = $id", ("$st", next), ("$id", id));
            }
        }
    }

    private static bool ReorderColumn(SqliteConnection conn, SqliteTransaction tx, string movedCode, BoardTaskStatusDto columnStatus, int targetIndex)
    {
        var codes = new List<string>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT code FROM tasks WHERE status = $st ORDER BY sort_order ASC, code ASC";
            cmd.Parameters.AddWithValue("$st", columnStatus.ToString());
            using var r = cmd.ExecuteReader();
            while (r.Read()) codes.Add(r.GetString(0));
        }

        var oldIndex = codes.FindIndex(c => string.Equals(c, movedCode, StringComparison.OrdinalIgnoreCase));
        if (oldIndex < 0) return false;

        codes.RemoveAt(oldIndex);
        var clamped = Math.Clamp(targetIndex, 0, codes.Count);
        codes.Insert(clamped, movedCode);

        if (oldIndex == clamped) return false;

        for (var i = 0; i < codes.Count; i++)
        {
            ExecuteNonQuery(conn, tx, "UPDATE tasks SET sort_order = $ord WHERE code = $code",
                ("$ord", i + 1),
                ("$code", codes[i]));
        }

        return true;
    }

    private static int GetAndIncrementNextTaskNumber(SqliteConnection conn, SqliteTransaction tx)
    {
        using var readCmd = conn.CreateCommand();
        readCmd.Transaction = tx;
        readCmd.CommandText = "SELECT value FROM meta WHERE key = 'next_task_number'";
        var raw = readCmd.ExecuteScalar() as string;
        var current = int.TryParse(raw, out var n) ? n : 1;

        ExecuteNonQuery(conn, tx,
            "INSERT INTO meta (key, value) VALUES ('next_task_number', $next) ON CONFLICT(key) DO UPDATE SET value = $next",
            ("$next", (current + 1).ToString(CultureInfo.InvariantCulture)));
        return current;
    }

    private static void InsertLog(SqliteConnection conn, SqliteTransaction tx, string taskCode, ExecutionLogLevelDto level, string message)
    {
        ExecuteNonQuery(conn, tx, """
            INSERT INTO execution_logs (task_code, time_label, level, message, created_utc)
            VALUES ($code, $time, $level, $msg, $now)
            """,
            ("$code", taskCode),
            ("$time", DateTime.Now.ToString("HH:mm")),
            ("$level", level.ToString()),
            ("$msg", message),
            ("$now", DateTimeOffset.UtcNow.ToString("O")));
    }

    private static int ExecuteNonQuery(SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        return cmd.ExecuteNonQuery();
    }

    private static int ExecuteScalarInt(SqliteConnection conn, SqliteTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? 0 : Convert.ToInt32(result);
    }

    private static int CurrentLocalMinutes()
    {
        var now = DateTime.Now;
        return now.Hour * 60 + now.Minute;
    }

    private static string FormatMinutes(int totalMin) =>
        $"{(totalMin / 60) % 24:00}:{totalMin % 60:00}";

    private static BoardOperationResponseDto Ok(
        string title,
        string detail,
        ToastToneDto tone,
        BoardSnapshotDto snapshot,
        string? taskCode = null,
        long? fencingToken = null) =>
        new(true, new BoardToastDto(title, detail, tone), snapshot, taskCode, fencingToken);

    private static BoardOperationResponseDto Fail(string title, string detail) =>
        new(false, new BoardToastDto(title, detail, ToastToneDto.Error));
}
