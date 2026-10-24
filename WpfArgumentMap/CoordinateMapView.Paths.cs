using System.Windows;
using System.Windows.Media;
using ArgumentMap.CudaObj;

namespace WpfArgumentMap;

public sealed partial class CoordinateMapView
{
    internal CalculatedPaths? DisplayedPaths { get; private set; }
    internal CalculatedRoute? DisplayedRoute { get; private set; }
    public string RouteStatus { get; private set; } = "";
    private static readonly Pen RoutePen = MakePen("#E34A16", 4);
    private static readonly Pen RouteHalo = MakePen("#FFFFFF", 8);
    private static readonly Pen RouteEndpointOutline = MakePen("#FFFFFF", 2);

    internal string? CheckPathMap(CalculatedPaths paths)
    {
        var roads = paths.Map.Roads.GroupBy(road => road.RoadCode).ToArray();
        if (editor.Lines.Count != roads.Length || paths.Map.LinesWithoutSegments.Length != 0) return StaleRoute;
        foreach (var group in roads)
        {
            var line = editor.Lines.SingleOrDefault(line => line.Code == group.Key);
            var segments = group.OrderBy(road => road.RoadOrder).ToArray();
            if (line is null || line.Nodes.Count != segments.Length + 1) return StaleRoute;
            foreach (var segment in segments)
                if (line.Version != segment.Version || line.Nodes[segment.RoadOrder].X != segment.StartX || line.Nodes[segment.RoadOrder].Y != segment.StartY ||
                    line.Nodes[segment.RoadOrder + 1].X != segment.EndX || line.Nodes[segment.RoadOrder + 1].Y != segment.EndY ||
                    line.Properties.Speed != segment.Speed || line.Properties.PassInDirection != segment.PassInDirection ||
                    line.Properties.PassInOpposeDirection != segment.PassInOpposeDirection) return StaleRoute;
        }
        var crosses = crossEditor.Crosses.Where(cross => cross.CanTransfer).ToArray();
        if (crosses.Length != paths.Map.Crosses.Length) return StaleRoute;
        foreach (var expected in paths.Map.Crosses)
            if (!crosses.Any(c => c.Key.RoadCode1 == expected.RoadCode1 && c.Key.RoadCode2 == expected.RoadCode2 &&
                c.Key.Position.X2 / 2m == expected.BDLongitude && c.Key.Position.Y2 / 2m == expected.BDLatitude &&
                c.RoadOrder1 == expected.RoadOrder1 && c.RoadOrder2 == expected.RoadOrder2 && (int)c.State == expected.CrossState &&
                Math.Abs(c.Percent1 - (double)expected.Percent1) < 1e-9 && Math.Abs(c.Percent2 - (double)expected.Percent2) < 1e-9)) return StaleRoute;
        var positions = logicalNodes.Nodes.SelectMany(node => node.Positions).ToArray();
        if (positions.Length != paths.Map.Positions.Length) return StaleRoute;
        foreach (var expected in paths.Map.Positions)
        {
            var node = logicalNodes.Nodes.SingleOrDefault(node => node.Code == expected.LogicPositionID);
            if (node is null || node.X != expected.CenterX || node.Y != expected.CenterY ||
                !positions.Any(p => p.LogicalNodeCode == expected.LogicPositionID && p.RoadCode == expected.RoadCode &&
                    p.RoadOrder == expected.RoadOrder && p.X == expected.PositionX && p.Y == expected.PositionY && !p.IsChanged &&
                    Math.Abs(p.RoadPercent - (double)expected.RoadPercent) < 1e-9)) return StaleRoute;
        }
        return null;
    }

    private const string StaleRoute = "当前地图与路径快照不一致。请完成 K/J、重新导出并计算路径，再加载。";

    internal string? ShowCalculatedRoute(CalculatedPaths paths, int source, int target)
    {
        if (LocationBlockedReason is { } blocked) return blocked;
        if (CheckPathMap(paths) is { } mismatch) return mismatch;
        var route = paths.GetRoute(source, target);
        StopMapNavigation();
        DisplayedPaths = paths; DisplayedRoute = route;
        var a = paths.Graph.FpEntries[source]; var b = paths.Graph.FpEntries[target];
        RouteStatus = $"路径：{a.LogicPositionID} / {a.RoadCode} → {b.LogicPositionID} / {b.RoadCode}；耗时权重 {route.Cost:N0}。橙色为路径，绿点为起点，红点为终点。";
        var minX = route.Points.Min(point => (double)point.X); var maxX = route.Points.Max(point => (double)point.X);
        var minY = route.Points.Min(point => (double)point.Y); var maxY = route.Points.Max(point => (double)point.Y);
        var margin = Math.Max(4, Math.Max(maxX - minX, maxY - minY) * .1);
        fitToWindow = false;
        viewport.FitBounds(new Rect(minX - margin, minY - margin, maxX - minX + margin * 2, maxY - minY + margin * 2));
        Refresh();
        return null;
    }

    public void ClearCalculatedRoute()
    {
        DisplayedPaths = null; DisplayedRoute = null; RouteStatus = "";
        Refresh();
    }

    private void CheckDisplayedRoute()
    {
        if (DisplayedPaths is null) return;
        if (LocationBlockedReason is not null || CheckPathMap(DisplayedPaths) is not null)
        {
            DisplayedPaths = null; DisplayedRoute = null;
            RouteStatus = "路径高亮已清除；地图正在编辑、加载或已发生变化，请重新加载路径。";
        }
    }

    private void DrawCalculatedRoute(DrawingContext dc)
    {
        if (DisplayedRoute is not { } route) return;
        var points = route.Points.Select(point => ToScreen(new((double)point.X, (double)point.Y))).ToArray();
        for (var i = 1; i < points.Length; i++)
        {
            var start = points[i - 1]; var end = points[i];
            dc.DrawLine(RouteHalo, start, end); dc.DrawLine(RoutePen, start, end);
            var vector = end - start;
            if (vector.Length < 18) continue;
            var length = vector.Length;
            double first = 0, last = 1;
            if (!ClipAxis(start.X, vector.X, Plot.Left, Plot.Right, ref first, ref last) ||
                !ClipAxis(start.Y, vector.Y, Plot.Top, Plot.Bottom, ref first, ref last)) continue;
            start += vector * first;
            length *= last - first;
            vector.Normalize();
            var normal = new Vector(-vector.Y, vector.X);
            for (var distance = Math.Min(36, length / 2); distance < length; distance += 90)
            {
                var tip = start + vector * distance;
                dc.DrawLine(RoutePen, tip, tip - vector * 8 + normal * 5);
                dc.DrawLine(RoutePen, tip, tip - vector * 8 - normal * 5);
            }
        }
    }

    private void DrawRouteEndpoints(DrawingContext dc)
    {
        if (DisplayedRoute is not { } route) return;
        var start = ToScreen(new((double)route.Points[0].X, (double)route.Points[0].Y));
        var end = ToScreen(new((double)route.Points[^1].X, (double)route.Points[^1].Y));
        dc.DrawEllipse(Brushes.SeaGreen, RouteEndpointOutline, start, 6, 6);
        if (route.Points.Length > 1) dc.DrawEllipse(Brushes.Crimson, RouteEndpointOutline, end, 6, 6);
    }
}
