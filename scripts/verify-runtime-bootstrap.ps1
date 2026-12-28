$ErrorActionPreference = 'Stop'
# Windows PowerShell may otherwise auto-import its own Get-FileHash function
# over the fixture on the first qualified Remove-Item invocation.
Import-Module Microsoft.PowerShell.Management, Microsoft.PowerShell.Utility, Microsoft.PowerShell.Security
. (Join-Path $PSScriptRoot 'install-runtime.ps1')
$script:scenario = ''
$script:started = 0
$script:downloaded = ''
function Invoke-RestMethod {
    param($Uri, $TimeoutSec, [switch]$UseBasicParsing)
    if (-not $UseBasicParsing) { throw 'Metadata must not depend on interactive web parsing' }
    $version = switch ($script:scenario) {
        'outdated-release' { '10.0.15' }
        'future-patch' { '10.0.17' }
        'preview' { '10.0.17-preview.1' }
        'other-major' { '11.0.0' }
        default { '10.0.16' }
    }
    $url = if ($script:scenario -eq 'untrusted-host') { 'https://example.com/runtime.exe' } else { "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$version/windowsdesktop-runtime-$version-win-x64.exe" }
    if ($script:scenario -eq 'wrong-architecture') { $url = $url.Replace('win-x64', 'win-arm64') }
    if ($script:scenario -eq 'wrong-version') { $url = $url.Replace($version, '10.0.9') }
    return @{ 'latest-runtime' = $version; releases = @(@{ windowsdesktop = @{ version = $version; files = @(@{ rid = 'win-x64'; name = 'windowsdesktop-runtime-win-x64.exe'; url = $url; hash = ('a' * 128) }) } }) }
}
function Invoke-WebRequest {
    param($Uri, $OutFile, $TimeoutSec, [switch]$UseBasicParsing)
    if ($script:scenario -eq 'download-failed') { throw 'Simulated network failure' }
    $script:downloaded = $OutFile
    'Test data, not an executable.' | Set-Content -LiteralPath $OutFile
}
function Get-FileHash {
    param($LiteralPath, $Algorithm)
    return @{ Hash = $(if ($script:scenario -eq 'bad-hash') { 'b' * 128 } else { 'a' * 128 }) }
}
function Get-AuthenticodeSignature {
    param($LiteralPath)
    return @{ Status = $(if ($script:scenario -eq 'bad-signature') { 'NotTrusted' } else { 'Valid' }); SignerCertificate = @{ Subject = 'CN=Microsoft Corporation, O=Microsoft Corporation, C=US' } }
}
function Start-Process {
    param($FilePath, $ArgumentList, $Verb, $WindowStyle, [switch]$Wait, [switch]$PassThru)
    $script:started++
    if ($Verb -ne 'RunAs' -or '/norestart' -notin $ArgumentList -or '/quiet' -notin $ArgumentList) { throw 'Incorrect Microsoft installer invocation' }
    if ($script:scenario -eq 'canceled') { throw [ComponentModel.Win32Exception]::new(1223) }
    if ($script:scenario -eq 'wrapped-cancel') { throw [InvalidOperationException]::new('Request rejected', [ComponentModel.Win32Exception]::new(1223)) }
    return @{ ExitCode = $(switch ($script:scenario) {
        'reboot' { 3010 }
        'reboot-started' { 1641 }
        'bundle-reboot' { 0x80070bc2 }
        'busy' { 1618 }
        'bundle-busy' { 0x80070652 }
        'install-failed' { 1603 }
        'msi-cancel' { 1602 }
        'bundle-cancel' { -2147023294 }
        'uac-cancel' { -2147023673 }
        default { 0 }
    }) }
}
function Remove-Item {
    param($LiteralPath, [switch]$Force, $ErrorAction)
    if ($script:scenario -eq 'cleanup-locked') { throw [IO.IOException]::new('Temporary installer is locked by a scanner') }
    Microsoft.PowerShell.Management\Remove-Item -LiteralPath $LiteralPath -Force:$Force
}
foreach ($case in @(
    @{ Name='success'; Exit=0; Starts=1 },
    @{ Name='future-patch'; Exit=0; Starts=1 },
    @{ Name='outdated-release'; Exit=1603; Starts=0 },
    @{ Name='preview'; Exit=1603; Starts=0 },
    @{ Name='other-major'; Exit=1603; Starts=0 },
    @{ Name='reboot'; Exit=3010; Starts=1 },
    @{ Name='reboot-started'; Exit=3010; Starts=1 },
    @{ Name='bundle-reboot'; Exit=3010; Starts=1 },
    @{ Name='busy'; Exit=1618; Starts=1 },
    @{ Name='bundle-busy'; Exit=1618; Starts=1 },
    @{ Name='canceled'; Exit=1223; Starts=1 },
    @{ Name='wrapped-cancel'; Exit=1223; Starts=1 },
    @{ Name='msi-cancel'; Exit=1223; Starts=1 },
    @{ Name='bundle-cancel'; Exit=1223; Starts=1 },
    @{ Name='uac-cancel'; Exit=1223; Starts=1 },
    @{ Name='install-failed'; Exit=1603; Starts=1 },
    @{ Name='download-failed'; Exit=1603; Starts=0 },
    @{ Name='bad-hash'; Exit=1603; Starts=0 },
    @{ Name='bad-signature'; Exit=1603; Starts=0 },
    @{ Name='untrusted-host'; Exit=1603; Starts=0 },
    @{ Name='wrong-architecture'; Exit=1603; Starts=0 },
    @{ Name='wrong-version'; Exit=1603; Starts=0 },
    @{ Name='cleanup-locked'; Exit=0; Starts=1 }
)) {
    $script:scenario = $case.Name; $script:started = 0; $script:downloaded = ''
    try {
        $result = Invoke-NetOnRuntimeSetup
        if ($result -ne $case.Exit -or $script:started -ne $case.Starts) { throw "Runtime bootstrap case failed: $($case.Name), exit=$result, starts=$script:started" }
        if ($case.Name -ne 'cleanup-locked' -and $script:downloaded -and (Test-Path -LiteralPath $script:downloaded)) { throw 'Temporary runtime download was not removed' }
        Write-Output "PASS: runtime bootstrap $($case.Name)"
    } finally {
        if ($script:downloaded -and (Test-Path -LiteralPath $script:downloaded)) { [IO.File]::Delete($script:downloaded) }
    }
}
