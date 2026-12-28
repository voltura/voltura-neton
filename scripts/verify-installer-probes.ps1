$ErrorActionPreference = 'Stop'

function New-NetOnTestRuntime([string]$Root, [string]$Desktop = '10.0.9', [string]$Core = '10.0.9', [int]$Machine = 0x8664) {
    $desktopPath = Join-Path $Root "shared\Microsoft.WindowsDesktop.App\$Desktop"
    $corePath = Join-Path $Root "shared\Microsoft.NETCore.App\$Core"
    $fxrPath = Join-Path $Root "host\fxr\$Core"
    foreach ($directory in $desktopPath, $corePath, $fxrPath) {
        [void][IO.Directory]::CreateDirectory($directory)
    }
    foreach ($name in 'Microsoft.WindowsDesktop.App.deps.json', 'Microsoft.WindowsDesktop.App.runtimeconfig.json', 'System.Windows.Forms.dll') {
        [IO.File]::WriteAllText((Join-Path $desktopPath $name), 'Test marker only')
    }
    [IO.File]::WriteAllText((Join-Path $corePath 'Microsoft.NETCore.App.deps.json'), 'Test marker only')
    # Minimal PE headers for architecture detection. These are never executed.
    $header = [byte[]]::new(134)
    $header[0] = 77
    $header[1] = 90
    $header[60] = 128
    $header[128] = 80
    $header[129] = 69
    $header[132] = $Machine -band 255
    $header[133] = $Machine -shr 8
    [IO.File]::WriteAllBytes((Join-Path $corePath 'coreclr.dll'), $header)
    [IO.File]::WriteAllBytes((Join-Path $corePath 'hostpolicy.dll'), $header)
    [IO.File]::WriteAllBytes((Join-Path $fxrPath 'hostfxr.dll'), $header)
}

if ($MyInvocation.InvocationName -eq '.') { return }

$netonRoot = Split-Path -Parent $PSScriptRoot
$testRoot = Join-Path $netonRoot ('artifacts\runtime-probe-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testRoot)
$probe = Join-Path $testRoot 'RuntimeProbe.exe'
$source = Join-Path $testRoot 'RuntimeProbe.nsi'
$runtimeInclude = Join-Path $netonRoot 'installer\Runtime.nsh'
@'
Unicode true
!include "LogicLib.nsh"
!include "StrFunc.nsh"
!include "x64.nsh"
${StrStr}
!include "${RUNTIME_INCLUDE}"
Name "NetOn runtime detection probe"
OutFile "${OUTPUT_FILE}"
RequestExecutionLevel user
SilentInstall silent
Section
  Call CheckDesktopRuntime
  SetErrorLevel $RuntimeFound
SectionEnd
'@ | Set-Content -LiteralPath $source -Encoding ascii
& 'C:\Program Files (x86)\NSIS\makensis.exe' /V2 "/DRUNTIME_INCLUDE=$runtimeInclude" "/DOUTPUT_FILE=$probe" $source
if ($LASTEXITCODE -ne 0) { throw 'NSIS detection probe did not compile' }

function Confirm-NetOnRuntime([string]$Case, [int]$Expected, [string]$X64Root = '', [string]$GenericRoot = '') {
    # Execute only the read-only detection function, without an install section.
    $start = [Diagnostics.ProcessStartInfo]::new($probe)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = 'Hidden'
    $start.EnvironmentVariables['DOTNET_ROOT_X64'] = $X64Root
    $start.EnvironmentVariables['DOTNET_ROOT'] = $GenericRoot
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (-not $process.WaitForExit(15000)) { throw "Probe timed out in $Case" }
        if ($process.ExitCode -ne $Expected) { throw "Runtime probe failed in $Case (expected $Expected, got $($process.ExitCode))" }
        Write-Output "PASS: runtime probe $Case"
    } finally { $process.Dispose() }
}

$validRoot = Join-Path $testRoot 'Complete 64-bit runtime'
$partialRoot = Join-Path $testRoot 'Incomplete runtime'
$armRoot = Join-Path $testRoot 'ARM runtime'
$olderRoot = Join-Path $testRoot 'Older core'
$invalidRoot = Join-Path $testRoot 'Invalid versions'
$legacyRoot = Join-Path $testRoot 'First .NET 10 Desktop release'
New-NetOnTestRuntime $legacyRoot -Desktop '10.0.0' -Core '10.0.0'
New-NetOnTestRuntime $validRoot -Core '10.0.11'
New-NetOnTestRuntime $armRoot -Machine 0xaa64
New-NetOnTestRuntime $olderRoot -Core '10.0.8'
New-NetOnTestRuntime $invalidRoot -Desktop '10.0.9.backup'
New-NetOnTestRuntime $invalidRoot -Desktop '10.0.09'
$desktopOnly = Join-Path $partialRoot 'shared\Microsoft.WindowsDesktop.App\10.0.9'
[void][IO.Directory]::CreateDirectory($desktopOnly)
[IO.File]::WriteAllText((Join-Path $desktopOnly 'System.Windows.Forms.dll'), 'Test marker only')
Confirm-NetOnRuntime 'real registered system x64 runtime' 1
Confirm-NetOnRuntime 'installed 10.0.0 remains usable offline' 1 $legacyRoot
Confirm-NetOnRuntime 'higher core patch' 1 $validRoot
Confirm-NetOnRuntime 'generic override' 1 '' $validRoot
Confirm-NetOnRuntime 'x64 override takes priority' 1 $validRoot $armRoot
Confirm-NetOnRuntime 'no fallthrough from incompatible override' 0 $armRoot $validRoot
Confirm-NetOnRuntime 'missing override falls back' 1 (Join-Path $testRoot 'missing') $validRoot
Confirm-NetOnRuntime 'Windows Forms DLL alone' 0 $partialRoot
Confirm-NetOnRuntime 'older core patch' 0 $olderRoot
Confirm-NetOnRuntime 'non-release folders' 0 $invalidRoot
New-NetOnTestRuntime $partialRoot
[IO.File]::Delete((Join-Path $partialRoot 'host\fxr\10.0.9\hostfxr.dll'))
Confirm-NetOnRuntime 'missing host' 0 $partialRoot
New-NetOnTestRuntime $partialRoot
[IO.File]::Delete((Join-Path $partialRoot 'shared\Microsoft.NETCore.App\10.0.9\hostpolicy.dll'))
Confirm-NetOnRuntime 'missing host policy' 0 $partialRoot
New-NetOnTestRuntime $partialRoot
$hostDirectory = Join-Path $partialRoot 'host\fxr'
[void][IO.Directory]::CreateDirectory((Join-Path $hostDirectory '19.0.0.backup'))
Confirm-NetOnRuntime 'ignore unversioned host backups' 1 $partialRoot
[void][IO.Directory]::CreateDirectory((Join-Path $hostDirectory '10.0.10'))
Confirm-NetOnRuntime 'newer host missing its DLL shadows older host' 0 $partialRoot
[IO.File]::Copy((Join-Path $hostDirectory '10.0.9\hostfxr.dll'), (Join-Path $hostDirectory '10.0.10\hostfxr.dll'))
[void][IO.Directory]::CreateDirectory((Join-Path $hostDirectory '10.0.10-preview.1'))
Confirm-NetOnRuntime 'released host beats same-version preview' 1 $partialRoot
[void][IO.Directory]::CreateDirectory((Join-Path $hostDirectory '11.0.0-preview.1'))
Confirm-NetOnRuntime 'newer major host preview also takes precedence' 0 $partialRoot
[void][IO.Directory]::CreateDirectory((Join-Path $hostDirectory '11.0.0-preview.2'))
[IO.File]::Copy((Join-Path $hostDirectory '10.0.9\hostfxr.dll'), (Join-Path $hostDirectory '11.0.0-preview.2\hostfxr.dll'))
Confirm-NetOnRuntime 'use latest preview with a valid host' 1 $partialRoot
New-NetOnTestRuntime $validRoot -Desktop '10.0.10' -Core '10.0.11'
[IO.File]::Delete((Join-Path $validRoot 'shared\Microsoft.WindowsDesktop.App\10.0.10\System.Windows.Forms.dll'))
Confirm-NetOnRuntime 'broken active patch shadows older valid patch' 0 $validRoot
