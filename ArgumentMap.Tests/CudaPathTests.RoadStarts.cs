using System.Globalization;
using System.IO;
using System.Text.Json;
using ArgumentMap.Contracts;
using ArgumentMap.CudaObj;
using ArgumentMap.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PublishedCross = ArgumentMap.CudaObj.PublishedCross;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Unit")]
    public void RoadStarts_MixedCheckpointSetsMatchIndependentAllPairsReachability()
    {
        foreach (var original in UnitRandomGraphs(528163, 48))
        {
            var indices = Enumerable.Range(0, original.Nodes.Length).Except(original.FpOrder).ToArray();
            if (indices.Length == 0) continue;
            var nodes = original.Nodes.ToArray();
            foreach (var i in indices) nodes[i] = new("RoadStart", NodeCode(i), 0, 0, null);
            var graph = original with
            {
                Nodes = nodes,
                RoadStarts = indices.Select(i => new RoadStartEntry(NodeCode(i), 100 + i, 200, i)).ToArray()
            };
            var oracle = UnitFloydWarshall(graph);
            var targets = graph.FpOrder.Concat(indices).ToArray();
            var report = PathGraphReachabilityChecker.Check(graph);
            Assert.AreEqual(targets.All(a => targets.All(b => oracle[a, b].HasValue)), report.IsConnected);
            var representatives = new List<int>();
            foreach (var i in targets)
                if (!representatives.Any(j => oracle[i, j].HasValue && oracle[j, i].HasValue)) representatives.Add(i);
            Assert.AreEqual(representatives.Count, report.ComponentCount);
            foreach (var issue in report.Issues)
                Assert.IsFalse(oracle[issue.From.NodeIndex, issue.To.NodeIndex].HasValue);
            foreach (var i in targets.Where(i => !oracle[targets[0], i].HasValue || !oracle[i, targets[0]].HasValue))
                Assert.IsTrue(report.Issues.Any(issue => issue.From.NodeIndex == i || issue.To.NodeIndex == i),
                    "Every checkpoint outside the reference component must appear in diagnostics.");
        }
    }

    [TestMethod, TestCategory("Unit")]
    public void RoadStarts_InvalidCheckpointRegistrationIsRejected()
    {
        var graph = PathGraphBuilder.BuildForConnectivity(new PublishedMap([RoadStartSegment(RoadA, 0, 10, 40, 10)], [], []));
        var start = graph.RoadStarts.Single();
        foreach (var starts in new RoadStartEntry[][]
        {
            [], [start, start], [start with { NodeIndex = -1 }], [start with { NodeIndex = graph.Nodes.Length }],
            [start with { RoadCode = RoadB }], [start with { X = -1 }], [start with { Y = 500001 }]
        })
            Assert.ThrowsExactly<InvalidOperationException>(() => PathGraphReachabilityChecker.Check(graph with { RoadStarts = starts }));
        Assert.IsTrue(PathGraphReachabilityChecker.Check(graph).IsConnected);
        Assert.ThrowsExactly<MapValidationException>(() => PathGraphReachabilityChecker.Check(new PublishedMap([], [], [])));
    }

    [TestMethod, TestCategory("Unit")]
    public void RoadStarts_FpConnectedButNoLnIsolatedRoadMustFailAndReportItsActualCoordinates()
    {
        var map = RoadStartFpMap();
        map = map with { Roads = [.. map.Roads, RoadStartSegment(RoadB, 100, 200, 140, 200)] };
        Assert.IsTrue(PathGraphReachabilityChecker.Check(PathGraphBuilder.Build(map)).IsConnected,
            "The fixture deliberately passes the previous FP-only rule.");
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var report = PathGraphReachabilityChecker.Check(map);
            Assert.IsFalse(report.IsConnected);
            Assert.AreEqual(2, report.ComponentCount);
            var failures = report.Issues.Where(issue => issue.From.RoadCode == RoadB || issue.To.RoadCode == RoadB).ToArray();
            Assert.AreEqual(2, failures.Length, "The isolated start must be unreachable in both directions.");
            foreach (var issue in failures)
            {
                var isolated = issue.From.RoadCode == RoadB ? issue.From : issue.To;
                Assert.AreEqual("RoadStart", isolated.Kind);
                Assert.AreEqual<decimal?>(100m, isolated.PositionX);
                Assert.AreEqual<decimal?>(200m, isolated.PositionY);
                StringAssert.Contains(issue.Message, RoadB);
                StringAssert.Contains(issue.Message, "X=100");
                StringAssert.Contains(issue.Message, "Y=200");
            }
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [TestMethod, TestCategory("Unit")]
    public void RoadStarts_ExactlyOneGeometricStartPerRoadRegardlessOfSegmentOrInputOrder()
    {
        var map = new PublishedMap(
        [
            RoadStartSegment(RoadB, 300, 400, 340, 400),
            RoadStartSegment(RoadA, 40, 20, 40, 60) with { RoadOrder = 1 },
            RoadStartSegment(RoadA, 10, 20, 40, 20)
        ], [], []);
        var graph = PathGraphBuilder.BuildForConnectivity(map);
        GraphValidation.Validate(graph);
        Assert.AreEqual(2, graph.RoadStarts.Length);
        CollectionAssert.AreEqual(new[] { RoadA, RoadB }, graph.RoadStarts.Select(start => start.RoadCode).ToArray());
        var first = graph.RoadStarts.Single(start => start.RoadCode == RoadA);
        Assert.AreEqual(10, first.X);
        Assert.AreEqual(20, first.Y);
        Assert.AreEqual("RoadStart", graph.Nodes[first.NodeIndex].Kind);
        Assert.AreEqual(0, graph.Nodes[first.NodeIndex].RoadOrder);
        Assert.AreEqual(0m, graph.Nodes[first.NodeIndex].Percent);
        Assert.AreEqual(0, graph.FpOrder.Length);
        Assert.IsFalse(PathGraphReachabilityChecker.Check(graph).IsConnected);
    }

    [TestMethod, TestCategory("Unit"), DataRow(1, true), DataRow(2, false), DataRow(3, false)]
    public void RoadStarts_CrossAtBothStartsHonorsCrossDirectionWithoutInventingTransfer(int state, bool connected)
    {
        var cross = new PublishedCross(RoadB, RoadA, 10, 10, 0, state, 0, 0, 0, 0);
        var map = new PublishedMap(
        [
            RoadStartSegment(RoadA, 10, 10, 40, 10) with { Cross2 = [cross] },
            RoadStartSegment(RoadB, 10, 10, 10, 40) with { Cross1 = [cross] }
        ], [], [cross]);
        var graph = PathGraphBuilder.BuildForConnectivity(map);
        Assert.AreEqual(connected, PathGraphReachabilityChecker.Check(graph).IsConnected);
        Assert.AreEqual(2, graph.RoadStarts.Length);
        foreach (var start in graph.RoadStarts)
        {
            var crossNode = Array.FindIndex(graph.Nodes, node => node.Kind == "Cross" && node.RoadCode == start.RoadCode);
            Assert.AreEqual(0L, graph.Edges[start.NodeIndex].Single(edge => edge.To == crossNode).Cost);
            Assert.AreEqual(0L, graph.Edges[crossNode].Single(edge => edge.To == start.NodeIndex).Cost);
        }
    }

    [TestMethod, TestCategory("Unit")]
    public void RoadStarts_SharedCoordinatesWithoutAllowedCrossRemainSeparateRoads()
    {
        var map = new PublishedMap(
            [RoadStartSegment(RoadA, 10, 10, 40, 10), RoadStartSegment(RoadB, 10, 10, 10, 40)], [], []);
        var graph = PathGraphBuilder.BuildForConnectivity(map);
        Assert.AreEqual(2, graph.Nodes.Length);
        Assert.IsTrue(graph.Edges.All(edges => edges.Length == 0));
        var report = PathGraphReachabilityChecker.Check(graph);
        Assert.IsFalse(report.IsConnected);
        Assert.AreEqual(2, report.ComponentCount);
    }

    [TestMethod, TestCategory("Unit")]
    public void RoadStarts_OneWaySegmentInPrefixAllowsExitButBlocksReturningToRoadStart()
    {
        var cross = new PublishedCross(RoadB, RoadA, 30, 10, 0, 1, 0, 1, 0m, .5m);
        var map = new PublishedMap(
        [
            RoadStartSegment(RoadA, 10, 10, 20, 10),
            RoadStartSegment(RoadA, 20, 10, 40, 10) with { RoadOrder = 1, PassInOpposeDirection = 0, Cross2 = [cross] },
            RoadStartSegment(RoadB, 30, 10, 30, 40) with { Cross1 = [cross] }
        ], [], [cross]);
        var report = PathGraphReachabilityChecker.Check(map);
        Assert.IsFalse(report.IsConnected);
        var issue = report.Issues.Single();
        Assert.AreEqual(RoadB, issue.From.RoadCode);
        Assert.AreEqual(RoadA, issue.To.RoadCode);
        Assert.AreEqual("RoadStart", issue.From.Kind);
        Assert.AreEqual("RoadStart", issue.To.Kind);
    }

    [TestMethod, TestCategory("Unit")]
    public void RoadStarts_PreflightDoesNotChangeOriginalPathIndicesEdgesOrTravelTime()
    {
        var map = RoadStartFpMap();
        Assert.IsTrue(PathGraphReachabilityChecker.Check(map).IsConnected);
        var graph = PathGraphBuilder.Build(map);
        CollectionAssert.AreEqual(new[] { 0, 1 }, graph.FpOrder);
        CollectionAssert.AreEqual(new[] { NodeA, NodeB }, graph.Nodes.Select(node => node.LogicPositionID).ToArray());
        Assert.AreEqual(0, graph.RoadStarts.Length);
        Assert.IsTrue(graph.Nodes.All(node => node.Kind == "FP"));
        CollectionAssert.AreEqual(new[] { new GraphEdge(1, 1000) }, graph.Edges[0]);
        CollectionAssert.AreEqual(new[] { new GraphEdge(0, 1000) }, graph.Edges[1]);
        using var solver = new CpuPathSolver();
        CollectionAssert.AreEqual(new long[] { 0, 1000 }, solver.Solve(graph, 0).Distances);
    }

    [TestMethod, TestCategory("Integration")]
    public void RoadStarts_ExportedIsolatedRoadStopsBeforeSolverAndPreservesEveryPreviousOutput()
    {
        var source = TwoFpRoad(true);
        source = source with { Lines = [.. source.Lines, Road(RoadB, true, 100, 200, 140, 200)] };
        var input = PublishFixture(source);
        var inputBefore = ReadDirectoryBytes(input);
        var output = TemporaryPath("road-start-old-results");
        Directory.CreateDirectory(output);
        foreach (var name in new[] { "fpOrder.json", "resultommm22x.txt", "path-index.json", "path-manifest.json" })
            File.WriteAllText(Path.Combine(output, name), "old generation: " + name);
        var oldFiles = ReadDirectoryBytes(output);
        var calls = 0;
        var failure = Assert.ThrowsExactly<ConnectivityException>(() => PathCalculation.Run(input, output,
            () => { calls++; return new CpuPathSolver(); }));
        Assert.AreEqual(0, calls);
        Assert.IsTrue(failure.Report.Issues.Any(issue => issue.From.RoadCode == RoadB || issue.To.RoadCode == RoadB));
        AssertDirectoryBytes(oldFiles, output);
        AssertDirectoryBytes(inputBefore, input);
    }

    [TestMethod, TestCategory("Integration")]
    public void RoadStarts_NoLnRoadConnectedByCrossPassesAndKeepsFpOnlyOutputLayout()
    {
        var source = TwoFpRoad(true);
        source = source with
        {
            Lines = [.. source.Lines, Road(RoadB, true, 35, 0, 35, 30)],
            Crosses = [new(RoadB, RoadA, 35, 10, 0, 0, .333333333333333333m, .875m, 1, 1, CrossState.Connected, 1, 0)]
        };
        var input = PublishFixture(source);
        var map = PublishedMapReader.Read(input);
        Assert.IsTrue(PathGraphReachabilityChecker.Check(map).IsConnected);
        Assert.IsFalse(map.Positions.Any(position => position.RoadCode == RoadB));
        var expected = PathGraphBuilder.Build(map);
        Assert.AreEqual(4, expected.Nodes.Length);
        var output = TemporaryPath("road-start-connected-results");
        var result = PathCalculation.Run(input, output, () => new CpuPathSolver());
        Assert.AreEqual(2, result.FpCount);
        Assert.AreEqual(expected.Nodes.Length, result.NodeCount);
        var fpOrder = JsonSerializer.Deserialize<int[]>(File.ReadAllText(Path.Combine(output, "fpOrder.json")))!;
        var predecessors = JsonSerializer.Deserialize<int[]>(File.ReadAllText(Path.Combine(output, "resultommm22x.txt")))!;
        CollectionAssert.AreEqual(expected.FpOrder, fpOrder);
        Assert.AreEqual(8, predecessors.Length);
        using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "path-index.json")));
        Assert.IsTrue(index.RootElement.GetProperty("Nodes").EnumerateArray().All(node => node.GetProperty("Kind").GetString() != "RoadStart"));
    }

    [TestMethod, TestCategory("Integration")]
    public void RoadStarts_AllRoadsWithoutLnRequireReferenceForLegacyCheck()
    {
        var input = PublishFixture(RoadStartNoLnExport(connected: true));
        var output = TemporaryPath("road-start-no-ln-results");
        var calls = 0;
        IPathSolver Factory() { calls++; return new CpuPathSolver(); }
        var check = Assert.ThrowsExactly<MapValidationException>(() => PathCalculation.Run(input, output, Factory, checkOnly: true));
        StringAssert.Contains(check.Message, "参照");
        Assert.AreEqual(0, calls);
        Assert.IsFalse(Directory.Exists(output));
        var failure = Assert.ThrowsExactly<MapValidationException>(() => PathCalculation.Run(input, output, Factory));
        StringAssert.Contains(failure.Message, "LN");
        Assert.AreEqual(0, calls);
        Assert.IsFalse(Directory.Exists(output));
    }

    [TestMethod, TestCategory("Integration")]
    public async Task RoadStarts_CliReportsDisconnectedNoLnRoadCodeAndCoordinatesWithExitTwo()
    {
        var input = PublishFixture(RoadStartNoLnExport(connected: false));
        var output = TemporaryPath("road-start-cli-results");
        var result = await RunCliAsync("--input", input, "--output", output, "--backend", "cpu", "--check");
        Assert.AreEqual(2, result.ExitCode, result.Output + result.Error);
        StringAssert.Contains(result.Error, RoadA);
        StringAssert.Contains(result.Error, RoadB);
        StringAssert.Contains(result.Error, "X=100");
        StringAssert.Contains(result.Error, "Y=200");
        Assert.IsFalse(Directory.Exists(output));
    }

    [TestMethod, TestCategory("Integration")]
    public async Task RoadStarts_CliCheckRequiresLnReferenceEvenForConnectedNoLnRoads()
    {
        var input = PublishFixture(RoadStartNoLnExport(connected: true));
        var output = TemporaryPath("road-start-cli-check");
        var result = await RunCliAsync("--input", input, "--output", output, "--backend", "cuda", "--check");
        Assert.AreEqual(2, result.ExitCode, result.Output + result.Error);
        StringAssert.Contains(result.Error, "参照");
        Assert.IsFalse(Directory.Exists(output));
    }

    [TestMethod, TestCategory("Integration")]
    public void RoadStarts_SinglePointLineWithoutSegmentsStillProducesAnIsolatedCheckpoint()
    {
        var source = TwoFpRoad(true);
        source = source with { Lines = [.. source.Lines, Road(RoadB, true, 123, 234)] };
        var input = PublishFixture(source);
        var map = PublishedMapReader.Read(input);
        Assert.IsFalse(map.Roads.Any(road => road.RoadCode == RoadB));
        var report = PathGraphReachabilityChecker.Check(map);
        Assert.IsFalse(report.IsConnected);
        var isolated = report.Issues.SelectMany(issue => new[] { issue.From, issue.To })
            .First(point => point.RoadCode == RoadB);
        Assert.AreEqual("RoadStart", isolated.Kind);
        Assert.AreEqual<decimal?>(123m, isolated.PositionX);
        Assert.AreEqual<decimal?>(234m, isolated.PositionY);
        var output = TemporaryPath("road-start-single-point");
        var calls = 0;
        Assert.ThrowsExactly<ConnectivityException>(() => PathCalculation.Run(input, output,
            () => { calls++; return new CpuPathSolver(); }, checkOnly: true));
        Assert.AreEqual(0, calls);
        Assert.IsFalse(Directory.Exists(output));
    }

    [TestMethod, TestCategory("Integration")]
    public void RoadStarts_EmptyLineWithoutAnyCoordinateFailsExplicitlyInsteadOfBeingSkipped()
    {
        var source = TwoFpRoad(true);
        source = source with { Lines = [.. source.Lines, Road(RoadB, true)] };
        var input = PublishFixture(source);
        var output = TemporaryPath("road-start-empty-line");
        var calls = 0;
        var failure = Assert.ThrowsExactly<MapValidationException>(() => PathCalculation.Run(input, output,
            () => { calls++; return new CpuPathSolver(); }, checkOnly: true));
        StringAssert.Contains(failure.Message, RoadB);
        StringAssert.Contains(failure.Message, "坐标");
        Assert.AreEqual(0, calls);
        Assert.IsFalse(Directory.Exists(output));
    }

    private static PublishedRoad RoadStartSegment(string code, int x1, int y1, int x2, int y2) => new()
    {
        RoadCode = code, StartX = x1, StartY = y1, EndX = x2, EndY = y2,
        Speed = 100, PassInDirection = 1, PassInOpposeDirection = 1
    };

    private static PublishedMap RoadStartFpMap()
    {
        PublishedPosition Fp(string code, decimal x) => new()
        {
            LogicPositionID = code, RoadCode = RoadA, RoadPercent = x / 40m,
            PositionX = x, PositionY = 10, CenterX = x, CenterY = 10.5m, SideLength = 8,
            Value = "¬", LogicLanguage = "¬(?)"
        };
        var positions = new[] { Fp(NodeA, 10.5m), Fp(NodeB, 30.5m) };
        return new([RoadStartSegment(RoadA, 0, 10, 40, 10) with { PassLogicalNodes = positions }], positions, []);
    }

    private static ExportSnapshot RoadStartNoLnExport(bool connected) => connected
        ? Snapshot([Road(RoadA, true, 0, 10, 40, 10), Road(RoadB, true, 20, 0, 20, 40)], [], [],
            [new(RoadB, RoadA, 20, 10, 0, 0, .25m, .5m, 1, 1, CrossState.Connected, 1, 0)])
        : Snapshot([Road(RoadA, true, 0, 10, 40, 10), Road(RoadB, true, 100, 200, 140, 200)], [], []);
}
