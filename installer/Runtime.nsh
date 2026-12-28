!include "Win\WinNT.nsh"
!include "WordFunc.nsh"
Var RuntimeRoot
Var RuntimeFound
Var RuntimeOverride

Function FindRuntimeRoot
  StrCpy $RuntimeOverride ""
  !ifdef TEST_RUNTIME_ROOT
    StrCpy $RuntimeRoot "${TEST_RUNTIME_ROOT}"
    Return
  !else
    ; Match apphost's search order. Windows on ARM can have both ARM64 and
    ; x64 runtimes installed, and only the latter can load this executable.
    ReadEnvStr $RuntimeRoot "DOTNET_ROOT_X64"
    ${If} $RuntimeRoot != ""
      IfFileExists "$RuntimeRoot\." 0 +3
      StrCpy $RuntimeOverride "DOTNET_ROOT_X64"
      Return
    ${EndIf}
    ReadEnvStr $RuntimeRoot "DOTNET_ROOT"
    ${If} $RuntimeRoot != ""
      IfFileExists "$RuntimeRoot\." 0 +3
      StrCpy $RuntimeOverride "DOTNET_ROOT"
      Return
    ${EndIf}
    ; The x64 runtime registers in the 32-bit view, even on x64 Windows.
    SetRegView 32
    ReadRegStr $RuntimeRoot HKLM "SOFTWARE\dotnet\Setup\InstalledVersions\x64" "InstallLocation"
    SetRegView 64
    ${If} $RuntimeRoot == ""
      StrCpy $RuntimeRoot "$PROGRAMFILES64\dotnet"
      ${If} ${IsNativeARM64}
        StrCpy $RuntimeRoot "$RuntimeRoot\x64"
      ${EndIf}
    ${EndIf}
  !endif
FunctionEnd

; Find the latest stable 10.0 patch containing the dependency manifest.
; A broken newer patch can shadow a healthy older one at application startup.
; $R0 = framework name, $R1 = result, $R2 = patch number.
Function FindFramework
  StrCpy $R1 ""
  StrCpy $R2 -1
  FindFirst $0 $1 "$RuntimeRoot\shared\$R0\10.0.*"
framework_loop:
  StrCmp $1 "" framework_done
  IfFileExists "$RuntimeRoot\shared\$R0\$1\$R0.deps.json" 0 framework_next
  StrCpy $2 $1 "" 5
  StrCmp $2 "" framework_next
  StrCpy $3 $2 1
  ${If} $3 == "0"
  ${AndIf} $2 != "0"
    Goto framework_next
  ${EndIf}
  StrCpy $3 0
framework_digit:
  StrCpy $4 $2 1 $3
  StrCmp $4 "" framework_valid
  ${StrStr} $5 "0123456789" $4
  StrCmp $5 "" framework_next
  IntOp $3 $3 + 1
  Goto framework_digit
framework_valid:
  ${If} $2 > $R2
    StrCpy $R1 $1
    StrCpy $R2 $2
  ${EndIf}
framework_next:
  FindNext $0 $1
  Goto framework_loop
framework_done:
  FindClose $0
FunctionEnd

; Check the PE machine field without loading runtime binaries into Setup.
; $R3 = file path, $R4 = 1 for an x64 PE file.
Function CheckX64Image
  StrCpy $R4 0
  ClearErrors
  FileOpen $6 "$R3" r
  IfErrors image_done
  FileReadWord $6 $7
  IntCmp $7 0x5a4d 0 image_close image_close
  FileSeek $6 60 SET
  FileReadWord $6 $7
  FileReadWord $6 $8
  IntOp $8 $8 << 16
  IntOp $7 $7 | $8
  FileSeek $6 $7 SET
  FileReadWord $6 $7
  FileReadWord $6 $8
  FileReadWord $6 $9
  IfErrors image_close
  ${If} $7 = 0x4550
  ${AndIf} $8 = 0
  ${AndIf} $9 = ${IMAGE_FILE_MACHINE_AMD64}
    StrCpy $R4 1
  ${EndIf}
image_close:
  FileClose $6
image_done:
FunctionEnd

; apphost selects a directory by version first. A valid older hostfxr.dll
; cannot rescue a missing or damaged file in the newest version directory.
; https://github.com/dotnet/runtime/blob/v10.0.0/src/native/corehost/fxr_resolver.cpp
Function FindHost
  StrCpy $R3 ""
  StrCpy $R6 "0.0.0"
  StrCpy $R7 ""
  FindFirst $0 $1 "$RuntimeRoot\host\fxr\*"
host_loop:
  StrCmp $1 "" host_done
  IfFileExists "$RuntimeRoot\host\fxr\$1\." 0 host_next
  StrCpy $2 0 ; offset
  StrCpy $3 0 ; dots
  StrCpy $4 "" ; current numeric component
host_char:
  StrCpy $5 $1 1 $2
  StrCmp $5 "" host_version
  StrCmp $5 "-" host_version
  StrCmp $5 "+" host_version
  ${If} $5 == "."
    StrCmp $4 "" host_next
    IntOp $3 $3 + 1
    StrCpy $4 ""
  ${Else}
    ${StrStr} $6 "0123456789" $5
    StrCmp $6 "" host_next
    StrCmp $4 "0" host_next
    StrCpy $4 "$4$5"
  ${EndIf}
  IntOp $2 $2 + 1
  Goto host_char
host_version:
  StrCmp $3 2 0 host_next
  StrCmp $4 "" host_next
  StrCpy $6 $1 $2
  ${VersionCompare} $6 $R6 $7
  StrCmp $7 2 host_next
  StrCpy $8 ""
  ${If} $5 == "-"
    StrCpy $8 $1 "" $2
    ${If} $7 == 0
      StrCmp $R7 "" host_next
      System::Call 'shlwapi::StrCmpLogicalW(w r8, w R7) i .r9'
      IntCmp $9 0 host_next host_next 0
    ${EndIf}
  ${EndIf}
  StrCpy $R3 "$RuntimeRoot\host\fxr\$1\hostfxr.dll"
  StrCpy $R6 $6
  StrCpy $R7 $8
host_next:
  FindNext $0 $1
  Goto host_loop
host_done:
  FindClose $0
FunctionEnd

Function CheckDesktopRuntime
  StrCpy $RuntimeFound 0
  Call FindRuntimeRoot
  StrCpy $R0 "Microsoft.WindowsDesktop.App"
  Call FindFramework
  StrCmp $R1 "" runtime_done
  IfFileExists "$RuntimeRoot\shared\$R0\$R1\System.Windows.Forms.dll" 0 runtime_done
  IfFileExists "$RuntimeRoot\shared\$R0\$R1\$R0.runtimeconfig.json" 0 runtime_done
  StrCpy $R5 $R2
  StrCpy $R0 "Microsoft.NETCore.App"
  Call FindFramework
  ; WindowsDesktop requests its matching .NETCore patch, allowing a higher one.
  IntCmp $R2 $R5 0 runtime_done 0
  StrCpy $R3 "$RuntimeRoot\shared\$R0\$R1\hostpolicy.dll"
  Call CheckX64Image
  StrCmp $R4 1 0 runtime_done
  StrCpy $R3 "$RuntimeRoot\shared\$R0\$R1\coreclr.dll"
  Call CheckX64Image
  StrCmp $R4 1 0 runtime_done
  Call FindHost
  StrCmp $R3 "" runtime_done
  Call CheckX64Image
  StrCpy $RuntimeFound $R4
runtime_done:
  ClearErrors
FunctionEnd
