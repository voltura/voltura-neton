$ErrorActionPreference = 'Stop'
$netonRoot = Split-Path -Parent $PSScriptRoot
$testRoot = Join-Path $netonRoot ('artifacts\paths-probe-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testRoot)
$probe = Join-Path $testRoot 'PathsProbe.exe'
$source = Join-Path $testRoot 'PathsProbe.nsi'
$include = Join-Path $netonRoot 'installer\Paths.nsh'
@'
Unicode true
!include "LogicLib.nsh"
Name "NetOn file ownership probe"
OutFile "${OUTPUT_FILE}"
RequestExecutionLevel user
SilentInstall silent
Var PreviousInstallDir
!include "${PATHS_INCLUDE}"
!insertmacro UninstallLocation ""
Section
  ReadEnvStr $INSTDIR "NETON_TEST_FOLDER"
  ReadEnvStr $PreviousInstallDir "NETON_TEST_PREVIOUS"
  ReadEnvStr $R0 "NETON_TEST_LINK"
  ReadEnvStr $R1 "NETON_TEST_TARGET"
  ReadEnvStr $R2 "NETON_TEST_MODE"
  ${If} $R2 == "remove"
    Call CheckUninstallLocation
    SetErrorLevel $R8
  ${ElseIf} $R2 == "menu"
    Push "Voltura.NetOn.exe"
    Push "$R0"
    Call CheckMenuLink
    SetErrorLevel $R8
  ${ElseIf} $R0 == ""
    Call CheckDestination
    ${If} $R8 != ""
      SetErrorLevel 1
    ${EndIf}
  ${Else}
    !insertmacro MatchesShortcut "" "$R0" "$R1"
    SetErrorLevel $R8
  ${EndIf}
SectionEnd
'@ | Set-Content -LiteralPath $source -Encoding ascii
& 'C:\Program Files (x86)\NSIS\makensis.exe' /V2 "/DPATHS_INCLUDE=$include" "/DOUTPUT_FILE=$probe" $source
if ($LASTEXITCODE -ne 0) { throw 'NSIS paths probe did not compile' }

function Confirm-NetOnPath([string]$Case, [int]$Expected, [string]$Folder, [string]$Previous, [string]$Link, [string]$Target, [string]$Mode) {
    $start = [Diagnostics.ProcessStartInfo]::new($probe)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = 'Hidden'
    $start.EnvironmentVariables['NETON_TEST_FOLDER'] = $Folder
    $start.EnvironmentVariables['NETON_TEST_PREVIOUS'] = $Previous
    $start.EnvironmentVariables['NETON_TEST_LINK'] = $Link
    $start.EnvironmentVariables['NETON_TEST_TARGET'] = $Target
    $start.EnvironmentVariables['NETON_TEST_MODE'] = $Mode
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (-not $process.WaitForExit(15000)) { throw "Probe timed out in $Case" }
        if ($process.ExitCode -ne $Expected) { throw "Path probe failed in $Case (expected $Expected, got $($process.ExitCode))" }
        Write-Output "PASS: $Case"
    } finally { $process.Dispose() }
}

$folder = Join-Path $testRoot 'App folder'
Confirm-NetOnPath 'brand new folder' 0 $folder
[void][IO.Directory]::CreateDirectory($folder)
[IO.File]::WriteAllText((Join-Path $folder 'notes.txt'), 'Keep me')
Confirm-NetOnPath 'unrelated non-conflicting file' 0 $folder
[IO.File]::WriteAllText((Join-Path $folder 'Uninstall.exe'), 'Other application')
Confirm-NetOnPath 'foreign uninstaller protected' 1 $folder
Confirm-NetOnPath 'registered installation repair' 0 $folder $folder
[IO.File]::WriteAllText((Join-Path $folder 'hostfxr.dll'), 'Other runtime')
Confirm-NetOnPath 'app-local runtime would shadow shared runtime' 1 $folder $folder
$alternative = Join-Path $testRoot 'Other folder'
[void][IO.Directory]::CreateDirectory($alternative)
[IO.File]::WriteAllText((Join-Path $alternative 'READ-ME.txt'), 'User data')
Confirm-NetOnPath 'user readme protected' 1 $alternative
Confirm-NetOnPath 'copied uninstaller cannot remove unrelated files' 0 $folder $alternative -Mode remove
Confirm-NetOnPath 'registered damaged app can still be removed' 1 $folder $folder -Mode remove
$target = Join-Path $folder 'Voltura.NetOn.exe'
$foreign = Join-Path $alternative 'Voltura.NetOn.exe'
$link = Join-Path $testRoot 'Test shortcut.lnk'
$shell = New-Object -ComObject WScript.Shell
try {
    Confirm-NetOnPath 'missing shortcut' 0 -Link $link -Target $target
    $shortcut = $shell.CreateShortcut($link)
    $shortcut.TargetPath = $target
    $shortcut.Save()
    Confirm-NetOnPath 'owned link with absent target' 1 -Link $link -Target $target
    Confirm-NetOnPath 'moved install can update the old link' 1 $alternative $folder -Link $link -Mode menu
    $shortcut.TargetPath = $foreign
    $shortcut.Save()
    Confirm-NetOnPath 'retargeted user link' 0 -Link $link -Target $target
    Confirm-NetOnPath 'retargeted Start menu shortcut is protected' 0 $folder $folder -Link $link -Mode menu
    [IO.File]::WriteAllText($target, 'Simulated application')
    [IO.File]::WriteAllText((Join-Path $folder 'Voltura.NetOn.dll'), 'Simulated assembly')
    Confirm-NetOnPath 'former installation remains removable' 1 $folder $alternative -Mode remove
} finally {
    if ($shortcut) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) }
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
}
