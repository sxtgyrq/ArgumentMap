using System.IO;
using System.Text.Json;
using ArgumentMap.CudaObj;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Unit")]
    [DataRow(null, 40)]
    [DataRow("", 40)]
    [DataRow("invalid", 40)]
    [DataRow("2147483648", 40)]
    [DataRow("0", 10)]
    [DataRow("-5", 10)]
    [DataRow("2", 2)]
    public void BatchInput_PreservesLegacyDefaults(string? input, int expected) =>
        Assert.AreEqual(expected, BatchSizeInput.ParseLegacyInput(input));

    [TestMethod, TestCategory("Integration")]
    public void BatchPipeline_PreservesPositionOrderAndHandlesPartialLastBatch()
    {
        var input = PublishFixture(ThreeFpCrossingRoads());
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(input));
        var solver = new RecordingBatchSolver();
        var output = TemporaryPath("batched");
        var logs = new List<string>();
        var prompts = 0;
        PathCalculation.Run(input, output, () => solver, log: logs.Add, selectBatchSize: count =>
        {
            Assert.AreEqual(3, count);
            Assert.IsTrue(logs.Any(line => line.StartsWith("连通性通过：")));
            prompts++;
            return 2;
        });
        Assert.AreEqual(1, prompts);
        CollectionAssert.AreEqual(new[] { 2, 1 }, solver.Batches.Select(batch => batch.Length).ToArray());
        CollectionAssert.AreEqual(graph.FpOrder, solver.Batches.SelectMany(batch => batch).ToArray());
        var baseline = TemporaryPath("serial");
        PathCalculation.Run(input, baseline, () => new CpuPathSolver(), batchSize: 1);
        foreach (var file in new[] { "fpOrder.json", "resultommm22x.txt", "path-index.json" })
            CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(baseline, file)), File.ReadAllBytes(Path.Combine(output, file)), file);
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "path-manifest.json")));
        Assert.AreEqual(2, manifest.RootElement.GetProperty("BatchSize").GetInt32());
    }

    [TestMethod, TestCategory("Integration")]
    public void BatchPrompt_IsNotCalledForCheckOnlyOrFailedConnectivity()
    {
        var valid = PublishFixture(TwoFpRoad(true));
        PathCalculation.Run(valid, TemporaryPath("check"), () => throw new AssertFailedException("solver initialized"),
            checkOnly: true, selectBatchSize: _ => throw new AssertFailedException("prompted"));
        var invalid = PublishFixture(TwoFpRoad(false));
        Assert.ThrowsExactly<ConnectivityException>(() => PathCalculation.Run(invalid, TemporaryPath("failed"),
            () => throw new AssertFailedException("solver initialized"),
            selectBatchSize: _ => throw new AssertFailedException("prompted")));
    }

    [TestMethod, TestCategory("Integration")]
    public async Task BatchCli_ReadsQuantityAfterValidationAndSupportsExplicitArgument()
    {
        var input = PublishFixture(ThreeFpCrossingRoads());
        var output = TemporaryPath("cli-batch");
        var result = await RunCliWithInputAsync("2\n", "--input", input, "--output", output,
            "--backend", "cpu", "--prompt-batch-size");
        Assert.AreEqual(0, result.ExitCode, result.Output + result.Error);
        Assert.IsTrue(result.Output.IndexOf("输入并行计算的数量", StringComparison.Ordinal) >
            result.Output.IndexOf("连通性通过：", StringComparison.Ordinal));
        StringAssert.Contains(result.Output, "本批 1 个");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "path-manifest.json")));
        Assert.AreEqual(2, manifest.RootElement.GetProperty("BatchSize").GetInt32());
        var direct = await RunCliAsync("--input", input, "--output", TemporaryPath("direct-batch"),
            "--backend", "cpu", "--batch-size", "1");
        Assert.AreEqual(0, direct.ExitCode, direct.Error);
        Assert.IsFalse(direct.Output.Contains("输入并行计算的数量"));
        var check = await RunCliWithInputAsync("2\n", "--input", input, "--check", "--prompt-batch-size");
        Assert.AreEqual(0, check.ExitCode, check.Error);
        Assert.IsFalse(check.Output.Contains("输入并行计算的数量"));
        var bad = await RunCliAsync("--batch-size", "0");
        Assert.AreEqual(1, bad.ExitCode);
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaBatch_MatchesCpuWithReorderedRepeatedSourcesAndChangingCapacity()
    {
        using var cuda = new CudaPathSolver();
        using var cpu = new CpuPathSolver();
        AssertRealGpu(cuda);
        var graph = ZeroCycleGraph();
        var saved = new List<(PathRow Row, long[] Distances, int[] Predecessors)>();
        foreach (var sources in new int[][] { [4, 0, 2, 0], [1], [3, 2], [4, 0, 2, 0] })
        {
            var rows = cuda.SolveBatch(graph, sources);
            for (var i = 0; i < sources.Length; i++)
            {
                var expected = cpu.Solve(graph, sources[i]);
                CollectionAssert.AreEqual(expected.Distances, rows[i].Distances);
                CollectionAssert.AreEqual(expected.Predecessors, rows[i].Predecessors);
                AssertValidPaths(graph, sources[i], rows[i]);
                saved.Add((rows[i], rows[i].Distances.ToArray(), rows[i].Predecessors.ToArray()));
            }
        }
        foreach (var old in saved)
        {
            CollectionAssert.AreEqual(old.Distances, old.Row.Distances);
            CollectionAssert.AreEqual(old.Predecessors, old.Row.Predecessors);
        }
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaBatch_CompletedRowsWaitForLongerRowsWithoutCorruption()
    {
        var graph = Graph(513, Enumerable.Range(0, 512).Select(i => (i, i + 1, 3_000_000_000L)).ToArray(), 0, 128, 512);
        using var cuda = new CudaPathSolver();
        var rows = cuda.SolveBatch(graph, graph.FpOrder);
        for (var i = 0; i < rows.Length; i++)
        {
            var source = graph.FpOrder[i];
            CollectionAssert.AreEqual(Enumerable.Range(0, 513).Select(n => n < source ? long.MaxValue : (n - source) * 3_000_000_000L).ToArray(), rows[i].Distances);
            CollectionAssert.AreEqual(Enumerable.Range(0, 513).Select(n => n < source ? -1 : n == source ? -2 : n - 1).ToArray(), rows[i].Predecessors);
        }
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaBatch_OverflowAndInvalidInputDoNotPoisonNextBatch()
    {
        var graph = Graph(3, [(0, 1, long.MaxValue - 1), (1, 2, 1)], 0);
        using var cuda = new CudaPathSolver();
        Assert.ThrowsExactly<OverflowException>(() => cuda.SolveBatch(graph, [2, 0]));
        Assert.ThrowsExactly<ArgumentException>(() => cuda.SolveBatch(graph, []));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => cuda.SolveBatch(graph, [3]));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => cuda.SolveBatch(graph, [1], canceled.Token));
        var rows = cuda.SolveBatch(graph, [1, 2]);
        CollectionAssert.AreEqual(new long[] { long.MaxValue, 0, 1 }, rows[0].Distances);
        CollectionAssert.AreEqual(new long[] { long.MaxValue, long.MaxValue, 0 }, rows[1].Distances);
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaBatch_PublishedMatrixIsIdenticalAcrossBatchSizes()
    {
        var input = PublishFixture(ThreeFpCrossingRoads());
        byte[]? matrix = null;
        foreach (var batch in new[] { 1, 2, 40 })
        {
            var output = TemporaryPath("gpu-batch-" + batch);
            PathCalculation.Run(input, output, () => new CudaPathSolver(), verifyWithCpu: true, batchSize: batch);
            var current = File.ReadAllBytes(Path.Combine(output, "resultommm22x.txt"));
            if (matrix is not null) CollectionAssert.AreEqual(matrix, current);
            matrix = current;
        }
    }

    private sealed class RecordingBatchSolver : IBatchedPathSolver
    {
        private readonly CpuPathSolver cpu = new();
        public string Name => "Recorded batches";
        public List<int[]> Batches { get; } = [];
        public PathRow Solve(PathGraph graph, int source, CancellationToken cancellationToken = default) =>
            throw new AssertFailedException("Pipeline must use the batch interface.");
        public PathRow[] SolveBatch(PathGraph graph, int[] sources, CancellationToken cancellationToken = default)
        {
            Batches.Add(sources.ToArray());
            return sources.Select(source => cpu.Solve(graph, source, cancellationToken)).ToArray();
        }
        public void Dispose() => cpu.Dispose();
    }
}
