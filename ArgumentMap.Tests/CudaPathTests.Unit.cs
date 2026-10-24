using ArgumentMap.CudaObj;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Unit")]
    public void Unit_CpuRandomDirectedGraphsMatchIndependentFloydWarshallForEverySource()
    {
        using var solver = new CpuPathSolver();
        foreach (var graph in UnitRandomGraphs(430971, 36))
        {
            var oracle = UnitFloydWarshall(graph);
            for (var source = 0; source < graph.Nodes.Length; source++)
            {
                var actual = solver.Solve(graph, source);
                var expected = Enumerable.Range(0, graph.Nodes.Length).Select(target => oracle[source, target] ?? long.MaxValue).ToArray();
                CollectionAssert.AreEqual(expected, actual.Distances, $"{graph.Nodes.Length} nodes, source {source}.");
                AssertValidPaths(graph, source, actual);
                if (graph.FpOrder.All(target => oracle[source, target].HasValue))
                    PathRowValidation.Validate(graph, source, actual);
            }
        }
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_ConnectivityFpSubsetsMatchIndependentAllPairsReachabilityAndComponentCount()
    {
        var connectedCases = 0;
        var disconnectedCases = 0;
        foreach (var graph in UnitRandomGraphs(219763, 40))
        {
            var oracle = UnitFloydWarshall(graph);
            var representatives = new List<int>();
            foreach (var fp in graph.FpOrder)
                if (!representatives.Any(other => oracle[fp, other].HasValue && oracle[other, fp].HasValue))
                    representatives.Add(fp);
            var expectedConnected = graph.FpOrder.All(from => graph.FpOrder.All(to => oracle[from, to].HasValue));
            var report = PathGraphReachabilityChecker.Check(graph);
            Assert.AreEqual(expectedConnected, report.IsConnected);
            Assert.AreEqual(representatives.Count, report.ComponentCount);
            if (expectedConnected)
            {
                connectedCases++;
                Assert.AreEqual(0, report.Issues.Length);
            }
            else
            {
                disconnectedCases++;
                Assert.IsTrue(report.Issues.Length > 0);
            }
            foreach (var issue in report.Issues)
            {
                Assert.IsTrue(graph.FpOrder.Contains(issue.From.NodeIndex));
                Assert.IsTrue(graph.FpOrder.Contains(issue.To.NodeIndex));
                Assert.IsFalse(oracle[issue.From.NodeIndex, issue.To.NodeIndex].HasValue,
                    "Every reported failure must be a genuinely unreachable directed FP pair.");
            }
        }
        Assert.IsTrue(connectedCases > 0 && disconnectedCases > 0, "Seeded fixtures must exercise both outcomes.");
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_ConnectivityIgnoresIsolatedAndUnrelatedNonFpComponents()
    {
        var graph = UnitMarkNonFpNodes(Graph(7,
            [(0, 1, 10), (1, 2, 10), (2, 0, 10), (4, 5, 1)], 0, 2));
        var report = PathGraphReachabilityChecker.Check(graph);
        Assert.IsTrue(report.IsConnected);
        Assert.AreEqual(1, report.ComponentCount, "Count FP components, not all disconnected Cross components.");
        Assert.AreEqual(0, report.Issues.Length);
        using var solver = new CpuPathSolver();
        var row = solver.Solve(graph, 0);
        CollectionAssert.AreEqual(new long[] { 0, 10, 20, long.MaxValue, long.MaxValue, long.MaxValue, long.MaxValue }, row.Distances);
        PathRowValidation.Validate(graph, 0, row);
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_EqualCostPredecessorsStayStableWhenAdjacencyAndFpOrderAreShuffled()
    {
        var graph = Graph(5,
            [(0, 2, 4), (0, 1, 4), (1, 3, 0), (2, 3, 0), (1, 2, 0), (2, 1, 0), (3, 4, 2), (4, 0, 7)], 0, 4);
        using var solver = new CpuPathSolver();
        var expected = solver.Solve(graph, 0);
        CollectionAssert.AreEqual(new[] { -2, 0, 0, 1, 3 }, expected.Predecessors);
        var random = new Random(991283);
        for (var repeat = 0; repeat < 20; repeat++)
        {
            var shuffled = graph with
            {
                Edges = graph.Edges.Select(edges => UnitShuffle(edges, random)).ToArray(),
                FpOrder = graph.FpOrder.Reverse().ToArray(),
                FpEntries = graph.FpEntries.Reverse().ToArray()
            };
            var actual = solver.Solve(shuffled, 0);
            CollectionAssert.AreEqual(expected.Distances, actual.Distances);
            CollectionAssert.AreEqual(expected.Predecessors, actual.Predecessors);
            AssertValidPaths(shuffled, 0, actual);
        }
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_Int64MaximumMinusOneRemainsReachableAcrossPositiveAndZeroCostEdges()
    {
        var graph = Graph(4, [(0, 1, long.MaxValue - 2), (1, 2, 1), (2, 3, 0)], 0, 3);
        using var solver = new CpuPathSolver();
        var row = solver.Solve(graph, 0);
        CollectionAssert.AreEqual(new[] { 0L, long.MaxValue - 2, long.MaxValue - 1, long.MaxValue - 1 }, row.Distances);
        CollectionAssert.AreEqual(new[] { -2, 0, 1, 2 }, row.Predecessors);
        AssertValidPaths(graph, 0, row);
        PathRowValidation.Validate(graph, 0, row);
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_OverflowingDetourCannotRejectAnAlreadyRepresentableShortestPath()
    {
        // 0→1→2 is at the unreachable sentinel, but the direct 0→2 route is finite.
        // Overflow in a losing candidate must not invalidate the legitimate shortest path.
        var graph = Graph(3, [(0, 1, long.MaxValue - 2), (0, 2, long.MaxValue - 1), (1, 2, 2)], 0, 2);
        using var solver = new CpuPathSolver();
        var row = solver.Solve(graph, 0);
        Assert.AreEqual(long.MaxValue - 1, row.Distances[2]);
        Assert.AreEqual(0, row.Predecessors[2]);
        PathRowValidation.Validate(graph, 0, row);
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_OverflowingFirstCandidateStillAllowsALaterRepresentableShortestPath()
    {
        // Node 1 is settled first and its candidate to node 3 overflows while node 3 is still unknown.
        // Only after node 2 is processed does the valid finite route to node 3 become available.
        var graph = Graph(4,
            [(0, 1, long.MaxValue - 3), (0, 2, long.MaxValue - 2), (1, 3, 3), (2, 3, 1)], 0, 3);
        using var solver = new CpuPathSolver();
        var row = solver.Solve(graph, 0);
        Assert.AreEqual(long.MaxValue - 1, row.Distances[3]);
        Assert.AreEqual(2, row.Predecessors[3]);
        AssertValidPaths(graph, 0, row);
        PathRowValidation.Validate(graph, 0, row);
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_ExactUnreachableSentinelIsRejectedRatherThanReportedAsUnreachable()
    {
        var graph = Graph(3, [(0, 1, long.MaxValue - 2), (1, 2, 2)], 0, 2);
        using var solver = new CpuPathSolver();
        Assert.ThrowsExactly<OverflowException>(() => solver.Solve(graph, 0));
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_RowValidationDetectsOverflowHiddenAsUnreachableEvenForNonFpTargets()
    {
        foreach (var lastCost in new[] { 2L, 3L })
        {
            var graph = UnitMarkNonFpNodes(Graph(3, [(0, 1, long.MaxValue - 2), (1, 2, lastCost)], 0));
            Assert.IsTrue(PathGraphReachabilityChecker.Check(graph).IsConnected, "The sole FP is reachable from itself.");
            var row = new PathRow([0, long.MaxValue - 2, long.MaxValue], [-2, 0, -1]);
            Assert.ThrowsExactly<OverflowException>(() => PathRowValidation.Validate(graph, 0, row),
                "A reachable non-FP vertex cannot silently become unreachable because its distance overflowed.");
        }
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_GraphValidationRejectsNegativeAndReservedSentinelEdgeCosts()
    {
        using var solver = new CpuPathSolver();
        foreach (var cost in new[] { -1L, long.MinValue, long.MaxValue })
        {
            var graph = Graph(2, [(0, 1, cost)], 0, 1);
            Assert.ThrowsExactly<InvalidOperationException>(() => GraphValidation.Validate(graph));
            Assert.ThrowsExactly<InvalidOperationException>(() => solver.Solve(graph, 0));
            Assert.ThrowsExactly<InvalidOperationException>(() => PathGraphReachabilityChecker.Check(graph));
        }
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_GraphValidationRejectsAmbiguousDuplicateDestinationEdges()
    {
        foreach (var otherCost in new[] { 7L, 9L })
        {
            var graph = Graph(2, [(0, 1, 7), (0, 1, otherCost)], 0, 1);
            Assert.ThrowsExactly<InvalidOperationException>(() => GraphValidation.Validate(graph),
                "Identical and conflicting duplicate edges must both be rejected before calculation.");
        }
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_GraphValidationRejectsOutOfBoundsEdgesAndMismatchedFpIndexes()
    {
        var valid = Graph(2, [(0, 1, 1)], 0);
        PathGraph[] malformed =
        [
            valid with { Edges = [[new(-1, 1)], []] },
            valid with { Edges = [[new(2, 1)], []] },
            valid with { Edges = [[]] },
            valid with { FpOrder = [-1], FpEntries = [valid.FpEntries[0] with { NodeIndex = -1 }] },
            valid with { FpOrder = [2], FpEntries = [valid.FpEntries[0] with { NodeIndex = 2 }] },
            valid with { FpEntries = [valid.FpEntries[0] with { NodeIndex = 1 }] },
            valid with { FpEntries = [] },
            valid with { FpOrder = [], FpEntries = [] }
        ];
        foreach (var graph in malformed)
            Assert.ThrowsExactly<InvalidOperationException>(() => GraphValidation.Validate(graph));
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_CpuSolverRejectsInvalidSourceBeforeTraversingTheGraph()
    {
        var graph = Graph(2, [(0, 1, 1), (1, 0, 1)], 0, 1);
        using var solver = new CpuPathSolver();
        foreach (var source in new[] { -1, 2, int.MaxValue })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => solver.Solve(graph, source));
        Assert.AreEqual(1L, solver.Solve(graph, 0).Distances[1], "Rejected sources must not corrupt reusable solver state.");
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_ConnectivityHandlesLongDirectedChainsAndCyclesWithoutRecursiveTraversal()
    {
        const int count = 60_000;
        // Construct in O(V+E); the small-fixture Graph helper deliberately scans edges per vertex.
        var nodes = Enumerable.Range(0, count).Select(i => new PathNode("Cross", RoadA, i, 0, null)).ToArray();
        var edges = Enumerable.Range(0, count).Select(i => new[] { new GraphEdge((i + 1) % count, 1) }).ToArray();
        int[] fpOrder = [0, count / 2, count - 1];
        foreach (var fp in fpOrder) nodes[fp] = nodes[fp] with { Kind = "FP", LogicPositionID = NodeCode(fp) };
        var graph = new PathGraph(nodes, edges, fpOrder,
            fpOrder.Select(i => new FpEntry(NodeCode(i), RoadA, i, 0, i)).ToArray());
        var cycle = PathGraphReachabilityChecker.Check(graph);
        Assert.IsTrue(cycle.IsConnected);
        Assert.AreEqual(1, cycle.ComponentCount);
        var chainEdges = edges.ToArray();
        chainEdges[^1] = [];
        var chain = PathGraphReachabilityChecker.Check(graph with { Edges = chainEdges });
        Assert.IsFalse(chain.IsConnected);
        Assert.AreEqual(3, chain.ComponentCount);
        Assert.AreEqual(2, chain.Issues.Length, "Forward reachability exists; only each later FP→first FP is missing.");
        Assert.IsTrue(chain.Issues.All(issue => issue.To.NodeIndex == fpOrder[0] && issue.From.NodeIndex != fpOrder[0]));
    }

    [TestMethod, TestCategory("Unit")]
    public void Unit_RowValidationRejectsNonminimalDistanceDespiteAValidPredecessorPath()
    {
        var graph = Graph(3, [(0, 1, 10), (0, 2, 1), (2, 1, 1)], 0, 1);
        var row = new PathRow([0, 10, 1], [-2, 0, 0]);
        AssertValidPaths(graph, 0, row); // Every predecessor edge is real and its recorded arithmetic is consistent.
        Assert.ThrowsExactly<InvalidOperationException>(() => PathRowValidation.Validate(graph, 0, row),
            "Path validation must also prove shortest-path inequalities, not merely that a path exists.");
    }

    private static IEnumerable<PathGraph> UnitRandomGraphs(int seed, int cases)
    {
        var random = new Random(seed);
        for (var sample = 0; sample < cases; sample++)
        {
            var count = random.Next(3, 12);
            var connections = new List<(int From, int To, long Cost)>();
            for (var from = 0; from < count; from++)
            for (var to = 0; to < count; to++)
            {
                if (from == to || random.Next(6) >= sample % 4) continue;
                long cost = random.Next(5) == 0 ? 0 : random.Next(1, 101);
                if (cost > 0 && random.Next(9) == 0) cost += 3_000_000_000L;
                connections.Add((from, to, cost));
            }
            var fp = Enumerable.Range(0, count).Where(_ => random.Next(2) == 0).ToList();
            if (fp.Count == 0) fp.Add(0);
            if (fp.Count == 1) fp.Add((fp[0] + 1) % count);
            yield return UnitMarkNonFpNodes(Graph(count, connections.ToArray(), UnitShuffle(fp.ToArray(), random)));
        }
    }

    private static PathGraph UnitMarkNonFpNodes(PathGraph graph)
    {
        var selected = graph.FpOrder.ToHashSet();
        return graph with { Nodes = graph.Nodes.Select((node, i) => selected.Contains(i) ? node : node with { Kind = "Cross", LogicPositionID = null }).ToArray() };
    }

    private static T[] UnitShuffle<T>(T[] values, Random random)
    {
        var shuffled = values.ToArray();
        for (var i = shuffled.Length - 1; i > 0; i--)
        {
            var other = random.Next(i + 1);
            (shuffled[i], shuffled[other]) = (shuffled[other], shuffled[i]);
        }
        return shuffled;
    }

    private static long?[,] UnitFloydWarshall(PathGraph graph)
    {
        // Independent all-pairs dynamic programming; nullable means unreachable, with no production sentinel or heap.
        var count = graph.Nodes.Length;
        var distances = new long?[count, count];
        for (var i = 0; i < count; i++) distances[i, i] = 0;
        for (var from = 0; from < count; from++)
            foreach (var edge in graph.Edges[from])
                if (distances[from, edge.To] is not { } old || edge.Cost < old) distances[from, edge.To] = edge.Cost;
        for (var via = 0; via < count; via++)
        for (var from = 0; from < count; from++)
        for (var to = 0; to < count; to++)
        {
            if (distances[from, via] is not { } first || distances[via, to] is not { } second) continue;
            var candidate = checked(first + second);
            if (distances[from, to] is not { } old || candidate < old) distances[from, to] = candidate;
        }
        return distances;
    }
}
