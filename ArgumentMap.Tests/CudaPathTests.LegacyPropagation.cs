using System.IO;
using System.Text.Json;
using ArgumentMap.CudaObj;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    [DataRow(1, false, false)]
    [DataRow(1, false, true)]
    [DataRow(1, true, false)]
    [DataRow(1, true, true)]
    [DataRow(2, false, false)]
    [DataRow(2, false, true)]
    [DataRow(2, true, false)]
    [DataRow(2, true, true)]
    [DataRow(3, false, false)]
    [DataRow(3, false, true)]
    [DataRow(3, true, false)]
    [DataRow(3, true, true)]
    public void LegacyPropagation_ExportBuilderAndGpuMatchOldNextPreviousAndCrossRules(int state, bool reverseA, bool reverseB)
    {
        var fixture = CrossingFpRoads(state);
        fixture = fixture with
        {
            Lines = fixture.Lines.Select(line => line with
            {
                Properties = line.Properties with
                {
                    PassInOpposeDirection = (short)((line.RoadCode == RoadA ? reverseA : reverseB) ? 1 : 0)
                }
            }).ToArray()
        };
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(PublishFixture(fixture)));
        // Independent translation of PathCal.cs's material sort, ToNext/ToPrevious
        // and IsOn switches. Coordinate adaptation: 19.5 units * 5000 / 100 = 975.
        // Sorted layout: A-FP, A-Cross, B-FP, B-Cross. Canonical RoadCode1 is B.
        var expected = new List<(int From, int To, long Cost)> { (0, 1, 975), (2, 3, 975) };
        if (reverseA) expected.Add((1, 0, 975));
        if (reverseB) expected.Add((3, 2, 975));
        if (state is 1 or 2) expected.Add((3, 1, 0));
        if (state is 1 or 3) expected.Add((1, 3, 0));
        var oldModel = Graph(4, expected.ToArray(), 0, 2);
        CollectionAssert.AreEqual(new[] { RoadA, RoadA, RoadB, RoadB }, graph.Nodes.Select(node => node.RoadCode).ToArray());
        CollectionAssert.AreEqual(new[] { "FP", "Cross", "FP", "Cross" }, graph.Nodes.Select(node => node.Kind).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 2 }, graph.FpOrder);
        for (var node = 0; node < 4; node++)
            CollectionAssert.AreEquivalent(oldModel.Edges[node], graph.Edges[node]);
        var oracle = UnitFloydWarshall(oldModel);
        using var cuda = new CudaPathSolver();
        var rows = cuda.SolveBatch(graph, [0, 2]);
        for (var i = 0; i < rows.Length; i++)
        {
            var source = i * 2;
            CollectionAssert.AreEqual(Enumerable.Range(0, 4).Select(target => oracle[source, target] ?? long.MaxValue).ToArray(), rows[i].Distances);
            AssertValidPaths(graph, source, rows[i]);
        }
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void LegacyPropagation_SimultaneousArrivalsUseReadThenCommitPhases()
    {
        // At t=7, nodes 1 and 4 arrive together; zero transfer reaches 0.
        // At t=12, 0 and 4 arrive at 3 simultaneously. Parent 0 wins the tie.
        // Simultaneous arrivals use the minimum parent index for a stable result.
        var graph = Graph(6, [(5, 1, 7), (5, 4, 7), (1, 0, 0), (0, 3, 5), (4, 3, 5), (3, 2, 0), (2, 3, 0)], 5);
        using var cuda = new CudaPathSolver();
        using var cpu = new CpuPathSolver();
        foreach (var solver in new IPathSolver[] { cpu, cuda })
        {
            var row = solver.Solve(graph, 5);
            CollectionAssert.AreEqual(new long[] { 7, 7, 12, 12, 7, 0 }, row.Distances);
            CollectionAssert.AreEqual(new[] { 1, 5, 3, 0, 5, -2 }, row.Predecessors);
            AssertValidPaths(graph, 5, row);
        }
    }

    [TestMethod, TestCategory("Integration"), TestCategory("Cuda")]
    public void LegacyPropagation_RandomBatchesMatchIndependentAllPairsOracle()
    {
        using var cuda = new CudaPathSolver();
        using var cpu = new CpuPathSolver();
        foreach (var graph in UnitRandomGraphs(762341, 40))
        {
            var sources = Enumerable.Range(0, graph.Nodes.Length).Reverse().ToArray();
            var oracle = UnitFloydWarshall(graph);
            var rows = cuda.SolveBatch(graph, sources);
            for (var i = 0; i < sources.Length; i++)
            {
                var expected = Enumerable.Range(0, graph.Nodes.Length).Select(target => oracle[sources[i], target] ?? long.MaxValue).ToArray();
                CollectionAssert.AreEqual(expected, rows[i].Distances);
                CollectionAssert.AreEqual(cpu.Solve(graph, sources[i]).Predecessors, rows[i].Predecessors);
                AssertValidPaths(graph, sources[i], rows[i]);
            }
        }
    }

    [TestMethod, TestCategory("Integration")]
    public void LegacyPropagation_ManifestIdentifiesNewImplementation()
    {
        var input = PublishFixture(TwoFpRoad(true));
        var output = TemporaryPath("legacy-propagation");
        PathCalculation.Run(input, output, () => new CpuPathSolver());
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "path-manifest.json")));
        Assert.AreEqual("LegacyRemainingTimePropagation.v1", manifest.RootElement.GetProperty("Algorithm").GetString());
    }
}
