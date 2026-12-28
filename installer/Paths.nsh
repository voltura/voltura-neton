!include "Win\COM.nsh"

; Keep this in sync with the release payload. verify-installer.ps1 checks it
; against the generated file manifest before running the lifecycle tests.
!macro NetOnFiles CALLBACK
  Push "Voltura.NetOn.exe"
  Call ${CALLBACK}
  Push "Voltura.NetOn.dll"
  Call ${CALLBACK}
  Push "Voltura.NetOn.deps.json"
  Call ${CALLBACK}
  Push "Voltura.NetOn.runtimeconfig.json"
  Call ${CALLBACK}
  Push "NAudio.Core.dll"
  Call ${CALLBACK}
  Push "NAudio.Midi.dll"
  Call ${CALLBACK}
  Push "NAudio.WinMM.dll"
  Call ${CALLBACK}
  Push "System.Numerics.Tensors.dll"
  Call ${CALLBACK}
  Push "System.Management.dll"
  Call ${CALLBACK}
  Push "READ-ME.txt"
  Call ${CALLBACK}
  Push "THIRD-PARTY-NOTICES.txt"
  Call ${CALLBACK}
  Push "VOICE-CREDITS.txt"
  Call ${CALLBACK}
  Push "Uninstall.exe"
  Call ${CALLBACK}
!macroend

Function CheckFileConflict
  Pop $1
  IfFileExists "$INSTDIR\$1" 0 +2
  StrCpy $R8 $1
FunctionEnd

; Reject collisions before asking for elevation, stopping the application,
; or replacing any file. A registered install can be repaired in place.
Function CheckDestination
  StrCpy $R8 ""
  ; App-local hostfxr takes priority over the shared runtime setup checks.
  IfFileExists "$INSTDIR\hostfxr.dll" 0 +3
  StrCpy $R8 "hostfxr.dll"
  Return
  StrCmp $INSTDIR $PreviousInstallDir destination_ready
  IfFileExists "$INSTDIR\Voltura.NetOn.exe" 0 destination_check
  IfFileExists "$INSTDIR\Voltura.NetOn.dll" destination_ready
destination_check:
  !insertmacro NetOnFiles "CheckFileConflict"
destination_ready:
FunctionEnd

; A copied uninstaller must not delete matching files from an unrelated
; folder. An older install after a move still has its own app and assembly.
!macro UninstallLocation PREFIX
Function ${PREFIX}CheckUninstallLocation
  StrCpy $R8 1
  StrCmp $INSTDIR $PreviousInstallDir uninstall_location_done
  IfFileExists "$INSTDIR\Voltura.NetOn.exe" 0 uninstall_unrecognized
  IfFileExists "$INSTDIR\Voltura.NetOn.dll" uninstall_location_done
uninstall_unrecognized:
  StrCpy $R8 0
uninstall_location_done:
FunctionEnd
!macroend

; Compare the current target without running or resolving the shortcut.
; The registry's ownership marker alone can be stale after a user edit.
!macro ShortcutReader PREFIX
Function ${PREFIX}ShortcutMatches
  Pop $2
  Pop $3
  StrCpy $R8 0
  IfFileExists "$3" 0 shortcut_done
  !insertmacro ComHlpr_CreateInProcInstance ${CLSID_ShellLink} ${IID_IShellLink} r0 ""
  ${If} $0 P<> 0
    ${IUnknown::QueryInterface} $0 '("${IID_IPersistFile}",.r1)'
    ${If} $1 P<> 0
      ${IPersistFile::Load} $1 '(r3,0).r5'
      ${If} $5 = 0
        ${IShellLink::GetPath} $0 '(.r4,${NSIS_MAX_STRLEN},0,4).r5'
        ${If} $5 = 0
          ExpandEnvStrings $4 $4
          StrCmp $4 $2 0 +2
          StrCpy $R8 1
        ${EndIf}
      ${EndIf}
      ${IUnknown::Release} $1 ""
    ${EndIf}
    ${IUnknown::Release} $0 ""
  ${EndIf}
shortcut_done:
FunctionEnd
!macroend
!insertmacro ShortcutReader ""
!macro MatchesShortcut PREFIX LINK TARGET
  Push "${LINK}"
  Push "${TARGET}"
  Call ${PREFIX}ShortcutMatches
!macroend

; A moved installation can update a link to the old path. A user-created
; link with an unrelated target must be left alone.
Function CheckMenuLink
  Pop $R0
  Pop $R1
  StrCpy $R8 1
  IfFileExists "$R0" 0 menu_link_done
  !insertmacro MatchesShortcut "" "$R0" "$INSTDIR\$R1"
  StrCmp $R8 1 menu_link_done
  StrCmp $PreviousInstallDir "" menu_link_done
  !insertmacro MatchesShortcut "" "$R0" "$PreviousInstallDir\$R1"
menu_link_done:
FunctionEnd
