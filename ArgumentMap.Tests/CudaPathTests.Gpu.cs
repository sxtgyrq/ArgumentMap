using ArgumentMap.CudaObj;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_OverflowingDetourPreservesAnAlreadyKnownFiniteShortestPath()
    {
        var graph = Graph(3,
            [(0, 1, long.MaxValue - 2), (0, 2, long.MaxValue - 1), (1, 2, 2)], 0);
        using var cuda = new CudaPathSolver();
        using var cpu = new CpuPathSolver();
        AssertRealGpu(cuda);
        var actual = cuda.Solve(graph, 0);
        var expected = cpu.Solve(graph, 0);
        CollectionAssert.AreEqual(new long[] { 0, long.MaxValue - 2, long.MaxValue - 1 }, actual.Distances);
        CollectionAssert.AreEqual(new[] { -2, 0, 0 }, actual.Predecessors);
        CollectionAssert.AreEqual(expected.Distances, actual.Distances);
        CollectionAssert.AreEqual(expected.Predecessors, actual.Predecessors);
        AssertValidPaths(graph, 0, actual);
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_OverflowingCandidateWaitsForALaterFiniteShortestPath()
    {
        // Node 1 settles first and cannot offer a representable path to 3. Node 2
        // settles afterwards and supplies a valid distance of Int64.MaxValue - 2.
        var graph = Graph(4,
            [(0, 1, long.MaxValue - 4), (0, 2, long.MaxValue - 3), (1, 3, 5), (2, 3, 1)], 0);
        using var cuda = new CudaPathSolver();
        using var cpu = new CpuPathSolver();
        AssertRealGpu(cuda);
        var actual = cuda.Solve(graph, 0);
        var expected = cpu.Solve(graph, 0);
        CollectionAssert.AreEqual(new long[] { 0, long.MaxValue - 4, long.MaxValue - 3, long.MaxValue - 2 }, actual.Distances);
        CollectionAssert.AreEqual(new[] { -2, 0, 0, 2 }, actual.Predecessors);
        CollectionAssert.AreEqual(expected.Distances, actual.Distances);
        CollectionAssert.AreEqual(expected.Predecessors, actual.Predecessors);
        AssertValidPaths(graph, 0, actual);
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_ShortestPathEqualToReservedInfinityFailsAndNextSourceRemainsUsable()
    {
        var graph = Graph(3, [(0, 1, long.MaxValue - 1), (1, 2, 1)], 0);
        using var cuda = new CudaPathSolver();
        using var cpu = new CpuPathSolver();
        AssertRealGpu(cuda);
        Assert.ThrowsExactly<OverflowException>(() => cuda.Solve(graph, 0));
        Assert.ThrowsExactly<OverflowException>(() => cpu.Solve(graph, 0));
        var actual = cuda.Solve(graph, 1);
        CollectionAssert.AreEqual(new long[] { long.MaxValue, 0, 1 }, actual.Distances);
        CollectionAssert.AreEqual(new[] { -1, -2, 1 }, actual.Predecessors);
        CollectionAssert.AreEqual(cpu.Solve(graph, 1).Distances, actual.Distances);
        AssertValidPaths(graph, 1, actual);
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_257NodeChainScansBeyondFirst256Threads()
    {
        AssertGpuLineGraph(257, [0, 128, 256]);
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_1025NodeChainScansMultipleStridesAndSettlementBatches()
    {
        AssertGpuLineGraph(1025, [0, 256, 1024]);
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_ReplacingSameSizedAndDifferentSizedGraphsRefreshesCachedCsr()
    {
        var first = Graph(4, [(0, 1, 4), (1, 2, 7), (2, 3, 1)], 0);
        // Reuse the node/FP arrays while replacing only the adjacency snapshot.
        // Node count and node-array identity alone must not be used as cache keys.
        var second = first with
        {
            Edges = Graph(4, [(0, 3, 2), (3, 2, 3), (2, 1, 6)], 0).Edges
        };
        var third = Graph(7,
            [(0, 6, 3), (6, 2, 0), (2, 1, 9), (1, 4, 1), (3, 5, 2)], 0);
        using var cuda = new CudaPathSolver();
        using var cpu = new CpuPathSolver();
        AssertRealGpu(cuda);
        var saved = new List<(PathRow Row, long[] Distances, int[] Predecessors)>();
        foreach (var (graph, source) in new[]
        {
            (first, 0), (second, 0), (third, 6), (first, 0), (second, 0)
        })
        {
            var actual = cuda.Solve(graph, source);
            var expected = cpu.Solve(graph, source);
            CollectionAssert.AreEqual(ReferenceDistances(graph, source), actual.Distances);
            CollectionAssert.AreEqual(expected.Distances, actual.Distances);
            CollectionAssert.AreEqual(expected.Predecessors, actual.Predecessors);
            AssertValidPaths(graph, source, actual);
            saved.Add((actual, actual.Distances.ToArray(), actual.Predecessors.ToArray()));
        }
        CollectionAssert.AreEqual(new long[] { 0, 4, 11, 12 }, saved[0].Row.Distances);
        CollectionAssert.AreEqual(new[] { -2, 0, 1, 2 }, saved[0].Row.Predecessors);
        CollectionAssert.AreEqual(new long[] { 0, 11, 5, 2 }, saved[1].Row.Distances);
        CollectionAssert.AreEqual(new[] { -2, 2, 3, 0 }, saved[1].Row.Predecessors);
        foreach (var previous in saved)
        {
            // Returned arrays must remain owned by that result after later solves.
            CollectionAssert.AreEqual(previous.Distances, previous.Row.Distances);
            CollectionAssert.AreEqual(previous.Predecessors, previous.Row.Predecessors);
        }
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_EqualDistanceNodesAcrossThreadStridesHaveStablePredecessors()
    {
        const int count = 1025;
        const int source = 1024;
        int[] candidates = [1, 257, 513, 769];
        var edges = candidates.Select(node => (From: source, To: node, Cost: 0L)).ToList();
        for (var i = 0; i < candidates.Length; i++)
        {
            var node = candidates[i];
            edges.Add((node, 0, 0));
            edges.Add((node, 900, 5));
            edges.Add((node, candidates[(i + 1) % candidates.Length], 0));
            if (node != 1) edges.Add((node, 1000, 7));
        }
        edges.Add((0, 900, 5));
        edges.Add((0, 1000, 7));
        var original = Graph(count, edges.ToArray(), source);
        var reversedEdges = original with { Edges = Graph(count, edges.AsEnumerable().Reverse().ToArray(), source).Edges };

        var expectedDistances = Enumerable.Repeat(long.MaxValue, count).ToArray();
        var expectedPredecessors = Enumerable.Repeat(-1, count).ToArray();
        expectedDistances[source] = 0;
        expectedPredecessors[source] = -2;
        foreach (var candidate in candidates)
        {
            expectedDistances[candidate] = 0;
            expectedPredecessors[candidate] = source;
        }
        // All four zero-time arrivals activate together. In the next phase they
        // reach node 0. At time 5, both 0 and 1 reach 900 simultaneously, so the
        // deterministic minimum-parent rule chooses 0.
        expectedDistances[0] = 0;
        expectedPredecessors[0] = 1;
        expectedDistances[900] = 5;
        expectedPredecessors[900] = 0;
        expectedDistances[1000] = 7;
        expectedPredecessors[1000] = 0;

        using var cuda = new CudaPathSolver();
        using var cpu = new CpuPathSolver();
        AssertRealGpu(cuda);
        foreach (var graph in new[] { original, original, reversedEdges, original })
        {
            var actual = cuda.Solve(graph, source);
            var reference = cpu.Solve(graph, source);
            CollectionAssert.AreEqual(ReferenceDistances(graph, source), actual.Distances);
            CollectionAssert.AreEqual(expectedDistances, actual.Distances);
            CollectionAssert.AreEqual(expectedPredecessors, actual.Predecessors);
            CollectionAssert.AreEqual(reference.Distances, actual.Distances);
            CollectionAssert.AreEqual(reference.Predecessors, actual.Predecessors);
            AssertValidPaths(graph, source, actual);
        }
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void CudaSolver_AfterDisposeRejectsSolvingAndRepeatedDisposeIsSafe()
    {
        var graph = Graph(2, [(0, 1, 0), (1, 0, 0)], 0);
        using var cuda = new CudaPathSolver();
        AssertRealGpu(cuda);
        var row = cuda.Solve(graph, 0);
        CollectionAssert.AreEqual(new long[] { 0, 0 }, row.Distances);
        cuda.Dispose();
        cuda.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => cuda.Solve(graph, 0));
        // Disposing native buffers must not invalidate an already returned row.
        CollectionAssert.AreEqual(new long[] { 0, 0 }, row.Distances);
        CollectionAssert.AreEqual(new[] { -2, 0 }, row.Predecessors);
    }

    private static void AssertGpuLineGraph(int count, int[] sources)
    {
        var edges = new List<(int From, int To, long Cost)>();
        var prefix = new long[count];
        for (var node = 1; node < count; node++)
        {
            var cost = node % 13 == 0 ? 0 : 3_000_000_000L + node % 5;
            prefix[node] = prefix[node - 1] + cost;
            edges.Add((node - 1, node, cost));
            edges.Add((node, node - 1, cost));
        }
        var graph = Graph(count, edges.ToArray(), sources);
        using var cuda = new CudaPathSolver();
        using var cpu = new CpuPathSolver();
        AssertRealGpu(cuda);
        foreach (var source in sources)
        {
            // The line has one simple path per target, so prefix differences are
            // an independent exact oracle; no shortest-path implementation is reused.
            var expectedDistances = prefix.Select(value => Math.Abs(value - prefix[source])).ToArray();
            var expectedPredecessors = Enumerable.Range(0, count)
                .Select(node => node == source ? -2 : node < source ? node + 1 : node - 1).ToArray();
            var actual = cuda.Solve(graph, source);
            var reference = cpu.Solve(graph, source);
            CollectionAssert.AreEqual(expectedDistances, actual.Distances, $"{count} nodes, source {source}");
            CollectionAssert.AreEqual(expectedPredecessors, actual.Predecessors, $"{count} nodes, source {source}");
            CollectionAssert.AreEqual(reference.Distances, actual.Distances);
            CollectionAssert.AreEqual(reference.Predecessors, actual.Predecessors);
            AssertValidPaths(graph, source, actual);
        }
    }

    private static void AssertRealGpu(CudaPathSolver solver) =>
        StringAssert.StartsWith(solver.Name, "CUDA (", "These integration tests require the real CUDA backend; no skip or CPU fallback is allowed.");
}
