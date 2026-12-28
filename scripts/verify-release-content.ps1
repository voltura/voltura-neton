#requires -Version 7.6 -PSEdition Core
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. (Join-Path $PSScriptRoot 'release-content.ps1')

function Assert-NetOnPackagingFailure([scriptblock]$Operation, [string]$Expected) {
    try { & $Operation | Out-Null }
    catch {
        if ($_.Exception.Message -notmatch $Expected) { throw }
        return
    }
    throw "Expected packaging failure matching $Expected"
}

$root = [IO.Directory]::CreateTempSubdirectory('NetOn-packaging-').FullName
try {
    $project = Join-Path $root 'Audit.proj'
    @'
<Project>
  <Target Name="Restore">
    <Error Condition="'$(NuGetAudit)' != 'true' Or '$(NuGetAuditMode)' != 'all' Or '$(NuGetAuditLevel)' != 'low'" Text="Unexpected audit settings" />
    <ItemGroup><AuditCode Include="NU1900;NU1901;NU1902;NU1903;NU1904;NU1905" /></ItemGroup>
    <Warning Code="%(AuditCode.Identity)" Text="Synthetic package audit warning" />
  </Target>
</Project>
'@ | Set-Content -LiteralPath $project
    $errors = dotnet restore $project @netOnAuditArguments -clp:ErrorsOnly 2>&1 | Out-String
    if (!$LASTEXITCODE) { throw 'Restore accepted a simulated advisory.' }
    foreach ($code in 1900..1905) { if (!$errors.Contains("NU$code")) { throw "NU$code did not fail restore. $errors" } }
    Write-Output 'PASS: audit warnings and missing audit data fail restore for all dependency levels'

    # Only the copied script uses the mock publisher, installer compiler and signer.
    $repo = Join-Path $root 'test [release]'
    $scripts = Join-Path $repo 'scripts'
    [void][IO.Directory]::CreateDirectory($scripts)
    [void][IO.Directory]::CreateDirectory((Join-Path $repo 'assets\voice'))
    [IO.File]::WriteAllText((Join-Path $repo 'assets\voice\README.md'), 'test')
    foreach ($script in 'release-content.ps1', 'build-release.ps1') {
        [IO.File]::Copy((Join-Path $PSScriptRoot $script), (Join-Path $scripts $script))
    }
    $build = Join-Path $scripts 'build-release.ps1'
    $project = Join-Path $repo 'Voltura.NetOn.csproj'
    '<Project><PropertyGroup><Version>2.3.4</Version></PropertyGroup></Project>' | Set-Content -LiteralPath $project
    if ((Get-NetOnReleaseVersion $project) -ne '2.3.4' -or (Get-NetOnReleaseVersion $project '65534.2.1') -ne '65534.2.1') {
        throw 'Project version or explicit override was ignored.'
    }
    foreach ($bad in '1.2.3.4', '01.2.3', '１.2.3', '65535.2.3', '1.65536.3', '1.2.999999', ('1.2.3' + [char]10)) {
        Assert-NetOnPackagingFailure { Get-NetOnReleaseVersion $project $bad } 'version components'
    }
    Write-Output 'PASS: project version, override and assembly version limits'

    $mockDotnet = Join-Path $root 'fixture-dotnet.ps1'
    @'
if ($args[0] -eq 'restore') {
    foreach ($flag in $netOnAuditArguments) { if ($flag -notin $args) { throw "Missing $flag" } }
    exit 0
}
if ($args[0] -ne 'publish' -or '--no-restore' -notin $args) { throw 'Unexpected publish command.' }
$out = $args[[array]::IndexOf($args, '-o') + 1]
[void][IO.Directory]::CreateDirectory((Join-Path $out 'one\two'))
foreach ($name in 'Voltura.NetOn.exe','Voltura.NetOn.dll','Voltura.NetOn.runtimeconfig.json','Voltura.NetOn.deps.json','one\two\名$test.txt') {
    if ($name -ne $omitFile) { [IO.File]::WriteAllText((Join-Path $out $name), $marker) }
}
[IO.File]::SetAttributes((Join-Path $out 'one\two\名$test.txt'), [IO.FileAttributes]::Hidden)
exit 0
'@ | Set-Content -LiteralPath $mockDotnet
    Set-Alias -Name dotnet -Value $mockDotnet -Scope Local
    $compiler = Join-Path $root 'fixture-compiler.ps1'
    @'
$path = ($args | Where-Object { $_ -like '/DOUTPUT_FILE=*' }).Substring('/DOUTPUT_FILE='.Length)
[IO.File]::WriteAllText($path, "setup-$marker")
exit 0
'@ | Set-Content -LiteralPath $compiler
    @'
param($SigningConfig, $Path, [switch]$ValidateOnly)
if (!$ValidateOnly -and $rejectSignature) { throw 'Simulated signature failure' }
'@ | Set-Content -LiteralPath (Join-Path $scripts 'sign-installer.ps1')

    $marker = 'original'
    $omitFile = ''
    $rejectSignature = $false
    $result = & $build -MakeNsis $compiler | ConvertFrom-Json
    $paths = $result.Installer, $result.Zip, $result.InstallManifest, $result.UninstallManifest
    $release = Join-Path $repo 'artifacts\release-2.3.4-framework'
    foreach ($path in $paths) {
        if ([IO.Path]::GetDirectoryName($path) -ne $release -or ![IO.File]::Exists($path)) { throw "Missing final file $path" }
    }
    $install = [IO.File]::ReadAllText($result.InstallManifest)
    $uninstall = [IO.File]::ReadAllText($result.UninstallManifest)
    if (!$install.Contains((Join-Path $result.Payload 'one\two\名$test.txt')) -or
        !$uninstall.Contains('Delete "$INSTDIR\one\two\名$$test.txt"') -or !$uninstall.Contains('RMDir "$INSTDIR\one"')) {
        throw 'Missing nested, hidden or literal manifest entry.'
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($result.Zip)
    try {
        if ($zip.Entries.Count -ne 7 -or !$zip.GetEntry('one/two/名$test.txt')) { throw 'Incomplete ZIP.' }
    } finally { $zip.Dispose() }
    Write-Output 'PASS: bracketed path, hidden file, nested directories, literal Unicode and dollar filenames'

    $hashes = Write-NetOnReleaseManifests $result.Payload $root
    $tampered = Join-Path $root 'changed.zip'
    [IO.File]::Copy($result.Zip, $tampered)
    $zip = [IO.Compression.ZipFile]::Open($tampered, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $stream = $zip.GetEntry('Voltura.NetOn.dll').Open()
        try { $stream.WriteByte(0) } finally { $stream.Dispose() }
    } finally { $zip.Dispose() }
    Assert-NetOnPackagingFailure { Assert-NetOnReleaseArchive $tampered $hashes } 'ZIP content mismatch'
    Write-Output 'PASS: a changed archive entry fails digest verification'

    $old = (Get-FileHash -LiteralPath $paths).Hash -join ','
    $marker = 'replacement'
    $omitFile = 'Voltura.NetOn.runtimeconfig.json'
    Assert-NetOnPackagingFailure { & $build -MakeNsis $compiler } 'runtimeconfig'
    $omitFile = ''
    $rejectSignature = $true
    Assert-NetOnPackagingFailure { & $build -MakeNsis $compiler } 'signature failure'
    $rejectSignature = $false
    if ($old -ne ((Get-FileHash -LiteralPath $paths).Hash -join ',')) { throw 'Partial build replaced existing artifacts.' }
    Write-Output 'PASS: incomplete application or signing failure preserves the previous build'

    $locked = [IO.File]::Open($result.Installer, 'Open', 'Read', 'None')
    try { Assert-NetOnPackagingFailure { & $build -MakeNsis $compiler } 'Replace' }
    finally { $locked.Dispose() }
    if ($old -ne ((Get-FileHash -LiteralPath $paths).Hash -join ',')) { throw 'Promotion did not roll back all four files.' }
    if (@(Get-ChildItem -LiteralPath $release -Directory -Force).Count -ne 1) { throw 'Failed build left incomplete payloads.' }
    $next = & $build -MakeNsis $compiler | ConvertFrom-Json
    if ([IO.File]::ReadAllText($next.Installer) -ne 'setup-replacement' -or $next.Payload -eq $result.Payload) {
        throw 'Replacing the complete build failed.'
    }
    Write-Output 'PASS: a locked installer rolls back the release and a retry promotes the complete set'
}
finally {
    $resolved = (Resolve-Path -LiteralPath $root).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or
        [IO.Path]::GetFileName($resolved) -notlike 'NetOn-packaging-*') { throw "Unexpected test directory $resolved" }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
