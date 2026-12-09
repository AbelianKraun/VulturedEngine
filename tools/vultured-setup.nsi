Unicode true
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetDateSave off
CRCCheck force

!include "MUI2.nsh"
!include "x64.nsh"
!include "WordFunc.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"
!include "${PAYLOAD_INCLUDE}"
!define REG "Software\Microsoft\Windows\CurrentVersion\Uninstall\Vultured"
!define EDITOR "Vultured.Editor.exe"

Name "Vultured"
OutFile "${SETUP_FILE}"
InstallDir "$LOCALAPPDATA\Programs\Vultured"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Vultured"
VIAddVersionKey "FileDescription" "Vultured Setup for Windows x64"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "CompanyName" "Vultured contributors"
VIAddVersionKey "LegalCopyright" "Copyright (c) Vultured contributors"
!define MUI_ICON "${BRAND_ICON}"
!define MUI_UNICON "${BRAND_ICON}"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${VERSION}\${EDITOR}"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\${VERSION}\SETUP.txt"
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Open the quick start"
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_PAGE_CUSTOMFUNCTION_SHOW FinishShow
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Var oldPath
Var oldVersion
Var target
; 1 when the editor started this Setup to update itself (/update): it waits for that editor to close and offers to reopen it.
Var updating

; The editor that started an update is still closing: give it a few seconds to release its executable.
!macro WaitClosed PATH
  ${If} ${FileExists} "${PATH}\${EDITOR}"
    StrCpy $1 0
    ${Do}
      ClearErrors
      FileOpen $0 "${PATH}\${EDITOR}" a
      ${IfNot} ${Errors}
        FileClose $0
        ${Break}
      ${EndIf}
      IntOp $1 $1 + 1
      ${If} $1 >= 60
        ${Break}
      ${EndIf}
      Sleep 250
    ${Loop}
  ${EndIf}
!macroend

Function FinishShow
  ${If} $updating == 1
    SendMessage $mui.FinishPage.Run ${BM_SETCHECK} ${BST_CHECKED} 0
  ${EndIf}
FunctionEnd

!macro RequireClosed PATH
  ${If} ${FileExists} "${PATH}\${EDITOR}"
    ClearErrors
    FileOpen $0 "${PATH}\${EDITOR}" a
    ${If} ${Errors}
      MessageBox MB_ICONSTOP "Close the Vultured editor before continuing." /SD IDOK
      SetErrorLevel 1
      Abort
    ${EndIf}
    FileClose $0
  ${EndIf}
!macroend

Function .onInit
  ${Unless} ${IsNativeAMD64}
    MessageBox MB_ICONSTOP "Vultured requires Windows x64." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndUnless}
  System::Call 'kernel32::CreateMutexW(p0,i0,w"Local\VulturedSetup")p.r0 ?e'
  Pop $1
  ${If} $0 == 0
  ${OrIf} $1 == 183
    MessageBox MB_ICONSTOP "A Vultured Setup is already running." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  SetShellVarContext current
  SetRegView 64
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/update" $R1
  ${IfNot} ${Errors}
    StrCpy $updating 1
  ${EndIf}
  ReadRegStr $oldPath HKCU "${REG}" "InstallLocation"
  ReadRegStr $oldVersion HKCU "${REG}" "DisplayVersion"
  ${If} $oldVersion != ""
    ${If} $oldPath != "$INSTDIR\$oldVersion"
      MessageBox MB_ICONSTOP "The existing installation is registered in another folder." /SD IDOK
      SetErrorLevel 1
      Abort
    ${EndIf}
    ${VersionCompare} "${VERSION}" "$oldVersion" $0
    ${If} $0 != 1
      MessageBox MB_ICONSTOP "This or a newer Vultured version is installed. Use Installed apps to remove it before reinstalling." /SD IDOK
      SetErrorLevel 1
      Abort
    ${EndIf}
    ${If} $updating == 1
      !insertmacro WaitClosed "$oldPath"
    ${EndIf}
    !insertmacro RequireClosed "$oldPath"
  ${EndIf}
  StrCpy $target "$INSTDIR\${VERSION}"
  ${If} ${FileExists} "$target\*.*"
    MessageBox MB_ICONSTOP "The destination already contains files: $target" /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
FunctionEnd

Function un.onInit
  !insertmacro RequireClosed "$INSTDIR"
FunctionEnd

Section "Vultured"
  ClearErrors
  SetOutPath "$target"
  !insertmacro InstallPayload
  IfErrors failed
  SetOutPath "$target"
  WriteUninstaller "$target\Uninstall.exe"
  IfErrors failed
  CreateShortcut "$SMPROGRAMS\Vultured.lnk" "$target\${EDITOR}"
  IfErrors failed
  WriteRegStr HKCU "${REG}" "InstallLocation" "$target"
  IfErrors failed
  WriteRegStr HKCU "${REG}" "DisplayVersion" "${VERSION}"
  IfErrors failed
  WriteRegStr HKCU "${REG}" "DisplayName" "Vultured"
  WriteRegStr HKCU "${REG}" "Publisher" "Vultured contributors"
  WriteRegStr HKCU "${REG}" "DisplayIcon" "$target\${EDITOR}"
  WriteRegStr HKCU "${REG}" "UninstallString" '"$target\Uninstall.exe"'
  WriteRegStr HKCU "${REG}" "QuietUninstallString" '"$target\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${REG}" "NoModify" 1
  WriteRegDWORD HKCU "${REG}" "NoRepair" 1
  IfErrors failed
  ; The old uninstaller removes only the files supplied with that release.
  ${If} $oldPath != ""
  ${AndIf} ${FileExists} "$oldPath\Uninstall.exe"
    ExecWait '"$oldPath\Uninstall.exe" /S _?=$oldPath' $0
    ${If} $0 == 0
      Delete "$oldPath\Uninstall.exe"
      RMDir "$oldPath"
    ${EndIf}
  ${EndIf}
  Return
failed:
  SetOutPath "$TEMP"
  ${If} $oldPath != ""
    SetOutPath "$oldPath"
    CreateShortcut "$SMPROGRAMS\Vultured.lnk" "$oldPath\${EDITOR}"
    WriteRegStr HKCU "${REG}" "InstallLocation" "$oldPath"
    WriteRegStr HKCU "${REG}" "DisplayVersion" "$oldVersion"
    WriteRegStr HKCU "${REG}" "DisplayIcon" "$oldPath\${EDITOR}"
    WriteRegStr HKCU "${REG}" "UninstallString" '"$oldPath\Uninstall.exe"'
    WriteRegStr HKCU "${REG}" "QuietUninstallString" '"$oldPath\Uninstall.exe" /S'
  ${Else}
    Delete "$SMPROGRAMS\Vultured.lnk"
    DeleteRegKey HKCU "${REG}"
  ${EndIf}
  !insertmacro RemovePayload "$target"
  Delete "$target\Uninstall.exe"
  RMDir "$target"
  MessageBox MB_ICONSTOP "Setup could not complete. Any previous Vultured installation remains available." /SD IDOK
  SetErrorLevel 2
  Abort
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64
  ReadRegStr $0 HKCU "${REG}" "InstallLocation"
  ${If} $0 == $INSTDIR
    Delete "$SMPROGRAMS\Vultured.lnk"
    DeleteRegKey HKCU "${REG}"
  ${EndIf}
  !insertmacro RemovePayload "$INSTDIR"
  Delete "$INSTDIR\soft_oal.dll"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
