# Windows 記憶體最佳化工具 (WinMemoryOpt)

[![License](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows_10%2F11-blue.svg)](#)
[![Language](https://img.shields.io/badge/Language-C%23_.NET_4.8-brightgreen.svg)](#)

這是一款以純原生 C# (.NET Framework 4.8) 開發的 Windows 10 與 11 系統匣輕量化記憶體最佳化工具。它常駐於 Windows 工作列通知區，即時監控實體記憶體，並結合 Win32 公開 API 與 Windows NT 未公開系統 API 進行多模式記憶體釋放。

---

## 功能特點

- **純原生 C# 執行檔 (.NET Framework 4.8)**：全程式從 PowerShell 重構為原生 C# WinForms，具備秒級啟動速度與極低記憶體佔用。原生支援 Windows 10/11，免安裝額外 Runtime。
- **動態系統匣圖示 (Premium UI)**：工作列圖示即時顯示實體記憶體使用率百分比，並依負載以顏色標示（綠色 < 70%、橘色 < 85%、紅色 $\ge$ 85%）。
- **多釋放模式支援**：
  - **程序工作集整理 (Process Working Set)** (公開 Win32 API)：遍歷並壓縮程序的工作記憶體。
  - **系統快取清理 (System Standby List)** (未公開 NT API)：清空系統 Standby 備用快取。
  - **已修改頁面寫入 (Modified Page List)** (未公開 NT API)：強制寫入已修改頁面至硬碟以騰出 active 實體記憶體。
- **一鍵專注/遊戲模式 (Focus Mode)**：倒數 5 秒後鎖定前景應用程式，自動抓出背景肥大軟體（Chrome、VS Code 等）強制壓縮其記憶體，並套用 Windows 11 **EcoQoS 效率模式** (Power Throttling) 壓制背景 CPU 搶佔，為遊戲或高效工作榨出最大效能！具備 **TopMost 強制置頂對話框** 與精準前景程式名稱捕捉，完全突破 Windows 系統通知攔截限制。
- **特定應用瘦身 (Targeted App Trimmer)**：提供背景高耗能軟體即時排行榜視窗，可單擊勾選並針對單一軟體精準瘦身。
- **動態響應式 UI (Responsive Auto-Layout)**：全面採用 WinForms `TableLayoutPanel` 與 `SystemFonts` 自動縮放架構，完美適應 100%、125%、150% 等高 DPI 螢幕設定與字型縮放。
- **多國語系與指令列切換**：自動適應系統語系（支援繁體中文與英文），並支援 `--en` 參數強制以英文介面啟動。
- **事件日誌掃描與智慧門檻**：啟動時自動掃描 Windows 事件檢視器（事件 ID `2004`），分析記憶體高消耗應用程式並動態推薦優化門檻。
- **隨開機自動啟動**：支援透過工作排程器 (Task Scheduler) 以最高權限（管理員）註冊啟動，或降級使用 Registry Run 登錄表啟動。
- **日誌滾動 (Log Rotation)**：記錄所有動作至 `memory_opt.log`，當日誌大小超過 **2MB** 時自動備份滾動。
- **標準 NSIS 安裝包與 WinGet 支援**：提供標準 NSIS 安裝包與官方 WinGet manifest 發布支援。

---

## 快速開始

### 透過 WinGet 安裝
```cmd
winget install Optico.WinMemoryOpt
```

### 透過安裝包安裝
前往 [Releases](https://github.com/chienhaoc/WinMemoryOpt/releases/latest) 下載最新版的 `WinMemoryOpt-Setup-<version>.exe` 並執行安裝。

### 手動啟動與語系切換
```cmd
:: 標準啟動 (自動適應系統語系)
WinMemoryOpt.exe

:: 強制英文介面啟動
WinMemoryOpt.exe --en
```

---

## 專案目錄結構

```text
WinMemoryOpt/
├── installer/                # NSIS 安裝包腳本 (setup.nsi)
├── manifests/                # WinGet 發布清單
├── src/WinMemoryOpt/         # 原生 C# (.NET Framework 4.8) 原始碼
│   ├── Core/                 # MemoryHelper, MemoryOptimizer, EventLogAnalyzer, AppConfig, AppLogger
│   ├── UI/                   # TrayApplicationContext, SettingsForm, ProcessTrimmerForm
│   └── Resources/            # 多國語系字串資源 (resx)
├── CHANGELOG.md              # 專案版本更新日誌
├── LICENSE                   # Apache 2.0 授權條款
├── README.md                 # 英文說明文件
└── README.zh-TW.md           # 繁體中文說明文件
```

---

## 授權條款

本專案基於 Apache License 2.0 授權條款開源 - 詳見 [LICENSE](LICENSE) 檔案。
