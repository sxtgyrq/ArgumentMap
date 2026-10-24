namespace ArgumentMap.CudaObj;

// Nodes, edges and FP order form one immutable calculation snapshot. Do not mutate their arrays.
public sealed record PathNode(string Kind, string RoadCode, int RoadOrder, decimal Percent, string? LogicPositionID);
public sealed record GraphEdge(int To, long Cost);
public sealed record FpEntry(string LogicPositionID, string RoadCode, int RoadOrder, decimal RoadPercent, int NodeIndex)
{
    // Keep the LN center separate from its projection onto each road. One LN can
    // have several FP associations with different positions on their respective roads.
    public decimal? CenterX { get; init; }
    public decimal? CenterY { get; init; }
    public decimal? PositionX { get; init; }
    public decimal? PositionY { get; init; }
}
public sealed record RoadStartEntry(string RoadCode, int X, int Y, int NodeIndex);
public sealed record PathGraph(PathNode[] Nodes, GraphEdge[][] Edges, int[] FpOrder, FpEntry[] FpEntries)
{
    // Connectivity-only vertices. The path-output graph keeps its original FP/Cross layout.
    public RoadStartEntry[] RoadStarts { get; init; } = [];
}
public sealed record PathRow(long[] Distances, int[] Predecessors);

public interface IPathSolver : IDisposable
{
    string Name { get; }
    PathRow Solve(PathGraph graph, int source, CancellationToken cancellationToken = default);
}

public interface IBatchedPathSolver : IPathSolver
{
    PathRow[] SolveBatch(PathGraph graph, int[] sources, CancellationToken cancellationToken = default);
}

public static class GraphValidation
{
    public static void Validate(PathGraph graph)
    {
        if (graph.Nodes.Length == 0 || graph.Edges.Length != graph.Nodes.Length ||
            graph.RoadStarts is null || graph.FpOrder.Length == 0 && graph.RoadStarts.Length == 0 ||
            graph.FpEntries.Length != graph.FpOrder.Length)
            throw new InvalidOperationException("计算图或检查点索引为空/数量不一致。");
        for (var i = 0; i < graph.Edges.Length; i++)
        {
            var destinations = new HashSet<int>();
            foreach (var edge in graph.Edges[i])
                if (edge.To < 0 || edge.To >= graph.Nodes.Length || edge.Cost < 0 || edge.Cost == long.MaxValue ||
                    !destinations.Add(edge.To))
                    throw new InvalidOperationException($"图节点 {i} 含非法/重复边或无法表示的耗时。");
        }
        for (var i = 0; i < graph.FpOrder.Length; i++)
            if (graph.FpOrder[i] < 0 || graph.FpOrder[i] >= graph.Nodes.Length || graph.FpEntries[i].NodeIndex != graph.FpOrder[i])
                throw new InvalidOperationException($"FP 索引 {i} 无效。");
        var roadCodes = new HashSet<string>(StringComparer.Ordinal);
        var startIndices = new HashSet<int>();
        foreach (var start in graph.RoadStarts)
        {
            if (start is null || string.IsNullOrWhiteSpace(start.RoadCode) || !roadCodes.Add(start.RoadCode) ||
                start.X is < 0 or > 500_000 || start.Y is < 0 or > 500_000 ||
                start.NodeIndex < 0 || start.NodeIndex >= graph.Nodes.Length || !startIndices.Add(start.NodeIndex))
                throw new InvalidOperationException("线路起点索引、编码或坐标无效/重复。");
            var node = graph.Nodes[start.NodeIndex];
            if (node.Kind != "RoadStart" || node.RoadCode != start.RoadCode || node.RoadOrder != 0 ||
                node.Percent != 0 || node.LogicPositionID is not null)
                throw new InvalidOperationException("线路起点索引与节点信息不一致。");
        }
        if (graph.Nodes.Count(node => node.Kind == "RoadStart") != graph.RoadStarts.Length)
            throw new InvalidOperationException("存在未登记的线路起点节点。");
    }
}
