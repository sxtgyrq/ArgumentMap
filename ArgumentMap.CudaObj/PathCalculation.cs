using System.Security.Cryptography;
using System.Text.Json;

namespace ArgumentMap.CudaObj;

public sealed record CalculationResult(string OutputDirectory, int NodeCount, int FpCount,
    string Backend, string? BackupDirectory, bool CheckOnly);

public static class PathCalculation
{
    internal static readonly string[] ResultFiles = ["fpOrder.json", "resultommm22x.txt", "path-index.json", "path-manifest.json"];
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static CalculationResult Run(string inputDirectory, string outputDirectory,
        Func<IPathSolver> solverFactory, bool checkOnly = false, bool verifyWithCpu = false,
        Action<string>? log = null, CancellationToken cancellationToken = default,
        int batchSize = BatchSizeInput.Default, Func<int, int>? selectBatchSize = null)
    {
        if (batchSize <= 0) throw new ArgumentOutOfRangeException(nameof(batchSize));
        var input = Path.TrimEndingDirectorySeparator(Path.GetFullPath(inputDirectory));
        var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        EnsureSafePath(input);
        EnsureSafePath(output);
        if (output.StartsWith(input + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("结果目录不能是地图导出目录的子目录；可以使用同一目录或独立目录。");
        if (!Directory.Exists(input)) throw new DirectoryNotFoundException($"地图导出目录不存在：{input}。请先运行 Export.cmd。");
        using var leases = new DirectoryLeases([input, output]);
        cancellationToken.ThrowIfCancellationRequested();
        log?.Invoke("[1/4] 读取导出快照，校验 manifest、SHA-256、线路、Cross 和 FP 关联。");
        var map = PublishedMapReader.Read(input);
        var roadCount = map.Roads.Select(r => r.RoadCode).Distinct().Count()+map.LinesWithoutSegments.Length;
        log?.Invoke($"已加载：{map.Positions.Length} 个 LN 关联，{roadCount} 条线路（包含没有 LN 的线路）。");
        log?.Invoke("连通性前置检查：按线路行驶方向和 Cross 换线方向检查入口；仅出口为第 0 段、percent = 0 不拦截。");
        CrossStartPreflight.Validate(map, cancellationToken);
        log?.Invoke("[2/4] 按旧版线路搜索规则检查每个 LN 关联位置的往返，以及每条线路起点到参照关联位置的可达性；不按 LN 编码合并位置。");
        var connectivity = ConnectivityChecker.Check(map, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!connectivity.IsConnected) throw new ConnectivityException(connectivity);
        log?.Invoke("旧版线路搜索通过；继续核对实际路径图中的全部 FP 关联位置。");
        if (map.Positions.Length == 0)
            throw new MapValidationException("线路起点的连通性已通过，但地图没有 LN 关联点，无法生成 FP 路径矩阵。只检查连通性可使用 --check。");
        // Road starts are preflight checkpoints only. Preserve path node indices,
        // FP row order and movement rounding in the existing result format.
        var graph = PathGraphBuilder.Build(map);
        // Same FP positions and edges as the solver. Road starts retain their legacy
        // outgoing-only check above and are deliberately absent from this graph.
        var pathConnectivity = PathGraphReachabilityChecker.Check(graph);
        if (!pathConnectivity.IsConnected) throw new PathGraphConnectivityException(pathConnectivity);
        log?.Invoke($"连通性通过：{graph.FpOrder.Length} 个具体关联位置在实际路径图中互相可达，线路起点检查通过。");
        if (checkOnly) return new(output, graph.Nodes.Length, map.Positions.Length, "未启动路径计算", null, true);

        if (selectBatchSize is not null) batchSize = selectBatchSize(graph.FpOrder.Length);
        if (batchSize <= 0) throw new ArgumentOutOfRangeException(nameof(batchSize));
        cancellationToken.ThrowIfCancellationRequested();
        var effectiveBatchSize = Math.Min(batchSize, graph.FpOrder.Length);
        log?.Invoke($"每批计算 {batchSize} 个起点，共 {graph.FpOrder.Length} 个；末批按实际剩余数量计算。");

        // The GPU/backend is deliberately initialized only after connectivity succeeds.
        using var solver = solverFactory();
        using var reference = verifyWithCpu ? new CpuPathSolver() : null;
        log?.Invoke($"[3/4] 计算最小总耗时路径：{solver.Name}；耗时使用 Int64。");
        var parent = Path.GetDirectoryName(output)!;
        var suffix = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8];
        var staging = Path.Combine(parent, $".{Path.GetFileName(output)}.paths-staging-{suffix}");
        Directory.CreateDirectory(staging);
        try
        {
            WriteJson(Path.Combine(staging, "fpOrder.json"), graph.FpOrder);
            WriteJson(Path.Combine(staging, "path-index.json"), new
            {
                FormatVersion = 1, SourceManifestSha256 = map.ManifestSha256,
                IndexMeaning = "FP associations, ordered by LogicPositionID/RoadCode/RoadOrder; LN identity does not add graph edges",
                Nodes = graph.Nodes, FpEntries = graph.FpEntries, Edges = graph.Edges
            });
            long elements = 0;
            using (var stream = new FileStream(Path.Combine(staging, "resultommm22x.txt"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartArray();
                    for (var batchStart = 0; batchStart < graph.FpOrder.Length;)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var count = Math.Min(effectiveBatchSize, graph.FpOrder.Length - batchStart);
                        var sources = graph.FpOrder.AsSpan(batchStart, count).ToArray();
                        log?.Invoke($"开始批次：起点 {batchStart + 1}–{batchStart + count}/{graph.FpOrder.Length}，本批 {count} 个。");
                        var rows = solver is IBatchedPathSolver batched
                            ? batched.SolveBatch(graph, sources, cancellationToken)
                            : sources.Select(source => solver.Solve(graph, source, cancellationToken)).ToArray();
                        if (rows.Length != count) throw new InvalidOperationException("批次返回的结果行数不正确。");
                        for (var offset = 0; offset < count; offset++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var i = batchStart + offset;
                            var source = sources[offset];
                            var row = rows[offset];
                            PathRowValidation.Validate(graph, source, row);
                            PathRowValidation.ValidateFpTargets(graph, source, row);
                            if (reference is not null)
                            {
                                var expected = reference.Solve(graph, source, cancellationToken);
                                if (!expected.Distances.AsSpan().SequenceEqual(row.Distances) ||
                                    !expected.Predecessors.AsSpan().SequenceEqual(row.Predecessors))
                                    throw new InvalidOperationException($"FP 行 {i} 的 GPU/CPU 结果不一致，已停止发布。");
                            }
                            foreach (var predecessor in row.Predecessors) writer.WriteNumberValue(predecessor);
                            elements = checked(elements + row.Predecessors.LongLength);
                            writer.Flush();
                            log?.Invoke($"已完成 {i + 1}/{graph.FpOrder.Length}：{graph.FpEntries[i].LogicPositionID} / {graph.FpEntries[i].RoadCode}_{graph.FpEntries[i].RoadOrder}");
                        }
                        batchStart += count;
                    }
                    writer.WriteEndArray();
                    writer.Flush();
                }
                stream.Flush(true);
            }
            if (elements != checked((long)graph.FpOrder.Length * graph.Nodes.Length))
                throw new IOException("结果前驱矩阵元素数量不一致。");
            var entries = ResultFiles.Where(f => f != "path-manifest.json").Select(f =>
            {
                var file = Path.Combine(staging, f);
                return new { Path = f, Bytes = new FileInfo(file).Length, Sha256 = HashFile(file) };
            }).ToArray();
            WriteJson(Path.Combine(staging, "path-manifest.json"), new
            {
                Producer = "ArgumentMap.CudaObj", FormatVersion = 1, CreatedAtUtc = DateTimeOffset.UtcNow,
                SourceManifestSha256 = map.ManifestSha256, Backend = solver.Name, VerifiedWithCpu = verifyWithCpu,
                Algorithm = "LegacyRemainingTimePropagation.v1",
                BatchSize = batchSize, EffectiveBatchSize = effectiveBatchSize,
                NodeCount = graph.Nodes.Length, FpCount = graph.FpOrder.Length, PredecessorCount = elements,
                ConnectivityScope = "FP association round trips + RoadStart to reference FP", ConnectivityPolicy = ConnectivityChecker.Policy, RoadStartCount = roadCount,
                PathGraphReachabilityVerified = true,
                PathCrossPolicy = "1:both;2:Road1ToRoad2;3:Road2ToRoad1", UnreachableFpAssociationPairs = 0L,
                DistanceType = "Int64", IndexType = "Int32", Unreachable = -1, Source = -2,
                Layout = "result[startFpIndex * NodeCount + targetNodeIndex]",
                MovementCost = "max(10, ceil(sum(5000 * planarLength / segmentSpeed))); zero-distance and Cross transfer = 0",
                Files = entries
            });
            // Re-read every source hash before publication, not just the manifest timestamp.
            if (PublishedMapReader.Read(input).ManifestSha256 != map.ManifestSha256)
                throw new IOException("计算期间地图快照发生变化，请重新计算。");
            foreach (var entry in entries)
                if (new FileInfo(Path.Combine(staging, entry.Path)).Length != entry.Bytes || HashFile(Path.Combine(staging, entry.Path)) != entry.Sha256)
                    throw new IOException($"结果写入校验失败：{entry.Path}");
            cancellationToken.ThrowIfCancellationRequested();
            log?.Invoke("[4/4] 校验完成，发布前驱矩阵和索引文件。");
            var backup = Publish(staging, output, suffix);
            return new(output, graph.Nodes.Length, graph.FpOrder.Length, solver.Name, backup, false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new IOException($"路径计算/发布未完成：{error.Message}；计算暂存目录：{staging}", error);
        }
    }

    private static string? Publish(string staging, string output, string suffix)
    {
        EnsureSafePath(output);
        Directory.CreateDirectory(output);
        var existing = ResultFiles.Where(f => File.Exists(Path.Combine(output, f))).ToArray();
        foreach (var name in ResultFiles)
        {
            EnsureSafePath(Path.Combine(output, name));
            if (Directory.Exists(Path.Combine(output, name))) throw new IOException($"结果文件名被文件夹占用：{name}");
        }
        string? backup = existing.Length == 0 ? null : Path.Combine(Path.GetDirectoryName(output)!, $"{Path.GetFileName(output)}.paths-backup-{suffix}");
        if (backup is not null) Directory.CreateDirectory(backup);
        var saved = new List<string>();
        var installed = new List<string>();
        try
        {
            // Remove the completion marker first; install the new marker last.
            foreach (var name in existing.OrderBy(n => n == "path-manifest.json" ? 0 : 1))
            {
                File.Move(Path.Combine(output, name), Path.Combine(backup!, name));
                saved.Add(name);
            }
            foreach (var name in ResultFiles)
            {
                File.Move(Path.Combine(staging, name), Path.Combine(output, name));
                installed.Add(name);
            }
        }
        catch (Exception publishError)
        {
            try
            {
                foreach (var name in installed.AsEnumerable().Reverse()) File.Move(Path.Combine(output, name), Path.Combine(staging, name));
                foreach (var name in saved.AsEnumerable().Reverse()) File.Move(Path.Combine(backup!, name), Path.Combine(output, name));
            }
            catch (Exception rollbackError)
            {
                throw new IOException($"发布失败且自动恢复未完成。请保留暂存目录 {staging} 和备份目录 {backup}。{rollbackError.Message}", publishError);
            }
            throw new IOException("发布失败，旧结果已恢复。", publishError);
        }
        // Publication has succeeded. Failure to remove an empty staging folder must
        // not misreport valid installed results as a failed computation.
        try { Directory.Delete(staging); } // No recursive deletion.
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return backup;
    }

    private static void WriteJson<T>(string path, T value)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, value, JsonOptions);
        stream.Flush(true);
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static void EnsureSafePath(string path)
    {
        if (Path.TrimEndingDirectorySeparator(path) == Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path)!))
            throw new IOException("输入/输出不能是磁盘根目录。");
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("地图和结果路径不能经过符号链接或目录联接。");
    }

    private sealed class DirectoryLeases : IDisposable
    {
        private readonly List<FileStream> streams = [];
        public DirectoryLeases(IEnumerable<string> directories)
        {
            try
            {
                foreach (var directory in directories.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
                {
                    var parent = Path.GetDirectoryName(directory)!;
                    Directory.CreateDirectory(parent);
                    // Shares the exporter's lease so it cannot swap out the source snapshot mid-calculation.
                    var path = Path.Combine(parent, $".{Path.GetFileName(directory)}.ArgumentMap.export.lock");
                    EnsureSafePath(path);
                    streams.Add(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
                }
            }
            catch { Dispose(); throw new IOException("地图或结果目录正被其他导出/计算进程使用，或没有访问权限。"); }
        }
        public void Dispose() { foreach (var stream in streams) stream.Dispose(); }
    }
}
