# 發布與 WinGet 自動提交流程

本文件說明 `WinMemoryOpt` 的完整版本發布流程，以及串接 `microsoft/winget-pkgs` 自動提交 PR 的前置設定。

---

## 一、一次性前置設定（啟用 WinGet 自動提交）

`vedantmgoyal9/winget-releaser@v2` 會透過 `komac` 自動下載剛發布的 GitHub Release 安裝檔、計算 SHA256、產生最新 schema 的 manifest 並向 `microsoft/winget-pkgs` 發起 PR。啟用前需在 GitHub 完成兩項設定：

1. **建立 GitHub Classic Personal Access Token (PAT)**
   - 前往 GitHub **Settings -> Developer settings -> Personal access tokens -> Tokens (classic)**。
   - 勾選 **`public_repo`** 權限（`winget-releaser` 目前僅支援 Classic PAT，不支援 Fine-grained token）。
2. **設定 Repository Secret**
   - 在本專案的 **Settings -> Secrets and variables -> Actions** 新增 Secret：
     - Name: `WINGET_TOKEN`
     - Value: 上一步建立的 Classic PAT
   - 帳號下若尚未 fork `microsoft/winget-pkgs`，`komac` 會自動建立 fork（或可先手動 fork 至 `chienhaoc/winget-pkgs`）。

> 若尚未設定 `WINGET_TOKEN`，`release.yml` 仍會正常完成建置與 GitHub Release 發布，並在 `Submit to WinGet` 步驟顯示警告後略過，不會造成發布失敗。

---

## 二、標準發版步驟

1. **更新版本資訊**
   - `src/WinMemoryOpt/WinMemoryOpt.csproj`：更新 `<Version>X.Y.Z</Version>`
   - `installer/setup.nsi`：更新 `!define PRODUCT_VERSION "X.Y.Z"`
   - `CHANGELOG.md`：新增 `## [X.Y.Z] - YYYY-MM-DD` 區段（`release.yml` 會自動擷取此區段寫入 GitHub Release Notes）
2. **本機與 CI 驗證**
   - 推送變更至 `main`，確認 `.github/workflows/ci.yml` 通過（PSScriptAnalyzer、Release 建置、`PolicyTests`、`ConfigTests`、NSIS 封裝與檔案版本檢查）。
3. **建立並推送標籤（Tag）**
   ```powershell
   git tag vX.Y.Z
   git push origin vX.Y.Z
   ```
4. **自動執行 `.github/workflows/release.yml`**
   - **`build`（windows-latest）**：驗證 tag 與 `.csproj` 版本一致、編譯 Release、執行模擬測試、建置 `WinMemoryOpt-Setup-X.Y.Z.exe`、驗證檔案版本並計算 SHA256。
   - **`release`（ubuntu-latest）**：比對下載產物 SHA256、組合 `CHANGELOG.md` 與 SHA256 產生 Release Notes，並發布 GitHub Release。
   - **`winget`（ubuntu-latest）**：若已設定 `WINGET_TOKEN`，自動執行 `vedantmgoyal9/winget-releaser@v2`，針對 `Optico.WinMemoryOpt` 向 `microsoft/winget-pkgs` 提交 PR，並在 Job Summary 輸出 PR 連結。
5. **（選用）同步本機 `manifests/` 備份**
   - 若需在本 repo 保留同版 manifest 備份，請下載 **GitHub Release 已發布的** `WinMemoryOpt-Setup-X.Y.Z.exe`（切勿使用本機另外編譯的安裝檔，以免 SHA256 不符），再執行：
     ```powershell
     .\scripts\Build-Release.ps1 -InstallerPath <下載的安裝檔路徑> -OutputDirectory <空輸出資料夾>
     ```

---

## 三、補送既有版本至 WinGet（例如 `v1.2.4`）

對於已經發布至 GitHub Releases、但尚未出現在 `microsoft/winget-pkgs` 的版本（例如 `v1.2.4`），不需重新打 tag：

1. 確認已完成上述 `WINGET_TOKEN` 設定。
2. 前往 GitHub 專案頁面的 **Actions -> Submit WinGet Package**（`.github/workflows/winget-submit.yml`）。
3. 點擊 **Run workflow**，輸入 `release_tag`（例如 `v1.2.4`）並執行，即可自動產生並提交 `microsoft/winget-pkgs` PR。
