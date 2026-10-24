# 作用：读取本机数据库配置，编译导出工具，再检查或导出地图；实际数据库读取和 JSON 写盘由 C# 工具完成。
# 控制台入口：双击同目录的 Export.cmd，或 E:\publish\ArgumentMap\Export-Map.cmd。
# 两个 .cmd 都会显示控制台，并在执行结束后等待按键；从已有 PowerShell 执行本脚本则使用当前控制台。
# 编码：本文件保存为 UTF-8 BOM，使 Windows PowerShell 5.1 能正确读取中文注释和提示。

param( # 定义调用脚本时可以传入的三个参数；参数必须放在脚本执行语句之前。
    [string]$SettingsPath = $env:ARGUMENTMAP_MYSQL_CONFIG, # 数据库配置路径；未显式传入时，先采用环境变量中的路径。
    [string]$OutputPath = 'E:\DB\DBPublish', # 导出目录；默认沿用旧项目的目录结构，可用 -OutputPath 修改。
    [switch]$CheckOnly # 开关参数：传入 -CheckOnly 时仅检查地图，不生成正式导出文件。
) # 参数定义结束。

$ErrorActionPreference = 'Stop' # 将 PowerShell 的非终止错误提升为可由 catch 捕获的终止错误；原生程序退出码另行检查。
$exportExitCode = 1 # 默认退出码设为失败；只有实际执行结果返回后，才更新为 0、1 或 2。

try { # 统一处理配置缺失、命令不存在、编译失败等启动问题，并在控制台提示。
    Write-Host '' # 空一行，让本次任务的输出与之前的命令分开。
    Write-Host 'Argument Map - 地图导出控制台' -ForegroundColor Cyan # 显示本次操作的标题。
    Write-Host '[1/3] 检查数据库配置路径' -ForegroundColor Cyan # 显示第一步：找到私密配置文件。

    if (-not $SettingsPath) { # 只有参数和环境变量都没有提供路径时，才尝试默认位置。
        $publishedSettings = 'E:\publish\ArgumentMap\server-db.json' # 本机发布目录中现有的 Server 数据库配置。
        if (Test-Path -LiteralPath $publishedSettings -PathType Leaf) { # 使用字面路径检查文件存在，避免把路径里的方括号等当作通配符。
            $SettingsPath = $publishedSettings # 优先使用发布目录中的配置。
        } else { # 发布目录没有配置时，回退到源码目录的本机配置。
            $SettingsPath = Join-Path $PSScriptRoot 'ArgumentMap.Server\appsettings.Local.json' # 按脚本所在目录拼接路径，不依赖当前终端位置。
        } # 默认配置位置选择结束。
    } # 配置路径回退逻辑结束；显式指定但不存在的文件不会被静默替换。

    if (-not (Test-Path -LiteralPath $SettingsPath -PathType Leaf)) { # 检查最终选中的配置确实是一个存在的文件。
        throw '找不到数据库配置文件，请用 -SettingsPath 指定 Server 的私密配置文件。' # 配置缺失时停止，避免连接错误数据库。
    } # 配置文件存在性检查结束。
    $SettingsPath = (Resolve-Path -LiteralPath $SettingsPath).Path # 将配置文件路径转换为已确认存在的绝对路径。
    Write-Host ("配置文件：{0}" -f $SettingsPath) # 只显示文件路径，不打印数据库账号、密码或配置内容。
    Write-Host ("输出目录：{0}" -f $OutputPath) # 显示本次计划写入的目录；此时还没有创建导出文件。
    if ($CheckOnly) { # 根据参数显示当前模式，避免把“检查通过”误认为“已经导出”。
        Write-Host '运行模式：仅检查，不写入导出目录' -ForegroundColor Yellow # 检查模式会保留原来的导出结果。
    } else { # 没有 -CheckOnly 时进入正式导出模式。
        Write-Host '运行模式：检查通过后导出' # 所有地图检查通过后，C# 工具才会发布新文件。
    } # 模式提示结束。

    Write-Host '[2/3] 编译导出工具' -ForegroundColor Cyan # 显示第二步；dotnet 的编译日志会直接显示在当前控制台。
    $project = Join-Path $PSScriptRoot 'ArgumentMap.Export\ArgumentMap.Export.csproj' # 定位导出工具的 C# 项目文件。
    & dotnet build $project --configuration Release --nologo # 调用 .NET SDK 编译 Release 版本；& 是 PowerShell 的命令调用运算符。
    if ($LASTEXITCODE -ne 0) { # dotnet 是外部程序，需要检查其退出码；非零表示编译失败。
        throw '导出工具编译失败，请查看上面的编译错误。' # 编译失败就停止，不继续运行可能过期的导出程序。
    } # 编译结果检查结束。

    Write-Host '[3/3] 读取地图并执行检查/导出' -ForegroundColor Cyan # 显示第三步；地图问题、文件数量和结果会实时出现在控制台。
    $exportDll = Join-Path $PSScriptRoot 'ArgumentMap.Export\bin\Release\net8.0\ArgumentMap.Export.dll' # 定位刚刚编译出的导出程序。
    $exportArguments = @($exportDll, '--settings', $SettingsPath, '--output', $OutputPath) # 用参数数组传值，正确处理路径中的空格和中文。
    if ($CheckOnly) { # 将 PowerShell 的检查开关翻译成 C# 程序识别的命令行参数。
        $exportArguments += '--check' # 告诉 C# 工具只检查数据，不发布文件。
    } # 命令行参数准备结束。
    & dotnet @exportArguments # 展开参数数组并运行工具；不隐藏窗口，也不把日志重定向到后台。
    $exportExitCode = $LASTEXITCODE # 立即保存退出码，避免后续命令覆盖：0 成功，1 执行失败，2 地图检查未通过。

    if ($exportExitCode -eq 0) { # 检查或导出已正常完成；具体是哪种模式由上面的参数决定。
        Write-Host '操作完成。' -ForegroundColor Green # 用绿色显示成功，详细数量由 C# 工具输出。
    } elseif ($exportExitCode -eq 2) { # 地图存在未连接 LN 或 K/J 等校验问题，属于有意阻止发布。
        Write-Host '导出已暂停，请处理上面列出的地图问题后重新运行。' -ForegroundColor Yellow # 提醒用户处理数据；不会自动修改数据库。
    } else { # 其余非零退出码表示工具运行失败。
        Write-Host '执行失败，请查看上面的错误信息。' -ForegroundColor Red # 保留原始退出码，方便调用方判断结果。
    } # 执行结果提示结束。
} catch { # 捕获 PowerShell 启动阶段异常；地图正常校验失败由上面的退出码 2 处理。
    Write-Host ("导出启动失败：{0}" -f $_.Exception.Message) -ForegroundColor Red # 显示异常说明，不主动输出配置内容。
    $exportExitCode = 1 # 配置、命令或编译异常统一返回失败退出码 1。
} # 异常处理结束。

Write-Host ("退出码：{0}（0=成功，1=执行失败，2=地图检查未通过）" -f $exportExitCode) # 给控制台留下明确的执行结果。
exit $exportExitCode # 将实际结果返回给 .cmd 或调用方；.cmd 随后等待按键，让控制台窗口保持可见。
