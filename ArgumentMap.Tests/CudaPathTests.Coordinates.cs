using System.Globalization;
using System.IO;
using ArgumentMap.CudaObj;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Integration")]
    public void Coordinates_ExportedDisconnectedReportDistinguishesBothLnCentersAndAssociationPoints()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var graph = PathGraphBuilder.Build(PublishedMapReader.Read(PublishFixture(TwoFpRoad(false))));
            var a = graph.FpEntries.Single(fp => fp.LogicPositionID == NodeA);
            var b = graph.FpEntries.Single(fp => fp.LogicPositionID == NodeB);
            Assert.AreEqual<decimal?>(10.5m, a.CenterX);
            Assert.AreEqual<decimal?>(10.5m, a.CenterY);
            Assert.AreEqual<decimal?>(10.5m, a.PositionX);
            Assert.AreEqual<decimal?>(10m, a.PositionY);
            Assert.AreEqual<decimal?>(30.5m, b.CenterX);
            Assert.AreEqual<decimal?>(10.5m, b.CenterY);
            Assert.AreEqual<decimal?>(30.5m, b.PositionX);
            Assert.AreEqual<decimal?>(10m, b.PositionY);

            var report = PathGraphReachabilityChecker.Check(graph);
            Assert.IsFalse(report.IsConnected);
            var issue = report.Issues.Single();
            Assert.AreEqual(NodeB, issue.From.LogicPositionID);
            Assert.AreEqual(NodeA, issue.To.LogicPositionID);
            StringAssert.Contains(issue.Message,
                $"起点：LN {NodeB} ，中心 (X=30.5, Y=10.5){Environment.NewLine}" +
                $"          线路 {RoadA} 第 0 段，关联点 (X=30.5, Y=10)，比例 0.7625");
            StringAssert.Contains(issue.Message,
                $"终点：LN {NodeA} ，中心 (X=10.5, Y=10.5){Environment.NewLine}" +
                $"          线路 {RoadA} 第 0 段，关联点 (X=10.5, Y=10)，比例 0.2625");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [TestMethod, TestCategory("Integration")]
    public void Coordinates_OneLnOnTwoRoadsReportsTheDistinctAssociationPointForEachRoad()
    {
        var source = Snapshot(
            [Road(RoadA, true, 0, 10, 30, 10), Road(RoadB, true, 0, 12, 30, 12)],
            [Node(NodeA, 10.5m, 10.5m)],
            [Position(NodeA, RoadA, .35m, 10.5m, 10), Position(NodeA, RoadB, .35m, 10.5m, 12)]);
        var graph = PathGraphBuilder.Build(PublishedMapReader.Read(PublishFixture(source)));
        Assert.AreEqual(2, graph.FpEntries.Length);
        Assert.AreEqual<decimal?>(10m, graph.FpEntries.Single(fp => fp.RoadCode == RoadA).PositionY);
        Assert.AreEqual<decimal?>(12m, graph.FpEntries.Single(fp => fp.RoadCode == RoadB).PositionY);

        var report = PathGraphReachabilityChecker.Check(graph);
        Assert.IsFalse(report.IsConnected);
        var forward = report.Issues.Single(issue => issue.From.RoadCode == RoadA);
        Assert.AreEqual(RoadB, forward.To.RoadCode);
        StringAssert.Contains(forward.Message,
            $"起点：LN {NodeA} ，中心 (X=10.5, Y=10.5){Environment.NewLine}" +
            $"          线路 {RoadA} 第 0 段，关联点 (X=10.5, Y=10)，比例 0.35");
        StringAssert.Contains(forward.Message,
            $"终点：LN {NodeA} ，中心 (X=10.5, Y=10.5){Environment.NewLine}" +
            $"          线路 {RoadB} 第 0 段，关联点 (X=10.5, Y=12)，比例 0.35");
    }

    [TestMethod, TestCategory("Integration")]
    public async Task Coordinates_CliCheckExitTwoIncludesBothCentersAndAssociationPoints()
    {
        var input = PublishFixture(TwoFpRoad(false));
        var output = TemporaryPath("coordinate-cli-results");
        var result = await RunCliAsync("--input", input, "--output", output, "--backend", "cpu", "--check");

        Assert.AreEqual(2, result.ExitCode, result.Output + result.Error);
        StringAssert.Contains(result.Error,
            $"起点：LN {NodeB} ，中心 (X=30.5, Y=10.5){Environment.NewLine}" +
            $"          线路 {RoadA} 第 0 段，关联点 (X=30.5, Y=10)，比例 0.7625");
        StringAssert.Contains(result.Error,
            $"终点：LN {NodeA} ，中心 (X=10.5, Y=10.5){Environment.NewLine}" +
            $"          线路 {RoadA} 第 0 段，关联点 (X=10.5, Y=10)，比例 0.2625");
        Assert.IsFalse(Directory.Exists(output));
    }
}
