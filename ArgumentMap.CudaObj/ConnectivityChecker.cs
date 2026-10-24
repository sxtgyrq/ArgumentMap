namespace ArgumentMap.CudaObj;

/// <summary>Independent implementation of AppCheckConnection's road-limit search; no legacy binaries.</summary>
public static class ConnectivityChecker
{
    public const string Policy = "AppCheckConnection.RoadLimit.Association.v2";
    public const int MaximumRounds = 10000;

    public static ConnectivityReport Check(PublishedMap map, CancellationToken cancellationToken = default)
    {
        var search = new RoadLimitSearch(map);
        var points = map.Positions.OrderBy(p => p.LogicPositionID, StringComparer.Ordinal)
            .ThenBy(p => p.RoadCode, StringComparer.Ordinal).ThenBy(p => p.RoadOrder).ToArray();
        if (points.Length == 0)
            throw new MapValidationException(["旧版连通性检查需要至少一个 LN 关联点作为参照；当前地图没有 LN 关联，不能判定通过。",
                .. search.Roads.Values.Select(r => $"待检查线路 {r[0].RoadCode} ，起点 (X={r[0].StartX}, Y={r[0].StartY})；缺少参照 LN。")]);
        var success = new Dictionary<(string Node, string Road, int Order), PublishedPosition>();
        var reference = points[0];
        var issues = new List<ConnectivityIssue>();
        for (var i = 1; i < points.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = points[i];
            if (success.Count != 0) reference = Nearest(success.Values, candidate.CenterX, candidate.CenterY);
            var outgoing = search.FromPosition(candidate, reference, cancellationToken);
            var incoming = search.FromPosition(reference, candidate, cancellationToken);
            if (outgoing && incoming)
            {
                success.TryAdd(Key(candidate), candidate);
                success.TryAdd(Key(reference), reference);
            }
            else
            {
                if (!outgoing) Add(Position(candidate), Position(reference));
                if (!incoming) Add(Position(reference), Position(candidate));
            }
        }
        // Old CheckM(fp, roadCode, 10000) checks road start -> FP, not the return direction.
        foreach (var road in search.Roads.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (success.Count != 0) reference = Nearest(success.Values, road[0].StartX, road[0].StartY);
            if (!search.FromRoad(road[0].RoadCode, reference, cancellationToken))
                Add(new("RoadStart", -1, road[0].RoadCode, 0, 0, null, null, null, road[0].StartX, road[0].StartY), Position(reference));
        }
        foreach (var line in map.LinesWithoutSegments)
        {
            if (!line.X.HasValue)
                throw new MapValidationException($"线路 {line.RoadCode} 没有节点，无法取得起点坐标；请先清理空线路并重新导出。");
            if (success.Count != 0) reference = Nearest(success.Values, line.X.Value, line.Y!.Value);
            Add(new("RoadStart", -1, line.RoadCode, 0, 0, null, null, null, line.X, line.Y), Position(reference));
        }
        return new(issues.Count == 0, 0, issues.ToArray());

        void Add(ConnectivityPoint from, ConnectivityPoint to)
        {
            var message = PathGraphReachabilityChecker.Describe(from, to);
            if (map.Positions.Count(p => p.LogicPositionID == to.LogicPositionID) > 1)
                message += Environment.NewLine + "          目标为上述具体线路关联位置；同一 LN 的其他位置不能代替。";
            issues.Add(new(from, to, message));
        }
    }

    public static bool CanReach(PublishedMap map, PublishedPosition from, PublishedPosition target,
        CancellationToken cancellationToken = default) => new RoadLimitSearch(map).FromPosition(from, target, cancellationToken);

    private static (string Node, string Road, int Order) Key(PublishedPosition p) => (p.LogicPositionID, p.RoadCode, p.RoadOrder);

    private static ConnectivityPoint Position(PublishedPosition p) => new("FP", -1, p.RoadCode, p.RoadOrder,
        p.RoadPercent, p.LogicPositionID, p.CenterX, p.CenterY, p.PositionX, p.PositionY);

    // Preserve nearest-confirmed-FP selection, using this project's planar X/Y coordinates.
    private static PublishedPosition Nearest(IEnumerable<PublishedPosition> points, decimal x, decimal y) =>
        points.OrderBy(p => (p.CenterX-x)*(p.CenterX-x)+(p.CenterY-y)*(p.CenterY-y)).First();

    private sealed class RoadLimitSearch
    {
        public Dictionary<string, PublishedRoad[]> Roads { get; }
        public RoadLimitSearch(PublishedMap map)
        {
            PublishedMapReader.ValidateMap(map);
            Roads = map.Roads.GroupBy(r => r.RoadCode, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.OrderBy(r => r.RoadOrder).ToArray(), StringComparer.Ordinal);
        }
        public bool FromPosition(PublishedPosition source, PublishedPosition target, CancellationToken token)
        {
            var limit = Roads[source.RoadCode][source.RoadOrder].PassInOpposeDirection == 0
                ? source.RoadOrder + (double)source.RoadPercent : 0;
            return Search(source.RoadCode, limit, target, token);
        }
        public bool FromRoad(string road, PublishedPosition target, CancellationToken token) => Search(road, 0, target, token);

        private bool Search(string road, double limit, PublishedPosition target, CancellationToken token)
        {
            var reached = new Dictionary<string, (double Limit, int Round)>(StringComparer.Ordinal) { [road] = (limit, 0) };
            for (var round = 0; round < MaximumRounds; round++)
            {
                token.ThrowIfCancellationRequested();
                var pending = reached.Where(p => p.Value.Round == round).Select(p => p.Key).ToArray();
                if (pending.Length == 0) return false;
                foreach (var current in pending)
                {
                    var currentLimit = reached[current].Limit;
                    // GetCrosses collects transitions before applying any improved limits.
                    var next = new List<(string Road, double Limit)>();
                    foreach (var segment in Roads[current])
                        foreach (var cross in segment.Cross1.Concat(segment.Cross2))
                        {
                            if (cross.CrossState is 1 or 3)
                                Collect(cross.RoadCode1, cross.RoadOrder1+(double)cross.Percent1, cross.RoadCode2, cross.RoadOrder2, cross.Percent2);
                            if (cross.CrossState is 1 or 2)
                                Collect(cross.RoadCode2, cross.RoadOrder2+(double)cross.Percent2, cross.RoadCode1, cross.RoadOrder1, cross.Percent1);
                        }
                    foreach (var entry in next)
                        if (!reached.TryGetValue(entry.Road, out var old) || entry.Limit < old.Limit)
                            reached[entry.Road] = (entry.Limit, round+1);
                    // Old FP IDs identified one physical position. New LN IDs do not:
                    // use the same association identity as FpOrder, never merge targets by LN alone.
                    if (Roads[current].SelectMany(r => r.PassLogicalNodes).Any(p =>
                        Key(p) == Key(target) && p.RoadOrder+(double)p.RoadPercent > reached[current].Limit)) return true;

                    void Collect(string from, double at, string to, int order, decimal percent)
                    {
                        if (from != current || at <= currentLimit) return;
                        var nextLimit = Roads[to][order].PassInOpposeDirection == 0 ? order+(double)percent : 0;
                        next.Add((to, nextLimit));
                    }
                }
            }
            return false;
        }
    }
}
