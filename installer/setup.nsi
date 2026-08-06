!include "MUI2.nsh"

!ifndef PRODUCT_VERSION
  !define PRODUCT_VERSION "1.2.0"
!endif

!define PRODUCT_NAME "Windows Memory Optimizer"
!define PRODUCT_PUBLISHER "Optico"
!define PRODUCT_WEB_SITE "https://github.com/chienhaoc/WinMemoryOpt"
!define PRODUCT_UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\WinMemoryOpt"

Name "${PRODUCT_NAME}"
OutFile "WinMemoryOpt-Setup-${PRODUCT_VERSION}.exe"
InstallDir "$PROGRAMFILES64\WinMemoryOpt"
RequestExecutionLevel admin

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "TradChinese"

Section "MainSection" SEC01
  ; 安裝主程式
  SetOutPath "$INSTDIR"
  File "..\src\WinMemoryOpt\bin\Release\net48\WinMemoryOpt.exe"
  File /nonfatal /r "..\src\WinMemoryOpt\bin\Release\net48\zh-TW"
  
  ; 建立捷徑
  CreateDirectory "$SMPROGRAMS\WinMemoryOpt"
  CreateShortcut "$SMPROGRAMS\WinMemoryOpt\Windows Memory Optimizer.lnk" "$INSTDIR\WinMemoryOpt.exe"
  CreateShortcut "$SMPROGRAMS\WinMemoryOpt\Uninstall.lnk" "$INSTDIR\Uninstall.exe"
  
  ; 登錄（Add/Remove Programs）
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
  ; 移除程式和捷徑
  Delete "$INSTDIR\WinMemoryOpt.exe"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  
  Delete "$SMPROGRAMS\WinMemoryOpt\Windows Memory Optimizer.lnk"
  Delete "$SMPROGRAMS\WinMemoryOpt\Uninstall.lnk"
  RMDir "$SMPROGRAMS\WinMemoryOpt"
  
  ; 移除登錄
  DeleteRegKey HKLM "${PRODUCT_UNINST_KEY}"
SectionEnd
