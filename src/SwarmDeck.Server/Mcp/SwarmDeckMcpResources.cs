using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using SwarmDeck.Contracts;
using SwarmDeck.Server.Storage;

namespace SwarmDeck.Server.Mcp;

[McpServerResourceType]
public sealed class SwarmDeckMcpResources(SqliteBoardStore store)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    [McpServerResource(
        UriTemplate = "swarmdeck://board/overview",
        Name = "Board Overview",
        MimeType = "application/json")]
    [Description("Snapshot completo do board SwarmDeck incluindo agentes, tarefas, dependências DAG, logs, artefatos e métricas.")]
    public string GetBoardOverview() => JsonSerializer.Serialize(store.GetSnapshot(), JsonOpts);

    [McpServerResource(
        UriTemplate = "swarmdeck://agents/roster",
        Name = "Agents Roster",
        MimeType = "application/json")]
    [Description("Lista de todos os agentes conectados e seus status de presença ao vivo.")]
    public string GetAgentsRoster() => JsonSerializer.Serialize(store.GetSnapshot().Agents, JsonOpts);

    [McpServerResource(
        UriTemplate = "swarmdeck://tasks/ready",
        Name = "Ready Tasks Queue",
        MimeType = "application/json")]
    [Description("Fila de tarefas Ready sem bloqueios DAG disponíveis para claim atômico.")]
    public string GetReadyTasks()
    {
        var ready = store.GetSnapshot().Tasks
            .Where(t => t.Status == BoardTaskStatusDto.Ready && t.ActiveBlockerCodes.Length == 0)
            .ToArray();
        return JsonSerializer.Serialize(ready, JsonOpts);
    }

    [McpServerResource(
        UriTemplate = "swarmdeck://hitl/pending",
        Name = "Pending HITL Reviews",
        MimeType = "application/json")]
    [Description("Tarefas na coluna InReview aguardando decisão Human-in-the-Loop.")]
    public string GetPendingHitl()
    {
        var pending = store.GetSnapshot().Tasks
            .Where(t => t.Status == BoardTaskStatusDto.InReview && t.ApprovalStatus == ApprovalStatusDto.Pending)
            .ToArray();
        return JsonSerializer.Serialize(pending, JsonOpts);
    }
}
