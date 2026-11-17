using MySqlConnector;

namespace ArgumentMap.Storage;

public sealed partial class MySqlLineRepository
{
    private const int LogicalNodeSetBracketsPending = 3801;

    private void UpgradeLogicalNodeSetBrackets(MySqlConnection connection)
    {
        using var version = connection.CreateCommand();
        version.CommandText = "SELECT SchemaVersion FROM MapMetadata WHERE Id=1";
        var current = Convert.ToInt32(version.ExecuteScalar());
        if (current is not (38 or 39 or LogicalNodeSetBracketsPending))
            throw new InvalidOperationException("LN8 集合括号架构版本不兼容。");

        using var check = connection.CreateCommand();
        check.CommandText = "SELECT c.CHECK_CLAUSE FROM information_schema.CHECK_CONSTRAINTS c JOIN information_schema.TABLE_CONSTRAINTS t ON t.CONSTRAINT_SCHEMA=c.CONSTRAINT_SCHEMA AND t.CONSTRAINT_NAME=c.CONSTRAINT_NAME WHERE t.CONSTRAINT_SCHEMA=@db AND t.TABLE_NAME='LogicalNodes' AND t.CONSTRAINT_NAME='CK_LN_RelationValue' AND t.CONSTRAINT_TYPE='CHECK' AND t.ENFORCED='YES'";
        check.Parameters.AddWithValue("@db", DatabaseName);
        var clause = check.ExecuteScalar() as string;
        if (clause is null || new[] { "3D", "E28692", "E28694", "E28A87", "E28A8B", "E28A86", "E28A8A", "C2AC" }.Any(hex => !clause.Contains(hex, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("缺少完整的 LN8 关系符号约束，数据库架构不完整。");
        if (current == 39)
        {
            if (new[] { "7B", "7D" }.Any(hex => !clause.Contains(hex, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("缺少 LN8 集合括号约束，数据库架构不完整。");
            return;
        }

        // The caller holds the schema lease. Back up before the closed marker;
        // atomic DDL changes only the whitelist, preserving map rows and undo history.
        BackupLogicalNodeMigration(connection);
        MigrationExecute(connection, "UPDATE MapMetadata SET SchemaVersion=3801 WHERE Id=1 AND SchemaVersion=38");
        MigrationExecute(connection, "ALTER TABLE LogicalNodes DROP CHECK CK_LN_RelationValue, ADD CONSTRAINT CK_LN_RelationValue CHECK (SideLength<>8 OR CONVERT(`Value` USING binary) IN (X'3D',X'E28692',X'E28694',X'E28A87',X'E28A8B',X'E28A86',X'E28A8A',X'C2AC',X'7B',X'7D'))");
        MigrationExecute(connection, "UPDATE MapMetadata SET SchemaVersion=39 WHERE Id=1 AND SchemaVersion=3801");
    }
}
