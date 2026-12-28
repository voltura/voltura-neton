param(
    [Parameter(Mandatory)][version]$InstallingVersion,
    [Parameter(Mandatory)][string]$InstallDirectory,
    [string]$PreviousDirectory,
    [switch]$Elevated,
    [int]$OnlyProcessId = 0
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$currentSession = [Diagnostics.Process]::GetCurrentProcess().SessionId
function Test-NetOnInstallPath([string]$Path) {
    try {
        if (-not [IO.Path]::IsPathRooted($Path)) { return $false }
        $directory = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Path))
        foreach ($candidate in $InstallDirectory, $PreviousDirectory) {
            if ($candidate -and $directory -eq [IO.Path]::GetFullPath($candidate).TrimEnd('\')) { return $true }
        }
    } catch { return $false }
    return $false
}
function Get-NetOnFrameworkAssembly([string]$Command) {
    try {
        $arguments = @([regex]::Matches($Command, '(?:"[^"]*"|[^\s"]+)+') | ForEach-Object { $_.Value.Replace('"', '') })
        $index = 1
        if ($arguments.Count -gt 1 -and $arguments[1] -eq 'exec') { $index++ }
        $hostOptions = @('--additionalprobingpath', '--additional-deps', '--depsfile', '--runtimeconfig', '--roll-forward', '--fx-version', '--roll-forward-on-no-candidate-fx', '--apply-patches')
        while ($index -lt $arguments.Count) {
            $argument = $arguments[$index]
            if ($argument.StartsWith('--')) {
                $option = $argument.Split('=')[0]
                if ($option -notin $hostOptions) { return }
                if ($argument.Contains('=')) { $index++ } else { $index += 2 }
                continue
            }
            # Only the entry assembly counts. A library or an application argument
            # named NetOn must never make an unrelated dotnet process a target.
            if ([IO.Path]::GetFileName($argument) -eq 'Voltura.NetOn.dll') { return $argument }
            return
        }
    } catch { return }
}
function Get-NetOnProcessPath($Process) {
    if ($Process.ProcessName -ne 'dotnet') { return $Process.Path }
    $command = (Get-CimInstance Win32_Process -Filter "ProcessId=$($Process.Id)" -ErrorAction Stop).CommandLine
    $assembly = Get-NetOnFrameworkAssembly $command
    if (-not $assembly) { return }
    if ([IO.Path]::IsPathRooted($assembly)) { return $assembly }
    # A relative entry argument is relative to the target process's working
    # directory, never to the setup helper's temporary directory.
    return ($Process.Modules | Where-Object { $_.ModuleName -eq 'Voltura.NetOn.dll' } | Select-Object -First 1).FileName
}
if ($MyInvocation.InvocationName -eq '.') { return }
$running = @(Get-Process -Name 'Voltura.NetOn', 'dotnet' -ErrorAction SilentlyContinue | Where-Object {
    try {
        if ($_.SessionId -ne $currentSession -or ($OnlyProcessId -ne 0 -and $_.Id -ne $OnlyProcessId)) { return $false }
        $path = Get-NetOnProcessPath $_
        # An elevated native process can hide its path from the initial scan.
        # Validate it again after elevation before sending any exit signal.
        return ($_.ProcessName -eq 'Voltura.NetOn' -and -not $path) -or (Test-NetOnInstallPath $path)
    } catch { return $false } # Processes may exit while the candidate list is being read.
})
if ($running.Count -eq 0) { exit 0 }
$administrator = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $administrator -and -not $Elevated) {
    try {
        $arguments = @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $PSCommandPath + '"'),
            '-InstallingVersion', $InstallingVersion.ToString(), '-OnlyProcessId', $OnlyProcessId, '-Elevated',
            '-InstallDirectory', ('"' + [IO.Path]::GetFullPath($InstallDirectory).TrimEnd('\') + '"'))
        if ($PreviousDirectory) { $arguments += @('-PreviousDirectory', ('"' + [IO.Path]::GetFullPath($PreviousDirectory).TrimEnd('\') + '"')) }
        $helper = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -ArgumentList $arguments -Verb RunAs -WindowStyle Hidden -Wait -PassThru
        exit $helper.ExitCode
    } catch {
        $reason = $_.Exception.GetBaseException()
        if ($reason -is [ComponentModel.Win32Exception] -and $reason.NativeErrorCode -eq 1223) { exit 1223 }
        throw
    }
}
$stopped = $false
foreach ($process in $running) {
    if ($process.HasExited) { continue }
    $frameworkHost = $process.ProcessName -eq 'dotnet'
    try { $path = Get-NetOnProcessPath $process }
    catch { if ($process.HasExited) { continue }; throw }
    if (-not $path) { if ($process.HasExited) { continue }; throw 'Cannot identify the running NetOn executable.' }
    if (-not (Test-NetOnInstallPath $path)) { continue }
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
    $expectedFile = if ($frameworkHost) { 'Voltura.NetOn.dll' } else { 'Voltura.NetOn.exe' }
    if ($info.ProductName -ne 'Voltura NetOn' -or $info.CompanyName -notlike 'Voltura*' -or [IO.Path]::GetFileName($path) -ne $expectedFile) { continue }
    $version = [version]$info.FileVersion
    if ($version -gt $InstallingVersion) { continue }
    # Newer versions can exit gracefully through their per-user named event.
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $event = $null
    try {
        $event = [Threading.EventWaitHandle]::OpenExisting("Local\Voltura.NetOn.v2.$sid.Exit.$($process.Id)")
        [void]$event.Set()
    } catch { if (-not $process.HasExited) { [void]$process.CloseMainWindow() } }
    finally { if ($event) { $event.Dispose() } }
    # Versions with the exit event might still be saving recovery state.
    # Never force-terminate them during a network change.
    if ($version -ge [version]'1.0.5.0') {
        if (-not $process.WaitForExit(15000)) { throw 'Exit NetOn from its tray menu before installing.' }
    } elseif (-not $process.WaitForExit(5000)) {
        try { $process.Kill() } catch { if (-not $process.HasExited) { throw } }
        if (-not $process.WaitForExit(10000)) { throw 'NetOn did not stop before installation.' }
    }
    $stopped = $true
}
if ($stopped) { exit 10 }
exit 0
