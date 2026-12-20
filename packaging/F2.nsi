Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!include "LogicLib.nsh"

Name "F-2 File Explorer"
OutFile "${SETUP_PATH}"
RequestExecutionLevel user
InstallDir "$LOCALAPPDATA\Programs\F-2"
SetCompressor /SOLID lzma
ShowInstDetails show
ShowUninstDetails show
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "F-2 File Explorer"
VIAddVersionKey "FileDescription" "F-2 File Explorer Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "CompanyName" "F-2"
VIAddVersionKey "LegalCopyright" ""

!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\F-2"
!define MUI_ABORTWARNING

!define MUI_ICON "${__FILEDIR__}\..\src\F2.App\F-2.ico"
!define MUI_UNICON "${__FILEDIR__}\..\src\F2.App\F-2.ico"
!insertmacro MUI_PAGE_WELCOME
!ifdef END_USER_TERMS
    !define MUI_LICENSEPAGE_CHECKBOX
    !insertmacro MUI_PAGE_LICENSE "${END_USER_TERMS}"
!endif
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\app\F-2.exe"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Function .onInit
    !ifdef END_USER_TERMS
        ; A public distribution candidate must not bypass the interactive terms page.
        IfSilent 0 distributionInteractive
        SetErrorLevel 2
        Abort
        distributionInteractive:
    !endif
    ${IfNot} ${RunningX64}
    ${OrIfNot} ${AtLeastBuild} 22000
        MessageBox MB_ICONSTOP "F-2 requires Windows 11 x64." /SD IDOK
        Abort
    ${EndIf}
    SetShellVarContext current
    StrCpy $INSTDIR "$LOCALAPPDATA\Programs\F-2"
    IfFileExists "$INSTDIR\app\F-2.exe" 0 done
    ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
    StrCmp $0 "$INSTDIR" done
    MessageBox MB_ICONSTOP "Another copy of F-2 already occupies the installation folder." /SD IDOK
    Abort
    done:
FunctionEnd

Section "F-2 and Start menu shortcut" App
    SectionIn RO
    SetOutPath "$INSTDIR\app"
    !include "${PAYLOAD_INSTALL}"
    SetOutPath "$INSTDIR\app"
    CreateShortCut "$SMPROGRAMS\F-2 File Explorer.lnk" "$INSTDIR\app\F-2.exe" "" "$INSTDIR\app\F-2.exe" 0

    WriteUninstaller "$INSTDIR\Uninstall.exe"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "F-2 File Explorer"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "F-2"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\app\F-2.exe"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd

Section /o "Desktop shortcut" Desktop
    SetOutPath "$INSTDIR\app"
    CreateShortCut "$DESKTOP\F-2 File Explorer.lnk" "$INSTDIR\app\F-2.exe" "" "$INSTDIR\app\F-2.exe" 0
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "DesktopShortcut" 1
SectionEnd

Function un.onInit
    SetShellVarContext current
    StrCmp $INSTDIR "$LOCALAPPDATA\Programs\F-2" valid
    MessageBox MB_ICONSTOP "F-2 must be uninstalled from its original installation folder." /SD IDOK
    Abort
    valid:
FunctionEnd

Section "Uninstall"
    Delete "$SMPROGRAMS\F-2 File Explorer.lnk"
    ReadRegDWORD $0 HKCU "${UNINSTALL_KEY}" "DesktopShortcut"
    StrCmp $0 1 0 skip_desktop
    Delete "$DESKTOP\F-2 File Explorer.lnk"
    skip_desktop:
    SetOutPath "$TEMP"
    !include "${PAYLOAD_REMOVE}"
    RMDir "$INSTDIR\app"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
    DeleteRegKey HKCU "${UNINSTALL_KEY}"
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
    !insertmacro MUI_DESCRIPTION_TEXT ${App} "Install the application and add it to the Start menu."
    !insertmacro MUI_DESCRIPTION_TEXT ${Desktop} "Add a shortcut to your desktop."
!insertmacro MUI_FUNCTION_DESCRIPTION_END
