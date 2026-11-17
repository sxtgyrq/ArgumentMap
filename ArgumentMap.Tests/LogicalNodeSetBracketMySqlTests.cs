using System.Net.Http;
using ArgumentMap.Business;
using ArgumentMap.Client;
using ArgumentMap.Contracts;
using ArgumentMap.Server;
using ArgumentMap.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MySqlConnector;
using static ArgumentMap.Tests.LogicalNodeMySqlTests;

namespace ArgumentMap.Tests;

[TestClass, TestCategory("MySql")]
public sealed class LogicalNodeSetBracketMySqlTests
{
    private const string Version38Check = "ALTER TABLE LogicalNodes DROP CHECK CK_LN_RelationValue, ADD CONSTRAINT CK_LN_RelationValue CHECK (SideLength<>8 OR CONVERT(`Value` USING binary) IN (X'3D',X'E28692',X'E28694',X'E28A87',X'E28A8B',X'E28A86',X'E28A8A',X'C2AC'))";

    private static int Version(MySqlSettings settings)
    {
        using var connection = new MySqlConnection(settings.ConnectionString());connection.Open();
        using var command = connection.CreateCommand();command.CommandText = "SELECT SchemaVersion FROM MapMetadata WHERE Id=1";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    [TestMethod, DataRow("normal"), DataRow("pending"), DataRow("publish")]
    public Task Upgrade38PreservesMapAndUndo_AndResumesClosedMigration(string phase) => Isolated(settings =>
    {
        var repository = new MySqlLineRepository(settings);
        Add(repository, 20, 50, 500, 50);
        var node = LogicalNodeRelationTests.Add(repository, 100.5m, 50.5m, "¬");
        var edited = MapUndoTests.Edit(repository, r => new LogicalNodeService(r).Update(new(node.Code, "owner", node.Version, "⊊", "saved", LogicLanguage: "ignored")));
        Assert.IsTrue(edited.Success, edited.Message);
        var before = Snapshot(repository);
        Sql(settings, Version38Check + "; UPDATE MapMetadata SET SchemaVersion=38 WHERE Id=1");
        if (phase == "pending") Sql(settings, "UPDATE MapMetadata SET SchemaVersion=3801 WHERE Id=1");
        if (phase == "publish")
        {
            Sql(settings, "CREATE TRIGGER FailBrackets BEFORE UPDATE ON MapMetadata FOR EACH ROW BEGIN IF NEW.SchemaVersion=39 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Injected publication failure'; END IF; END");
            try
            {
                Assert.ThrowsExactly<MySqlException>(() => new MySqlLineRepository(settings));
                Assert.AreEqual(3801, Version(settings));
                Assert.ThrowsExactly<InvalidOperationException>(() => repository.Transaction(_ => true));
            }
            finally { Sql(settings, "DROP TRIGGER FailBrackets"); }
        }
        repository = new MySqlLineRepository(settings);
        Assert.AreEqual(39, Version(settings));
        Assert.AreEqual(before, Snapshot(repository));
        Assert.AreEqual(before, Snapshot(new MySqlLineRepository(settings)));
        Assert.IsTrue(new MapUndoService(repository).Undo("owner").Success);
        Assert.AreEqual("¬(?)", new LogicalNodeService(repository).GetAll().Data!.Single().Properties.LogicLanguage);
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task HttpRoundTripSqlConstraintsAndDerivedTableRecoveryPreserveBrackets() => Isolated(async settings =>
    {
        var repository = new MySqlLineRepository(settings);
        Add(repository, 20, 50, 500, 50);
        await using (var server = await LocalLineServer.StartAsync(repository: repository))
        {
            using var http = new HttpClient { BaseAddress = server.BaseAddress };
            var client = await TestLogin.ClientAsync(http, server, "owner");
            foreach (var (symbol, x) in new[] { ("{", 100.5m), ("}", 140.5m) })
            {
                var created = await client.CreateLogicalNodeAsync(x, 50.5m, 8, new() { Value = symbol });
                Assert.IsTrue(created.Success, created.Message);
                var node = created.Data!;
                Assert.AreEqual(symbol, node.Properties.LogicLanguage);
                var copy = WpfArgumentMap.LogicalNodeClipboard.Decode(WpfArgumentMap.LogicalNodeClipboard.Encode(8, node.Properties));
                Assert.IsNotNull(copy);Assert.AreEqual(node.Properties, copy.Properties);
                var updated = await client.UpdateLogicalNodeAsync(node.Code, node.Version, symbol, "集合括号", logicLanguage: "ignored");
                Assert.IsTrue(updated.Success, updated.Message);
                foreach (var invalid in new[] { "{BTC}", "{}", "｛", "｝", " {", "} " })
                    Assert.AreEqual(3819, Assert.ThrowsExactly<MySqlException>(() => Sql(settings, $"UPDATE LogicalNodes SET `Value`='{invalid}',LogicLanguage='{invalid}' WHERE Code='{node.Code}'")).Number);
                Assert.AreEqual(3819, Assert.ThrowsExactly<MySqlException>(() => Sql(settings, $"UPDATE LogicalNodes SET LogicLanguage='wrong' WHERE Code='{node.Code}'")).Number);
            }
        }
        var before = Snapshot(repository);
        Assert.AreEqual(before, Snapshot(new MySqlLineRepository(settings)));
        // This recovery replays historical migrations; they must not narrow the whitelist.
        Sql(settings, "DROP TABLE LogicalNodePositions");
        repository = new MySqlLineRepository(settings);
        CollectionAssert.AreEquivalent(new[] { "{", "}" }, new LogicalNodeService(repository).GetAll().Data!.Select(n => n.Properties.Value).ToArray());
        Assert.AreEqual(39, Version(settings));
    });

    [TestMethod]
    public Task CurrentSchemaWithMissingBracketConstraintFailsBeforeRecovery() => Isolated(settings =>
    {
        _ = new MySqlLineRepository(settings);
        Sql(settings, Version38Check + "; DROP TABLE LogicalNodePositions");
        Assert.ThrowsExactly<InvalidOperationException>(() => new MySqlLineRepository(settings));
        Assert.AreEqual(39, Version(settings));
        return Task.CompletedTask;
    });
}
