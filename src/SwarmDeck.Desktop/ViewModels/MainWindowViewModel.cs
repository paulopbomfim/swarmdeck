using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwarmDeck.Desktop.Models;
using SwarmDeck.Desktop.Services;

namespace SwarmDeck.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly IBoardService _boardService;
    private readonly ClientSettings _clientSettings;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _toastTimer;

    public ObservableCollection<NavSectionItem> NavSections { get; }
    public ObservableCollection<AgentItem> Agents => _boardService.Agents;

    public KanbanViewModel Kanban { get; }
    public TimelineViewModel Timeline { get; }
    public MetricsViewModel Metrics { get; }
    public TaskInspectorViewModel Inspector { get; }

    [ObservableProperty]
    private NavSectionItem _selectedSection;

    [ObservableProperty]
    private bool _isDarkTheme = true;

    [ObservableProperty]
    private int _hitlPendingCount;

    [ObservableProperty]
    private string _hitlQueueBadge = "0 pendentes";

    [ObservableProperty]
    private string _hitlQueueSummary = "Nenhuma aprovação pendente no momento.";

    [ObservableProperty]
    private string _agentsOnlineBadge = "0 online";

    [ObservableProperty]
    private bool _hasConnectedAgents;

    [ObservableProperty]
    private bool _isServerConnected;

    [ObservableProperty]
    private string _connectionStatusText = "Conectando...";

    [ObservableProperty]
    private string _mcpEndpointUrl = "http://127.0.0.1:47821/mcp";

    // Remote Server Settings Modal
    [ObservableProperty]
    private bool _isServerSettingsOpen;

    [ObservableProperty]
    private string _editServerUrl = "http://127.0.0.1:47821";

    [ObservableProperty]
    private string _editApiKey = string.Empty;

    [ObservableProperty]
    private bool _isProbingServer;

    [ObservableProperty]
    private string _probeStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _isProbeSuccess;

    [ObservableProperty]
    private ToastMessage? _currentToast;

    public bool IsKanbanView => SelectedSection.Key == "kanban";
    public bool IsTimelineView => SelectedSection.Key == "timeline";
    public bool IsMetricsView => SelectedSection.Key == "metrics";
    public bool HasPendingHitl => HitlPendingCount > 0;
    public bool HasToast => CurrentToast is not null;
    public bool HasProbeMessage => !string.IsNullOrWhiteSpace(ProbeStatusMessage);
    public string EditMcpPreviewUrl => $"{ClientSettingsStore.NormalizeUrl(EditServerUrl)}/mcp";

    public string ThemeToggleLabel => IsDarkTheme ? "Modo Claro" : "Modo Escuro";
    public string ActiveModeLabel => IsServerConnected ? "Fluxo Contínuo · MCP Ativo" : "Fluxo Contínuo · Offline";

    public IBrush ConnectionDotBrush => IsServerConnected
        ? new SolidColorBrush(Color.Parse("#22C55E"))
        : new SolidColorBrush(Color.Parse("#EF4444"));

    public IBrush ProbeBorderBrush => IsProbeSuccess
        ? new SolidColorBrush(Color.Parse("#22C55E"))
        : new SolidColorBrush(Color.Parse("#EF4444"));

    public IBrush ToastBorderBrush => CurrentToast?.Tone switch
    {
        ToastTone.Success => new SolidColorBrush(Color.Parse("#22C55E")),
        ToastTone.Warning => new SolidColorBrush(Color.Parse("#F59E0B")),
        ToastTone.Error => new SolidColorBrush(Color.Parse("#EF4444")),
        _ => new SolidColorBrush(Color.Parse("#4F8CFF"))
    };

    public MainWindowViewModel() : this(ClientSettingsStore.Load())
    {
    }

    private MainWindowViewModel(ClientSettings settings)
        : this(new RemoteBoardService(settings.ServerUrl, settings.ApiKey), settings)
    {
    }

    public MainWindowViewModel(IBoardService boardService, ClientSettings? settings = null)
    {
        _boardService = boardService;
        _clientSettings = settings ?? ClientSettingsStore.Load();
        _isDarkTheme = _clientSettings.IsDarkTheme;
        _mcpEndpointUrl = _boardService.McpEndpointUrl;

        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = _isDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;
        }

        NavSections =
        [
            new NavSectionItem(
                "kanban",
                "Kanban Ao Vivo",
                _boardService.Tasks.Count.ToString(),
                "Kanban Operacional de Agentes",
                "Coordenação multi-agente com claim atômico, bloqueio automático por DAG, Drag & Drop e revisão HITL"),
            new NavSectionItem(
                "timeline",
                "Timeline / Gantt",
                "DAG",
                "Timeline / Gantt Interativa",
                "Paralelismo por agente, barras planejado vs. real, setas Bezier de dependência e Caminho Crítico"),
            new NavSectionItem(
                "metrics",
                "Métricas & Telemetria",
                "LIVE",
                "Métricas & Telemetria de Agentes",
                "Throughput, cycle time, consumo de tokens, custo USD por modelo/área e snapshot operacional")
        ];

        _selectedSection = NavSections[0];

        Inspector = new TaskInspectorViewModel(_boardService, ShowToast);
        Kanban = new KanbanViewModel(_boardService, (task, tab) => Inspector.Open(task, tab), ShowToast);
        Timeline = new TimelineViewModel(_boardService, (task, tab) => Inspector.Open(task, tab), ShowToast);
        Metrics = new MetricsViewModel(_boardService, (task, tab) => Inspector.Open(task, tab), ShowToast);

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _clockTimer.Tick += (_, _) =>
        {
            Timeline.RefreshClock();
            Metrics.RefreshClock();
        };
        _clockTimer.Start();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _toastTimer.Tick += (_, _) => DismissToast();

        _boardService.BoardChanged += RefreshShellStatus;
        _boardService.ConnectionStateChanged += RefreshConnectionStatus;
        _boardService.NotificationReceived += ShowToast;

        RefreshConnectionStatus();
        RefreshShellStatus();
        _ = _boardService.ConnectAsync();
    }

    partial void OnSelectedSectionChanged(NavSectionItem value)
    {
        OnPropertyChanged(nameof(IsKanbanView));
        OnPropertyChanged(nameof(IsTimelineView));
        OnPropertyChanged(nameof(IsMetricsView));
    }

    partial void OnIsDarkThemeChanged(bool value)
    {
        OnPropertyChanged(nameof(ThemeToggleLabel));
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = value ? ThemeVariant.Dark : ThemeVariant.Light;
        }

        _clientSettings.IsDarkTheme = value;
        ClientSettingsStore.Save(_clientSettings);
    }

    partial void OnIsServerConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(ActiveModeLabel));
        OnPropertyChanged(nameof(ConnectionDotBrush));
    }

    partial void OnEditServerUrlChanged(string value) => OnPropertyChanged(nameof(EditMcpPreviewUrl));
    partial void OnProbeStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasProbeMessage));
    partial void OnIsProbeSuccessChanged(bool value) => OnPropertyChanged(nameof(ProbeBorderBrush));
    partial void OnHitlPendingCountChanged(int value) => OnPropertyChanged(nameof(HasPendingHitl));

    partial void OnCurrentToastChanged(ToastMessage? value)
    {
        OnPropertyChanged(nameof(HasToast));
        OnPropertyChanged(nameof(ToastBorderBrush));
    }

    [RelayCommand]
    private void ToggleTheme() => IsDarkTheme = !IsDarkTheme;

    [RelayCommand]
    private async Task ReconnectServerAsync() => await _boardService.ReconnectAsync();

    [RelayCommand]
    private void OpenServerSettings()
    {
        EditServerUrl = _boardService.ServerUrl;
        EditApiKey = _boardService.ApiKey ?? string.Empty;
        ProbeStatusMessage = string.Empty;
        IsProbeSuccess = false;
        IsServerSettingsOpen = true;
    }

    [RelayCommand]
    private void CloseServerSettings() => IsServerSettingsOpen = false;

    [RelayCommand]
    private async Task TestServerConnectionAsync()
    {
        IsProbingServer = true;
        ProbeStatusMessage = "Testando conexão com o servidor...";
        IsProbeSuccess = true;

        try
        {
            var probe = await _boardService.ProbeServerAsync(EditServerUrl, EditApiKey);
            IsProbeSuccess = probe.Reachable && probe.Authenticated;
            ProbeStatusMessage = probe.Message;
        }
        finally
        {
            IsProbingServer = false;
        }
    }

    [RelayCommand]
    private async Task SaveServerSettingsAsync()
    {
        var normalizedUrl = ClientSettingsStore.NormalizeUrl(EditServerUrl);
        var cleanKey = string.IsNullOrWhiteSpace(EditApiKey) ? null : EditApiKey.Trim();

        _clientSettings.ServerUrl = normalizedUrl;
        _clientSettings.ApiKey = cleanKey;
        ClientSettingsStore.Save(_clientSettings);

        IsServerSettingsOpen = false;
        await _boardService.ReconnectAsync(normalizedUrl, cleanKey);
        McpEndpointUrl = _boardService.McpEndpointUrl;
    }

    public string BuildMcpClientConfigJson()
    {
        var url = IsServerSettingsOpen ? EditMcpPreviewUrl : McpEndpointUrl;
        var key = IsServerSettingsOpen
            ? (string.IsNullOrWhiteSpace(EditApiKey) ? null : EditApiKey.Trim())
            : _boardService.ApiKey;

        object serverDef = string.IsNullOrWhiteSpace(key)
            ? new { url }
            : new
            {
                url,
                headers = new Dictionary<string, string>
                {
                    ["Authorization"] = $"Bearer {key}"
                }
            };

        var root = new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["swarmdeck"] = serverDef
            }
        };

        return JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true });
    }

    public void NotifyMcpUrlCopied() =>
        ShowToast(new ToastMessage("URL MCP copiada", McpEndpointUrl, ToastTone.Success));

    public void NotifyMcpConfigCopied() =>
        ShowToast(new ToastMessage("Config JSON MCP copiada", "Pronta para colar no cliente MCP dos seus agentes.", ToastTone.Success));

    [RelayCommand]
    private void OpenPendingHitl()
    {
        var pending = _boardService.Tasks.FirstOrDefault(t => t.IsHitlPending);
        if (pending is not null)
        {
            SelectedSection = NavSections[0];
            Inspector.Open(pending, 3);
        }
    }

    [RelayCommand]
    private void FilterBySidebarAgent(string agentId)
    {
        if (SelectedSection.Key == "timeline")
        {
            Timeline.SelectAgentFilterCommand.Execute(agentId);
        }
        else
        {
            SelectedSection = NavSections[0];
            Kanban.SelectAgentFilterCommand.Execute(agentId);
        }
    }

    [RelayCommand]
    private void DismissToast()
    {
        _toastTimer.Stop();
        CurrentToast = null;
    }

    private void ShowToast(ToastMessage toast)
    {
        if (string.IsNullOrWhiteSpace(toast.Title))
        {
            return;
        }

        CurrentToast = toast;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void RefreshConnectionStatus()
    {
        IsServerConnected = _boardService.IsConnected;
        ConnectionStatusText = _boardService.ConnectionStatusText;
        McpEndpointUrl = _boardService.McpEndpointUrl;
    }

    private void RefreshShellStatus()
    {
        var onlineCount = Agents.Count(a => a.Status != AgentPresenceStatus.Offline);
        AgentsOnlineBadge = $"{onlineCount} online";
        HasConnectedAgents = Agents.Count > 0;

        var pendingList = _boardService.Tasks.Where(t => t.IsHitlPending).ToList();
        HitlPendingCount = pendingList.Count;
        HitlQueueBadge = HitlPendingCount == 1 ? "1 pendente" : $"{HitlPendingCount} pendentes";
        HitlQueueSummary = HitlPendingCount > 0
            ? $"{pendingList[0].Code} ({pendingList[0].AssignedAgent?.Name ?? "agente"}) aguarda sua revisão humana."
            : "Nenhuma aprovação pendente no momento.";

        var kanbanNav = NavSections[0];
        var newBadge = _boardService.Tasks.Count.ToString();
        if (kanbanNav.Badge != newBadge)
        {
            var wasSelected = SelectedSection.Key == "kanban";
            NavSections[0] = kanbanNav with { Badge = newBadge };
            if (wasSelected)
            {
                SelectedSection = NavSections[0];
            }
        }
    }
}
