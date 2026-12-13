using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SwarmDeck.Desktop.Models;

public sealed partial class AgentItem : ObservableObject
{
    public string Id { get; }
    public string Name { get; }
    public string Role { get; }
    public string Model { get; }
    public IBrush AccentBrush { get; }
    public string[] Capabilities { get; }

    [ObservableProperty]
    private AgentPresenceStatus _status;

    [ObservableProperty]
    private string? _activeTaskCode;

    [ObservableProperty]
    private int _heartbeatSeconds;

    [ObservableProperty]
    private int _tasksDone;

    [ObservableProperty]
    private int _avgCycleMinutes;

    [ObservableProperty]
    private int _approvalRate;

    public string HeartbeatLabel => $"{HeartbeatSeconds}s";

    public string StatusLabel => Status switch
    {
        AgentPresenceStatus.Working => "Executando",
        AgentPresenceStatus.WaitingApproval => "Aguard. HITL",
        AgentPresenceStatus.Online => "Disponível",
        _ => "Offline"
    };

    public string RightIndicator => !string.IsNullOrEmpty(ActiveTaskCode)
        ? ActiveTaskCode
        : StatusLabel;

    public bool IsWorking => Status == AgentPresenceStatus.Working;

    public IBrush StatusBrush => Status switch
    {
        AgentPresenceStatus.Working => new SolidColorBrush(Color.Parse("#4F8CFF")),
        AgentPresenceStatus.WaitingApproval => new SolidColorBrush(Color.Parse("#F59E0B")),
        AgentPresenceStatus.Online => new SolidColorBrush(Color.Parse("#22C55E")),
        _ => new SolidColorBrush(Color.Parse("#8A96AD"))
    };

    public AgentItem(
        string id,
        string name,
        string role,
        string model,
        string accentHex,
        string[] capabilities,
        AgentPresenceStatus status,
        int heartbeatSeconds,
        int tasksDone,
        int avgCycleMinutes,
        int approvalRate)
    {
        Id = id;
        Name = name;
        Role = role;
        Model = model;
        AccentBrush = new SolidColorBrush(Color.Parse(accentHex));
        Capabilities = capabilities;
        _status = status;
        _heartbeatSeconds = heartbeatSeconds;
        _tasksDone = tasksDone;
        _avgCycleMinutes = avgCycleMinutes;
        _approvalRate = approvalRate;
    }

    partial void OnStatusChanged(AgentPresenceStatus value)
    {
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(RightIndicator));
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(StatusBrush));
    }

    partial void OnActiveTaskCodeChanged(string? value)
    {
        OnPropertyChanged(nameof(RightIndicator));
    }

    partial void OnHeartbeatSecondsChanged(int value)
    {
        OnPropertyChanged(nameof(HeartbeatLabel));
    }
}
