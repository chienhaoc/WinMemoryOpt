# 操作與 API 清冊（工作樹盤點）

本清冊描述重新設計工作樹的行為，不代表已安裝版本；未呼叫原生清理 API 驗證。系統範圍 NT 命令的相容性與權限需求尚待隔離環境確認，不把原始碼中的數值視為受支援契約。

| 入口 | 操作、範圍及頻率 | 返回與限制 | 回退或停止 |
| --- | --- | --- | --- |
| 自動監控 | 定期讀取 `GlobalMemoryStatusEx` 與 `GetPerformanceInfo`；事件符合條件後最多選取五個高 working-set 目標，逐一呼叫 `EmptyWorkingSet` | 保護名單、前景程序祖先／子孫及同名程序；操作前重驗前景與目標建立時間。視窗宿主不明或快照失敗會保守停止；程序樹不保證涵蓋所有多程序應用，working-set 控制代碼僅要求查詢與配額權限，並在該控制代碼驗證建立時間；原生行為及其餘競態仍待隔離驗證 | 事件最多兩輪、冷卻及失敗停止；重啟須重新恢復；不執行全域 NT 清理。自動操作在背景執行，暫停或退出在目標之間停止，無法取消已進入的原生呼叫 |
| 手動 Auto / ProcessWorkingSet | 選取最多 20 個候選，核對程序身分及前景保護，再對非保護目標使用 `SetProcessWorkingSetSize(-1,-1)`，失敗再試 `EmptyWorkingSet`；使用者每次選單觸發 | 成功／失敗／略過計數；保護依操作時前景與程序樹判斷，無法保證涵蓋全部相關程序；可能影響效能，並非持續釋放或降低 commit 的保證 | 不可直接還原 working set；停止再次手動操作，系統可依需求重新載入頁面 |
| 逐程序清理 | 使用者明確勾選程序（預設不勾選）後核對 PID、建立時間、名稱、保護名單及操作時的前景關係，再呼叫同一組 working-set API | 個別操作結果以成功及失敗或略過數呈現；實際 working-set 控制代碼使用查詢與配額權限並核對建立時間；選取視窗本身可能是操作時前景，不能保證辨識使用者原先的前景應用及其全部程序。權限與其餘競態仍須隔離驗證 | 不可直接還原 working set |
| 焦點模式 | 倒數後識別單一前景 PID；對背景候選查詢 `GetProcessInformation`、保存原始節流與優先權，再呼叫 `SetProcessInformation`、設為 Idle 並嘗試 `EmptyWorkingSet` | 保護名單及前景祖先／子孫與同名程序；記錄部分失敗，無法保證涵蓋整個前景應用程序群組；套用控制代碼要求查詢、設定資訊及配額權限；還原不要求配額權限，均核對同一控制代碼的建立時間。系統版本相容性及權限仍待隔離驗證 | 還原日誌在變更前寫入，停用、退出、登出時嘗試還原；強制終止、權限及外部修改可能造成未還原紀錄 |
| 手動系統 standby、modified、system working sets | `NtSetSystemInformation` 類別 80，現有命令值分別 4、3、2；每次手動觸發先顯示警告 | 操作影響系統範圍，不可套用程序排除。原始 NTSTATUS 顯示，權限調整不足會記錄；命令語義及各 Windows 版本相容性仍待核實 | 不可直接回退；不重試；在背景執行，退出等待已開始的原生呼叫返回 |
| 啟動與重新分析 | 啟動讀取設定，不自動覆寫門檻；手動分析查詢 Resource Exhaustion Detector 2004 | 以 UTC 篩選系統事件並釋放事件資源，不解析語系相關描述；讀取失敗顯示結果未知。背景查詢的 UI 整合仍待測試 | 不採用分析結果修改設定；讀取失敗不顯示為零事件 |
| 程序與圖示查詢 | `GetForegroundWindow`／`GetWindowThreadProcessId`、程序列舉、`DestroyIcon` | 前景視窗可能缺失或不代表整個應用；取樣結果會變動 | 無可靠前景時自動及焦點入口停止；圖示失敗記錄 |

公開文件：[GlobalMemoryStatusEx](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex)、[PERFORMANCE_INFORMATION](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-performance_information)、[SetProcessWorkingSetSize](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-setprocessworkingsetsize)、[程序存取權限](https://learn.microsoft.com/en-us/windows/win32/procthread/process-security-and-access-rights)、[GetProcessInformation](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocessinformation)、[SetProcessInformation](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation)、[AdjustTokenPrivileges](https://learn.microsoft.com/en-us/windows/win32/api/securitybaseapi/nf-securitybaseapi-adjusttokenprivileges)。[NtSetSystemInformation](https://learn.microsoft.com/en-us/windows/win32/sysinfo/ntsetsysteminformation) 為手動宣告 API；以上來源不足以確認類別 80 的各命令在所有版本的語義或安全性。

尚未完成：系統／應用事件診斷、完整權限與錯誤碼清冊、完整前景應用群組辨識及程序樹快照原生驗證、逐程序／焦點操作的 UI 阻塞與背景自動及手動操作的 UI 整合、各程序控制代碼的權限與身分原生驗證、所有原生 API 替身測試、隔離環境實測與安裝驗收。使用中系統只做過排程及程序的唯讀查詢，沒有蒐集 dump 或觸發壓力測試。

2026-10-28：以唯讀 `EventLogReader` 對 System 日誌驗證事件 2004 的提供者、UTC 起訖時間 XPath；查詢成功，該次七天範圍計數為 0。只輸出數量並釋放每筆紀錄與讀取器，未讀取或輸出事件內容。此結果僅證明當次查詢可執行，不代表沒有其他資源耗盡事件，也不構成 BSOD 診斷。

焦點模式需要先查詢原始 `ProcessPowerThrottling` 狀態；若系統不支援或查詢失敗，會略過目標而不改變優先權。不同 Windows 版本的查詢可用性及狀態還原仍須隔離驗證。`GetPriorityClass` 使用查詢權限，`SetPriorityClass` 使用設定資訊權限：[GetPriorityClass](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getpriorityclass)、[SetPriorityClass](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setpriorityclass)。

開機設定：程式以 `schtasks.exe` 查詢及建立／刪除排程，必要時可退回目前使用者的 Run 登錄值；設定失敗會提示未確認。排程命令的含空白路徑引號有純字串測試，標準／提升權限、UAC 取消、排程失敗與既有設定遷移仍需隔離實測；未在本機修改排程。

焦點還原紀錄採版本 1 容器並要求每筆狀態欄位完整；舊版陣列僅在完整且有效時讀取。未知版本、缺欄位、無效狀態或損壞檔案會停止焦點模式並保留檔案供檢查，不自動嘗試還原。此驗證不能判斷檔案是否遭合法格式竄改或取代。
