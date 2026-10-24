using System.Windows;
using System.Windows.Media;

namespace WpfArgumentMap;

public sealed partial class CoordinateMapView
{
    private Point navigationFrom, navigationTo;
    private TimeSpan? navigationStarted;
    private Point? locationMarker;
    private string? navigationCode;
    private static readonly Pen LocationPen = MakePen("#DB8218", 2);
    internal bool IsNavigating { get; private set; }
    internal static readonly TimeSpan NavigationDuration = TimeSpan.FromMilliseconds(900);

    internal string? LocationBlockedReason => IsSaving ? "正在保存或加载，请稍后再定位。" :
        IsPlacingLogicalNode || IsMovingLogicalNode || IsConnectingNodes || IsAreaMoveMode ||
        IsPastingLine || IsPastingArea || IsFlowDiagramImportActive ||
        editor.Mode is LineEditorMode.Ready or LineEditorMode.Drawing
            ? "请先完成或取消当前绘制、落点、移动、连接或导入操作，再定位；当前草稿已保留。" : null;

    // Read only: locate the node in the same snapshot that is currently drawn.
    // A failed lookup must not clear a selection, draft, or an existing animation.
    internal string? NavigateToLocation(MapLocationRequest request)
    {
        if (LocationBlockedReason is { } blocked) return blocked;
        var code = request.LogicalNodeCode?.Trim().ToUpperInvariant();
        var target = request.Coordinates;
        if (!string.IsNullOrEmpty(code))
        {
            if (target is not null) return "请选择按 LN 编码或按坐标定位。";
            var node = logicalNodes.Nodes.FirstOrDefault(n => string.Equals(n.Code, code, StringComparison.OrdinalIgnoreCase));
            if (node is null) return $"当前地图中找不到 LN {code}。请检查完整编码，或关闭此窗口后按 F4 刷新节点。";
            target = new Point((double)node.X, (double)node.Y);
            code = node.Code;
        }
        if (target is not { } point || !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            point.X < 0 || point.X > CoordinateViewport.WorldSize || point.Y < 0 || point.Y > CoordinateViewport.WorldSize)
            return "请输入 0–500000 范围内的 X、Y 坐标。";

        StopMapNavigation();
        ReleaseMouseCapture();
        dragPosition = lastPointer = lastLogicalNodePointer = null;
        PointerPosition = null;
        editor.Cancel();
        crossEditor.LeaveSelection();
        crossAction = false;
        flowImportAction = areaMoveAction = false;
        logicalNodeAction = true;
        logicalNodes.Leave();
        if (code is not null) logicalNodes.Select(code);
        fitToWindow = false;
        navigationCode = code;
        navigationFrom = Center;
        navigationTo = point;
        locationMarker = point;
        navigationStarted = null;
        IsNavigating = Center != point;
        logicalNodes.Notify(LocationMessage(IsNavigating ? "正在定位" : "已定位"));
        if (IsNavigating && IsLoaded) CompositionTarget.Rendering += OnNavigationFrame;
        Refresh();
        return null;
    }

    private string LocationMessage(string prefix) => FormattableString.Invariant(
        $"{prefix}{(navigationCode is null ? "坐标" : " LN " + navigationCode)}：X={navigationTo.X:0.########}, Y={navigationTo.Y:0.########}。") +
        (IsNavigating ? "拖动、滚轮或 Esc 可中断。" : "");

    private void OnNavigationFrame(object? sender, EventArgs e)
    {
        if (!IsNavigating || e is not RenderingEventArgs frame) return;
        navigationStarted ??= frame.RenderingTime;
        AdvanceMapNavigation(frame.RenderingTime - navigationStarted.Value);
    }

    // The rendering clock supplies elapsed time, independent of frame rate.
    internal void AdvanceMapNavigation(TimeSpan elapsed)
    {
        if (!IsNavigating) return;
        if (LocationBlockedReason is not null) { StopMapNavigation(); return; }
        var progress = Math.Clamp(elapsed.TotalMilliseconds / NavigationDuration.TotalMilliseconds, 0, 1);
        var eased = progress * progress * (3 - 2 * progress);
        viewport.SetCenter(progress >= 1 ? navigationTo : navigationFrom + (navigationTo - navigationFrom) * eased);
        if (progress >= 1)
        {
            DetachNavigation();
            // A stationary pointer may have entered the map when the dialog closed.
            // Do not let hover selection replace the requested node at arrival.
            lastPointer = null;
            if (navigationCode is not null) logicalNodes.Select(navigationCode);
            logicalNodes.Notify(LocationMessage("已定位"));
        }
        Refresh();
    }

    private void DetachNavigation()
    {
        CompositionTarget.Rendering -= OnNavigationFrame;
        IsNavigating = false;
        navigationStarted = null;
    }

    internal void StopMapNavigation()
    {
        if (IsNavigating)
            logicalNodes.Notify(FormattableString.Invariant($"已停止定位，当前中心 X={Center.X:0.########}, Y={Center.Y:0.########}。"));
        DetachNavigation();
        locationMarker = null;
        InvalidateVisual();
    }

    private void DrawLocationMarker(DrawingContext dc)
    {
        if (locationMarker is not { } world) return;
        var at = ToScreen(world);
        dc.DrawEllipse(null, LocationPen, at, 10, 10);
        dc.DrawLine(LocationPen, new Point(at.X - 16, at.Y), new Point(at.X - 6, at.Y));
        dc.DrawLine(LocationPen, new Point(at.X + 6, at.Y), new Point(at.X + 16, at.Y));
        dc.DrawLine(LocationPen, new Point(at.X, at.Y - 16), new Point(at.X, at.Y - 6));
        dc.DrawLine(LocationPen, new Point(at.X, at.Y + 6), new Point(at.X, at.Y + 16));
    }
}
