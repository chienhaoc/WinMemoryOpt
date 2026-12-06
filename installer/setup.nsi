!include "MUI2.nsh"
!include "StrFunc.nsh"
!include "LogicLib.nsh"
${StrStr}
${UnStrStr}

!ifndef PRODUCT_VERSION
  !define PRODUCT_VERSION "1.2.4"
!endif

!define PRODUCT_NAME "Windows Memory Optimizer"
!define PRODUCT_PUBLISHER "Optico"
!define PRODUCT_WEB_SITE "https://github.com/chienhaoc/WinMemoryOpt"
!define PRODUCT_UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\WinMemoryOpt"

!define MUI_ICON "..\src\WinMemoryOpt\app_icon.ico"
!define MUI_UNICON "..\src\WinMemoryOpt\app_icon.ico"

Name "${PRODUCT_NAME}"
OutFile "WinMemoryOpt-Setup-${PRODUCT_VERSION}.exe"
VIProductVersion "${PRODUCT_VERSION}.0"
VIAddVersionKey "ProductName" "${PRODUCT_NAME}"
VIAddVersionKey "ProductVersion" "${PRODUCT_VERSION}"
VIAddVersionKey "FileVersion" "${PRODUCT_VERSION}.0"
VIAddVersionKey "FileDescription" "${PRODUCT_NAME} installer"
InstallDir "$PROGRAMFILES64\WinMemoryOpt"
InstallDirRegKey HKLM "${PRODUCT_UNINST_KEY}" "InstallLocation"
RequestExecutionLevel admin

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\WinMemoryOpt.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Run Windows Memory Optimizer now"
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "TradChinese"

Section "MainSection" SEC01
  ; Do not terminate a running instance: it may have focus-mode state to restore.
  nsExec::ExecToStack 'tasklist.exe /FI "IMAGENAME eq WinMemoryOpt.exe" /FO CSV /NH'
  Pop $0
  Pop $1
  ${StrStr} $2 $1 'WinMemoryOpt.exe'
  ${If} $0 != 0
  ${OrIf} $2 != ""
    MessageBox MB_OK|MB_ICONSTOP "Close WinMemoryOpt before installing or upgrading. No files were installed." /SD IDOK
    Abort
  ${EndIf}

  ; 安裝主程式
  SetOutPath "$INSTDIR"
  File "..\src\WinMemoryOpt\bin\Release\net48\WinMemoryOpt.exe"
  File "..\src\WinMemoryOpt\bin\Release\net48\WinMemoryOpt.exe.config"
  SetOutPath "$INSTDIR\zh-TW"
  File "..\src\WinMemoryOpt\bin\Release\net48\zh-TW\WinMemoryOpt.resources.dll"
  SetOutPath "$INSTDIR"

  ; Preserve existing scheduled task and Run entries, including a disabled choice.

  ; 建立捷徑
  CreateDirectory "$SMPROGRAMS\WinMemoryOpt"
  CreateShortcut "$SMPROGRAMS\WinMemoryOpt\Windows Memory Optimizer.lnk" "$INSTDIR\WinMemoryOpt.exe"
  CreateShortcut "$SMPROGRAMS\WinMemoryOpt\Uninstall.lnk" "$INSTDIR\Uninstall.exe"

  ; 註冊軟體清單 (Add/Remove Programs)
  WriteRegStr HKLM "${PRODUCT_UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${PRODUCT_UNINST_KEY}" "DisplayName" "${PRODUCT_NAME}"
  WriteRegStr HKLM "${PRODUCT_UNINST_KEY}" "UninstallString" "$INSTDIR\Uninstall.exe"
  WriteRegStr HKLM "${PRODUCT_UNINST_KEY}" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr HKLM "${PRODUCT_UNINST_KEY}" "Publisher" "${PRODUCT_PUBLISHER}"
  WriteRegStr HKLM "${PRODUCT_UNINST_KEY}" "DisplayIcon" "$INSTDIR\WinMemoryOpt.exe"
  WriteRegStr HKLM "${PRODUCT_UNINST_KEY}" "URLInfoAbout" "${PRODUCT_WEB_SITE}"
  WriteRegDWORD HKLM "${PRODUCT_UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKLM "${PRODUCT_UNINST_KEY}" "NoRepair" 1

  WriteUninstaller "$INSTDIR\Uninstall.exe"
SectionEnd

Section "Uninstall"
  ; A graceful application exit is required before removing files or startup entries.
  nsExec::ExecToStack 'tasklist.exe /FI "IMAGENAME eq WinMemoryOpt.exe" /FO CSV /NH'
  Pop $0
  Pop $1
  ${UnStrStr} $2 $1 'WinMemoryOpt.exe'
  ${If} $0 != 0
  ${OrIf} $2 != ""
    MessageBox MB_OK|MB_ICONSTOP "Close WinMemoryOpt before uninstalling. Nothing was removed." /SD IDOK
    Abort
  ${EndIf}
  ExecWait 'schtasks /Delete /TN "WinMemoryOpt_AutoStart" /F'

  ; 清理開機啟動登錄檔殘留
  DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "WinMemoryOpt"
  DeleteRegValue HKLM "Software\Microsoft\Windows\CurrentVersion\Run" "WinMemoryOpt"

  ; 移除檔案與捷徑
  Delete "$INSTDIR\WinMemoryOpt.exe"
  Delete "$INSTDIR\WinMemoryOpt.exe.config"
  Delete "$INSTDIR\zh-TW\WinMemoryOpt.resources.dll"
  RMDir "$INSTDIR\zh-TW"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"

  Delete "$SMPROGRAMS\WinMemoryOpt\Windows Memory Optimizer.lnk"
  Delete "$SMPROGRAMS\WinMemoryOpt\Uninstall.lnk"
  RMDir "$SMPROGRAMS\WinMemoryOpt"

  ; 移除註冊資訊
  DeleteRegKey HKLM "${PRODUCT_UNINST_KEY}"
SectionEnd
