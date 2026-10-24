param(
    [string]$InputPath = 'E:\DB\DBPublish',
    [string]$OutputPath = '',
    [ValidateSet('cuda', 'cpu')][string]$Backend = 'cuda',
    [switch]$CheckOnly,
    [switch]$Verify,
    [ValidateRange(1, 2147483647)][int]$BatchSize = 40
)

# 从当前脚本定位项目，不依赖启动控制台时所在的目录。
$ErrorActionPreference = 'Stop'
$taskProject = Join-Path $PSScriptRoot 'ArgumentMap.CudaObj\ArgumentMap.CudaObj.csproj'
$taskBin = Join-Path $PSScriptRoot 'ArgumentMap.CudaObj\bin\Release\net8.0'
$taskDll = Join-Path $taskBin 'ArgumentMap.CudaObj.dll'
if ([string]::IsNullOrWhiteSpace($OutputPath)) { $OutputPath = $InputPath }

try {
    Write-Host '编译路径计算控制台...' -ForegroundColor Cyan
    & dotnet build $taskProject -c Release --nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    # 连通性未通过时立即返回，不编译/启动 GPU 运算，也不覆盖旧结果。
    Write-Host '先检查地图快照和连通性...' -ForegroundColor Cyan
    & dotnet $taskDll --input $InputPath --output $OutputPath --check
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    if ($CheckOnly) { exit 0 }

    if (-not $PSBoundParameters.ContainsKey('BatchSize')) {
        $batchInput = Read-Host '输入并行计算的数量（每批起点数，回车默认 40）'
        $parsedBatchSize = 0
        if (-not [int]::TryParse($batchInput, [ref]$parsedBatchSize)) { $BatchSize = 40 }
        elseif ($parsedBatchSize -le 0) { $BatchSize = 10 }
        else { $BatchSize = $parsedBatchSize }
    }

    if ($Backend -eq 'cuda') {
        Write-Host '准备 CUDA 计算模块...' -ForegroundColor Cyan
        $taskNativeScript = Join-Path $PSScriptRoot 'ArgumentMap.CudaObj\Build-Cuda.ps1'
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $taskNativeScript -OutputDirectory $taskBin
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    $taskArguments = @($taskDll, '--input', $InputPath, '--output', $OutputPath, '--backend', $Backend, '--batch-size', [string]$BatchSize)
    if ($Verify) { $taskArguments += '--verify' }
    & dotnet @taskArguments
    exit $LASTEXITCODE
}
catch {
    Write-Host ('路径计算未完成：' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
