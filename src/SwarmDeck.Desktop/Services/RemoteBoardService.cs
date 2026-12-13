using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia.Threading;
using Microsoft.AspNetCore.SignalR.Client;
using SwarmDeck.Contracts;
using SwarmDeck.Desktop.Models;

namespace SwarmDeck.Desktop.Services;

public sealed class RemoteBoardService : IBoardService, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private HttpClient _http;
    private HubConnection? _hub;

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
    public string ServerUrl { get; private set; }
    public string? ApiKey { get; private set; }
    public string McpEndpointUrl => $"{ServerUrl.TrimEnd('/')}/mcp";
    public bool IsConnected { get; private set; }
    public string ConnectionStatusText { get; private set; } = "Conectando...";

    public event Action? BoardChanged;
    public event Action? ConnectionStateChanged;
    public event Action<ToastMessage>? NotificationReceived;

    public RemoteBoardService(string? serverUrl = null, string? apiKey = null)
    {
        ServerUrl = ClientSettingsStore.NormalizeUrl(
            serverUrl ?? Environment.GetEnvironmentVariable("SWARMDECK_SERVER_URL") ?? "http://127.0.0.1:47821");
        ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        _http = BuildHttpClient(ServerUrl, ApiKey);
    }

    public async Task ConnectAsync()
    {
        SetConnectionState(false, "Conectando...");

        try
        {
            await RefreshSnapshotOverHttpAsync();

            var capturedKey = ApiKey;
            _hub = new HubConnectionBuilder()
                .WithUrl($"{ServerUrl}{BoardHubEvents.HubRoute}", options =>
                {
                    if (!string.IsNullOrWhiteSpace(capturedKey))
                    {
                        options.AccessTokenProvider = () => Task.FromResult<string?>(capturedKey);
                        options.Headers["Authorization"] = $"Bearer {capturedKey}";
                    }
                })
                .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)])
                .Build();

            _hub.On<BoardSnapshotDto>(BoardHubEvents.BoardUpdated, snapshot =>
            {
                Dispatcher.UIThread.Post(() => ApplySnapshotOnUiThread(snapshot));
            });

            _hub.Reconnecting += _ =>
            {
                Dispatcher.UIThread.Post(() => SetConnectionState(false, "Reconectando..."));
                return Task.CompletedTask;
            };

            _hub.Reconnected += async _ =>
            {
                try
                {
                    await RefreshSnapshotOverHttpAsync();
                    Dispatcher.UIThread.Post(() =>
                    {
                        SetConnectionState(true, "Conectado · SignalR");
                        NotificationReceived?.Invoke(new ToastMessage("Reconectado ao SwarmDeck.Server", McpEndpointUrl, ToastTone.Success));
                    });
                }
                catch
                {
                    Dispatcher.UIThread.Post(() => SetConnectionState(false, "Falha ao sincronizar"));
                }
            };

            _hub.Closed += _ =>
            {
                Dispatcher.UIThread.Post(() => SetConnectionState(false, "Desconectado"));
                return Task.CompletedTask;
            };

            await _hub.StartAsync();
            Dispatcher.UIThread.Post(() => SetConnectionState(true, "Conectado · SignalR"));
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            Dispatcher.UIThread.Post(() =>
            {
                SetConnectionState(false, "Auth recusada (401)");
                NotificationReceived?.Invoke(new ToastMessage(
                    "Autenticação recusada (401)",
                    "Configure a API Key (SWARMDECK_API_KEY) clicando em ⚙ Config na sidebar.",
                    ToastTone.Error));
            });
        }
        catch
        {
            Dispatcher.UIThread.Post(() =>
            {
                SetConnectionState(false, "Servidor offline");
                NotificationReceived?.Invoke(new ToastMessage(
                    "SwarmDeck.Server inacessível",
                    $"Não foi possível conectar em {ServerUrl}. Clique em ⚙ Config para ajustar a URL.",
                    ToastTone.Warning));
            });
        }
    }

    public async Task ReconnectAsync(string? serverUrl = null, string? apiKey = null)
    {
        if (_hub is not null)
        {
            try { await _hub.DisposeAsync(); } catch { /* ignore */ }
            _hub = null;
        }

        if (serverUrl is not null)
        {
            ServerUrl = ClientSettingsStore.NormalizeUrl(serverUrl);
            ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
            var oldHttp = _http;
            _http = BuildHttpClient(ServerUrl, ApiKey);
            oldHttp.Dispose();
        }

        await ConnectAsync();
    }

    public async Task<ServerProbeResult> ProbeServerAsync(string serverUrl, string? apiKey)
    {
        var normalized = ClientSettingsStore.NormalizeUrl(serverUrl);
        var trimmedKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();

        try
        {
            using var probeClient = BuildHttpClient(normalized, trimmedKey, timeoutSeconds: 6);
            var healthResp = await probeClient.GetAsync("health");
            if (!healthResp.IsSuccessStatusCode)
            {
                return new ServerProbeResult(false, false, false, $"Servidor respondeu HTTP {(int)healthResp.StatusCode} em /health.");
            }

            var authRequired = false;
            try
            {
                using var doc = JsonDocument.Parse(await healthResp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("authRequired", out var authProp))
                {
                    authRequired = authProp.GetBoolean();
                }
            }
            catch { /* ignore non-JSON health */ }

            var boardResp = await probeClient.GetAsync("api/v1/board");
            if (boardResp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new ServerProbeResult(true, false, true, "Servidor acessível, mas recusou a API Key (401 Unauthorized).");
            }

            if (!boardResp.IsSuccessStatusCode)
            {
                return new ServerProbeResult(true, false, authRequired, $"Erro HTTP {(int)boardResp.StatusCode} em /api/v1/board.");
            }

            var authNote = authRequired ? "API Key validada" : "sem autenticação exigida";
            return new ServerProbeResult(true, true, authRequired, $"Conectado com sucesso ({authNote}).");
        }
        catch (Exception ex)
        {
            return new ServerProbeResult(false, false, false, $"Inacessível: {ex.Message}");
        }
    }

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

    public IReadOnlyList<DependencyChipItem> GetSuccessorChips(BoardTaskItem task) =>
        GetDependents(task.Code)
            .Select(d => new DependencyChipItem(d.Code, d.Status, d.Status == BoardTaskStatus.Done))
            .ToList();

    public IReadOnlySet<string> ComputeCriticalPath()
    {
        var taskByCode = Tasks.ToDictionary(t => t.Code, StringComparer.OrdinalIgnoreCase);
        var memoCost = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var bestPred = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int LongestEndingAt(string code)
        {
            if (memoCost.TryGetValue(code, out var cached)) return cached;
            if (!taskByCode.TryGetValue(code, out var task) || !visiting.Add(code)) return 0;

            var duration = Math.Max(15, task.PlannedEndMinutes - task.PlannedStartMinutes);
            var maxPredCost = 0;
            string? chosenPred = null;

            foreach (var depCode in task.DependsOnCodes)
            {
                if (!taskByCode.ContainsKey(depCode)) continue;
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
            if (task.Status == BoardTaskStatus.Backlog) continue;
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

    public MoveValidationResult ValidateMove(string taskCode, BoardTaskStatus targetStatus)
    {
        var task = FindTask(taskCode);
        if (task is null) return new MoveValidationResult(false, "Tarefa não encontrada");
        if (task.Status == targetStatus) return new MoveValidationResult(true, $"Reordenar em {task.StatusLabel}");

        if (task.ActiveBlockerCodes.Count > 0 &&
            targetStatus is BoardTaskStatus.Ready or BoardTaskStatus.InProgress or BoardTaskStatus.InReview or BoardTaskStatus.Done)
        {
            return new MoveValidationResult(false, $"🔒 Bloqueada por {string.Join(", ", task.ActiveBlockerCodes)}");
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

    public OperationResult RegisterAgent(RegisterAgentRequest request) =>
        FirePost("api/v1/agents/register", new RegisterAgentPayload(request.Id, request.Name, request.Role, request.Model, request.Capabilities));

    public OperationResult CreateTask(CreateTaskRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            return new OperationResult(false, new ToastMessage("Título obrigatório", "Informe um título para criar a tarefa.", ToastTone.Error));
        }

        return FirePost("api/v1/tasks", new CreateTaskPayload(
            request.Title,
            request.Description,
            request.Area,
            (TaskPriorityDto)request.Priority,
            request.EstimatedMinutes,
            request.RequiresHitl,
            request.StartInReady,
            request.DependsOnCodes.ToArray()));
    }

    public OperationResult DeleteTask(string taskCode) =>
        FireDelete($"api/v1/tasks/{Uri.EscapeDataString(taskCode)}");

    public OperationResult RescheduleTask(string taskCode, int plannedStartMinutes, int plannedEndMinutes) =>
        FirePost($"api/v1/tasks/{Uri.EscapeDataString(taskCode)}/reschedule", new RescheduleTaskPayload(plannedStartMinutes, plannedEndMinutes));

    public OperationResult MoveTaskToStatus(string taskCode, BoardTaskStatus targetStatus, int? targetIndexInColumn = null) =>
        FirePost($"api/v1/tasks/{Uri.EscapeDataString(taskCode)}/move", new MoveTaskPayload((BoardTaskStatusDto)targetStatus, targetIndexInColumn));

    public OperationResult ClaimTask(string taskCode, string agentId) =>
        FirePost($"api/v1/tasks/{Uri.EscapeDataString(taskCode)}/claim", new ClaimTaskPayload(agentId));

    public OperationResult ForceUnlock(string taskCode) =>
        FirePost($"api/v1/tasks/{Uri.EscapeDataString(taskCode)}/release", new ReleaseTaskPayload(null, "Force Unlock humano"));

    public OperationResult ApproveHitl(string taskCode) =>
        FirePost($"api/v1/tasks/{Uri.EscapeDataString(taskCode)}/hitl/approve", new { });

    public OperationResult RequestHitlChanges(string taskCode, string? feedback) =>
        FirePost($"api/v1/tasks/{Uri.EscapeDataString(taskCode)}/hitl/changes", new RequestChangesPayload(feedback));

    public OperationResult ToggleQueueReadiness(string taskCode)
    {
        var task = FindTask(taskCode);
        if (task is null) return new OperationResult(false, new ToastMessage("Tarefa não encontrada", taskCode, ToastTone.Error));
        var next = task.Status == BoardTaskStatus.Backlog ? BoardTaskStatus.Ready : BoardTaskStatus.Backlog;
        return MoveTaskToStatus(taskCode, next);
    }

    public OperationResult PostHumanComment(string taskCode, string comment)
    {
        if (string.IsNullOrWhiteSpace(comment))
        {
            return new OperationResult(false, new ToastMessage("Comentário vazio", "Digite uma instrução antes de enviar.", ToastTone.Warning));
        }

        return FirePost($"api/v1/tasks/{Uri.EscapeDataString(taskCode)}/comments", new PostCommentPayload(true, "Você", comment));
    }

    // ============================================================
    // HTTP DISPATCH & LIVE SNAPSHOT RECONCILIATION
    // ============================================================
    private static HttpClient BuildHttpClient(string baseUrl, string? apiKey, int timeoutSeconds = 10)
    {
        var client = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }

        return client;
    }

    private OperationResult FirePost<TPayload>(string relativeUrl, TPayload payload)
    {
        if (!IsConnected)
        {
            return OfflineResult();
        }

        var client = _http;
        _ = Task.Run(async () =>
        {
            try
            {
                var response = await client.PostAsJsonAsync(relativeUrl, payload, JsonOpts);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    Dispatcher.UIThread.Post(() =>
                        NotificationReceived?.Invoke(new ToastMessage("Não autorizado (401)", "Verifique a API Key em ⚙ Config.", ToastTone.Error)));
                    return;
                }

                var body = await response.Content.ReadFromJsonAsync<BoardOperationResponseDto>(JsonOpts);
                HandleServerOperationResponse(body);
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                    NotificationReceived?.Invoke(new ToastMessage("Erro de comunicação", ex.Message, ToastTone.Error)));
            }
        });

        return new OperationResult(true, new ToastMessage(string.Empty, string.Empty, ToastTone.Primary));
    }

    private OperationResult FireDelete(string relativeUrl)
    {
        if (!IsConnected)
        {
            return OfflineResult();
        }

        var client = _http;
        _ = Task.Run(async () =>
        {
            try
            {
                var response = await client.DeleteAsync(relativeUrl);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    Dispatcher.UIThread.Post(() =>
                        NotificationReceived?.Invoke(new ToastMessage("Não autorizado (401)", "Verifique a API Key em ⚙ Config.", ToastTone.Error)));
                    return;
                }

                var body = await response.Content.ReadFromJsonAsync<BoardOperationResponseDto>(JsonOpts);
                HandleServerOperationResponse(body);
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                    NotificationReceived?.Invoke(new ToastMessage("Erro de comunicação", ex.Message, ToastTone.Error)));
            }
        });

        return new OperationResult(true, new ToastMessage(string.Empty, string.Empty, ToastTone.Primary));
    }

    private OperationResult OfflineResult() =>
        new(false, new ToastMessage("Servidor desconectado", $"Verifique {ServerUrl} em ⚙ Config na sidebar.", ToastTone.Error));

    private void HandleServerOperationResponse(BoardOperationResponseDto? body)
    {
        if (body is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (body.Snapshot is not null)
            {
                ApplySnapshotOnUiThread(body.Snapshot);
            }

            if (!string.IsNullOrWhiteSpace(body.Toast.Title) && body.Toast.Detail != "Já está nesta posição.")
            {
                NotificationReceived?.Invoke(new ToastMessage(body.Toast.Title, body.Toast.Detail, (ToastTone)body.Toast.Tone));
            }
        });
    }

    private async Task RefreshSnapshotOverHttpAsync()
    {
        var resp = await _http.GetAsync("api/v1/board");
        resp.EnsureSuccessStatusCode();
        var snapshot = await resp.Content.ReadFromJsonAsync<BoardSnapshotDto>(JsonOpts);
        if (snapshot is not null)
        {
            Dispatcher.UIThread.Post(() => ApplySnapshotOnUiThread(snapshot));
        }
    }

    private void ApplySnapshotOnUiThread(BoardSnapshotDto snapshot)
    {
        var agentById = new Dictionary<string, AgentItem>(StringComparer.OrdinalIgnoreCase);
        var incomingAgentIds = snapshot.Agents.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var i = Agents.Count - 1; i >= 0; i--)
        {
            if (!incomingAgentIds.Contains(Agents[i].Id))
            {
                Agents.RemoveAt(i);
            }
        }

        foreach (var dto in snapshot.Agents)
        {
            var existing = Agents.FirstOrDefault(a => string.Equals(a.Id, dto.Id, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                existing = new AgentItem(
                    dto.Id,
                    dto.Name,
                    dto.Role,
                    dto.Model,
                    dto.AccentHex,
                    dto.Capabilities,
                    (AgentPresenceStatus)dto.Status,
                    dto.HeartbeatSeconds,
                    dto.TasksDone,
                    dto.AvgCycleMinutes,
                    dto.ApprovalRate)
                {
                    ActiveTaskCode = dto.ActiveTaskCode
                };
                Agents.Add(existing);
            }
            else
            {
                existing.Status = (AgentPresenceStatus)dto.Status;
                existing.ActiveTaskCode = dto.ActiveTaskCode;
                existing.HeartbeatSeconds = dto.HeartbeatSeconds;
                existing.TasksDone = dto.TasksDone;
                existing.AvgCycleMinutes = dto.AvgCycleMinutes;
                existing.ApprovalRate = dto.ApprovalRate;
            }

            agentById[existing.Id] = existing;
        }

        var existingByCode = Tasks.ToDictionary(t => t.Code, StringComparer.OrdinalIgnoreCase);
        var orderedTasks = new List<BoardTaskItem>(snapshot.Tasks.Length);

        foreach (var dto in snapshot.Tasks)
        {
            if (!existingByCode.TryGetValue(dto.Code, out var item))
            {
                item = new BoardTaskItem(
                    dto.Code,
                    dto.Title,
                    dto.Description,
                    dto.Area,
                    (BoardTaskStatus)dto.Status,
                    (TaskPriority)dto.Priority,
                    dto.EstimatedMinutes);
            }
            else
            {
                item.Title = dto.Title;
                item.Description = dto.Description;
                item.Area = dto.Area;
                item.Status = (BoardTaskStatus)dto.Status;
                item.Priority = (TaskPriority)dto.Priority;
                item.EstimatedMinutes = dto.EstimatedMinutes;
            }

            item.Progress = dto.Progress;
            item.AssignedAgent = dto.AssignedAgentId is not null && agentById.TryGetValue(dto.AssignedAgentId, out var ag) ? ag : null;
            item.LeaseSeconds = dto.LeaseSeconds;
            item.FencingToken = dto.FencingToken;
            item.RequiresHitl = dto.RequiresHitl;
            item.ApprovalStatus = (ApprovalStatus)dto.ApprovalStatus;
            item.Tokens = dto.Tokens;
            item.CostUsd = dto.CostUsd;
            item.PlannedStartMinutes = dto.PlannedStartMinutes;
            item.PlannedEndMinutes = dto.PlannedEndMinutes;
            item.ActualStartMinutes = dto.ActualStartMinutes;
            item.ActualEndMinutes = dto.ActualEndMinutes;

            SyncCollection(item.DependsOnCodes, dto.DependsOnCodes);
            SyncCollection(item.ActiveBlockerCodes, dto.ActiveBlockerCodes);
            SyncCollection(item.Logs, dto.Logs.Select(l => new ExecutionLogItem(l.Time, (ExecutionLogLevel)l.Level, l.Message)));
            SyncCollection(item.Artifacts, dto.Artifacts.Select(a => new TaskArtifactItem((ArtifactKind)a.Kind, a.Title, a.Summary, a.Preview)));
            SyncCollection(item.Comments, dto.Comments.Select(c => new TaskCommentItem(c.IsHuman, c.Author, c.Time, c.Body)));

            orderedTasks.Add(item);
        }

        Tasks.Clear();
        foreach (var task in orderedTasks)
        {
            Tasks.Add(task);
        }

        BoardChanged?.Invoke();
    }

    private static void SyncCollection<T>(ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();
        foreach (var item in source)
        {
            target.Add(item);
        }
    }

    private void SetConnectionState(bool connected, string text)
    {
        IsConnected = connected;
        ConnectionStatusText = text;
        ConnectionStateChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (_hub is not null)
        {
            await _hub.DisposeAsync();
        }

        _http.Dispose();
    }
}
