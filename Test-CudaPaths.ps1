[CmdletBinding()]
param(
    [ValidateSet('All', 'Unit', 'Integration', 'Cuda', 'Export')]
    [string]$Suite = 'All'
)

# 测试只使用临时地图和内存图，不连接真实数据库，也不改 E:\DB\DBPublish。
$ErrorActionPreference = 'Stop'
$taskProject = Join-Path $PSScriptRoot 'ArgumentMap.Tests\ArgumentMap.Tests.csproj'
$taskBuild = Join-Path $PSScriptRoot '.artifacts\cuda-path-tests\build'
$taskReports = Join-Path $PSScriptRoot '.artifacts\test-results\cuda-paths'
$taskRunId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$taskRunDirectory = Join-Path $taskReports $taskRunId
$taskResults = @()
$taskNativeHash = $null
$taskFailure = $null
$taskExitCode = 0
$taskSuites = if ($Suite -eq 'All') { @('Unit', 'Integration', 'Cuda', 'Export') } else { @($Suite) }
$taskFilters = @{
    Unit = 'TestCategory=CudaPath&TestCategory=Unit&TestCategory!=Cuda'
    Integration = 'TestCategory=CudaPath&TestCategory=Integration&TestCategory!=Cuda'
    Cuda = 'TestCategory=CudaPath&TestCategory=Cuda'
    Export = 'FullyQualifiedName~MapExportTests'
}
New-Item -ItemType Directory -Path $taskRunDirectory -Force | Out-Null

try {
    if ($taskSuites -contains 'Cuda') {
        Write-Host '构建真实 CUDA 后端，GPU 测试不会降级为 CPU 或自动跳过。' -ForegroundColor Cyan
        $taskNative = Join-Path $PSScriptRoot 'ArgumentMap.CudaObj\Build-Cuda.ps1'
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $taskNative
        if ($LASTEXITCODE -ne 0) { throw "CUDA 编译失败，退出码 $LASTEXITCODE。" }
    }

    Write-Host '编译测试工程...' -ForegroundColor Cyan
    & dotnet build $taskProject -c Release --nologo "-p:OutputPath=$taskBuild/"
    if ($LASTEXITCODE -ne 0) { throw "测试工程编译失败，退出码 $LASTEXITCODE。" }
    if ($taskSuites -contains 'Cuda') {
        $taskSourceDll = Join-Path $PSScriptRoot 'ArgumentMap.CudaObj\native\bin\ArgumentMapPathCore.dll'
        $taskTestDll = Join-Path $taskBuild 'ArgumentMapPathCore.dll'
        $taskNativeHash = (Get-FileHash -LiteralPath $taskSourceDll -Algorithm SHA256).Hash
        if ((Get-FileHash -LiteralPath $taskTestDll -Algorithm SHA256).Hash -ne $taskNativeHash) {
            throw '测试输出中的 CUDA DLL 与本次构建产物不一致，已停止验证。'
        }
    }

    foreach ($taskSuite in $taskSuites) {
        Write-Host ("运行 {0} 测试..." -f $taskSuite) -ForegroundColor Cyan
        $taskFileName = $taskSuite.ToLowerInvariant() + '.trx'
        & dotnet test $taskProject -c Release --no-build --no-restore --nologo `
            "-p:OutputPath=$taskBuild/" --filter $taskFilters[$taskSuite] `
            --results-directory $taskRunDirectory --logger "trx;LogFileName=$taskFileName"
        $taskProcessExit = $LASTEXITCODE
        $taskTrx = Join-Path $taskRunDirectory $taskFileName
        if (-not (Test-Path -LiteralPath $taskTrx)) { throw "$taskSuite 没有生成测试报告，退出码 $taskProcessExit。" }
        [xml]$taskXml = [IO.File]::ReadAllText($taskTrx)
        $taskCounters = $taskXml.SelectSingleNode("/*[local-name()='TestRun']/*[local-name()='ResultSummary']/*[local-name()='Counters']")
        if ($null -eq $taskCounters) { throw "$taskSuite 的测试报告缺少计数。" }
        $taskTotal = [int]$taskCounters.total
        $taskPassed = [int]$taskCounters.passed
        $taskFailed = [int]$taskCounters.failed
        $taskSkipped = $taskTotal - [int]$taskCounters.executed
        $taskResults += [pscustomobject]@{
            Suite = $taskSuite; Total = $taskTotal; Passed = $taskPassed
            Failed = $taskFailed; Skipped = $taskSkipped; ExitCode = $taskProcessExit; Report = $taskTrx
        }
        # 空筛选或跳过 GPU 不能伪装成验证成功。
        if ($taskProcessExit -ne 0 -or $taskTotal -eq 0 -or $taskPassed -ne $taskTotal -or $taskSkipped -ne 0) {
            $taskExitCode = 1
        }
    }
}
catch {
    $taskFailure = $_.Exception.Message
    $taskExitCode = 1
    Write-Host $taskFailure -ForegroundColor Red
}

$taskSummary = [pscustomobject]@{
    CreatedAtUtc = [DateTime]::UtcNow.ToString('o')
    RequestedSuite = $Suite
    Success = ($taskExitCode -eq 0)
    Results = @($taskResults)
    Error = $taskFailure
    NativeDllSha256 = $taskNativeHash
    Directory = $taskRunDirectory
}
$taskJson = ConvertTo-Json -InputObject $taskSummary -Depth 5
$taskUtf8 = [Text.UTF8Encoding]::new($true)
[IO.File]::WriteAllText((Join-Path $taskRunDirectory 'summary.json'), $taskJson, $taskUtf8)
[IO.File]::WriteAllText((Join-Path $taskReports 'latest-summary.json'), $taskJson, $taskUtf8)
$taskLines = @('ArgumentMap.CudaObj 测试结果', "Suite: $Suite", "Success: $($taskSummary.Success)")
foreach ($taskResult in $taskResults) {
    $taskLines += ('{0}: 总计 {1}，通过 {2}，失败 {3}，跳过 {4}' -f $taskResult.Suite, $taskResult.Total, $taskResult.Passed, $taskResult.Failed, $taskResult.Skipped)
}
if ($taskFailure) { $taskLines += $taskFailure }
$taskLines += "报告目录: $taskRunDirectory"
[IO.File]::WriteAllLines((Join-Path $taskRunDirectory 'summary.txt'), $taskLines, $taskUtf8)
[IO.File]::WriteAllLines((Join-Path $taskReports 'latest-summary.txt'), $taskLines, $taskUtf8)
$taskLines | ForEach-Object { Write-Host $_ }
exit $taskExitCode
