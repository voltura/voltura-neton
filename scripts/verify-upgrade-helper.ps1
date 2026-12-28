$ErrorActionPreference = 'Stop'
$target = 'C:\Current Installation'
$previous = 'D:\Old Installation'
. (Join-Path $PSScriptRoot 'stop-previous-version.ps1') -InstallingVersion 1.0.14.0 -InstallDirectory $target -PreviousDirectory $previous

foreach ($case in @(
    @{ Path = "$target\Voltura.NetOn.exe"; Expected = $true },
    @{ Path = "$previous\Voltura.NetOn.dll"; Expected = $true },
    @{ Path = 'C:\Current Installation\Other\..\Voltura.NetOn.dll'; Expected = $true },
    @{ Path = 'C:\Current Installation (Portable)\Voltura.NetOn.exe'; Expected = $false },
    @{ Path = "$target\..\Portable\Voltura.NetOn.exe"; Expected = $false },
    @{ Path = '.\Voltura.NetOn.dll'; Expected = $false },
    @{ Path = ''; Expected = $false }
)) {
    if ((Test-NetOnInstallPath $case.Path) -ne $case.Expected) { throw "Incorrect upgrade target selection for '$($case.Path)'" }
}
Write-Output 'PASS: upgrades only target the current and previous install directories'
foreach ($case in @(
    @{ Command = 'dotnet.exe "C:\Current Installation\Voltura.NetOn.dll"'; Expected = "$target\Voltura.NetOn.dll" },
    @{ Command = '"C:\Program Files\dotnet\dotnet.exe" exec --runtimeconfig D:\Old" Installation"\config.json D:\Old" Installation"\Voltura.NetOn.dll'; Expected = "$previous\Voltura.NetOn.dll" },
    @{ Command = 'dotnet.exe exec --roll-forward LatestPatch .\Voltura.NetOn.dll'; Expected = '.\Voltura.NetOn.dll' },
    @{ Command = 'dotnet.exe "C:\Other App.dll" "C:\Current Installation\Voltura.NetOn.dll"'; Expected = $null },
    @{ Command = 'dotnet.exe exec --other "C:\Current Installation\Voltura.NetOn.dll"'; Expected = $null },
    @{ Command = 'dotnet.exe exec --depsfile "C:\Current Installation\Voltura.NetOn.dll" C:\Other.dll'; Expected = $null }
)) {
    if ((Get-NetOnFrameworkAssembly $case.Command) -ne $case.Expected) { throw "Incorrect upgrade assembly identification for $($case.Command)" }
}
Write-Output 'PASS: quoted framework host paths and options are parsed without picking up unrelated application arguments'
function Get-CimInstance {
    param($ClassName, $Filter, $ErrorAction)
    return @{ CommandLine = 'dotnet.exe "C:\Current Installation\Voltura.NetOn.dll"' }
}
if ((Get-NetOnProcessPath @{ ProcessName = 'dotnet'; Id = 42; Modules = @() }) -ne "$target\Voltura.NetOn.dll") {
    throw 'A managed app entry point was lost when the library was absent from native modules.'
}
Write-Output 'PASS: managed DLL entry point is identified without native-module enumeration'
