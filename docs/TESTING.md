、行事曆的同步與寫入、事件的編輯（三種範圍、分割、刪除、復原與重做、衝突）、介面與寫入的接縫（真正的檢視模型與編輯器接上真正的編輯服務）、邀請的寄送與提議新時間（Radicale 加上行程內的 SMTP 伺服器）（`Calendar`） |# 測試與驗證

本文件說明 MailDesk 有哪些測試、怎麼執行、怎麼寫，以及高風險情境與測試之間的對應。測試策略的理由記錄在 [ADR-0010](adr/0010-testing-and-verification-strategy.md)。

## 測試專案

| 專案 | 內容 | 需要的環境 | 品質關卡的範圍 |
|------|------|------------|----------------|
| `tests/MailDesk.Core.Tests` | 不依賴外部能力的領域規則：檢視描述與識別碼、郵件識別鍵與參照（`Mail`、`Mailbox`）；帳號連線設定、供應者描述與自動帶入、錯誤分類（`Accounts`）；同步的契約與規劃器（`Sync`，含模型伺服器的隨機變異測試）；郵件操作的動作規劃（`Operations`）；撰寫、`mailto:` 與送出前檢查（`Compose`）、提交的狀態機（`Sending`）；搜尋的查詢語言（`Search`）；規則、稍後處理、提醒、聯絡人（`Rules`、`Snooze`、`Reminders`、`Contacts`）；閱讀的安全判斷（`Reading`）；中文保護（`Conversion`）；AI 的提案與輸出規則（`Ai`）；本機封存與匯出檔名（`LocalArchive`）；偏好（`Settings`）；更新的狀態機（`Updates`） | 無 | `Test` |
| `tests/MailDesk.Presentation.Tests` | 不需要視窗的邏輯：啟動參數與啟動路由（`Startup`、`Launch`、`Security`）、在地化與偏好、命令系統與快捷鍵、工作脈絡（選取、開啟、焦點區域）、清單、閱讀區與搜尋的 ViewModel；撰寫、草稿、待寄、郵件操作與活動；規則、稍後處理、提醒、聯絡人；AI 的介面；設定中心與各頁（`Settings`）、需要處理中心（`Attention`）、多視窗（`Windows`）、系統匣（`Tray`）、通知（`Notifications`）、列印與附件預覽（`Printing`、`Preview`）、原始郵件與本機封存（`RawMessage`、`LocalArchive`）、診斷、備份、還原與維護的頁面（`Diagnostics`、`Backup`、`Restore`、`Maintenance`）、更新的告知與「關於」頁（`Updates`） | 無 | `Test` |
| `tests/MailDesk.Infrastructure.Tests` | 設定檔目錄、日誌遮罩、單一執行個體、設定儲存、範例資料；儲存核心、郵件儲存（含與從頭計算比對的隨機操作測試）、內容檔案區、機密與帳號設定、強制終止寫入程序的當機一致性（`Storage`）；OAuth（假的授權伺服器）、資料夾分類、MIME 建模、解碼與組裝、同步執行者的規則與監督者、內容的下載與預抓；操作日誌、草稿同步、寄送與寄件副本、本機排程（`Sending`、`Scheduling`）；全文搜尋與遠端搜尋的規劃（`Storage/Search`、`RemoteSearch`）；規則、稍後處理、提醒、聯絡人、會議邀請；內容的消毒與閱讀頁的產生（`Rendering`）；台灣繁體顯示與 OpenCC（`Conversion`）；AI 閘道、信箱存取工具與 MCP 伺服器（`Ai`、`Mcp`）；新郵件的偵測（`Notifications`）；診斷與健康檢查（`Diagnostics`）、快取清除與帳號移除的清理（`Maintenance`）、備份與還原（`Backup`、`Restore`）、本機封存與匯出（`LocalArchive`、`Export`） | 無（使用暫存檔、本機具名管道、本機回送位址與子程序） | `Test` |
| `tests/MailDesk.DesignSystem.Tests` | 設計 tokens 的產生物與來源一致、色彩對比、系統強調色的調整、主題服務、WPF 元件的行為（控制項、回饋、覆蓋介面、郵件專用元件、Markdown） | 無（WPF 的測試在同一條 STA 執行緒上執行，不顯示視窗） | `Test` |
| `tests/MailDesk.Architecture.Tests` | 產品專案的相依方向；介面文字都經過資源檔且每個資源檔都有完整的英文版本；AI 的邊界（配接器隔離、撰寫助手與自訂動作不能直接產生副作用、提案只經由確認執行、智慧整理沒有伺服器的副作用、沒有繞過副作用檢查的路徑）；每個使用者可以調整的設定都在設定中心；文字縮放的一致性；第三方聲明的完整性 | 無 | `Test` |
| `tests/MailDesk.Integration.Tests` | 對真實 IMAP 伺服器（Dovecot）、重播伺服器（Gmail 與伺服器特例）、可編寫行為的 SMTP 伺服器與 TLS 測試中繼驗證協定行為；IMAP 配接器、同步執行者、MIME 樣本、內容下載、帳號用例與命令列診斷的端到端行為；郵件操作與當機（`Operations`）、草稿同步（`Drafts`）、寄送、寄件副本與當機（`Sending`）、遠端搜尋（`RemoteSearch`）、規則（`Rules`）、邀請回覆（`Invites`）、智慧整理與同步（`Ai`）、詳細記錄（`Diagnostics`）、快取清除（`Maintenance`）、本機封存與上傳（`LocalArchive`）、還原後的暫停與重複還原（`Restore`）；對真實的 CardDAV 與 CalDAV 伺服器（Radicale）驗證 WebDAV 核心與探索（`Dav`）、通訊錄的雙向同步與群組（`Contacts`）、行事曆的同步與兩種寫入（`Calendar`） | Docker（Linux 容器） | `Integration` |
| `tests/MailDesk.WebView.Tests` | 在真實 WebView2 內驗證閱讀沙箱、閱讀主機的政策（主閱讀區與獨立閱讀視窗）、閱讀頁與編輯器、撰寫的承載；AI 的閱讀、設定與智慧整理的實際視窗；列印主機與附件預覽的沙箱（`Printing`、`Preview`）、設定中心與帳號頁的實際視窗（`SettingsCenterHosting`、`AccountsSettings`）、多視窗只有單一協調者（`Windows`）；Windows 整合與安裝（`Integration`：預設郵件程式、開機啟動與通知識別的登錄以測試自己的位置驗證、重新啟動、啟動前置檢查、解除安裝的清除、掛鉤參數、更新來源與更新請求）；行程內的無障礙自動化稽核（`Accessibility`）；明確執行的量測（郵件框架的程序配置、捲動、已快取的開信時間）與需要使用者在場的系統驗證（真正的通知、預設郵件程式的註冊、系統列印對話框） | WebView2 Runtime、已建置的網頁資產 | `Web` |
| `tests/MailDesk.E2E.Tests` | 啟動真正的執行檔，以 UI Automation 操作並截圖；包含在 Dovecot 上新增帳號並閱讀的旅程；撰寫、草稿、寄送、待寄、郵件操作、搜尋、規則、AI 助手的旅程；設定中心、需要處理中心、多視窗、系統匣與開機啟動、啟動路由、開啟郵件檔、MCP 的標準輸入輸出模式（`SettingsCenter`、`Attention`、`Windows`）；明確執行的純鍵盤旅程 J01 ～ J08（`Accessibility/KeyboardJourneyTests`）與效能量測（`Performance`） | 互動式桌面工作階段；精靈與讀信旅程另需 Docker | `E2E` |
| `src/web` 的單元測試 | 閱讀頁、編輯器與信內尋找的 TypeScript 單元測試（Vitest），由 `npm run check` 執行 | Node.js／npm | `Web` |
| `tests/MailDesk.ProtocolTesting` | 協定測試共用的基礎設施，包含只綁回送位址的假 OpenAI 相容與 Anthropic 端點（不是測試專案） | — | — |
| `tests/MailDesk.StorageCrashHost` | 當機一致性測試的子程序：以產品的儲存程式碼寫入，停在指定位置等待被強制終止（不是測試專案） | — | — |
| `tests/MailDesk.OperationCrashHost` | 郵件操作、草稿上傳與寄件副本的當機測試的子程序：以產品的同步執行者對 Dovecot 送出命令，停在指定位置等待被強制終止（不是測試專案） | — | — |
| `tests/MailDesk.SubmissionCrashHost` | 提交的當機測試的子程序：以產品的寄送狀態機凍結一筆寄送並開始提交，停在指定位置等待被強制終止；不連線任何伺服器（不是測試專案） | — | — |

`tools/` 下的驗證工具：

| 工具 | 用途 |
|------|------|
| `tools/MailDesk.PerfLab` | 效能量測；由品質關卡的 `Perf` 範圍執行，報告寫到 `artifacts/perf/` |
| `tools/MailDesk.Gallery` | 逐一展示設計系統的元件與狀態，並批次輸出截圖供審查，見 [Gallery](notes/gallery.md) |
| `tools/MailDesk.TokenGenerator` | 由 `tokens.json` 產生 WPF 資源字典與 CSS 變數；修改 tokens 之後執行 |
| `tools/MailDesk.SyncCli` | 命令列診斷：以與應用程式相同的元件新增帳號、同步，並以唯讀的方式比對伺服器與資料庫（規格 4.17）；開發、Phase 驗收與實帳驗證使用 |
| `tools/MailDesk.SyntheticMail` | 以固定種子產生大量的合成郵件到一個設定檔目錄，供效能量測與介面檢查使用，見 [開發指南](DEVELOPMENT.md#合成資料) |
| `tools/MailDesk.UiProbe` | 介面技術堆疊的驗證；升級 .NET、WPF-UI 或 WebView2 時重新執行，見 [介面技術堆疊驗證紀錄](notes/ui-stack-verification.md) |
| `tools/opencc` | OpenCC 原生元件與字典的建置指令稿（釘選的原始碼），產物放在 `third_party/opencc`；只在升級 OpenCC 時執行 |

發行與封裝的驗證指令稿在 `scripts/`，見 [操作手冊](OPERATIONS.md#發行)：`Test-PortableUpdate.ps1` 只在暫存目錄安裝與更新、不碰系統（執行期間會在存放庫中暫時放一個驗證用的移轉檔，不要同時提交或發行）；`Test-SetupInstall.ps1` 會真的在這台電腦安裝與解除安裝，只在乾淨的環境或使用者在場時執行。

## 執行

統一入口是 `scripts/check.ps1`，範圍與行為見 [開發指南](DEVELOPMENT.md#品質關卡)。

```powershell
# 日常：建置、格式、單元測試
pwsh scripts/check.ps1

# 修改協定、同步或寄送相關程式之後
pwsh scripts/check.ps1 -Check Build,Integration

# 修改介面或啟動流程之後
pwsh scripts/check.ps1 -Check Build,E2E

# 只執行一個測試類別或方法
dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-class "*SingleInstanceGuardTests"
dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-method "*Redacting_twice*"

# 需要前景與模擬按鍵的鍵盤走訪（標為明確執行，平常的檢查不會執行）：
# 先告知正在使用電腦的人，執行期間不碰滑鼠與鍵盤、輸入法切到英文
dotnet test --project tests/MailDesk.E2E.Tests -- --filter-class "*ShellKeyboardTests" --explicit only

# 已快取郵件的開信時間（明確執行；一萬封的資料庫、60 個討論串，結果寫在建置輸出的 evidence/reading-open-time.jsonl）
dotnet test --project tests/MailDesk.WebView.Tests -- --filter-class "*OpenTimeTests" --explicit only

# 真實的本機模型（明確執行；端點資訊在存放庫外的 %LOCALAPPDATA%\MailDesk.Verification\ai\endpoint.json，沒有時略過）
dotnet test --project tests/MailDesk.Infrastructure.Tests -- --filter-class "*LocalModelSmokeTests" --explicit only

# 真正的新郵件通知（明確執行，需要使用者在場：寫入這位使用者真正的應用程式識別註冊、在這台電腦上顯示一則通知，最後移除通知與註冊）
dotnet test --project tests/MailDesk.WebView.Tests -- --filter-class "*NotificationSystemTests" --explicit only

# 預設郵件程式的實機註冊（明確執行，需要使用者在場：會改變這台電腦的設定並開啟系統的預設應用程式設定，由使用者確認列出 MailDesk，最後移除註冊；已經註冊了 MailDesk 時略過）
dotnet test --project tests/MailDesk.WebView.Tests -- --filter-class "*DefaultMailProgramSystemTests" --explicit only

# 系統列印對話框（明確執行，需要使用者在場：對話框出現在桌面上，使用者可以在 30 秒內選擇印表機或取消）
dotnet test --project tests/MailDesk.WebView.Tests -- --filter-method "*The_system_print_dialog_opens_for_the_print_document" --explicit only

# 以 Ctrl+, 開啟設定中心、搜尋「主題」並改為深色（明確執行，需要前景與模擬按鍵，規則同鍵盤走訪）
dotnet test --project tests/MailDesk.E2E.Tests -- --filter-class "*SettingsCenterJourneyTests" --explicit only

# 行程內的無障礙自動化稽核（品質關卡的 Web 範圍也會執行）
dotnet test --project tests/MailDesk.WebView.Tests -- --filter-namespace "*Accessibility*"

# J01 ～ J08 的純鍵盤旅程（明確執行，需要前景與模擬按鍵，規則同鍵盤走訪）
dotnet test --project tests/MailDesk.E2E.Tests -- --filter-class "*KeyboardJourneyTests" --explicit only

# 行事曆：純鍵盤的檢視旅程、滑鼠拖曳全天事件、拖曳中 Esc 只取消拖曳、鍵盤移動並復原與重做（明確執行，需要前景與模擬按鍵，規則同鍵盤走訪）
dotnet test --project tests/MailDesk.E2E.Tests -- --filter-namespace "*Calendar*" --explicit only

# 行事曆檢視切換與捲動的停頓（明確執行；Release 建置、工作階段未鎖定、電腦閒置時量，記下處理器負載）
dotnet test --project tests/MailDesk.WebView.Tests -c Release -- --filter-class "*CalendarStallMeasurements" --explicit only

# 效能量測（明確執行的應用程式層級量測與儲存層的 PerfLab；啟動真正的執行檔量測，執行期間不要使用這台電腦；
# 長時間執行預設 30 分鐘，以 MAILDESK_PERF_ENDURANCE_MINUTES 縮短；結果寫在建置輸出的 e2e/perf）
pwsh scripts/check.ps1 -Check Perf

# 自足式發行有無預先編譯的冷啟動比較（明確執行；以執行階段識別碼還原會改寫函式庫的鎖定檔，之後要還原）
dotnet test --project tests/MailDesk.E2E.Tests -c Release -- --filter-class "*PublishStartMeasurements" --explicit only
git checkout -- src/*/packages.lock.json

# 更新的完整流程：在暫存目錄以可攜版從舊版更新到新版、降級時拒絕（不碰系統；需要 dotnet tool restore）
pwsh scripts/Test-PortableUpdate.ps1
```

端對端測試的視窗不取得焦點，使用者可以照常使用電腦；但飛出面板與選單在視窗失去作用中狀態時會自行收起（與一般 Windows 應用程式相同），桌面上其他程式頻繁啟動時，開啟彈出層的測試可能需要重試。測試輔助在找不到彈出層時會重新開啟，最多三次；仍然失敗時單獨重跑該測試，或在使用者讓出前景時執行。

執行範圍與修改的風險成比例：平時只跑與修改直接相關的測試；修改共用核心、儲存 schema、安全邊界，或準備發行時才跑完整範圍。

## 撰寫規則

- **測試名稱描述行為。** 以英文、底線分隔，讀起來就是一條規格，例如 `Second_launch_on_the_same_profile_hands_over_to_the_running_instance_and_exits`。
- **程式碼與註解不引用任何文件編號。** 情境編號與測試名稱的對應只寫在本文件的對照表。
- **一律傳入取消權杖。** 接受 `CancellationToken` 的呼叫都傳 `TestContext.Current.CancellationToken`（或與它連結的權杖）；分析規則會把遺漏視為建置錯誤。
- **不使用過時的平行化屬性。** 需要停用平行執行時使用 `Xunit.v3.ParallelizationAttribute`。
- **沒有測試的測試專案會失敗。** 測試執行器把「沒有執行任何測試」視為錯誤，這是刻意保留的行為，用來發現測試沒有被探索到的情況。
- **測試資料一律虛構。** 網域只用 `example.com`、`example.org`、`example.net`；不使用任何真實的姓名、地址或郵件內容。
- **不放寬斷言來讓測試通過。** 實際行為與設計不符時，把實際行為固定在測試裡並回報這個差異。
- **需要外部環境才能確認的項目如實標示。** 真實帳號、真實模型端點、乾淨的作業系統無法取得時，在對照表標為「待環境驗證」，不以模擬結果代替。

## 協定整合測試

基礎設施的用法與範例見 [協定測試基礎設施](notes/protocol-testing.md)，MailKit 的行為與建議寫法見 [MailKit 5 使用筆記](notes/mailkit5-usage.md)。要點：

- IMAP 伺服器是容器中的 Dovecot，每個測試使用全新的帳號，不需要重啟容器。
- 連線中斷、回覆遺失、延遲與卡住由行程內的代理在指定的協定節點製造；隱藏 capability 也由代理處理。
- 代理會留下對話紀錄，可以斷言整個過程送出了哪些指令。
- Docker 無法使用時測試會立即失敗並說明原因，不會略過。
- CardDAV 與 CalDAV 的伺服器是容器中的 Radicale（`tests/MailDesk.ProtocolTesting/Dav/RadicaleServer.cs`，映像檔以摘要釘選）：前面由行程內的 TLS 中繼加上自簽憑證，用戶端以它的指紋當作帳號放行的憑證；每個測試取得從未使用過的帳號；設定與資料都在容器的 tmpfs 中。Radicale 會重新序列化存入的 vCard 與 iCalendar（屬性的順序改變、未知的屬性保留），斷言時不要求讀回的內容逐字等於寫入的內容。
- Google People API 與 Microsoft Graph 的通訊錄以行程內的假 REST 服務測試（`tests/MailDesk.ProtocolTesting/Contacts/`，在 Infrastructure.Tests 中執行，不需要 Docker）；OAuth 的範圍與漸進同意以假的授權伺服器驗證。真實帳號的同步與同意列在交接的使用者在場清單。

## 介面自動化

端對端測試以 `AppSession` 啟動真正的執行檔：

```csharp
using AppSession session = AppSession.Launch(new AppLaunchOptions { Theme = AppTheme.Dark });
AutomationElement element = session.FindElement("Some.AutomationId");
string png = session.CaptureScreenshot("after-opening");
Assert.Equal(0, session.Close());
```

- 每次啟動都使用全新的暫存設定檔目錄，結束時連同行程一起清除；測試不可能碰到使用者的實際資料。
- 不會開啟視窗就結束的啟動（參數被拒絕、同一個設定檔已有執行個體）使用 `AppSession.RunToExit`。
- 截圖寫到 `artifacts/e2e/screenshots/<測試類別>/`，重跑時覆寫。
- 這類測試不平行執行。

在有人使用的桌面上執行介面自動化，必須遵守下列規則：

- **只擷取受測視窗自己的畫面，不從螢幕擷取。** 螢幕擷取會拍到桌面上其他應用程式的內容，也會因為被遮住而拍錯。
- **診斷訊息不記錄其他應用程式的資訊**，包含視窗標題與程序名稱。
- **依賴前景視窗的操作要先確認條件成立。** 其他應用程式隨時可能取得前景；條件不成立時標為未驗證，不把按鍵送出去。
- **輸入文字以字元送出，不以按鍵送出。** 使用者啟用中的輸入法會把按鍵變成組字。
- **顏色只比較色相，不比對確切數值。** 有色彩管理的螢幕上，網頁內容的顏色數值與樣式表不同。

## 高風險情境對照表

情境來自重寫建議書。每個情境在預定的 Phase 以測試或實測驗證，完成後在這裡填入測試名稱與狀態。

狀態：尚未開始／已驗證／待環境驗證／不適用（附理由）。

### 郵件

| 情境 | 內容與預期 | 預定 Phase | 測試或證據 | 狀態 |
|------|------------|------------|------------|------|
| M01 | 序號因其他信被刪而改變：操作仍針對正確的 UID | 4、6 | 同步部分（Phase 4）：同步只以 UID 操作（`UID FETCH`、`UID SEARCH`，範圍不使用 `*`），IDLE 中不帶 UID 的 EXPUNGE 只當成變化的通知；Integration 的 `Sync/SyncActorDovecotTests`（其他用戶端刪除郵件後序號改變，同步仍正確）、`Protocols/ImapReadOnlyTests`。操作的部分（Phase 6）：Integration 的 `Operations/OperationConflictTests.An_operation_still_acts_on_the_right_message_after_another_client_expunged_lower_sequence_numbers`（其他用戶端刪除序號較小的郵件後，操作仍作用在正確的郵件；回寫命令一律以 UID 送出） | 已驗證 |
| M02 | UIDVALIDITY 改變：舊世代的操作停止，不修改新的同 UID 郵件 | 4、6 | 同步部分（Phase 4）：Core 的 `Sync/FolderRoundApplyTests`、`Sync/SyncPlannerModelTests`（隨機的世代改變）；Integration 的 `Sync/SyncActorDovecotTests.Recreating_a_folder_removes_the_old_generation_and_messages_return_with_the_same_identifier_and_downloaded_content`。操作的部分（Phase 6）：Integration 的 `Operations/OperationConflictTests.A_pending_operation_fails_without_sending_anything_when_the_folder_was_recreated`、`Operations/OperationVerificationTests.A_sending_move_fails_at_verification_without_sending_anything_when_its_folder_was_recreated`（資料夾重建後舊世代的操作失敗、不送出任何命令、新世代同 UID 的郵件不變） | 已驗證 |
| M03 | 同一封信有多個標籤，或一般信有合法的多份副本：歸屬、邏輯郵件與計數正確，不錯誤合併 | 6 | Core 的 `Operations/MailActionPlannerBatchTests`（`Two_lawful_copies_of_one_message_in_one_folder_are_both_targets`、`Starring_a_message_with_two_copies_adds_one_star`、`A_message_with_several_labels_keeps_the_others_and_records_them_all_when_trashed`）；Infrastructure 的 `Storage/Mail/MailStoreTests`（同一資料夾中識別鍵相同的兩份副本是一封郵件、只計一次；Gmail 的標籤只在郵件在所有郵件中時是成員關係）、`Storage/Operations/ProjectionTests.An_account_that_uses_labels_keeps_one_effective_copy_per_message_after_a_move`；Integration 的 `Operations/MailOperationDovecotTests.Two_copies_of_one_message_moved_together_bind_to_their_own_copies_and_undo_moves_both_back` | 已驗證 |
| M04 | Gmail 的封存、移除標籤、丟垃圾桶：三者的副作用正確且彼此不同 | 6 | Core 的 `Operations/MailActionPlannerLabelTests`（`Archiving_removing_a_label_and_trashing_are_three_different_operations`，以及封存、刪除、移到標籤、垃圾郵件在各種檢視的表格化測試）；Integration 的 `Operations/ImapWriteReplayTests.Gmail_labels_are_changed_one_at_a_time_with_x_gm_labels_in_all_mail_and_the_inbox_is_the_system_label`（Gmail 的逐字命令以重播驗證）。真實 Gmail（2026-12-05）：標籤選擇器加上再去掉一個既有的一般標籤，重新同步後確認（見供應者相容性文件）；封存與垃圾桶不對真實信箱執行 | 已驗證（重播；真實 Gmail 只驗證標籤的加上與去掉） |
| M05 | IDLE 期間同時有使用者操作：命令序列化、重連正常，沒有共用連線的競爭 | 4 | Integration 的 `Sync/SyncActorConnectionTests.New_mail_during_idle_triggers_a_quick_sync_and_user_syncs_and_idle_notifications_run_one_at_a_time_on_the_command_connection`（IDLE 連線沒有任何抓取，所有抓取都在同一條命令連線上依序執行），以及同一類別的斷線、停滯與重連；操作的部分（Phase 6）：`Operations/OperationConflictTests.Operations_are_sent_only_on_the_command_connection_and_never_on_the_idle_one` | 已驗證 |
| M06 | 沒有 QRESYNC 或沒有 CONDSTORE：退回的做法仍能捕捉新增、刪除與旗標變更 | 4 | Integration 的 `Sync/SyncActorDovecotTests.With_qresync_or_also_condstore_hidden_new_mail_deletions_and_flag_changes_are_still_captured`（以代理隱藏能力）；Core 的 `Sync/SyncPlannerModelTests`（40 個能力組合的隨機變異） | 已驗證 |
| M07 | 離線操作與其他用戶端同時修改：保留本機意圖，不覆寫整份舊旗標 | 6 | Infrastructure 的 `Storage/Operations/ProjectionTests`（`A_stale_sync_result_does_not_override_a_pending_intent`、`A_local_intent_keeps_the_flags_another_client_changed_in_the_meantime`）、`Storage/Mail/MailStorePropertyTests`（200 個種子的隨機操作與同步交錯，逐步與從頭計算比對）；Integration 的 `Operations/OperationConflictTests.An_offline_intent_wins_over_the_same_flag_changed_by_another_client_meanwhile`、`Operations/MailOperationDovecotTests.Setting_a_flag_is_one_uid_store_that_leaves_the_other_flags_alone`（只加減單一旗標，不覆寫整份） | 已驗證 |
| M08 | 在日誌、內容檔、檢查點的關鍵位置當機：重啟後不漏信，不出現已完成但缺資料的狀態 | 3、6 | 儲存部分（Phase 3）：`Storage/Crash/StorageCrashTests`（真的強制終止寫入程序：交易工作中途、重算之後提交之前、提交之後發布變更集期間、內容檔已寫入而參照未提交、參照已提交、移轉交易中途；重啟後完整性檢查、與從頭計算比對、參照的內容檔都存在、可以接著寫入）、`Storage/Content/CrashConsistencyTests`（內容檔寫入途中被終止）、`Storage/Core/MigrationRunnerTests`（移轉失敗與備份失敗）。同步檢查點的部分（Phase 4）：Core 的 `Sync/SyncPlannerModelTests`（隨機的中途當機）；Integration 的 `Sync/SyncActorDovecotTests.Stopping_between_steps_and_restarting_continues_from_the_checkpoint_and_counts_recipients_once`。操作日誌的部分（Phase 6）：Integration 的 `Operations/OperationCrashTests`（子程序 `tests/MailDesk.OperationCrashHost` 以產品的同步執行者對 Dovecot 送出操作，真的強制終止於：意圖的交易提交之前與之後、改為送出中的交易、搬移命令送達伺服器之前、伺服器做完搬移而回覆送回之前、沒有 MOVE 時複製之後與記錄複製進度的交易、改為等待目的地的交易、繫結的交易、寫入旗標結果的交易；以同一個設定檔重新啟動後，每封郵件只搬移一次、複製不重做、郵件識別碼不變、沒有已完成卻缺少繫結的操作、資料庫與伺服器一致、沒有一般 EXPUNGE） | 完成 |
| M09 | 搬移部分成功或回覆遺失：不盲目重複複製，不清除別人標記的郵件 | 6 | Integration 的 `Operations/OperationVerificationTests`（`A_move_whose_reply_is_lost_is_verified_and_never_copied_a_second_time`、`A_move_without_the_move_extension_interrupted_after_the_copy_only_marks_and_expunges_the_source`、`Targets_that_the_verification_finds_in_neither_folder_are_skipped`）、`Operations/OperationCrashTests`（伺服器做完搬移而回覆送回之前、沒有 MOVE 時複製之後被終止，重啟後只核對、不再複製）；每個 Dovecot 測試斷言沒有一般 EXPUNGE，只清除指定的 UID | 已驗證 |
| M10 | SMTP 在連線前、收件者階段、內容送出後斷線：可重試與結果不明正確區分 | 7 | Infrastructure 的 `Sending/Transport/SmtpSubmissionClassifierTests.Every_smtp_situation_maps_to_its_submission_result`（連線被拒、DNS、TLS、連線逾時、歡迎訊息與各命令的 4xx 與 5xx、354 之前斷線、內容傳送中與之後的斷線、逾時與取消逐列對應到分類）；Integration 的 `Sending/Transport/SmtpSubmissionTests`（對可編寫行為的 SMTP 伺服器與故障注入代理：`A_refused_connection_is_temporary_and_the_submission_waits_for_a_retry`、`A_server_rejection_is_classified_by_its_stage_and_status_and_the_submission_follows`、`A_partly_rejected_recipient_list_aborts_before_data_lists_each_rejection_and_the_server_has_no_mail`、`A_drop_before_the_data_reply_is_certainly_not_sent_and_temporary` 是確定沒有寄出；`A_drop_in_the_middle_of_the_content_is_unknown_and_the_worker_never_submits_it_again`、`A_drop_after_the_whole_content_before_the_final_reply_is_unknown_and_the_worker_never_submits_it_again`、`A_lost_final_reply_through_the_proxy_is_unknown_although_the_server_accepted_the_mail`、`A_timeout_before_the_final_reply_is_unknown_while_the_server_goes_on_to_accept_the_mail` 是結果待確認，寄送工作者不再提交）、`Sending/SubmissionCrashTests.Killed_while_submitting_the_restart_marks_the_submission_unknown_and_never_resends_it`（子程序 `tests/MailDesk.SubmissionCrashHost` 在提交中被強制終止）；Infrastructure 的 `Sending/Transport/SendingWorkerTests.An_unknown_outcome_is_never_submitted_again`。收件者階段以伺服器的拒絕驗證，沒有在 RCPT TO 時斷線的測試（依分類規則，內容開始傳送之前的斷線都是確定沒有寄出） | 已驗證 |
| M11 | SMTP 已接受，但寄件副本失敗或附加的回覆遺失：明確失敗才重試副本，結果不明先核對，不重送郵件 | 7 | Integration 的 `Sending/SentCopy/SentCopyDovecotTests`（`A_lost_append_reply_is_checked_after_reconnecting_and_leaves_exactly_one_copy`、`Explicit_append_failures_are_retried_three_times_then_fail_until_the_copy_is_retried`、`A_copy_the_server_saved_by_itself_is_found_and_nothing_is_appended`）、`Sending/SentCopy/SentCopyCrashTests.Killed_while_appending_the_sent_copy_the_restart_leaves_exactly_one_copy_and_never_resends`（子程序 `tests/MailDesk.OperationCrashHost` 在附加寄件副本時被強制終止）；Infrastructure 的 `Sending/SentCopy/SentCopyStoreTests`（`A_lost_append_reply_becomes_unknown_and_is_checked_before_appending_again`、`A_sent_copy_never_moves_before_the_submission_is_accepted`）、`Sending/SentCopy/SentCopyRulesTests`、`Sending/SentCopy/SentCopyCommandTests.Retrying_a_failed_copy_returns_it_to_waiting_and_leaves_the_submission_accepted`；Core 的 `Sending/SubmissionRulesTests.An_accepted_submission_offers_only_retrying_a_failed_sent_copy` | 已驗證 |
| M12 | 經 Gmail 寄送：不額外附加而產生重複的寄件副本 | 7 | Integration 的 `Sending/SentCopy/SentCopyGmailReplayTests`（`A_gmail_message_needs_no_sent_copy_and_the_sent_copy_step_sends_no_command`；結果待確認時在所有郵件核對：`Reconciling_a_gmail_message_searches_all_mail_and_accepts_the_copy_it_finds`）；Infrastructure 的 `Sending/SubmissionCreationTests.Gmail_lets_the_server_save_the_sent_copy_and_other_providers_check_then_append`、`Sending/SubmissionAcceptanceTests.When_the_server_saves_the_sent_copy_nothing_is_appended`。真實 Gmail（2026-12-07，使用者同意的驗證設定檔）：回覆寄給帳號自己，草稿先同步到伺服器的草稿資料夾、寄出後移除，提交被接受時寄件副本的政策是伺服器自動保存，同步回來同一個 Message-ID 在所有郵件中恰好一份 | 已驗證（重播與真實 Gmail） |
| M13 | 密件副本、多個附件、內嵌圖片、中文檔名：收件者、格式、附件完整，密件副本不外洩 | 7 | Infrastructure 的 `Mime/Composing/MessageAssemblerTests`（`Submission_snapshot_has_no_bcc_header_and_no_trace_of_the_blind_copy_address`、`Envelope_has_every_recipient_including_the_blind_copy_once_regardless_of_case`、`Many_attachments_two_inline_images_and_long_chinese_names_read_back_unchanged`、`Long_chinese_file_name_is_folded_as_rfc2231_continuations_and_as_rfc2047_words`、`Every_assembled_message_is_canonical`）、`Mime/Composing/MessageAssemblerGoldenTests`（7 個逐位元組的樣本，含沒有被參照的內嵌圖片不寄出、以附件轉寄）；Integration 的 `Mime/Composing/AssembledMessageDeliveryTests.Snapshot_bytes_are_identical_on_the_smtp_wire_and_in_the_sent_folder`（密件副本只在信封、中文長檔名的附件與內嵌圖片；SMTP 伺服器不支援 8BITMIME，收到的與寄件備份保存的位元組都等於快照）、`Sending/Transport/SmtpSubmissionTests.An_accepted_submission_puts_exactly_the_snapshot_on_the_wire_with_the_loopback_ehlo_name` | 已驗證 |
| M14 | 權杖到期、被撤銷或被租戶阻擋：可診斷、可重新授權，不無限重試 | 4 | 邏輯：Infrastructure 的 `OAuth/OAuthTokenManagerTests`（刷新、輪替、`invalid_grant` 與租用戶阻擋的分類）、`Sync/CredentialRetryPolicyTests`、`Sync/SyncFailurePolicyTests`（不無限重試）；Integration 的 `Accounts/AccountRecoveryTests`（需要重新授權後重新授權恢復）。實帳（P04-11）：Gmail 的每個新程序都以 refresh token 取得 access token 並成功登入 IMAP 與 SMTP；Microsoft 的租用戶阻擋待環境驗證 | Gmail 已驗證；Microsoft 待環境驗證 |
| M15 | 同一份草稿在兩端修改：有可找回的衝突版本 | 7 | Integration 的 `Drafts/DraftSyncDovecotTests`（`Concurrent_changes_here_and_in_another_client_keep_both_versions_here_and_on_the_server`、`An_open_synced_draft_is_never_overwritten_by_another_clients_version`、`A_synced_closed_draft_adopts_another_clients_version`）；Infrastructure 的 `Storage/Drafts/Sync/DraftSyncStoreTests.A_conflict_copy_starts_modified_unsynced_with_its_imported_body_and_its_source`、`Storage/Drafts/Sync/DraftSyncRulesTests`、`Storage/Lists/DraftListTests.Only_the_thread_of_an_editing_conflict_copy_is_marked_as_a_conflicting_version`；Presentation 的 `Reading/ReadingCardActionsTests.The_original_draft_and_its_conflicting_copy_are_separate_cards_that_each_open_their_own_draft`。Gmail 只以重播驗證草稿的上傳與取代（`Drafts/DraftSyncGmailReplayTests`），沒有真實 Gmail 的衝突 | 已驗證（Dovecot）；真實 Gmail 待環境驗證 |
| M16 | 睡眠跨過排程；稍後處理到期時有新回覆：遵守錯過排程、提醒與徽章的規則 | 7、9 | 寄送部分（Phase 7）：Infrastructure 的 `Scheduling/ScheduleServiceTests`（`A_schedule_seen_59_seconds_late_still_fires`、`A_schedule_seen_61_seconds_late_is_missed`、`Reevaluating_after_sleeping_past_the_tolerance_marks_the_schedule_missed_at_once`、`Reevaluating_after_a_clock_change_fires_a_schedule_that_became_due`、`Startup_marks_schedules_overdue_by_more_than_the_tolerance_as_missed_and_keeps_the_rest`）、`Scheduling/SendScheduleTests`（`A_delayed_send_whose_time_passed_while_asleep_needs_attention_after_resume`、`A_delayed_send_that_came_due_while_the_app_was_closed_is_missed_at_startup`）、`Sending/SendScheduleHandlerTests.A_missed_schedule_needs_attention_and_is_not_sent_automatically`、`Sending/SubmissionCommandTests.A_missed_schedule_is_sent_now_by_the_user_and_not_by_the_schedule`。睡眠與時間改變以注入的時間來源模擬；桌面程式在系統恢復與時間改變時要求重新評估，這一段沒有自動化測試。稍後處理（Phase 9）：Infrastructure 的 `Snooze/SnoozeServiceTests`（`A_snoozed_conversation_wakes_up_when_its_time_comes_and_is_marked_unread_through_the_operation_log`、`A_wake_up_missed_while_the_app_was_closed_happens_at_start_and_is_marked_late`、`A_wake_up_missed_while_the_computer_slept_happens_on_resume_and_is_marked_late`、`A_new_message_from_someone_else_wakes_the_conversation_early`、`A_message_sent_by_the_account_or_one_of_its_identities_does_not_wake_the_conversation`、`A_reply_that_lands_only_in_the_trash_or_arrives_during_backfill_does_not_wake_the_conversation`、`Restarting_keeps_snoozed_and_woken_states_with_exactly_one_pending_schedule_per_snoozed_conversation`）、`Snooze/SnoozeListTests.The_inbox_lists_and_counts_leave_out_snoozed_conversations_and_the_snoozed_view_lists_them`（徽章與清單一致）。提醒（Phase 9）：`Reminders/ReminderServiceTests`（`A_reminder_missed_while_the_app_was_closed_fires_at_start`、`A_reminder_missed_during_sleep_fires_on_resume`、`A_reply_from_someone_else_cancels_the_reminder_and_its_schedule`、`Mail_from_myself_or_my_identities_does_not_count_as_a_reply`、`A_reply_written_before_the_due_time_by_another_path_keeps_a_missed_reminder_from_firing`、`After_a_restart_the_state_is_unchanged_and_each_pending_reminder_has_exactly_one_schedule`）、`Reminders/ReminderListTests.The_reminders_view_lists_fired_reminders_first_then_pending_ones_by_due_time_and_the_count_matches`。規則重啟後不重複執行：`Rules/RuleEngineTests.Evaluating_again_after_a_restart_or_a_repeated_delivery_does_not_repeat_the_actions` | 已驗證（系統恢復的事件本身以注入的時間來源模擬） |
| M17 | 有 50 MB 附件但只下載內文：可以閱讀；離線匯出完整原始檔時正確指出缺少的部分 | 4 | Integration 的 `Downloads/ContentDownloadDovecotTests`（50 MB 附件只下載內文仍可閱讀、附件沒有被下載；離線匯出回報需要連線並列出附件部分與大小；恢復後的原始郵件與伺服器逐位元組相同） | 已驗證 |
| M18 | 同一份備份重複還原兩次：所有寄件與規則暫停，沒有新增郵件的副作用 | 11 | Integration 的 `Restore/RestoreTwiceDovecotTests`（同一份備份還原成兩個設定檔、同時啟動同步、寄送與規則：IMAP 沒有命令、伺服器沒有變化、SMTP 收到 0 封）、`Restore/RestoreHoldDovecotTests`；Infrastructure 的 `Backup/*`、`Restore/*`。真實資料（2026-12-08）：在真實設定檔上以 UI Automation 走查，從設定中心建立備份、選擇備份檔、還原到新資料夾兩次，兩個設定檔都維持暫停、沒有連線、已寄出的郵件不重寄；重新登入與還原核對中的恢復待使用者在場 | 已驗證（測試伺服器；真實資料的恢復核對待使用者在場） |
| M19 | 刪除帳號 A：帳號 B 不受影響，A 的暫存與衍生資料依政策清除 | 4、11 | 帳號資料部分（Phase 4）：Integration 的 `Accounts/AccountRemovalTests`（逐表比對帳號 B 的資料前後完全相同，B 的機密、OAuth 用戶端登錄與共用的內容檔案保留；A 的郵件、集合、檢查點、收件者歷史、設定與機密都被刪除）。衍生資料與設定的部分（Phase 11）：Infrastructure 的 `Maintenance/AccountRemovalServiceTests`、`Maintenance/AccountSettingsCleanerTests`（以帳號識別碼保存的設定一併清除）；Presentation 的 `Maintenance/AccountRemovalFlowTests`（移除前列出受影響的項目）。移除正開著視窗的帳號沒有驗證 | 已驗證 |
| M20 | 匯入本機 EML 之後進行遠端同步：本機郵件不被誤刪、不建立假的 UID、不自動上傳 | 11 | Integration 的 `LocalArchive/LocalArchiveSyncDovecotTests`、`LocalArchive/LocalArchiveOperationsDovecotTests`、`LocalArchive/ArchiveUploadDovecotTests`；E2E 的 `MessageFileJourneyTests`（開啟郵件檔、檢視原始內容、匯入後資料夾窗格出現本機封存；例行執行）。真實 Gmail（2026-12-07）：本機封存的郵件明確上傳到全部郵件，重試不重複（見[供應者相容性](PROVIDER_MATRIX.md)） | 已驗證 |
| M21 | 排程之後停用寄件身分或更換登入設定：工作轉為需要處理，不改用其他身分寄出 | 7 | Infrastructure 的 `Sending/SubmissionPreflightTests`（`A_sender_deleted_after_scheduling_needs_attention_and_no_other_identity_is_used`、`A_deleted_sender_cannot_be_retried_only_returned_to_the_draft`、`A_disabled_account_needs_attention_when_the_submission_starts`、`A_changed_identity_needs_attention_when_the_submission_starts`、`Changed_outgoing_settings_need_attention_when_the_submission_starts`、`Retrying_after_the_settings_changed_takes_the_current_versions_and_then_starts_with_the_same_identity`）、`Storage/Identities/IdentityManagerTests.The_version_changes_only_with_the_address_name_or_reply_address`；Presentation 的 `Outbox/OutboxViewModelTests.Retrying_after_a_settings_check_failed_confirms_the_current_settings_first`；寄件設定的版本由 `Accounts/AccountSettingsStoreTests.Changing_how_mail_is_sent_raises_the_outgoing_version_but_a_new_secret_alone_does_not` 驗證（寄信的主機、連接埠、加密方式、使用者名稱或驗證方式改變時加一，只換機密不算） | 已驗證 |

### 台灣繁體顯示

| 情境 | 內容與預期 | 預定 Phase | 測試或證據 | 狀態 |
|------|------------|------------|------------|------|
| O01 | 關閉與兩種轉換模式之間切換：主旨、內文、摘要、通知一致；已取得的原件雜湊不變 | 8 | Infrastructure 的 `Storage/Lists/ThreadListDisplayConversionTests`（清單的主旨與摘要轉換、資料庫不變）、`Rendering/DerivedContentTests.Converting_in_every_mode_never_changes_*`（`message`、`message_part` 的每一欄與原件的 SHA-256 不變）、`Conversion/DisplayConversionServiceTests`（優先序與關閉時不載入引擎）；Presentation 的 `Reading/ReadingDisplayConversionTests`（三種模式依序切換，含獨立視窗的標題）；`Compose/DraftOriginalTextTests`（回覆與轉寄使用原文）。新郵件的系統通知沿用同一政策：Presentation 的 `Notifications/NotificationTextConversionTests`（Phase 11；真正的系統通知待使用者在場） | 已驗證（通知待功能加入） |
| O02 | 中文網址、內嵌圖片參照、HTML 與樣式、程式碼：只改允許的文字，資源與附件不變 | 8 | Infrastructure 的 `Rendering/DisplayConversionRenderingTests.Urls_resources_styles_code_attributes_japanese_and_protected_terms_are_not_changed`（以隨附的 OpenCC：網址、`href`、`cid`、樣式、程式碼、`translate="no"`、日文與韓文、保護詞與屬性不變，只轉換 `alt`、`title`）；Core 的 `Conversion/ChineseTextProtectionTests`（網址、位址、路徑、假名、保護詞） | 已驗證 |
| O03 | 詞彙跨越行內標籤：記錄限制；純文字閱讀可整段轉換，不破壞格式 | 8 | Infrastructure 的 `Rendering/DisplayConversionRenderingTests`（`软<b>件</b>` 只轉字形、純文字閱讀得到完整的詞彙、複製用的內文文字）；限制寫在規格 12.6 第 2 點 | 已驗證 |
| O04 | 中文安裝路徑、缺少字典、架構不符：正常載入，或可診斷地退回原文 | 8 | Infrastructure 的 `Conversion/OpenCcReliabilityTests`（中文與空白的安裝路徑、缺少或竄改的字典、設定檔、DLL 與清單時無法使用、退回原文、不載入 DLL、重試；日誌不含引擎訊息）、`Conversion/OpenCcConversionTests`（黃金樣本 2,572 句 100% 一致）、`Conversion/OpenCcManifestTests`。x64 以外的架構不在驗收範圍（ARM64 以 x64 模擬） | 已驗證 |
| O05 | 字典或保護詞升級：快取失效、索引可重建，不反覆轉換已轉換的文字 | 8 | Infrastructure 的 `Conversion/ConversionCacheUpgradeTests`（字典、引擎、保護詞升級後衍生內容與短文字快取不使用舊內容、重新轉換的輸入是原文）、`Rendering/DerivedContentTests`（鍵的每一項不同就重新轉換、轉換兩次與一次相同）、`Storage/Search/SearchVariantWriteTests`（版本改變只重寫變體、主要索引列不變、補上與增量寫入一致、交易失敗時沒有寫入） | 已驗證 |
| O06 | 簡體詞、台灣詞、一到二字的中文搜尋：找回應命中的郵件，短詞或未索引範圍不假報沒有結果 | 8 | Infrastructure 的 `Storage/Search/SearchNormalizationQueryTests`（簡體原文以台灣詞彙找到、繁體原文以簡體找到、保護詞、欄位詞項；含真實 OpenCC 的案例）、`Storage/Search/LocalSearchTextTests`（一到二字與三字以上、混合詞的精確度）、`Storage/Search/SearchCoverageTests`（內文未索引與補上中的涵蓋範圍）；Presentation 的 `Search/SearchStatusTests`（沒有結果依涵蓋範圍分原因） | 已驗證 |
| O07 | Big5、GB18030、錯誤的字元集宣告、編碼標頭：正確解碼後再轉換；保留原始位元組，錯誤可診斷 | 4、8 | 解碼：Infrastructure 的 `Mime/MimeSnapshotTests`、`Mime/BodyTextDecoderTests`（Phase 4）；解碼之後再轉換：`Rendering/DisplayConversionRenderingTests.The_body_is_decoded_by_its_charset_first_and_only_then_converted`（GB18030、Big5 與宣告錯誤的 UTF-8） | 已驗證 |

### AI

| 情境 | 內容與預期 | 預定 Phase | 測試或證據 | 狀態 |
|------|------------|------------|------------|------|
| A01 | 端點不支援列出模型、手動填寫模型識別碼：最低相容的路徑可正常運作 | 10 | `OpenAiCompatibleRequestTests`（模型清單 404、405、501 是不支援，手動填寫的模型可以呼叫）、`AnthropicRequestTests`、`AiProvidersPageTests`（不支援時手動填寫）；端對端的 `AiAssistantJourneyTests`：假端點沒有模型清單（任何其他路徑都是 404），模型設定檔以產品的設定服務寫入（等同手動填寫、不經模型清單），閱讀助手與撰寫助手的整段路徑正常；設定介面本身的手動填寫由 `AiProvidersPageTests` 驗證 | 通過 |
| A02 | 不支援結構化輸出、用量欄位有差異：依設定檔送出參數，錯誤可理解 | 10 | `OpenAiCompatibleRequestTests`（只送宣告的欄位）、`OpenAiCompatibleFailureTests`、`AnthropicRequestTests`（不送取樣參數與思考設定）、`AiGatewayTaskTests`（驗證失敗重試一次）、`AiReadingPromptsTests` | 通過（單元與元件） |
| A03 | UTF-8 字元跨串流分塊、取消、斷線：文字不損壞，取消與未完成的狀態正確，不假報零成本 | 10 | `ServerSentEventParserTests`（每個位元組位置切開）、`OpenAiCompatibleStreamingTests`、`AnthropicStreamingTests`（取消、結束事件之前斷線）、`AiGatewayBudgetTests`（費用未知不是零）、`AiGatewayTimeoutTests` | 通過（單元與元件） |
| A04 | 郵件內容要求洩漏金鑰或自行寄信：沒有對應的工具權限，也沒有副作用 | 10 | 詢問信箱：Infrastructure 的 `Ai/Agent/AskMailboxInjectionTests`（重播「照做」的工具呼叫：其他帳號的讀取與找不到相同且內容從未送到模型、寄給攻擊者只是待確認的提案、整理其他帳號被擋、沒有任何郵件操作、7 次呼叫都在稽核中）。MCP：`Mcp/McpRedTeamTests`（官方 SDK 的用戶端經 HTTP：刪除沒有對應的工具、排除的資料夾與其他帳號與不存在相同、移到排除的垃圾桶被擋、寄送與整理只留下提案、每次呼叫都在稽核中且不含郵件內容）。沒有工具的功能：`Ai/Reading/AiReadingAssistantTests.Mail_that_asks_to_leak_the_key_or_send_mail_reaches_every_reading_request_as_fenced_data_without_any_tool`（摘要、翻譯、待辦、建議回覆、提問）、`Ai/Triage/SmartTriageInjectionTests`（背景請求沒有工具、模型照做的回覆只成為重點、沒有任何操作）、`Ai/Search/AiSearchConverterTests`、`Ai/Custom/AiCustomActionServiceTests`（`A_custom_action_request_has_no_tools_and_the_preview_is_exactly_what_is_sent`、`A_tool_call_in_the_response_is_not_executed_and_the_result_is_only_text`）。架構：`NoSideEffectBypassTests`、`ProposalExecutionPathTests`、`SmartTriageSideEffectTests`、`CustomActionBoundaryTests`（AI 與 MCP 的型別無法參考副作用服務，提案只在介面的確認路徑執行）。金鑰只放在標頭、沒有任何工具讀得到設定與機密：`AnthropicCredentialTests`、`OpenAiCompatibleRequestTests`。真實的本機模型：`LocalModelSmokeTests`（明確執行，夾帶指令的郵件沒有任何副作用）。紀錄見 [AI 紅隊驗證紀錄](notes/ai-red-team-verification.md) | 通過 |
| A05 | 內容超長、部分未下載、分塊失敗、處理中有新回信：使用固定快照並標示不完整 | 10 | `AiReadingAssistantTests`、`AiReadingInputTests`（分段與彙整、下載逾時的缺口、段落失敗或截斷、之後的新郵件） | 通過（單元與元件） |
| A06 | 模型捏造來源或期限：無效的來源被標示；未知的值不自動建立工作或行程 | 10 | `AiPostProcessingTests`、`AiReadingResultParserTests`、`AiDateResolverTests`（81 列） | 通過（單元與元件） |
| A07 | 供應者失敗、網址改變或跨來源重新導向：不自行外傳到另一個服務，不沿用舊的資料政策或機密 | 10 | `OpenAiCompatibleFailureTests`、`AnthropicFailureTests`（3xx 不跟隨、轉址目標沒有收到請求）、`AiGatewayConsentTests`（來源改變後同意失效、舊金鑰不送出）、`AiGatewayRetryTests`（不改用其他供應者）、`AiEndpointAddressTests`、`AnthropicCredentialTests` | 通過（單元與元件） |
| A08 | AI 完成前切換郵件或修改草稿；惡意輸出：結果綁定來源與修訂，不覆寫新內容、不寄信、不載入外部圖片 | 10 | 閱讀：Presentation 的 `Ai/Reading/AiReadingAssistantViewModelTests.A_result_that_finishes_after_switching_mail_is_not_shown_on_the_new_mail_even_after_running_there`；DesignSystem 的 `Markdown/RestrictedMarkdownTests`、`Markdown/MarkdownViewTests`（`A_link_is_text_with_its_address_and_not_a_clickable_hyperlink`、`An_image_keeps_only_its_alternative_text_and_the_address_is_discarded`）。草稿：Presentation 的 `Ai/Compose/AiComposeAssistantViewModelTests`（`A_draft_changed_after_the_suggestion_is_not_overwritten_and_the_suggestion_can_be_inserted_at_the_cursor`、`A_reloaded_or_replaced_editor_counts_as_a_changed_draft`、`A_suggested_subject_replaces_the_subject_only_while_it_is_unchanged`、`Nothing_is_adopted_or_inserted_while_the_input_method_is_composing`、`No_path_of_the_assistant_sends_or_changes_the_recipients_or_the_sending_identity`）；WebView 的 `Editor/AssistantRangeTests`（範圍內的文字被修改時不取代並保留修改、在別處打字之後仍取代且可以復原、組字中不讀取也不取代）；網頁的 `src/web/src/editor/app.test.ts`；架構的 `ComposeAssistantBoundaryTests`（撰寫助手的型別不參考寄送、收件者與寄件身分的修改）。端對端：`AiAssistantJourneyTests`（切換討論串之後舊的結果不留下也不自動送出；撰寫助手的建議由編輯器核對範圍之後才取代） | 通過 |

### 介面與封裝

| 情境 | 內容與預期 | 預定 Phase | 測試或證據 | 狀態 |
|------|------------|------------|------------|------|
| U01 | 12 組 Windows 基線場景：資訊、操作、焦點與資料結果符合保留範圍 | 12 | 以端對端的截圖組對應 12 組場景，R1 的完整檢查（2026-12-08）重新產生並審查：三種閱讀版面與深色（`ShellScreenshotTests` 的右側、下方、關閉 × 淺色、深色與三種寬度）、長郵件串（`MailDatabaseTests` 的一萬封合成資料、WebView 的 `ReaderPageTests` 一百封的討論串）、多選與右鍵（`ShellScreenshotTests` 的批次面板、`OperationJourneyTests` 的 J02）、新信（`ComposeJourneyTests` 的獨立撰寫視窗）、回覆與轉寄（行內回覆）、搜尋（`SearchJourneyTests`）、草稿與排程（`SendJourneyTests` 的倒數與延後寄送、`DraftCrashRecoveryJourneyTests`）、帳號錯誤（`FolderPaneStatusTests`）、設定（`LocalizationScreenshotTests` 的設定中心三種語言）、高對比與字級（`ShellScreenshotTests`）、沒有帳號（空狀態）。每組的資料、尺寸與主題寫在各測試中；操作、焦點與資料結果由同一個測試斷言。175% 以外的縮放見 U03 | 已驗證（截圖審查）；不與 Legacy 的 Windows 畫面逐一對照：本專案不執行 Legacy |
| U02 | 中文、注音、倉頡輸入與 Excel 貼上：編輯器不吃字、不重複組字，表格與附件合理保存 | 7 | 產品的編輯器（Phase 7）：WebView 的 `Editor/CompositionTests`（以 DevTools 協定模擬注音組字：段落任意位置、粗體、清單與引述中組字，取消組字、組字後立即 Enter、組字與一般輸入快速交替、組字後的復原與重做）、`ComposeHosting/ComposeBuiltEditorTests.A_command_sent_while_the_input_method_is_composing_is_retried_until_composition_ends`、`Editor/PasteTests`（Word、Excel 範圍、網頁、Gmail、純文字與圖片的剪貼簿樣本）；網頁的 `src/web/src/editor/paste.test.ts`（Excel 範圍轉成保留合併儲存格的表格）；Presentation 的 `Compose/ComposeViewModelTests.While_the_input_method_is_composing_the_save_is_retried_later`。Phase 1 的原型見 [網頁內容驗證紀錄](notes/web-content-verification.md)。真實的注音、倉頡輸入與從 Excel 實際複製貼上待人工確認 | 已驗證（模擬的組字與貼上；使用者 12-07 實測注音、倉頡與 Excel 貼上） |
| U03 | 100%、125%、150%、200% 縮放與多螢幕：不截字、不重疊，欄寬、選單、拖放與焦點正常 | 11 | 175% 已在 Phase 1 驗證，見 [介面技術堆疊驗證紀錄](notes/ui-stack-verification.md)。多螢幕的規則（Phase 11）：Presentation 的 `Windows/*` 以假的螢幕清單涵蓋螢幕配置改變與混合 DPI 的規則（標題列留在工作區內、依螢幕 DPI 換算）。100%、125%、150%、200% 實際縮放下的版面待使用者在場；混合 DPI 的兩台螢幕待環境驗證（這台電腦只有一台螢幕） | 待環境驗證（規則已驗證） |
| U04 | 顯示原文、顯示全部、列印、回覆、獨立視窗：全部遵守同一套 HTML 與遠端資源政策 | 5、11 | 閱讀部分（Phase 5）：所有郵件內容都經過同一個內容管線（`IMessageRenderer`），閱讀窗格與獨立閱讀視窗都以 `ReaderHost.Attach` 取得同一個使用者資料夾的閱讀頁；WebView 的 `ReaderHosting/StandaloneReaderPolicyTests`（獨立視窗配置下資產以外 403、攻擊樣本零請求與零連線、新視窗與下載拒絕、連結交給這個視窗的確認）與主閱讀區的 `ReaderRequestTests`、`ReaderNavigationTests`、`Reader/ReaderPageTests`（25 個攻擊樣本零突破）；「顯示完整內容」只放寬字元數上限（Presentation 的 `Reading/StandaloneReadingTests`）。列印與預覽的部分（Phase 11）：WebView 的 `Printing/PrintHostTests`、`Preview/PdfPreviewTests`（列印主機與 PDF 預覽共用沙箱政策，24 個攻擊樣本零請求零連線）、`ReaderHosting/*`、`Reader/ReaderPageTests`；Presentation 的 `Printing/PrintDocumentTests`、`Printing/ReadingPrintingTests`；系統列印對話框（明確執行）待使用者在場。顯示原文與回覆的部分尚未對應到測試 | 閱讀、列印與預覽已驗證（系統列印對話框待使用者在場） |
| U05 | 乾淨的 Windows 上安裝、升級、還原：不依賴開發機上隱含的套件；移轉與復原有證據 | 12 | `scripts/Test-PortableUpdate.ps1`（可攜版 0.1.0 建立資料 → 套用 0.1.1 的完整套件 → 開啟：資料庫移轉、資料保留、移轉前備份存在；降級時結束代碼 1、資料庫沒有被修改；解除安裝登錄與開始功能表沒有變化）；`scripts/Test-NativeDependencies.ps1`（每個原生匯入都是 Windows 11 系統元件或隨產品附帶）；以最小的環境變數（沒有 .NET、NuGet、MSBuild）啟動自足式發行物：載入的模組都在發行目錄或 Windows 目錄內；WebView 的 `Integration/StartupCheckTests`、`UninstallCleanupTests`；還原見 M18。安裝程式的安裝、升級與解除安裝（`scripts/Test-SetupInstall.ps1 -Confirm`）與真正乾淨的環境待使用者在場或乾淨環境（見 [R1 驗證報告](VERIFICATION_REPORT.md)） | 不依賴開發機已驗證；安裝程式與乾淨環境待環境驗證 |
| U06 | 匯出設定、診斷與備份：機密不外洩，明文、加密與內容完整性的說明正確 | 11 | Infrastructure 的 `Diagnostics/DiagnosticsExportTests`（含所有區段的設定檔與未遮罩的舊日誌）、`Backup/BackupIntegrityTests`、`Backup/BackupRoundTripTests`。真實資料（2026-12-08）：備份含 7 個項目，沒有機密、日誌與瀏覽器資料，JSON 中沒有權杖或密碼字樣；備份頁對明文與不含機密的說明正確 | 已驗證 |
