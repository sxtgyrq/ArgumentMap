namespace ArgumentMap.CudaObj;

/// <summary>CPU reference for the legacy minimum-remaining-time propagation phases.</summary>
public sealed class CpuPathSolver : IPathSolver
{
    public string Name => "CPU / Int64 remaining-time propagation";

    public PathRow Solve(PathGraph graph, int source, CancellationToken cancellationToken = default)
    {
        GraphValidation.Validate(graph);
        if ((uint)source >= (uint)graph.Nodes.Length) throw new ArgumentOutOfRangeException(nameof(source));
        cancellationToken.ThrowIfCancellationRequested();
        var distances = Enumerable.Repeat(long.MaxValue, graph.Nodes.Length).ToArray();
        var previous = Enumerable.Repeat(-1, graph.Nodes.Length).ToArray();
        var passed = new bool[graph.Nodes.Length];
        var remaining = graph.Edges.Select(edges => edges.Select(edge => edge.Cost).ToArray()).ToArray();
        var arrivals = new int[graph.Nodes.Length];
        long elapsed = 0;
        distances[source] = 0;
        previous[source] = -2;
        passed[source] = true;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Old CalculateMinStep: reduce active edge timers, not node distances.
            long step = long.MaxValue;
            for (var from = 0; from < graph.Nodes.Length; from++)
            {
                if (!passed[from]) continue;
                for (var edge = 0; edge < graph.Edges[from].Length; edge++)
                    if (!passed[graph.Edges[from][edge].To]) step = Math.Min(step, remaining[from][edge]);
            }
            if (step == long.MaxValue) break;
            if (step >= long.MaxValue - elapsed)
                throw new OverflowException("可达节点的最小累计耗时超出 Int64 可表示范围，计算已停止。");
            elapsed += step;
            Array.Fill(arrivals, int.MaxValue);
            // Old Reduce: all active movements consume the same elapsed time.
            for (var from = 0; from < graph.Nodes.Length; from++)
            {
                if (!passed[from]) continue;
                for (var edge = 0; edge < graph.Edges[from].Length; edge++)
                {
                    var target = graph.Edges[from][edge].To;
                    if (passed[target]) continue;
                    remaining[from][edge] -= step;
                    if (remaining[from][edge] == 0) arrivals[target] = Math.Min(arrivals[target], from);
                }
            }
            // Old Copy: commit simultaneously reached points after the input phase.
            // An arrival can only use a previously passed parent, including at time zero.
            for (var node = 0; node < graph.Nodes.Length; node++)
                if (arrivals[node] != int.MaxValue)
                {
                    passed[node] = true;
                    distances[node] = elapsed;
                    previous[node] = arrivals[node];
                }
        }
        return new(distances, previous);
    }

    public void Dispose() { }
}
