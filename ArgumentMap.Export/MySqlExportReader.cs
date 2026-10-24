using System.Data;
using System.Runtime.CompilerServices;
using ArgumentMap.Contracts;
using ArgumentMap.Storage;
using MySqlConnector;

[assembly: InternalsVisibleTo("ArgumentMap.Tests")]

namespace ArgumentMap.Export;

/// <summary>Reads map data without initializing or migrating the database.</summary>
public static class MySqlExportReader
{
    private static readonly string[] RequiredTables =
        ["MapMetadata", "Lines", "LineNodes", "Crosses", "LogicalNodes", "LogicalNodePositions"];

    public static ExportSnapshot Read(MySqlSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(settings.Database))
            throw new InvalidOperationException("导出配置必须指定数据库名称。");

        try
        {
            using var connection = new MySqlConnection(settings.ConnectionString());
            connection.Open();
            using var transaction = connection.BeginTransaction(IsolationLevel.RepeatableRead, isReadOnly: true);
            EnsureSnapshotTables(connection, transaction, settings.Database);

            var capturedAt = DateTimeOffset.UtcNow;
            int schemaVersion;
            using (var command = Command(connection, transaction, "SELECT SchemaVersion FROM MapMetadata WHERE Id=1"))
            {
                var value = command.ExecuteScalar();
                if (value is null or DBNull)
                    throw new InvalidOperationException("缺少 MapMetadata 的架构版本记录，无法导出。");
                schemaVersion = Convert.ToInt32(value);
                if (schemaVersion != MySqlLineRepository.CurrentSchemaVersion)
                    throw new InvalidOperationException($"数据库架构版本为 {schemaVersion}，导出工具要求 {MySqlLineRepository.CurrentSchemaVersion}。导出不会自动升级数据库。");
            }

            var lines = ReadLines(connection, transaction);
            ReadLineNodes(connection, transaction, lines);
            var crosses = ReadCrosses(connection, transaction, lines);
            var logicalNodes = ReadLogicalNodes(connection, transaction);
            var positions = ReadPositions(connection, transaction, lines, logicalNodes);

            // Data reads retain metadata locks until transaction end. Rechecking now also
            // rejects an engine change that occurred after the initial schema inspection.
            EnsureSnapshotTables(connection, transaction, settings.Database);
            var snapshot = new ExportSnapshot(schemaVersion, capturedAt,
                lines.Values.OrderBy(line => line.RoadCode, StringComparer.Ordinal).ToArray(),
                crosses, logicalNodes.Values.OrderBy(node => node.LogicPositionID, StringComparer.Ordinal).ToArray(), positions);
            transaction.Commit();
            return snapshot;
        }
        catch (MySqlException error)
        {
            // The CLI can safely print this message without printing connection details,
            // server responses, SQL parameters, or credentials from an inner exception.
            throw new InvalidOperationException($"读取数据库快照失败（MySQL 错误 {error.Number}）。请检查数据库连接、只读权限和表结构；数据库未被此导出工具修改。");
        }
    }

    private static void EnsureSnapshotTables(MySqlConnection connection, MySqlTransaction transaction, string database)
    {
        using var command = Command(connection, transaction,
            "SELECT TABLE_NAME,ENGINE FROM information_schema.TABLES WHERE TABLE_SCHEMA=@database " +
            "AND TABLE_NAME IN ('MapMetadata','Lines','LineNodes','Crosses','LogicalNodes','LogicalNodePositions')");
        command.Parameters.AddWithValue("@database", database);
        var tables = new List<(string Table, string? Engine)>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                tables.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));

        ValidateTableEngines(tables);
    }

    internal static void ValidateTableEngines(IEnumerable<(string Table, string? Engine)> tables)
    {
        // MySQL lower_case_table_names=1 stores metadata names in lowercase on
        // Windows. This comparison concerns table names only; map codes stay ordinal.
        var engines = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (table, engine) in tables)
            if (!engines.TryAdd(table, engine))
                throw new InvalidOperationException($"表名 {table} 存在大小写冲突，无法确定一致的导出来源。");

        foreach (var table in RequiredTables)
        {
            if (!engines.TryGetValue(table, out var engine))
                throw new InvalidOperationException($"缺少导出所需的表 {table}，或当前账号无权读取该表。");
            if (!string.Equals(engine, "InnoDB", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"表 {table} 必须使用 InnoDB 才能取得一致快照；已拒绝导出。");
        }
    }

    private static Dictionary<string, ExportLine> ReadLines(MySqlConnection connection, MySqlTransaction transaction)
    {
        var lines = new Dictionary<string, ExportLine>(StringComparer.Ordinal);
        using var command = Command(connection, transaction,
            "SELECT LineCode,Owner,IsLocked,IsChanged,Version,RoadName,RoadDetail,Speed,PassInDirection,PassInOpposeDirection FROM `Lines` ORDER BY LineCode");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var code = reader.GetString(0);
            lines.Add(code, new ExportLine(code, reader.GetString(1), reader.GetBoolean(2), reader.GetInt32(3), reader.GetInt64(4),
                new LineProperties
                {
                    RoadName = reader.GetString(5), RoadDetail = reader.GetString(6), Speed = reader.GetInt32(7),
                    PassInDirection = reader.GetInt16(8), PassInOpposeDirection = reader.GetInt16(9)
                }, []));
        }
        return lines;
    }

    private static void ReadLineNodes(MySqlConnection connection, MySqlTransaction transaction, Dictionary<string, ExportLine> lines)
    {
        var nodes = new Dictionary<string, List<ExportLineNode>>(StringComparer.Ordinal);
        using (var command = Command(connection, transaction, "SELECT LineCode,NodeOrder,X,Y,IsChanged FROM LineNodes ORDER BY LineCode,NodeOrder"))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                var code = reader.GetString(0);
                if (!lines.ContainsKey(code))
                    throw new InvalidOperationException($"LineNodes 引用了不存在的线路 {code}，无法导出。");
                if (!nodes.TryGetValue(code, out var list)) nodes.Add(code, list = []);
                list.Add(new ExportLineNode(reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4)));
            }
        foreach (var (code, list) in nodes) lines[code] = lines[code] with { Nodes = list.ToArray() };
    }

    private static ExportCross[] ReadCrosses(MySqlConnection connection, MySqlTransaction transaction, Dictionary<string, ExportLine> lines)
    {
        var crosses = new List<ExportCross>();
        using var command = Command(connection, transaction,
            "SELECT RoadCode1,RoadCode2,X,Y,RoadOrder1,RoadOrder2,Percent1,Percent2,RoadVersion1,RoadVersion2,CrossState,Version,IsChanged FROM Crosses ORDER BY RoadCode1,RoadCode2,X,Y");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var first = reader.GetString(0);
            var second = reader.GetString(1);
            if (!lines.ContainsKey(first) || !lines.ContainsKey(second))
                throw new InvalidOperationException($"Crosses 的 {first}/{second} 引用了不存在的线路，无法导出。");
            crosses.Add(new ExportCross(first, second, reader.GetInt32(2), reader.GetInt32(3),
                reader.GetInt32(4), reader.GetInt32(5), reader.GetDecimal(6), reader.GetDecimal(7),
                reader.GetInt64(8), reader.GetInt64(9), (CrossState)reader.GetInt32(10), reader.GetInt64(11), reader.GetInt32(12)));
        }
        return crosses.ToArray();
    }

    private static Dictionary<string, ExportLogicalNode> ReadLogicalNodes(MySqlConnection connection, MySqlTransaction transaction)
    {
        var nodes = new Dictionary<string, ExportLogicalNode>(StringComparer.Ordinal);
        using var command = Command(connection, transaction,
            "SELECT Code,Owner,Version,X,Y,SideLength,`Value`,Info,LogicLanguage,OperandKind FROM LogicalNodes ORDER BY Code");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var code = reader.GetString(0);
            nodes.Add(code, new ExportLogicalNode(code, reader.GetString(1), reader.GetInt64(2), reader.GetDecimal(3), reader.GetDecimal(4), reader.GetInt32(5),
                new LogicalNodeProperties
                {
                    Value = reader.GetString(6), Info = reader.GetString(7),
                    LogicLanguage = reader.GetString(8), OperandKind = reader.GetString(9)
                }));
        }
        return nodes;
    }

    private static ExportPosition[] ReadPositions(MySqlConnection connection, MySqlTransaction transaction,
        Dictionary<string, ExportLine> lines, Dictionary<string, ExportLogicalNode> logicalNodes)
    {
        var positions = new List<ExportPosition>();
        var lineNodeKeys = lines.Values.SelectMany(line => line.Nodes.Select(node => (line.RoadCode, node.Order))).ToHashSet();
        using var command = Command(connection, transaction,
            "SELECT LogicalNodeCode,RoadCode,RoadOrder,RoadPercent,X,Y,RoadVersion,IsChanged FROM LogicalNodePositions ORDER BY LogicalNodeCode,RoadCode,RoadOrder");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var nodeCode = reader.GetString(0);
            var roadCode = reader.GetString(1);
            var order = reader.GetInt32(2);
            if (!logicalNodes.ContainsKey(nodeCode))
                throw new InvalidOperationException($"LogicalNodePositions 引用了不存在的逻辑节点 {nodeCode}，无法导出。");
            if (!lines.ContainsKey(roadCode) || !lineNodeKeys.Contains((roadCode, order)))
                throw new InvalidOperationException($"LogicalNodePositions 的 {nodeCode} 引用了不存在的线路位置 {roadCode}/{order}，无法导出。");
            positions.Add(new ExportPosition(nodeCode, roadCode, order, reader.GetDecimal(3), reader.GetDecimal(4), reader.GetDecimal(5), reader.GetInt64(6), reader.GetInt32(7)));
        }
        return positions.ToArray();
    }

    private static MySqlCommand Command(MySqlConnection connection, MySqlTransaction transaction, string sql) =>
        new(sql, connection, transaction) { CommandTimeout = 60 };
}
