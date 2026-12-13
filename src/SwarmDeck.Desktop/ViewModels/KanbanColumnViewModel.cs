using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using SwarmDeck.Desktop.Models;

namespace SwarmDeck.Desktop.ViewModels;

public sealed partial class KanbanColumnViewModel : ViewModelBase
{
    public BoardTaskStatus Status { get; }
    public string Title { get; }
    public IBrush AccentBrush { get; }
    public int? WipLimit { get; }

    public ObservableCollection<BoardTaskItem> Tasks { get; } = [];

    [ObservableProperty]
    private bool _isDropTarget;

    [ObservableProperty]
    private bool _isInvalidDropTarget;

    [ObservableProperty]
    private string _countBadge = "0";

    [ObservableProperty]
    private string _tokensBadge = string.Empty;

    [ObservableProperty]
    private bool _hasTokensBadge;

    [ObservableProperty]
    private bool _isOverWip;

    [ObservableProperty]
    private bool _isEmpty = true;

    public KanbanColumnViewModel(
        BoardTaskStatus status,
        string title,
        string accentHex,
        int? wipLimit = null)
    {
        Status = status;
        Title = title;
        AccentBrush = new SolidColorBrush(Color.Parse(accentHex));
        WipLimit = wipLimit;
    }

    public void RefreshTasks(IEnumerable<BoardTaskItem> matchingTasks)
    {
        Tasks.Clear();
        var totalTokens = 0;

        foreach (var task in matchingTasks)
        {
            Tasks.Add(task);
            totalTokens += task.Tokens;
        }

        IsEmpty = Tasks.Count == 0;
        IsOverWip = WipLimit.HasValue && Tasks.Count > WipLimit.Value;
        CountBadge = WipLimit.HasValue ? $"{Tasks.Count}/{WipLimit.Value}" : Tasks.Count.ToString();
        HasTokensBadge = totalTokens > 0;
        TokensBadge = totalTokens > 0 ? BoardTaskItem.FormatTokens(totalTokens) : string.Empty;
    }
}

public sealed class AgentFilterOption
{
    public string FilterKey { get; }
    public string Label { get; }
    public string StatusMeta { get; }
    public IBrush? DotBrush { get; }
    public bool HasDot => DotBrush is not null;

    public AgentFilterOption(
        string filterKey,
        string label,
        string statusMeta,
        IBrush? dotBrush)
    {
        FilterKey = filterKey;
        Label = label;
        StatusMeta = statusMeta;
        DotBrush = dotBrush;
    }

    public override string ToString() => $"{Label} ({StatusMeta})";
}

public sealed partial class SelectableDependencyItem : ViewModelBase
{
    public string Code { get; }
    public string Label { get; }

    [ObservableProperty]
    private bool _isSelected;

    public SelectableDependencyItem(string code, string label)
    {
        Code = code;
        Label = label;
    }
}
