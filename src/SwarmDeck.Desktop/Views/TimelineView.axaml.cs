using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SwarmDeck.Desktop.Models;
using SwarmDeck.Desktop.ViewModels;
using Path = Avalonia.Controls.Shapes.Path;

namespace SwarmDeck.Desktop.Views;

public partial class TimelineView : UserControl
{
    private const double DragThresholdPx = 5.0;

    private TimelineViewModel? _vm;

    // Bar drag / resize interaction state
    private TimelineBarModel? _activeBar;
    private Border? _activeBarControl;
    private bool _isResizeMode;
    private bool _hasMovedPastThreshold;
    private Point _pressStartInCanvas;
    private IPointer? _capturedPointer;
    private int _previewStartMin;
    private int _previewEndMin;
    private Border? _liveSchedulePill;

    public bool IsManipulatingBar => _activeBar is not null && _hasMovedPastThreshold;

    public TimelineView()
    {
        InitializeComponent();

        GanttCanvasScroller.ScrollChanged += OnGanttScrollChanged;
        RowLabelsScroller.PointerWheelChanged += OnRowLabelsPointerWheel;

        GanttCanvas.PointerMoved += OnGanttPointerMoved;
        GanttCanvas.PointerReleased += OnGanttPointerReleased;
        GanttCanvas.PointerCaptureLost += OnGanttPointerCaptureLost;

        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
    }

    public void CancelActiveManipulation()
    {
        if (_activeBar is null)
        {
            return;
        }

        ReleaseManipulationState();
        RedrawCanvases();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged += OnThemeVariantChanged;
        RedrawCanvases();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeVariantChanged;
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e) => RedrawCanvases();

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.LayoutRebuilt -= RedrawCanvases;
        }

        _vm = DataContext as TimelineViewModel;
        if (_vm is not null)
        {
            _vm.LayoutRebuilt += RedrawCanvases;
            RedrawCanvases();
        }
    }

    private void OnGanttScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        TimeHeaderScroller.Offset = new Vector(GanttCanvasScroller.Offset.X, 0);
        RowLabelsScroller.Offset = new Vector(0, GanttCanvasScroller.Offset.Y);
    }

    private void OnRowLabelsPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        var maxY = Math.Max(0, GanttCanvasScroller.Extent.Height - GanttCanvasScroller.Viewport.Height);
        var nextY = Math.Clamp(GanttCanvasScroller.Offset.Y - (e.Delta.Y * 42), 0, maxY);
        GanttCanvasScroller.Offset = new Vector(GanttCanvasScroller.Offset.X, nextY);
        e.Handled = true;
    }

    private void OnTaskLabelPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is not null &&
            sender is Control { DataContext: TimelineRowModel { Task: { } task } })
        {
            _vm.OpenTaskCommand.Execute(task);
        }
    }

    // ============================================================
    // CANVAS RENDERING (TIME HEADER, GRID, BEZIER DAG, NOW, BARS)
    // ============================================================
    private void RedrawCanvases()
    {
        if (_vm is null)
        {
            return;
        }

        TimeHeaderCanvas.Children.Clear();
        GanttCanvas.Children.Clear();
        _liveSchedulePill = null;

        var monoFont = GetResource<FontFamily>("MonoFont", FontFamily.Default);
        var wellBrush = GetBrush("BgWellBrush", "#121722");
        var surfaceBrush = GetBrush("BgSurfaceBrush", "#171D2B");
        var borderSubtle = GetBrush("BorderSubtleBrush", "#1D2536");
        var textPrimary = GetBrush("TextPrimaryBrush", "#EEF2F8");
        var textMuted = GetBrush("TextMutedBrush", "#8A96AD");
        var accentPrimary = GetBrush("AccentPrimaryBrush", "#4F8CFF");
        var blockedBrush = GetBrush("StatusBlockedBrush", "#EF4444");

        // 1. Time Header Ticks & Vertical Gridlines
        foreach (var tick in _vm.Ticks)
        {
            // Header tick line + label
            var headerLine = new Line
            {
                StartPoint = new Point(tick.X, 0),
                EndPoint = new Point(tick.X, 41),
                Stroke = borderSubtle,
                StrokeThickness = 1
            };
            TimeHeaderCanvas.Children.Add(headerLine);

            var tickLabel = new TextBlock
            {
                Text = tick.Label,
                FontFamily = monoFont,
                FontSize = 12,
                Foreground = textMuted
            };
            Canvas.SetLeft(tickLabel, tick.X + 7);
            Canvas.SetTop(tickLabel, 12);
            TimeHeaderCanvas.Children.Add(tickLabel);

            // Vertical full-height gridline
            var gridLine = new Line
            {
                StartPoint = new Point(tick.X, 0),
                EndPoint = new Point(tick.X, _vm.ChartHeight),
                Stroke = borderSubtle,
                StrokeThickness = 1,
                Opacity = 0.7
            };
            GanttCanvas.Children.Add(gridLine);
        }

        // 2. Row Horizontal Bands & Group Shading
        foreach (var row in _vm.Rows)
        {
            if (row.IsGroupHeader)
            {
                var band = new Rectangle
                {
                    Width = _vm.ChartWidth,
                    Height = row.Height,
                    Fill = wellBrush,
                    Opacity = 0.72
                };
                Canvas.SetLeft(band, 0);
                Canvas.SetTop(band, row.Y);
                GanttCanvas.Children.Add(band);
            }

            var rowDivider = new Line
            {
                StartPoint = new Point(0, row.Y + row.Height),
                EndPoint = new Point(_vm.ChartWidth, row.Y + row.Height),
                Stroke = borderSubtle,
                StrokeThickness = 1
            };
            GanttCanvas.Children.Add(rowDivider);
        }

        // 3. Planned Ghost Windows (Dashed)
        foreach (var bar in _vm.Bars)
        {
            var plannedRect = new Rectangle
            {
                Width = bar.PlannedWidth,
                Height = bar.BarHeight - 4,
                RadiusX = 6,
                RadiusY = 6,
                Stroke = textMuted,
                StrokeThickness = 1,
                StrokeDashArray = new AvaloniaList<double> { 4, 3 },
                Opacity = 0.42,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(plannedRect, bar.PlannedX);
            Canvas.SetTop(plannedRect, bar.BarY + 2);
            GanttCanvas.Children.Add(plannedRect);
        }

        // 4. Cubic Bezier Dependency Arrows (DAG)
        foreach (var arrow in _vm.Arrows)
        {
            var strokeBrush = arrow.IsBlocking
                ? blockedBrush
                : arrow.IsCriticalEdge
                    ? accentPrimary
                    : textMuted;
            var strokeWidth = arrow.IsBlocking || arrow.IsCriticalEdge ? 2.0 : 1.4;
            var opacity = arrow.IsBlocking || arrow.IsCriticalEdge ? 0.92 : 0.45;

            var pathGeo = BuildDependencyGeometry(arrow.X1, arrow.Y1, arrow.X2, arrow.Y2);
            var arrowPath = new Path
            {
                Data = pathGeo,
                Stroke = strokeBrush,
                StrokeThickness = strokeWidth,
                Opacity = opacity,
                IsHitTestVisible = false
            };

            if (arrow.IsBlocking)
            {
                arrowPath.StrokeDashArray = new AvaloniaList<double> { 5, 3 };
            }

            GanttCanvas.Children.Add(arrowPath);

            // Crisp arrowhead pointing right at (X2, Y2)
            var tipX = arrow.X2;
            var tipY = arrow.Y2;
            var head = new Polygon
            {
                Points =
                [
                    new Point(tipX - 7, tipY - 4),
                    new Point(tipX, tipY),
                    new Point(tipX - 7, tipY + 4)
                ],
                Fill = strokeBrush,
                Opacity = opacity,
                IsHitTestVisible = false
            };
            GanttCanvas.Children.Add(head);
        }

        // 5. NOW Vertical Cursor Line & Header Badge
        if (_vm.IsNowVisible)
        {
            var nowLine = new Line
            {
                StartPoint = new Point(_vm.NowX, 0),
                EndPoint = new Point(_vm.NowX, _vm.ChartHeight),
                Stroke = accentPrimary,
                StrokeThickness = 2,
                Opacity = 0.78,
                IsHitTestVisible = false
            };
            GanttCanvas.Children.Add(nowLine);

            var nowBadge = new Border
            {
                Background = accentPrimary,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2),
                Child = new TextBlock
                {
                    Text = _vm.NowLabel,
                    FontFamily = monoFont,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Brushes.White
                }
            };
            Canvas.SetLeft(nowBadge, Math.Max(4, _vm.NowX - 44));
            Canvas.SetTop(nowBadge, 9);
            TimeHeaderCanvas.Children.Add(nowBadge);
        }

        // 6. Interactive Task Bars
        var baseSurfaceColor = surfaceBrush is ISolidColorBrush surfScb ? surfScb.Color : Color.Parse("#171D2B");

        foreach (var bar in _vm.Bars)
        {
            var accentColor = Color.Parse(bar.AccentHex);
            var barBgColor = BlendColors(baseSurfaceColor, accentColor, bar.IsBlocked ? 0.18 : 0.24);
            var fillOverlayColor = Color.FromArgb(88, accentColor.R, accentColor.G, accentColor.B);
            var borderBrush = bar.IsCriticalPath
                ? accentPrimary
                : new SolidColorBrush(accentColor);

            var progressRect = new Border
            {
                Width = bar.ProgressFillWidth,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(fillOverlayColor),
                IsHitTestVisible = false
            };

            var label = new TextBlock
            {
                Text = bar.BarLabel,
                FontFamily = monoFont,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = textPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 12, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            };

            var barGrid = new Grid();
            barGrid.Children.Add(progressRect);
            barGrid.Children.Add(label);

            if (bar.CanReschedule)
            {
                var resizeHandle = new Border
                {
                    Width = 9,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Background = Brushes.Transparent,
                    Cursor = new Cursor(StandardCursorType.SizeWestEast),
                    Tag = bar
                };
                resizeHandle.PointerPressed += OnBarResizeHandlePressed;
                barGrid.Children.Add(resizeHandle);
            }

            var barBorder = new Border
            {
                Width = bar.BarWidth,
                Height = bar.BarHeight,
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Background = new SolidColorBrush(barBgColor),
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(bar.IsCriticalPath ? 2 : 1),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = barGrid,
                Tag = bar
            };

            ToolTip.SetTip(barBorder, bar.TooltipText);
            barBorder.PointerPressed += OnBarBodyPressed;

            Canvas.SetLeft(barBorder, bar.BarX);
            Canvas.SetTop(barBorder, bar.BarY);
            GanttCanvas.Children.Add(barBorder);
        }
    }

    // ============================================================
    // DIRECT BAR MANIPULATION (CLICK / HORIZONTAL DRAG / RESIZE)
    // ============================================================
    private void OnBarBodyPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(GanttCanvas).Properties.IsLeftButtonPressed ||
            sender is not Border { Tag: TimelineBarModel bar } border)
        {
            return;
        }

        BeginManipulation(bar, border, isResize: false, e);
    }

    private void OnBarResizeHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(GanttCanvas).Properties.IsLeftButtonPressed ||
            sender is not Border { Tag: TimelineBarModel bar, Parent: Grid { Parent: Border barBorder } })
        {
            return;
        }

        BeginManipulation(bar, barBorder, isResize: true, e);
    }

    private void BeginManipulation(TimelineBarModel bar, Border barBorder, bool isResize, PointerPressedEventArgs e)
    {
        _activeBar = bar;
        _activeBarControl = barBorder;
        _isResizeMode = isResize;
        _hasMovedPastThreshold = false;
        _pressStartInCanvas = e.GetPosition(GanttCanvas);
        _previewStartMin = bar.Task.PlannedStartMinutes;
        _previewEndMin = bar.Task.PlannedEndMinutes;
        _capturedPointer = e.Pointer;

        e.Pointer.Capture(GanttCanvas);
        e.Handled = true;
    }

    private void OnGanttPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_activeBar is null || _activeBarControl is null || _vm is null)
        {
            return;
        }

        var current = e.GetPosition(GanttCanvas);
        var deltaX = current.X - _pressStartInCanvas.X;

        if (!_hasMovedPastThreshold)
        {
            if (Math.Abs(deltaX) < DragThresholdPx)
            {
                return;
            }

            if (!_activeBar.CanReschedule)
            {
                return;
            }

            _hasMovedPastThreshold = true;
            EnsureLiveSchedulePill();
        }

        const int minDay = 0;
        const int maxDay = 24 * 60 - 1;

        if (_isResizeMode)
        {
            var snappedEnd = _vm.SnapMinutesFromDeltaX(_activeBar.Task.PlannedEndMinutes, deltaX);
            _previewStartMin = _activeBar.Task.PlannedStartMinutes;
            _previewEndMin = Math.Clamp(snappedEnd, _previewStartMin + 15, maxDay);

            var previewWidth = Math.Max(40, (_previewEndMin - _previewStartMin) * _vm.PixelsPerMinute);
            _activeBarControl.Width = previewWidth;
        }
        else
        {
            var duration = Math.Max(15, _activeBar.Task.PlannedEndMinutes - _activeBar.Task.PlannedStartMinutes);
            var snappedStart = _vm.SnapMinutesFromDeltaX(_activeBar.Task.PlannedStartMinutes, deltaX);
            _previewStartMin = Math.Clamp(snappedStart, minDay, maxDay - duration);
            _previewEndMin = _previewStartMin + duration;

            var previewX = (_previewStartMin - _vm.RangeStartMinutes) * _vm.PixelsPerMinute;
            Canvas.SetLeft(_activeBarControl, previewX);
        }

        UpdateLiveSchedulePill(_activeBarControl, _previewStartMin, _previewEndMin);
    }

    private void OnGanttPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_activeBar is null || _vm is null)
        {
            return;
        }

        var bar = _activeBar;
        var moved = _hasMovedPastThreshold;
        var newStart = _previewStartMin;
        var newEnd = _previewEndMin;

        ReleaseManipulationState();

        if (!moved)
        {
            _vm.OpenTaskCommand.Execute(bar.Task);
        }
        else
        {
            _vm.RescheduleTask(bar.Task.Code, newStart, newEnd);
        }

        e.Handled = true;
    }

    private void OnGanttPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_activeBar is not null)
        {
            CancelActiveManipulation();
        }
    }

    private void EnsureLiveSchedulePill()
    {
        if (_liveSchedulePill is not null)
        {
            return;
        }

        var monoFont = GetResource<FontFamily>("MonoFont", FontFamily.Default);
        _liveSchedulePill = new Border
        {
            Background = GetBrush("AccentPrimaryBrush", "#4F8CFF"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                FontFamily = monoFont,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brushes.White
            }
        };
        GanttCanvas.Children.Add(_liveSchedulePill);
    }

    private void UpdateLiveSchedulePill(Border barControl, int startMin, int endMin)
    {
        if (_liveSchedulePill?.Child is not TextBlock tb)
        {
            return;
        }

        var dur = endMin - startMin;
        tb.Text = $"{(startMin / 60) % 24:00}:{startMin % 60:00}–{(endMin / 60) % 24:00}:{endMin % 60:00} (~{dur}m)";
        var left = Canvas.GetLeft(barControl);
        var top = Math.Max(4, Canvas.GetTop(barControl) - 26);
        Canvas.SetLeft(_liveSchedulePill, Math.Max(4, left));
        Canvas.SetTop(_liveSchedulePill, top);
    }

    private void ReleaseManipulationState()
    {
        if (_capturedPointer is not null)
        {
            var ptr = _capturedPointer;
            _capturedPointer = null;
            ptr.Capture(null);
        }

        if (_liveSchedulePill is not null)
        {
            GanttCanvas.Children.Remove(_liveSchedulePill);
            _liveSchedulePill = null;
        }

        _activeBar = null;
        _activeBarControl = null;
        _hasMovedPastThreshold = false;
        _isResizeMode = false;
    }

    // ============================================================
    // GEOMETRY & COLOR HELPERS
    // ============================================================
    private static PathGeometry BuildDependencyGeometry(double x1, double y1, double x2, double y2)
    {
        var geometry = new PathGeometry();
        var figure = new PathFigure
        {
            StartPoint = new Point(x1, y1),
            IsClosed = false,
            IsFilled = false
        };

        var targetX = x2 - 6;

        if (targetX > x1 + 16)
        {
            var dx = Math.Max(26, (targetX - x1) * 0.45);
            figure.Segments!.Add(new BezierSegment
            {
                Point1 = new Point(x1 + dx, y1),
                Point2 = new Point(targetX - dx, y2),
                Point3 = new Point(targetX, y2)
            });
        }
        else
        {
            // Clean detour when successor starts earlier or overlaps horizontally
            var midY = y1 + (y2 >= y1 ? 22 : -22);
            figure.Segments!.Add(new LineSegment { Point = new Point(x1 + 14, y1) });
            figure.Segments!.Add(new QuadraticBezierSegment
            {
                Point1 = new Point(x1 + 22, y1),
                Point2 = new Point(x1 + 22, midY)
            });
            figure.Segments!.Add(new LineSegment { Point = new Point(targetX - 18, midY) });
            figure.Segments!.Add(new QuadraticBezierSegment
            {
                Point1 = new Point(targetX - 10, midY),
                Point2 = new Point(targetX - 10, y2)
            });
            figure.Segments!.Add(new LineSegment { Point = new Point(targetX, y2) });
        }

        geometry.Figures!.Add(figure);
        return geometry;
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

    private static Color BlendColors(Color background, Color tint, double amount)
    {
        byte r = (byte)Math.Round(background.R * (1 - amount) + tint.R * amount);
        byte g = (byte)Math.Round(background.G * (1 - amount) + tint.G * amount);
        byte b = (byte)Math.Round(background.B * (1 - amount) + tint.B * amount);
        return Color.FromRgb(r, g, b);
    }
}
