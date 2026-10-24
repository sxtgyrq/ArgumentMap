using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArgumentMap.Contracts;
using ArgumentMap.CudaObj;
using ArgumentMap.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PublishedCross = ArgumentMap.CudaObj.PublishedCross;

namespace ArgumentMap.Tests;

public sealed partial class CudaPathTests
{
    [TestMethod, TestCategory("Unit")]
    public void CrossStartPreflight_EntranceMatchesCurrentRoadAndPermittedTravelAndTransferDirections()
    {
        for (var state = -1; state <= 3; state++)
        for (var side = 1; side <= 3; side++)
        for (var reverseA = 0; reverseA <= 1; reverseA++)
        for (var reverseB = 0; reverseB <= 1; reverseB++)
        {
            var cross = new PublishedCross(RoadB, RoadA, 30, 30, 0, state, 0, 0,
                (side & 1) != 0 ? 0 : .5m, (side & 2) != 0 ? 0 : .5m);
            var map = new PublishedMap([
                RoadStartSegment(RoadA, 0, 30, 60, 30) with {PassInOpposeDirection=reverseA},
                RoadStartSegment(RoadB, 30, 30, 30, 60) with {PassInOpposeDirection=reverseB}], [], [cross]);
            var entranceB = (side & 1) != 0 && reverseB == 1 && state is 1 or 3;
            var entranceA = (side & 2) != 0 && reverseA == 1 && state is 1 or 2;
            if (!entranceA && !entranceB) { CrossStartPreflight.Validate(map); continue; }
            var failure = Assert.ThrowsExactly<CrossStartPreflightException>(() => CrossStartPreflight.Validate(map));
            Assert.AreEqual(1, failure.Issues.Count, "Report each Cross once even when both sides are road starts.");
            StringAssert.Contains(failure.Issues[0], "X=30, Y=30");
            Assert.AreEqual(entranceB, failure.Issues[0].Contains($"入口线路 {RoadB} ：第 0 段，percent = 0 → 出口线路 {RoadA} "));
            Assert.AreEqual(entranceA, failure.Issues[0].Contains($"入口线路 {RoadA} ：第 0 段，percent = 0 → 出口线路 {RoadB} "));
        }
    }

    [TestMethod, TestCategory("Unit")]
    public void CrossStartPreflight_DoesNotRejectInternalSegmentStartOrPositivePercentOrEnd()
    {
        var cross = new PublishedCross(RoadB, RoadA, 30, 30, 0, 1, 1, 0, 0, .000000000000000001m);
        CrossStartPreflight.Validate(new([], [], [cross, cross with {RoadOrder1=0,Percent1=1,Percent2=1}]));
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow(-1)] [DataRow(0)] [DataRow(1)] [DataRow(2)] [DataRow(3)]
    public void CrossStartPreflight_ExportRetainsAllStatesWithoutChangingLegacyRoadCrosses(int state)
    {
        var input = PublishFixture(StartCrossSnapshot(state));
        var map = PublishedMapReader.Read(input);
        Assert.AreEqual(state > 0 ? 1 : 0, map.Crosses.Length);
        Assert.AreEqual(1, map.RoadStartCrosses!.Length);
        Assert.AreEqual(state, map.RoadStartCrosses[0].CrossState);
        if (state is not (1 or 3)) { CrossStartPreflight.Validate(map); return; }
        var failure = Assert.ThrowsExactly<CrossStartPreflightException>(() => CrossStartPreflight.Validate(map));
        Assert.AreEqual(1, failure.Issues.Count);
        StringAssert.Contains(failure.Issues[0], RoadB + " ：第 0 段");
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow(false)] [DataRow(true)]
    public void CrossStartPreflight_StopsBeforeConnectivityOrSolverAndPreservesExistingFiles(bool checkOnly)
    {
        // No LN: the old connectivity check would throw a missing-reference error if it ran first.
        var snapshot = StartCrossSnapshot(1) with {LogicalNodes=[],Positions=[]};
        var input = PublishFixture(snapshot);
        var output = TemporaryPath("previous-results"); Directory.CreateDirectory(output);
        foreach (var file in new[]{"fpOrder.json","resultommm22x.txt","path-index.json","path-manifest.json"})
            File.WriteAllText(Path.Combine(output,file), "previous " + file);
        var beforeInput = ReadDirectoryBytes(input); var beforeOutput = ReadDirectoryBytes(output);
        var logs = new List<string>(); var calls = 0;
        Assert.ThrowsExactly<CrossStartPreflightException>(() => PathCalculation.Run(input, output,
            () => { calls++; return new CpuPathSolver(); }, checkOnly:checkOnly, log:logs.Add));
        Assert.AreEqual(0, calls);
        Assert.IsFalse(logs.Any(line=>line.StartsWith("[2/4]")));
        AssertDirectoryBytes(beforeInput,input); AssertDirectoryBytes(beforeOutput,output);
    }

    [TestMethod, TestCategory("Integration")]
    public async Task CrossStartPreflight_CliListsCoordinatesAndBothCodesAndStopsWithExitTwo()
    {
        var input = PublishFixture(StartCrossSnapshot(1)); var output = TemporaryPath("cli-results");
        var result = await RunCliAsync("--input",input,"--output",output,"--check");
        Assert.AreEqual(2,result.ExitCode,result.Output+result.Error);
        StringAssert.Contains(result.Error,"未开始连通性检查和路径计算");
        StringAssert.Contains(result.Error,"X=30, Y=30");
        StringAssert.Contains(result.Error,RoadA+" "); StringAssert.Contains(result.Error,RoadB+" ");
        StringAssert.Contains(result.Error,"第 0 段，percent = 0");
        Assert.IsFalse(Directory.Exists(output));
    }

    [TestMethod, TestCategory("Integration")]
    public void CrossStartPreflight_ExtendingStartRemovesDiagnosticAndAllowsUnchangedPipeline()
    {
        var snapshot=StartCrossSnapshot(1);
        var extended=snapshot with {
            Lines=[snapshot.Lines[0],Road(RoadB,true,30,0,30,60)],
            Crosses=[snapshot.Crosses[0] with {Percent1=.5m}],
            Positions=[snapshot.Positions[0],snapshot.Positions[1] with {RoadPercent=50.5m/60}]
        };
        var input=PublishFixture(extended);
        Assert.AreEqual(0,PublishedMapReader.Read(input).RoadStartCrosses!.Length);
        Assert.IsTrue(PathCalculation.Run(input,TemporaryPath("fixed-result"),
            ()=>throw new AssertFailedException("Check-only must not create solver"),checkOnly:true).CheckOnly);
    }

    [TestMethod, TestCategory("Integration")]
    public void CrossStartPreflight_OlderExportStillDetectsActiveEntranceWithoutAuxiliaryManifest()
    {
        var input=PublishFixture(StartCrossSnapshot(1));
        EditManifest(input,json=>json.Remove("RoadStartCrosses"));
        var logs=new List<string>();
        Assert.ThrowsExactly<CrossStartPreflightException>(()=>PathCalculation.Run(input,TemporaryPath("old-result"),
            ()=>new CpuPathSolver(),checkOnly:true,log:logs.Add));
        Assert.IsTrue(logs.Any(line=>line.Contains("仅出口")));
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow(false)] [DataRow(true)]
    public void CrossStartPreflight_ForwardOnlyStartIsExitAndValidIncomingTransferWorksOnEitherCrossSide(bool exitIsRoadA)
    {
        var snapshot = exitIsRoadA
            ? Snapshot([Road(RoadA,false,30,30,60,30),Road(RoadB,true,30,0,30,60)],
                [Node(NodeA,50.5m,30.5m),Node(NodeB,30.5m,10.5m)],
                [Position(NodeA,RoadA,20.5m/30,50.5m,30),Position(NodeB,RoadB,.175m,30,10.5m)],
                [new(RoadB,RoadA,30,30,0,0,.5m,0,1,1,CrossState.Connected,1,0)])
            : StartCrossSnapshot(1);
        if (!exitIsRoadA) snapshot=snapshot with {Lines=[snapshot.Lines[0],Road(RoadB,false,30,30,30,60)]};
        var input=PublishFixture(snapshot);
        var map=PublishedMapReader.Read(input);
        CrossStartPreflight.Validate(map);
        var source=map.Positions.Single(p=>p.LogicPositionID==(exitIsRoadA?NodeB:NodeA));
        Assert.IsTrue(ConnectivityChecker.CanReach(map,source,map.Positions.Single(p=>p.LogicPositionID==(exitIsRoadA?NodeA:NodeB))),
            "The unchanged old search must still allow entering the other road at its (0,0) exit.");
        var logs=new List<string>();
        Assert.ThrowsExactly<ConnectivityException>(()=>PathCalculation.Run(input,TemporaryPath("exit-only-result"),
            ()=>throw new AssertFailedException("No solver expected"),checkOnly:true,log:logs.Add));
        Assert.IsTrue(logs.Any(line=>line.StartsWith("[2/4]")),"The exit must not stop the connectivity stage.");
    }

    [TestMethod, TestCategory("Integration")]
    [DataRow("missing")] [DataRow("conflict")] [DataRow("geometry")] [DataRow("null")]
    public void CrossStartPreflight_ReaderRejectsInvalidDiagnosticManifest(string scenario)
    {
        var input=PublishFixture(StartCrossSnapshot(1));
        EditManifest(input,json=>{
            if(scenario=="missing")json["RoadStartCrosses"]=new JsonArray();
            else if(scenario=="null")json["RoadStartCrosses"]=null;
            else json["RoadStartCrosses"]![0]![scenario=="geometry"?"BDLongitude":"CrossState"]=scenario=="geometry"?31:2;
        });
        Assert.ThrowsExactly<MapValidationException>(()=>PublishedMapReader.Read(input));
    }

    private static ExportSnapshot StartCrossSnapshot(int state) => Snapshot(
        [Road(RoadA,true,0,30,60,30),Road(RoadB,true,30,30,30,60)],
        [Node(NodeA,10.5m,30.5m),Node(NodeB,30.5m,50.5m)],
        [Position(NodeA,RoadA,.175m,10.5m,30),Position(NodeB,RoadB,20.5m/30,30,50.5m)],
        [new(RoadB,RoadA,30,30,0,0,0,.5m,1,1,(CrossState)state,1,0)]);

    private static void EditManifest(string input, Action<JsonObject> edit)
    {
        var path=Path.Combine(input,"manifest.json");
        var json=JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        edit(json); File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(json));
    }
}
