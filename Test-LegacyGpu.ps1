[CmdletBinding()]
param(
    [string]$LegacyRoot = 'E:\project\CudaObj\CudaObj-01\CudaObj-01',
    [switch]$Sanitizers
)

# Isolated test executable: original MCal source + new source + fixtures.
# No old DLL is loaded, no database/map data is read, production output is untouched.
$ErrorActionPreference = 'Stop'
$auditDirectory = Join-Path $PSScriptRoot ('.artifacts\gpu-algorithm-audit\' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ'))
New-Item -ItemType Directory -Path $auditDirectory -Force | Out-Null
$legacySource = Join-Path $LegacyRoot 'CudaRun\PathCore\MCal.cu'
$legacyInclude = Join-Path $LegacyRoot 'CudaRun\PathCore'
$newSource = Join-Path $PSScriptRoot 'ArgumentMap.CudaObj\native\ArgumentMapPathCore.cu'
$testSource = Join-Path $PSScriptRoot 'ArgumentMap.CudaObj\native\tests\PathGpuAudit.cu'
$auditExe = Join-Path $auditDirectory 'PathGpuAudit.exe'
$nvcc = Join-Path $env:CUDA_PATH 'bin\nvcc.exe'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vsPath = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$vsCommand = Join-Path ([string]$vsPath).Trim() 'Common7\Tools\VsDevCmd.bat'
if ($vsCommand -match '["%\r\n]') { throw 'Unsupported VS path.' }

function Quote-AuditArgument([string]$Value) {
    return '"' + [regex]::Replace([regex]::Replace($Value, '(\\*)"', '$1$1\"'), '(\\+)$', '$1$1') + '"'
}
function Invoke-AuditProcess([Diagnostics.ProcessStartInfo]$Info, [string]$Name, [int]$Seconds = 120) {
    $Info.UseShellExecute = $false
    $Info.CreateNoWindow = $true
    $Info.RedirectStandardOutput = $true
    $Info.RedirectStandardError = $true
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $Info
    try {
        if (-not $process.Start()) { throw "Could not start $Name" }
        $output = $process.StandardOutput.ReadToEndAsync()
        $errorText = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($Seconds * 1000)) {
            $process.Kill()
            $process.WaitForExit()
            throw "$Name timed out after $Seconds seconds."
        }
        $result = $output.GetAwaiter().GetResult() + $errorText.GetAwaiter().GetResult()
        if ($Name -ne 'compiler-environment') {
            [IO.File]::WriteAllText((Join-Path $auditDirectory ($Name + '.txt')), $result)
        }
        if ($Name -eq 'compiler-environment' -and $process.ExitCode -ne 0) { throw 'Could not obtain compiler environment.' }
        if ($process.ExitCode -ne 0) { throw "$Name failed ($($process.ExitCode)): $result" }
        return $result
    }
    finally { $process.Dispose() }
}

$envInfo = [Diagnostics.ProcessStartInfo]::new($env:ComSpec)
$envInfo.Arguments = '/d /u /s /c ""' + $vsCommand + '" -no_logo -arch=x64 -host_arch=x64 >nul && set"'
$envInfo.StandardOutputEncoding = [Text.Encoding]::Unicode
$envInfo.StandardErrorEncoding = [Text.Encoding]::Unicode
$developerEnvironment = Invoke-AuditProcess $envInfo 'compiler-environment'
# Environment output stays in memory and is never printed or retained in reports.
$compilerInfo = [Diagnostics.ProcessStartInfo]::new($nvcc)
$compilerInfo.WorkingDirectory = $auditDirectory
$compilerArguments = @('--std=c++17', '-O2', '-lineinfo', '--cudart=static', '-Xcompiler=/MT,/EHsc',
    '-gencode', 'arch=compute_86,code=sm_86', '-I', $legacyInclude,
    '-o', $auditExe, $testSource, $newSource, $legacySource)
$compilerInfo.Arguments = ($compilerArguments | ForEach-Object { Quote-AuditArgument $_ }) -join ' '
foreach ($line in ($developerEnvironment -split '\r?\n')) {
    if ($line -match '^([^=]+)=(.*)$') { $compilerInfo.EnvironmentVariables[$Matches[1]] = $Matches[2] }
}
Write-Host 'Compiling original and new CUDA sources into isolated audit executable...'
Invoke-AuditProcess $compilerInfo 'compile' | Write-Host
@($legacySource, (Join-Path $legacyInclude 'MCal.cuh'), (Join-Path $LegacyRoot 'MainApp\PathCal.cs'), $newSource, $testSource) |
    ForEach-Object { Get-FileHash -LiteralPath $_ -Algorithm SHA256 | Select-Object Path, Hash } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $auditDirectory 'source-hashes.json') -Encoding UTF8

foreach ($mode in @('compare', 'new')) {
    $run = [Diagnostics.ProcessStartInfo]::new($auditExe, "--$mode")
    Invoke-AuditProcess $run $mode | Write-Host
}
if ($Sanitizers) {
    $sanitizer = Join-Path $env:CUDA_PATH 'compute-sanitizer\compute-sanitizer.exe'
    foreach ($tool in @('memcheck', 'racecheck', 'synccheck', 'initcheck')) {
        Write-Host "Checking new propagation kernel: $tool"
        $run = [Diagnostics.ProcessStartInfo]::new($sanitizer)
        $argsList = @('--tool', $tool, '--error-exitcode', '99')
        if ($tool -eq 'memcheck') { $argsList += @('--leak-check', 'full') }
        $argsList += @($auditExe, '--new')
        $run.Arguments = ($argsList | ForEach-Object { Quote-AuditArgument $_ }) -join ' '
        Invoke-AuditProcess $run $tool 300 | Write-Host
    }
}
Write-Host "Audit passed. Reports: $auditDirectory"
