Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
Name "DesignThrone"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\DesignThrone"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 16
BrandingText "DesignThrone 1.0.0"
VIProductVersion "1.0.0.0"
VIAddVersionKey /LANG=1033 "ProductName" "DesignThrone"
VIAddVersionKey /LANG=1033 "FileDescription" "DesignThrone x64 Setup"
VIAddVersionKey /LANG=1033 "FileVersion" "1.0.0"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Copyright 2026 Oluwatamilore Olufohunsi"
!define APPKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\DesignThrone"
!define MUI_ICON "DesignThrone.ico"
!define MUI_UNICON "DesignThrone.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Install DesignThrone"
!define MUI_WELCOMEPAGE_TEXT "Edit video locally on your PC. Setup installs DesignThrone and its media tools for your account only.$\r$\n$\r$\nPlease close any running copy of DesignThrone first. Your projects and original media are not removed by the uninstaller."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\DesignThrone.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
Function .onInit
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP "DesignThrone requires Windows 10 or 11 (64-bit)." /SD IDOK
    Abort
  ${EndIf}
  SetRegView 64
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 528040
    MessageBox MB_ICONSTOP "Please install .NET Framework 4.8 or newer from Microsoft, then run this installer again." /SD IDOK
    Abort
  ${EndIf}
FunctionEnd
Section "DesignThrone and media tools" MainApp
  SectionIn RO
  SetOutPath "$INSTDIR"
  File "${PAYLOAD}/DesignThrone.exe"
  File "${PAYLOAD}/DesignThrone.exe.config"
  File "${PAYLOAD}/vxcore.dll"
  File "${PAYLOAD}/Quick-start.txt"
  File "${PAYLOAD}/Third-party.txt"
  File "${PAYLOAD}/LICENSE.txt"
  SetOutPath "$INSTDIR\Tools"
  File "${PAYLOAD}/Tools/ffmpeg.exe"
  File "${PAYLOAD}/Tools/ffprobe.exe"
  File "${PAYLOAD}/Tools/README.txt"
  File "${PAYLOAD}/Tools/LICENSE"
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\DesignThrone.lnk" "$INSTDIR\DesignThrone.exe"
  WriteRegStr HKCU "${APPKEY}" "DisplayName" "DesignThrone"
  WriteRegStr HKCU "${APPKEY}" "DisplayVersion" "1.0.0"
  WriteRegStr HKCU "${APPKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${APPKEY}" "DisplayIcon" "$INSTDIR\DesignThrone.exe"
  WriteRegStr HKCU "${APPKEY}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegDWORD HKCU "${APPKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${APPKEY}" "NoRepair" 1
SectionEnd
Section /o "Desktop shortcut" Desktop
  CreateShortcut "$DESKTOP\DesignThrone.lnk" "$INSTDIR\DesignThrone.exe"
SectionEnd
!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${MainApp} "Video editor, FFmpeg, FFprobe and quick-start guide."
  !insertmacro MUI_DESCRIPTION_TEXT ${Desktop} "Add a shortcut to the current user's desktop."
!insertmacro MUI_FUNCTION_DESCRIPTION_END
Section "Uninstall"
  SetRegView 64
  Delete "$INSTDIR\DesignThrone.exe"
  Delete "$INSTDIR\DesignThrone.exe.config"
  Delete "$INSTDIR\vxcore.dll"
  Delete "$INSTDIR\Quick-start.txt"
  Delete "$INSTDIR\Third-party.txt"
  Delete "$INSTDIR\LICENSE.txt"
  Delete "$INSTDIR\Tools\ffmpeg.exe"
  Delete "$INSTDIR\Tools\ffprobe.exe"
  Delete "$INSTDIR\Tools\LICENSE"
  Delete "$INSTDIR\Tools\README.txt"
  RMDir "$INSTDIR\Tools"
  Delete "$INSTDIR\Uninstall.exe"
  Delete "$SMPROGRAMS\DesignThrone.lnk"
  Delete "$DESKTOP\DesignThrone.lnk"
  DeleteRegKey HKCU "${APPKEY}"
  RMDir "$INSTDIR"
SectionEnd
