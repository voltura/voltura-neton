Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "StrFunc.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
${StrStr}
!ifndef APP_VERSION
  !error "Build with scripts/build-release.ps1"
!endif
!ifndef UNINSTALL_KEY
  !define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Voltura.NetOn"
!endif
!ifndef INSTALLER_KEY
  !define INSTALLER_KEY "Software\Voltura\NetOn\Installer"
!endif
!ifndef MENU_NAME
  !define MENU_NAME "Voltura NetOn"
!endif
!ifndef RUN_KEY
  !define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
!endif
!ifndef STARTUP_VALUE
  !define STARTUP_VALUE "Voltura NetOn"
!endif
!ifndef DESKTOP_LINK
  !define DESKTOP_LINK "$DESKTOP\Voltura NetOn.lnk"
!endif
Name "Voltura NetOn"
OutFile "${OUTPUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\Voltura NetOn"
InstallDirRegKey HKCU "${INSTALLER_KEY}" "InstallDir"
RequestExecutionLevel user
ManifestDPIAware true
ManifestDPIAwareness PerMonitorV2,PerMonitor
ManifestSupportedOS Win10
SetFont "Segoe UI" 9
BrandingText "Voltura AB"
SetCompressor /SOLID lzma
SetOverwrite on
AllowSkipFiles off
VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey "ProductName" "Voltura NetOn"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "CompanyName" "Voltura AB"
VIAddVersionKey "FileDescription" "Voltura NetOn installer"
VIAddVersionKey "FileVersion" "${APP_VERSION}.0"
VIAddVersionKey "LegalCopyright" "Voltura AB"
!define MUI_ICON "..\appicon.ico"
!define MUI_UNICON "..\appicon.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "art\wizard.bmp"
!define MUI_WELCOMEFINISHPAGE_BITMAP_STRETCH FitControl
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_RIGHT
!define MUI_HEADERIMAGE_BITMAP "art\header.bmp"
!define MUI_HEADERIMAGE_BITMAP_STRETCH FitControl
!define MUI_BGCOLOR "F7F9F5"
!define MUI_TEXTCOLOR "20352B"
!define MUI_WELCOMEPAGE_TITLE "Welcome to NetOn"
!define MUI_WELCOMEPAGE_TEXT "Internet on or off, whenever you choose.$\r$\n$\r$\nSetup will add NetOn to your PC.$\r$\n$\r$\nClick Next to get started."
!define MUI_ABORTWARNING
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "You're all set."
!define MUI_FINISHPAGE_TEXT "Open Voltura NetOn from the Start menu.$\r$\n$\r$\nLeft-click the icon next to the clock to turn internet access off or on. Right-click and choose Open NetOn to see the main window."
!define MUI_FINISHPAGE_RUN "$INSTDIR\Voltura.NetOn.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Start NetOn"
!define MUI_FINISHPAGE_RUN_FUNCTION StartNetOn
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
!include "Runtime.nsh"
Var RuntimeExitCode
Var HadRunningNetOn
Var PreviousInstallDir
Var SetupMutex
!include "Paths.nsh"
!insertmacro ShortcutReader "un."
!insertmacro UninstallLocation "un."

!macro AcquireSetupMutex PREFIX
Function ${PREFIX}AcquireSetupMutex
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Global\Voltura.NetOn.Setup.${MENU_NAME}") p .r0 ?e'
  Pop $1
  ${If} $0 == 0
  ${OrIf} $1 == 183
    ${If} $0 != 0
      System::Call 'kernel32::CloseHandle(p r0)'
    ${EndIf}
    IfSilent mutex_busy
    MessageBox MB_OK|MB_ICONINFORMATION "Another NetOn setup is already open. Close it and try again."
mutex_busy:
    SetErrorLevel 1618
    Quit
  ${EndIf}
  StrCpy $SetupMutex $0
FunctionEnd
!macroend
!insertmacro AcquireSetupMutex ""
!insertmacro AcquireSetupMutex "un."

Function ClosePreviousVersion
  ; A clean install has no previous process to close. In particular it should
  ; not depend on PowerShell script execution when the runtime is present.
  IfFileExists "$INSTDIR\Voltura.NetOn.exe" close_previous
  IfFileExists "$INSTDIR\Voltura.NetOn.dll" close_previous
  ${If} $PreviousInstallDir != ""
    IfFileExists "$PreviousInstallDir\Voltura.NetOn.exe" close_previous
    IfFileExists "$PreviousInstallDir\Voltura.NetOn.dll" close_previous
  ${EndIf}
  Return
close_previous:
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  !ifdef TEST_UPGRADE_HELPER
    File "/oname=stop-previous-version.ps1" "${TEST_UPGRADE_HELPER}"
  !else
    File "/oname=stop-previous-version.ps1" "..\scripts\stop-previous-version.ps1"
  !endif
  StrCpy $0 ""
  ${If} $PreviousInstallDir != ""
    StrCpy $0 ' -PreviousDirectory $\"$PreviousInstallDir$\"'
  ${EndIf}
  nsExec::ExecToLog '$\"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe$\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $\"$PLUGINSDIR\stop-previous-version.ps1$\" -InstallingVersion ${APP_VERSION}.0 -InstallDirectory $\"$INSTDIR$\"$0'
  Pop $0
  ${If} $0 == 10
    StrCpy $HadRunningNetOn 1
  ${ElseIf} $0 == 1223
    SetErrorLevel 1223
    Quit
  ${ElseIf} $0 != 0
    IfSilent close_failed
    MessageBox MB_OK|MB_ICONEXCLAMATION "Setup could not close the running NetOn. Exit it from its tray menu and try again."
close_failed:
    SetErrorLevel 1618
    Quit
  ${EndIf}
FunctionEnd

Function StartNetOn
  ClearErrors
  Exec '$\"$INSTDIR\Voltura.NetOn.exe$\"'
  ${If} ${Errors}
    DetailPrint "NetOn was installed but could not be started."
    MessageBox MB_OK|MB_ICONEXCLAMATION "NetOn was installed, but Windows could not start it. Try opening Voltura NetOn from the Start menu." /SD IDOK
  ${EndIf}
FunctionEnd

Function .onInstSuccess
  IfSilent 0 start_done
  ${If} ${RebootFlag}
    SetErrorLevel 3010
    Return
  ${EndIf}
  ${If} $HadRunningNetOn == 1
    Call StartNetOn
  ${EndIf}
start_done:
FunctionEnd
Function .onInit
  Call AcquireSetupMutex
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "Voltura NetOn requires 64-bit Windows." /SD IDOK
    SetErrorLevel 1633
    Quit
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "Voltura NetOn requires Windows 10 or later." /SD IDOK
    SetErrorLevel 1633
    Quit
  ${EndIf}
  ${If} ${IsNativeARM64}
  ${AndIfNot} ${AtLeastWin11}
    MessageBox MB_OK|MB_ICONSTOP "The x64 version of NetOn requires Windows 11 on Arm." /SD IDOK
    SetErrorLevel 1633
    Quit
  ${EndIf}
  SetRegView 64
  SetShellVarContext current
  ReadRegStr $PreviousInstallDir HKCU "${INSTALLER_KEY}" "InstallDir"
FunctionEnd

Function EnsureDesktopRuntime
  Call CheckDesktopRuntime
  ${If} $RuntimeFound == 1
    Return
  ${EndIf}
  DetailPrint "Setting up required Windows components..."
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  !ifdef TEST_RUNTIME_HELPER
    File "/oname=install-runtime.ps1" "${TEST_RUNTIME_HELPER}"
  !else
    File "/oname=install-runtime.ps1" "..\scripts\install-runtime.ps1"
  !endif
  nsExec::ExecToLog '$\"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe$\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $\"$PLUGINSDIR\install-runtime.ps1$\"'
  Pop $RuntimeExitCode
  ${If} $RuntimeExitCode == 1618
    MessageBox MB_OK|MB_ICONINFORMATION "Another Windows installation is in progress. Wait for it to finish and run NetOn Setup again." /SD IDOK
    SetErrorLevel 1618
    Quit
  ${EndIf}
  ${If} $RuntimeExitCode == 1223
    IfSilent runtime_canceled
    MessageBox MB_OK|MB_ICONINFORMATION "Setup was canceled. NetOn has not been installed."
runtime_canceled:
    SetErrorLevel 1223
    Quit
  ${EndIf}
  ${If} $RuntimeExitCode != 0
  ${AndIf} $RuntimeExitCode != 3010
    IfSilent runtime_failed
    MessageBox MB_OK|MB_ICONSTOP "Setup could not install .NET 10 Desktop Runtime (x64). Install it from Microsoft and run Setup again."
runtime_failed:
    SetErrorLevel 1603
    Quit
  ${EndIf}
  Call CheckDesktopRuntime
  ${If} $RuntimeFound != 1
    ${If} $RuntimeExitCode != 3010
      ${If} $RuntimeOverride != ""
        MessageBox MB_OK|MB_ICONSTOP "$RuntimeOverride points to a folder without a working .NET 10 Desktop Runtime (x64). Check that environment variable and run Setup again." /SD IDOK
      ${Else}
        MessageBox MB_OK|MB_ICONSTOP "The .NET 10 Desktop Runtime (x64) is still unavailable. Repair it in Windows Settings and run Setup again." /SD IDOK
      ${EndIf}
      Goto runtime_failed
    ${EndIf}
    IfSilent runtime_unavailable
    MessageBox MB_OK|MB_ICONINFORMATION "Restart Windows, then run Setup again to finish installing NetOn."
runtime_unavailable:
    SetErrorLevel 3010
    Quit
  ${EndIf}
  ${If} $RuntimeExitCode == 3010
    SetRebootFlag true
  ${EndIf}
FunctionEnd
!macro ProductChecks PREFIX ACCESS
Function ${PREFIX}CheckProductFile
  Pop $1
  IfFileExists "$INSTDIR\$1" 0 ready
retry:
  System::Call 'kernel32::GetFileAttributesW(w "$INSTDIR\$1") i .r0'
  IntOp $0 $0 & ${FILE_ATTRIBUTE_READONLY}
  ${If} $0 != 0
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$1 is read-only. Clear the read-only attribute before continuing." /SD IDCANCEL IDRETRY retry
    SetErrorLevel 1603
    Quit
  ${EndIf}
  System::Call 'kernel32::CreateFileW(w "$INSTDIR\$1", i ${ACCESS}, i 7, p 0, i 3, i 0, p 0) p .r0'
  ${If} $0 == -1
    IfSilent inuse
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Setup cannot access $1. Exit NetOn from its tray menu and close any programs using this file." IDRETRY retry
inuse:
    SetErrorLevel 1618
    Quit
  ${EndIf}
  System::Call 'kernel32::CloseHandle(p r0)'
ready:
FunctionEnd

; A framework-hosted session can lock the DLL while leaving the EXE free.
; Check every shipped file before overwriting or deleting the first one.
Function ${PREFIX}CheckClosed
  !insertmacro NetOnFiles "${PREFIX}CheckProductFile"
FunctionEnd

; Recognize both command formats written by AppLaunch.StartupCommand.
; $R6 is the directory being upgraded or removed. $R7 is the result.
Function ${PREFIX}CheckStartup
  StrCpy $R7 0
  ReadRegStr $0 HKCU "${RUN_KEY}" "${STARTUP_VALUE}"
  ${If} $0 == '$\"$R6\Voltura.NetOn.exe$\"'
  ${OrIf} $0 == '$R6\Voltura.NetOn.exe'
    StrCpy $R7 1
    Return
  ${EndIf}
  StrCpy $1 $0 1
  StrCmp $1 '$\"' 0 startup_done
  StrCpy $2 1
startup_host:
  StrCpy $1 $0 1 $2
  StrCmp $1 "" startup_done
  StrCmp $1 '$\"' startup_assembly
  IntOp $2 $2 + 1
  Goto startup_host
startup_assembly:
  StrCpy $1 $0 "" $2
  StrCmp $1 '$\" $\"$R6\Voltura.NetOn.dll$\"' 0 startup_done
  IntOp $2 $2 - 11
  StrCpy $1 $0 11 $2
  StrCmp $1 "\dotnet.exe" 0 startup_done
  StrCpy $R7 1
startup_done:
FunctionEnd
!macroend
!insertmacro ProductChecks "" 0x40000000
!insertmacro ProductChecks "un." 0x00010000

Function InstallationFailed
  MessageBox MB_OK|MB_ICONSTOP "Setup could not write the NetOn files or shortcuts. Check the destination and permissions, then run Setup again." /SD IDOK
  SetErrorLevel 1603
  Quit
FunctionEnd

Section "Voltura NetOn (required)" MainSection
  SectionIn RO
  Call CheckDestination
  ${If} $R8 != ""
    MessageBox MB_OK|MB_ICONSTOP "The selected folder already contains $R8. Choose a separate folder for NetOn." /SD IDOK
    SetErrorLevel 1603
    Quit
  ${EndIf}
  Push "Voltura.NetOn.exe"
  Push "$SMPROGRAMS\${MENU_NAME}\Voltura NetOn.lnk"
  Call CheckMenuLink
  StrCmp $R8 1 0 menu_conflict
  Push "Uninstall.exe"
  Push "$SMPROGRAMS\${MENU_NAME}\Uninstall.lnk"
  Call CheckMenuLink
  StrCmp $R8 1 menu_ready
menu_conflict:
  MessageBox MB_OK|MB_ICONSTOP "This Start menu shortcut points to a different application. Rename the shortcut and run Setup again.$\r$\n$\r$\n$R0" /SD IDOK
  SetErrorLevel 1603
  Quit
menu_ready:
  Call EnsureDesktopRuntime
  Call ClosePreviousVersion
  Call CheckClosed
  ClearErrors
  !include "${INSTALL_FILES}"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  ${If} ${Errors}
    Call InstallationFailed
  ${EndIf}
  ${If} $PreviousInstallDir != ""
    StrCpy $R6 $PreviousInstallDir
    Call CheckStartup
    ${If} $R7 == 1
      ClearErrors
      WriteRegStr HKCU "${RUN_KEY}" "${STARTUP_VALUE}" '$\"$INSTDIR\Voltura.NetOn.exe$\"'
      ${If} ${Errors}
        Call InstallationFailed
      ${EndIf}
    ${EndIf}
    ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "DesktopShortcut"
    ${If} $0 == $PreviousInstallDir
      !insertmacro MatchesShortcut "" "${DESKTOP_LINK}" "$PreviousInstallDir\Voltura.NetOn.exe"
      StrCmp $R8 1 0 desktop_removed
      ClearErrors
      CreateShortcut "${DESKTOP_LINK}" "$INSTDIR\Voltura.NetOn.exe"
      ${If} ${Errors}
        Call InstallationFailed
      ${EndIf}
      WriteRegStr HKCU "${UNINSTALL_KEY}" "DesktopShortcut" "$INSTDIR"
      ${If} ${Errors}
        Call InstallationFailed
      ${EndIf}
      Goto desktop_updated
desktop_removed:
      DeleteRegValue HKCU "${UNINSTALL_KEY}" "DesktopShortcut"
desktop_updated:
    ${EndIf}
  ${EndIf}
  ClearErrors
  WriteRegStr HKCU "${INSTALLER_KEY}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "Voltura NetOn"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "Voltura AB"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" '$\"$INSTDIR\Voltura.NetOn.exe$\",0'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '$\"$INSTDIR\Uninstall.exe$\" /S'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "URLInfoAbout" "https://github.com/voltura/voltura-neton"
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  ${If} ${Errors}
    Call InstallationFailed
  ${EndIf}
  ; Don't recurse through unrelated files in a custom destination.
  SectionGetSize ${MainSection} $0
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" $0
  ClearErrors
  CreateDirectory "$SMPROGRAMS\${MENU_NAME}"
  CreateShortcut "$SMPROGRAMS\${MENU_NAME}\Voltura NetOn.lnk" "$INSTDIR\Voltura.NetOn.exe"
  CreateShortcut "$SMPROGRAMS\${MENU_NAME}\Uninstall.lnk" "$INSTDIR\Uninstall.exe"
  ${If} ${Errors}
    Call InstallationFailed
  ${EndIf}
SectionEnd
Section /o "Desktop shortcut" DesktopSection
  IfFileExists "${DESKTOP_LINK}" 0 desktop_create
  !insertmacro MatchesShortcut "" "${DESKTOP_LINK}" "$INSTDIR\Voltura.NetOn.exe"
  ${If} $R8 != 1
    MessageBox MB_OK|MB_ICONINFORMATION "A different shortcut already uses that name on your desktop. Open NetOn from the Start menu." /SD IDOK
    Goto desktop_skip
  ${EndIf}
desktop_create:
  ClearErrors
  CreateShortcut "${DESKTOP_LINK}" "$INSTDIR\Voltura.NetOn.exe"
  ${If} ${Errors}
    Call InstallationFailed
  ${EndIf}
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DesktopShortcut" "$INSTDIR"
  ${If} ${Errors}
    Call InstallationFailed
  ${EndIf}
desktop_skip:
SectionEnd
Function un.onInit
  Call un.AcquireSetupMutex
  SetRegView 64
  SetShellVarContext current
FunctionEnd
Section "Uninstall"
  ReadRegStr $PreviousInstallDir HKCU "${INSTALLER_KEY}" "InstallDir"
  Call un.CheckUninstallLocation
  ${If} $R8 != 1
    ReadRegStr $PreviousInstallDir HKCU "${UNINSTALL_KEY}" "InstallLocation"
    Call un.CheckUninstallLocation
    ${If} $R8 != 1
      MessageBox MB_OK|MB_ICONSTOP "This folder does not contain a NetOn installation. Uninstall NetOn from Windows Settings." /SD IDOK
      SetErrorLevel 1605
      Quit
    ${EndIf}
  ${EndIf}
  Call un.CheckClosed
  ClearErrors
  !include "${UNINSTALL_FILES}"
  ${If} ${Errors}
    MessageBox MB_OK|MB_ICONSTOP "Some NetOn files could not be removed. Close any programs using them and run Uninstall again." /SD IDOK
    SetErrorLevel 1603
    Quit
  ${EndIf}
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  ReadRegStr $0 HKCU "${INSTALLER_KEY}" "InstallDir"
  ${If} $0 == "$INSTDIR"
    !insertmacro MatchesShortcut "un." "$SMPROGRAMS\${MENU_NAME}\Voltura NetOn.lnk" "$INSTDIR\Voltura.NetOn.exe"
    StrCmp $R8 1 0 +2
    Delete "$SMPROGRAMS\${MENU_NAME}\Voltura NetOn.lnk"
    !insertmacro MatchesShortcut "un." "$SMPROGRAMS\${MENU_NAME}\Uninstall.lnk" "$INSTDIR\Uninstall.exe"
    StrCmp $R8 1 0 +2
    Delete "$SMPROGRAMS\${MENU_NAME}\Uninstall.lnk"
    RMDir "$SMPROGRAMS\${MENU_NAME}"
    DeleteRegKey HKCU "${INSTALLER_KEY}"
  ${EndIf}
  ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "DesktopShortcut"
  ${If} $0 == "$INSTDIR"
    !insertmacro MatchesShortcut "un." "${DESKTOP_LINK}" "$INSTDIR\Voltura.NetOn.exe"
    StrCmp $R8 1 0 +2
    Delete "${DESKTOP_LINK}"
  ${EndIf}
  StrCpy $R6 $INSTDIR
  Call un.CheckStartup
  ${If} $R7 == 1
    DeleteRegValue HKCU "${RUN_KEY}" "${STARTUP_VALUE}"
  ${EndIf}
  ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ${If} $0 == "$INSTDIR"
    DeleteRegKey HKCU "${UNINSTALL_KEY}"
  ${EndIf}
SectionEnd
