namespace ArgumentMap.CudaObj;

public static class PathProgram
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        var input = @"E:\DB\DBPublish";
        string? output = null;
        var backend = "cuda";
        var checkOnly = false;
        var verify = false;
        int? batchSize = null;
        var promptBatchSize = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--input" when i + 1 < args.Length: input = args[++i]; break;
                case "--output" when i + 1 < args.Length: output = args[++i]; break;
                case "--backend" when i + 1 < args.Length: backend = args[++i].ToLowerInvariant(); break;
                case "--check": checkOnly = true; break;
                case "--verify": verify = true; break;
                case "--batch-size" when i + 1 < args.Length:
                    if (!int.TryParse(args[++i], out var size) || size <= 0)
                    { Console.Error.WriteLine("--batch-size 必须是正整数。"); return 1; }
                    batchSize = size; break;
                case "--prompt-batch-size": promptBatchSize = true; break;
                case "--help":
                    Console.WriteLine("ArgumentMap.CudaObj [--input DBPublish] [--output DIRECTORY] [--backend cuda|cpu] [--check] [--verify] [--batch-size N] [--prompt-batch-size]");
                    Console.WriteLine("先校验地图快照，按旧版搜索规则检查具体 LN 关联位置往返、线路起点到参照位置的可达性，并核对实际路径图；全部通过后计算最小总耗时路径并发布 fpOrder.json、resultommm22x.txt。");
                    Console.WriteLine("默认读取 E:\\DB\\DBPublish，结果写回同一目录。--check 只检查；--verify 用 CPU 逐行核对 CUDA 结果。");
                    Console.WriteLine("检查通过后询问每批并行计算的起点数量，默认 40；--batch-size 可直接指定。非交互输入默认 40，--prompt-batch-size 可强制从标准输入读取。");
                    return 0;
                default: Console.Error.WriteLine("参数无效，使用 --help 查看用法。"); return 1;
            }
        }
        if (backend is not ("cuda" or "cpu")) { Console.Error.WriteLine("backend 必须是 cuda 或 cpu。"); return 1; }
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            var result = PathCalculation.Run(input, output ?? input,
                () => backend == "cuda" ? new CudaPathSolver() : new CpuPathSolver(),
                checkOnly, verify, Console.WriteLine, cancellation.Token,
                batchSize: batchSize ?? BatchSizeInput.Default,
                selectBatchSize: batchSize.HasValue || (!promptBatchSize && Console.IsInputRedirected) ? null : count =>
                {
                    Console.Write($"输入并行计算的数量（每批起点数，共 {count} 个，回车默认 40）：");
                    return BatchSizeInput.ParseLegacyInput(Console.ReadLine());
                });
            if (result.CheckOnly) Console.WriteLine("检查完成，尚未计算或写出路径文件。");
            else
            {
                Console.WriteLine($"计算完成：{result.OutputDirectory}");
                Console.WriteLine($"{result.FpCount} 行 × {result.NodeCount} 个节点；后端：{result.Backend}。");
                Console.WriteLine("生成 fpOrder.json、resultommm22x.txt、path-index.json、path-manifest.json。");
                if (result.BackupDirectory is not null) Console.WriteLine($"旧结果备份：{result.BackupDirectory}");
            }
            return 0;
        }
        catch (CrossStartPreflightException error)
        {
            Console.Error.WriteLine(error.Message);
            foreach (var issue in error.Issues) Console.Error.WriteLine("- " + issue);
            Console.Error.WriteLine("请调整上述入口线路的起点（例如向外延伸一小截），使入口不再为第 0 段、percent = 0；出口位于起点无需调整。完成 K/J 后重新导出地图再计算。旧路径结果未更新。");
            return 2;
        }
        catch (PathGraphConnectivityException error)
        {
            Console.Error.WriteLine(error.Message);
            foreach (var issue in error.Report.Issues) Console.Error.WriteLine("- " + issue.Message);
            Console.Error.WriteLine("请核对上述具体关联位置和通行方向；同一 LN 的其他位置不能代替目标。旧路径结果未更新。");
            return 2;
        }
        catch (ConnectivityException error)
        {
            Console.Error.WriteLine(error.Message);
            Console.Error.WriteLine($"连通性检查发现 {error.Report.Issues.Length} 项不可达关系（按具体 LN 关联位置检查往返；线路起点只检查到参照关联位置）：");
            foreach (var issue in error.Report.Issues) Console.Error.WriteLine("- " + issue.Message);
            Console.Error.WriteLine("请检查线路通行方向、Cross 状态和 LN 关联；修正后重新导出地图再计算。旧路径结果未更新。");
            return 2;
        }
        catch (MapValidationException error)
        {
            Console.Error.WriteLine(error.Message);
            foreach (var issue in error.Issues) Console.Error.WriteLine("- " + issue);
            return 2;
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("计算已取消，未发布新路径文件。"); return 130; }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
        finally { Console.CancelKeyPress -= cancelHandler; }
    }
}
