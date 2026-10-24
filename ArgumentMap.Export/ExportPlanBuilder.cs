using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ArgumentMap.Contracts;
using ArgumentMap.Rules;
using ArgumentMap.Storage;

namespace ArgumentMap.Export;

public sealed class ExportValidationException(IReadOnlyList<string> issues)
    : InvalidOperationException("导出已暂停：请处理以下问题后重新导出。")
{
    public IReadOnlyList<string> Issues { get; } = issues;
}

public sealed record ExportCounts(int Lines, int Roads, int Crosses, int LogicalNodes, int Positions);
public sealed record ExportPlan(IReadOnlyDictionary<string, byte[]> Files, ExportCounts Counts);

/// <summary>Validates the saved snapshot without recalculating or changing database records.</summary>
public static class ExportPlanBuilder
{
    public const string Producer = "ArgumentMap.Export";
    public const int FormatVersion = 2;
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // These are UTF-8 data files, never HTML/script. Keep Chinese and logic symbols readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static ExportPlan Build(ExportSnapshot snapshot)
    {
        var lines = snapshot.Lines.OrderBy(l => l.RoadCode, StringComparer.Ordinal)
            .Select(l => l with { Nodes = l.Nodes.OrderBy(n => n.Order).ToArray() }).ToArray();
        var logicalNodes = snapshot.LogicalNodes.OrderBy(n => n.LogicPositionID, StringComparer.Ordinal).ToArray();
        var positions = snapshot.Positions.OrderBy(p => p.LogicPositionID, StringComparer.Ordinal)
            .ThenBy(p => p.RoadCode, StringComparer.Ordinal).ThenBy(p => p.RoadOrder).ToArray();
        var crosses = snapshot.Crosses.OrderBy(c => c.RoadCode1, StringComparer.Ordinal)
            .ThenBy(c => c.RoadCode2, StringComparer.Ordinal).ThenBy(c => c.X).ThenBy(c => c.Y).ToArray();
        Validate(snapshot.SchemaVersion, lines, logicalNodes, positions, crosses);

        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var byNode = logicalNodes.ToDictionary(n => n.LogicPositionID, StringComparer.Ordinal);
        var fp = positions.Select(p => new PublishedLogicalPosition(byNode[p.LogicPositionID], p)).ToArray();
        var positionsBySegment = fp.ToLookup(p => (p.RoadCode, p.RoadOrder));
        // Match the old GetRoadByRoadRoad1/2AndRoadCode1/2 queries: only CrossState > 0 is published.
        // Validate above still checks EVERY saved Cross, including disconnected, unset and pending records.
        var publishedCrosses = crosses.Where(c => (int)c.CrossState > 0).Select(PublishedCross.FromSource).ToArray();
        var cross1 = publishedCrosses.ToLookup(c => (c.RoadCode1, c.RoadOrder1));
        var cross2 = publishedCrosses.ToLookup(c => (c.RoadCode2, c.RoadOrder2));
        var names = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var tagIndex = 0;
        foreach (var line in lines)
        {
            names.Add(line.RoadCode, line.Properties.RoadName);
            for (var i = 0; i < line.Nodes.Length - 1; i++)
            {
                var start = line.Nodes[i];
                var end = line.Nodes[i + 1];
                var key = (line.RoadCode, start.Order);
                AddJson($"road/{line.RoadCode}_{start.Order}.txt", new
                {
                    line.RoadCode, RoadOrder = start.Order,
                    StartX = start.X, StartY = start.Y, EndX = end.X, EndY = end.Y,
                    line.Owner, line.IsLocked, line.IsChanged, line.Version,
                    StartNodeIsChanged = start.IsChanged, EndNodeIsChanged = end.IsChanged,
                    line.Properties.RoadName, line.Properties.RoadDetail, line.Properties.Speed,
                    line.Properties.PassInDirection, line.Properties.PassInOpposeDirection,
                    Cross1 = cross1[key].ToArray(), Cross2 = cross2[key].ToArray(),
                    PassLogicalNodes = positionsBySegment[key].ToArray()
                });
                // Match LineMapJsonFactory's tag contract: CSV pair, not JSON.
                files.Add($"tag/record_{tagIndex++}.txt", Encoding.UTF8.GetBytes(
                    line.RoadCode + "," + start.Order.ToString(CultureInfo.InvariantCulture)));
            }
        }
        foreach (var item in fp)
            AddJson($"fp/p{item.LogicPositionID}_{item.RoadCode}_{item.RoadOrder}.txt", item);
        AddJson("RoadsName.txt", names);
        var counts = new ExportCounts(lines.Length, tagIndex, crosses.Length, logicalNodes.Length, positions.Length);
        AddJson("manifest.json", new
        {
            Producer, FormatVersion, snapshot.SchemaVersion, snapshot.CapturedAtUtc,
            CoordinateSystem = "ArgumentMap grid X/Y (0..500000); not longitude/latitude",
            Counts = counts,
            PublishedCrossCount = publishedCrosses.Length,
            ExcludedCrossCount = crosses.Length - publishedCrosses.Length,
            // Preflight diagnostics include unset/disconnected Crosses omitted from legacy road files.
            RoadStartCrosses = crosses.Where(c => c.RoadOrder1 == 0 && c.Percent1 == 0 ||
                c.RoadOrder2 == 0 && c.Percent2 == 0).Select(PublishedCross.FromSource).ToArray(),
            // A created but undrawn line has no segment file; retain its complete saved data here.
            LinesWithoutSegments = lines.Where(l => l.Nodes.Length < 2).ToArray(),
            Files = files.Select(f => new { Path = f.Key, Bytes = f.Value.Length, Sha256 = Hash(f.Value) }).ToArray()
        });
        return new(new ReadOnlyDictionary<string, byte[]>(files), counts);

        void AddJson<T>(string path, T value) => files.Add(path, JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions));
    }

    internal static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static void Validate(int schema, ExportLine[] lines, ExportLogicalNode[] nodes,
        ExportPosition[] positions, ExportCross[] crosses)
    {
        var issues = new List<string>();
        if (schema != MySqlLineRepository.CurrentSchemaVersion)
            issues.Add($"数据库架构版本 {schema} 与导出器要求的 {MySqlLineRepository.CurrentSchemaVersion} 不符。");
        CheckCodes(lines.Select(l => l.RoadCode), "线路");
        CheckCodes(nodes.Select(n => n.LogicPositionID), "LN");
        foreach (var line in lines)
        {
            if (line.Version < 0) issues.Add($"线路 {line.RoadCode} 版本无效。");
            for (var i = 0; i < line.Nodes.Length; i++)
            {
                var n = line.Nodes[i];
                if (n.Order != i || n.X is < 0 or > MapLimits.CoordinateMaximum || n.Y is < 0 or > MapLimits.CoordinateMaximum)
                    issues.Add($"线路 {line.RoadCode} 的节点 {n.Order} 序号或坐标无效。");
            }
        }
        foreach (var node in nodes)
            if (LogicalNodeGeometryRules.ValidateShape(node.X, node.Y, node.SideLength) is { } violation)
                issues.Add($"LN {node.LogicPositionID}：{violation.Message}");
        // Stop malformed identity/geometry before dictionaries or arithmetic can use it.
        FailIfAny();

        var roadSnapshots = lines.Select(l => new LineSnapshot(l.RoadCode, l.Owner, l.IsLocked, l.Version,
            l.Nodes.Select(n => new LineNode(l.RoadCode, n.Order, n.X, n.Y)).ToArray()) { Properties = l.Properties }).ToArray();
        var roads = roadSnapshots.ToDictionary(l => l.Code, StringComparer.Ordinal);
        var lnSnapshots = nodes.Select(n => new LogicalNodeSnapshot(n.LogicPositionID, n.Owner, n.Version,
            n.X, n.Y, n.SideLength, n.Properties)).ToArray();
        foreach (var road in roadSnapshots)
            for (var i = 0; i < road.Nodes.Length - 1; i++)
                if (!LineGeometry.IsEightDirection(road.Nodes[i], road.Nodes[i + 1]))
                    issues.Add($"线路 {road.Code} 的第 {i} 段不是有效的横、竖或 45° 线段。");
        FailIfAny();

        // Use the same LN projection rules as J, including exclusion of diagonal corner touches.
        var storedPositions = positions.ToLookup(p => p.LogicPositionID, StringComparer.Ordinal);
        var nodeCodes = nodes.Select(n => n.LogicPositionID).ToHashSet(StringComparer.Ordinal);
        foreach (var node in lnSnapshots)
        {
            var expected = LogicalNodePositionCalculator.Calculate(node, roadSnapshots);
            if (expected.Length == 0)
            {
                issues.Add(FormattableString.Invariant($"LN {node.Code}（值：{node.Properties.Value}，中心：{node.X:0.0}, {node.Y:0.0}）没有线路穿过。请连接线路后再导出。"));
                continue;
            }
            var actual = storedPositions[node.Code].ToArray();
            var expectedByKey = expected.ToDictionary(p => (p.RoadCode, p.RoadOrder));
            var actualKeys = new HashSet<(string, int)>();
            foreach (var p in actual)
            {
                if (!actualKeys.Add((p.RoadCode, p.RoadOrder)))
                    issues.Add($"LN {node.Code} 的关联 {p.RoadCode}_{p.RoadOrder} 重复。");
                if (!expectedByKey.TryGetValue((p.RoadCode, p.RoadOrder), out var e) ||
                    p.X != e.X || p.Y != e.Y || !PercentMatches(p.RoadPercent, e.RoadPercent))
                    issues.Add($"LN {node.Code} 的关联 {p.RoadCode}_{p.RoadOrder} 与线路位置不一致，请先按 J 计算关联。");
                if (p.IsChanged < 0) issues.Add($"LN {node.Code} 的关联 {p.RoadCode}_{p.RoadOrder} 尚未计算完成，请先按 J。");
            }
            foreach (var p in expected)
                if (!actualKeys.Contains((p.RoadCode, p.RoadOrder)))
                    issues.Add($"LN {node.Code} 缺少线路关联 {p.RoadCode}_{p.RoadOrder}，请先按 J 计算关联。");
        }
        foreach (var p in positions.Where(p => !nodeCodes.Contains(p.LogicPositionID)))
            issues.Add($"位置记录引用了不存在的 LN {p.LogicPositionID}。");
        foreach (var line in lines)
            if (line.IsChanged < 0 || line.Nodes.Any(n => n.IsChanged < 0))
                issues.Add($"线路 {line.RoadCode} 的 Cross 尚未计算完成，请先按 K。");

        var crossKeys = new HashSet<CrossKey>();
        foreach (var c in crosses)
        {
            if (!LineCode.IsValid(c.RoadCode1) || !LineCode.IsValid(c.RoadCode2) ||
                string.CompareOrdinal(c.RoadCode1, c.RoadCode2) <= 0 ||
                c.X is < 0 or > MapLimits.CoordinateMaximum || c.Y is < 0 or > MapLimits.CoordinateMaximum ||
                !Enum.IsDefined(c.CrossState))
            { issues.Add($"Cross {c.RoadCode1}/{c.RoadCode2} 的编码、坐标或通行状态无效。"); continue; }
            var key = new CrossKey(c.RoadCode1, c.RoadCode2, new(c.X * 2, c.Y * 2));
            if (!crossKeys.Add(key)) issues.Add($"Cross {key} 重复。");
            if (c.IsChanged < 0) issues.Add($"Cross {key} 尚未计算完成，请先按 K。");
            CheckCrossSide(c.RoadCode1, c.RoadOrder1, c.Percent1, key);
            CheckCrossSide(c.RoadCode2, c.RoadOrder2, c.Percent2, key);
            if (lnSnapshots.Any(n => n.Contains(key.Position)) && c.CrossState != CrossState.Disconnected)
                issues.Add($"Cross {key} 位于 LN 内，必须保持不连通，请在地图中检查。");
        }
        // Detect missing Cross records as well as stale records, using the production integer geometry.
        var calculatedKeys = new IntegerCrossIndex(roadSnapshots).Intersections.ToHashSet();
        foreach (var key in calculatedKeys.Except(crossKeys).Order())
            issues.Add($"缺少 Cross {key}，请先按 K 完成计算。");
        foreach (var key in crossKeys.Except(calculatedKeys).Order())
            issues.Add($"Cross {key} 已不属于当前线路交点，请先按 K 完成计算。");
        FailIfAny();

        void CheckCrossSide(string code, int order, decimal percent, CrossKey key)
        {
            if (!roads.TryGetValue(code, out var road) || order < 0 || order + 1 >= road.Nodes.Length)
            { issues.Add($"Cross {key} 引用了不存在的线段 {code}_{order}，请先按 K。"); return; }
            var segment = new[] { road.Nodes[order], road.Nodes[order + 1] };
            if (LineGeometry.FindPointOnLine(segment, key.Position) is null)
            { issues.Add($"Cross {key} 不在线段 {code}_{order} 上，请先按 K。"); return; }
            var location = LineGeometry.LocateCross(road.Nodes, order, key.Position);
            if (location.Segment != order || !PercentMatches(percent, location.Percent))
                issues.Add($"Cross {key} 在线段 {code}_{order} 的顺序或百分比不正确，请先按 K。");
            // Property/lock edits increase line Version without rebuilding Cross. Do not reject that valid state.
        }
        void CheckCodes(IEnumerable<string> codes, string kind)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var code in codes)
                if (!LineCode.IsValid(code) || !seen.Add(code)) issues.Add($"{kind}编码无效或重复：{code}");
        }
        void FailIfAny() { if (issues.Count != 0) throw new ExportValidationException(issues.ToArray()); }
    }

    private static bool PercentMatches(decimal stored, double calculated) => stored is >= 0 and <= 1 &&
        Math.Abs(stored - PercentPrecision.ToStorage(calculated)) <= 0.000000000000001m;
}

public sealed record PublishedLogicalPosition
{
    public string LogicPositionID { get; init; }
    public string RoadCode { get; init; }
    public int RoadOrder { get; init; }
    public decimal RoadPercent { get; init; }
    public decimal PositionX { get; init; }
    public decimal PositionY { get; init; }
    public long RoadVersion { get; init; }
    public int IsChanged { get; init; }
    public string Owner { get; init; }
    public long Version { get; init; }
    public decimal CenterX { get; init; }
    public decimal CenterY { get; init; }
    public int SideLength { get; init; }
    public string Value { get; init; }
    public string Info { get; init; }
    public string LogicLanguage { get; init; }
    public string OperandKind { get; init; }

    public PublishedLogicalPosition(ExportLogicalNode node, ExportPosition position)
    {
        LogicPositionID = node.LogicPositionID; RoadCode = position.RoadCode; RoadOrder = position.RoadOrder;
        RoadPercent = position.RoadPercent; PositionX = position.X; PositionY = position.Y;
        RoadVersion = position.RoadVersion; IsChanged = position.IsChanged;
        Owner = node.Owner; Version = node.Version; CenterX = node.X; CenterY = node.Y;
        SideLength = node.SideLength; Value = node.Properties.Value; Info = node.Properties.Info;
        LogicLanguage = node.Properties.LogicLanguage; OperandKind = node.Properties.OperandKind;
    }
}
