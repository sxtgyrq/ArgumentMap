using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArgumentMap.Contracts;
using ArgumentMap.Export;
using ArgumentMap.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArgumentMap.Tests;

[TestClass, TestCategory("Unit")]
public sealed class MapExportTests
{
    private const string RoadA = "AAAAAAAAAA";
    private const string RoadB = "BBBBBBBBBB";
    private const string NodeA = "LLLLLLLLLL";
    private const string NodeB = "MMMMMMMMMM";
    private static readonly DateTimeOffset CapturedAt = new(2026, 10, 29, 12, 0, 0, TimeSpan.Zero);
    private string? temporaryRoot;

    [TestCleanup]
    public void Cleanup()
    {
        if (temporaryRoot is null || !Directory.Exists(temporaryRoot)) return;
        var expectedParent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ArgumentMapExportTests"));
        var fullPath = Path.GetFullPath(temporaryRoot);
        Assert.AreEqual(expectedParent, Path.GetDirectoryName(fullPath), "Only this test's isolated directory may be removed.");
        Assert.IsTrue(Guid.TryParse(Path.GetFileName(fullPath), out _));
        Directory.Delete(fullPath, recursive: true);
    }

    [TestMethod]
    public void OneLogicalNodeOnTwoRoads_WritesOneFilePerAssociationWithMatchingRoadReferences()
    {
        var a = Road(RoadA, 0, 10, 30, 10);
        var b = Road(RoadB, 0, 12, 30, 12);
        var snapshot = Snapshot([a, b], [Node()], positions:
        [Position(RoadA, 0, .35m, 10.5m, 10), Position(RoadB, 0, .35m, 10.5m, 12)]);

        var plan = ExportPlanBuilder.Build(snapshot);
        var fpFiles = plan.Files.Keys.Where(key => key.StartsWith("fp/", StringComparison.Ordinal)).ToArray();
        CollectionAssert.AreEquivalent(new[] { $"fp/p{NodeA}_{RoadA}_0.txt", $"fp/p{NodeA}_{RoadB}_0.txt" }, fpFiles);
        foreach (var road in new[] { RoadA, RoadB })
        {
            using var file = Json(plan, $"fp/p{NodeA}_{road}_0.txt");
            Assert.AreEqual(NodeA, file.RootElement.GetProperty("LogicPositionID").GetString());
            Assert.AreEqual(road, file.RootElement.GetProperty("RoadCode").GetString());
            Assert.AreEqual(0, file.RootElement.GetProperty("RoadOrder").GetInt32());
            using var roadFile = Json(plan, $"road/{road}_0.txt");
            var association = roadFile.RootElement.GetProperty("PassLogicalNodes").EnumerateArray().Single();
            Assert.AreEqual(NodeA, association.GetProperty("LogicPositionID").GetString());
            Assert.AreEqual(road, association.GetProperty("RoadCode").GetString());
            Assert.AreEqual(0, association.GetProperty("RoadOrder").GetInt32());
        }
    }

    [TestMethod]
    public void OneLogicalNodeOnTwoSegmentsOfSameRoad_KeepsBothPositionsWithoutOverwriting()
    {
        var road = Road(RoadA, 0, 10, 30, 10, 30, 12, 0, 12);
        var plan = ExportPlanBuilder.Build(Snapshot([road], [Node()], positions:
        [Position(RoadA, 0, .35m, 10.5m, 10), Position(RoadA, 2, .65m, 10.5m, 12)]));

        Assert.IsTrue(plan.Files.ContainsKey($"fp/p{NodeA}_{RoadA}_0.txt"));
        Assert.IsTrue(plan.Files.ContainsKey($"fp/p{NodeA}_{RoadA}_2.txt"));
        Assert.AreEqual(2, plan.Files.Keys.Count(key => key.StartsWith("fp/", StringComparison.Ordinal)));
        using var middleSegment = Json(plan, $"road/{RoadA}_1.txt");
        Assert.AreEqual(0, middleSegment.RootElement.GetProperty("PassLogicalNodes").GetArrayLength());
        using var returningPosition = Json(plan, $"fp/p{NodeA}_{RoadA}_2.txt");
        Assert.AreEqual(.65m, returningPosition.RootElement.GetProperty("RoadPercent").GetDecimal());
    }

    [TestMethod]
    public void LogicalNodePosition_SeparatesHalfIntegerCenterFromProjectionAndRetainsLogicAndDecimalPrecision()
    {
        const decimal precisePercent = .338709677419354839m;
        var node = Node() with
        {
            Properties = new() { Value = "¬", Info = "中文说明：\"引号\"、反斜线\\与\n换行", LogicLanguage = "¬(?)", OperandKind = LogicalNodeOperandRules.Custom }
        };
        var plan = ExportPlanBuilder.Build(Snapshot([Road(RoadA, 0, 10, 31, 10)], [node], positions:
        [Position(RoadA, 0, precisePercent, 10.5m, 10)]));

        using var json = Json(plan, $"fp/p{NodeA}_{RoadA}_0.txt");
        var fp = json.RootElement;
        Assert.AreEqual(10.5m, fp.GetProperty("CenterX").GetDecimal());
        Assert.AreEqual(10.5m, fp.GetProperty("CenterY").GetDecimal());
        Assert.AreEqual(10.5m, fp.GetProperty("PositionX").GetDecimal());
        Assert.AreEqual(10m, fp.GetProperty("PositionY").GetDecimal());
        Assert.AreEqual(precisePercent, fp.GetProperty("RoadPercent").GetDecimal());
        Assert.AreEqual(node.Properties.Info, fp.GetProperty("Info").GetString());
        Assert.AreEqual("¬(?)", fp.GetProperty("LogicLanguage").GetString());
        Assert.AreEqual(LogicalNodeOperandRules.Custom, fp.GetProperty("OperandKind").GetString());
        Assert.IsFalse(fp.TryGetProperty("CanEdit", out _), "Session permissions are not export data.");
    }

    [TestMethod]
    public void NoRoadPassingThroughLogicalNode_ReportsItsCodeAndCoordinatesAndDoesNotPublish()
    {
        var output = OutputPath();
        Directory.CreateDirectory(output);
        var previous = Path.Combine(output, "previous.txt");
        File.WriteAllText(previous, "previous export must survive");
        var node = Node() with { X = 100.5m, Y = 110.5m };

        var failure = Assert.ThrowsExactly<ExportValidationException>(() =>
            ExportPublisher.Publish(ExportPlanBuilder.Build(Snapshot([Road(RoadA, 0, 10, 30, 10)], [node])), output));

        var issues = string.Join("\n", failure.Issues);
        StringAssert.Contains(issues, NodeA);
        StringAssert.Contains(issues, "100.5");
        StringAssert.Contains(issues, "110.5");
        Assert.AreEqual("previous export must survive", File.ReadAllText(previous));
        Assert.AreEqual(1, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
    }

    [TestMethod]
    public void SeveralLogicalNodesWithoutPassingRoads_AllAreReported()
    {
        var failure = Assert.ThrowsExactly<ExportValidationException>(() =>
            ExportPlanBuilder.Build(Snapshot([], [Node(), Node() with { LogicPositionID = NodeB, X = 100.5m, Y = 110.5m }])));
        var issues = string.Join("\n", failure.Issues);
        StringAssert.Contains(issues, NodeA);
        StringAssert.Contains(issues, NodeB);
    }

    [TestMethod]
    public void PassingRoadWithNoCalculatedPosition_RequestsJInsteadOfSilentlyOmittingNode()
    {
        var failure = Assert.ThrowsExactly<ExportValidationException>(() =>
            ExportPlanBuilder.Build(Snapshot([Road(RoadA, 0, 10, 30, 10)], [Node()])));
        StringAssert.Contains(string.Join("\n", failure.Issues), "J");
    }

    [TestMethod]
    public void StoredPositionWithoutActualPassingRoad_DoesNotSatisfyNoUnconnectedNodeRule()
    {
        var failure = Assert.ThrowsExactly<ExportValidationException>(() =>
            ExportPlanBuilder.Build(Snapshot([Road(RoadA, 0, 40, 30, 40)], [Node()], positions:
            [Position(RoadA, 0, .35m, 10.5m, 10)])));
        StringAssert.Contains(string.Join("\n", failure.Issues), NodeA);
    }

    [TestMethod]
    public void DiagonalTouchingLogicalNodeCorner_DoesNotCountAsPassingThrough()
    {
        // A 45 degree line touches the bottom-left corner (6.5, 6.5) only.
        var failure = Assert.ThrowsExactly<ExportValidationException>(() =>
            ExportPlanBuilder.Build(Snapshot([Road(RoadA, 0, 13, 13, 0)], [Node()])));
        StringAssert.Contains(string.Join("\n", failure.Issues), NodeA);
    }

    [TestMethod]
    [DataRow("line")]
    [DataRow("segment")]
    [DataRow("cross")]
    [DataRow("position")]
    public void PendingCalculation_PreventsPublication(string pendingKind)
    {
        var snapshot = LinkedSnapshot();
        if (pendingKind == "line") snapshot = snapshot with { Lines = [snapshot.Lines[0] with { IsChanged = -1 }] };
        else if (pendingKind == "segment")
            snapshot = snapshot with { Lines = [snapshot.Lines[0] with { Nodes = [snapshot.Lines[0].Nodes[0] with { IsChanged = -1 }, snapshot.Lines[0].Nodes[1]] }] };
        else if (pendingKind == "position") snapshot = snapshot with { Positions = [snapshot.Positions[0] with { IsChanged = -1 }] };
        else snapshot = CrossingSnapshot() with { Crosses = [Cross() with { IsChanged = -1 }] };

        var failure = Assert.ThrowsExactly<ExportValidationException>(() => ExportPlanBuilder.Build(snapshot));
        StringAssert.Contains(string.Join("\n", failure.Issues), pendingKind == "position" ? "J" : "K");
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    public void DirectedCross_PreservesCanonicalRoadSidesStateAndCoordinates(int state)
    {
        var plan = ExportPlanBuilder.Build(CrossingSnapshot() with { Crosses = [Cross() with { CrossState = (CrossState)state }] });
        using var b = Json(plan, $"road/{RoadB}_0.txt");
        using var a = Json(plan, $"road/{RoadA}_0.txt");
        var fromB = b.RootElement.GetProperty("Cross1").EnumerateArray().Single();
        var fromA = a.RootElement.GetProperty("Cross2").EnumerateArray().Single();
        foreach (var cross in new[] { fromB, fromA })
        {
            Assert.AreEqual(RoadB, cross.GetProperty("RoadCode1").GetString());
            Assert.AreEqual(RoadA, cross.GetProperty("RoadCode2").GetString());
            Assert.AreEqual(state, cross.GetProperty("CrossState").GetInt32());
            Assert.AreEqual(10d, cross.GetProperty("BDLongitude").GetDouble());
            Assert.AreEqual(10d, cross.GetProperty("BDLatitude").GetDouble());
            Assert.AreEqual(.5m, cross.GetProperty("Percent1").GetDecimal());
            Assert.AreEqual(.5m, cross.GetProperty("Percent2").GetDecimal());
        }
        Assert.AreEqual(0, b.RootElement.GetProperty("Cross2").GetArrayLength());
        Assert.AreEqual(0, a.RootElement.GetProperty("Cross1").GetArrayLength());
    }

    [TestMethod]
    public void CrossAtIntermediateNode_BelongsToOutgoingSegmentOnly()
    {
        var source = CrossingSnapshot() with
        {
            Lines = [Road(RoadA, 0, 10, 10, 10, 20, 10), Road(RoadB, 10, 0, 10, 20)],
            Crosses = [Cross() with { RoadOrder2 = 1, Percent2 = 0 }]
        };
        var plan = ExportPlanBuilder.Build(source);
        using var incoming = Json(plan, $"road/{RoadA}_0.txt");
        using var outgoing = Json(plan, $"road/{RoadA}_1.txt");
        Assert.AreEqual(0, incoming.RootElement.GetProperty("Cross2").GetArrayLength());
        Assert.AreEqual(1, outgoing.RootElement.GetProperty("Cross2").GetArrayLength());
        Assert.AreEqual(0m, outgoing.RootElement.GetProperty("Cross2")[0].GetProperty("Percent2").GetDecimal());
    }

    [TestMethod]
    public void CrossAtLastNode_BelongsToLastSegmentAtPercentOne()
    {
        var source = CrossingSnapshot() with
        {
            Lines = [Road(RoadA, 0, 10, 20, 10), Road(RoadB, 20, 0, 20, 20)],
            Crosses = [Cross() with { X = 20, Percent2 = 1 }]
        };
        var plan = ExportPlanBuilder.Build(source);
        using var road = Json(plan, $"road/{RoadA}_0.txt");
        Assert.AreEqual(1m, road.RootElement.GetProperty("Cross2")[0].GetProperty("Percent2").GetDecimal());
    }

    [TestMethod]
    public void PropertyOnlyRoadVersionChange_DoesNotInvalidateGeometricallyCurrentCross()
    {
        var source = CrossingSnapshot();
        source = source with { Lines = source.Lines.Select(line => line with { Version = 99 }).ToArray() };
        var previousCross = source.Crosses[0];
        var plan = ExportPlanBuilder.Build(source);
        using var json = Json(plan, $"road/{RoadA}_0.txt");
        Assert.AreEqual(1, json.RootElement.GetProperty("Cross2").GetArrayLength());
        Assert.AreEqual(previousCross, source.Crosses[0], "Export must not rewrite the stored Cross versions.");
        Assert.AreEqual(1L, source.Crosses[0].RoadVersion2);
        Assert.AreEqual(99L, source.Lines[0].Version);
    }

    [TestMethod]
    public void LegacyCrossContract_ExactlyMatchesOldPropertyNamesOrderAndJsonTypes()
    {
        var plan = ExportPlanBuilder.Build(CrossingSnapshot());
        string[] expectedNames =
        [
            "RoadCode1", "RoadCode2", "BDLongitude", "BDLatitude", "IsChanged", "CrossState",
            "RoadOrder1", "RoadOrder2", "Percent1", "Percent2"
        ];
        foreach (var (roadCode, arrayName) in new[] { (RoadA, "Cross2"), (RoadB, "Cross1") })
        {
            using var json = Json(plan, $"road/{roadCode}_0.txt");
            var cross = json.RootElement.GetProperty(arrayName)[0];
            CollectionAssert.AreEqual(expectedNames, cross.EnumerateObject().Select(property => property.Name).ToArray());
            foreach (var property in cross.EnumerateObject())
                Assert.AreEqual(property.Name is "RoadCode1" or "RoadCode2" ? JsonValueKind.String : JsonValueKind.Number,
                    property.Value.ValueKind, property.Name);

            var legacy = JsonSerializer.Deserialize<LegacyDictCross>(cross.GetRawText());
            Assert.IsNotNull(legacy);
            Assert.AreEqual(RoadB, legacy.RoadCode1);
            Assert.AreEqual(RoadA, legacy.RoadCode2);
            Assert.AreEqual(10d, legacy.BDLongitude);
            Assert.AreEqual(10d, legacy.BDLatitude);
            Assert.AreEqual(0, legacy.IsChanged);
            Assert.AreEqual(2, legacy.CrossState);
            Assert.AreEqual(0, legacy.RoadOrder1);
            Assert.AreEqual(0, legacy.RoadOrder2);
            Assert.AreEqual(.5d, legacy.Percent1);
            Assert.AreEqual(.5d, legacy.Percent2);
        }
    }

    [TestMethod]
    public void LegacyCrossContract_MapsUnequalCoordinatesAndRetainsPrecisePercentages()
    {
        const decimal percent1 = .233333333333333333m;
        const decimal percent2 = .333333333333333333m;
        var source = Snapshot([Road(RoadA, 0, 7, 30, 7), Road(RoadB, 10, 0, 10, 30)], crosses:
        [Cross() with { X = 10, Y = 7, Percent1 = percent1, Percent2 = percent2 }]);
        var plan = ExportPlanBuilder.Build(source);
        using var json = Json(plan, $"road/{RoadA}_0.txt");
        var cross = json.RootElement.GetProperty("Cross2")[0];
        Assert.AreEqual(10d, cross.GetProperty("BDLongitude").GetDouble(), "Grid X maps to the old longitude field.");
        Assert.AreEqual(7d, cross.GetProperty("BDLatitude").GetDouble(), "Grid Y maps to the old latitude field.");
        Assert.AreEqual(percent1, cross.GetProperty("Percent1").GetDecimal());
        Assert.AreEqual(percent2, cross.GetProperty("Percent2").GetDecimal());
        var legacy = JsonSerializer.Deserialize<LegacyDictCross>(cross.GetRawText())!;
        Assert.AreEqual((double)percent1, legacy.Percent1, 1e-16);
        Assert.AreEqual((double)percent2, legacy.Percent2, 1e-16);
        Assert.AreEqual(10d, legacy.BDLongitude);
        Assert.AreEqual(7d, legacy.BDLatitude);
    }

    [TestMethod]
    [DataRow(-1, 0)]
    [DataRow(0, 0)]
    [DataRow(1, 1)]
    [DataRow(2, 1)]
    [DataRow(3, 1)]
    public void LegacyCrossContract_ExportsOnlyPositiveStatesAndReportsIncludedAndExcludedCounts(int state, int expectedCount)
    {
        var plan = ExportPlanBuilder.Build(CrossingSnapshot() with { Crosses = [Cross() with { CrossState = (CrossState)state }] });
        foreach (var (roadCode, presentArray, absentArray) in new[]
                 { (RoadA, "Cross2", "Cross1"), (RoadB, "Cross1", "Cross2") })
        {
            using var json = Json(plan, $"road/{roadCode}_0.txt");
            var active = json.RootElement.GetProperty(presentArray);
            var empty = json.RootElement.GetProperty(absentArray);
            Assert.AreEqual(JsonValueKind.Array, active.ValueKind);
            Assert.AreEqual(expectedCount, active.GetArrayLength());
            Assert.AreEqual("[]", empty.GetRawText(), "An absent Cross side remains an empty array, never null.");
            if (expectedCount == 0) Assert.AreEqual("[]", active.GetRawText());
            else Assert.AreEqual(state, active[0].GetProperty("CrossState").GetInt32());
        }
        using var manifest = Json(plan, "manifest.json");
        Assert.AreEqual(2, manifest.RootElement.GetProperty("FormatVersion").GetInt32());
        Assert.AreEqual(1, manifest.RootElement.GetProperty("Counts").GetProperty("Crosses").GetInt32());
        Assert.AreEqual(expectedCount, manifest.RootElement.GetProperty("PublishedCrossCount").GetInt32());
        Assert.AreEqual(1 - expectedCount, manifest.RootElement.GetProperty("ExcludedCrossCount").GetInt32());
        Assert.AreEqual(1, plan.Counts.Crosses);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(0)]
    public void LegacyCrossContract_ExcludedStatesStillParticipateInPreflightValidation(int state)
    {
        var pending = CrossingSnapshot() with { Crosses = [Cross() with { CrossState = (CrossState)state, IsChanged = -1 }] };
        var failure = Assert.ThrowsExactly<ExportValidationException>(() => ExportPlanBuilder.Build(pending));
        StringAssert.Contains(string.Join("\n", failure.Issues), "K");
        var wrongGeometry = CrossingSnapshot() with { Crosses = [Cross() with { CrossState = (CrossState)state, X = 11 }] };
        Assert.ThrowsExactly<ExportValidationException>(() => ExportPlanBuilder.Build(wrongGeometry));
    }

    [TestMethod]
    public void RoadNamesAndGeometry_PreserveQuotedUnicodeAndActualCoordinates()
    {
        var properties = new LineProperties { RoadName = "线路\"甲\"\\乙", RoadDetail = "中文\n说明", Speed = 123, PassInOpposeDirection = 1 };
        var road = Road(RoadA, 3, 7, 23, 7) with { Properties = properties, IsLocked = true };
        var plan = ExportPlanBuilder.Build(Snapshot([road]));
        using var names = Json(plan, "RoadsName.txt");
        Assert.AreEqual(properties.RoadName, names.RootElement.GetProperty(RoadA).GetString());
        using var json = Json(plan, $"road/{RoadA}_0.txt");
        Assert.AreEqual(3, json.RootElement.GetProperty("StartX").GetInt32());
        Assert.AreEqual(7, json.RootElement.GetProperty("StartY").GetInt32());
        Assert.AreEqual(23, json.RootElement.GetProperty("EndX").GetInt32());
        Assert.AreEqual(7, json.RootElement.GetProperty("EndY").GetInt32());
        Assert.AreEqual(properties.RoadDetail, json.RootElement.GetProperty("RoadDetail").GetString());
        Assert.AreEqual(123, json.RootElement.GetProperty("Speed").GetInt32());
        Assert.AreEqual(1, json.RootElement.GetProperty("PassInOpposeDirection").GetInt32());
        Assert.IsTrue(json.RootElement.GetProperty("IsLocked").GetBoolean());
    }

    [TestMethod]
    public void InputOrderAndCurrentCulture_DoNotChangeFileNamesContentsOrTagOrder()
    {
        var source = Snapshot([Road(RoadB, 0, 12, 30, 12), Road(RoadA, 0, 10, 30, 10)], [Node()], positions:
        [Position(RoadB, 0, .35m, 10.5m, 12), Position(RoadA, 0, .35m, 10.5m, 10)]);
        var first = ExportPlanBuilder.Build(source);
        var savedCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var second = ExportPlanBuilder.Build(source with { Lines = source.Lines.Reverse().ToArray(), Positions = source.Positions.Reverse().ToArray() });
            CollectionAssert.AreEquivalent(first.Files.Keys.ToArray(), second.Files.Keys.ToArray());
            foreach (var path in first.Files.Keys) CollectionAssert.AreEqual(first.Files[path], second.Files[path], path);
            Assert.AreEqual($"{RoadA},0", Text(second, "tag/record_0.txt").Trim());
            Assert.AreEqual($"{RoadB},0", Text(second, "tag/record_1.txt").Trim());
        }
        finally { CultureInfo.CurrentCulture = savedCulture; }
    }

    [TestMethod]
    public void EmptyLine_HasNameButNoInventedSegmentOrTag()
    {
        var plan = ExportPlanBuilder.Build(Snapshot([Road(RoadA)]));
        using var names = Json(plan, "RoadsName.txt");
        Assert.IsTrue(names.RootElement.TryGetProperty(RoadA, out _));
        Assert.IsFalse(plan.Files.Keys.Any(key => key.StartsWith("road/", StringComparison.Ordinal)));
        Assert.IsFalse(plan.Files.Keys.Any(key => key.StartsWith("tag/", StringComparison.Ordinal)));
        Assert.IsFalse(plan.Files.Keys.Any(key => key.StartsWith("fp/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void EmptyMap_IsAValidEmptyExport()
    {
        var plan = ExportPlanBuilder.Build(Snapshot([]));
        using var names = Json(plan, "RoadsName.txt");
        Assert.AreEqual(0, names.RootElement.EnumerateObject().Count());
        Assert.IsTrue(plan.Files.ContainsKey("manifest.json"));
    }

    [TestMethod]
    [DataRow("road")]
    [DataRow("node")]
    [DataRow("cross")]
    [DataRow("position")]
    public void DuplicateSourceIdentity_IsRejectedBeforeFilesCanOverwriteEachOther(string kind)
    {
        var snapshot = LinkedSnapshot();
        snapshot = kind switch
        {
            "road" => snapshot with { Lines = [snapshot.Lines[0], snapshot.Lines[0]] },
            "node" => snapshot with { LogicalNodes = [snapshot.LogicalNodes[0], snapshot.LogicalNodes[0]] },
            "position" => snapshot with { Positions = [snapshot.Positions[0], snapshot.Positions[0]] },
            _ => CrossingSnapshot() with { Crosses = [Cross(), Cross()] }
        };
        Assert.ThrowsExactly<ExportValidationException>(() => ExportPlanBuilder.Build(snapshot));
    }

    [TestMethod]
    [DataRow("road")]
    [DataRow("node")]
    public void UnsafeCodes_CannotEscapeOutputDirectories(string kind)
    {
        var snapshot = LinkedSnapshot();
        snapshot = kind == "road"
            ? snapshot with { Lines = [snapshot.Lines[0] with { RoadCode = "../escape" }] }
            : snapshot with { LogicalNodes = [snapshot.LogicalNodes[0] with { LogicPositionID = "../escape" }] };
        Assert.ThrowsExactly<ExportValidationException>(() => ExportPlanBuilder.Build(snapshot));
    }

    [TestMethod]
    public void PositionForMissingRoadOrSegment_IsRejected()
    {
        var snapshot = LinkedSnapshot();
        Assert.ThrowsExactly<ExportValidationException>(() =>
            ExportPlanBuilder.Build(snapshot with { Positions = [snapshot.Positions[0] with { RoadCode = RoadB }] }));
        Assert.ThrowsExactly<ExportValidationException>(() =>
            ExportPlanBuilder.Build(snapshot with { Positions = [snapshot.Positions[0] with { RoadOrder = 1 }] }));
    }

    [TestMethod]
    public void Publish_WritesAllExpectedBytesIntoNewDirectory()
    {
        var plan = ExportPlanBuilder.Build(LinkedSnapshot());
        var output = OutputPath();
        var result = ExportPublisher.Publish(plan, output);
        Assert.AreEqual(Path.GetFullPath(output), result.OutputDirectory);
        Assert.IsNull(result.BackupDirectory);
        Assert.AreEqual(plan.Files.Count, result.FileCount);
        foreach (var (relativePath, bytes) in plan.Files)
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(output, relativePath)), relativePath);
    }

    [TestMethod]
    public void RepeatPublish_PreservesPriorSnapshotAsBackupAndDoesNotKeepObsoleteFiles()
    {
        var firstPlan = ExportPlanBuilder.Build(LinkedSnapshot());
        var output = OutputPath();
        ExportPublisher.Publish(firstPlan, output);
        var secondPlan = ExportPlanBuilder.Build(Snapshot([Road(RoadB, 0, 100, 20, 100)]));
        var result = ExportPublisher.Publish(secondPlan, output);

        Assert.IsNotNull(result.BackupDirectory);
        Assert.IsTrue(Directory.Exists(result.BackupDirectory));
        foreach (var (relativePath, bytes) in firstPlan.Files)
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(result.BackupDirectory, relativePath)), relativePath);
        Assert.IsFalse(File.Exists(Path.Combine(output, $"road/{RoadA}_0.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(output, $"fp/p{NodeA}_{RoadA}_0.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(output, $"road/{RoadB}_0.txt")));
    }

    [TestMethod]
    public void ExistingUnrelatedDirectory_IsNeverOverwritten()
    {
        var output = OutputPath();
        Directory.CreateDirectory(output);
        var existingFile = Path.Combine(output, "RoadsName.txt");
        File.WriteAllText(existingFile, "unrelated old project's data");
        Assert.ThrowsExactly<InvalidOperationException>(() => ExportPublisher.Publish(ExportPlanBuilder.Build(LinkedSnapshot()), output));
        Assert.AreEqual("unrelated old project's data", File.ReadAllText(existingFile));
        Assert.AreEqual(1, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
    }

    [TestMethod]
    [DataRow("content")]
    [DataRow("hash")]
    [DataRow("producer")]
    [DataRow("unlisted-file")]
    public void DamagedPlanOrManifest_NeverReplacesPriorPublishedSnapshot(string damage)
    {
        var prior = ExportPlanBuilder.Build(LinkedSnapshot());
        var output = OutputPath();
        ExportPublisher.Publish(prior, output);
        var files = prior.Files.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
        if (damage == "content") files[$"road/{RoadA}_0.txt"] = Encoding.UTF8.GetBytes("{\"changed\":true}");
        else if (damage == "unlisted-file") files["unlisted.txt"] = Encoding.UTF8.GetBytes("not authenticated by manifest");
        else
        {
            var manifest = JsonNode.Parse(files["manifest.json"])!.AsObject();
            if (damage == "hash") manifest["Files"]!.AsArray()[0]!["Sha256"] = new string('0', 64);
            else manifest["Producer"] = "OtherProject";
            files["manifest.json"] = JsonSerializer.SerializeToUtf8Bytes(manifest);
        }

        Assert.ThrowsExactly<IOException>(() => ExportPublisher.Publish(new ExportPlan(files, prior.Counts), output));
        foreach (var (relativePath, bytes) in prior.Files)
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(output, relativePath)), relativePath);
        Assert.IsFalse(File.Exists(Path.Combine(output, "unlisted.txt")));
        Assert.IsFalse(Directory.EnumerateDirectories(temporaryRoot!, "DBPublish.backup-*").Any(),
            "Integrity checks must finish before moving the previous export.");
    }

    [TestMethod]
    public void PublishedJson_ContainsNoAuthenticationOrConnectionConfigurationFields()
    {
        var plan = ExportPlanBuilder.Build(LinkedSnapshot());
        var forbidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Accounts", "DictLogin", "Password", "Md5Password", "LoginCode", "ConnectionString", "MySql", "CanEdit"
        };
        foreach (var (path, bytes) in plan.Files.Where(pair => !pair.Key.StartsWith("tag/", StringComparison.Ordinal)))
        {
            using var json = JsonDocument.Parse(bytes);
            Check(json.RootElement, path);
        }

        void Check(JsonElement element, string path)
        {
            if (element.ValueKind == JsonValueKind.Object)
                foreach (var property in element.EnumerateObject())
                {
                    Assert.IsFalse(forbidden.Contains(property.Name), $"{path} contains forbidden field {property.Name}.");
                    Check(property.Value, path + "." + property.Name);
                }
            else if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray()) Check(item, path);
        }
    }

    [TestMethod]
    [DataRow("original")]
    [DataRow("lowercase")]
    [DataRow("mixedcase")]
    public void SnapshotReader_AcceptsInnoDbTablesRegardlessOfMetadataNameCase(string casing)
    {
        var tables = SnapshotTables().Select((entry, index) =>
            (Table: casing == "lowercase" ? entry.Table.ToLowerInvariant()
                : casing == "mixedcase" ? new string(entry.Table.Select((character, i) =>
                    i % 2 == 0 ? char.ToLowerInvariant(character) : char.ToUpperInvariant(character)).ToArray())
                : entry.Table,
             Engine: (string?)(index % 2 == 0 ? "InnoDB" : "innodb")));
        MySqlExportReader.ValidateTableEngines(tables);
    }

    [TestMethod]
    [DataRow("MapMetadata")]
    [DataRow("Lines")]
    [DataRow("LineNodes")]
    [DataRow("Crosses")]
    [DataRow("LogicalNodes")]
    [DataRow("LogicalNodePositions")]
    public void SnapshotReader_RejectsAnyMissingRequiredTable(string missingTable)
    {
        var failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
            MySqlExportReader.ValidateTableEngines(SnapshotTables().Where(entry => entry.Table != missingTable)));
        StringAssert.Contains(failure.Message, missingTable);
    }

    [TestMethod]
    [DataRow("MyISAM")]
    [DataRow(null)]
    public void SnapshotReader_RejectsNonTransactionalOrUnknownTableEngine(string? engine)
    {
        var failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
            MySqlExportReader.ValidateTableEngines(SnapshotTables().Select(entry =>
                entry.Table == "Crosses" ? (entry.Table, engine) : entry)));
        StringAssert.Contains(failure.Message, "Crosses");
        StringAssert.Contains(failure.Message, "InnoDB");
    }

    [TestMethod]
    public void SnapshotReader_RejectsTableNamesThatDifferOnlyByCase()
    {
        var failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
            MySqlExportReader.ValidateTableEngines(SnapshotTables().Append(("lines", "InnoDB"))));
        StringAssert.Contains(failure.Message, "lines");
    }

    private static (string Table, string? Engine)[] SnapshotTables() =>
    [
        ("MapMetadata", "InnoDB"), ("Lines", "InnoDB"), ("LineNodes", "InnoDB"),
        ("Crosses", "InnoDB"), ("LogicalNodes", "InnoDB"), ("LogicalNodePositions", "InnoDB")
    ];

    private string OutputPath()
    {
        temporaryRoot ??= Path.Combine(Path.GetTempPath(), "ArgumentMapExportTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(temporaryRoot);
        return Path.Combine(temporaryRoot, "DBPublish");
    }

    private static ExportLine Road(string code, params int[] coordinates) =>
        new(code, "owner", false, 0, 1, new() { RoadName = code },
            Enumerable.Range(0, coordinates.Length / 2).Select(index =>
                new ExportLineNode(index, coordinates[index * 2], coordinates[index * 2 + 1], 0)).ToArray());

    private static ExportLogicalNode Node() => new(NodeA, "owner", 1, 10.5m, 10.5m, 8,
        new() { Value = "¬", LogicLanguage = "¬(?)", OperandKind = LogicalNodeOperandRules.Custom });

    private static ExportPosition Position(string road, int order, decimal percent, decimal x, decimal y) =>
        new(NodeA, road, order, percent, x, y, 1, 1);

    private static ExportCross Cross() => new(RoadB, RoadA, 10, 10, 0, 0, .5m, .5m, 1, 1, CrossState.Road1ToRoad2, 1, 0);

    // Field names and CLR types copied from the old ServerInfoModel.OssModel.DictCross contract.
    private sealed class LegacyDictCross
    {
        public LegacyDictCross() { }
        public string RoadCode1 { get; set; } = "";
        public string RoadCode2 { get; set; } = "";
        public double BDLongitude { get; set; }
        public double BDLatitude { get; set; }
        public int IsChanged { get; set; }
        public int CrossState { get; set; }
        public int RoadOrder1 { get; set; }
        public int RoadOrder2 { get; set; }
        public double Percent1 { get; set; }
        public double Percent2 { get; set; }
    }

    private static ExportSnapshot CrossingSnapshot() =>
        Snapshot([Road(RoadA, 0, 10, 20, 10), Road(RoadB, 10, 0, 10, 20)], crosses: [Cross()]);

    private static ExportSnapshot LinkedSnapshot() =>
        Snapshot([Road(RoadA, 0, 10, 30, 10)], [Node()], positions: [Position(RoadA, 0, .35m, 10.5m, 10)]);

    private static ExportSnapshot Snapshot(ExportLine[] lines, ExportLogicalNode[]? logicalNodes = null,
        ExportCross[]? crosses = null, ExportPosition[]? positions = null) =>
        new(MySqlLineRepository.CurrentSchemaVersion, CapturedAt, lines, crosses ?? [], logicalNodes ?? [], positions ?? []);

    private static JsonDocument Json(ExportPlan plan, string relativePath) => JsonDocument.Parse(plan.Files[relativePath]);
    private static string Text(ExportPlan plan, string relativePath) => Encoding.UTF8.GetString(plan.Files[relativePath]);
}
