; Installation nur für den angemeldeten Benutzer, ohne Administratorrechte.
; Aufruf: makensis -DARCH=x64|arm64 -DVERSION=0.1.0 -DSOURCE=<Ordner> -DOUTFILE=<Datei> Randnotiz.nsi
Target amd64-unicode
!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
Name "Randnotiz"
OutFile "${OUTFILE}"
RequestExecutionLevel user
SetCompressor /SOLID lzma
!define REGKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Randnotiz"
; Fester Ordner: nur er wird bei Update und Deinstallation geleert. Notizen liegen in %LOCALAPPDATA%\Randnotiz.
!define TARGET "$LOCALAPPDATA\Programs\Randnotiz"
!define MUI_ICON "../src/Randnotiz.App/Randnotiz.ico"
!define MUI_UNICON "../src/Randnotiz.App/Randnotiz.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\Randnotiz.exe"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "German"

!macro CheckClosed
  ; Die App hält diesen Mutex, solange sie läuft.
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\Randnotiz") p.r0'
  ${If} $0 P<> 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_OK|MB_ICONEXCLAMATION "Bitte zuerst Randnotiz schließen." /SD IDOK
    Abort
  ${EndIf}
!macroend

Function .onInit
  StrCpy $INSTDIR "${TARGET}"
  !insertmacro CheckClosed
!if "${ARCH}" == "arm64"
  ${IfNot} ${IsNativeARM64}
    MessageBox MB_OK|MB_ICONSTOP "Dieser Installer ist für ARM64-Geräte. Bitte den x64-Installer verwenden." /SD IDOK
    Abort
  ${EndIf}
!else
  ${IfNot} ${RunningX64}
  ${AndIfNot} ${IsNativeARM64}
    MessageBox MB_OK|MB_ICONSTOP "Randnotiz benötigt ein 64-Bit-Windows." /SD IDOK
    Abort
  ${EndIf}
!endif
FunctionEnd

Section
  SetOutPath "$TEMP"
  RMDir /r "${TARGET}"
  SetOutPath "${TARGET}"
  File /r "${SOURCE}/*.*"
  WriteUninstaller "${TARGET}\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\Randnotiz.lnk" "${TARGET}\Randnotiz.exe"
  WriteRegStr HKCU "${REGKEY}" "DisplayName" "Randnotiz"
  WriteRegStr HKCU "${REGKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${REGKEY}" "DisplayIcon" "${TARGET}\Randnotiz.exe"
  WriteRegStr HKCU "${REGKEY}" "InstallLocation" "${TARGET}"
  WriteRegStr HKCU "${REGKEY}" "UninstallString" '"${TARGET}\Uninstall.exe"'
  WriteRegDWORD HKCU "${REGKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${REGKEY}" "NoRepair" 1
SectionEnd

Function un.onInit
  !insertmacro CheckClosed
FunctionEnd

Section "Uninstall"
  SetOutPath "$TEMP"
  Delete "$SMPROGRAMS\Randnotiz.lnk"
  RMDir /r "${TARGET}"
  DeleteRegKey HKCU "${REGKEY}"
  ; %LOCALAPPDATA%\Randnotiz mit den Notizen bleibt absichtlich erhalten.
SectionEnd
