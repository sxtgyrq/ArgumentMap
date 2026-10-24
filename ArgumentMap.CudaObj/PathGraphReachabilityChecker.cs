using System.Globalization;

namespace ArgumentMap.CudaObj;

public sealed record ConnectivityPoint(string Kind, int NodeIndex, string RoadCode, int RoadOrder,
    decimal RoadPercent, string? LogicPositionID, decimal? CenterX, decimal? CenterY,
    decimal? PositionX, decimal? PositionY);
public sealed record ConnectivityIssue(ConnectivityPoint From, ConnectivityPoint To, string Message);
public sealed record ConnectivityReport(bool IsConnected, int ComponentCount, ConnectivityIssue[] Issues);

public sealed class ConnectivityException(ConnectivityReport report) : InvalidOperationException("LN 关联点及线路起点的有向连通性检查未通过，未开始路径计算。")
{
    public ConnectivityReport Report { get; } = report;
}

public sealed class PathGraphConnectivityException(ConnectivityReport report)
    : InvalidOperationException("旧版线路搜索通过，但实际路径图中的具体 LN 关联位置不互通；未开始路径计算，也未发布结果。")
{
    public ConnectivityReport Report { get; } = report;
}

// Production verifies only the FP associations in the actual output graph, after the
// legacy road-limit check. Road-start mutual reachability remains diagnostic-only.
public static class PathGraphReachabilityChecker
{
    /// <summary>Check every FP association and every road's geometric start, including roads without LN.</summary>
    public static ConnectivityReport Check(PublishedMap map) => Check(PathGraphBuilder.BuildForConnectivity(map));

    /// <summary>All FP associations and recorded road starts must belong to one strongly connected component.</summary>
    public static ConnectivityReport Check(PathGraph graph)
    {
        GraphValidation.Validate(graph);
        var count = graph.Nodes.Length;
        var reverse = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
        for (var i = 0; i < count; i++)
            foreach (var edge in graph.Edges[i]) reverse[edge.To].Add(i);

        // Iterative Kosaraju avoids stack overflow on large maps.
        var seen = new bool[count];
        var finish = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            if (seen[i]) continue;
            var stack = new Stack<(int Node, int Next)>();
            seen[i] = true;
            stack.Push((i, 0));
            while (stack.TryPop(out var item))
            {
                if (item.Next == graph.Edges[item.Node].Length) { finish.Add(item.Node); continue; }
                stack.Push((item.Node, item.Next + 1));
                var next = graph.Edges[item.Node][item.Next].To;
                if (!seen[next]) { seen[next] = true; stack.Push((next, 0)); }
            }
        }
        var components = Enumerable.Repeat(-1, count).ToArray();
        var component = 0;
        for (var i = finish.Count - 1; i >= 0; i--)
        {
            var node = finish[i];
            if (components[node] != -1) continue;
            var stack = new Stack<int>();
            stack.Push(node);
            components[node] = component;
            while (stack.TryPop(out var current))
                foreach (var next in reverse[current])
                    if (components[next] == -1) { components[next] = component; stack.Push(next); }
            component++;
        }

        // Keep FP diagnostics first and preserve their order. Road starts are separate check
        // points, never fake FP entries or new rows in the published path matrix.
        var targets = graph.FpEntries.Select(fp => new ConnectivityPoint("FP", fp.NodeIndex, fp.RoadCode,
            fp.RoadOrder, fp.RoadPercent, fp.LogicPositionID, fp.CenterX, fp.CenterY, fp.PositionX, fp.PositionY))
            .Concat(graph.RoadStarts.OrderBy(start => start.RoadCode, StringComparer.Ordinal)
                .Select(start => new ConnectivityPoint("RoadStart", start.NodeIndex, start.RoadCode,
                    0, 0, null, null, null, start.X, start.Y))).ToArray();
        var targetComponents = targets.Select(target => components[target.NodeIndex]).Distinct().Count();
        if (targetComponents == 1) return new(true, 1, []);
        var forwardReach = Reach(targets[0].NodeIndex, i => graph.Edges[i].Select(e => e.To), count);
        var backwardReach = Reach(targets[0].NodeIndex, i => reverse[i], count);
        var issues = new List<ConnectivityIssue>();
        for (var i = 1; i < targets.Length; i++)
        {
            if (!forwardReach[targets[i].NodeIndex]) issues.Add(new(targets[0], targets[i], Describe(targets[0], targets[i])));
            if (!backwardReach[targets[i].NodeIndex]) issues.Add(new(targets[i], targets[0], Describe(targets[i], targets[0])));
        }
        return new(false, targetComponents, issues.ToArray());
    }

    private static bool[] Reach(int start, Func<int, IEnumerable<int>> edges, int count)
    {
        var visited = new bool[count];
        var stack = new Stack<int>();
        stack.Push(start);
        visited[start] = true;
        while (stack.TryPop(out var node))
            foreach (var next in edges(node))
                if (!visited[next]) { visited[next] = true; stack.Push(next); }
        return visited;
    }

    internal static string Describe(ConnectivityPoint from, ConnectivityPoint to)
    {
        static string Point(decimal? x, decimal? y) => x.HasValue && y.HasValue
            ? $"(X={x.Value.ToString("0.############################", CultureInfo.InvariantCulture)}, Y={y.Value.ToString("0.############################", CultureInfo.InvariantCulture)})"
            : "未提供";
        static string Label(string role, ConnectivityPoint point) => point.Kind == "RoadStart"
            ? $"    {role}：线路 {point.RoadCode} 的起点，坐标 {Point(point.PositionX, point.PositionY)}，第 0 段，比例 0"
            : $"    {role}：LN {point.LogicPositionID} ，中心 {Point(point.CenterX, point.CenterY)}" + Environment.NewLine +
              $"          线路 {point.RoadCode} 第 {point.RoadOrder} 段，关联点 {Point(point.PositionX, point.PositionY)}，比例 {point.RoadPercent.ToString("0.######", CultureInfo.InvariantCulture)}";
        return "无法到达：" + Environment.NewLine +
            Label("起点", from) + Environment.NewLine + Label("终点", to);
    }
}
