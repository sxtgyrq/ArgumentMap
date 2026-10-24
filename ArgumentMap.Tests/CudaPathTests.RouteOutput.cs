using System.IO;
using System.Text.Json;
using ArgumentMap.Contracts;
using ArgumentMap.CudaObj;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Unit")]
    public void LegacyPropagationUnit_ActiveTimersKeepConsumedTimeAcrossOtherArrivals()
    {
        // The direct movement 0->2 must retain its 4 then 2 units already consumed.
        var graph = Graph(4, [(0, 1, 4), (0, 2, 10), (1, 3, 2), (1, 2, 20), (3, 2, 100)], 0);
        using var solver = new CpuPathSolver();
        var row = solver.Solve(graph, 0);
        CollectionAssert.AreEqual(new long[] { 0, 4, 10, 6 }, row.Distances);
        CollectionAssert.AreEqual(new[] { -2, 0, 0, 1 }, row.Predecessors);
        PathRowValidation.Validate(graph, 0, row);
    }

    [TestMethod, TestCategory("Unit")]
    public void LegacyPropagationUnit_NewlyActivatedTimerStartsAtItsArrivalTime()
    {
        var graph = Graph(4, [(0, 1, 4), (0, 2, 10), (1, 2, 3), (2, 3, 8)], 0);
        using var solver = new CpuPathSolver();
        var row = solver.Solve(graph, 0);
        CollectionAssert.AreEqual(new long[] { 0, 4, 7, 15 }, row.Distances);
        CollectionAssert.AreEqual(new[] { -2, 0, 1, 2 }, row.Predecessors);
        PathRowValidation.Validate(graph, 0, row);
    }

    [TestMethod, TestCategory("Unit")]
    public void LegacyPropagationUnit_PositiveTimersCommitSimultaneousArrivalsTogether()
    {
        // Parent 2 was activated earlier, but both movements finish at t=8.
        // The simultaneous-arrival rule chooses the smaller parent index 1.
        var graph = Graph(4, [(0, 1, 6), (0, 2, 4), (1, 3, 2), (2, 3, 4)], 0);
        using var solver = new CpuPathSolver();
        var row = solver.Solve(graph, 0);
        CollectionAssert.AreEqual(new long[] { 0, 6, 4, 8 }, row.Distances);
        CollectionAssert.AreEqual(new[] { -2, 0, 0, 1 }, row.Predecessors);
        PathRowValidation.Validate(graph, 0, row);
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void RouteOutput_GpuMatrixRestoresEveryBendInBothTravelDirections()
    {
        var input = PublishFixture(Snapshot([Road(RoadA, true, 0, 10, 30, 10, 40, 20, 60, 20)],
            [Node(NodeA, 10.5m, 10.5m), Node(NodeB, 50.5m, 20.5m)],
            [Position(NodeA, RoadA, .35m, 10.5m, 10), Position(NodeB, RoadA, .525m, 50.5m, 20) with { RoadOrder = 2 }]));
        var output = TemporaryPath("route-bends");
        PathCalculation.Run(input, output, () => new CudaPathSolver(), verifyWithCpu: true, batchSize: 2);
        var map = PublishedMapReader.Read(input);
        var (nodes, fp, matrix) = ReadRouteFiles(output);
        var forward = RestoreRouteNodes(nodes, fp, matrix, 0, 1);
        var backward = RestoreRouteNodes(nodes, fp, matrix, 1, 0);
        CollectionAssert.AreEqual(new[] { fp[0], fp[1] }, forward);
        CollectionAssert.AreEqual(forward.Reverse().ToArray(), backward);
        // Calculation nodes omit road bends; a display consumer must expand RoadOrder.
        var points = ExpandRouteGeometry(map, nodes, forward);
        CollectionAssert.AreEqual(new[] { (10.5m, 10m), (30m, 10m), (40m, 20m), (50.5m, 20m) }, points);
        CollectionAssert.AreEqual(points.Reverse().ToArray(), ExpandRouteGeometry(map, nodes, backward));
        CollectionAssert.AreEqual(new[] { fp[0] }, RestoreRouteNodes(nodes, fp, matrix, 0, 0));
        var loaded = CalculatedPaths.Read(input, output);
        CollectionAssert.AreEqual(forward, loaded.GetRoute(0, 1).NodeIndices);
        CollectionAssert.AreEqual(points, loaded.GetRoute(0, 1).Points.Select(p => (p.X, p.Y)).ToArray());
        CollectionAssert.AreEqual(points.Reverse().ToArray(), loaded.GetRoute(1, 0).Points.Select(p => (p.X, p.Y)).ToArray());
        Assert.AreEqual(0L, loaded.GetRoute(0, 0).Cost);
        Assert.AreEqual(1, loaded.GetRoute(0, 0).Points.Length);
        Assert.IsGreaterThan(0L, loaded.GetRoute(0, 1).Cost);
        Assert.AreEqual(loaded.GetRoute(0, 1).Cost, loaded.GetRoute(1, 0).Cost);
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void RouteOutput_OneLnTwoPositionsRequiresActualCrossRouteInsteadOfJoiningLnCenters()
    {
        var input = PublishFixture(Snapshot(
            [Road(RoadA, true, 0, 10, 40, 10), Road(RoadB, true, 0, 12, 40, 12), Road(RoadC, true, 30, 0, 30, 20)],
            [Node(NodeA, 10.5m, 10.5m)],
            [Position(NodeA, RoadA, .2625m, 10.5m, 10), Position(NodeA, RoadB, .2625m, 10.5m, 12)],
            [new(RoadC, RoadA, 30, 10, 0, 0, .5m, .75m, 1, 1, CrossState.Connected, 1, 0),
             new(RoadC, RoadB, 30, 12, 0, 0, .6m, .75m, 1, 1, CrossState.Connected, 1, 0)]));
        var output = TemporaryPath("route-same-ln");
        PathCalculation.Run(input, output, () => new CudaPathSolver(), verifyWithCpu: true, batchSize: 2);
        var (nodes, fp, matrix) = ReadRouteFiles(output);
        Assert.AreEqual(2, fp.Length);
        Assert.AreEqual(nodes[fp[0]].LogicPositionID, nodes[fp[1]].LogicPositionID);
        var route = RestoreRouteNodes(nodes, fp, matrix, 0, 1);
        CollectionAssert.AreEqual(new[] { RoadA, RoadA, RoadC, RoadC, RoadB, RoadB },
            route.Select(index => nodes[index].RoadCode).ToArray());
        CollectionAssert.AreEqual(new[] { (10.5m, 10m), (30m, 10m), (30m, 12m), (10.5m, 12m) },
            ExpandRouteGeometry(PublishedMapReader.Read(input), nodes, route));
        var loaded = CalculatedPaths.Read(input, output);
        CollectionAssert.AreEqual(route, loaded.GetRoute(0, 1).NodeIndices);
        CollectionAssert.AreEqual(ExpandRouteGeometry(PublishedMapReader.Read(input), nodes, route),
            loaded.GetRoute(0, 1).Points.Select(p => (p.X, p.Y)).ToArray());
    }

    // Test-only independent consumer: verifies the published contract for future WPF
    // integration. It deliberately reads JSON again instead of using solver arrays.
    private static (PathNode[] Nodes, int[] Fp, int[] Matrix) ReadRouteFiles(string output)
    {
        using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "path-index.json")));
        var nodes = index.RootElement.GetProperty("Nodes").Deserialize<PathNode[]>()!;
        var fp = JsonSerializer.Deserialize<int[]>(File.ReadAllText(Path.Combine(output, "fpOrder.json")))!;
        var matrix = JsonSerializer.Deserialize<int[]>(File.ReadAllText(Path.Combine(output, "resultommm22x.txt")))!;
        Assert.AreEqual(fp.Length * nodes.Length, matrix.Length);
        return (nodes, fp, matrix);
    }

    private static int[] RestoreRouteNodes(PathNode[] nodes, int[] fp, int[] matrix, int sourceRow, int targetRow)
    {
        var route = new List<int>();
        var seen = new HashSet<int>();
        var current = fp[targetRow];
        while (true)
        {
            Assert.IsTrue(current >= 0 && current < nodes.Length && seen.Add(current), "Invalid/cyclic published predecessor.");
            route.Add(current);
            var previous = matrix[sourceRow * nodes.Length + current];
            if (previous == -2)
            {
                Assert.AreEqual(fp[sourceRow], current, "Source row was confused with graph node index.");
                break;
            }
            Assert.IsTrue(previous >= 0, "Expected a reachable target association.");
            current = previous;
        }
        route.Reverse();
        return route.ToArray();
    }

    private static (decimal X, decimal Y)[] ExpandRouteGeometry(PublishedMap map, PathNode[] nodes, int[] route)
    {
        var points = new List<(decimal X, decimal Y)>();
        (decimal X, decimal Y) Location(PathNode node)
        {
            if (node.Kind == "FP")
            {
                var p = map.Positions.Single(p => p.LogicPositionID == node.LogicPositionID && p.RoadCode == node.RoadCode && p.RoadOrder == node.RoadOrder);
                return (p.PositionX, p.PositionY);
            }
            var cross = map.Crosses.Single(c => c.RoadCode1 == node.RoadCode && c.RoadOrder1 == node.RoadOrder && c.Percent1 == node.Percent ||
                c.RoadCode2 == node.RoadCode && c.RoadOrder2 == node.RoadOrder && c.Percent2 == node.Percent);
            return (cross.BDLongitude, cross.BDLatitude);
        }
        void Add((decimal X, decimal Y) point) { if (points.Count == 0 || points[^1] != point) points.Add(point); }
        Add(Location(nodes[route[0]]));
        for (var i = 1; i < route.Length; i++)
        {
            var from = nodes[route[i - 1]]; var to = nodes[route[i]];
            if (from.RoadCode == to.RoadCode)
            {
                if (from.RoadOrder <= to.RoadOrder)
                    for (var order = from.RoadOrder; order < to.RoadOrder; order++)
                    {
                        var road = map.Roads.Single(r => r.RoadCode == from.RoadCode && r.RoadOrder == order);
                        Assert.AreEqual(1, road.PassInDirection);
                        Add((road.EndX, road.EndY));
                    }
                else
                    for (var order = from.RoadOrder; order > to.RoadOrder; order--)
                    {
                        var road = map.Roads.Single(r => r.RoadCode == from.RoadCode && r.RoadOrder == order);
                        Assert.AreEqual(1, road.PassInOpposeDirection);
                        Add((road.StartX, road.StartY));
                    }
            }
            else Assert.AreEqual(Location(from), Location(to), "A Cross transfer must not draw a diagonal shortcut.");
            Add(Location(to));
        }
        return points.ToArray();
    }
}
