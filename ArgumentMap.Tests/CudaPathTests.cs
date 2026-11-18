using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArgumentMap.Contracts;
using ArgumentMap.CudaObj;
using ArgumentMap.Export;
using ArgumentMap.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

[TestClass, TestCategory("CudaPath")]
public sealed partial class CudaPathTests
{
    private const string RoadA = "AAAAAAAAAA";
    private const string RoadB = "BBBBBBBBBB";
    private const string RoadC = "CCCCCCCCCC";
    private const string NodeA = "LLLLLLLLLL";
    private const string NodeB = "MMMMMMMMMM";
    private string? temporaryRoot;

    [TestCleanup]
    public void Cleanup()
    {
        if (temporaryRoot is null || !Directory.Exists(temporaryRoot)) return;
        var expectedParent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ArgumentMapCudaTests"));
        var fullPath = Path.GetFullPath(temporaryRoot);
        Assert.AreEqual(expectedParent, Path.GetDirectoryName(fullPath));
        Assert.IsTrue(Guid.TryParse(Path.GetFileName(fullPath), out _));
        Directory.Delete(fullPath, recursive: true);
    }

    [TestMethod, TestCategory("Unit")]
    public void CpuSolver_FindsDirectedWeightedShortestPathsAndValidBacktracking()
    {
        var graph = Graph(6,
        [
            (0, 1, 9), (0, 2, 2), (2, 1, 2), (1, 3, 1),
            (2, 3, 20), (3, 4, 3), (4, 0, 8)
        ], 0, 4);
        using var solver = new CpuPathSolver();
        var row = solver.Solve(graph, 0);
        CollectionAssert.AreEqual(new long[] { 0, 4, 2, 5, 8, long.MaxValue }, row.Distances);
        CollectionAssert.AreEqual(new[] { -2, 2, 0, 1, 3, -1 }, row.Predecessors);
        AssertValidPaths(graph, 0, row);
    }

    [TestMethod, TestCategory("Unit")]
    public void CpuSolver_DistancesBeyondInt32RemainExact()
    {
        var graph = Graph(4,
        [
            (0, 1, 3_000_000_000), (1, 2, 4_000_000_000),
            (0, 2, 9_000_000_000), (2, 3, 11)
        ], 0, 3);
        using var solver = new CpuPathSolver();
        var row = solver.Solve(graph, 0);
        Assert.AreEqual(7_000_000_011L, row.Distances[3]);
        CollectionAssert.AreEqual(new[] { -2, 0, 1, 2 }, row.Predecessors);
        AssertValidPaths(graph, 0, row);
    }

    [TestMethod, TestCategory("Unit")]
    public void CpuSolver_RejectsInt64OverflowInsteadOfWrappingIntoNegativeDistance()
    {
        var graph = Graph(3, [(0, 1, long.MaxValue - 10), (1, 2, 20)], 0, 2);
        using var solver = new CpuPathSolver();
        Assert.ThrowsExactly<OverflowException>(() => solver.Solve(graph, 0));
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CpuAndCuda_ChooseLongerFastBranchByTravelTimeInsteadOfShortSlowBranch()
    {
        // The short branch covers 2 × 10 units at speed 10 (10000 time units).
        // The longer branch covers 2 × 50 units at speed 500 (1000 time units).
        var graph = Graph(4, [(0, 1, 5000), (1, 3, 5000), (0, 2, 500), (2, 3, 500)], 0, 3);
        using var cpu = new CpuPathSolver();
        using var cuda = new CudaPathSolver();
        foreach (var solver in new IPathSolver[] { cpu, cuda })
        {
            var row = solver.Solve(graph, 0);
            Assert.AreEqual(1000L, row.Distances[3], solver.Name);
            Assert.AreEqual(2, row.Predecessors[3], solver.Name);
            Assert.AreEqual(0, row.Predecessors[2], solver.Name);
            AssertValidPaths(graph, 0, row);
        }
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CpuAndCuda_RejectSameInt64OverflowInsteadOfReturningWrappedDistances()
    {
        var graph = Graph(3, [(0, 1, long.MaxValue - 10), (1, 2, 20)], 0, 2);
        using var cpu = new CpuPathSolver();
        using var cuda = new CudaPathSolver();
        Assert.ThrowsExactly<OverflowException>(() => cpu.Solve(graph, 0));
        Assert.ThrowsExactly<OverflowException>(() => cuda.Solve(graph, 0));
    }

    [TestMethod, TestCategory("Unit")]
    public void CpuSolver_ZeroCostCyclesNeverCreateCyclicPredecessors()
    {
        var graph = ZeroCycleGraph();
        using var solver = new CpuPathSolver();
        foreach (var source in Enumerable.Range(0, graph.Nodes.Length))
        {
            var row = solver.Solve(graph, source);
            CollectionAssert.AreEqual(ReferenceDistances(graph, source), row.Distances);
            AssertValidPaths(graph, source, row);
        }
    }

    [TestMethod, TestCategory("Unit")]
    public void CpuSolver_EachSourceGetsIndependentState()
    {
        var graph = Graph(4, [(0, 1, 7), (1, 2, 2), (2, 0, 3), (2, 3, 4), (3, 1, 1)], 3, 0, 2);
        using var solver = new CpuPathSolver();
        var previousRows = new List<(int Source, PathRow Row, long[] Distances, int[] Predecessors)>();
        foreach (var source in graph.FpOrder)
        {
            var row = solver.Solve(graph, source);
            CollectionAssert.AreEqual(ReferenceDistances(graph, source), row.Distances);
            AssertValidPaths(graph, source, row);
            previousRows.Add((source, row, row.Distances.ToArray(), row.Predecessors.ToArray()));
        }
        foreach (var previous in previousRows)
        {
            CollectionAssert.AreEqual(previous.Distances, previous.Row.Distances);
            CollectionAssert.AreEqual(previous.Predecessors, previous.Row.Predecessors);
        }
    }

    [TestMethod, TestCategory("Unit")]
    public void CpuSolver_RespectsAlreadyRequestedCancellation()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        using var solver = new CpuPathSolver();
        Assert.Throws<OperationCanceledException>(() => solver.Solve(ZeroCycleGraph(), 0, source.Token));
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_MatchesCpuForDirectedPathsLongDistancesAndUnreachableNodes()
    {
        PathGraph[] graphs =
        [
            Graph(6, [(0, 1, 9), (0, 2, 2), (2, 1, 2), (1, 3, 1), (2, 3, 20), (3, 4, 3), (4, 0, 8)], 0, 4),
            Graph(4, [(0, 1, 3_000_000_000), (1, 2, 4_000_000_000), (0, 2, 9_000_000_000), (2, 3, 11)], 0, 3)
        ];
        using var cpu = new CpuPathSolver();
        using var cuda = new CudaPathSolver();
        StringAssert.Contains(cuda.Name.ToUpperInvariant(), "CUDA", "This test must execute the CUDA backend, never a CPU fallback.");
        foreach (var graph in graphs)
        foreach (var source in graph.FpOrder)
        {
            var actual = cuda.Solve(graph, source);
            CollectionAssert.AreEqual(cpu.Solve(graph, source).Distances, actual.Distances);
            AssertValidPaths(graph, source, actual);
        }
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_ZeroCostCyclesHaveValidPredecessorsForEverySource()
    {
        var graph = ZeroCycleGraph();
        using var cuda = new CudaPathSolver();
        foreach (var source in Enumerable.Range(0, graph.Nodes.Length))
        {
            var row = cuda.Solve(graph, source);
            CollectionAssert.AreEqual(ReferenceDistances(graph, source), row.Distances);
            AssertValidPaths(graph, source, row);
        }
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_CompetingDirectedRelaxationsMatchIndependentReference()
    {
        var random = new Random(731923);
        var edges = new List<(int From, int To, long Cost)>();
        for (var from = 0; from < 30; from++)
        for (var to = 0; to < 30; to++)
            if (from != to && random.Next(7) == 0) edges.Add((from, to, random.Next(0, 10000)));
        var graph = Graph(30, edges.ToArray(), 0, 4, 13, 29);
        using var cuda = new CudaPathSolver();
        using var cpu = new CpuPathSolver();
        foreach (var source in graph.FpOrder)
        {
            var expected = ReferenceDistances(graph, source);
            CollectionAssert.AreEqual(expected, cpu.Solve(graph, source).Distances);
            var actual = cuda.Solve(graph, source);
            CollectionAssert.AreEqual(expected, actual.Distances);
            AssertValidPaths(graph, source, actual);
        }
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_PreCancelledRequestDoesNotPreventReuseForAnotherSource()
    {
        var graph = ZeroCycleGraph();
        using var cuda = new CudaPathSolver();
        AssertValidPaths(graph, 0, cuda.Solve(graph, 0));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => cuda.Solve(graph, 2, cancellation.Token));
        var next = cuda.Solve(graph, 4);
        CollectionAssert.AreEqual(ReferenceDistances(graph, 4), next.Distances);
        AssertValidPaths(graph, 4, next);
    }

    [TestMethod, TestCategory("Unit")]
    public void Connectivity_WeakConnectionDoesNotSatisfyDirectedReachability()
    {
        var graph = Graph(3, [(0, 1, 10), (1, 2, 10)], 0, 2);
        var report = PathGraphReachabilityChecker.Check(graph);
        Assert.IsFalse(report.IsConnected);
        Assert.IsTrue(report.ComponentCount > 1);
        Assert.IsTrue(report.Issues.Length > 0);
        Assert.IsTrue(report.Issues.Any(issue => issue.From.NodeIndex != issue.To.NodeIndex && !string.IsNullOrWhiteSpace(issue.Message)));
    }

    [TestMethod, TestCategory("Unit")]
    public void Connectivity_DirectedCycleConnectsAllFpSources()
    {
        var graph = Graph(3, [(0, 1, 10), (1, 2, 10), (2, 0, 10)], 0, 1, 2);
        var report = PathGraphReachabilityChecker.Check(graph);
        Assert.IsTrue(report.IsConnected);
        Assert.AreEqual(1, report.ComponentCount);
        Assert.AreEqual(0, report.Issues.Length);
    }

    [TestMethod, TestCategory("Unit")]
    public void Connectivity_OneLogicalNodeOnSeparateRoadsDoesNotMergeItsFpAssociations()
    {
        var graph = new PathGraph(
            [new("FP", RoadA, 0, .5m, NodeA), new("FP", RoadB, 0, .5m, NodeA)],
            [[], []], [0, 1], [new(NodeA, RoadA, 0, .5m, 0), new(NodeA, RoadB, 0, .5m, 1)]);
        var report = PathGraphReachabilityChecker.Check(graph);
        Assert.IsFalse(report.IsConnected);
        Assert.AreEqual(2, report.ComponentCount);
        using var solver = new CpuPathSolver();
        var row = solver.Solve(graph, 0);
        Assert.AreEqual(long.MaxValue, row.Distances[1]);
        Assert.AreEqual(-1, row.Predecessors[1]);
    }

    [TestMethod, TestCategory("Unit")]
    public void ResultValidation_RejectsZeroCostPredecessorCycleEvenWithCorrectDistances()
    {
        var graph = Graph(3, [(0, 1, 0), (0, 2, 0), (1, 2, 0), (2, 1, 0)], 0, 1, 2);
        var row = new PathRow([0, 0, 0], [-2, 2, 1]);
        Assert.ThrowsExactly<InvalidOperationException>(() => PathRowValidation.Validate(graph, 0, row));
    }

    [TestMethod, TestCategory("Integration")]
    public void ExportRoundTrip_UsesPlanarTravelTimeAndPermittedRoadDirections()
    {
        var input = PublishFixture(TwoFpRoad(reverseAllowed: true));
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(input));
        var from = FindFp(graph, NodeA, RoadA);
        var to = FindFp(graph, NodeB, RoadA);
        using var solver = new CpuPathSolver();
        Assert.AreEqual(1000L, solver.Solve(graph, from).Distances[to], "5000 × 20 map units / speed 100.");
        Assert.AreEqual(1000L, solver.Solve(graph, to).Distances[from]);
        Assert.IsTrue(PathGraphReachabilityChecker.Check(graph).IsConnected);
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow(5, 20000L)]
    [DataRow(333, 301L)]
    [DataRow(500, 200L)]
    public void ExportRoundTrip_SpeedScaleUsesCeilingAndAcceptsBothRangeLimits(int speed, long expectedTime)
    {
        var source = TwoFpRoad(true);
        source = source with { Lines = source.Lines.Select(line => line with { Properties = line.Properties with { Speed = speed } }).ToArray() };
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(PublishFixture(source)));
        using var solver = new CpuPathSolver();
        Assert.AreEqual(expectedTime, solver.Solve(graph, FindFp(graph, NodeA, RoadA)).Distances[FindFp(graph, NodeB, RoadA)]);
    }

    [TestMethod, TestCategory("Unit")]
    public void Builder_AdjacentIntegerCrossesCostTenAndCrossTransfersCostZero()
    {
        // Half-unit FP/Cross gaps would put a transferable Cross inside an LN and are invalid.
        // Two integer Crosses one unit apart at speed 500 are the legal minimum positive movement.
        var source = CrossGapSnapshot(20, 23, 21, 22,
            [Node(NodeA, 21.5m, 10.5m)],
            [Position(NodeA, RoadB, .105m, 21, 10.5m), Position(NodeA, RoadC, .105m, 22, 10.5m)]);
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(PublishFixture(source)));
        var main = Enumerable.Range(0, graph.Nodes.Length).Where(i => graph.Nodes[i].RoadCode == RoadA).ToArray();
        Assert.AreEqual(2, main.Length);
        Assert.AreEqual(10L, graph.Edges[main[0]].Single(edge => edge.To == main[1]).Cost);
        Assert.AreEqual(10L, graph.Edges[main[1]].Single(edge => edge.To == main[0]).Cost);
        var crossOnB = Array.FindIndex(graph.Nodes, node => node.Kind == "Cross" && node.RoadCode == RoadB);
        Assert.AreEqual(0L, graph.Edges[crossOnB].Single(edge => edge.To == main[0]).Cost);
        Assert.AreEqual(0L, graph.Edges[main[0]].Single(edge => edge.To == crossOnB).Cost);
    }

    [TestMethod, TestCategory("Unit")]
    public void Builder_OneThirdAndTwoThirdPositionsUseExactCoordinatesBeforeCeiling()
    {
        var source = CrossGapSnapshot(20, 50, 30, 40,
            [Node(NodeA, 30.5m, 10.5m), Node(NodeB, 40.5m, 10.5m)],
            [Position(NodeA, RoadB, .105m, 30, 10.5m), Position(NodeB, RoadC, .105m, 40, 10.5m)]);
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(PublishFixture(source)));
        var main = Enumerable.Range(0, graph.Nodes.Length).Where(i => graph.Nodes[i].RoadCode == RoadA).ToArray();
        Assert.AreEqual(2, main.Length);
        Assert.AreEqual(.333333333333333333m, graph.Nodes[main[0]].Percent);
        Assert.AreEqual(.666666666666666667m, graph.Nodes[main[1]].Percent);
        Assert.AreEqual(100L, graph.Edges[main[0]].Single(edge => edge.To == main[1]).Cost,
            "The exact gap is 10 units; rounded thirds must not turn time 100 into 101.");
    }

    [TestMethod, TestCategory("Unit")]
    public void Builder_AccumulatesDifferentSegmentSpeedsAndDiagonalLengthBeforeRounding()
    {
        var source = Snapshot([Road(RoadA, true, 0, 10, 30, 10, 40, 20, 60, 20)],
            [Node(NodeA, 10.5m, 10.5m), Node(NodeB, 50.5m, 20.5m)],
            [Position(NodeA, RoadA, .35m, 10.5m, 10), Position(NodeB, RoadA, .525m, 50.5m, 20) with { RoadOrder = 2 }]);
        var map = PublishedMapReader.Read(PublishFixture(source));
        map = map with { Roads = map.Roads.Select(road => road with { Speed = road.RoadOrder switch { 0 => 100, 1 => 200, _ => 50 } }).ToArray() };
        var graph = PathGraphBuilder.Build(map);
        using var solver = new CpuPathSolver();
        // 5000 × (19.5/100 + 10√2/200 + 10.5/50) = 2378.553..., ceiling is 2379.
        Assert.AreEqual(2379L, solver.Solve(graph, FindFp(graph, NodeA, RoadA)).Distances[FindFp(graph, NodeB, RoadA)]);
        Assert.AreEqual(2379L, solver.Solve(graph, FindFp(graph, NodeB, RoadA)).Distances[FindFp(graph, NodeA, RoadA)]);
    }

    [TestMethod, TestCategory("Integration")]
    public void ExportRoundTrip_OneWayRoadCannotBeTraversedBackward()
    {
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(PublishFixture(TwoFpRoad(reverseAllowed: false))));
        var from = FindFp(graph, NodeA, RoadA);
        var to = FindFp(graph, NodeB, RoadA);
        using var solver = new CpuPathSolver();
        Assert.AreEqual(1000L, solver.Solve(graph, from).Distances[to]);
        Assert.AreEqual(long.MaxValue, solver.Solve(graph, to).Distances[from]);
        Assert.IsFalse(PathGraphReachabilityChecker.Check(graph).IsConnected);
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow(1, true, true)]
    [DataRow(2, false, true)]
    [DataRow(3, true, false)]
    public void ExportRoundTrip_CrossTransferPreservesCanonicalOneWayState(int state, bool aToB, bool bToA)
    {
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(PublishFixture(CrossingFpRoads(state))));
        var a = FindFp(graph, NodeA, RoadA);
        var b = FindFp(graph, NodeB, RoadB);
        using var solver = new CpuPathSolver();
        var fromA = solver.Solve(graph, a);
        var fromB = solver.Solve(graph, b);
        Assert.AreEqual(aToB ? 1950L : long.MaxValue, fromA.Distances[b]);
        Assert.AreEqual(bToA ? 1950L : long.MaxValue, fromB.Distances[a]);
        Assert.AreEqual(aToB && bToA, PathGraphReachabilityChecker.Check(graph).IsConnected);
        AssertValidPaths(graph, a, fromA);
        AssertValidPaths(graph, b, fromB);
    }

    [TestMethod, TestCategory("Integration")]
    public void ExportRoundTrip_MultiplePositionsOfOneLnRemainSeparateUnconnectedFpEntries()
    {
        var source = Snapshot(
            [Road(RoadA, true, 0, 10, 30, 10), Road(RoadB, true, 0, 12, 30, 12)],
            [Node(NodeA, 10.5m, 10.5m)],
            [Position(NodeA, RoadA, .35m, 10.5m, 10), Position(NodeA, RoadB, .35m, 10.5m, 12)]);
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(PublishFixture(source)));
        Assert.AreEqual(2, graph.FpEntries.Length);
        Assert.AreEqual(2, graph.FpOrder.Length);
        Assert.IsTrue(graph.FpEntries.All(fp => fp.LogicPositionID == NodeA));
        var a = FindFp(graph, NodeA, RoadA);
        var b = FindFp(graph, NodeA, RoadB);
        Assert.AreNotEqual(a, b);
        using var solver = new CpuPathSolver();
        Assert.AreEqual(long.MaxValue, solver.Solve(graph, a).Distances[b]);
        Assert.AreEqual(long.MaxValue, solver.Solve(graph, b).Distances[a]);
        Assert.IsFalse(PathGraphReachabilityChecker.Check(graph).IsConnected);
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow(38), DataRow(39)]
    public void ExportRoundTrip_CompatibleSchemasReachConnectivityAndPathCalculation(int schemaVersion)
    {
        var input = PublishFixture(TwoFpRoad(true));
        var manifestPath = Path.Combine(input, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllBytes(manifestPath))!.AsObject();
        manifest["SchemaVersion"] = schemaVersion;
        File.WriteAllBytes(manifestPath, JsonSerializer.SerializeToUtf8Bytes(manifest));
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(input));
        Assert.IsTrue(PathGraphReachabilityChecker.Check(graph).IsConnected);
        using var solver = new CpuPathSolver();
        var start = FindFp(graph, NodeA, RoadA);
        var end = FindFp(graph, NodeB, RoadA);
        Assert.AreNotEqual(long.MaxValue, solver.Solve(graph, start).Distances[end]);
        // Accepting a schema must not bypass integrity validation.
        File.AppendAllText(Path.Combine(input, $"road/{RoadA}_0.txt"), " ");
        Assert.ThrowsExactly<MapValidationException>(() => PublishedMapReader.Read(input));
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow(2, 37), DataRow(2, 40), DataRow(1, 39), DataRow(3, 39)]
    public void ExportRoundTrip_UnknownSchemaOrFormatStillRejected(int formatVersion, int schemaVersion)
    {
        var input = PublishFixture(TwoFpRoad(true));
        var manifestPath = Path.Combine(input, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllBytes(manifestPath))!.AsObject();
        manifest["SchemaVersion"] = schemaVersion;
        manifest["FormatVersion"] = formatVersion;
        File.WriteAllBytes(manifestPath, JsonSerializer.SerializeToUtf8Bytes(manifest));
        var error = Assert.ThrowsExactly<MapValidationException>(() => PublishedMapReader.Read(input));
        StringAssert.Contains(error.Message, $"当前格式 {formatVersion}、架构 {schemaVersion}");
    }

    [TestMethod, TestCategory("Integration")]
    public void ExportRoundTrip_ModifiedPayloadFailsManifestHashCheck()
    {
        var input = PublishFixture(TwoFpRoad(true));
        var roadFile = Path.Combine(input, $"road/{RoadA}_0.txt");
        File.AppendAllText(roadFile, " ");
        Assert.ThrowsExactly<MapValidationException>(() => PublishedMapReader.Read(input));
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow(4)]
    [DataRow(501)]
    public void ExportRoundTrip_InvalidSpeedIsRejectedEvenWhenManifestHashIsValid(int speed)
    {
        var input = PublishFixture(TwoFpRoad(true));
        RewriteJsonFileAndManifest(input, $"road/{RoadA}_0.txt", json => json["Speed"] = speed);
        Assert.ThrowsExactly<MapValidationException>(() => PublishedMapReader.Read(input));
    }

    [TestMethod, TestCategory("Integration")]
    public void ExportRoundTrip_LegacyCrossRequiresNumericCoordinateFields()
    {
        var input = PublishFixture(CrossingFpRoads(1));
        RewriteJsonFileAndManifest(input, $"road/{RoadB}_0.txt", json => json["Cross1"]![0]!["BDLongitude"] = "30");
        Assert.ThrowsExactly<MapValidationException>(() => PublishedMapReader.Read(input));
    }

    [TestMethod, TestCategory("Integration")]
    public void Pipeline_DisconnectedGraphStopsBeforeSolverCreationAndPreservesExistingResults()
    {
        var input = PublishFixture(TwoFpRoad(false));
        var output = TemporaryPath("results");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "fpOrder.json"), "[previous]");
        File.WriteAllText(Path.Combine(output, "resultommm22x.txt"), "previous result");
        var factoryCalls = 0;
        var failure = Assert.ThrowsExactly<ConnectivityException>(() => PathCalculation.Run(input, output, () =>
        {
            factoryCalls++;
            return new CpuPathSolver();
        }));
        Assert.AreEqual(0, factoryCalls, "Preflight must finish before CPU/CUDA initialization.");
        Assert.IsFalse(failure.Report.IsConnected);
        Assert.AreEqual("[previous]", File.ReadAllText(Path.Combine(output, "fpOrder.json")));
        Assert.AreEqual("previous result", File.ReadAllText(Path.Combine(output, "resultommm22x.txt")));
        Assert.AreEqual(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
    }

    [TestMethod, TestCategory("Integration")]
    public void Pipeline_CheckOnlyDoesNotInitializeSolverOrCreateResults()
    {
        var input = PublishFixture(TwoFpRoad(true));
        var output = TemporaryPath("results");
        var calls = 0;
        var result = PathCalculation.Run(input, output, () => { calls++; return new CpuPathSolver(); }, checkOnly: true);
        Assert.IsTrue(result.CheckOnly);
        Assert.AreEqual(0, calls);
        Assert.IsFalse(Directory.Exists(output));
    }

    [TestMethod, TestCategory("Integration")]
    public void Pipeline_WritesFpOrderAndAllNodePredecessorRowsInSourceMajorOrder()
    {
        var input = PublishFixture(TwoFpRoad(true));
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(input));
        var output = TemporaryPath("results");
        var result = PathCalculation.Run(input, output, () => new CpuPathSolver(), verifyWithCpu: true);
        Assert.AreEqual(graph.Nodes.Length, result.NodeCount);
        Assert.AreEqual(graph.FpOrder.Length, result.FpCount);
        var fpOrder = JsonSerializer.Deserialize<int[]>(File.ReadAllText(Path.Combine(output, "fpOrder.json")))!;
        var predecessors = JsonSerializer.Deserialize<int[]>(File.ReadAllText(Path.Combine(output, "resultommm22x.txt")))!;
        CollectionAssert.AreEqual(graph.FpOrder, fpOrder);
        Assert.AreEqual(graph.FpOrder.Length * graph.Nodes.Length, predecessors.Length);
        using var solver = new CpuPathSolver();
        for (var sourceIndex = 0; sourceIndex < graph.FpOrder.Length; sourceIndex++)
        {
            var source = graph.FpOrder[sourceIndex];
            var row = solver.Solve(graph, source);
            var actual = predecessors.Skip(sourceIndex * graph.Nodes.Length).Take(graph.Nodes.Length).ToArray();
            CollectionAssert.AreEqual(row.Predecessors, actual);
            Assert.AreEqual(-2, actual[source]);
            AssertValidPaths(graph, source, new(row.Distances, actual));
        }
        using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "path-index.json")));
        Assert.AreEqual(graph.Nodes.Length, index.RootElement.GetProperty("Nodes").GetArrayLength());
        Assert.AreEqual(graph.FpEntries.Length, index.RootElement.GetProperty("FpEntries").GetArrayLength());
        Assert.AreEqual(graph.Edges.Length, index.RootElement.GetProperty("Edges").GetArrayLength());
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void Pipeline_CudaResultsAreVerifiedAgainstCpuBeforePublication()
    {
        var input = PublishFixture(CrossingFpRoads(1));
        var output = TemporaryPath("results");
        var result = PathCalculation.Run(input, output, () => new CudaPathSolver(), verifyWithCpu: true);
        StringAssert.Contains(result.Backend.ToUpperInvariant(), "CUDA");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "path-manifest.json")));
        Assert.IsTrue(manifest.RootElement.GetProperty("VerifiedWithCpu").GetBoolean());
        var predecessors = JsonSerializer.Deserialize<int[]>(File.ReadAllText(Path.Combine(output, "resultommm22x.txt")))!;
        Assert.AreEqual((long)result.FpCount * result.NodeCount, predecessors.LongLength);
    }

    [TestMethod, TestCategory("Integration")]
    public void Pipeline_InvalidSolverRowNeverReplacesPreviousFiles()
    {
        var input = PublishFixture(TwoFpRoad(true));
        var output = TemporaryPath("results");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "fpOrder.json"), "old order");
        File.WriteAllText(Path.Combine(output, "resultommm22x.txt"), "old predecessors");
        Assert.ThrowsExactly<IOException>(() => PathCalculation.Run(input, output, () => new InvalidRowSolver()));
        Assert.AreEqual("old order", File.ReadAllText(Path.Combine(output, "fpOrder.json")));
        Assert.AreEqual("old predecessors", File.ReadAllText(Path.Combine(output, "resultommm22x.txt")));
        Assert.AreEqual(2, Directory.GetFiles(output).Length);
    }

    [TestMethod, TestCategory("Integration")]
    public void Pipeline_CancellationAfterFirstCompletedRowPreservesExistingResults()
    {
        var input = PublishFixture(TwoFpRoad(true));
        var output = TemporaryPath("results");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "fpOrder.json"), "old order");
        File.WriteAllText(Path.Combine(output, "resultommm22x.txt"), "old predecessors");
        using var cancellation = new CancellationTokenSource();
        var completedRow = false;
        Assert.Throws<OperationCanceledException>(() => PathCalculation.Run(input, output, () => new CpuPathSolver(),
            log: message =>
            {
                if (!message.StartsWith("已完成 1/", StringComparison.Ordinal)) return;
                completedRow = true;
                cancellation.Cancel();
            }, cancellationToken: cancellation.Token));
        Assert.IsTrue(completedRow, "Cancellation must happen during computation, after a row was written to staging.");
        Assert.AreEqual("old order", File.ReadAllText(Path.Combine(output, "fpOrder.json")));
        Assert.AreEqual("old predecessors", File.ReadAllText(Path.Combine(output, "resultommm22x.txt")));
        Assert.AreEqual(2, Directory.GetFiles(output).Length);
    }

    [TestMethod, TestCategory("Integration")]
    public void Pipeline_CanPublishBesideInputAndBackUpPreviousResultsWithoutChangingMapFiles()
    {
        var input = PublishFixture(TwoFpRoad(true));
        var original = Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(input, path), File.ReadAllBytes, StringComparer.Ordinal);
        PathCalculation.Run(input, input, () => new CpuPathSolver());
        var priorResult = File.ReadAllBytes(Path.Combine(input, "resultommm22x.txt"));
        var result = PathCalculation.Run(input, input, () => new CpuPathSolver());
        Assert.IsNotNull(result.BackupDirectory);
        CollectionAssert.AreEqual(priorResult, File.ReadAllBytes(Path.Combine(result.BackupDirectory, "resultommm22x.txt")));
        foreach (var (relative, bytes) in original)
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(input, relative)), relative);
        Assert.AreEqual(2, PublishedMapReader.Read(input).Positions.Length);
    }

    [TestMethod, TestCategory("Integration")]
    public void Pipeline_PublishFailureAfterMovingOldFilesRestoresCompletePreviousGeneration()
    {
        var input = PublishFixture(TwoFpRoad(true));
        var output = TemporaryPath("results");
        PathCalculation.Run(input, output, () => new CpuPathSolver());
        var previous = Directory.EnumerateFiles(output).ToDictionary(path => Path.GetFileName(path)!, File.ReadAllBytes, StringComparer.Ordinal);
        Assert.AreEqual(4, previous.Count);
        using (var held = new FileStream(Path.Combine(output, "resultommm22x.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsExactly<IOException>(() => PathCalculation.Run(input, output, () => new CpuPathSolver()));
        Assert.AreEqual(previous.Count, Directory.GetFiles(output).Length);
        foreach (var (name, bytes) in previous)
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(output, name!)), name);
    }

    private sealed class InvalidRowSolver : IPathSolver
    {
        public string Name => "Intentionally invalid test solver";
        public PathRow Solve(PathGraph graph, int source, CancellationToken cancellationToken = default)
        {
            using var cpu = new CpuPathSolver();
            var row = cpu.Solve(graph, source, cancellationToken);
            row.Predecessors[source] = -1;
            return row;
        }
        public void Dispose() { }
    }

    private string PublishFixture(ExportSnapshot snapshot)
    {
        var input = TemporaryPath("input-" + Guid.NewGuid().ToString("N"));
        ExportPublisher.Publish(ExportPlanBuilder.Build(snapshot), input);
        return input;
    }

    private static int FindFp(PathGraph graph, string node, string road) =>
        graph.FpEntries.Single(entry => entry.LogicPositionID == node && entry.RoadCode == road).NodeIndex;

    private static ExportSnapshot TwoFpRoad(bool reverseAllowed) => Snapshot(
        [Road(RoadA, reverseAllowed, 0, 10, 40, 10)],
        [Node(NodeA, 10.5m, 10.5m), Node(NodeB, 30.5m, 10.5m)],
        [Position(NodeA, RoadA, .2625m, 10.5m, 10), Position(NodeB, RoadA, .7625m, 30.5m, 10)]);

    private static ExportSnapshot CrossingFpRoads(int state) => Snapshot(
        [Road(RoadA, true, 0, 30, 60, 30), Road(RoadB, true, 30, 0, 30, 60)],
        [Node(NodeA, 10.5m, 30.5m), Node(NodeB, 30.5m, 10.5m)],
        [Position(NodeA, RoadA, .175m, 10.5m, 30), Position(NodeB, RoadB, .175m, 30, 10.5m)],
        [new(RoadB, RoadA, 30, 30, 0, 0, .5m, .5m, 1, 1, (CrossState)state, 1, 0)]);

    private static ExportSnapshot CrossGapSnapshot(int startX, int endX, int crossBX, int crossCX,
        ExportLogicalNode[] nodes, ExportPosition[] positions)
    {
        var roads = new[] { Road(RoadA, true, startX, 50, endX, 50), Road(RoadB, true, crossBX, 0, crossBX, 100), Road(RoadC, true, crossCX, 0, crossCX, 100) }
            .Select(road => road with { Properties = road.Properties with { Speed = 500 } }).ToArray();
        return Snapshot(roads, nodes, positions,
        [
            new(RoadB, RoadA, crossBX, 50, 0, 0, .5m, decimal.Round((decimal)(crossBX - startX) / (endX - startX), 18), 1, 1, CrossState.Connected, 1, 0),
            new(RoadC, RoadA, crossCX, 50, 0, 0, .5m, decimal.Round((decimal)(crossCX - startX) / (endX - startX), 18), 1, 1, CrossState.Connected, 1, 0)
        ]);
    }

    private static ExportLine Road(string code, bool reverseAllowed, params int[] coordinates) =>
        new(code, "owner", false, 0, 1, new() { RoadName = code, Speed = 100, PassInOpposeDirection = (short)(reverseAllowed ? 1 : 0) },
            Enumerable.Range(0, coordinates.Length / 2).Select(index =>
                new ExportLineNode(index, coordinates[index * 2], coordinates[index * 2 + 1], 0)).ToArray());

    private static ExportLogicalNode Node(string code, decimal x, decimal y) =>
        new(code, "owner", 1, x, y, 8, new() { Value = "¬", LogicLanguage = "¬(?)" });

    private static ExportPosition Position(string node, string road, decimal percent, decimal x, decimal y) =>
        new(node, road, 0, percent, x, y, 1, 1);

    private static ExportSnapshot Snapshot(ExportLine[] lines, ExportLogicalNode[] nodes, ExportPosition[] positions,
        ExportCross[]? crosses = null) => new(MySqlLineRepository.CurrentSchemaVersion,
            new(2026, 10, 30, 0, 0, 0, TimeSpan.Zero), lines, crosses ?? [], nodes, positions);

    private static void RewriteJsonFileAndManifest(string directory, string relativePath, Action<JsonObject> edit)
    {
        var path = Path.Combine(directory, relativePath);
        var json = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        edit(json);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(json);
        File.WriteAllBytes(path, bytes);
        var manifestPath = Path.Combine(directory, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllBytes(manifestPath))!.AsObject();
        var file = manifest["Files"]!.AsArray().Single(entry => entry!["Path"]!.GetValue<string>() == relativePath)!;
        file["Bytes"] = bytes.Length;
        file["Sha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        File.WriteAllBytes(manifestPath, JsonSerializer.SerializeToUtf8Bytes(manifest));
    }

    private string TemporaryPath(string name)
    {
        temporaryRoot ??= Path.Combine(Path.GetTempPath(), "ArgumentMapCudaTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(temporaryRoot);
        return Path.Combine(temporaryRoot, name);
    }

    private static PathGraph ZeroCycleGraph() => Graph(5,
    [
        (0, 1, 0), (1, 0, 0), (1, 2, 0), (2, 1, 0),
        (2, 3, 4), (0, 3, 8), (3, 4, 0), (4, 3, 0), (4, 0, 5)
    ], 0, 2, 4);

    private static PathGraph Graph(int count, (int From, int To, long Cost)[] connections, params int[] fpOrder)
    {
        var nodes = Enumerable.Range(0, count).Select(i => new PathNode("FP", RoadA, i, 0, NodeCode(i))).ToArray();
        var edges = Enumerable.Range(0, count).Select(i => connections.Where(edge => edge.From == i)
            .Select(edge => new GraphEdge(edge.To, edge.Cost)).ToArray()).ToArray();
        return new(nodes, edges, fpOrder, fpOrder.Select(i => new FpEntry(NodeCode(i), RoadA, i, 0, i)).ToArray());
    }

    private static string NodeCode(int index)
    {
        var code = Enumerable.Repeat('A', 10).ToArray();
        for (var i = code.Length - 1; i >= 0; i--) { code[i] = (char)('A' + index % 26); index /= 26; }
        return new string(code);
    }

    private static long[] ReferenceDistances(PathGraph graph, int source)
    {
        // Independent small-graph Bellman-Ford oracle; no predecessor tie policy is assumed.
        var distances = Enumerable.Repeat(long.MaxValue, graph.Nodes.Length).ToArray();
        distances[source] = 0;
        for (var round = 1; round < graph.Nodes.Length; round++)
        {
            var changed = false;
            for (var from = 0; from < graph.Nodes.Length; from++)
            {
                if (distances[from] == long.MaxValue) continue;
                foreach (var edge in graph.Edges[from])
                {
                    var next = checked(distances[from] + edge.Cost);
                    if (next >= distances[edge.To]) continue;
                    distances[edge.To] = next;
                    changed = true;
                }
            }
            if (!changed) break;
        }
        return distances;
    }

    private static void AssertValidPaths(PathGraph graph, int source, PathRow row)
    {
        Assert.AreEqual(graph.Nodes.Length, row.Distances.Length);
        Assert.AreEqual(graph.Nodes.Length, row.Predecessors.Length);
        Assert.AreEqual(0L, row.Distances[source]);
        Assert.AreEqual(-2, row.Predecessors[source]);
        for (var target = 0; target < graph.Nodes.Length; target++)
        {
            if (row.Distances[target] == long.MaxValue)
            {
                Assert.AreEqual(-1, row.Predecessors[target]);
                continue;
            }
            var seen = new HashSet<int>();
            var current = target;
            while (current != source)
            {
                Assert.IsTrue(seen.Add(current), $"Predecessor cycle from source {source}, target {target}.");
                var predecessor = row.Predecessors[current];
                Assert.IsTrue(predecessor >= 0 && predecessor < graph.Nodes.Length, $"Invalid predecessor for {current}.");
                Assert.IsTrue(graph.Edges[predecessor].Any(edge => edge.To == current &&
                    row.Distances[predecessor] + edge.Cost == row.Distances[current]),
                    $"Predecessor {predecessor} → {current} must be a shortest-path edge.");
                current = predecessor;
            }
        }
    }
}
