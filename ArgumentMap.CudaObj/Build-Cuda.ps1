# Windows PowerShell 5.1 and PowerShell 7 are both supported.
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$CudaPath,
    [string]$VisualStudioPath,
    [string]$ToolsetVersion,
    [string[]]$Architectures = @('75', '86')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot 'native\bin' }

function Find-Nvcc {
    if ($CudaPath) {
        $candidate = if ([IO.Path]::GetExtension($CudaPath) -eq '.exe') { $CudaPath } else { Join-Path $CudaPath 'bin\nvcc.exe' }
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return (Resolve-Path -LiteralPath $candidate).Path }
        throw "nvcc.exe was not found under -CudaPath '$CudaPath'."
    }

    $command = Get-Command nvcc.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { return $command.Path }
    $cudaDirectories = @()
    if ($env:CUDA_PATH) { $cudaDirectories += $env:CUDA_PATH }
    $cudaDirectories += @(Get-ChildItem Env: | Where-Object { $_.Name -like 'CUDA_PATH_V*' } | Sort-Object Name -Descending | ForEach-Object { $_.Value })
    $standardRoot = Join-Path $env:ProgramFiles 'NVIDIA GPU Computing Toolkit\CUDA'
    if (Test-Path -LiteralPath $standardRoot) {
        $cudaDirectories += @(Get-ChildItem -LiteralPath $standardRoot -Directory | Sort-Object Name -Descending | ForEach-Object { $_.FullName })
    }
    foreach ($directory in $cudaDirectories) {
        $candidate = Join-Path $directory 'bin\nvcc.exe'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    throw 'CUDA Toolkit was not found. Install it or pass -CudaPath with its installation directory.'
}

function Find-VisualStudio {
    if ($VisualStudioPath) {
        if (Test-Path -LiteralPath (Join-Path $VisualStudioPath 'Common7\Tools\VsDevCmd.bat')) {
            return (Resolve-Path -LiteralPath $VisualStudioPath).Path
        }
        throw "VsDevCmd.bat was not found under -VisualStudioPath '$VisualStudioPath'."
    }

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) {
        $command = Get-Command vswhere.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($command) { $vswhere = $command.Path }
    }
    if (Test-Path -LiteralPath $vswhere) {
        $installPath = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($LASTEXITCODE -eq 0 -and $installPath) { return ([string]($installPath | Select-Object -First 1)).Trim() }
    }
    if ($env:VSINSTALLDIR -and (Test-Path -LiteralPath (Join-Path $env:VSINSTALLDIR 'Common7\Tools\VsDevCmd.bat'))) {
        return $env:VSINSTALLDIR
    }
    throw 'Visual Studio C++ build tools were not found. Install the C++ workload or pass -VisualStudioPath.'
}

function Quote-NativeArgument([string]$Value) {
    # CommandLineToArgvW quoting, including embedded quotes and trailing backslashes.
    return '"' + [regex]::Replace([regex]::Replace($Value, '(\\*)"', '$1$1\"'), '(\\+)$', '$1$1') + '"'
}

function Invoke-CapturedProcess([Diagnostics.ProcessStartInfo]$StartInfo) {
    $StartInfo.UseShellExecute = $false
    $StartInfo.CreateNoWindow = $true
    $StartInfo.RedirectStandardOutput = $true
    $StartInfo.RedirectStandardError = $true
    $process = New-Object Diagnostics.Process
    $process.StartInfo = $StartInfo
    try {
        if (-not $process.Start()) { throw "Could not start '$($StartInfo.FileName)'." }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        return [pscustomobject]@{
            ExitCode = $process.ExitCode
            StandardOutput = $stdoutTask.GetAwaiter().GetResult()
            StandardError = $stderrTask.GetAwaiter().GetResult()
        }
    }
    finally { $process.Dispose() }
}

$nvcc = Find-Nvcc
$visualStudio = Find-VisualStudio
$developerCommand = Join-Path $visualStudio 'Common7\Tools\VsDevCmd.bat'
if ($developerCommand -match '["%\r\n]') { throw 'The Visual Studio path contains unsupported command-shell characters.' }
if ($ToolsetVersion -and $ToolsetVersion -notmatch '^\d+(\.\d+){1,2}$') { throw 'Invalid -ToolsetVersion.' }
if ($Architectures.Count -eq 0) { throw 'At least one CUDA architecture is required.' }
foreach ($architecture in $Architectures) {
    if ($architecture -notmatch '^\d{2,3}$') { throw "Invalid CUDA architecture '$architecture'. Use values such as 75 or 86." }
}

# Read the developer environment from a child process. The current PowerShell
# environment and the user's system/user environment remain untouched.
$developerInfo = New-Object Diagnostics.ProcessStartInfo
$developerInfo.FileName = $env:ComSpec
$toolsetOption = if ($ToolsetVersion) { " -vcvars_ver=$ToolsetVersion" } else { '' }
$developerInfo.Arguments = '/d /u /s /c ""' + $developerCommand + '" -no_logo -arch=x64 -host_arch=x64' + $toolsetOption + ' >nul && set"'
$developerInfo.StandardOutputEncoding = [Text.Encoding]::Unicode
$developerInfo.StandardErrorEncoding = [Text.Encoding]::Unicode
$developerResult = Invoke-CapturedProcess $developerInfo
if ($developerResult.ExitCode -ne 0) { throw "Visual Studio environment setup failed: $($developerResult.StandardError)" }

$outputPath = [IO.Path]::GetFullPath($OutputDirectory)
$objectDirectory = Join-Path $PSScriptRoot ('native\obj\build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
New-Item -ItemType Directory -Path $objectDirectory -Force | Out-Null
$builtDll = Join-Path $objectDirectory 'ArgumentMapPathCore.dll'
$source = Join-Path $PSScriptRoot 'native\ArgumentMapPathCore.cu'

$arguments = @('--shared', '--std=c++17', '-O2', '--cudart=static', '-Xcompiler=/MT,/EHsc', '-o', $builtDll, $source)
foreach ($architecture in ($Architectures | Select-Object -Unique)) {
    $arguments += @('-gencode', "arch=compute_$architecture,code=sm_$architecture")
}
# Keep the lowest requested PTX target so intermediate/newer GPU generations can
# JIT it too (for example, an sm_80 device when the binaries target sm_75/sm_86).
$ptxArchitecture = $Architectures | Sort-Object { [int]$_ } | Select-Object -First 1
$arguments += @('-gencode', "arch=compute_$ptxArchitecture,code=compute_$ptxArchitecture")

$compilerInfo = New-Object Diagnostics.ProcessStartInfo
$compilerInfo.FileName = $nvcc
$compilerInfo.WorkingDirectory = $objectDirectory
$compilerInfo.Arguments = ($arguments | ForEach-Object { Quote-NativeArgument $_ }) -join ' '
foreach ($line in ($developerResult.StandardOutput -split '\r?\n')) {
    if ($line -match '^([^=]+)=(.*)$') { $compilerInfo.EnvironmentVariables[$Matches[1]] = $Matches[2] }
}
Write-Host "CUDA compiler: $nvcc"
Write-Host "Visual Studio: $visualStudio"
if ($ToolsetVersion) { Write-Host "MSVC toolset: $ToolsetVersion" }
Write-Host "GPU architectures: $($Architectures -join ', ')"
$compileResult = Invoke-CapturedProcess $compilerInfo
if ($compileResult.StandardOutput) { Write-Host $compileResult.StandardOutput.TrimEnd() }
if ($compileResult.StandardError) { Write-Host $compileResult.StandardError.TrimEnd() }
if ($compileResult.ExitCode -ne 0) {
    throw "CUDA build failed (exit $($compileResult.ExitCode)). No output DLL was replaced. Check CUDA/MSVC compatibility; select an installed compatible toolset with -ToolsetVersion."
}
if (-not (Test-Path -LiteralPath $builtDll)) { throw 'CUDA compiler exited without producing ArgumentMapPathCore.dll.' }
$destination = Join-Path $outputPath 'ArgumentMapPathCore.dll'
Copy-Item -LiteralPath $builtDll -Destination $destination -Force
Write-Host "CUDA backend built: $destination"
