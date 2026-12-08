# P12-08a 安裝與更新的修正（Effort：high）

先讀 `common.md`。文件定稿時核對程式發現的四個問題（規格第 15 章目前把其中三個的現行行為寫成了規則，修正程式時一起改條文）。依據：`docs/SPEC.md` 第 14.1 節第 1 點、第 15 章（15.3 第 4 點、15.4 第 4 點與第 7 點）、`docs/adr/0022-packaging-installation-and-updates.md`。

## 目標

1. **自動檢查更新的開關立即生效**：`src/MailDesk.Presentation/Updates/UpdateNotice.cs` 只在 `Start` 時讀一次設定。改為監看設定的變更：執行中關閉時停止每天的檢查（不再登記新的項目；已登記的項目保留到使用者略過或處理），開啟時立即排定（啟動後的第一次檢查與之後每天一次，規則與現在相同）。「關於」頁的開關（`AboutUpdates`）與它是同一個設定。測試：執行中關閉後時間前進不再檢查、執行中開啟後會檢查（沿用 `UpdateNoticeTests` 的假時間與假更新服務）。
2. **更新後重新啟動回到同一個設定檔**：`src/MailDesk.Desktop/Updates/VelopackUpdateBackend.cs` 的 `ApplyAfterExit` 以空的 `restartArgs` 重新啟動。非預設的設定檔要帶回 `--profile <目錄>`（`AppIdentity.ProfileArguments` 已有這個規則：預設設定檔不附加）。以建構式注入重新啟動的參數，`AddUpdates()` 傳入目前的身分；測試以假的封裝框架呼叫或可觀察的參數驗證（不要真的套用更新）。
3. **解除安裝清除所有設定檔的註冊**：`UninstallCleanup.RunForCurrentUser` 只以預設設定檔的身分清除；以 `--profile` 用過的其他設定檔留下開機啟動（`Run` 鍵下的值 `MailDesk (<雜湊前 8 碼>)`）與通知的應用程式識別（`AppUserModelRegistration` 的鍵，`MailDesk.Desktop.P<雜湊前 16 碼>`）。改為也移除這些以固定前綴與格式可辨識的項目（只移除完全符合 MailDesk 格式的名稱，不碰其他程式的項目）；預設郵件程式本來就只有一份。若 `IUserRegistry` 需要列舉子鍵或值的方法，最小地擴充介面與 `WindowsUserRegistry`、測試用的實作。測試以測試的登錄根位置建立兩個設定檔的註冊，清除後兩者都不存在、其他程式的同鍵項目還在。
4. **降級訊息給出可行的作法**：資料庫比程式新時的說明（`src/MailDesk.Presentation/Startup/StartupText` 的相關訊息、`StartupDialogs`）目前建議「以備份還原到另一個設定檔」，但新版建立的備份舊版不接受。改為：安裝較新（原本）的版本即可繼續使用；要使用這個版本，請以另一個設定檔（`--profile`）重新加入帳號（郵件會從伺服器重新同步，本機的草稿、待寄等不可重建的資料留在原設定檔中）。兩種語言都改，訊息不含完整路徑以外的個人資料（目前的訊息若含設定檔路徑可以保留）。

5. **vCard 匯入的備援編碼不跟介面語言**：在地化任務把 `CurrentCulture` 改成介面文化之後，沒有 BOM 的 vCard 匯入時的備援編碼（`src/MailDesk.Infrastructure` 中 `StorageContactBook` 取「目前文化的 ANSI 字碼頁」的兩處）跟著介面語言改變：英文介面在台灣地區的電腦上會從 Big5 變成 1252，舊的 vCard 會變成亂碼。改為 Windows 系統的 ANSI 字碼頁（「非 Unicode 程式的語言」，與介面語言無關）；先查 .NET 11 取得它的正確方式（例如已登錄的字碼頁提供者對 `GetEncoding(0)` 的行為，或系統 API），不要憑記憶。測試：介面文化設為英文時，備援仍是系統的 ANSI 字碼頁（以可注入的字碼頁來源或比對系統 API 的結果）。規格中描述這個備援的條文（Grep「ANSI」）依實作改寫。範圍：`src/MailDesk.Infrastructure/` 中這個類別與它的測試。

## 規格與文件

- 規格 15.3 第 4 點、15.4 第 4 點與第 7 點依修正後的行為改寫（它們目前描述的是修正前的行為），14.1 第 1 點不必改。
- `docs/OPERATIONS.md` 中描述解除安裝、更新後重新啟動、降級的段落依修正後的行為更新。
- 這兩份文件是本任務明確允許修改的例外。ADR 由 Main 更新，你不改。

## 你擁有的範圍

- `src/MailDesk.Presentation/Updates/`、`src/MailDesk.Desktop/Updates/`、`src/MailDesk.Desktop/Installation/`、`src/MailDesk.Desktop/Integration/`（只為了第 3 點）、`src/MailDesk.Desktop/Startup/StartupDialogs.cs` 與 `src/MailDesk.Presentation/Startup/StartupText*`（只為了第 4 點）
- 對應的測試：`tests/MailDesk.Presentation.Tests/Updates/`、`tests/MailDesk.WebView.Tests/Integration/`（更新、解除安裝、登錄的測試）、`tests/MailDesk.Presentation.Tests/Startup/`
- **不要動** `src/MailDesk.Desktop/Program.cs`（同時進行的效能任務正在修改）；需要改它時寫成建議。

## 驗收條件

1. 五個問題都修正並各有測試（第 4 點以資源文字的測試或既有的啟動文字測試涵蓋）。
2. 規格的三處條文與 OPERATIONS 依修正後的行為一致。
3. Build、Format、架構測試與受影響專案的相關測試全部通過；改動解除安裝或啟動相關的程式後跑 `UninstallCleanupTests`、`StartupCheckTests` 與 E2E 的 `AppLaunchTests`（只跑這個類別）。
