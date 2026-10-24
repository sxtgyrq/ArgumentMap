using System.IO;
using ArgumentMap.CudaObj;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Legacy = ArgumentMap.Tests.LegacyConnectivityReference.LegacyCheck;
using PublishedCross = ArgumentMap.CudaObj.PublishedCross;

namespace ArgumentMap.Tests;

[DoNotParallelize]
public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Unit")]
    public void LegacyConnectivity_AllCrossStatesAndRoadDirectionsMatchOriginalSource()
    {
        for(var state=1;state<=3;state++)
        for(var reverseA=0;reverseA<=1;reverseA++)
        for(var reverseB=0;reverseB<=1;reverseB++)
        {
            var map=LegacyMap(state,reverseA,reverseB);Legacy.Load(map);
            foreach(var from in map.Positions)
            foreach(var to in map.Positions)
                Assert.AreEqual(Legacy.Pair(from,to),ConnectivityChecker.CanReach(map,from,to),$"state={state}, A={reverseA}, B={reverseB}, {from.LogicPositionID}->{to.LogicPositionID}");
            Assert.AreEqual(state is 1 or 2,ConnectivityChecker.CanReach(map,map.Positions[0],map.Positions[1]));
            Assert.AreEqual(Legacy.All(),ConnectivityChecker.Check(map).IsConnected);
        }
    }

    [TestMethod, TestCategory("Integration")]
    public void LegacyConnectivity_OneWayRoadStartNeedsOnlyExitToLn_AndPipelineUsesThisRule()
    {
        var input=PublishFixture(Snapshot([Road(RoadA,false,0,10,40,10)], [Node(NodeA,10.5m,10.5m)], [Position(NodeA,RoadA,.2625m,10.5m,10)]));
        var map=PublishedMapReader.Read(input);Legacy.Load(map);
        Assert.IsTrue(Legacy.All());Assert.IsTrue(ConnectivityChecker.Check(map).IsConnected);
        Assert.IsFalse(PathGraphReachabilityChecker.Check(PathGraphBuilder.BuildForConnectivity(map)).IsConnected,"The previous stronger SCC gate must not be used.");
        var result=PathCalculation.Run(input,TemporaryPath("legacy-one-way"),()=>new CpuPathSolver());
        Assert.AreEqual(1,result.FpCount);
    }

    [TestMethod, TestCategory("Unit")]
    public void LegacyConnectivity_TargetIsExactAssociation_OtherPositionOfSameLnDoesNotQualify()
    {
        var a=new PublishedPosition {LogicPositionID=NodeA,RoadCode=RoadA,RoadPercent=.2625m,PositionX=10.5m,PositionY=10,CenterX=10.5m,CenterY=10.5m,SideLength=6};
        var b=a with {RoadCode=RoadB,PositionY=12,RoadPercent=.525m};
        var source=a with {LogicPositionID=NodeB,RoadPercent=.7625m,PositionX=30.5m,CenterX=30.5m};
        var map=new PublishedMap([RoadStartSegment(RoadA,0,10,40,10) with {PassLogicalNodes=[a,source]},RoadStartSegment(RoadB,0,12,20,12) with {PassLogicalNodes=[b]}],[a,b,source],[]);
        Legacy.Load(map);
        Assert.IsTrue(ConnectivityChecker.CanReach(map,source,a));
        Assert.IsTrue(Legacy.Pair(source,a));
        Assert.IsFalse(ConnectivityChecker.CanReach(map,source,b));
        Assert.IsFalse(Legacy.Pair(source,b));
        Assert.IsFalse(ConnectivityChecker.CanReach(map,b,source));
        Assert.AreEqual(Legacy.All(),ConnectivityChecker.Check(map).IsConnected);
    }

    [TestMethod, TestCategory("Unit")]
    public void LegacyConnectivity_StrictGreaterBoundaryAndCancellationMatchPolicy()
    {
        var map=LegacyMap(1,0,0);Legacy.Load(map);
        var source=map.Positions[0];
        Assert.IsFalse(Legacy.Pair(source,source));
        Assert.IsFalse(ConnectivityChecker.CanReach(map,source,source));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(()=>ConnectivityChecker.Check(map,cancel.Token));
    }

    [TestMethod, TestCategory("Unit")]
    public void LegacyConnectivity_LimitCanImproveOnReenteringRoad_OriginalSourceParity()
    {
        // Two intersections of the same pair of roads; re-entry lowers the starting limit.
        var a=RoadStartFpMap();
        var c1=new PublishedCross(RoadB,RoadA,5,10,0,1,0,0,.25m,.125m);
        var c2=new PublishedCross(RoadB,RoadA,35,10,0,1,2,0,.75m,.875m);
        var roads=new[] {
            a.Roads[0] with {PassInOpposeDirection=0,Cross2=[c1,c2]},
            RoadStartSegment(RoadB,5,5,5,25) with {Cross1=[c1]},
            RoadStartSegment(RoadB,5,25,35,25) with {RoadOrder=1},
            RoadStartSegment(RoadB,35,25,35,5) with {RoadOrder=2,Cross1=[c2]}
        };
        var map=a with {Roads=roads,Crosses=[c1,c2]};Legacy.Load(map);
        foreach(var from in map.Positions)foreach(var to in map.Positions)
            Assert.AreEqual(Legacy.Pair(from,to),ConnectivityChecker.CanReach(map,from,to));
        Assert.IsTrue(ConnectivityChecker.CanReach(map,map.Positions[1],map.Positions[0]));
        Assert.AreEqual(Legacy.All(),ConnectivityChecker.Check(map).IsConnected);
    }

    [TestMethod, TestCategory("Integration")]
    public void LegacyConnectivity_PipelineRejectsDisconnectedPositionsOfSameLnBeforeSolverOrPublication()
    {
        var input=PublishFixture(Snapshot([Road(RoadA,true,0,10,40,10),Road(RoadB,true,0,12,40,12)],
            [Node(NodeA,10.5m,10.5m)], [Position(NodeA,RoadA,.2625m,10.5m,10),Position(NodeA,RoadB,.2625m,10.5m,12)]));
        var map=PublishedMapReader.Read(input);Legacy.Load(map);
        Assert.IsFalse(Legacy.All());Assert.IsFalse(ConnectivityChecker.Check(map).IsConnected);
        var output=TemporaryPath("legacy-multi-association");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output,"resultommm22x.txt"),"previous result");
        var before=ReadDirectoryBytes(output);
        var calls=0;
        foreach(var checkOnly in new[]{true,false})
        {
            var failure=Assert.ThrowsExactly<ConnectivityException>(()=>PathCalculation.Run(input,output,
                ()=>{calls++;return new CpuPathSolver();},checkOnly:checkOnly));
            Assert.IsTrue(failure.Report.Issues.Any(i=>i.From.LogicPositionID==i.To.LogicPositionID&&i.From.RoadCode!=i.To.RoadCode));
            AssertDirectoryBytes(before,output);
        }
        Assert.AreEqual(0,calls);
    }

    [TestMethod, TestCategory("Unit")]
    public void LegacyConnectivity_RandomCrossDirectionsMatchOriginalCode()
    {
        var random=new Random(20261101);
        for(var i=0;i<60;i++)
        {
            var map=LegacyMap(random.Next(1,4),random.Next(2),random.Next(2));
            // Different positions exercise before/after each crossing, while keeping LN away from it.
            var x=random.Next(5,35)+.5m;var y=random.Next(65,95)+.5m;
            var a=map.Positions[0] with {CenterX=x,PositionX=x,RoadPercent=x/100m};
            var b=map.Positions[1] with {CenterY=y,PositionY=y,RoadPercent=y/100m};
            map=map with {Positions=[a,b],Roads=[map.Roads[0] with {PassLogicalNodes=[a]},map.Roads[1] with {PassLogicalNodes=[b]}]};
            Legacy.Load(map);
            foreach(var from in map.Positions)foreach(var to in map.Positions)
                Assert.AreEqual(Legacy.Pair(from,to),ConnectivityChecker.CanReach(map,from,to));
            Assert.AreEqual(Legacy.All(),ConnectivityChecker.Check(map).IsConnected);
        }
    }

    private static PublishedMap LegacyMap(int state,int reverseA,int reverseB)
    {
        var a=new PublishedPosition {LogicPositionID=NodeA,RoadCode=RoadA,RoadPercent=.105m,PositionX=10.5m,PositionY=50,CenterX=10.5m,CenterY=50.5m,SideLength=6};
        var b=new PublishedPosition {LogicPositionID=NodeB,RoadCode=RoadB,RoadPercent=.705m,PositionX=50,PositionY=70.5m,CenterX=50.5m,CenterY=70.5m,SideLength=6};
        var cross=new PublishedCross(RoadB,RoadA,50,50,0,state,0,0,.5m,.5m);
        return new([RoadStartSegment(RoadA,0,50,100,50) with {PassInOpposeDirection=reverseA,PassLogicalNodes=[a],Cross2=[cross]},
            RoadStartSegment(RoadB,50,0,50,100) with {PassInOpposeDirection=reverseB,PassLogicalNodes=[b],Cross1=[cross]}],[a,b],[cross]);
    }
}
