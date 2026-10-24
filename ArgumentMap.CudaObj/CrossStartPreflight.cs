namespace ArgumentMap.CudaObj;

/// <summary>Reports a zero-position entrance on a permitted transfer, never a zero-position exit alone.</summary>
public static class CrossStartPreflight
{
    public static void Validate(PublishedMap map, CancellationToken cancellationToken = default)
    {
        var issues = new List<string>();
        var roads = map.Roads.ToDictionary(r => (r.RoadCode, r.RoadOrder));
        foreach (var cross in map.Crosses.Concat(map.RoadStartCrosses ?? []).Distinct()
                     .OrderBy(c => c.RoadCode1, StringComparer.Ordinal).ThenBy(c => c.RoadCode2, StringComparer.Ordinal)
                     .ThenBy(c => c.BDLongitude).ThenBy(c => c.BDLatitude))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sides = new List<string>();
            // Preserve the existing AppCheckConnection direction policy: 3 is 1->2; 2 is 2->1.
            // The entrance is whichever side matches the road currently being travelled.
            if (cross.CrossState is 1 or 3) CheckEntrance(cross.RoadCode1);
            if (cross.CrossState is 1 or 2) CheckEntrance(cross.RoadCode2);
            if (sides.Count == 0) continue;
            var state = cross.CrossState switch { -1 => "不连通", 0 => "未设置", 1 => "双向连通", _ => $"单向连通（CrossState={cross.CrossState}）" };
            issues.Add(FormattableString.Invariant($"Cross 坐标 (X={cross.BDLongitude:0.##################}, Y={cross.BDLatitude:0.##################})；线路 {cross.RoadCode1} × {cross.RoadCode2} ；状态：{state}。")
                + Environment.NewLine + "    " + string.Join(Environment.NewLine + "    ", sides));

            void CheckEntrance(string currentRoad)
            {
                var first = currentRoad == cross.RoadCode1;
                var order = first ? cross.RoadOrder1 : cross.RoadOrder2;
                var percent = first ? cross.Percent1 : cross.Percent2;
                if (order != 0 || percent != 0) return;
                if (!roads.TryGetValue((currentRoad, order), out var segment))
                    throw new MapValidationException($"Cross 入口线路 {currentRoad} 的第 {order} 段不存在。");
                // The road's start can be approached along that road only in reverse.
                // A forward-only start is an exit into the road, as in the user's T junction.
                if (segment.PassInOpposeDirection != 1) return;
                var exitRoad = first ? cross.RoadCode2 : cross.RoadCode1;
                sides.Add($"入口线路 {currentRoad} ：第 0 段，percent = 0 → 出口线路 {exitRoad} 。");
            }
        }
        if (issues.Count == 0) return;
        throw new CrossStartPreflightException(issues.ToArray());
    }
}

public sealed class CrossStartPreflightException(string[] issues)
    : Exception($"Cross 入口检查未通过：发现 {issues.Length} 个 Cross 存在入口为第 0 段、percent = 0 的换线方向；未开始连通性检查和路径计算。")
{
    public IReadOnlyList<string> Issues { get; } = issues;
}
