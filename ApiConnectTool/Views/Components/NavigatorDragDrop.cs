using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ApiConnectTool.Models;
using ApiConnectTool.ViewModels;

namespace ApiConnectTool.Views.Components;

/// <summary>
/// Drag and drop for the navigator tree, done in-process with pointer capture rather than the
/// platform drag and drop (nothing ever leaves the tree, and this keeps it identical on every
/// platform and drivable in headless tests). A press on a row arms a drag; moving past a small
/// threshold starts it. While dragging, the row under the pointer gets an insertion line
/// (before/after) or an outline (into), collapsed folders expand after a short hover, and the
/// tree scrolls near its top and bottom edges. Escape or losing capture cancels. The drop rules
/// themselves live in <see cref="NavigatorDropPlanner"/>.
///
/// Also owns opening a request from a click: it happens on release, and only when the press did
/// not turn into a drag.
/// </summary>
internal sealed class NavigatorDragDrop
{
    private const double DragThreshold = 4;
    private const double EdgeZone = 20;
    private const double ScrollStep = 12;
    private const string AccentBrushKey = "ApiConnectTool.Brush.Accent";

    private readonly TreeView _tree;
    private readonly Func<CollectionsViewModel?> _panel;
    private readonly Action<RequestItem> _openRequest;
    private readonly Border _indicator = new() { IsHitTestVisible = false };
    private readonly DispatcherTimer _expandTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly Cursor _moveCursor = new(StandardCursorType.DragMove);
    private readonly Cursor _refusedCursor = new(StandardCursorType.No);

    private object? _pressedItem;
    private IPointer? _pointer;
    private Point _pressPoint;
    private Point _lastPoint;
    private bool _dragging;
    private Control? _indicatorHost;
    private TreeViewItem? _expandCandidate;
    private int _scrollDirection;

    public NavigatorDragDrop(TreeView tree, Func<CollectionsViewModel?> panel, Action<RequestItem> openRequest)
    {
        _tree = tree;
        _panel = panel;
        _openRequest = openRequest;
        tree.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        tree.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        tree.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        tree.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        tree.PointerCaptureLost += (_, _) => Cancel();
        _expandTimer.Tick += (_, _) => ExpandCandidate();
        _scrollTimer.Tick += (_, _) => ScrollTowardEdge();
    }

    /// <summary>True while an item is being dragged.</summary>
    public bool IsDragging => _dragging;

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        Cancel();
        if (!e.GetCurrentPoint(_tree).Properties.IsLeftButtonPressed || IsInTextBox(e.Source) ||
            RowFrom(e.Source as Visual) is not { DataContext: { } item })
        {
            return;
        }

        _pressedItem = item;
        _pointer = e.Pointer;
        _pressPoint = e.GetPosition(_tree);
        if (item is RequestItem && _panel() is { } panel) panel.SelectedNode = item;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedItem is null) return;
        var point = e.GetPosition(_tree);
        if (!_dragging)
        {
            var delta = point - _pressPoint;
            if (Math.Abs(delta.X) < DragThreshold && Math.Abs(delta.Y) < DragThreshold) return;
            if (!e.GetCurrentPoint(_tree).Properties.IsLeftButtonPressed)
            {
                Cancel();
                return;
            }

            _dragging = true;
            e.Pointer.Capture(_tree);
        }

        e.Handled = true;
        UpdateTarget(point);
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressedItem is not { } dragged) return;
        var wasDragging = _dragging;
        var (row, fraction) = RowAt(e.GetPosition(_tree));
        Cancel();

        if (wasDragging)
        {
            e.Handled = true;
            if (row?.DataContext is { } target) _panel()?.Drop(dragged, target, fraction);
        }
        else if (dragged is RequestItem request && e.InitialPressMouseButton == MouseButton.Left &&
                 ReferenceEquals(row?.DataContext, request))
        {
            _openRequest(request);
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_dragging || e.Key != Key.Escape) return;
        Cancel();
        e.Handled = true;
    }

    /// <summary>Ends any armed or active drag without dropping and clears its feedback.</summary>
    private void Cancel()
    {
        if (_pressedItem is null) return;
        var pointer = _pointer;
        var wasDragging = _dragging;
        _pressedItem = null;
        _pointer = null;
        _dragging = false;
        ShowIndicator(null, DropPosition.Into);
        _expandTimer.Stop();
        _scrollTimer.Stop();
        _expandCandidate = null;
        _tree.Cursor = null;
        if (wasDragging && ReferenceEquals(pointer?.Captured, _tree)) pointer!.Capture(null);
    }

    private void UpdateTarget(Point point)
    {
        _lastPoint = point;
        _scrollDirection = point.Y < EdgeZone ? -1 : point.Y > _tree.Bounds.Height - EdgeZone ? 1 : 0;
        if (_scrollDirection == 0) _scrollTimer.Stop();
        else if (!_scrollTimer.IsEnabled) _scrollTimer.Start();

        var (row, fraction) = RowAt(point);
        var plan = row?.DataContext is { } target && _pressedItem is { } dragged ? _panel()?.PlanDrop(dragged, target, fraction) : null;
        ShowIndicator(plan is null ? null : row, plan?.Position ?? DropPosition.Into);
        _tree.Cursor = plan is null ? _refusedCursor : _moveCursor;

        var item = plan?.Position == DropPosition.Into ? row?.FindAncestorOfType<TreeViewItem>() : null;
        if (item is { IsExpanded: false, ItemCount: > 0 })
        {
            if (!ReferenceEquals(item, _expandCandidate))
            {
                _expandCandidate = item;
                _expandTimer.Stop();
                _expandTimer.Start();
            }
        }
        else
        {
            _expandCandidate = null;
            _expandTimer.Stop();
        }
    }

    private void ExpandCandidate()
    {
        _expandTimer.Stop();
        if (_dragging && _expandCandidate is { } item) item.IsExpanded = true;
        _expandCandidate = null;
    }

    private void ScrollTowardEdge()
    {
        if (!_dragging || _scrollDirection == 0 ||
            _tree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } viewer)
        {
            _scrollTimer.Stop();
            return;
        }

        var maxY = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        viewer.Offset = viewer.Offset.WithY(Math.Clamp(viewer.Offset.Y + _scrollDirection * ScrollStep, 0, maxY));
        UpdateTarget(_lastPoint);
    }

    /// <summary>Shows the drop indicator on <paramref name="row"/>: a line along its top or
    /// bottom edge for before/after, an outline for into. A null row hides it.</summary>
    private void ShowIndicator(Control? row, DropPosition position)
    {
        if (!ReferenceEquals(_indicatorHost, row))
        {
            if (_indicatorHost is not null) AdornerLayer.SetAdorner(_indicatorHost, null);
            _indicatorHost = row;
            if (row is not null) AdornerLayer.SetAdorner(row, _indicator);
        }

        if (row is null) return;
        var accent = _tree.TryFindResource(AccentBrushKey, _tree.ActualThemeVariant, out var resource) ? resource as IBrush : null;
        var isLine = position != DropPosition.Into;
        _indicator.VerticalAlignment = position switch
        {
            DropPosition.Before => VerticalAlignment.Top,
            DropPosition.After => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Stretch
        };
        _indicator.Height = isLine ? 2 : double.NaN;
        _indicator.Background = isLine ? accent : null;
        _indicator.BorderBrush = isLine ? null : accent;
        _indicator.BorderThickness = new Thickness(isLine ? 0 : 1);
    }

    /// <summary>The navigator row under <paramref name="point"/> (tree coordinates) and how far
    /// down it the point is, from 0 (top) to 1 (bottom).</summary>
    private (Control? Row, double Fraction) RowAt(Point point)
    {
        var item = (_tree.InputHitTest(point) as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        var row = item is null ? null : RowOf(item);
        if (row is null || row.TranslatePoint(default, _tree) is not { } top || row.Bounds.Height <= 0) return (null, 0);

        var fraction = (point.Y - top.Y) / row.Bounds.Height;
        return fraction is >= 0 and <= 1 ? (row, fraction) : (null, 0);
    }

    /// <summary>The row (the item's own header content, a "nav-row" grid) of a tree item.</summary>
    private static Control? RowOf(TreeViewItem item) => item.GetVisualDescendants().OfType<Grid>()
        .FirstOrDefault(grid => grid.Classes.Contains("nav-row") && ReferenceEquals(grid.DataContext, item.DataContext));

    private static Control? RowFrom(Visual? source) =>
        source?.FindAncestorOfType<Grid>(includeSelf: true) is { } grid
            ? grid.Classes.Contains("nav-row") ? grid : RowFrom(grid.GetVisualParent())
            : null;

    private static bool IsInTextBox(object? source) =>
        source is TextBox || (source as Visual)?.FindAncestorOfType<TextBox>() is not null;
}
