using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArgumentMap.CudaObj;
using ArgumentMap.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Integration")]
    [DataRow("missing")]
    [DataRow("extra")]
    public void Integration_SourceFileSetMustMatchExportManifest(string change)
    {
        var input = PublishFixture(TwoFpRoad(true));
        if (change == "missing") File.Delete(Path.Combine(input, $"fp/p{NodeA}_{RoadA}_0.txt"));
        else File.WriteAllText(Path.Combine(input, "unexpected.txt"), "unlisted payload");

        Assert.ThrowsExactly<MapValidationException>(() => PublishedMapReader.Read(input));
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow("cross-sides")]
    [DataRow("fp-embedded")]
    [DataRow("tag-gap")]
    public void Integration_ValidHashesDoNotHideBrokenCrossFpOrTagRelationships(string change)
    {
        var input = PublishFixture(CrossingFpRoads(1));
        if (change == "cross-sides")
            RewriteJsonFileAndManifest(input, $"road/{RoadB}_0.txt", json => json["Cross1"]![0]!["CrossState"] = 2);
        else if (change == "fp-embedded")
            RewriteJsonFileAndManifest(input, $"fp/p{NodeA}_{RoadA}_0.txt", json => json["Info"] = "conflicts with embedded road copy");
        else
        {
            // Keep the number of tags and every file hash valid, but create the sequence 1,2 instead of 0,1.
            File.Move(Path.Combine(input, "tag/record_0.txt"), Path.Combine(input, "tag/record_2.txt"));
            EditExportManifest(input, manifest =>
                manifest["Files"]!.AsArray().Single(entry => entry!["Path"]!.GetValue<string>() == "tag/record_0.txt")!["Path"] = "tag/record_2.txt");
        }

        Assert.ThrowsExactly<MapValidationException>(() => PublishedMapReader.Read(input));
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow("../outside.txt")]
    [DataRow("road\\AAAAAAAAAA_0.txt")]
    [DataRow("E:/outside.txt")]
    public void Integration_ManifestPathsCannotEscapeThePublishedMap(string invalidPath)
    {
        var input = PublishFixture(TwoFpRoad(true));
        EditExportManifest(input, manifest => manifest["Files"]!.AsArray()[0]!["Path"] = invalidPath);

        var failure = Assert.ThrowsExactly<MapValidationException>(() => PublishedMapReader.Read(input));
        StringAssert.Contains(failure.Message, "路径");
    }

    [TestMethod, TestCategory("Integration")]
    public void Integration_SourcePayloadChangedDuringComputationPreventsPublication()
    {
        var input = PublishFixture(TwoFpRoad(true));
        var output = TemporaryPath("results");
        PathCalculation.Run(input, output, () => new CpuPathSolver());
        var previous = ReadDirectoryBytes(output);
        var changed = false;

        Assert.ThrowsExactly<IOException>(() => PathCalculation.Run(input, output, () => new CpuPathSolver(),
            log: message =>
            {
                if (changed || !message.StartsWith("已完成 1/", StringComparison.Ordinal)) return;
                // The manifest itself is unchanged: publication must recheck actual source file hashes.
                File.AppendAllText(Path.Combine(input, $"road/{RoadA}_0.txt"), " ");
                changed = true;
            }));

        Assert.IsTrue(changed, "Mutation must occur after solving has started.");
        AssertDirectoryBytes(previous, output);
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow("input")]
    [DataRow("output")]
    public void Integration_DirectoryLeaseContentionNeverInitializesSolverOrChangesOutput(string lockedDirectory)
    {
        var input = PublishFixture(TwoFpRoad(true));
        var output = TemporaryPath("results");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "existing.txt"), "keep this result");
        var previous = ReadDirectoryBytes(output);
        var directory = lockedDirectory == "input" ? input : output;
        var leasePath = Path.Combine(Path.GetDirectoryName(directory)!, $".{Path.GetFileName(directory)}.ArgumentMap.export.lock");
        var factoryCalls = 0;
        using (var lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsExactly<IOException>(() => PathCalculation.Run(input, output, () =>
            {
                factoryCalls++;
                return new CpuPathSolver();
            }));

        Assert.AreEqual(0, factoryCalls);
        AssertDirectoryBytes(previous, output);
        // A failed attempt must release any other leases it already acquired.
        Assert.IsTrue(PathCalculation.Run(input, output, () => throw new AssertFailedException("Check-only must not initialize a solver."),
            checkOnly: true).CheckOnly);
        AssertDirectoryBytes(previous, output);
    }

    [TestMethod, TestCategory("Integration")]
    public void Integration_ThreeFpCrossResultsRoundTripWithVerifiedHashesAndCompleteSourceMajorRows()
    {
        var input = PublishFixture(ThreeFpCrossingRoads());
        var output = TemporaryPath("results");
        var result = PathCalculation.Run(input, output, () => new CpuPathSolver(), verifyWithCpu: true);
        var fpOrder = JsonSerializer.Deserialize<int[]>(File.ReadAllBytes(Path.Combine(output, "fpOrder.json")))!;
        var predecessors = JsonSerializer.Deserialize<int[]>(File.ReadAllBytes(Path.Combine(output, "resultommm22x.txt")))!;
        using var indexDocument = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "path-index.json")));
        var index = indexDocument.RootElement;
        var graph = new PathGraph(index.GetProperty("Nodes").Deserialize<PathNode[]>()!,
            index.GetProperty("Edges").Deserialize<GraphEdge[][]>()!, fpOrder,
            index.GetProperty("FpEntries").Deserialize<FpEntry[]>()!);
        Assert.AreEqual(3, graph.FpOrder.Length);
        Assert.IsTrue(graph.Nodes.Any(node => node.Kind == "Cross"));
        Assert.AreEqual((long)graph.FpOrder.Length * graph.Nodes.Length, predecessors.LongLength);
        using var cpu = new CpuPathSolver();
        for (var sourceIndex = 0; sourceIndex < graph.FpOrder.Length; sourceIndex++)
        {
            var source = graph.FpOrder[sourceIndex];
            Assert.AreEqual(source, graph.FpEntries[sourceIndex].NodeIndex);
            var expected = cpu.Solve(graph, source);
            var row = predecessors.Skip(sourceIndex * graph.Nodes.Length).Take(graph.Nodes.Length).ToArray();
            CollectionAssert.AreEqual(expected.Predecessors, row);
            AssertValidPaths(graph, source, new(expected.Distances, row));
        }

        using var manifestDocument = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "path-manifest.json")));
        var manifest = manifestDocument.RootElement;
        Assert.AreEqual("ArgumentMap.CudaObj", manifest.GetProperty("Producer").GetString());
        Assert.AreEqual(result.NodeCount, manifest.GetProperty("NodeCount").GetInt32());
        Assert.AreEqual(3, manifest.GetProperty("FpCount").GetInt32());
        Assert.AreEqual(predecessors.LongLength, manifest.GetProperty("PredecessorCount").GetInt64());
        Assert.AreEqual(-1, manifest.GetProperty("Unreachable").GetInt32());
        Assert.AreEqual(-2, manifest.GetProperty("Source").GetInt32());
        var sourceHash = Hash(File.ReadAllBytes(Path.Combine(input, "manifest.json")));
        Assert.AreEqual(sourceHash, manifest.GetProperty("SourceManifestSha256").GetString()!.ToUpperInvariant());
        Assert.AreEqual(sourceHash, index.GetProperty("SourceManifestSha256").GetString()!.ToUpperInvariant());
        var entries = manifest.GetProperty("Files").EnumerateArray().ToArray();
        CollectionAssert.AreEquivalent(new[] { "fpOrder.json", "resultommm22x.txt", "path-index.json" },
            entries.Select(entry => entry.GetProperty("Path").GetString()).ToArray());
        foreach (var entry in entries)
        {
            var bytes = File.ReadAllBytes(Path.Combine(output, entry.GetProperty("Path").GetString()!));
            Assert.AreEqual(bytes.LongLength, entry.GetProperty("Bytes").GetInt64());
            Assert.AreEqual(Hash(bytes), entry.GetProperty("Sha256").GetString()!.ToUpperInvariant());
        }
    }

    [TestMethod, TestCategory("Integration")]
    public void Integration_NestedOutputIsRejectedBeforePollutingTheSourceSnapshot()
    {
        var input = PublishFixture(TwoFpRoad(true));
        var original = ReadDirectoryBytes(input);
        var output = Path.Combine(input, "calculated-results");
        var factoryCalls = 0;
        Assert.ThrowsExactly<InvalidOperationException>(() => PathCalculation.Run(input, output, () =>
        {
            factoryCalls++;
            return new CpuPathSolver();
        }));
        Assert.AreEqual(0, factoryCalls);
        Assert.IsFalse(Directory.Exists(output));
        AssertDirectoryBytes(original, input);
    }

    [TestMethod, TestCategory("Integration")]
    public async Task Integration_CliHelpAndInvalidArgumentsHaveIndependentProcessExitCodes()
    {
        var help = await RunCliAsync("--help");
        Assert.AreEqual(0, help.ExitCode, help.Error);
        StringAssert.Contains(help.Output, "fpOrder.json");
        StringAssert.Contains(help.Output, "--check");

        var invalidBackend = await RunCliAsync("--input", TemporaryPath("nonexistent-input"), "--backend", "invalid-backend");
        Assert.AreEqual(1, invalidBackend.ExitCode);
        StringAssert.Contains(invalidBackend.Error, "backend");
        var missingValue = await RunCliAsync("--input");
        Assert.AreEqual(1, missingValue.ExitCode);
        StringAssert.Contains(missingValue.Error, "参数无效");
    }

    [TestMethod, TestCategory("Integration")]
    public async Task Integration_CliCheckReturnsTwoForDisconnectedFpWithoutWritingResults()
    {
        var input = PublishFixture(TwoFpRoad(false));
        var output = TemporaryPath("cli-results");
        var result = await RunCliAsync("--input", input, "--output", output, "--backend", "cpu", "--check");
        Assert.AreEqual(2, result.ExitCode, result.Output + result.Error);
        StringAssert.Contains(result.Error, "有向连通性");
        Assert.IsFalse(Directory.Exists(output));
    }

    [TestMethod, TestCategory("Integration")]
    public async Task Integration_CliCpuWritesReadableResultsAndMatchesSourceGraph()
    {
        var input = PublishFixture(ThreeFpCrossingRoads());
        var output = TemporaryPath("cli-results");
        var result = await RunCliAsync("--input", input, "--output", output, "--backend", "cpu", "--verify");
        Assert.AreEqual(0, result.ExitCode, result.Output + result.Error);
        StringAssert.Contains(result.Output, "CPU");
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(input));
        var order = JsonSerializer.Deserialize<int[]>(File.ReadAllBytes(Path.Combine(output, "fpOrder.json")))!;
        var predecessors = JsonSerializer.Deserialize<int[]>(File.ReadAllBytes(Path.Combine(output, "resultommm22x.txt")))!;
        CollectionAssert.AreEqual(graph.FpOrder, order);
        Assert.AreEqual((long)order.Length * graph.Nodes.Length, predecessors.LongLength);
        using var solver = new CpuPathSolver();
        for (var i = 0; i < order.Length; i++)
        {
            var expected = solver.Solve(graph, order[i]);
            var actual = predecessors.Skip(i * graph.Nodes.Length).Take(graph.Nodes.Length).ToArray();
            AssertValidPaths(graph, order[i], new(expected.Distances, actual));
        }
        Assert.IsTrue(File.Exists(Path.Combine(output, "path-index.json")));
        Assert.IsTrue(File.Exists(Path.Combine(output, "path-manifest.json")));
    }

    private static ExportSnapshot ThreeFpCrossingRoads()
    {
        const string nodeC = "NNNNNNNNNN";
        var source = CrossingFpRoads(1);
        return source with
        {
            LogicalNodes = [.. source.LogicalNodes, Node(nodeC, 50.5m, 30.5m)],
            Positions = [.. source.Positions, Position(nodeC, RoadA, decimal.Round(50.5m / 60m, 18), 50.5m, 30)]
        };
    }

    private static void EditExportManifest(string directory, Action<JsonObject> change)
    {
        var path = Path.Combine(directory, "manifest.json");
        var json = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        change(json);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(json));
    }

    private static Dictionary<string, byte[]> ReadDirectoryBytes(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(directory, path), File.ReadAllBytes, StringComparer.Ordinal);

    private static void AssertDirectoryBytes(IReadOnlyDictionary<string, byte[]> expected, string directory)
    {
        var actual = ReadDirectoryBytes(directory);
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), actual.Keys.ToArray());
        foreach (var (path, bytes) in expected) CollectionAssert.AreEqual(bytes, actual[path], path);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private Task<CliResult> RunCliAsync(params string[] arguments) => RunCliWithInputAsync(null, arguments);

    private async Task<CliResult> RunCliWithInputAsync(string? input, params string[] arguments)
    {
        var assembly = Path.Combine(AppContext.BaseDirectory, "ArgumentMap.CudaObj.dll");
        Assert.IsTrue(File.Exists(assembly), "The actual CudaObj CLI assembly must be built alongside the tests.");
        Assert.IsTrue(File.Exists(Path.ChangeExtension(assembly, ".runtimeconfig.json")), "The CLI runtimeconfig must be copied to test output.");
        var workingDirectory = TemporaryPath("cli-working");
        Directory.CreateDirectory(workingDirectory);
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory
        };
        start.ArgumentList.Add(assembly);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new AssertFailedException("Failed to start the real CudaObj CLI.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (input is not null)
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new AssertFailedException("CudaObj CLI did not finish within 30 seconds.");
        }
        return new(process.ExitCode, await output, await error);
    }

    private sealed record CliResult(int ExitCode, string Output, string Error);
}
