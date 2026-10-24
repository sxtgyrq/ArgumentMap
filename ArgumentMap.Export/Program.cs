using ArgumentMap.Storage;

namespace ArgumentMap.Export;

public static class ExportProgram
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        string? settingsPath = null;
        var output = @"E:\DB\DBPublish";
        var checkOnly = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--settings" when i + 1 < args.Length: settingsPath = args[++i]; break;
                case "--output" when i + 1 < args.Length: output = args[++i]; break;
                case "--check": checkOnly = true; break;
                case "--help":
                    Console.WriteLine("ArgumentMap.Export [--settings PATH] [--output DIRECTORY] [--check]");
                    Console.WriteLine("读取数据库的一致快照，校验全部 LN/线路/Cross，输出地图文件。--check 只检查，不生成文件。");
                    return 0;
                default:
                    Console.Error.WriteLine("参数无效；使用 --help 查看用法。");
                    return 1;
            }
        }

        try
        {
            var snapshot = MySqlExportReader.Read(MySqlSettings.Load(settingsPath));
            Console.WriteLine($"已读取：{snapshot.Lines.Length} 条线路，{snapshot.Crosses.Length} 个 Cross，{snapshot.LogicalNodes.Length} 个 LN，{snapshot.Positions.Length} 条 LN 关联。");
            var plan = ExportPlanBuilder.Build(snapshot);
            if (checkOnly)
            {
                Console.WriteLine($"检查通过：可导出 {plan.Counts.Roads} 个路段、{plan.Counts.Positions} 个 fp 文件。未写入导出目录。");
                return 0;
            }
            var result = ExportPublisher.Publish(plan, output);
            Console.WriteLine($"导出完成：{result.OutputDirectory}");
            Console.WriteLine($"路段 {plan.Counts.Roads}，索引 {plan.Counts.Roads}，LN 关联 {plan.Counts.Positions}，总文件 {result.FileCount}。");
            if (result.BackupDirectory is not null) Console.WriteLine($"上次导出保留在：{result.BackupDirectory}");
            Console.WriteLine("数据库未修改。manifest.json 包含导出时间、数量及各文件 SHA-256。");
            return 0;
        }
        catch (ExportValidationException error)
        {
            Console.Error.WriteLine(error.Message);
            foreach (var issue in error.Issues) Console.Error.WriteLine("- " + issue);
            Console.Error.WriteLine("没有发布新文件，已有导出保持原样。修正地图后重新执行导出命令。");
            return 2;
        }
        catch (Exception error)
        {
            // Avoid connection strings, account details and stack traces in a user-facing failure report.
            Console.Error.WriteLine(error is MySqlConnector.MySqlException
                ? "数据库读取失败，请检查 Server 的本机数据库配置、服务状态和读取权限。"
                : error.Message);
            return 1;
        }
    }
}
