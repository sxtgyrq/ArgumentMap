using System.IO;
using System.Text.Json;
using ArgumentMap.Contracts;
using ArgumentMap.CudaObj;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Legacy = ArgumentMap.Tests.LegacyConnectivityReference.LegacyCheck;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Integration")]
    public void AssociationConsistency_ConnectedPositionsOfOneLnKeepSeparateRowsAndReachEveryTarget()
    {
        var snapshot=Snapshot([Road(RoadA,true,0,10,40,10),Road(RoadB,true,0,12,40,12),Road(RoadC,true,30,0,30,20)],
            [Node(NodeA,10.5m,10.5m)],
            [Position(NodeA,RoadA,.2625m,10.5m,10),Position(NodeA,RoadB,.2625m,10.5m,12)],
            [new(RoadC,RoadA,30,10,0,0,.5m,.75m,1,1,CrossState.Connected,1,0),
             new(RoadC,RoadB,30,12,0,0,.6m,.75m,1,1,CrossState.Connected,1,0)]);
        var input=PublishFixture(snapshot);var map=PublishedMapReader.Read(input);Legacy.Load(map);
        Assert.IsTrue(Legacy.All());Assert.IsTrue(ConnectivityChecker.Check(map).IsConnected);
        foreach(var from in map.Positions)foreach(var to in map.Positions)
            Assert.AreEqual(Legacy.Pair(from,to),ConnectivityChecker.CanReach(map,from,to));
        var output=TemporaryPath("connected-positions");
        var result=PathCalculation.Run(input,output,()=>new CpuPathSolver());
        Assert.AreEqual(2,result.FpCount);
        var graph=PathGraphBuilder.Build(map);
        var matrix=JsonSerializer.Deserialize<int[]>(File.ReadAllText(Path.Combine(output,"resultommm22x.txt")))!;
        for(var i=0;i<graph.FpOrder.Length;i++)foreach(var target in graph.FpOrder)
            Assert.AreNotEqual(-1,matrix[i*graph.Nodes.Length+target]);
        using var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"path-manifest.json")));
        Assert.AreEqual(0L,manifest.RootElement.GetProperty("UnreachableFpAssociationPairs").GetInt64());
        Assert.IsTrue(manifest.RootElement.GetProperty("PathGraphReachabilityVerified").GetBoolean());
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow(false)] [DataRow(true)]
    public void AssociationConsistency_PathDirectionMismatchStopsBeforeSolverEvenWhenOldSearchPassed(bool checkOnly)
    {
        const string roadD="DDDDDDDDDD";
        // A clockwise cycle under the legacy Cross 2/3 policy; reversing transfer
        // directions does not allow reaching the next exit along these one-way roads.
        var input=PublishFixture(Snapshot(
            [Road(RoadA,false,0,10,40,10),Road(RoadB,false,40,30,0,30),Road(RoadC,true,5,0,5,40),Road(roadD,true,35,0,35,40)],
            [Node(NodeA,20.5m,10.5m),Node(NodeB,20.5m,30.5m)],
            [Position(NodeA,RoadA,.5125m,20.5m,10),Position(NodeB,RoadB,.4875m,20.5m,30)],
            [new(RoadC,RoadA,5,10,0,0,.25m,.125m,1,1,CrossState.Road2ToRoad1,1,0),
             new(RoadC,RoadB,5,30,0,0,.75m,.875m,1,1,CrossState.Road1ToRoad2,1,0),
             new(roadD,RoadA,35,10,0,0,.25m,.875m,1,1,CrossState.Road1ToRoad2,1,0),
             new(roadD,RoadB,35,30,0,0,.75m,.125m,1,1,CrossState.Road2ToRoad1,1,0)]));
        var map=PublishedMapReader.Read(input);Legacy.Load(map);
        Assert.IsTrue(Legacy.All());Assert.IsTrue(ConnectivityChecker.Check(map).IsConnected);
        var output=TemporaryPath("direction-mismatch");Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output,"resultommm22x.txt"),"previous");
        var before=ReadDirectoryBytes(output);var calls=0;
        var failure=Assert.ThrowsExactly<PathGraphConnectivityException>(()=>PathCalculation.Run(input,output,
            ()=>{calls++;return new CpuPathSolver();},checkOnly:checkOnly));
        Assert.IsTrue(failure.Report.Issues.Length>0);Assert.AreEqual(0,calls);
        AssertDirectoryBytes(before,output);
    }

    [TestMethod, TestCategory("Unit")]
    public void AssociationConsistency_ResultMustReachEachFp_ButUnreachableNonFpNodesRemainAllowed()
    {
        var graph=Graph(3,[(0,1,5)],0,1);
        using var solver=new CpuPathSolver();var row=solver.Solve(graph,0);
        PathRowValidation.ValidateFpTargets(graph,0,row);
        var isolated=Graph(3,[(0,1,5)],0,2);
        var missing=solver.Solve(isolated,0);
        PathRowValidation.Validate(isolated,0,missing);
        Assert.ThrowsExactly<InvalidOperationException>(()=>PathRowValidation.ValidateFpTargets(isolated,0,missing));
    }

    [TestMethod, TestCategory("Integration")]
    public async Task AssociationConsistency_CliRejectsDifferentPositionsOfSameLnWithSpecificTargetCoordinates()
    {
        var input=PublishFixture(Snapshot([Road(RoadA,true,0,10,40,10),Road(RoadB,true,0,12,40,12)],
            [Node(NodeA,10.5m,10.5m)],[Position(NodeA,RoadA,.2625m,10.5m,10),Position(NodeA,RoadB,.2625m,10.5m,12)]));
        var output=TemporaryPath("same-ln-cli");
        var result=await RunCliAsync("--input",input,"--output",output,"--check");
        Assert.AreEqual(2,result.ExitCode,result.Output+result.Error);
        StringAssert.Contains(result.Error,"其他位置不能代替");
        StringAssert.Contains(result.Error,RoadA);StringAssert.Contains(result.Error,RoadB);
        StringAssert.Contains(result.Error,"X=10.5");
        Assert.IsFalse(Directory.Exists(output));
    }
}
