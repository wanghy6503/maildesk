# P12-04 安裝與更新（Effort：high）

先讀 `common.md`。決策在 `docs/adr/0022-packaging-installation-and-updates.md`（Main 已寫好，**照它實作**；發現做不到或有更好的作法時在回報中提出，不要默默偏離）。相關：`docs/adr/0002-runtime-and-target-framework.md`、`docs/adr/0020-windows-integration-and-local-archive.md`（註冊與 `--unregister`）、規格 1.1 ～ 1.6（啟動參數、設定檔目錄、結束代碼）、13.2 ～ 13.5（啟動參數的擴充、預設郵件程式、開機啟動）、14.2（設定中心，「關於」頁）。

## 目標

1. **Velopack 的掛鉤**：`Program.Main` 的最前面（解析啟動參數、單一執行個體之前）執行 Velopack 的應用程式掛鉤處理；它自己的參數不得被 `StartupOptionsParser` 當成錯誤。解除安裝的掛鉤執行與 `--unregister` 相同的清除（`SystemRegistrations.Unregister` 的既有程式碼路徑）；安裝、更新後的掛鉤不寫入任何註冊。掛鉤在有時間限制的背景程序中執行，不得顯示視窗、不得等待使用者。
2. **前置檢查**（在建立任何視窗之前）：瀏覽器元件（沿用 `Diagnostics/WebView2RuntimeProbe`）、SQLite 原生元件能否載入。失敗時以在地化的對話框說明（瀏覽器元件附官方下載頁）並以結束代碼 1 結束；`--unattended` 時只記日誌、不顯示對話框。資料庫比程式新的既有說明（`Program` 中 `StorageMigrationFailure.NewerVersion` 的處理）補上「安裝較新的版本，或以備份還原到另一個設定檔」。設定檔目錄位於安裝根目錄之內時拒絕啟動並說明（安裝根目錄以 Velopack 提供的定位資訊判斷；開發建置沒有安裝根目錄時不檢查）。
3. **更新服務**：Core 的介面（例如 `IUpdateService`：是否可用、目前版本、檢查、下載、套用並重新啟動、狀態的變更事件），Desktop 以 Velopack 實作。更新來源是建置時的 MSBuild 屬性（例如 `MailDeskUpdateFeed`，寫入組件中繼資料）；空白時 `IsAvailable` 為 false、介面不顯示更新。設定檔新區段 `updates`（自動檢查，預設開）；在 `tests/MailDesk.Architecture.Tests/SettingsCenterCoverageTests.cs` 中分類（允許你修改這個檔案的分類清單）。啟動後與每天檢查一次；有新版本時以既有的通知列告知，「下載並重新啟動」要使用者按下；套用更新經應用程式既有的結束流程（找出系統匣與 `--restart-after` 使用的共用結束路徑），不要直接結束程序。還原後暫停期間照常可以檢查更新（不是郵件的副作用）。
4. **更新請求的隱私**：以本機回送位址上的假 HTTP 伺服器記錄 Velopack 實際送出的請求（網址、查詢字串、標頭），證明不帶使用者、裝置或安裝的識別碼與 Cookie。Velopack 若送出這類識別（例如分批推送的識別碼），改用自訂的更新來源或設定關閉，並在回報中寫明它原本送了什麼。
5. **設定中心「關於」頁**（`src/MailDesk.Presentation/Settings/Pages/AboutPage.cs` 與 `src/MailDesk.Desktop/SettingsCenter/AboutPageView.xaml`）：版本、更新來源是否設定、自動檢查的開關、「檢查更新」、上次檢查的時間與結果；項目可被設定中心搜尋到。
6. **發行與封裝指令稿** `scripts/publish.ps1`：自足式 win-x64 Release 發行到 `artifacts/publish/<版本>`，再以 `vpk pack` 封裝到 `artifacts/releases`（套件識別碼 `MailDesk.App`、名稱、圖示、版本參數，預設取 `Directory.Build.props` 的版本）；參數：`-Version`、`-UpdateFeed`、`-ReadyToRun`（開關，預設由 Main 依效能量測決定，先預設關）、`-SignParams`（傳給 vpk，未提供時不簽章）。`vpk` 以本機工具清單 `.config/dotnet-tools.json` 釘選 1.2.161（不安裝到全域）。瀏覽器元件：查 vpk 的文件是否支援在安裝程式中引導安裝 Evergreen Runtime，支援就加上。
7. **原生相依稽核**（缺少的元件會讓乾淨的電腦無法啟動）：列出發行輸出中所有原生 DLL 與它們的匯入（`dumpbin /dependents`，Visual Studio 2022 已安裝；或等效的工具），確認沒有依賴乾淨的 Windows 11 不一定有的 DLL（例如 `vcruntime140.dll`、`msvcp140.dll`，除非隨發行物一起散布）。有問題時提出並實作修正（隨附、靜態連結或改用已散布的版本；OpenCC 的原生元件由 `tools/opencc/build-opencc.ps1` 建置）。
8. **第三方聲明**：指令稿 `scripts/New-ThirdPartyNotices.ps1` 依產品專案（`src/` 下的五個專案，不含測試與工具）的套件鎖定檔、網頁資產的正式相依（`src/web` 的鎖定檔，只算打包進產品的）、OpenCC 與 Velopack 產生或更新 `THIRD_PARTY_NOTICES.md` 的元件表（保留檔案中手寫的說明段落）；授權取自套件自己宣告的授權。加一個測試：產品專案鎖定檔中的每個套件都列在聲明中。
9. **驗證，不改變這台電腦**：
   - 以可攜版在暫存目錄完成「舊版建立資料 → 以本機目錄的更新來源更新 → 新版開啟、資料保留、移轉前備份存在」。「含 schema 移轉」的作法由你設計（例如以較早的 commit 建出較舊 schema 的設定檔，或其他等效作法），在回報中說明；先確認可攜版的更新不寫入登錄（比對 `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall` 與開始功能表，寫入就停止並回報）。
   - 降級：資料庫版本比程式新時的對話框文字與結束代碼（`--unattended` 下以結束代碼與日誌驗證）。
   - 安裝程式的「安裝 → 啟動 → 解除安裝 → 註冊全部移除、設定檔目錄保留」寫成明確執行的測試或 `scripts/` 下的驗證指令稿，**不要在這台電腦執行**；由 Main 在乾淨環境或使用者在場時執行。

## 你擁有的範圍

- `src/MailDesk.Core/Updates/`、`src/MailDesk.Desktop/Updates/`、`src/MailDesk.Desktop/Installation/`、`src/MailDesk.Presentation/Updates/`（新增）
- `src/MailDesk.Desktop/Program.cs`（掛鉤、前置檢查、降級說明、接上更新服務；**只有你修改這個檔案**）
- 「關於」頁的 ViewModel 與檢視（上面列的兩個檔案與它的資源檔）
- **允許修改的共用檔案**：`Directory.Packages.props`（加入 Velopack 1.2.161）、`src/MailDesk.Desktop/MailDesk.Desktop.csproj`（與需要時的其他產品 csproj）、對應的 `packages.lock.json`、`THIRD_PARTY_NOTICES.md`、`tests/MailDesk.Architecture.Tests/SettingsCenterCoverageTests.cs` 的分類
- 新增：`scripts/publish.ps1`、`scripts/New-ThirdPartyNotices.ps1`、`.config/dotnet-tools.json`、驗證指令稿
- 測試：對應的新資料夾（Core、Presentation、WebView 的 `Integration`（它參考桌面程式）、Architecture 的聲明完整性）

## 驗收條件

1. 可攜版在暫存目錄的安裝、更新（含 schema 移轉）實際執行過，資料保留、移轉前備份存在；過程不寫入登錄與開始功能表（證據）。
2. 降級時有清楚說明、資料庫沒有被修改、結束代碼 1。
3. 前置檢查：瀏覽器元件與 SQLite 缺少時的行為各有測試（以可替換的探測器模擬）；設定檔在安裝根目錄之內時拒絕。
4. 解除安裝的掛鉤呼叫既有的清除（測試以測試根位置的登錄證明）；安裝程式的完整驗證步驟寫好、標明由 Main 執行。
5. 更新請求的隱私測試；更新來源未設定時介面不顯示更新；檢查、下載、套用的狀態轉換有 ViewModel 與服務的測試。
6. 原生相依稽核的結果（每個原生 DLL 與它的匯入）與修正。
7. 第三方聲明的產生指令稿與完整性測試。
8. Build、Format、架構測試與相關測試全部通過；`AppLaunchTests` 與 `MailDatabaseTests` 這兩個 E2E 煙霧類別可以執行（允許，因為你改了啟動流程；只跑這兩個類別）。
