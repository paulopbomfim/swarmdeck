using Microsoft.AspNetCore.HttpOverrides;
using SwarmDeck.Contracts;
using SwarmDeck.Server.Endpoints;
using SwarmDeck.Server.Hubs;
using SwarmDeck.Server.Mcp;
using SwarmDeck.Server.Security;
using SwarmDeck.Server.Services;
using SwarmDeck.Server.Storage;

var builder = WebApplication.CreateBuilder(args);

var configuredUrl = Environment.GetEnvironmentVariable("SWARMDECK_URL")
                    ?? builder.Configuration["SwarmDeck:Url"]
                    ?? "http://0.0.0.0:47821";

if (!args.Any(a => a.StartsWith("--urls", StringComparison.OrdinalIgnoreCase)) &&
    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls(configuredUrl);
}

var apiKey = Environment.GetEnvironmentVariable("SWARMDECK_API_KEY")
             ?? builder.Configuration["SwarmDeck:ApiKey"];
var authOptions = new ApiKeyAuthOptions { ApiKey = apiKey };

// Support running behind Nginx / Caddy / Traefik / Cloudflare Tunnel / Tailscale Serve
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// Core persistence & real-time services
builder.Services.AddSingleton(authOptions);
builder.Services.AddSingleton(_ => new SqliteBoardStore());
builder.Services.AddSingleton<BoardEventBroadcaster>();
builder.Services.AddHostedService<LeaseReaperService>();

// SignalR for real-time Avalonia Desktop updates over LAN / WAN
builder.Services.AddSignalR(options =>
{
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(45);
});

// CORS for remote clients / MCP Inspector
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy => policy
        .AllowAnyOrigin()
        .AllowAnyHeader()
        .AllowAnyMethod());
});

// Official C# MCP Server (Streamable HTTP at /mcp)
builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new()
        {
            Name = "SwarmDeck",
            Version = "1.0.0"
        };
    })
    .WithHttpTransport()
    .WithTools<SwarmDeckMcpTools>()
    .WithResources<SwarmDeckMcpResources>();

var app = builder.Build();

app.UseForwardedHeaders();
app.UseCors();
app.UseMiddleware<ApiKeyAuthMiddleware>();

// Public health & capability endpoint (never exposes secrets or board data)
app.MapGet("/health", (SqliteBoardStore store, ApiKeyAuthOptions auth) => Results.Ok(new
{
    status = "ok",
    service = "SwarmDeck.Server",
    version = "1.0.0",
    authRequired = auth.IsEnabled,
    mcpEndpoint = "/mcp",
    signalrHub = BoardHubEvents.HubRoute,
    restApi = "/api/v1/board"
}));

// Map MCP, SignalR Hub, and REST API
app.MapMcp("/mcp");
app.MapHub<BoardHub>(BoardHubEvents.HubRoute);
app.MapBoardRestEndpoints();

var dbStore = app.Services.GetRequiredService<SqliteBoardStore>();
app.Logger.LogInformation("SwarmDeck.Server pronto em {Urls}", configuredUrl);
app.Logger.LogInformation("MCP Streamable HTTP: /mcp");
app.Logger.LogInformation("SignalR Hub:         {Hub}", BoardHubEvents.HubRoute);
app.Logger.LogInformation("SQLite WAL DB:       {DbPath}", dbStore.DatabasePath);
if (authOptions.IsEnabled)
{
    app.Logger.LogInformation("Autenticacao API Key: ATIVA (Authorization: Bearer / X-Api-Key)");
}
else
{
    app.Logger.LogWarning("Autenticacao API Key: DESATIVADA. Para exposicao remota, defina SWARMDECK_API_KEY.");
}

app.Run();
