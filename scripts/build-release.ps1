#requires -Version 7.6 -PSEdition Core
param(
    [ValidateNotNullOrEmpty()][string]$Version,
    [string]$MakeNsis = 'C:\Program Files (x86)\NSIS\makensis.exe'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'release-content.ps1')
$netonRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $netonRoot 'Voltura.NetOn.csproj'
$Version = Get-NetOnReleaseVersion -Project $project -Version $Version
$signingConfig = Join-Path $PSScriptRoot 'signing.json'
& (Join-Path $PSScriptRoot 'sign-installer.ps1') -SigningConfig $signingConfig -Path 'preflight.exe' -ValidateOnly
dotnet restore $project -r win-x64 -p:Configuration=Release -p:SelfContained=false "-p:Version=$Version" @netOnAuditArguments
if ($LASTEXITCODE -ne 0) { throw 'Release restore or dependency audit failed.' }

$artifacts = Join-Path $netonRoot 'artifacts'
$releaseRoot = Join-Path $artifacts "release-$Version-framework"
$id = [guid]::NewGuid().ToString('N')
$payload = Join-Path $releaseRoot "app-$id"
$stage = Join-Path $artifacts "stage-$id"
$setupName = "Voltura-NetOn-$Version-Setup-win-x64.exe"
$zipName = "Voltura-NetOn-$Version-win-x64.zip"
$installer = Join-Path $stage $setupName
$zip = Join-Path $stage $zipName
$promoted = $false
[void][IO.Directory]::CreateDirectory($stage)
try {
    dotnet publish $project --no-restore -c Release -r win-x64 --self-contained false -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version" -o $payload
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    foreach ($name in 'Voltura.NetOn.exe', 'Voltura.NetOn.dll', 'Voltura.NetOn.runtimeconfig.json', 'Voltura.NetOn.deps.json') {
        if (!(Get-Item -LiteralPath (Join-Path $payload $name)).Length) { throw "Missing or empty published file $name" }
    }
    foreach ($name in 'createdump.exe', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'System.Windows.Forms.dll') {
        if (Test-Path -LiteralPath (Join-Path $payload $name)) { throw "Runtime file must not be packaged: $name" }
    }
    @'
Voltura NetOn

Run the Setup EXE and follow the instructions, then open NetOn from the Start menu.
The portable ZIP requires .NET 10 Desktop Runtime x64 to be installed separately.
Accept the administrator prompt once when NetOn starts.
Left-click the tray icon to toggle internet access across all adapters.
Right-click and choose Open NetOn to see the main window without switching.
Select Show connection details and Refresh to check your adapters.
ON restores the adapters enabled before OFF. Exiting while OFF leaves them disabled.

https://github.com/voltura/voltura-neton
'@ | Set-Content -LiteralPath (Join-Path $payload 'READ-ME.txt') -Encoding utf8
    [IO.File]::Copy((Join-Path $netonRoot 'assets\voice\README.md'), (Join-Path $payload 'VOICE-CREDITS.txt'))
    $hashes = Write-NetOnReleaseManifests -Payload $payload -Stage $stage
    & $MakeNsis /V2 "/DAPP_VERSION=$Version" "/DOUTPUT_FILE=$installer" "/DINSTALL_FILES=$stage\install-files.nsh" "/DUNINSTALL_FILES=$stage\uninstall-files.nsh" (Join-Path $netonRoot 'installer\NetOn.nsi')
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
    & (Join-Path $PSScriptRoot 'sign-installer.ps1') -SigningConfig $signingConfig -Path $installer
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    Assert-NetOnReleaseArchive -Zip $zip -Hashes $hashes
    Publish-NetOnReleaseFiles -Stage $stage -ReleaseRoot $releaseRoot -Names @('install-files.nsh', 'uninstall-files.nsh', $zipName, $setupName)
    $promoted = $true
}
finally {
    # Never discard the only copy of a previous release if rollback was interrupted.
    if ($promoted -or !(Get-ChildItem -LiteralPath $stage -Filter 'previous-*' -Force)) {
        foreach ($candidate in @($stage, $payload)) {
            if ($candidate -eq $payload -and $promoted) { continue }
            if (!(Test-Path -LiteralPath $candidate)) { continue }
            $resolved = (Resolve-Path -LiteralPath $candidate).ProviderPath
            if ($resolved -ne $candidate -or !$resolved.StartsWith($artifacts + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw "Unexpected packaging directory $resolved"
            }
            try { Remove-Item -LiteralPath $resolved -Recurse -Force }
            catch { Write-Warning "Could not remove temporary build directory $resolved. $_" }
        }
    }
}
[pscustomobject]@{
    Installer = Join-Path $releaseRoot $setupName
    Zip = Join-Path $releaseRoot $zipName
    Payload = $payload
    InstallManifest = Join-Path $releaseRoot 'install-files.nsh'
    UninstallManifest = Join-Path $releaseRoot 'uninstall-files.nsh'
} | ConvertTo-Json
