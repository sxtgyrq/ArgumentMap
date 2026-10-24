using System.Numerics;

namespace ArgumentMap.CudaObj;

/// <summary>FP associations and individual Cross sides are distinct vertices; LN identity never creates a transfer edge.</summary>
public static class PathGraphBuilder
{
    private sealed record Event(PathNode Node, decimal ExactPercent, decimal X, decimal Y, int CrossIndex, int CrossSide);

    public static PathGraph Build(PublishedMap map) => Build(map, includeRoadStarts: false);

    /// <summary>Checks every road, including roads without any FP or transferable Cross.</summary>
    public static PathGraph BuildForConnectivity(PublishedMap map) => Build(map, includeRoadStarts: true);

    private static PathGraph Build(PublishedMap map, bool includeRoadStarts)
    {
        PublishedMapReader.ValidateMap(map);
        var roads = map.Roads.GroupBy(r => r.RoadCode, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.RoadOrder).ToArray(), StringComparer.Ordinal);
        if (includeRoadStarts)
        {
            var missingStarts = map.LinesWithoutSegments.Where(line => !line.X.HasValue)
                .OrderBy(line => line.RoadCode, StringComparer.Ordinal)
                .Select(line => $"线路 {line.RoadCode} 没有节点，无法取得起点坐标；请补充线路节点后重新导出。").ToArray();
            if (missingStarts.Length != 0) throw new MapValidationException(missingStarts);
            if (roads.Count == 0 && map.LinesWithoutSegments.Length == 0)
                throw new MapValidationException("地图没有可检查的线路，请先绘制线路并重新导出。");
        }
        var crosses = map.Crosses.OrderBy(c => c.RoadCode1, StringComparer.Ordinal)
            .ThenBy(c => c.RoadCode2, StringComparer.Ordinal).ThenBy(c => c.BDLongitude).ThenBy(c => c.BDLatitude).ToArray();
        var events = new List<Event>();
        if (includeRoadStarts)
        {
            foreach (var road in roads.Values.Select(segments => segments[0]))
                events.Add(new(new("RoadStart", road.RoadCode, 0, 0, null),
                    0, road.StartX, road.StartY, -1, 0));
            foreach (var line in map.LinesWithoutSegments)
                events.Add(new(new("RoadStart", line.RoadCode, 0, 0, null),
                    0, line.X!.Value, line.Y!.Value, -1, 0));
        }
        foreach (var p in map.Positions)
        {
            var road = roads[p.RoadCode][p.RoadOrder];
            events.Add(new(new("FP", p.RoadCode, p.RoadOrder, p.RoadPercent, p.LogicPositionID),
                ExactPercent(road, p.PositionX, p.PositionY), p.PositionX, p.PositionY, -1, 0));
        }
        for (var i = 0; i < crosses.Length; i++)
        {
            var c = crosses[i];
            events.Add(new(new("Cross", c.RoadCode1, c.RoadOrder1, c.Percent1, null),
                ExactPercent(roads[c.RoadCode1][c.RoadOrder1], c.BDLongitude, c.BDLatitude), c.BDLongitude, c.BDLatitude, i, 1));
            events.Add(new(new("Cross", c.RoadCode2, c.RoadOrder2, c.Percent2, null),
                ExactPercent(roads[c.RoadCode2][c.RoadOrder2], c.BDLongitude, c.BDLatitude), c.BDLongitude, c.BDLatitude, i, 2));
        }
        // Cross sides at identical positions remain individual vertices. Their stable identity is
        // the complete road pair plus coordinates, rather than the ambiguous pair of segment orders.
        var ordered = events.OrderBy(e => e.Node.RoadCode, StringComparer.Ordinal).ThenBy(e => e.Node.RoadOrder)
            .ThenBy(e => e.ExactPercent).ThenBy(e => e.Node.Kind switch { "RoadStart" => -1, "FP" => 0, _ => 1 })
            .ThenBy(e => e.Node.LogicPositionID, StringComparer.Ordinal).ThenBy(e => e.CrossIndex).ThenBy(e => e.CrossSide).ToArray();
        var edges = Enumerable.Range(0, ordered.Length).Select(_ => new Dictionary<int, long>()).ToArray();
        var crossSides = new Dictionary<(int Cross, int Side), int>();
        var fpIndices = new Dictionary<(string, string, int), int>();
        var roadStarts = new List<RoadStartEntry>();
        for (var i = 0; i < ordered.Length; i++)
        {
            var e = ordered[i];
            if (e.Node.Kind == "FP") fpIndices.Add((e.Node.LogicPositionID!, e.Node.RoadCode, e.Node.RoadOrder), i);
            else if (e.Node.Kind == "Cross") crossSides.Add((e.CrossIndex, e.CrossSide), i);
            else roadStarts.Add(new(e.Node.RoadCode, checked((int)e.X), checked((int)e.Y), i));
            if (i == 0 || ordered[i - 1].Node.RoadCode != e.Node.RoadCode) continue;
            var travel = Travel(roads[e.Node.RoadCode], ordered[i - 1], e);
            if (travel.Forward) Add(i - 1, i, travel.Cost);
            if (travel.Backward) Add(i, i - 1, travel.Cost);
        }
        for (var i = 0; i < crosses.Length; i++)
        {
            var first = crossSides[(i, 1)]; var second = crossSides[(i, 2)];
            if (crosses[i].CrossState is 1 or 2) Add(first, second, 0);
            if (crosses[i].CrossState is 1 or 3) Add(second, first, 0);
        }
        var fpEntries = map.Positions.OrderBy(p => p.LogicPositionID, StringComparer.Ordinal)
            .ThenBy(p => p.RoadCode, StringComparer.Ordinal).ThenBy(p => p.RoadOrder)
            .Select(p => new FpEntry(p.LogicPositionID, p.RoadCode, p.RoadOrder, p.RoadPercent,
                fpIndices[(p.LogicPositionID, p.RoadCode, p.RoadOrder)])
            {
                CenterX = p.CenterX, CenterY = p.CenterY,
                PositionX = p.PositionX, PositionY = p.PositionY
            }).ToArray();
        return new(ordered.Select(e => e.Node).ToArray(),
            edges.Select(list => list.OrderBy(e => e.Key).Select(e => new GraphEdge(e.Key, e.Value)).ToArray()).ToArray(),
            fpEntries.Select(p => p.NodeIndex).ToArray(), fpEntries) { RoadStarts = roadStarts.ToArray() };

        void Add(int from, int to, long cost)
        {
            if (from == to) return;
            if (!edges[from].TryGetValue(to, out var previous) || cost < previous) edges[from][to] = cost;
        }
    }

    private static (bool Forward, bool Backward, long Cost) Travel(PublishedRoad[] road, Event from, Event to)
    {
        try
        {
            var forward = true; var backward = true; var moved = false;
            var axis = new Rational(); var diagonal = new Rational();
            for (var order = from.Node.RoadOrder; order <= to.Node.RoadOrder; order++)
            {
                var start = order == from.Node.RoadOrder ? from.ExactPercent : 0m;
                var end = order == to.Node.RoadOrder ? to.ExactPercent : 1m;
                var fraction = end - start;
                if (fraction < 0) throw new MapValidationException("同一路段的事件顺序无效。");
                if (fraction == 0) continue;
                var segment = road[order];
                decimal startX = order == from.Node.RoadOrder ? from.X : segment.StartX;
                decimal startY = order == from.Node.RoadOrder ? from.Y : segment.StartY;
                decimal endX = order == to.Node.RoadOrder ? to.X : segment.EndX;
                decimal endY = order == to.Node.RoadOrder ? to.Y : segment.EndY;
                var dx = Math.Abs(endX - startX); var dy = Math.Abs(endY - startY);
                if (dx == 0 && dy == 0) continue;
                moved = true;
                forward &= segment.PassInDirection == 1;
                backward &= segment.PassInOpposeDirection == 1;
                // Coordinates are integer/half-integer. Keep an exact rational axis coefficient
                // and an exact rational sqrt(2) coefficient instead of rounding fractions first.
                var twiceLength = 2m * Math.Max(dx, dy);
                if (twiceLength != decimal.Truncate(twiceLength))
                    throw new MapValidationException("线路事件不在整数或半整数坐标上。");
                (dx == 0 || dy == 0 ? axis : diagonal).Add(new BigInteger(twiceLength) * 2500, segment.Speed);
            }
            if (!moved) return (true, true, 0);
            var rounded = BigInteger.Max(10, CeilingTime(axis, diagonal));
            // long.MaxValue is reserved by both CPU and CUDA solvers for unreachable distances.
            if (rounded >= long.MaxValue) throw new OverflowException();
            return (forward, backward, checked((long)rounded));
        }
        catch (OverflowException)
        {
            throw new MapValidationException("线路耗时超过 Int64 可表示范围：" + from.Node.RoadCode +
                "。已停止计算，未生成溢出结果。");
        }
    }

    private sealed class Rational
    {
        public BigInteger Numerator { get; private set; }
        public BigInteger Denominator { get; private set; } = BigInteger.One;
        public void Add(BigInteger numerator, int denominator)
        {
            Numerator = Numerator * denominator + numerator * Denominator;
            Denominator *= denominator;
            var common = BigInteger.GreatestCommonDivisor(Numerator, Denominator);
            Numerator /= common; Denominator /= common;
        }
    }

    private static BigInteger CeilingTime(Rational axis, Rational diagonal)
    {
        var p = axis.Numerator * diagonal.Denominator;
        var q = diagonal.Numerator * axis.Denominator;
        var denominator = axis.Denominator * diagonal.Denominator;
        if (q.IsZero) return (p + denominator - 1) / denominator;
        // For q>0, sqrt(2)*q is irrational. Its integer floor is enough to find the
        // floor of (p + sqrt(2)*q)/denominator, then adding one gives exact ceiling.
        return (p + IntegerSquareRoot(2 * q * q)) / denominator + 1;
    }

    private static BigInteger IntegerSquareRoot(BigInteger value)
    {
        if (value.IsZero) return BigInteger.Zero;
        var estimate = BigInteger.One << checked((int)((value.GetBitLength() + 1) / 2));
        for (;;)
        {
            var next = (estimate + value / estimate) / 2;
            if (next >= estimate) return estimate;
            estimate = next;
        }
    }

    private static decimal ExactPercent(PublishedRoad road, decimal x, decimal y) => road.EndX != road.StartX
        ? (x - road.StartX) / (road.EndX - road.StartX)
        : (y - road.StartY) / (road.EndY - road.StartY);
}
