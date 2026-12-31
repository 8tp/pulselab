Unicode true
RequestExecutionLevel user
SetCompressor zlib
Name "PulseLab"
OutFile "PulseLab-x64.exe"
InstallDir "$LOCALAPPDATA\Programs\PulseLab"
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "Sections.nsh"
!include "generated.nsh"
!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\PulseLab"
!define MUI_ICON "app.ico"
!define MUI_UNICON "app.ico"
!define MUI_COMPONENTSPAGE_NODESC
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro Languages
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "PulseLab"
VIAddVersionKey "FileDescription" "PulseLab Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "PulseLab contributors"

Section "PulseLab"
  SectionIn RO
  SetShellVarContext current
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\PulseLab"
  SetRegView 64
  ReadRegStr $0 HKCU "${ARP}" "UninstallString"
  StrCmp $0 "" 0 conflict
  IfFileExists "$INSTDIR\*.*" conflict
  IfFileExists "$INSTDIR" conflict
  IfFileExists "$SMPROGRAMS\PulseLab.lnk" conflict
  SectionGetFlags 1 $0
  IntOp $0 $0 & ${SF_SELECTED}
  StrCmp $0 0 ready
  IfFileExists "$DESKTOP\PulseLab.lnk" conflict ready
conflict:
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(conflict)" /SD IDOK
  SetErrorLevel 2
  Abort
ready:
  ClearErrors
  SetOutPath "$INSTDIR"
  IfErrors failed
  File /r "payload\*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\PulseLab.lnk" "$INSTDIR\PulseLab.exe"
  WriteRegStr HKCU "${ARP}" "DisplayName" "PulseLab"
  WriteRegStr HKCU "${ARP}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${ARP}" "DisplayIcon" "$INSTDIR\PulseLab.exe"
  WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${ARP}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${ARP}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${ARP}" "NoModify" 1
  WriteRegDWORD HKCU "${ARP}" "NoRepair" 1
  IfErrors failed done
failed:
  Delete "$SMPROGRAMS\PulseLab.lnk"
  DeleteRegKey HKCU "${ARP}"
  !insertmacro RemovePayload
  !insertmacro RemoveFolders
  Delete "$INSTDIR\Uninstall.exe"
  SetOutPath "$TEMP"
  RMDir "$INSTDIR"
  SetErrorLevel 3
  Abort
done:
SectionEnd

Section /o "$(desktop)" DesktopSection
  CreateShortcut "$DESKTOP\PulseLab.lnk" "$INSTDIR\PulseLab.exe"
  IfErrors +2
  WriteRegDWORD HKCU "${ARP}" "Desktop" 1
SectionEnd

Function .onInit
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/DESKTOP" $1
  IfErrors +2
  SectionSetFlags ${DesktopSection} ${SF_SELECTED}
FunctionEnd

!macro CheckClosed host
  IfFileExists "$INSTDIR\${host}" 0 +4
  System::Call 'kernel32::CreateFileW(w "$INSTDIR\${host}", i 0xC0000000, i 0, p 0, i 3, i 0, p 0) p.r0'
  IntCmp $0 -1 refuse
  System::Call 'kernel32::CloseHandle(p r0)'
!macroend

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64
  StrCmp $INSTDIR "$LOCALAPPDATA\Programs\PulseLab" 0 refuse
  ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
  StrCmp $0 $INSTDIR 0 refuse
  !insertmacro CheckClosed "PulseLab.exe"
  !insertmacro CheckClosed "cli\pulselab.exe"
  SetOutPath "$TEMP"
  ClearErrors
  !insertmacro RemovePayload
  IfErrors refuse
  !insertmacro RemoveFolders
  ReadRegDWORD $0 HKCU "${ARP}" "Desktop"
  StrCmp $0 1 0 +2
  Delete "$DESKTOP\PulseLab.lnk"
  Delete "$SMPROGRAMS\PulseLab.lnk"
  DeleteRegKey HKCU "${ARP}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Return
refuse:
  MessageBox MB_OK|MB_ICONEXCLAMATION "$(busy)" /SD IDOK
  SetErrorLevel 4
  Abort
SectionEnd
