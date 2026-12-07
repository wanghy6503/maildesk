# P11-04 啟動路由與預設郵件程式（Effort：high）

先讀 `common.md`。規格：13.1 ～ 13.5、13.7 第 3 點、14.2 第 5 點、14.8 第 1 點的最後一句（非預設設定檔的視窗標題）；1.1 ～ 1.4。

## 目標

1. **啟動參數**（13.2）：擴充 `StartupOptionsParser` 與 `StartupOptions`：`--compose`、`--background`、`--unregister`、`--restart-after <pid>`、一個位置參數（`mailto:` 網址或 `.eml` 路徑）；13.2 的互斥規則與錯誤訊息（在地化，沿用既有的錯誤文字資源）。`--background` 只解析並放進選項（系統匣與隱藏主視窗由另一個任務實作，你不需要讓主視窗隱藏）。
2. **啟動要求與路由**（13.3）：在 Presentation 定義啟動要求（顯示主視窗、新信（可帶 `MailtoMessage`）、開啟檔案）與路由；第一次啟動的參數與 `SingleInstanceGuard.ListenAsync` 收到的轉送參數都經過同一個解析器與路由。規則：
   - 轉送的參數不合法時只記錄錯誤的種類並顯示主視窗。
   - 有動作的要求開啟對應的視窗並帶到前面，主視窗維持原狀；沒有動作時把主視窗帶到前面（既有的 `WindowActivation.BringToFront`）。
   - 外殼尚未載入完成時收到的要求排隊，載入完成後依序處理。
   - 尚無帳號時新信排入佇列（最多 10 個），主視窗開啟帳號新增精靈並以通知列說明；第一個帳號新增完成後依序開啟；結束時捨棄。
   - 新信經 `IComposeLauncher.NewMessageAsync`；`mailto:` 的新信要在編輯器載入後立即保存一次（`ComposeOpenOptions.SaveWhenLoaded` 的語意）。**允許**在 `IComposeLauncher.NewMessageAsync` 加上選用的 `ComposeOpenOptions` 參數（既有的呼叫不變）並在 `ComposeLauncher` 實作；並以測試證明：`mailto:` 建立、沒有修改就寄出時，組裝讀到的是編輯器序列化的內文，不是空的。
   - 開啟檔案的要求交給 `IMessageFileViewer`（Main 的契約，`src/MailDesk.Presentation/Reading/Files/IMessageFileViewer.cs`，你只使用）：以 `GetService` 取得，沒有註冊時以通知說明「無法開啟這個檔案」。真正的實作由另一個任務完成。
3. **`--restart-after` 與 `IApplicationRestart`**（13.2、14.2 第 5 點）：`Program` 在取得單一執行個體之前等待該程序結束（最多 30 秒，逾時結束代碼 3）；在 Desktop 實作 Main 的契約 `src/MailDesk.Presentation/Startup/IApplicationRestart.cs`：以目前的執行檔與原本的 `--profile`、`--theme`、`--pseudo-locale` 加上 `--restart-after <目前的 pid>` 啟動新程序，再走一般的結束流程。
4. **應用程式識別**（13.7 第 3 點）：在 Desktop 提供依設定檔計算的應用程式使用者模型識別碼（預設設定檔一個固定值，其他設定檔附加設定檔路徑雜湊），啟動時在建立任何視窗之前以 `SetCurrentProcessExplicitAppUserModelID` 設定。之後的通知與跳躍清單使用同一個識別碼，請公開一個讓它們取得的方法。
5. **非預設設定檔的視窗標題**：主視窗的標題加上設定檔資料夾的名稱（預設設定檔不加）。
6. **預設郵件程式**（13.4）：
   - 登錄的讀寫介面（可以指定根位置），測試的根位置在 `HKEY_CURRENT_USER\Software\MailDesk.Tests\<隨機識別>`。之後的開機啟動與通知的註冊也會用它，介面要通用（建立鍵、設定字串值、讀取、刪除鍵樹）。
   - 註冊（ProgID、`Clients\Mail`、`RegisteredApplications`）、狀態的偵測（未註冊、已註冊但不是預設、是預設；註冊指向的設定檔是否為目前的設定檔）、移除、開啟系統的預設應用程式設定（以 `ShellExecute` 開啟網址，不經命令列殼層）、啟動時更新已註冊項目的執行檔路徑。
   - **`--unregister`**：在 `Program` 中於建立設定檔目錄之前處理：移除所有系統註冊後以 0 結束。系統註冊以一個可擴充的清單表示（例如 `ISystemRegistration`，各自提供「移除」），你先放入預設郵件程式；之後的開機啟動與通知的註冊會加入。
   - Core 中給介面層使用的介面（狀態、註冊、移除、開啟系統設定），實作在 Desktop（Windows 專屬的目標框架）。
7. **設定中心的頁面**：分類「一般」，頁面識別碼 `defaultMailProgram`、順序 200：顯示狀態與「設為預設郵件程式」、「移除註冊」。頁面以 `AddSettingsCenterPage` 註冊，可搜尋的項目提供標題與說明。

## 你擁有的範圍

- `src/MailDesk.Presentation/Startup/`（既有檔案可以修改；`IApplicationRestart.cs` 是 Main 的契約，不修改）
- `src/MailDesk.Presentation/Launch/`（新增：啟動要求、路由、佇列）、`src/MailDesk.Presentation/Integration/`（新增：頁面）
- `src/MailDesk.Core/Integration/`（新增）
- `src/MailDesk.Desktop/Startup/`、`src/MailDesk.Desktop/Integration/`（新增）、`src/MailDesk.Desktop/Program.cs`；`MainWindow.xaml.cs` 與 `ShellContext.cs` 只做接線需要的最小修改
- `src/MailDesk.Presentation/Compose/IComposeLauncher.cs`、`ComposeLauncher.cs`：只限第 2 點允許的修改
- 對應的測試資料夾（`tests/MailDesk.Presentation.Tests/Startup`、`Launch`、`Integration`，`tests/MailDesk.Desktop.Tests` 若存在，`tests/MailDesk.E2E.Tests` 新增的測試類別）

## 驗收條件

1. 參數解析的表格化測試：每種合法組合、每條互斥規則、`mailto:` 的惡意樣本（`attach`/`attachment`/`from` 被忽略、`file:` 路徑、超長、非法百分比編碼、大小寫的配置名稱、多個位置參數、非 `.eml` 的路徑），以及轉送時的再解析。
2. 路由的測試：外殼載入前排隊、尚無帳號時排隊（上限 10）與第一個帳號新增後開啟、有動作與沒有動作時主視窗的處理、不合法的轉送參數。
3. `mailto:` 新信沒有修改就寄出時，寄出的內文是編輯器序列化的（以既有的撰寫測試基礎設施證明；做不到時明說原因）。
4. 預設郵件程式：在測試根位置下驗證註冊寫入的每個鍵與值、三種狀態的偵測、路徑更新只在已註冊時發生、移除與 `--unregister` 刪除所有項目；測試結束時根位置被刪除。
5. `--restart-after`：等待與逾時的測試（以測試程序）。
6. 端對端（寫好測試類別，由 Main 執行）：第二次啟動帶 `mailto:` 開啟撰寫視窗並帶入收件者與主旨；第一次啟動帶 `--compose` 開啟撰寫視窗；`--unregister` 不建立設定檔目錄並以 0 結束。
7. Build、Format、架構測試、Presentation 測試全部通過。
