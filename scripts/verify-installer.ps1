param([string]$Version)
$ErrorActionPreference = 'Stop'
$netonRoot = Split-Path -Parent $PSScriptRoot
if (-not $Version) { $Version = ([xml](Get-Content -Raw (Join-Path $netonRoot 'Voltura.NetOn.csproj'))).Project.PropertyGroup.Version }
$releaseRoot = Join-Path $netonRoot "artifacts\release-$Version-framework"
$payloadFiles = Get-Content -LiteralPath (Join-Path $releaseRoot 'uninstall-files.nsh') | ForEach-Object {
    if ($_ -match '^Delete "\$INSTDIR\\(.+)"') { $Matches[1] }
}
$checkedFiles = Get-Content -LiteralPath (Join-Path $netonRoot 'installer\Paths.nsh') | ForEach-Object {
    if ($_ -match '^  Push "([^$]+)"$') { $Matches[1] }
}
if (-not $payloadFiles -or (Compare-Object @($payloadFiles + 'Uninstall.exe') $checkedFiles)) {
    throw 'The preflight list in installer\Paths.nsh must match the generated product files.'
}
$testId = [guid]::NewGuid().ToString('N')
$uninstallRelativeKey = "Software\Microsoft\Windows\CurrentVersion\Uninstall\NetOnVerify.$testId"
$installerRelativeKey = "Software\Voltura\NetOn\InstallerTests\$testId"
$menuName = "NetOn Verification $testId"
$uninstallKey = "HKCU:\$uninstallRelativeKey"
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) $menuName
$testRoot = Join-Path $netonRoot ('artifacts\installer-smoke-' + $testId)
$installer = Join-Path $testRoot 'SetupVerification.exe'
$stopStub = Join-Path $testRoot 'stop-test.ps1'
$isolationArgs = @("/DUNINSTALL_KEY=$uninstallRelativeKey", "/DINSTALLER_KEY=$installerRelativeKey", "/DMENU_NAME=$menuName", "/DTEST_UPGRADE_HELPER=$stopStub",
    "/DRUN_KEY=Software\Voltura\NetOn\InstallerTests\$testId\Run", "/DSTARTUP_VALUE=NetOnTest", "/DDESKTOP_LINK=$testRoot\DesktopLink.lnk")
$preferences = Join-Path $env:LOCALAPPDATA 'Voltura\NetOn\preferences.json'
$originalPreferences = if (Test-Path -LiteralPath $preferences) { (Get-FileHash -LiteralPath $preferences).Hash } else { '' }
New-Item -ItemType Directory -Path $testRoot | Out-Null
'param($InstallingVersion, $InstallDirectory, $PreviousDirectory); if (-not $InstallDirectory) { exit 1 }; exit 0' | Set-Content -LiteralPath $stopStub
& 'C:\Program Files (x86)\NSIS\makensis.exe' /V2 "/DAPP_VERSION=$Version" "/DOUTPUT_FILE=$installer" "/DINSTALL_FILES=$releaseRoot\install-files.nsh" "/DUNINSTALL_FILES=$releaseRoot\uninstall-files.nsh" @isolationArgs (Join-Path $netonRoot 'installer\NetOn.nsi')
if ($LASTEXITCODE -ne 0) { throw 'Isolated verification installer build failed' }
$conflictRoot = Join-Path $testRoot 'Other product'
[void][IO.Directory]::CreateDirectory($conflictRoot)
$foreignUninstaller = Join-Path $conflictRoot 'Uninstall.exe'
[IO.File]::WriteAllText($foreignUninstaller, 'Preserve the other product')
$blocked = Start-Process -FilePath $installer -ArgumentList @('/S', "/D=$conflictRoot") -WindowStyle Hidden -PassThru -Wait
if ($blocked.ExitCode -ne 1603 -or [IO.File]::ReadAllText($foreignUninstaller) -ne 'Preserve the other product' -or
    (Test-Path -LiteralPath $uninstallKey) -or (Test-Path -LiteralPath (Join-Path $conflictRoot 'Voltura.NetOn.exe'))) {
    throw 'A custom destination collision was not rejected before installation'
}
Write-Output 'PASS: fresh installation preserves another product uninstaller'
$largeFixture = Join-Path $conflictRoot 'unrelated.dat'
$file = [IO.File]::Create($largeFixture)
try { $file.SetLength(32MB) } finally { $file.Dispose() }
foreach ($pass in 1..2) {
    $installed = Start-Process -FilePath $installer -ArgumentList @('/S', "/D=$testRoot") -WindowStyle Hidden -PassThru -Wait
    if ($installed.ExitCode -ne 0) { throw "Installer pass $pass failed: $($installed.ExitCode)" }
    if (-not (Test-Path -LiteralPath (Join-Path $testRoot 'Voltura.NetOn.exe'))) { throw 'App was not installed' }
    if (-not (Test-Path -LiteralPath (Join-Path $menu 'Voltura NetOn.lnk'))) { throw 'Start-menu shortcut is missing' }
    $registration = Get-ItemProperty -LiteralPath $uninstallKey
    if ($registration.DisplayVersion -ne $Version) { throw 'Uninstall registration is missing' }
    if ($registration.EstimatedSize -le 0 -or $registration.EstimatedSize -ge 32768) { throw 'Estimated size includes unrelated files' }
    if ($registration.DisplayIcon -ne ('"' + (Join-Path $testRoot 'Voltura.NetOn.exe') + '",0')) { throw 'Display icon target was not quoted' }
    foreach ($forbidden in @('createdump.exe', 'coreclr.dll', 'hostfxr.dll', 'System.Windows.Forms.dll')) {
        if (Test-Path -LiteralPath (Join-Path $testRoot $forbidden)) { throw "Runtime file was bundled: $forbidden" }
    }
    Write-Output "PASS: silent install/upgrade pass $pass, Start-menu shortcut, registration, and runtime-free payload"
}
[IO.File]::Delete($largeFixture)
$lockedApp = [IO.File]::Open((Join-Path $testRoot 'Voltura.NetOn.exe'), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $blocked = Start-Process -FilePath $installer -ArgumentList @('/S', "/D=$testRoot") -WindowStyle Hidden -PassThru -Wait
    if ($blocked.ExitCode -ne 1618) { throw 'Installer did not refuse to overwrite a locked app' }
} finally { $lockedApp.Dispose() }
Write-Output 'PASS: installer refuses to overwrite an app that is still in use'
$sentinel = Join-Path $testRoot 'READ-ME.txt'
'Previous version' | Set-Content -LiteralPath $sentinel
$lockedLibrary = [IO.File]::Open((Join-Path $testRoot 'Voltura.NetOn.dll'), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $blocked = Start-Process -FilePath $installer -ArgumentList @('/S', "/D=$testRoot") -WindowStyle Hidden -PassThru -Wait
    if ($blocked.ExitCode -ne 1618 -or (Get-Content -LiteralPath $sentinel) -ne 'Previous version') { throw 'Upgrade changed files before detecting a locked DLL' }
    Start-Process -FilePath (Join-Path $testRoot 'Uninstall.exe') -ArgumentList '/S' -WindowStyle Hidden -Wait
    if (-not (Test-Path -LiteralPath $uninstallKey) -or -not (Test-Path -LiteralPath $sentinel)) { throw 'Blocked uninstall removed product files or registration' }
} finally { $lockedLibrary.Dispose() }
Write-Output 'PASS: a locked managed DLL leaves the current install intact on upgrade and removal'
$protectedFile = Get-Item -LiteralPath (Join-Path $testRoot 'Voltura.NetOn.runtimeconfig.json')
try {
    $protectedFile.IsReadOnly = $true
    $blocked = Start-Process -FilePath $installer -ArgumentList @('/S', "/D=$testRoot") -WindowStyle Hidden -PassThru -Wait
    if ($blocked.ExitCode -ne 1603 -or (Get-Content -LiteralPath $sentinel) -ne 'Previous version') { throw 'Upgrade partially replaced files before finding a read-only config' }
    Start-Process -FilePath (Join-Path $testRoot 'Uninstall.exe') -ArgumentList '/S' -WindowStyle Hidden -Wait
    if (-not (Test-Path -LiteralPath $uninstallKey) -or -not (Test-Path -LiteralPath $sentinel)) { throw 'Uninstall partially removed files before finding a read-only config' }
} finally { $protectedFile.IsReadOnly = $false }
Write-Output 'PASS: read-only configuration prevents partial upgrade and removal'
'Preserve unrelated files on uninstall.' | Set-Content -LiteralPath (Join-Path $testRoot 'preserve-me.txt')
Start-Process -FilePath (Join-Path $testRoot 'Uninstall.exe') -ArgumentList '/S' -WindowStyle Hidden -Wait
$deadline = [DateTime]::UtcNow.AddSeconds(15)
while ((Test-Path -LiteralPath $uninstallKey) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 200 }
if ((Test-Path -LiteralPath $uninstallKey) -or (Test-Path -LiteralPath (Join-Path $testRoot 'Voltura.NetOn.exe')) -or (Test-Path -LiteralPath $menu)) { throw 'Uninstall did not remove product files and integration' }
if (-not (Test-Path -LiteralPath (Join-Path $testRoot 'preserve-me.txt'))) { throw 'Uninstaller removed an unrelated file' }
$afterPreferences = if (Test-Path -LiteralPath $preferences) { (Get-FileHash -LiteralPath $preferences).Hash } else { '' }
if ($originalPreferences -ne $afterPreferences) { throw 'Installer changed application preferences' }
Write-Output 'PASS: uninstall removes product files, registry entry, and shortcuts; preserves preferences and unrelated files'
$probe = Join-Path $testRoot 'MissingRuntimeProbe.exe'
$missingRoot = Join-Path $testRoot 'no-runtime'
$stub = Join-Path $testRoot 'runtime-helper-test.ps1'
'exit 1603' | Set-Content -LiteralPath $stub
& 'C:\Program Files (x86)\NSIS\makensis.exe' /V2 "/DAPP_VERSION=$Version" "/DOUTPUT_FILE=$probe" "/DINSTALL_FILES=$releaseRoot\install-files.nsh" "/DUNINSTALL_FILES=$releaseRoot\uninstall-files.nsh" "/DTEST_RUNTIME_ROOT=$missingRoot" "/DTEST_RUNTIME_HELPER=$stub" @isolationArgs (Join-Path $netonRoot 'installer\NetOn.nsi')
if ($LASTEXITCODE -ne 0) { throw 'Missing-runtime probe build failed' }
$failedInstallRoot = Join-Path $testRoot 'must-not-install'
$missing = Start-Process -FilePath $probe -ArgumentList @('/S', "/D=$failedInstallRoot") -WindowStyle Hidden -PassThru -Wait
if ($missing.ExitCode -ne 1603 -or (Test-Path -LiteralPath $failedInstallRoot) -or (Test-Path -LiteralPath $uninstallKey)) { throw 'Missing-runtime prerequisite check failed' }
Write-Output 'PASS: component setup failure prevents installation (exit 1603)'
$invalidDesktop = Join-Path $missingRoot 'shared\Microsoft.WindowsDesktop.App\10.0.99.backup'
New-Item -ItemType Directory -Path $invalidDesktop -Force | Out-Null
'Not an installed runtime version.' | Set-Content -LiteralPath (Join-Path $invalidDesktop 'System.Windows.Forms.dll')
$invalidInstallRoot = Join-Path $testRoot 'invalid-version-must-not-install'
try {
    $invalid = Start-Process -FilePath $probe -ArgumentList @('/S', "/D=$invalidInstallRoot") -WindowStyle Hidden -PassThru -Wait
    if ($invalid.ExitCode -ne 1603 -or (Test-Path -LiteralPath (Join-Path $invalidInstallRoot 'Voltura.NetOn.exe'))) { throw 'A backup folder was incorrectly accepted as an installed .NET runtime' }
    Write-Output 'PASS NEW: non-version runtime folders cannot bypass prerequisite installation'
} finally {
    $invalidUninstaller = Join-Path $invalidInstallRoot 'Uninstall.exe'
    if (Test-Path -LiteralPath $invalidUninstaller) {
        Start-Process -FilePath $invalidUninstaller -ArgumentList '/S' -WindowStyle Hidden -Wait
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        while ((Test-Path -LiteralPath $uninstallKey) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
    }
}
$fixture = Join-Path $PSScriptRoot 'verify-installer-probes.ps1'
@"
. '$($fixture.Replace("'", "''"))'
New-NetOnTestRuntime '$($missingRoot.Replace("'", "''"))'
exit 0
"@ | Set-Content -LiteralPath $stub -Encoding Unicode
& 'C:\Program Files (x86)\NSIS\makensis.exe' /V2 "/DAPP_VERSION=$Version" "/DOUTPUT_FILE=$probe" "/DINSTALL_FILES=$releaseRoot\install-files.nsh" "/DUNINSTALL_FILES=$releaseRoot\uninstall-files.nsh" "/DTEST_RUNTIME_ROOT=$missingRoot" "/DTEST_RUNTIME_HELPER=$stub" @isolationArgs (Join-Path $netonRoot 'installer\NetOn.nsi')
if ($LASTEXITCODE -ne 0) { throw 'Automatic-component-setup probe build failed' }
$completed = Start-Process -FilePath $probe -ArgumentList @('/S', "/D=$failedInstallRoot") -WindowStyle Hidden -PassThru -Wait
if ($completed.ExitCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $failedInstallRoot 'Voltura.NetOn.exe'))) { throw 'Installer did not continue after component setup' }
Start-Process -FilePath (Join-Path $failedInstallRoot 'Uninstall.exe') -ArgumentList '/S' -WindowStyle Hidden -Wait
$deadline = [DateTime]::UtcNow.AddSeconds(15)
while ((Test-Path -LiteralPath $uninstallKey) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 200 }
if (Test-Path -LiteralPath $uninstallKey) { throw 'Automatic-setup probe uninstall failed' }
Write-Output 'PASS: missing component starts the setup helper, rechecks availability, and continues installation'
