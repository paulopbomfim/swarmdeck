using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SwarmDeck.Desktop.Models;
using SwarmDeck.Desktop.ViewModels;

namespace SwarmDeck.Desktop.Views;

public partial class KanbanBoardView : UserControl
{
    private const double DragThresholdPx = 6.0;
    private const double HorizontalAutoScrollMarginPx = 76.0;
    private const double VerticalAutoScrollMarginPx = 46.0;

    private readonly DispatcherTimer _autoScrollTimer;

    private Point _pressStartPoint;
    private Point _grabOffset;
    private Point _lastPointerPos;
    private IPointer? _capturedPointer;
    private BoardTaskItem? _candidateTask;
    private bool _isDragging;

    private KanbanColumnViewModel? _hoveredColumn;
    private Border? _hoveredColumnBorder;
    private int? _hoveredInsertIndex;

    public bool IsActivelyDragging => _isDragging;

    public KanbanBoardView()
    {
        InitializeComponent();

        _autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _autoScrollTimer.Tick += OnAutoScrollTick;

        PointerMoved += OnViewPointerMoved;
        PointerReleased += OnViewPointerReleased;
        PointerCaptureLost += OnViewPointerCaptureLost;
    }

    public void CancelActiveDrag()
    {
        if (!_isDragging && _candidateTask is null)
        {
            return;
        }

        StopAutoScrollAndReleasePointer();
        DropIndicator.IsVisible = false;

        if (DataContext is KanbanViewModel vm)
        {
            vm.CancelDrag();
        }

        ResetLocalState();
    }

    private void OnCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (sender is not Border { DataContext: BoardTaskItem task } cardBorder)
        {
            return;
        }

        _pressStartPoint = e.GetPosition(this);
        _lastPointerPos = _pressStartPoint;
        _grabOffset = e.GetPosition(cardBorder);
        _candidateTask = task;
        _isDragging = false;
        _capturedPointer = e.Pointer;

        // Capture early on the view so fast drags never miss PointerMoved/PointerReleased
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnViewPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_candidateTask is null || DataContext is not KanbanViewModel vm)
        {
            return;
        }

        var point = e.GetPosition(this);
        _lastPointerPos = point;

        if (!_isDragging)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                CancelActiveDrag();
                return;
            }

            var delta = point - _pressStartPoint;
            if (Math.Abs(delta.X) < DragThresholdPx && Math.Abs(delta.Y) < DragThresholdPx)
            {
                return;
            }

            _isDragging = true;
            vm.BeginDrag(_candidateTask);
            _autoScrollTimer.Start();
        }

        PositionFloatingCard(point);
        UpdateDropTarget(point, vm);
    }

    private void OnViewPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_candidateTask is null || DataContext is not KanbanViewModel vm)
        {
            return;
        }

        var task = _candidateTask;
        var wasDragging = _isDragging;
        var targetColumn = _hoveredColumn;
        var insertIndex = _hoveredInsertIndex;

        StopAutoScrollAndReleasePointer();
        DropIndicator.IsVisible = false;
        ResetLocalState();

        if (!wasDragging)
        {
            vm.OpenTaskCommand.Execute(task);
        }
        else
        {
            vm.CompleteDrag(targetColumn, insertIndex);
        }

        e.Handled = true;
    }

    private void OnViewPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_isDragging || _candidateTask is not null)
        {
            CancelActiveDrag();
        }
    }

    private void PositionFloatingCard(Point pointerInView)
    {
        var left = pointerInView.X - Math.Clamp(_grabOffset.X, 16, 250);
        var top = pointerInView.Y - Math.Clamp(_grabOffset.Y, 12, 80);

        Canvas.SetLeft(FloatingDragCard, left);
        Canvas.SetTop(FloatingDragCard, top);
    }

    private void UpdateDropTarget(Point pointerInView, KanbanViewModel vm)
    {
        Border? matchedBorder = null;
        KanbanColumnViewModel? matchedColumn = null;
        Rect matchedRect = default;

        foreach (var colBorder in ColumnsItemsControl.GetVisualDescendants().OfType<Border>())
        {
            if (!colBorder.Classes.Contains("KanbanColumn") ||
                colBorder.DataContext is not KanbanColumnViewModel colVm)
            {
                continue;
            }

            var topLeft = colBorder.TranslatePoint(new Point(0, 0), this);
            if (!topLeft.HasValue)
            {
                continue;
            }

            var rect = new Rect(topLeft.Value, colBorder.Bounds.Size);
            if (rect.Contains(pointerInView))
            {
                matchedBorder = colBorder;
                matchedColumn = colVm;
                matchedRect = rect;
                break;
            }
        }

        _hoveredColumnBorder = matchedBorder;
        _hoveredColumn = matchedColumn;

        var validation = vm.UpdateDragTarget(matchedColumn);

        if (matchedBorder is null || matchedColumn is null || !validation.IsAllowed)
        {
            _hoveredInsertIndex = null;
            DropIndicator.IsVisible = false;
            return;
        }

        // Compute exact insertion index and indicator Y coordinate among peer cards
        var peerCards = new List<(double Top, double Bottom)>();
        foreach (var cardBorder in matchedBorder.GetVisualDescendants().OfType<Border>())
        {
            if (!cardBorder.Classes.Contains("TaskCard") ||
                cardBorder.DataContext is not BoardTaskItem item ||
                item == _candidateTask ||
                !cardBorder.IsVisible)
            {
                continue;
            }

            var cardTopLeft = cardBorder.TranslatePoint(new Point(0, 0), this);
            if (!cardTopLeft.HasValue)
            {
                continue;
            }

            peerCards.Add((cardTopLeft.Value.Y, cardTopLeft.Value.Y + cardBorder.Bounds.Height));
        }

        peerCards.Sort((a, b) => a.Top.CompareTo(b.Top));

        var insertIndex = 0;
        foreach (var card in peerCards)
        {
            var midY = (card.Top + card.Bottom) * 0.5;
            if (pointerInView.Y > midY)
            {
                insertIndex++;
            }
        }

        _hoveredInsertIndex = insertIndex;

        double indicatorY;
        var minBodyY = matchedRect.Top + 48;
        var maxBodyY = matchedRect.Bottom - 14;

        if (peerCards.Count == 0)
        {
            indicatorY = minBodyY + 8;
        }
        else if (insertIndex == 0)
        {
            indicatorY = peerCards[0].Top - 6;
        }
        else if (insertIndex >= peerCards.Count)
        {
            indicatorY = peerCards[^1].Bottom + 4;
        }
        else
        {
            indicatorY = (peerCards[insertIndex - 1].Bottom + peerCards[insertIndex].Top) * 0.5 - 5;
        }

        indicatorY = Math.Clamp(indicatorY, minBodyY, Math.Max(minBodyY, maxBodyY));

        DropIndicator.Width = Math.Max(120, matchedRect.Width - 20);
        Canvas.SetLeft(DropIndicator, matchedRect.Left + 10);
        Canvas.SetTop(DropIndicator, indicatorY);
        DropIndicator.IsVisible = true;
    }

    private void OnAutoScrollTick(object? sender, EventArgs e)
    {
        if (!_isDragging || DataContext is not KanbanViewModel vm)
        {
            return;
        }

        var scrollerOrigin = BoardScroller.TranslatePoint(new Point(0, 0), this);
        if (!scrollerOrigin.HasValue)
        {
            return;
        }

        var scrollerRect = new Rect(scrollerOrigin.Value, BoardScroller.Bounds.Size);
        var scrolled = false;

        // Horizontal board pan near left / right edge
        var distLeft = _lastPointerPos.X - scrollerRect.Left;
        var distRight = scrollerRect.Right - _lastPointerPos.X;

        if (distLeft >= 0 && distLeft < HorizontalAutoScrollMarginPx && BoardScroller.Offset.X > 0)
        {
            var speed = Math.Clamp((HorizontalAutoScrollMarginPx - distLeft) / 6.0, 2.0, 14.0);
            BoardScroller.Offset = new Vector(Math.Max(0, BoardScroller.Offset.X - speed), BoardScroller.Offset.Y);
            scrolled = true;
        }
        else if (distRight >= 0 && distRight < HorizontalAutoScrollMarginPx)
        {
            var maxScrollX = Math.Max(0, BoardScroller.Extent.Width - BoardScroller.Viewport.Width);
            if (BoardScroller.Offset.X < maxScrollX)
            {
                var speed = Math.Clamp((HorizontalAutoScrollMarginPx - distRight) / 6.0, 2.0, 14.0);
                BoardScroller.Offset = new Vector(Math.Min(maxScrollX, BoardScroller.Offset.X + speed), BoardScroller.Offset.Y);
                scrolled = true;
            }
        }

        // Vertical scroll inside hovered column when pointer nears top/bottom edge
        if (_hoveredColumnBorder is not null)
        {
            var colScroller = _hoveredColumnBorder.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            var colOrigin = colScroller?.TranslatePoint(new Point(0, 0), this);
            if (colScroller is not null && colOrigin.HasValue)
            {
                var colRect = new Rect(colOrigin.Value, colScroller.Bounds.Size);
                var distTop = _lastPointerPos.Y - colRect.Top;
                var distBottom = colRect.Bottom - _lastPointerPos.Y;

                if (distTop >= 0 && distTop < VerticalAutoScrollMarginPx && colScroller.Offset.Y > 0)
                {
                    var speed = Math.Clamp((VerticalAutoScrollMarginPx - distTop) / 5.0, 2.0, 10.0);
                    colScroller.Offset = new Vector(colScroller.Offset.X, Math.Max(0, colScroller.Offset.Y - speed));
                    scrolled = true;
                }
                else if (distBottom >= 0 && distBottom < VerticalAutoScrollMarginPx)
                {
                    var maxScrollY = Math.Max(0, colScroller.Extent.Height - colScroller.Viewport.Height);
                    if (colScroller.Offset.Y < maxScrollY)
                    {
                        var speed = Math.Clamp((VerticalAutoScrollMarginPx - distBottom) / 5.0, 2.0, 10.0);
                        colScroller.Offset = new Vector(colScroller.Offset.X, Math.Min(maxScrollY, colScroller.Offset.Y + speed));
                        scrolled = true;
                    }
                }
            }
        }

        if (scrolled)
        {
            UpdateDropTarget(_lastPointerPos, vm);
        }
    }

    private void StopAutoScrollAndReleasePointer()
    {
        _autoScrollTimer.Stop();
        if (_capturedPointer is not null)
        {
            var pointer = _capturedPointer;
            _capturedPointer = null;
            pointer.Capture(null);
        }
    }

    private void ResetLocalState()
    {
        _candidateTask = null;
        _isDragging = false;
        _hoveredColumn = null;
        _hoveredColumnBorder = null;
        _hoveredInsertIndex = null;
    }
}
