using System.Security.Cryptography;
using System.Text.Json;

namespace ArgumentMap.CudaObj;

public readonly record struct RoutePoint(decimal X, decimal Y);
public sealed record CalculatedRoute(int SourceRow, int TargetRow, int[] NodeIndices, RoutePoint[] Points, long Cost);

/// <summary>Reads and validates published results; never calculates a replacement route.</summary>
public sealed class CalculatedPaths
{
    public PublishedMap Map { get; }
    public PathGraph Graph { get; }
    private readonly int[] matrix;
    private CalculatedPaths(PublishedMap map, PathGraph graph, int[] predecessors)
        => (Map, Graph, matrix) = (map, graph, predecessors);

    public static CalculatedPaths Read(string mapDirectory, string resultDirectory)
    {
        PathCalculation.EnsureSafePath(Path.GetFullPath(resultDirectory));
        var map = PublishedMapReader.Read(mapDirectory);
        var manifestPath = Path.Combine(resultDirectory, "path-manifest.json");
        PathCalculation.EnsureSafePath(Path.GetFullPath(manifestPath));
        var manifestBytes = File.ReadAllBytes(manifestPath);
        using var manifest = JsonDocument.Parse(manifestBytes);
        var root = manifest.RootElement;
        if (root.GetProperty("FormatVersion").GetInt32() != 1 ||
            !root.TryGetProperty("Algorithm", out var algorithm) || algorithm.GetString() != "LegacyRemainingTimePropagation.v1")
            throw new InvalidDataException("请先用新版旧式传播算法重新计算路径，再加载结果。");
        if (root.GetProperty("SourceManifestSha256").GetString() != map.ManifestSha256)
            throw new InvalidDataException("路径结果与地图导出不是同一份快照，请重新计算路径。");
        var expectedNames = new[] { "fpOrder.json", "resultommm22x.txt", "path-index.json" };
        var files = root.GetProperty("Files").EnumerateArray().ToArray();
        if (files.Length != expectedNames.Length) throw new InvalidDataException("路径结果清单不完整。");
        var contents = new Dictionary<string, byte[]>();
        foreach (var name in expectedNames)
        {
            var entries = files.Where(file => file.GetProperty("Path").GetString() == name).ToArray();
            if (entries.Length != 1) throw new InvalidDataException("路径文件清单重复或缺失：" + name);
            var path = Path.Combine(resultDirectory, name);
            PathCalculation.EnsureSafePath(Path.GetFullPath(path));
            var bytes = File.ReadAllBytes(path);
            if (bytes.LongLength != entries[0].GetProperty("Bytes").GetInt64() ||
                !Convert.ToHexString(SHA256.HashData(bytes)).Equals(entries[0].GetProperty("Sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("路径文件校验失败，请重新计算：" + name);
            contents.Add(name, bytes);
        }
        var graph = PathGraphBuilder.Build(map);
        using var index = JsonDocument.Parse(contents["path-index.json"]);
        var nodes = index.RootElement.GetProperty("Nodes").Deserialize<PathNode[]>();
        var entriesFp = index.RootElement.GetProperty("FpEntries").Deserialize<FpEntry[]>();
        var edges = index.RootElement.GetProperty("Edges").Deserialize<GraphEdge[][]>();
        var fp = JsonSerializer.Deserialize<int[]>(contents["fpOrder.json"]);
        var predecessors = JsonSerializer.Deserialize<int[]>(contents["resultommm22x.txt"]);
        if (index.RootElement.GetProperty("SourceManifestSha256").GetString() != map.ManifestSha256 ||
            nodes is null || !nodes.SequenceEqual(graph.Nodes) || entriesFp is null || !entriesFp.SequenceEqual(graph.FpEntries) ||
            edges is null || edges.Length != graph.Edges.Length || edges.Where((row, i) => row is null || !row.SequenceEqual(graph.Edges[i])).Any() ||
            fp is null || !fp.SequenceEqual(graph.FpOrder) || predecessors is null ||
            predecessors.LongLength != (long)graph.Nodes.Length * graph.FpOrder.Length ||
            root.GetProperty("NodeCount").GetInt32() != graph.Nodes.Length || root.GetProperty("FpCount").GetInt32() != graph.FpOrder.Length)
            throw new InvalidDataException("路径索引、矩阵尺寸或线路位置与地图快照不一致。");
        var result = new CalculatedPaths(map, graph, predecessors);
        // Validate the stored matrix itself, including shortest-path inequalities.
        // No solver is invoked, and no incorrect result is silently recalculated.
        for (var row = 0; row < fp.Length; row++) result.ValidateRow(row);
        if (!File.ReadAllBytes(manifestPath).AsSpan().SequenceEqual(manifestBytes) ||
            PublishedMapReader.Read(mapDirectory).ManifestSha256 != map.ManifestSha256)
            throw new IOException("加载期间结果或地图发生变化，请等待计算结束后重新加载。");
        return result;
    }

    private void ValidateRow(int rowIndex)
    {
        var n = Graph.Nodes.Length;
        var source = Graph.FpOrder[rowIndex];
        var row = matrix.AsSpan(checked(rowIndex * n), n).ToArray();
        var distances = Enumerable.Repeat(long.MaxValue, n).ToArray();
        var finished = new bool[n];
        var visiting = new bool[n];
        if (row[source] != -2) throw new InvalidDataException("路径起点标记错误。");
        distances[source] = 0; finished[source] = true;
        for (var node = 0; node < n; node++)
        {
            if (row[node] == -1) { finished[node] = true; continue; }
            var chain = new List<int>();
            var current = node;
            while (!finished[current])
            {
                if (visiting[current] || row[current] < 0 || row[current] >= n)
                    throw new InvalidDataException("路径前驱越界、成环或未到达起点。");
                visiting[current] = true; chain.Add(current); current = row[current];
            }
            for (var i = chain.Count - 1; i >= 0; i--)
            {
                current = chain[i];
                var parent = row[current];
                var edge = Graph.Edges[parent].SingleOrDefault(edge => edge.To == current)
                    ?? throw new InvalidDataException("路径使用了不存在或禁止通行的边。");
                if (distances[parent] == long.MaxValue || edge.Cost >= long.MaxValue - distances[parent])
                    throw new InvalidDataException("路径前驱未到达起点或累计耗时溢出。");
                distances[current] = distances[parent] + edge.Cost;
                finished[current] = true; visiting[current] = false;
            }
        }
        var value = new PathRow(distances, row);
        PathRowValidation.Validate(Graph, source, value);
        PathRowValidation.ValidateFpTargets(Graph, source, value);
    }

    public CalculatedRoute GetRoute(int sourceRow, int targetRow)
    {
        if ((uint)sourceRow >= Graph.FpOrder.Length || (uint)targetRow >= Graph.FpOrder.Length)
            throw new ArgumentOutOfRangeException(nameof(sourceRow));
        var source = Graph.FpOrder[sourceRow]; var current = Graph.FpOrder[targetRow];
        var indices = new List<int>();
        for (var remaining = Graph.Nodes.Length; ; remaining--)
        {
            if (remaining == 0 || (uint)current >= Graph.Nodes.Length) throw new InvalidDataException("路径前驱无效。");
            indices.Add(current);
            if (current == source) break;
            current = matrix[sourceRow * Graph.Nodes.Length + current];
            if (current == -1) throw new InvalidDataException("所选的两个线路关联位置不可达。");
        }
        indices.Reverse();
        var points = new List<RoutePoint>();
        void Add(RoutePoint point) { if (points.Count == 0 || points[^1] != point) points.Add(point); }
        Add(Location(Graph.Nodes[source]));
        long cost = 0;
        for (var i = 1; i < indices.Count; i++)
        {
            var from = Graph.Nodes[indices[i - 1]]; var to = Graph.Nodes[indices[i]];
            cost = checked(cost + Graph.Edges[indices[i - 1]].Single(edge => edge.To == indices[i]).Cost);
            if (from.RoadCode == to.RoadCode)
            {
                var forward = from.RoadOrder <= to.RoadOrder;
                for (var order = from.RoadOrder; order != to.RoadOrder; order += forward ? 1 : -1)
                {
                    var road = Map.Roads.Single(r => r.RoadCode == from.RoadCode && r.RoadOrder == order);
                    Add(forward ? new(road.EndX, road.EndY) : new(road.StartX, road.StartY));
                }
            }
            else if (Location(from) != Location(to)) throw new InvalidDataException("换线位置不一致。");
            Add(Location(to));
        }
        return new(sourceRow, targetRow, indices.ToArray(), points.ToArray(), cost);
    }

    private RoutePoint Location(PathNode node)
    {
        if (node.Kind == "FP")
        {
            var p = Map.Positions.Single(p => p.LogicPositionID == node.LogicPositionID && p.RoadCode == node.RoadCode && p.RoadOrder == node.RoadOrder);
            return new(p.PositionX, p.PositionY);
        }
        var points = Map.Crosses.Where(c => c.RoadCode1 == node.RoadCode && c.RoadOrder1 == node.RoadOrder && c.Percent1 == node.Percent ||
            c.RoadCode2 == node.RoadCode && c.RoadOrder2 == node.RoadOrder && c.Percent2 == node.Percent)
            .Select(c => new RoutePoint(c.BDLongitude, c.BDLatitude)).Distinct().ToArray();
        if (points.Length != 1) throw new InvalidDataException("Cross 位置无法唯一还原。");
        return points[0];
    }
}
