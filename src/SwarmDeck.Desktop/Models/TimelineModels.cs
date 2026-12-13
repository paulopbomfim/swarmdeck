using Avalonia.Media;

namespace SwarmDeck.Desktop.Models;

public enum TimelineGroupBy
{
    Agent,
    Area
}

public enum TimelineZoomLevel
{
    Minutes,
    Hours,
    FullDay
}

public sealed record TimelineTickModel(
    double X,
    string Label,
    int Minutes);

public sealed class TimelineRowModel
{
    public bool IsGroupHeader { get; init; }
    public double Y { get; init; }
    public double Height { get; init; }

    // Group row fields
    public string GroupTitle { get; init; } = string.Empty;
    public string GroupSubtitle { get; init; } = string.Empty;
    public int GroupCount { get; init; }
    public IBrush GroupAccentBrush { get; init; } = new SolidColorBrush(Color.Parse("#8A96AD"));

    // Task row fields
    public BoardTaskItem? Task { get; init; }
    public bool IsCriticalPath { get; init; }
    public IBrush StatusDotBrush { get; init; } = new SolidColorBrush(Color.Parse("#8A96AD"));
}

public sealed class TimelineBarModel
{
    public required BoardTaskItem Task { get; init; }
    public double RowY { get; init; }
    public double RowHeight { get; init; }

    public double PlannedX { get; init; }
    public double PlannedWidth { get; init; }

    public double BarX { get; init; }
    public double BarY { get; init; }
    public double BarWidth { get; init; }
    public double BarHeight { get; init; }
    public double ProgressFillWidth { get; init; }

    public string BarLabel { get; init; } = string.Empty;
    public string TooltipText { get; init; } = string.Empty;
    public string AccentHex { get; init; } = "#4F8CFF";

    public bool IsCriticalPath { get; init; }
    public bool IsWorking { get; init; }
    public bool IsBlocked { get; init; }
    public bool IsHitlPending { get; init; }
    public bool IsDone { get; init; }
    public bool CanReschedule => !IsDone;
}

public sealed record TimelineArrowModel(
    string FromCode,
    string ToCode,
    double X1,
    double Y1,
    double X2,
    double Y2,
    bool IsBlocking,
    bool IsCriticalEdge);
