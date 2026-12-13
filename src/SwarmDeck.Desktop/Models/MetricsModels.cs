using Avalonia.Media;

namespace SwarmDeck.Desktop.Models;

public enum MetricsChartMode
{
    Throughput,
    Tokens,
    CostUsd
}

public sealed record AgentSnapshotItem(
    string AgentId,
    string AgentName,
    string Role,
    string StatusLabel,
    IBrush AccentBrush,
    IBrush StatusBrush,
    string CompletedSummary,
    string ActiveSummary,
    string TelemetrySummary,
    BoardTaskItem? FocusTask)
{
    public bool HasFocusTask => FocusTask is not null;
}

public sealed record AgentTelemetryRow(
    string AgentId,
    string AgentName,
    string Model,
    IBrush AccentBrush,
    int TasksDone,
    string AvgCycleLabel,
    string ApprovalRateLabel,
    string TokensLabel,
    string CostLabel,
    string CostPerTaskLabel);

public sealed record AreaSpendItem(
    string Area,
    int TaskCount,
    string TokensAndCostLabel,
    int Percentage,
    double BarPercent,
    IBrush AccentBrush);

public sealed record StatusDistributionItem(
    string Label,
    int Count,
    int Percentage,
    IBrush AccentBrush);

public sealed record TelemetrySeriesData(
    string[] XLabels,
    double[] BaselineValues,
    double[] ActualValues,
    double MaxY,
    string SeriesColorHex,
    string ValueSuffix,
    string ValuePrefix,
    int CurrentBucketIndex);
