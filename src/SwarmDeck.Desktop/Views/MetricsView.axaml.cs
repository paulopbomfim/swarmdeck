using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using SwarmDeck.Desktop.Models;
using SwarmDeck.Desktop.ViewModels;

namespace SwarmDeck.Desktop.Views;

public partial class MetricsView : UserControl
{
    private MetricsViewModel? _vm;

    public MetricsView()
    {
        InitializeComponent();

        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
        TelemetryChartCanvas.SizeChanged += (_, _) => RedrawChart();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged += OnThemeChanged;
        RedrawChart();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => RedrawChart();

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.MetricsRebuilt -= RedrawChart;
        }

        _vm = DataContext as MetricsViewModel;
        if (_vm is not null)
        {
            _vm.MetricsRebuilt += RedrawChart;
            RedrawChart();
        }
    }

    private async void OnCopySnapshotClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;

        var markdown = _vm.BuildMarkdownSnapshot();
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(markdown);
        }

        _vm.NotifySnapshotCopied();
    }

    private void OnAgentSnapshotPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is not null &&
            sender is Control { DataContext: AgentSnapshotItem { FocusTask: { } task } })
        {
            _vm.OpenTaskCommand.Execute(task);
        }
    }

    private void RedrawChart()
    {
        if (_vm is null) return;

        var width = TelemetryChartCanvas.Bounds.Width;
        var height = TelemetryChartCanvas.Bounds.Height;
        if (width < 120 || height < 80)
        {
            return;
        }

        TelemetryChartCanvas.Children.Clear();

        var series = _vm.CurrentSeries;
        var monoFont = GetResource<FontFamily>("MonoFont", FontFamily.Default);
        var borderSubtle = GetBrush("BorderDefaultBrush", "#263044");
        var textPrimary = GetBrush("TextPrimaryBrush", "#EEF2F8");
        var textMuted = GetBrush("TextMutedBrush", "#8A96AD");
        var surfaceBrush = GetBrush("BgSurfaceBrush", "#171D2B");

        var seriesColor = Color.Parse(series.SeriesColorHex);
        var seriesBrush = new SolidColorBrush(seriesColor);
        var areaBrush = new SolidColorBrush(Color.FromArgb(42, seriesColor.R, seriesColor.G, seriesColor.B));

        const double padL = 54;
        const double padR = 28;
        const double padT = 22;
        const double padB = 34;

        var plotW = Math.Max(60, width - padL - padR);
        var plotH = Math.Max(40, height - padT - padB);
        var xCount = Math.Max(2, series.XLabels.Length);
        var maxY = Math.Max(1.0, series.MaxY);

        double XAt(int idx) => padL + (idx / (double)(xCount - 1)) * plotW;
        double YAt(double val) => padT + plotH - (Math.Clamp(val, 0, maxY) / maxY) * plotH;

        // 1. Horizontal Gridlines + Y-axis labels
        const int ySteps = 4;
        for (var i = 0; i <= ySteps; i++)
        {
            var ratio = i / (double)ySteps;
            var val = maxY * ratio;
            var y = YAt(val);

            var gridLine = new Line
            {
                StartPoint = new Point(padL, y),
                EndPoint = new Point(width - padR, y),
                Stroke = borderSubtle,
                StrokeThickness = 1,
                StrokeDashArray = new AvaloniaList<double> { 3, 3 },
                Opacity = 0.75
            };
            TelemetryChartCanvas.Children.Add(gridLine);

            var yLabelText = FormatAxisValue(val, series);
            var yLabel = new TextBlock
            {
                Text = yLabelText,
                FontFamily = monoFont,
                FontSize = 12,
                Foreground = textMuted,
                Width = padL - 10,
                TextAlignment = TextAlignment.Right
            };
            Canvas.SetLeft(yLabel, 0);
            Canvas.SetTop(yLabel, y - 8);
            TelemetryChartCanvas.Children.Add(yLabel);
        }

        // 2. X-axis labels
        for (var i = 0; i < series.XLabels.Length; i++)
        {
            var isCurrent = i == series.CurrentBucketIndex;
            var xLabel = new TextBlock
            {
                Text = series.XLabels[i],
                FontFamily = monoFont,
                FontSize = 12,
                FontWeight = isCurrent ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = isCurrent ? textPrimary : textMuted,
                Width = 104,
                TextAlignment = TextAlignment.Center
            };
            Canvas.SetLeft(xLabel, XAt(i) - 52);
            Canvas.SetTop(xLabel, height - 24);
            TelemetryChartCanvas.Children.Add(xLabel);
        }

        // 3. Baseline Dashed Polyline
        var basePoints = new Points();
        for (var i = 0; i < series.BaselineValues.Length; i++)
        {
            basePoints.Add(new Point(XAt(i), YAt(series.BaselineValues[i])));
        }

        var baselineLine = new Polyline
        {
            Points = basePoints,
            Stroke = textMuted,
            StrokeThickness = 1.8,
            StrokeDashArray = new AvaloniaList<double> { 6, 4 },
            Opacity = 0.65
        };
        TelemetryChartCanvas.Children.Add(baselineLine);

        // 4. Actual Area Polygon + Smooth Curve Line
        if (series.ActualValues.Length > 0)
        {
            var actualPoints = new Points();
            var areaPoints = new Points();

            for (var i = 0; i < series.ActualValues.Length; i++)
            {
                var pt = new Point(XAt(i), YAt(series.ActualValues[i]));
                actualPoints.Add(pt);
                areaPoints.Add(pt);
            }

            areaPoints.Add(new Point(XAt(series.ActualValues.Length - 1), padT + plotH));
            areaPoints.Add(new Point(XAt(0), padT + plotH));

            TelemetryChartCanvas.Children.Add(new Polygon
            {
                Points = areaPoints,
                Fill = areaBrush
            });

            TelemetryChartCanvas.Children.Add(new Polyline
            {
                Points = actualPoints,
                Stroke = seriesBrush,
                StrokeThickness = 2.6,
                StrokeJoin = PenLineJoin.Round,
                StrokeLineCap = PenLineCap.Round
            });

            // 5. Data Points + Value Callouts
            for (var i = 0; i < series.ActualValues.Length; i++)
            {
                var pt = actualPoints[i];

                var dot = new Ellipse
                {
                    Width = 10,
                    Height = 10,
                    Fill = surfaceBrush,
                    Stroke = seriesBrush,
                    StrokeThickness = 2.5
                };
                Canvas.SetLeft(dot, pt.X - 5);
                Canvas.SetTop(dot, pt.Y - 5);
                TelemetryChartCanvas.Children.Add(dot);

                var callout = new TextBlock
                {
                    Text = FormatPointValue(series.ActualValues[i], series),
                    FontFamily = monoFont,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = textPrimary,
                    Width = 76,
                    TextAlignment = TextAlignment.Center
                };
                Canvas.SetLeft(callout, pt.X - 38);
                Canvas.SetTop(callout, Math.Max(2, pt.Y - 24));
                TelemetryChartCanvas.Children.Add(callout);
            }
        }
    }

    private static string FormatAxisValue(double val, TelemetrySeriesData s)
    {
        if (s.ValuePrefix == "$")
        {
            return $"${val:0.00}";
        }

        return $"{s.ValuePrefix}{Math.Round(val):0}{s.ValueSuffix}";
    }

    private static string FormatPointValue(double val, TelemetrySeriesData s)
    {
        if (s.ValuePrefix == "$")
        {
            return $"${val:0.00}";
        }

        return $"{s.ValuePrefix}{Math.Round(val):0}{s.ValueSuffix}";
    }

    private IBrush GetBrush(string key, string fallbackHex)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var res) && res is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(Color.Parse(fallbackHex));
    }

    private T GetResource<T>(string key, T fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var res) && res is T typed)
        {
            return typed;
        }

        return fallback;
    }
}
