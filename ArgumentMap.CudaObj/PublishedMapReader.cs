using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ArgumentMap.CudaObj;

/// <summary>Consumes a verified export generation only; never connects to or repairs a database.</summary>
public static class PublishedMapReader
{
    private const decimal PercentTolerance = 0.000000000000001m;
    private static readonly JsonSerializerOptions JsonOptions = new()
    { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private static readonly HashSet<string> ResultFiles = new(StringComparer.OrdinalIgnoreCase)
    { "fpOrder.json", "resultommm22x.txt", "path-index.json", "path-manifest.json", "connectivity-report.json", ".argumentmap-paths.lock" };

    public static PublishedMap Read(string directory)
    {
        try { return ReadCore(Path.GetFullPath(directory)); }
        catch (MapValidationException) { throw; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or
            FormatException or OverflowException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        { throw new MapValidationException("无法读取完整发布地图：" + ex.Message); }
    }

    private static PublishedMap ReadCore(string directory)
    {
        EnsureNoReparsePoints(directory);
        if (!Directory.Exists(directory)) Fail("发布地图目录不存在。");
        var manifestPath = Path.Combine(directory, "manifest.json");
        EnsureNoReparsePoints(manifestPath);
        var manifestBytes = File.ReadAllBytes(manifestPath);
        using var manifest = ParseJson(manifestBytes, "manifest.json");
        var root = manifest.RootElement;
        var formatVersion = root.GetProperty("FormatVersion").GetInt32();
        var schemaVersion = root.GetProperty("SchemaVersion").GetInt32();
        // Schema 39 only adds LN8 set delimiters. Road/Cross/FP geometry and
        // the export format remain compatible with schema 38. Keep an explicit
        // allowlist so future schema changes still require a compatibility review.
        if (root.GetProperty("Producer").GetString() != "ArgumentMap.Export" ||
            formatVersion != 2 || schemaVersion is not (38 or 39))
            Fail($"仅支持 ArgumentMap.Export 格式 2、数据库架构 38 或 39 的发布文件；当前格式 {formatVersion}、架构 {schemaVersion}。请确认导出工具与路径程序版本兼容。");
        if (!DateTimeOffset.TryParse(root.GetProperty("CapturedAtUtc").GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out _)) Fail("导出时间无效。");

        var expected = new Dictionary<string, (long Length, string Hash)>(StringComparer.Ordinal);
        var caseInsensitivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in root.GetProperty("Files").EnumerateArray())
        {
            var path = entry.GetProperty("Path").GetString();
            if (path is null || !ValidSourcePath(path) || !caseInsensitivePaths.Add(path))
                Fail("清单含有无效路径或重复文件名。");
            var length = entry.GetProperty("Bytes").GetInt64();
            var hash = entry.GetProperty("Sha256").GetString();
            if (length < 0 || length > int.MaxValue || hash is null || !Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z"))
                Fail("清单文件大小或 SHA-256 无效：" + path);
            expected.Add(path!, (length, hash!));
        }
        if (!expected.ContainsKey("RoadsName.txt")) Fail("清单缺少 RoadsName.txt。");
        var actual = EnumerateSourceFiles(directory);
        if (!actual.SetEquals(expected.Keys.Append("manifest.json")))
            Fail("发布目录文件集与 manifest.json 不一致，存在缺失或未登记文件；请重新导出。");

        var bytesByFile = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (relative, info) in expected.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var path = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
            EnsureNoReparsePoints(path);
            if (new FileInfo(path).Length != info.Length) Fail("文件长度不符：" + relative);
            var bytes = File.ReadAllBytes(path);
            if (bytes.LongLength != info.Length || !string.Equals(Hash(bytes), info.Hash, StringComparison.OrdinalIgnoreCase))
                Fail("文件 SHA-256 不符：" + relative);
            bytesByFile.Add(relative, bytes);
        }

        var roads = new List<PublishedRoad>();
        var positions = new List<PublishedPosition>();
        var tags = new SortedDictionary<int, (string RoadCode, int Order)>();
        foreach (var (path, bytes) in bytesByFile)
        {
            if (path.StartsWith("road/", StringComparison.Ordinal))
            {
                var road = Deserialize<PublishedRoad>(bytes, path);
                if (path != $"road/{road.RoadCode}_{road.RoadOrder.ToString(CultureInfo.InvariantCulture)}.txt")
                    Fail("路段文件名与内容不一致：" + path);
                roads.Add(road);
            }
            else if (path.StartsWith("fp/", StringComparison.Ordinal))
            {
                var fp = Deserialize<PublishedPosition>(bytes, path);
                if (path != $"fp/p{fp.LogicPositionID}_{fp.RoadCode}_{fp.RoadOrder.ToString(CultureInfo.InvariantCulture)}.txt")
                    Fail("FP 文件名与关联三元键不一致：" + path);
                positions.Add(fp);
            }
            else if (path.StartsWith("tag/", StringComparison.Ordinal))
            {
                var index = int.Parse(path[11..^4], CultureInfo.InvariantCulture);
                var pair = new UTF8Encoding(false, true).GetString(bytes).Split(',');
                var order = -1;
                if (pair.Length != 2 || !ValidCode(pair[0]) || !int.TryParse(pair[1], NumberStyles.None,
                        CultureInfo.InvariantCulture, out order) || order < 0 || pair[1] != order.ToString(CultureInfo.InvariantCulture))
                    Fail("路段索引内容无效：" + path);
                tags.Add(index, (pair[0], order));
            }
        }
        var sortedRoads = roads.OrderBy(r => r.RoadCode, StringComparer.Ordinal).ThenBy(r => r.RoadOrder).ToArray();
        var sortedPositions = positions.OrderBy(p => p.LogicPositionID, StringComparer.Ordinal)
            .ThenBy(p => p.RoadCode, StringComparer.Ordinal).ThenBy(p => p.RoadOrder).ToArray();
        if (tags.Count != sortedRoads.Length) Fail("tag 数量与 road 数量不一致。");
        for (var i = 0; i < sortedRoads.Length; i++)
            if (!tags.TryGetValue(i, out var key) || key != (sortedRoads[i].RoadCode, sortedRoads[i].RoadOrder))
                Fail("tag 必须从 record_0 连续编号，并与线路编码、路段序号排序一致。");

        using var namesDocument = ParseJson(bytesByFile["RoadsName.txt"], "RoadsName.txt");
        var names = namesDocument.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString(), StringComparer.Ordinal);
        if (names.Any(p => !ValidCode(p.Key) || p.Value is null)) Fail("RoadsName.txt 的线路名称表无效。");
        var allCodes = sortedRoads.Select(r => r.RoadCode).ToHashSet(StringComparer.Ordinal);
        foreach (var road in sortedRoads)
            if (!names.TryGetValue(road.RoadCode, out var name) || name != road.RoadName)
                Fail("路段名称与 RoadsName.txt 不一致：" + road.RoadCode);
        var unsegmentedLines = new List<PublishedUnsegmentedLine>();
        foreach (var line in root.GetProperty("LinesWithoutSegments").EnumerateArray())
        {
            var code = line.GetProperty("RoadCode").GetString();
            if (code is null || !ValidCode(code) || !allCodes.Add(code)) Fail("清单中的空线路编码无效或重复。");
            if (line.GetProperty("IsChanged").GetInt32() < 0 || line.GetProperty("Version").GetInt64() < 0)
                Fail("空线路尚未计算完成或版本无效：" + code);
            var nodes = line.GetProperty("Nodes").EnumerateArray().ToArray();
            if (nodes.Length > 1) Fail("LinesWithoutSegments 中包含实际路段。");
            int? startX = null, startY = null;
            foreach (var node in nodes)
            {
                var x = node.GetProperty("X").GetDecimal();
                var y = node.GetProperty("Y").GetDecimal();
                if (node.GetProperty("Order").GetInt32() != 0 || !ValidCoordinate(x) || !ValidCoordinate(y) ||
                    decimal.Truncate(x) != x || decimal.Truncate(y) != y || node.GetProperty("IsChanged").GetInt32() < 0)
                    Fail("空线路节点无效或尚未完成计算：" + code);
                startX = (int)x;
                startY = (int)y;
            }
            if (!names.TryGetValue(code!, out var name) || name != line.GetProperty("Properties").GetProperty("RoadName").GetString())
                Fail("空线路名称与 RoadsName.txt 不一致。");
            unsegmentedLines.Add(new(code!, startX, startY));
        }
        if (!allCodes.SetEquals(names.Keys)) Fail("RoadsName.txt 的线路集合不完整。");

        var crosses = CollectCrosses(sortedRoads);
        var map = new PublishedMap(sortedRoads, sortedPositions, crosses, Hash(manifestBytes))
        {
            LinesWithoutSegments = unsegmentedLines.OrderBy(line => line.RoadCode, StringComparer.Ordinal).ToArray(),
            RoadStartCrosses = root.TryGetProperty("RoadStartCrosses", out var startCrosses)
                ? startCrosses.Deserialize<PublishedCross[]>(JsonOptions) ?? throw new MapValidationException("RoadStartCrosses 不能为 null。")
                : null
        };
        ValidateMap(map);
        ValidateRoadStartCrosses(map);
        var counts = root.GetProperty("Counts");
        if (counts.GetProperty("Lines").GetInt32() != allCodes.Count ||
            counts.GetProperty("Roads").GetInt32() != sortedRoads.Length ||
            counts.GetProperty("Positions").GetInt32() != sortedPositions.Length ||
            counts.GetProperty("LogicalNodes").GetInt32() != sortedPositions.Select(p => p.LogicPositionID).Distinct(StringComparer.Ordinal).Count() ||
            root.GetProperty("PublishedCrossCount").GetInt32() != crosses.Length ||
            root.GetProperty("ExcludedCrossCount").GetInt32() < 0 ||
            counts.GetProperty("Crosses").GetInt32() != checked(crosses.Length + root.GetProperty("ExcludedCrossCount").GetInt32()))
            Fail("manifest.json 的数据数量与实际 road/FP/Cross 不一致。");
        // An export may replace the complete directory while this reader is running.
        EnsureNoReparsePoints(manifestPath);
        if (!File.ReadAllBytes(manifestPath).AsSpan().SequenceEqual(manifestBytes) ||
            !EnumerateSourceFiles(directory).SetEquals(actual))
            Fail("读取期间发布地图发生变化，请重新计算。");
        return map;
    }

    private static void ValidateRoadStartCrosses(PublishedMap map)
    {
        if (map.RoadStartCrosses is not { } diagnostics) return; // Older exports: check all available road Crosses.
        var roads = map.Roads.ToDictionary(r => (r.RoadCode, r.RoadOrder));
        var keys = new HashSet<(string, string, decimal, decimal)>();
        foreach (var cross in diagnostics)
        {
            if (cross is null || !ValidCode(cross.RoadCode1) || !ValidCode(cross.RoadCode2) ||
                string.CompareOrdinal(cross.RoadCode1, cross.RoadCode2) <= 0 || cross.CrossState is < -1 or > 3 ||
                cross.IsChanged < 0 || decimal.Truncate(cross.BDLongitude) != cross.BDLongitude ||
                decimal.Truncate(cross.BDLatitude) != cross.BDLatitude ||
                !(cross.RoadOrder1 == 0 && cross.Percent1 == 0 || cross.RoadOrder2 == 0 && cross.Percent2 == 0) ||
                !keys.Add((cross.RoadCode1, cross.RoadCode2, cross.BDLongitude, cross.BDLatitude)))
                Fail("RoadStartCrosses 的起点 Cross 记录无效或重复。");
            Side(cross!.RoadCode1, cross.RoadOrder1, cross.Percent1, cross);
            Side(cross.RoadCode2, cross.RoadOrder2, cross.Percent2, cross);
        }
        var active = diagnostics.Where(c => c.CrossState > 0).ToHashSet();
        var expected = map.Crosses.Where(c => c.RoadOrder1 == 0 && c.Percent1 == 0 || c.RoadOrder2 == 0 && c.Percent2 == 0);
        if (!active.SetEquals(expected)) Fail("RoadStartCrosses 与 road 中的起点 Cross 不一致。");

        void Side(string code, int order, decimal percent, PublishedCross cross)
        {
            if (!roads.TryGetValue((code, order), out var road)) Fail("RoadStartCrosses 引用了不存在的路段。");
            CheckPoint(road!, percent, cross.BDLongitude, cross.BDLatitude, "RoadStartCrosses");
        }
    }

    internal static void ValidateMap(PublishedMap map)
    {
        if (map.Roads is null || map.Positions is null || map.Crosses is null || map.LinesWithoutSegments is null)
            Fail("地图集合不能为 null。");
        var roads = new Dictionary<(string, int), PublishedRoad>();
        foreach (var road in map.Roads)
        {
            if (road is null || !ValidCode(road.RoadCode) || road.RoadOrder < 0 ||
                !roads.TryAdd((road.RoadCode, road.RoadOrder), road)) Fail("路段编码、序号无效或重复。");
            if (!ValidCoordinate(road.StartX) || !ValidCoordinate(road.StartY) || !ValidCoordinate(road.EndX) || !ValidCoordinate(road.EndY))
                Fail("路段坐标超出范围：" + road.RoadCode);
            var dx = (long)road.EndX - road.StartX; var dy = (long)road.EndY - road.StartY;
            if ((dx == 0 && dy == 0) || !(dx == 0 || dy == 0 || Math.Abs(dx) == Math.Abs(dy)))
                Fail("路段必须为非零的横、竖或 45° 线段。");
            if (road.Speed is < 5 or > 500 || road.PassInDirection is < 0 or > 1 || road.PassInOpposeDirection is < 0 or > 1)
                Fail("路段速度或通行方向无效。");
            if (road.IsChanged < 0 || road.StartNodeIsChanged < 0 || road.EndNodeIsChanged < 0)
                Fail("路段仍等待 K 计算交点，请完成计算后重新导出。");
            if (road.Version < 0 || road.Owner is null || road.RoadName is null || road.RoadDetail is null ||
                road.Cross1 is null || road.Cross2 is null || road.PassLogicalNodes is null) Fail("路段元数据无效。");
        }
        foreach (var group in map.Roads.GroupBy(r => r.RoadCode, StringComparer.Ordinal))
        {
            var ordered = group.OrderBy(r => r.RoadOrder).ToArray();
            for (var i = 0; i < ordered.Length; i++)
                if (ordered[i].RoadOrder != i || i > 0 &&
                    (ordered[i - 1].EndX != ordered[i].StartX || ordered[i - 1].EndY != ordered[i].StartY))
                    Fail("线路的路段序号或端点不连续：" + group.Key);
        }
        var lineCodes = map.Roads.Select(road => road.RoadCode).ToHashSet(StringComparer.Ordinal);
        foreach (var line in map.LinesWithoutSegments)
        {
            if (line is null || !ValidCode(line.RoadCode) || !lineCodes.Add(line.RoadCode))
                Fail("无路段线路的编码无效、重复或与有路段线路冲突。");
            if (line.X.HasValue != line.Y.HasValue ||
                line.X.HasValue && (!ValidCoordinate(line.X.Value) || !ValidCoordinate(line.Y!.Value)))
                Fail("无路段线路的起点坐标不完整或超出范围：" + line.RoadCode);
        }
        var positions = new Dictionary<(string, string, int), PublishedPosition>();
        foreach (var p in map.Positions)
        {
            if (p is null || !ValidCode(p.LogicPositionID) || !ValidCode(p.RoadCode) ||
                !positions.TryAdd((p.LogicPositionID, p.RoadCode, p.RoadOrder), p)) Fail("FP 关联三元键无效或重复。");
            if (!roads.TryGetValue((p.RoadCode, p.RoadOrder), out var road)) Fail("FP 引用了不存在的路段。");
            if (p.IsChanged < 0) Fail("FP 仍等待 J 计算关联，请重新导出。");
            if (p.Version < 0 || p.RoadVersion < 0 || p.Owner is null || p.Value is null || p.Info is null ||
                p.LogicLanguage is null || p.OperandKind is null) Fail("FP 元数据无效。");
            CheckPoint(road!, p.RoadPercent, p.PositionX, p.PositionY, "FP " + p.LogicPositionID);
            if (p.SideLength is not (4 or 6 or 8 or 10 or 12 or 18) || p.CenterX % 1 != .5m || p.CenterY % 1 != .5m ||
                p.CenterX - p.SideLength / 2m < 0 || p.CenterY - p.SideLength / 2m < 0 ||
                p.CenterX + p.SideLength / 2m > 500000 || p.CenterY + p.SideLength / 2m > 500000)
                Fail("FP 的 LN 中心或边长无效。");
        }
        var embeddedKeys = new HashSet<(string, string, int)>();
        foreach (var road in map.Roads)
            foreach (var p in road.PassLogicalNodes)
                if (p is null || (p.RoadCode, p.RoadOrder) != (road.RoadCode, road.RoadOrder) ||
                    !embeddedKeys.Add((p.LogicPositionID, p.RoadCode, p.RoadOrder)) ||
                    !positions.TryGetValue((p.LogicPositionID, p.RoadCode, p.RoadOrder), out var actual) || actual != p)
                    Fail("road 内 FP 引用与独立 fp 文件不一致、重复或缺失。");
        if (!embeddedKeys.SetEquals(positions.Keys)) Fail("存在未被 road 引用的 FP 文件。");

        foreach (var group in map.Positions.GroupBy(p => p.LogicPositionID, StringComparer.Ordinal))
        {
            var first = group.First();
            foreach (var p in group)
                if (p.Owner != first.Owner || p.Version != first.Version || p.CenterX != first.CenterX || p.CenterY != first.CenterY ||
                    p.SideLength != first.SideLength || p.Value != first.Value || p.Info != first.Info ||
                    p.LogicLanguage != first.LogicLanguage || p.OperandKind != first.OperandKind)
                    Fail("同一 LN 的多个 FP 文件包含冲突节点内容：" + group.Key);
            var expected = new HashSet<(string, int)>();
            foreach (var road in map.Roads)
            {
                decimal x, y;
                if (road.StartY == road.EndY && road.StartY > first.CenterY - first.SideLength / 2m &&
                    road.StartY < first.CenterY + first.SideLength / 2m && Between(first.CenterX, road.StartX, road.EndX))
                { x = first.CenterX; y = road.StartY; }
                else if (road.StartX == road.EndX && road.StartX > first.CenterX - first.SideLength / 2m &&
                    road.StartX < first.CenterX + first.SideLength / 2m && Between(first.CenterY, road.StartY, road.EndY))
                { x = road.StartX; y = first.CenterY; }
                else continue;
                expected.Add((road.RoadCode, road.RoadOrder));
                if (!positions.TryGetValue((first.LogicPositionID, road.RoadCode, road.RoadOrder), out var p) ||
                    p.PositionX != x || p.PositionY != y) Fail("LN 的一对多线路关联不完整，请先按 J 并重新导出：" + group.Key);
            }
            if (!expected.SetEquals(group.Select(p => (p.RoadCode, p.RoadOrder))))
                Fail("LN 存在不属于当前穿越线路的关联：" + group.Key);
        }

        var sourceCrosses = CollectCrosses(map.Roads);
        if (sourceCrosses.Length != map.Crosses.Length || !sourceCrosses.ToHashSet().SetEquals(map.Crosses))
            Fail("Cross 集合与 road 中的双侧记录不一致。");
        foreach (var cross in map.Crosses)
        {
            if (!ValidCode(cross.RoadCode1) || !ValidCode(cross.RoadCode2) ||
                string.CompareOrdinal(cross.RoadCode1, cross.RoadCode2) <= 0 || cross.CrossState is < 1 or > 3 ||
                cross.IsChanged < 0 || !ValidCoordinate(cross.BDLongitude) || !ValidCoordinate(cross.BDLatitude) ||
                decimal.Truncate(cross.BDLongitude) != cross.BDLongitude || decimal.Truncate(cross.BDLatitude) != cross.BDLatitude)
                Fail("Cross 编码、通行方向、整数位置或 K 状态无效。");
            CheckSide(cross.RoadCode1, cross.RoadOrder1, cross.Percent1, cross);
            CheckSide(cross.RoadCode2, cross.RoadOrder2, cross.Percent2, cross);
            foreach (var p in map.Positions.GroupBy(p => p.LogicPositionID).Select(g => g.First()))
                if (Math.Abs(cross.BDLongitude - p.CenterX) <= p.SideLength / 2m &&
                    Math.Abs(cross.BDLatitude - p.CenterY) <= p.SideLength / 2m)
                    Fail("LN 内出现可换路 Cross；LN 多关联不能代替换路交点。");
        }
        void CheckSide(string code, int order, decimal percent, PublishedCross cross)
        {
            if (!roads.TryGetValue((code, order), out var road)) Fail("Cross 引用了不存在的路段。");
            CheckPoint(road!, percent, cross.BDLongitude, cross.BDLatitude, "Cross");
            // A nonterminal node belongs to its outgoing segment, matching the production exporter.
            if (cross.BDLongitude == road!.EndX && cross.BDLatitude == road.EndY && roads.ContainsKey((code, order + 1)))
                Fail("Cross 位于内部节点，却没有归属出段，请按 K 后重新导出。");
        }
    }

    private static PublishedCross[] CollectCrosses(PublishedRoad[] roads)
    {
        var crossByKey = new Dictionary<(string, string, decimal, decimal), (PublishedCross Cross, int Sides)>();
        foreach (var road in roads)
        {
            if (road?.Cross1 is null || road.Cross2 is null) Fail("road 的 Cross 数组缺失。");
            Add(road!, road!.Cross1, 1); Add(road, road.Cross2, 2);
        }
        foreach (var (_, value) in crossByKey)
            if (value.Sides != 3) Fail("Cross 缺少另一条线路中的配对记录。");
        return crossByKey.Values.Select(v => v.Cross).OrderBy(c => c.RoadCode1, StringComparer.Ordinal)
            .ThenBy(c => c.RoadCode2, StringComparer.Ordinal).ThenBy(c => c.BDLongitude).ThenBy(c => c.BDLatitude).ToArray();
        void Add(PublishedRoad road, PublishedCross[] crosses, int side)
        {
            foreach (var c in crosses)
            {
                if (c is null || (side == 1 ? (c.RoadCode1, c.RoadOrder1) : (c.RoadCode2, c.RoadOrder2)) != (road.RoadCode, road.RoadOrder))
                    Fail("Cross1/Cross2 所属线路或路段不正确。");
                var key = (c!.RoadCode1, c.RoadCode2, c.BDLongitude, c.BDLatitude);
                if (crossByKey.TryGetValue(key, out var previous))
                {
                    if (previous.Cross != c || (previous.Sides & side) != 0) Fail("Cross 双侧内容冲突或重复。");
                    crossByKey[key] = (c, previous.Sides | side);
                }
                else crossByKey.Add(key, (c, side));
            }
        }
    }

    private static void CheckPoint(PublishedRoad road, decimal percent, decimal x, decimal y, string description)
    {
        if (percent is < 0 or > 1 || !ValidCoordinate(x) || !ValidCoordinate(y) ||
            !Between(x, road.StartX, road.EndX) || !Between(y, road.StartY, road.EndY)) Fail(description + " 位置或百分比无效。");
        decimal dx = road.EndX - road.StartX, dy = road.EndY - road.StartY;
        if (dx * (y - road.StartY) != dy * (x - road.StartX)) Fail(description + " 不在线段上。");
        var actual = dx != 0 ? (x - road.StartX) / dx : (y - road.StartY) / dy;
        if (Math.Abs(actual - percent) > PercentTolerance) Fail(description + " 百分比与坐标不一致。");
    }

    private static HashSet<string> EnumerateSourceFiles(string directory)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var casePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Visit(directory, "");
        return result;
        void Visit(string current, string prefix)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) Fail("输入目录不能包含符号链接或目录联接。");
                var name = Path.GetFileName(entry); var relative = prefix + name;
                if (!casePaths.Add(relative)) Fail("输入目录含大小写冲突文件名。");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (prefix.Length != 0 || name is not ("road" or "tag" or "fp")) Fail("输入目录含未登记的子目录：" + relative);
                    Visit(entry, relative + "/");
                }
                else if (prefix.Length != 0 || !ResultFiles.Contains(name)) result.Add(relative);
            }
        }
    }
    private static bool ValidSourcePath(string path) => path == "RoadsName.txt" || Regex.IsMatch(path,
        @"\A(?:road/[A-Z]{10}_(?:0|[1-9][0-9]*)\.txt|tag/record_(?:0|[1-9][0-9]*)\.txt|fp/p[A-Z]{10}_[A-Z]{10}_(?:0|[1-9][0-9]*)\.txt)\z");
    private static bool ValidCode(string? code) => code is { Length: 10 } && code.All(c => c is >= 'A' and <= 'Z');
    private static bool ValidCoordinate(decimal value) => value is >= 0 and <= 500000;
    private static bool Between(decimal value, decimal a, decimal b) => value >= Math.Min(a, b) && value <= Math.Max(a, b);
    private static T Deserialize<T>(byte[] bytes, string path)
    {
        using var document = ParseJson(bytes, path);
        return document.RootElement.Deserialize<T>(JsonOptions) ?? throw new MapValidationException(path + " 内容为 null。");
    }
    private static JsonDocument ParseJson(byte[] bytes, string path)
    {
        var document = JsonDocument.Parse(bytes);
        try { Check(document.RootElement); return document; }
        catch { document.Dispose(); throw; }
        void Check(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                { if (!names.Add(property.Name)) Fail("JSON 含重复字段：" + path); Check(property.Value); }
            }
            else if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray()) Check(item);
        }
    }
    private static void EnsureNoReparsePoints(string path)
    {
        for (string? current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((Directory.Exists(current) || File.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                Fail("输入目录及父路径不能使用符号链接或目录联接。");
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Fail(string issue) => throw new MapValidationException(issue);
}
