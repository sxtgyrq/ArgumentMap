using System.Text.Json;

namespace ArgumentMap.Export;

public sealed record ExportPublishResult(string OutputDirectory, string? BackupDirectory, int FileCount);

/// <summary>Prepare and verify a complete sibling directory before replacing any previous export.</summary>
public static class ExportPublisher
{
    public static ExportPublishResult Publish(ExportPlan plan, string outputDirectory)
    {
        var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        var parent = Path.GetDirectoryName(output);
        if (string.IsNullOrEmpty(parent) || string.Equals(output, Path.GetPathRoot(output), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("导出目录不能是磁盘根目录。");
        EnsureNoReparsePoints(output);
        if (File.Exists(output)) throw new IOException("导出路径已被文件占用。");
        ValidateRelativeFiles(plan);
        Directory.CreateDirectory(parent);
        var name = Path.GetFileName(output);
        var lockPath = Path.Combine(parent, $".{name}.ArgumentMap.export.lock");
        EnsureNoReparsePoints(lockPath);
        using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        EnsureOwnedOrEmpty(output);

        var stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", System.Globalization.CultureInfo.InvariantCulture);
        var suffix = stamp + "-" + Guid.NewGuid().ToString("N")[..8];
        var staging = Path.Combine(parent, $".{name}.staging-{suffix}");
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var (relative, bytes) in plan.Files)
            {
                var path = Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            foreach (var (relative, bytes) in plan.Files)
            {
                var written = File.ReadAllBytes(Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!written.AsSpan().SequenceEqual(bytes)) throw new IOException($"文件写入校验失败：{relative}");
            }
            VerifyManifest(staging, plan);
            EnsureNoReparsePoints(output);
            EnsureOwnedOrEmpty(output);
            string? backup = null;
            if (Directory.Exists(output))
            {
                backup = Path.Combine(parent, $"{name}.backup-{suffix}");
                // Both resolved targets stay in the explicitly selected parent; never delete old data.
                Directory.Move(output, backup);
            }
            try { Directory.Move(staging, output); }
            catch
            {
                if (backup is not null && !Directory.Exists(output)) Directory.Move(backup, output);
                throw;
            }
            return new(output, backup, plan.Files.Count);
        }
        catch (Exception error)
        {
            throw new IOException($"导出发布未完成。已有导出已保留；临时文件目录：{staging}。{error.Message}", error);
        }
    }

    private static void ValidateRelativeFiles(ExportPlan plan)
    {
        if (!plan.Files.ContainsKey("manifest.json") || !plan.Files.ContainsKey("RoadsName.txt"))
            throw new InvalidOperationException("导出计划缺少清单或线路名称文件。");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in plan.Files.Keys)
        {
            if (Path.IsPathRooted(path) || path.Contains('\\') || path.Contains(':') ||
                path.Split('/').Any(p => p is "" or "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                !seen.Add(path))
                throw new InvalidOperationException("导出计划含有不安全或重复的文件路径。");
        }
    }

    private static void VerifyManifest(string directory, ExportPlan plan)
    {
        using var doc = JsonDocument.Parse(plan.Files["manifest.json"]);
        var root = doc.RootElement;
        if (root.GetProperty("Producer").GetString() != ExportPlanBuilder.Producer ||
            root.GetProperty("FormatVersion").GetInt32() != ExportPlanBuilder.FormatVersion)
            throw new InvalidOperationException("导出清单格式无效。");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in root.GetProperty("Files").EnumerateArray())
        {
            var relative = entry.GetProperty("Path").GetString()!;
            if (!plan.Files.ContainsKey(relative) || relative == "manifest.json" || !seen.Add(relative))
                throw new InvalidOperationException("导出清单含有无效文件引用。");
            var bytes = File.ReadAllBytes(Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (bytes.LongLength != entry.GetProperty("Bytes").GetInt64() ||
                ExportPlanBuilder.Hash(bytes) != entry.GetProperty("Sha256").GetString())
                throw new IOException($"导出清单校验失败：{relative}");
        }
        if (seen.Count != plan.Files.Count - 1) throw new IOException("导出清单文件数量不一致。");
    }

    private static void EnsureOwnedOrEmpty(string directory)
    {
        if (!Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any()) return;
        var manifest = Path.Combine(directory, "manifest.json");
        EnsureNoReparsePoints(manifest);
        if (File.Exists(manifest))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(manifest));
                if (doc.RootElement.TryGetProperty("Producer", out var producer) &&
                    producer.GetString() == ExportPlanBuilder.Producer) return;
            }
            catch (JsonException) { }
        }
        throw new InvalidOperationException("目标目录已有其他项目的数据，未覆盖。请用 -OutputPath 指定一个新的导出目录。");
    }

    private static void EnsureNoReparsePoints(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((Directory.Exists(current) || File.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("导出目录及其父路径不能使用符号链接或目录联接。");
    }
}
