using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ArgumentMap.CudaObj;

namespace WpfArgumentMap;

public sealed partial class CoordinateMapView
{
    private CalculatedPaths? pickingPaths;
    private Action<int?, string>? projectionPicked;
    private string pickInstruction = "", routeStatusBeforePick = "";
    private Point? projectionMouseDown;
    private bool projectionDragged;
    private ContextMenu? projectionMenu;
    internal bool IsPickingPathProjection => pickingPaths is not null;

    internal string? BeginPathProjectionPick(CalculatedPaths paths, bool source, Action<int?, string> completed)
    {
        if (LocationBlockedReason is { } blocked) return blocked;
        if (CheckPathMap(paths) is { } stale) return stale;
        CancelPathProjectionPick(false);
        StopMapNavigation(); ReleaseMouseCapture();
        pickingPaths = paths; projectionPicked = completed;
        routeStatusBeforePick = RouteStatus;
        pickInstruction = $"选择路径{(source ? "起点" : "终点")}：点击 LN 在线路上的投影圆点；可拖动、滚轮缩放，Esc 取消。";
        RouteStatus = pickInstruction;
        Refresh(); Focus();
        return null;
    }

    internal void CancelPathProjectionPick(bool notify = true) => FinishPathProjectionPick(null, "已取消地图选择，原选择保留。", notify);

    private void FinishPathProjectionPick(int? row, string message, bool notify = true)
    {
        if (!IsPickingPathProjection) return;
        var callback = projectionPicked;
        pickingPaths = null; projectionPicked = null; projectionMouseDown = null;
        if (projectionMenu is { } menu) { projectionMenu = null; menu.IsOpen = false; }
        ReleaseMouseCapture();
        RouteStatus = DisplayedRoute is null ? "" : routeStatusBeforePick;
        Refresh();
        if (notify) callback?.Invoke(row, message);
    }

    private void CheckPathProjectionPick()
    {
        if (pickingPaths is not { } paths) return;
        if (LocationBlockedReason is { } blocked) FinishPathProjectionPick(null, blocked);
        else if (CheckPathMap(paths) is { } stale) FinishPathProjectionPick(null, stale);
    }

    internal int[] PathProjectionHits(Point screen)
    {
        if (pickingPaths is not { } paths || !Plot.Contains(screen)) return [];
        var hits = paths.Graph.FpEntries.Select((entry, row) =>
        {
            var point = ToScreen(new((double)entry.PositionX!.Value, (double)entry.PositionY!.Value));
            return (Row: row, Distance: (point - screen).Length, Visible: Plot.Contains(point));
        }).Where(hit => hit.Visible && hit.Distance <= 10).OrderBy(hit => hit.Distance).ThenBy(hit => hit.Row).ToArray();
        if (hits.Length == 0) return [];
        // Distinct nearby points select the nearest; overlapping projections need an explicit choice.
        return hits.Where(hit => hit.Distance <= hits[0].Distance + .75).Select(hit => hit.Row).ToArray();
    }

    internal void PickPathProjectionAt(Point screen)
    {
        CheckPathProjectionPick();
        if (pickingPaths is not { } paths) return;
        var hits = PathProjectionHits(screen);
        if (hits.Length == 0) { RouteStatus = "这里没有 LN 投影点。" + pickInstruction; Refresh(); return; }
        if (hits.Length == 1) { FinishPathProjectionPick(hits[0], "已选中线路投影点。"); return; }
        if (projectionMenu is { } old) old.IsOpen = false;
        var menu = new ContextMenu { PlacementTarget = this };
        projectionMenu = menu;
        menu.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; CancelPathProjectionPick(); } };
        foreach (var row in hits)
        {
            var entry = paths.Graph.FpEntries[row];
            var item = new MenuItem { Header = $"LN {entry.LogicPositionID} · {entry.RoadCode} 第 {entry.RoadOrder} 段 · ({entry.PositionX}, {entry.PositionY})" };
            item.Click += (_, _) =>
            {
                CheckPathProjectionPick();
                if (ReferenceEquals(pickingPaths, paths)) FinishPathProjectionPick(row, "已选中线路投影点。");
            };
            menu.Items.Add(item);
        }
        RouteStatus = "此处有多个 LN 投影，请在列表中选择具体线路位置。Esc 取消。";
        Refresh(); menu.IsOpen = true;
    }

    internal void BeginPathProjectionGesture(Point screen)
    {
        if (!IsPickingPathProjection || !Plot.Contains(screen) || !CaptureMouse()) return;
        projectionMouseDown = dragPosition = screen; projectionDragged = false; Cursor = Cursors.Hand;
    }

    internal void MovePathProjectionGesture(Point screen)
    {
        if (projectionMouseDown is { } down && (screen - down).Length >= 4) projectionDragged = true;
    }

    internal bool EndPathProjectionGesture(Point screen)
    {
        if (projectionMouseDown is null) return false;
        MovePathProjectionGesture(screen);
        var dragged = projectionDragged;
        projectionMouseDown = null; ReleaseMouseCapture();
        if (!dragged) PickPathProjectionAt(screen);
        return true;
    }

    private void DrawPathProjectionChoices(DrawingContext dc)
    {
        if (pickingPaths is not { } paths) return;
        var hover = lastPointer is { } pointer ? PathProjectionHits(pointer).ToHashSet() : [];
        for (var row = 0; row < paths.Graph.FpEntries.Length; row++)
        {
            var entry = paths.Graph.FpEntries[row];
            var point = ToScreen(new((double)entry.PositionX!.Value, (double)entry.PositionY!.Value));
            if (!Plot.Contains(point)) continue;
            dc.DrawEllipse(hover.Contains(row) ? Brushes.Orange : Brushes.White, RoutePen, point, hover.Contains(row) ? 7 : 5, hover.Contains(row) ? 7 : 5);
        }
    }
}
