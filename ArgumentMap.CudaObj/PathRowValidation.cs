namespace ArgumentMap.CudaObj;

/// <summary>Checks reachability, shortest-path inequalities and predecessor trees before any row is published.</summary>
public static class PathRowValidation
{
    public static void Validate(PathGraph graph, int source, PathRow row)
    {
        var count = graph.Nodes.Length;
        if (row.Distances.Length != count || row.Predecessors.Length != count ||
            row.Distances[source] != 0 || row.Predecessors[source] != -2)
            throw new InvalidOperationException("路径结果行长度或起点标记错误。");
        for (var node = 0; node < count; node++)
        {
            var distance = row.Distances[node];
            if (distance < 0) throw new InvalidOperationException("路径耗时为负数。");
            if (distance == long.MaxValue)
            {
                if (row.Predecessors[node] != -1) throw new InvalidOperationException("不可达节点的前驱标记错误。");
                continue;
            }
            if (node != source)
            {
                var previous = row.Predecessors[node];
                if ((uint)previous >= (uint)count || row.Distances[previous] == long.MaxValue ||
                    !graph.Edges[previous].Any(e => e.To == node && e.Cost <= long.MaxValue - row.Distances[previous] &&
                        row.Distances[previous] + e.Cost == distance))
                    throw new InvalidOperationException($"节点 {node} 的前驱与通行规则/路径耗时不匹配。");
            }
            foreach (var edge in graph.Edges[node])
            {
                if (row.Distances[edge.To] == long.MaxValue && edge.Cost >= long.MaxValue - distance)
                    throw new OverflowException("可达节点的累计耗时无法用 Int64 表示，不能将其误标为不可达。");
                if (edge.Cost < long.MaxValue - distance && row.Distances[edge.To] > distance + edge.Cost)
                    throw new InvalidOperationException($"节点 {edge.To} 的路径不是最短路径。");
            }
        }
        var finished = new bool[count];
        finished[source] = true;
        var visit = new int[count];
        for (var i = 0; i < count; i++)
        {
            if (row.Distances[i] == long.MaxValue || finished[i]) continue;
            var chain = new List<int>();
            var cursor = i;
            while (!finished[cursor])
            {
                if (visit[cursor] == i + 1) throw new InvalidOperationException("前驱链形成环，已停止发布。");
                visit[cursor] = i + 1;
                chain.Add(cursor);
                cursor = row.Predecessors[cursor];
                if ((uint)cursor >= (uint)count) throw new InvalidOperationException("前驱链未到达起点。");
            }
            foreach (var node in chain) finished[node] = true;
        }
    }

    public static void ValidateFpTargets(PathGraph graph, int source, PathRow row)
    {
        // The matrix is indexed by physical FP associations, not deduplicated LN IDs.
        // Non-FP graph nodes can legitimately be unreachable and retain -1.
        foreach (var target in graph.FpEntries)
            if (row.Distances[target.NodeIndex] == long.MaxValue || row.Predecessors[target.NodeIndex] == -1)
                throw new InvalidOperationException($"路径结果与连通性检查不一致：起点索引 {source} 到 LN {target.LogicPositionID} ，线路 {target.RoadCode} 第 {target.RoadOrder} 段的关联位置不可达；已停止发布。");
    }
}
