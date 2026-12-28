# Shared by the release build and the isolated packaging checks.
$netOnAuditArguments = @(
    '--force', '-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-p:NuGetAuditLevel=low',
    '-warnaserror:NU1900,NU1901,NU1902,NU1903,NU1904,NU1905'
)

function Get-NetOnReleaseVersion([string]$Project, [string]$Version) {
    if (!$Version) {
        $nodes = ([xml](Get-Content -LiteralPath $Project -Raw)).SelectNodes('/Project/PropertyGroup/Version')
        if ($nodes.Count -ne 1) { throw 'Expected a single project version.' }
        $Version = $nodes[0].InnerText
    }
    # The assembly version components must each be below UInt16.MaxValue.
    if ($Version -cnotmatch '\A(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}\z' -or
        ($Version.Split('.') | Where-Object { [int]$_ -ge [uint16]::MaxValue })) {
        throw 'Use three decimal version components from 0 to 65534 without leading zeros.'
    }
    return $Version
}

function Write-NetOnReleaseManifests([string]$Payload, [string]$Stage) {
    $install = [Collections.Generic.List[string]]::new()
    $uninstall = [Collections.Generic.List[string]]::new()
    $directories = [Collections.Generic.HashSet[string]]::new()
    $hashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($file in Get-ChildItem -LiteralPath $Payload -File -Recurse -Force) {
        $relative = [IO.Path]::GetRelativePath($Payload, $file.FullName)
        $hashes.Add($relative.Replace('\', '/'), (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)
        $directory = [IO.Path]::GetDirectoryName($relative)
        $subfolder = if ($directory) { '\' + $directory.Replace('$', '$$') } else { '' }
        $install.Add('SetOutPath "$INSTDIR' + $subfolder + '"')
        # Escape runtime strings only. NSIS reads the source filename literally at compile time.
        $install.Add('File "/oname=' + $file.Name.Replace('$', '$$') + '" "' + $file.FullName + '"')
        $uninstall.Add('Delete "$INSTDIR\' + $relative.Replace('$', '$$') + '"')
        while ($directory -and $directories.Add($directory)) { $directory = [IO.Path]::GetDirectoryName($directory) }
    }
    if (!$hashes.Count) { throw 'The release payload is empty.' }
    foreach ($directory in ($directories | Sort-Object Length -Descending)) {
        $uninstall.Add('RMDir "$INSTDIR\' + $directory.Replace('$', '$$') + '"')
    }
    $install | Set-Content -LiteralPath (Join-Path $Stage 'install-files.nsh') -Encoding utf8BOM
    $uninstall | Set-Content -LiteralPath (Join-Path $Stage 'uninstall-files.nsh') -Encoding utf8BOM
    return $hashes
}

function Assert-NetOnReleaseArchive([string]$Zip, $Hashes) {
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        foreach ($entry in $archive.Entries) {
            if (!$entry.Name) { continue }
            if (!$Hashes.ContainsKey($entry.FullName) -or !$seen.Add($entry.FullName)) {
                throw "Unexpected or duplicate ZIP entry $($entry.FullName)"
            }
            $stream = $entry.Open()
            try { $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if ($actual -cne $Hashes[$entry.FullName]) { throw "ZIP content mismatch for $($entry.FullName)" }
        }
        if ($seen.Count -ne $Hashes.Count) { throw 'The ZIP is missing payload files.' }
    }
    finally { $archive.Dispose() }
}

function Publish-NetOnReleaseFiles([string]$Stage, [string]$ReleaseRoot, [string[]]$Names) {
    foreach ($name in $Names) {
        if ($name -ne [IO.Path]::GetFileName($name) -or !(Get-Item -LiteralPath (Join-Path $Stage $name) -Force).Length) {
            throw "Missing or empty staged release file $name"
        }
    }
    $lock = [IO.FileStream]::new((Join-Path $ReleaseRoot '.promoting'), [IO.FileMode]::CreateNew,
        [IO.FileAccess]::Write, [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)
    $changed = [Collections.Generic.Stack[string]]::new()
    try {
        foreach ($name in $Names) {
            $source = Join-Path $Stage $name
            $target = Join-Path $ReleaseRoot $name
            if ([IO.File]::Exists($target)) {
                [IO.File]::Replace($source, $target, (Join-Path $Stage "previous-$name"))
            } else {
                [IO.File]::Move($source, $target)
            }
            $changed.Push($name)
        }
    }
    catch {
        foreach ($name in $changed) {
            $backup = Join-Path $Stage "previous-$name"
            $target = Join-Path $ReleaseRoot $name
            try {
                if ([IO.File]::Exists($backup)) { [IO.File]::Move($backup, $target, $true) }
                else { [IO.File]::Delete($target) }
            }
            catch { Write-Warning "Unable to roll back $name. Check $Stage. $_" }
        }
        throw
    }
    finally { $lock.Dispose() }
}
