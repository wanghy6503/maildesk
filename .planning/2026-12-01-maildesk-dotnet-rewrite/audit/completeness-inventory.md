# 完工稽核：未完成項目的盤點

- 日期：2026-12-11
- 基準：`feat/maildesk-rewrite` 的 `39e86195`（程式碼與 `512a2f26` 相同，之後只改了規劃檔）
- 性質：唯讀盤點。只分類並附上證據，不決定要不要做。沒有執行建置或測試。
- 方法：
  - 逐份讀 Phase 1 ～ 14 交接的「風險與未驗證項目」「後續工作」（Phase 11 ～ 13 另讀「與原計畫不同之處」「待使用者決定的問題」）。
  - 讀 `docs/VERIFICATION_REPORT.md` 第 6、7、11 節、`docs/notes/performance-r1.md` 的分析與後續計畫、`docs/FEATURE_MATRIX.md` 的狀態欄、`findings.md` 的未結項目、`progress.md` 中 P14-07 的整合紀錄。
  - 以 Grep 與 CodeGraph 查證程式碼、測試與 `CHANGELOG.md` 的「未發行」段，對照 `docs/SPEC.md` 的條次。
- 查證分兩輪：
  - 第一輪：Phase 1 ～ 10 的 17 個長尾項目標為「未查證」，照樣列出，不猜成已完成。
  - 第二輪（同日）：這 17 項都對照程式碼查證過，依據欄以「已查證，仍存在」「已修好」「無法只讀程式碼判斷」開頭，彙整在第 3 節。

## 來源縮寫

| 縮寫 | 檔案 |
|------|------|
| 交接 P01 ～ P13 | `.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-NN-*.md` |
| 交接 P14 草稿 | `.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-14-calendar-editing.md` |
| 在場清單 | `.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/project-completion-user-items.md` |
| findings | `.planning/2026-12-01-maildesk-dotnet-rewrite/findings.md` |
| progress | `.planning/2026-12-01-maildesk-dotnet-rewrite/progress.md` |
| P12 的 AC | `.planning/2026-12-01-maildesk-dotnet-rewrite/archive/task_plan-phases-11-12.md` 的 P12-01、P12-02 |
| VR | `docs/VERIFICATION_REPORT.md` |
| 效能報告 | `docs/notes/performance-r1.md` |
| 規格 | `docs/SPEC.md` |
| 重寫建議書 | 存放庫外的 `MailDesk-Windows-DotNet-Rewrite-Proposal.zh-TW.md`（第 575 ～ 578 行的效能目標） |

## 1. 摘要

### 各分類的數量

| 分類 | 數量 |
|------|------|
| 規格缺口 | 18 |
| 缺陷 | 25 |
| 改善 | 43 |
| 需要使用者或環境 | 18 |
| 候選功能 | 11 |
| 已完成 | 20 |
| **合計** | **135** |

第二輪查證（同日）對照程式碼查證了第一輪標為「未查證」的 17 項，結論在第 3 節。分類的變動：
- DEF-26 已修好，移到 DONE-20。
- DEF-21 是預期行為，改列 IMP-43。
- IMP-39 的一半是規格缺口，移到 GAP-18。
- 新增 IMP-42（DEF-26 的殘留）。

編號不重排，所以 DEF-21、DEF-26 空號。

### 最重要的 5 項（依對使用者的影響）

1. **介面停頓（GAP-01 ～ GAP-04）**：開撰寫視窗最長 326 毫秒、搜尋與返回每次 100 ～ 190 毫秒、初次同步期間最長 478 毫秒，這些都是每天的操作。
   - 預算出自 P12 的 AC 與重寫建議書，`docs/SPEC.md` 沒有郵件端的一般停頓預算。
   - AC 允許「未達標者有分析與後續計畫」，所以 Phase 12 在程序上已經驗收。
2. **安裝程式與乾淨環境沒有實際執行（ENV-01、ENV-02）**：P12-04、P12-07 的 AC 只完成可攜版的部分，這是改為 `1.0.0` 的前提，需要使用者決定驗證的地點。
3. **討論串標頭沒有標籤（GAP-05）**：規格 5.2 第 1 點要求，使用 Gmail 的帳號每天都會看到。Phase 5 留為未完成，之後沒有交接提到補上。
4. **郵件列的 UI Automation「Select」是切換（DEF-03）**：輔助技術呼叫「只選這一項」時會累積多選，之後的封存或刪除會作用在多個討論串。
5. **Google 與 Graph 新增聯絡人不是冪等（DEF-01）**：回應遺失時重送，會在使用者的雲端通訊錄中建立重複的聯絡人。

### 不確定的判斷

1. **效能預算的強度**：`docs/SPEC.md` 的郵件端只有兩處。
   - 5.22 驗證表的「開信 p95 目標 300 毫秒」，綁在瀏覽器層的 `OpenTimeTests`。Phase 5 量到 p95 132 毫秒；R1 第一輪在負載下是 552 毫秒，最終的無負載重跑沒有包含它（VR 的 140 毫秒是行程內的量測）。所以列為 GAP-17。
   - 行事曆的 17.10 第 8 點，已達標（DONE-01）。
   - 冷啟動約 3 秒與 100 毫秒停頓出自 P12 的 AC 與重寫建議書。建議書用的是「約」「目標」，停頓那條只限定在「同步／AI／OpenCC 執行時」。
   - 我把 GAP-01 ～ 04 列為規格缺口（引用已接受的 AC）。其中只有 GAP-01（初次同步）落在建議書原文的情境內；GAP-02、GAP-03 是否在建議書的範圍內不明確。
   - IMP-01、IMP-02（冷啟動 p95、第一次繪製）列為改善：中位數達標，第一次繪製發生在可以操作之前。
2. **GAP-08 協定層級的詳細記錄**：規格 14.5 第 4 點的措辭是限制（「只記錄命令的名稱、回應的狀態與耗時」）。我解讀為隱含「要有」；若解讀為「有的話必須如此」，它就是改善。
3. **GAP-16 時區名稱**：規格 18.3 第 2 點寫的是「Windows 以介面語言提供的顯示名稱」，但 Windows 只依作業系統語言提供，字面的要求可能本來就做不到，也可以改寫規格。
4. **GAP-10 本機封存的識別色**：只引用 14.1 第 1 點的一般條文，沒有專門條次。
5. **IMP-07 無障礙未稽核的畫面**：P12-02 的 AC 要求「自訂控制項都有自動化對等項」，但未稽核不等於已知違規，所以列為改善。實際跑一次稽核之後可能會產生規格缺口。
6. **DEF-06、DEF-07** 列為缺陷或改善都說得通：前者是告知遺失，後者平常無害。
7. **DEF-08 資料夾角色**：Phase 6 觀察到現象，成因是推論，沒有查證。
8. **第一輪標「未查證」的 17 項**，第二輪已全部對照程式碼查證（第 3 節）。只讀程式碼無法下結論的有三項：
   - DEF-19 附件另存的成因；
   - DEF-20 飛出視窗開著時程式不結束；
   - IMP-43 待寄匣中原本報告的是哪些按鍵。

   另外 DEF-27 是否每次都會觸發載入、IMP-40 的實際行為，也要實際操作確認。
9. **U02 的文件不一致**：findings 記錄 12-07 使用者以注音、倉頡輸入與 Excel 貼上手動確認正常，但 VR、功能矩陣 F10 與在場清單仍列為待在場。我判為已完成（DONE-11），要改的文件與行號在第 4 節。

### 不列入的內容

- 規格各章「不在本章範圍」中沒有標為候選的項目（例如備份加密、mbox 與 PST 匯入、`.ics` 匯入、事件搜尋）：它們是範圍外，不是未完成。
- 規格已明文接受的取捨：
  - 5.10 第 3 點，可疑連結的檔名例外。
  - 13.10 第 1 點，獨立視窗只以標頭按鈕與 Ctrl+P 列印。
  - 18.13 第 2 點，開始前超過 4 週的提醒不通知。
  - 18.14 第 4 點，邀請仍可能重複或不寄的情形。
- 已由之後的例行檢查涵蓋：Phase 4 的桌面程式啟動端對端，現在在 E2E 中例行執行。
- 設計語言的限制：Phase 1 的網頁區沒有圓角。
- 開發環境：使用者家目錄的 Testcontainers 設定檔。
- 交接中已在同一個 Phase 內處理完的整合問題。

## 2. 盤點表

依分類排序：規格缺口（GAP）、缺陷（DEF）、改善（IMP）、需要使用者或環境（ENV）、候選功能（CAN）、已完成（DONE）。規模：小＝半天內，中＝一兩天，大＝需要設計或多個 Subagent。

| 編號 | 項目 | 來源 | 分類 | 規模 | 依據與說明 |
|------|------|------|------|------|------------|
| GAP-01 | 初次同步期間的介面停頓：一萬封時 9 次超過 100 毫秒，最長 478 毫秒 | 交接 P12「風險」「後續」；VR 第 6 節；效能報告「後續計畫」第 5 點 | 規格缺口 | 中 | P12 的 AC「沒有持續超過 100 毫秒的介面停頓」；重寫建議書「同步／AI／OpenCC 執行時，鍵盤與清單導覽不出現持續超過 100 ms 的主執行緒停頓」，本項落在原文的情境內。成因沒有拆解：同步送到外殼的變更（清單、資料夾計數、需要處理中心）在介面執行緒上的成本。Phase 13、14 沒有處理（`CHANGELOG.md` 未發行段沒有相關項目）。 |
| GAP-02 | 開關撰寫視窗（4 次，最長 326 毫秒）與獨立閱讀視窗（182 毫秒）的停頓 | 交接 P12；VR 第 6 節；效能報告「開關獨立閱讀與撰寫視窗的停頓」與後續第 4 點 | 規格缺口 | 中 | 同 GAP-01 的 AC；建議書的條文限定在同步、AI、OpenCC 執行時，視窗開關是否在範圍內不明確。成本是新視窗第一次的版面配置與繪製；撰寫視窗要延後建立不立即可見的部分。 |
| GAP-03 | 切換檢視（搜尋與返回）每次約有一次 100 ～ 190 毫秒的停頓 | 交接 P12；VR 第 6 節；效能報告「搜尋與切換檢視時的短停頓」 | 規格缺口 | 中 | P12 的 AC。清空舊列與建立新列都在介面執行緒上；後續方向是先換上新的列再釋放舊的。 |
| GAP-04 | 開信期間偶有 119 ～ 163 毫秒的停頓 | VR 第 6 節；效能報告後續第 6 點 | 規格缺口 | 小～中 | P12 的 AC。量測時以輔助技術列舉清單列，干擾沒有拆開；先以控制通道重新量，可能不需要改產品。開信本身在行程內量到 p95 140 毫秒；瀏覽器層的開信時間見 GAP-17。 |
| GAP-05 | 討論串標頭沒有顯示標籤 | 交接 P05「風險」（P05-07 未完成，寫「Phase 6 的標籤操作時一併處理」）；之後的交接沒有提到 | 規格缺口 | 中 | 規格 5.2 第 1 點：標頭要有標籤（只有使用標籤的帳號；排除目前檢視的標籤、垃圾郵件、垃圾桶與不顯示的系統標籤）。`src/MailDesk.Core/Mailbox/ThreadContent.cs` 的 `ThreadContent` 沒有標籤；`src/MailDesk.Desktop/Views/ReadingPaneView.xaml` 的標頭只有主旨、待同步圖示與命令。屬於 F03、F04（R1 承諾範圍）。 |
| GAP-06 | 列印不保留閱讀區暫時展開的引文 | 交接 P11「風險」（列印）與「後續」；交接 P12「後續」 | 規格缺口 | 小～中 | 規格 13.10 第 2 點：引文的處理與閱讀區當下的狀態相同。現況是主機收不到暫時展開的狀態，依預設摺疊；要在閱讀頁的協定加一個訊息。 |
| GAP-07 | 錯過的稍後處理沒有進入需要處理中心 | 交接 P11「風險」（需要處理中心）與「後續」 | 規格缺口 | 小～中 | 規格 14.4 第 2 點把「錯過的本機排程（延後寄送、稍後處理、提醒）」列為來源。`src/MailDesk.Infrastructure/Snooze/SnoozeService.cs` 的 `OnMissed` 只以 `Late` 喚回，`src/MailDesk.Presentation/Attention/` 沒有稍後處理的來源。10.4 第 2 點寫延遲喚回不需要確認、標示為延遲喚回（已做），兩條要一起看：需要處理中心的項目是告知，不是確認。 |
| GAP-08 | 協定層級的詳細記錄沒有做 | 交接 P11「風險」（診斷）與「後續」；交接 P12「後續」 | 規格缺口 | 中 | 規格 14.5 第 4 點：「協定的詳細記錄只記錄命令的名稱、回應的狀態與耗時」。`src/MailDesk.Infrastructure/Protocols/ProtocolLog.cs` 只供命令列診斷（原始往來、遮罩後寫檔），桌面程式的詳細記錄沒有逐命令的協定紀錄。分類的不確定見摘要。 |
| GAP-09 | 已開著的獨立閱讀視窗不即時套用新的自動標已讀延遲 | 交接 P11「風險」（設定中心）與「後續」 | 規格缺口 | 小 | 規格 14.1 第 1 點：設定「變更立即生效並保存」。現況要重新開啟視窗才套用。 |
| GAP-10 | 本機封存帳號的識別色沒有入口可以改 | 交接 P11「風險」與「後續」 | 規格缺口 | 小 | 規格 14.1 第 1 點（可以調整的設定都在設定中心）。`src/MailDesk.Presentation/Accounts/Settings/AccountDetailViewModel.cs` 第 175 行對本機封存忽略顏色的變更；其他帳號可以改。 |
| GAP-11 | 郵件檔視窗中的文字附件預覽不使用宣告的字元集 | 交接 P11「風險」（列印）與「後續」（`AttachmentInfo` 加字元集） | 規格缺口 | 小 | 規格 13.11 第 5 點：依附件宣告的字元集解碼，沒有宣告時才偵測。`src/MailDesk.Infrastructure/Rendering/AttachmentTextReader.cs` 對開啟的郵件檔（負數識別碼）一律傳回沒有字元集；`AttachmentInfo` 沒有字元集。信箱中的郵件不受影響（以 `message_part` 查詢）。 |
| GAP-12 | 獨立閱讀視窗的邀請卡片沒有行事曆的動作（提議新時間、接受或拒絕提議、從行事曆移除） | progress 的 P14-07 整合紀錄（限制）；交接 P14 草稿沒有列 | 規格缺口 | 小 | 規格 5.15 第 2 點（與閱讀窗格相同的閱讀元件）、18.14 第 6 ～ 8 點。`src/MailDesk.Desktop/Reading/StandaloneReaderServiceCollectionExtensions.cs` 建立 `ReadingViewModel` 時沒有傳 `inviteActions` 與 `proposalDialog`（`calendarNavigator` 有傳）。與 GAP-13 同一個根因。 |
| GAP-13 | 獨立閱讀視窗沒有「退訂」 | findings「Phase 9 的未結項目」 | 規格缺口 | 小 | 規格 10.8 第 1 點（郵件卡片的「退訂」）、5.15 第 2 點。同一個檔案沒有傳 `unsubscribe`；`UnsubscribeActions` 綁主視窗的確認服務（`src/MailDesk.Desktop/Reading/UnsubscribeServiceCollectionExtensions.cs`），要為獨立視窗另建一份。 |
| GAP-14 | 通訊錄與行事曆的漸進同意沒有「複製授權網址」 | 交接 P13「風險」（小瑕疵） | 規格缺口 | 小 | 規格 4.5 第 1 點：瀏覽器沒有開啟時，介面提供複製授權網址的方式；16.5 沿用 4.5 的流程。`src/MailDesk.Desktop/Accounts/Settings/AccountsSettingsServiceCollectionExtensions.cs` 的 `OAuthSyncAuthorization` 以 `authorizationStarted: null` 呼叫；帳號精靈與重新登入有提供。 |
| GAP-15 | 行事曆編輯器的時間文字框打到一半按 Esc，不詢問捨棄 | 交接 P14 草稿「風險」（編輯器） | 規格缺口 | 小 | 規格 18.15 第 5 點（Esc 關閉編輯器，有修改時先確認）、18.3 第 5 點。時間文字框失去焦點才生效，還沒生效的輸入被直接丟掉。 |
| GAP-16 | 時區的在地化名稱取自 Windows 的作業系統語言 | 交接 P14 草稿「風險」與「後續」 | 規格缺口 | 中 | 規格 18.3 第 2 點：以介面語言的顯示名稱，可以搜尋名稱、城市與位移。英文 Windows 上以中文介面搜不到「台北」。要另備時區名稱的資料（例如 CLDR），也可以改寫規格；不確定見摘要。 |
| GAP-17 | 瀏覽器層的開信時間（`OpenTimeTests`）在 R1 沒有以無負載重跑 | 效能報告「結果（第一輪）」與「後續計畫」第 2 點；VR 第 6 節 | 規格缺口 | 小 | 規格 5.22 的驗證表把「開信時間（p95 目標 300 毫秒）」綁在 WebView 的 `ReadingPane/OpenTimeTests`。Phase 5 量到 p95 132 毫秒；R1 第一輪在負載下中位數 224、p95 552 毫秒；最終量測表只有行程內的 p95 140 毫秒（50 次），沒有這一項。先在閒置、未鎖定時重跑（`docs/notes/performance-r1.md` 的「重跑」有命令）；仍超過時才要看框架程序的建立與 `srcdoc` 的排版。 |
| GAP-18 | 內文因帳號問題無法下載時，閱讀區沒有顯示帳號狀態的說明與動作 | 交接 P05「風險」（P05-07 未完成：「帳號層級內文結果接上狀態投影」）；第二輪查證 | 規格缺口 | 小～中 | 規格 5.5 第 3 點的表：`AccountNotSyncing`、`AccountError` 要顯示「帳號狀態的說明與動作（`AccountStatusProjection`）」。`src/MailDesk.Presentation/Reading/ReadingCardBuilder.cs` 第 327 ～ 329 行只顯示固定的「這個帳號目前無法下載郵件；請查看資料夾窗格中的帳號狀態」，沒有動作。修正要把帳號狀態的投影傳進閱讀區（`ReadingViewModel` 的建構與 Desktop 的註冊各動一處），小～中。 |
| DEF-01 | Google 與 Graph 新增聯絡人不是冪等 | 交接 P13「風險」與「後續」 | 缺陷 | 中 | 用戶端不能指定識別碼，回應遺失時重送會在伺服器建立重複的聯絡人。`src/MailDesk.Infrastructure/Contacts/Sync/ContactSyncStore.cs` 註解中的「新增以同一個穩定識別重送」只對 CardDAV 成立。交接的建議是重送前先查是否已存在。 |
| DEF-02 | Google 刪除聯絡人時不帶版本 | 交接 P13「風險」 | 缺陷 | 小 | 規格 16.9 第 3 點要求刪除帶 `If-Match`；People API 的刪除沒有版本參數（平台限制），他處剛修改的聯絡人仍會被刪除。可以考慮刪除前讀一次 etag 比對。 |
| DEF-03 | 郵件列的 UI Automation「Select」實作成切換 | 交接 P05「風險」（延到無障礙驗收） | 缺陷 | 小 | `src/MailDesk.DesignSystem/Mail/MailRow.cs` 第 452 行，`Select()` 等同 Ctrl 加點擊。UIA 的 `Select` 語意是「只選這一項」；輔助技術或語音控制呼叫它時會累積多選，之後的封存、刪除會作用在多個討論串。Phase 12 的稽核只查名稱與模式，沒有查語意。 |
| DEF-04 | 邀請卡片的行事曆動作一律以 UTF-8 解碼行事曆原文 | progress 的 P14-07 整合紀錄（限制） | 缺陷 | 小 | `src/MailDesk.Infrastructure/Invites/InviteCalendarActionService.cs` 第 249 行；同一個資料夾的 `StorageMessageInvites` 依宣告的字元集解碼。`text/calendar` 部分宣告 Big5 等字元集時，提議、接受或拒絕提議、從行事曆移除會讀到亂碼的標題與地點，可能寫回行事曆或寄出。 |
| DEF-05 | 從獨立閱讀視窗「在行事曆中檢視」不把主視窗帶到前景 | 交接 P13「風險」（小瑕疵） | 缺陷 | 小 | `src/MailDesk.Desktop/Calendar/CalendarServiceCollectionExtensions.cs` 的 `CalendarNavigator` 只切換行事曆，沒有啟用主視窗，使用者看不到結果（規格 17.9 第 1 點）。 |
| DEF-06 | 通訊錄在伺服器消失、待送出變更被捨棄的通知只存在記憶體 | 交接 P13「風險」（只存在記憶體的狀態）與「後續」（通知持久化） | 缺陷 | 小 | 規格 16.7 第 7 點要列入需要處理中心。重新啟動後項目消失，使用者可能不知道修改被捨棄（`src/MailDesk.Core/Contacts/ContactSync.cs` 的 `RemovedAddressBook`）。 |
| DEF-07 | `compose.DefaultIdentity` 沒有清理 | 交接 P11「風險」與「後續」；findings「P11-12 留下的事項」 | 缺陷 | 小 | 帳號移除後偏好指向不存在的身分；`src/MailDesk.Core/Compose/IdentitySelection.cs` 找不到時傳回空，平常無害。郵件資料庫重建而設定檔保留時，識別碼重新編號，可能指到另一個身分。規格 14.6 第 5 點的意圖涵蓋這個情況，但字面只寫帳號識別碼。`src/MailDesk.Presentation/Maintenance/InterfaceSettingsCleaners.cs` 沒有撰寫的區段。 |
| DEF-08 | 資料夾角色：名稱推測可能先佔走角色，帶 `\Sent` 屬性的資料夾變成一般 | 交接 P06「風險」 | 缺陷 | 小～中 | **已查證，仍存在。** Dovecot 上同時有帶 `\Sent` 的「Sent」與名稱「Sent Items」時觀察到；寄件副本可能存到錯的資料夾（規格 4.9 第 4 點）。`src/MailDesk.Infrastructure/Protocols/Imap/FolderClassifier.cs` 第 102 ～ 108 行，屬性與名稱推測傳回同一種角色、不帶來源。`src/MailDesk.Infrastructure/Sync/FolderListingWriter.cs` 第 53 行依伺服器列出的順序寫入。`src/MailDesk.Infrastructure/Storage/Mail/MailStore.Collections.cs` 第 39 ～ 42、69 ～ 72 行：角色已被同帳號的集合佔用時一律改為一般，偵測到的角色不會取代別的集合的偵測角色。修正：分類結果帶出來源，屬性角色優先。只調整列出時的寫入順序可以在分類器與 `FolderListingWriter` 內完成；要讓已被名稱推測佔走的角色讓位，就要改 `MailStore.UpsertCollection` 的共用規則。 |
| DEF-09 | 行事曆引擎：浮動或全天的系列遇到 UTC 的 `UNTIL` 時，截止那一天附近可能差一天；`THISANDFUTURE` 之後的時間移動沒有特別處理 | 交接 P14 草稿「風險」（引擎） | 缺陷 | 小～中 | 檢視可能多一次或少一次發生；分割的寫回可能與其他用戶端不一致。 |
| DEF-10 | 行事曆提醒：`THISANDFUTURE` 的例外只套用到自己 | 交接 P14 草稿「風險」（提醒） | 缺陷 | 小 | 之後的發生仍以原系列的提醒觸發。 |
| DEF-11 | 行事曆拖曳：跨午夜事件在第二天那一段的上緣拖曳也會設定開始；編輯器開著時仍可以用滑鼠拖曳 | 交接 P14 草稿「風險」（檢視） | 缺陷 | 小 | 前者改到錯的端點；後者可能與編輯器中未儲存的修改衝突（規格 18.3 第 5 點）。 |
| DEF-12 | 自訂重複規則不跟著開始日期走 | 交接 P14 草稿「風險」（編輯器） | 缺陷 | 小 | 改了開始日期之後，例如每週的星期幾仍是舊值，系列的第一次可能不在開始那一天。 |
| DEF-13 | 還原後的暫停期間，通訊錄仍可以開啟同步並執行探索 | 交接 P13「風險」（Subagent 回報的限制） | 缺陷 | 小 | 只有讀取的請求，同步迴圈不啟動；行事曆則回報「還原後暫停中」，兩邊不一致（規格 14.8 第 5 點）。 |
| DEF-14 | 需要處理中心的「重新加入行事曆」在本機答案是拒絕時不加入，項目也不消失 | 交接 P13「風險」 | 缺陷 | 小 | 項目無法以這個動作處理掉。 |
| DEF-15 | 一個行事曆檔有多個 `UID` 時，邀請解析器與資源解析器是否取同一組，沒有驗證 | 交接 P13「風險」 | 缺陷 | 小 | 未驗證的風險：卡片與行事曆中的事件可能對不上。先寫測試。 |
| DEF-16 | WebDAV 的並行限制以每個連線物件計算，不是每個帳號 | 交接 P13「風險」 | 缺陷 | 小 | 通訊錄與行事曆同時同步時，對同一台伺服器的並行數可能超過設計值，比較容易遇到 429。 |
| DEF-17 | 會議邀請（R1）：凍結成功與寫入答案是兩個交易 | 交接 P09「風險」 | 缺陷 | 小 | 兩者之間當機時回覆已經寄出，卡片卻仍顯示未回覆，使用者可能再回覆一次。「匯出保留原檔的 `METHOD`」一併評估。 |
| DEF-18 | 撰寫：回覆地址的警示在移除那位收件者之後仍然顯示 | findings「Phase 9 的未結項目」 | 缺陷 | 小 | **已查證，仍存在。** `src/MailDesk.Presentation/Compose/ComposeViewModel.cs` 的 `CheckReplyAddressAsync`（第 1102 ～ 1126 行）只在開啟時（第 429 行）設定一次，收件者改變時不重算。小，可以單獨修：收件者改變時檢查那些位址是否還在收件者中。同一筆紀錄的「公開後綴是內建的小型清單」（`src/MailDesk.Core/Reading/RegistrableDomains.cs`）符合規格 10.8 第 2 點「公開後綴是內建的清單」，不算缺陷。 |
| DEF-19 | 附件另存的間歇失敗（目的檔案出現後隨即消失） | 交接 P05「風險」；交接 P06；findings「未結項目索引」 | 缺陷 | 小～中 | **無法只讀程式碼判斷成因。** 交接建議的記錄仍然沒有加：`src/MailDesk.Desktop/Reading/WpfAttachmentFiles.cs` 第 103 ～ 106 行的 `catch` 對任何例外（含取消）都刪掉檔案，不記錄原因。加記錄：小，可以單獨修。查明成因：要在端對端重現並保留日誌（附件另存的旅程）。 |
| DEF-20 | 設定的飛出視窗開著時要求主視窗關閉，程式沒有結束 | 交接 P09「風險」；findings | 缺陷 | 小 | **無法只讀程式碼判斷。** Phase 11 之後關閉主視窗走共同的結束流程，`src/MailDesk.Desktop/MainWindow.xaml.cs` 第 349 ～ 359 行的 `OnClosed` 明確結束，可能已經緩解；但飛出視窗開著時關閉要求有沒有到達 `OnClosing`，讀程式碼看不出來。要確認：關閉「縮到系統匣」，在快速設定的飛出視窗開著時以 Alt+F4、工作列的關閉與 `WM_CLOSE` 各試一次，看程式是否結束。 |
| DEF-22 | 「顯示郵件」不會選取只在垃圾桶或垃圾郵件中的郵件，以及第一批之後才載入的郵件 | 交接 P06「風險」 | 缺陷 | 小～中 | **已查證，仍存在。** `src/MailDesk.Presentation/ActivityDetails/ActivityViewModel.cs` 第 190 行一律切到帳號的所有郵件；`src/MailDesk.Presentation/ActivityDetails/ActivityNavigation.cs` 第 39 行只選取已載入的，第 12 行的註解寫明這個限制。修正分兩段：垃圾桶與垃圾郵件改切到那個資料夾，小，可以單獨修；第一批之後的要動清單的分頁載入，小～中。 |
| DEF-23 | 撰寫助手：「重新產生」不使用當初的改寫方式；範本選單的名稱沒有跳脫底線 | findings「Phase 10 的未結項目」 | 缺陷 | 小 | **已查證，兩項都仍存在。** `src/MailDesk.Presentation/Ai/Compose/AiComposeAssistantViewModel.cs` 第 598 ～ 611 行的 `RegenerateAsync` 只還原模式與自訂動作，沒有還原改寫方式與翻譯語言（建議的 `Request` 帶有 `Style`），與它自己的註解不一致。`src/MailDesk.Desktop/Compose/ComposeView.xaml.cs` 第 587 行以範本名稱直接當選單標題，底線會被當成快速鍵（第 532 行的自訂動作有跳脫）。兩者各自都是小，可以單獨修。 |
| DEF-24 | 預設郵件程式的偵測只讀 `UserChoice\ProgId` | findings「Phase 11 的未結項目」 | 缺陷 | 小 | **已查證，仍存在。** `src/MailDesk.Desktop/Integration/DefaultMailProgram.cs` 第 31、71 行只讀 `UserChoice`。以唯讀方式查這台電腦的登錄：`mailto` 只有 `UserChoice`，沒有 `UserChoiceLatest`，所以目前不受影響。修正：小，可以單獨修（先讀 `UserChoiceLatest`）；要驗證，得有一台出現 `UserChoiceLatest` 的 Windows。 |
| DEF-25 | 只有完整原始內容、內文部分沒有下載的郵件，閱讀區沒有內文 | 交接 P03「風險」（交給 Phase 4、5） | 缺陷 | 小～中 | **已查證，仍存在。** 下載完整原始內容時只記下原始內容（`src/MailDesk.Infrastructure/Downloads/MessageContentDownloader.cs` 第 412 ～ 415 行），閱讀只讀內文部分（`src/MailDesk.Infrastructure/Storage/Reading/StorageBodySource.cs` 第 25 ～ 27 行）。例如先檢視原始郵件或匯出 EML：連線時開信會再下載一次內文；離線時，原始內容明明在本機，卻顯示需要連線。本機封存在匯入時寫入內文部分，不受影響。修正：`StorageBodySource` 在內文部分沒有內容、但有原始內容時從原始內容解析，或下載原始內容時一併寫入內文部分（一兩個檔案，沿用既有的 MIME 解析）。 |
| DEF-27 | 已載入的項目全被移除、而後面還有項目時，清單顯示「沒有郵件」 | 交接 P03「風險」（外殼不看 `HasMore`） | 缺陷 | 小 | **已查證，仍存在，但多半只是短暫閃現。** `src/MailDesk.Presentation/Mailbox/ThreadListViewModel.cs` 第 558 行起的 `UpdateEmptyState` 不看 `HasMore`，所以會顯示空狀態。清單變空時捲動範圍改變，`src/MailDesk.Desktop/Views/ListPaneView.xaml.cs` 第 215 ～ 226、240 ～ 251 行會載入下一批，空狀態通常只出現到載入完成。是否每次都會觸發載入，要實際操作確認。修正：小，可以單獨修（`HasMore` 時不顯示空狀態）。 |
| IMP-01 | 冷啟動的 p95：發行建置 3.25 秒（中位數 2.53 秒，達標）；開發建置中位數 3.29 秒、p95 3.90 秒 | VR 第 6 節；交接 P12；效能報告後續第 3 點 | 改善 | 中 | P12 的 AC「約 3 秒內可以操作」與重寫建議書「約 3 秒」：發行建置的中位數達標，p95 略超過。後續：非必要的主機服務延到第一次繪製之後（先以計時量修正後的分段）、跳躍清單延到閒置時。 |
| IMP-02 | 每次啟動顯示主視窗後，有一次 1.1 ～ 2.3 秒的第一次繪製 | VR 第 6 節 | 改善 | 中 | 量測把它記為超過 100 毫秒的停頓，但發生在「可以操作」之前，屬於冷啟動的成本，與 IMP-01 一起處理。分類的不確定見摘要。 |
| IMP-03 | 瀏覽器元件的子程序：開過 50 封之後 37 個程序、工作集 2.4 GB | VR 第 6 節；效能報告後續第 7 點 | 改善 | 中 | 郵件框架保留獨立程序是既定的設計；離開的討論串的程序要更早釋放，降低記憶體尖峰。 |
| IMP-04 | 長時間執行的控制代碼 +47、私有記憶體 +30 MB | VR 第 6 節 | 改善 | 小 | 受管理堆積沒有增加，判斷是原生端的快取；以更長的執行確認。 |
| IMP-05 | 設計系統的清單樣式在分組時關閉 `CanContentScroll` | 效能報告後續第 8 點 | 改善 | 小 | `src/MailDesk.DesignSystem/Styles/Lists.xaml` 第 172 ～ 174 行仍在。郵件清單另外處理過；其他分組的清單沒有虛擬化。 |
| IMP-06 | 大量資料的效能：內文檔案逐一清空到磁碟、快取回收與預抓的查詢沒有索引、大型 Gmail 的存在核對、UID 稀疏的回補、極大的討論串、搜尋涵蓋範圍 | 交接 P03、P04、P08「風險」 | 改善 | 中～大 | 交接都寫「量測後再做」。量到的數字：十萬封的內文檔案清空到磁碟約 272 秒；涵蓋範圍在十萬封時 0.3 ～ 0.5 秒送達。極大的討論串每個交易都整串重讀。資料庫體積十萬封約 318 MB（不含全文索引），要先量各資料表與索引。`src/MailDesk.Infrastructure/Storage/Migrations/` 中相關的索引只有 `message_by_thread`。 |
| IMP-07 | 無障礙：沒有納入自動化稽核的畫面 | 交接 P12「風險」與「後續」；VR 第 7、11 節 | 改善 | 中 | 移動與標籤選擇器、資料夾名稱等小對話框、詢問信箱、待寄匣、信內尋找列、每日簡報、AI 提案、信箱存取視窗、附件預覽、原始郵件、帳號精靈的 OAuth 步驟。`tests/MailDesk.WebView.Tests` 中 `AutomationAudit.Inspect` 的標籤都沒有這些（聯絡人與行事曆已納入，見 DONE-05）。P12-02 的 AC「自訂控制項都有自動化對等項」要求全部，但這是驗證缺口，不代表已知違規；`docs/SPEC.md` 沒有逐畫面的無障礙條文。 |
| IMP-08 | 行事曆格線與議程中的事件文字不再是自動化樹中的文字項目 | 交接 P14 草稿「風險」（檢視） | 改善 | 小 | 按鈕的名稱已含全部內容。 |
| IMP-09 | Ctrl+P 改為只在清單與閱讀區作用 | 交接 P11「Main 的決定」第 2 點與「後續」；交接 P12「後續」 | 改善 | 小 | 規格 13.10 第 1 點已寫明是視窗作用域（焦點在撰寫區或搜尋框時也列印目前的討論串），現況合規。 |
| IMP-10 | 重建全文索引改為先標舊再逐批補上，期間搜尋列顯示「索引更新中」 | 交接 P11、P12「後續」 | 改善 | 中 | 規格 14.6 第 3 點已依實作改寫：重建期間結果只含已重寫的郵件，進度只在「資料與維護」顯示。9.7 第 3 點的「索引更新中」只針對索引版本的補上。 |
| IMP-11 | `SnoozeReplyRecorder` 以預設值整段覆寫 `snooze` 區段 | 交接 P11「風險」與「後續」 | 改善 | 小 | `src/MailDesk.Infrastructure/Snooze/SnoozeReplyRecorder.cs` 第 67 行。`SnoozePreferences`（`src/MailDesk.Core/Snooze/SnoozeTimes.cs`）目前只有 `WakeOnReply` 一個欄位，現在無害；之後加欄位時會清掉其他值。 |
| IMP-12 | 獨立閱讀視窗的快捷鍵只路由尋找與 Ctrl+P | 交接 P05「風險」 | 改善 | 小 | `src/MailDesk.Desktop/Reading/StandaloneReaderWindow.xaml.cs` 的 `HandleFindKey`；以 Esc 或 Ctrl+W 關閉、回覆與封存等快捷鍵都不作用。規格 5.15 沒有要求。 |
| IMP-13 | 聯絡人：表單中按 Esc 不取消；導覽軌沒有標示目前的工作區；「前往聯絡人」沒有快捷鍵；狀態列在聯絡人模式仍顯示郵件數量 | findings「Phase 9 的未結項目」；交接 P13「風險」 | 改善 | 小 | **已查證，四項都仍存在。** 規格 16.14 沒有寫這些行為（行事曆編輯器的 Esc 有規格，18.15 第 5 點）。<br>① Esc：`src/MailDesk.Desktop/Contacts/` 沒有 Esc 的處理。<br>② 導覽軌：`src/MailDesk.Desktop/MainWindow.xaml` 第 132 ～ 167 行的工作區按鈕沒有選取狀態，code-behind 也沒有設定。<br>③ 快捷鍵：`src/MailDesk.Presentation/Commands/ShortcutTemplates.cs` 只有「前往行事曆」綁 Ctrl+2（第 68 行），`nav.goToContacts` 在兩個範本都沒有綁定。<br>④ 狀態列：`src/MailDesk.Desktop/Shell/ShellContext.cs` 第 613 ～ 615 行的 `UpdateStatusCounts` 不看清單是否被取代，在聯絡人、行事曆、待寄匣中顯示郵件清單的數量。<br>各自都是小，可以單獨修；快捷鍵要先查範本中的衝突。 |
| IMP-14 | 行事曆詳情的查詢移到 Core 與 Infrastructure | 交接 P13「後續」 | 改善 | 小～中 | 仍在 `src/MailDesk.Desktop/Calendar/CalendarEventDetailsSource.cs`（桌面端以原文解析）。 |
| IMP-15 | 電話連結的處理 | 交接 P13「後續」 | 改善 | 小 | 規格沒有要求；5.7 第 5 點在郵件中移除 `tel:` 連結。 |
| IMP-16 | Phase 14 的重構：`CalendarOccurrence` 帶上我的角色；來賓欄位與 `RecipientFieldsView` 共用按鍵與輸入法的轉接；欄位比較移到 Core；提醒的重新計算只讀一次原文 | 交接 P14 草稿「後續」與「風險」（提醒） | 改善 | 小～中 | 可維護性與效率。 |
| IMP-17 | 來賓欄位沒有應用程式內的剪貼簿格式、右鍵選單與拖曳 | 交接 P14 草稿「風險」（編輯器） | 改善 | 小 | 與收件者欄位不一致。 |
| IMP-18 | 月檢視選取的一行事件，外框加粗後裁掉約 2 px | 交接 P14 草稿「風險」（檢視） | 改善 | 小 | 外觀。 |
| IMP-19 | Ical.Net 解析失敗的例外一律視為無法解讀 | 交接 P14 草稿「風險」（引擎） | 改善 | 小 | 可能掩蓋引擎本身的錯誤；記錄時應區分兩者。 |
| IMP-20 | 行事曆收信觸發的頻率限制只存在記憶體 | 交接 P13「風險」 | 改善 | 小 | 重新啟動後歸零，影響小。 |
| IMP-21 | 測試的缺口：備份與還原（J08）、移除正開著視窗的帳號、`CalendarMailArrivals` 與「從行事曆移除」的真實路徑、沒有帳號時以 `--compose` 啟動、Phase 9 各功能的端對端 | 交接 P09、P11、P12、P13；progress 的 P14-07；findings「Phase 11 的未結項目」 | 改善 | 中 | J08 與移除帳號沒有例行的端對端類別，`tests/MailDesk.E2E.Tests` 中只有明確執行的 `KeyboardJourneyTests`。`CalendarMailArrivals` 沒有以真正的同步來源端對端驗證。「從行事曆移除」的整合測試用替身。沒有帳號時以 `--compose` 啟動沒有端對端。Phase 9 的稍後處理、提醒、聯絡人與邀請只有 ViewModel、服務與整合測試（交接寫「依風險補端對端」）。 |
| IMP-22 | 偶發的測試失敗 | 交接 P02、P11、P13 | 改善 | 小 | `StandaloneReaderPolicyTests` 收到閱讀頁的 `favicon.ico`（建議排除閱讀頁自己網域的這個請求）；DesignSystem 的 `ToastTests`、`DialogHostTests` 的焦點返回；`WebRegionCoverTests`；計時測試在負載下失敗。 |
| IMP-23 | 測試基礎設施 | 交接 P01、P13；findings | 改善 | 小 | `DOCKER_HOST` 的繞過有兩份（`DovecotServer`、`RadicaleServer`）；端對端的 UI Automation 查詢每次列舉整個桌面；沒有 Desktop 的測試專案；未處理的例外沒有常駐的自動化測試。 |
| IMP-24 | 註解引用規格條次或編號 | 交接 P06「風險」（既有的註解違規） | 改善 | 小 | 違反專案規範。以 grep 找到仍在：`src/MailDesk.Presentation/Reading/ReadingViewModel.cs`（第 1002、1031、1050 行）、`src/MailDesk.Infrastructure/Storage/Operations/OperationLog.cs`（第 596、609 行）、`src/MailDesk.DesignSystem/Mail/MailRow.cs`（第 311 行「依規格」）；測試 `tests/MailDesk.Infrastructure.Tests/Storage/Mail/MailOracle.cs`、`Storage/Crash/StorageCrashTests.cs`、`Storage/Operations/OperationTransitionTests.cs`、`tests/MailDesk.Integration.Tests/Sync/SyncHarness.cs`。 |
| IMP-25 | 安全強化 | 交接 P12「風險」與「後續」；交接 P10 | 改善 | 中～大 | 還原核對列出備份帶來的 AI 端點與是否已同意外傳；MCP 標準輸入輸出模式改用有存取控制的具名管道（設計變更）；複製的權杖會留在剪貼簿歷程。規格 14.8 沒有要求列出 AI 端點，而且還原後 AI 金鑰要重新輸入。VR 第 8 節記為剩餘風險。 |
| IMP-26 | 在地化的細節：Infrastructure 的資源入口不支援假語系；格式文化移到 `Program.UseInterfaceCulture`；`App` 建立之前的啟動訊息使用 Windows 的地區格式 | 交接 P12「風險」與「後續」 | 改善 | 小 | 介面文字已都經過資源檔（VR 第 7 節）。 |
| IMP-27 | 診斷與需要處理中心的細節：「上次完整同步」只涵蓋這次執行；第三方元件的偵錯輸出沒有逐一驗證遮罩；提醒的項目沒有主旨；智慧整理只計 `Failed`；略過鍵由來源下次讀取時才清除 | 交接 P11「風險」 | 改善 | 小 | |
| IMP-28 | AI 的已知限制 | 交接 P10「風險」；findings「Phase 10 的未結項目」 | 改善 | 中 | 撰寫助手每次改參數就重讀選取（編輯器只記 32 個範圍）；詢問信箱的 token 上限累計每一輪；存取政策的限制（排除上層不連帶子資料夾、搬移與標籤的目的地不檢查排除、反射與 `dynamic` 的旁路）；撰寫面板沒有模型的選擇。 |
| IMP-29 | 規則與操作介面的細節：拖曳排序沒有插入位置的指示線；帳號節點的右鍵選單沒有「管理規則」；重跑只在管理視窗開著時進行；活動明細的錯誤說不出是來源、目的地還是標籤；刪除資料夾只有朗讀、沒有畫面上的進度；全部標為已讀與未讀篩選 | findings「Phase 9 的未結項目」；交接 P06「風險」 | 改善 | 小 | **已查證，六項都仍存在。**<br>① 指示線：`src/MailDesk.DesignSystem/Controls/ReorderList.cs` 沒有插入位置的指示。<br>② 右鍵選單：`src/MailDesk.Presentation/Folders/FolderContextMenus.cs` 沒有 `rules.manage`。<br>③ 重跑：`src/MailDesk.Presentation/Rules/RuleRerunViewModel.cs` 第 35 ～ 36 行綁管理視窗的生命週期。<br>④ 錯誤說明：`src/MailDesk.Presentation/ActivityDetails/ActivityStrings.resx` 第 186 行只有一種「資料夾在伺服器上已經不存在」。<br>⑤ 刪除資料夾：`src/MailDesk.Presentation/Folders/FolderCommandBindings.cs` 第 204 行只朗讀，沒有畫面上的進度。<br>⑥ 全部標為已讀：走資料夾命令（`FolderCommandKind.MarkAllRead`），`src/MailDesk.Presentation/Operations/MailCommandBindings.cs` 的 `OnCompleted` 只保留單次的標為已讀。<br>①、②、⑤ 小，可以單獨修；④ 要讓操作的失敗帶出是哪一個資料夾，會動到操作日誌的失敗原因（共用契約），小～中；③、⑥ 是設計取捨，規格沒有要求。 |
| IMP-30 | 回覆地址（可註冊網域）與可疑寄件者（子網域）兩種網域比較不一致 | 交接 P09「風險」；findings | 改善 | 小 | 規格 10.8 第 2 點與 5.11 第 1 點各自定義，現況合規；要統一就要改規格。 |
| IMP-31 | 外觀的細節：閱讀頁捲軸與 WPF 的細捲軸不同；長清單的捲軸拇指縮到約 8 DIP；圖示按鈕樣式在兩處重複定義；垃圾桶的未讀計數；只寄給密件副本的郵件顯示「(No recipients)」；開啟已儲存的搜尋時，資料夾窗格同時標示範圍的檢視與那個搜尋 | 交接 P02、P05、P08「風險」；findings「Phase 8 的截圖審查」 | 改善 | 小 | **已查證，都仍存在。**<br>① 閱讀頁捲軸：`src/web/src/reader/reader.css` 只設定 `scrollbar-gutter`（第 17 行），仍是瀏覽器的捲軸。<br>② 捲軸拇指：`src/MailDesk.DesignSystem/Styles/ScrollBars.xaml` 沒有最小長度。<br>③ 重複的樣式：`Md.Mail.IconButton`（`src/MailDesk.DesignSystem/Mail/Shared.xaml` 第 12 行）與 `Md.Button.Icon`（`Styles/Buttons.xaml` 第 200 行）仍是兩份。<br>④ 垃圾桶的未讀計數、「(No recipients)」、資料夾窗格同時標示範圍與搜尋：交接寫為依現行規則或既有設計。<br>① ～ ③ 各自小，可以單獨修；④ 要先決定設計。 |
| IMP-32 | 待寄匣：窄視窗的版面；捨棄沒有復原 | 交接 P07「風險」 | 改善 | 小 | 規格 8.9 沒有要求捨棄可以復原。 |
| IMP-33 | 啟動時還原上次的檢視 | 交接 P05「風險」 | 改善 | 小 | 規格沒有要求，現況一律從統一收件匣開始。 |
| IMP-34 | 未回覆提醒：撰寫時的選擇不隨草稿保存；新信要等寄件副本同步下來才建立提醒 | 交接 P09「風險」 | 改善 | 小 | 規格 10.5 第 1 點已記載為現行行為。 |
| IMP-35 | 主視窗的列印主機保留上一份文件到下一次列印；清除快取之後，同步的預抓可能在背景重新下載近期的內文 | 交接 P11「風險」 | 改善 | 小 | 記憶體與流量。 |
| IMP-36 | 冗餘與剩餘風險：`ServerQuirks.UnreliableCopyUid` 沒有被讀取；`velopack.log` 不受 `--profile` 隔離；郵件框架在不支援 `frame-sizing` 的瀏覽器的退路 | 交接 P05、P12「風險」 | 改善 | 小 | 第一項依規範只提出、不刪除。第二項 VR 第 8 節記為剩餘風險（只有初始化訊息）。第三項在執行環境的最低版本提高時移除。 |
| IMP-37 | 文件的定稿與同步 | 交接 P14 草稿；在場清單；findings「使用者在場的實測（12-07 午後）」 | 改善 | 小 | Phase 14 交接的結論、驗收與在場清單要定稿。在場清單要補上 Phase 14 的項目與第四節。U02 已由使用者手動確認，但 VR 第 4、10（F10）、11 節、`docs/FEATURE_MATRIX.md` 的 F10 與在場清單第二節第 5 項仍列為待在場。交接 P14 草稿的「風險」沒有列入 GAP-12 與 DEF-04 的限制。`docs/FEATURE_MATRIX.md` 的 X02 仍寫「檢視切換的停頓未達標」，與 DONE-01 矛盾。 |
| IMP-38 | 台灣繁體顯示的政策延伸到 Phase 10 之後新的顯示位置 | 交接 P08「後續」 | 改善 | 小～中 | 規格 12.4 只列郵件的位置：清單、閱讀區、搜尋摘要、新郵件通知；名稱與位址明確不轉換。AI 的摘要與每日簡報、行事曆的事件標題與提醒通知是否沿用同一個政策，規格沒有寫。**已查證，沒有沿用：** `IDisplayConversion` 只用在清單、閱讀區、獨立閱讀視窗、新郵件通知、本機封存與郵件檔、帳號設定；`src/MailDesk.Presentation/Calendar/`、`Contacts/`、`Ai/` 都沒有使用。要先決定政策（例如事件標題與提醒通知是否轉換），之後涉及多個檢視，小～中。 |
| IMP-39 | 角色名稱有兩份資源 | 交接 P05「風險」（P05-07 未完成） | 改善 | 小 | **已查證，仍存在。** 角色名稱同時在 `src/MailDesk.Infrastructure/Storage/Reading/LocationStrings.resx`（例如第 21 行的 `Sent`）與 `src/MailDesk.Presentation/Folders/FolderManagementStrings.resx`（`Role.*`，例如第 201 行）。小，可以單獨修，但兩個專案的資源檔都要動。同一筆紀錄的「帳號層級的內文結果接上狀態投影」查證後是規格缺口，移到 GAP-18。 |
| IMP-40 | 篩選列的方向鍵、拖放停留時自動展開的計時沒有驗證 | 交接 P02「風險」 | 改善 | 小 | **已查證，仍沒有測試。** 拖放停留時自動展開由 `src/MailDesk.DesignSystem/Mail/NavItem.cs` 實作（第 73 行，1 秒）；篩選列 `FilterBar`（`Mail/FilterChip.cs`）的方向鍵依賴樣式的鍵盤導覽。`tests/` 中沒有這兩者的行為測試，只有外觀與計數的測試（`MailDesk.DesignSystem.Tests/Mail/AttachmentAndCountTests.cs`）。行為要以 DesignSystem 或 WebView 的測試，或在前景實際操作確認。補測試：小，可以單獨修。 |
| IMP-41 | 行事曆提醒不處理 `ACKNOWLEDGED` | 交接 P14 草稿「風險」（提醒） | 改善 | 小 | 其他裝置已關閉的提醒，MailDesk 仍會通知。規格 18.13 沒有要求。 |
| IMP-42 | 清單的參與者只把帳號的位址顯示為「我」，寄件身分的位址不算 | 第二輪查證時發現（原 DEF-26 的殘留） | 改善 | 小 | `src/MailDesk.Presentation/Mailbox/ThreadRowText.cs` 第 44 ～ 46 行的 `OwnAddresses` 只回傳帳號的位址，註解仍寫「本階段還沒有寄件身分」（已過時）。儲存端的寄件者與收件者彙總已包含身分（見 DONE-20），這裡只影響「我」的顯示。小，可以單獨修。 |
| IMP-43 | 在待寄匣中按作用在討論串的快捷鍵，出現「不可用」（原 DEF-21） | 交接 P07「風險」 | 改善 | 小 | **已查證，屬預期行為，改列改善。** 待寄匣取代清單時，討論串命令沒有作用對象：`src/MailDesk.Presentation/Workspace/WorkspaceContext.cs` 第 214 行的 `IsListOrReadingContent` 排除被取代的清單。`src/MailDesk.Presentation/Commands/CommandDispatcher.cs` 第 58 ～ 64 行因此回報「請先選取討論串」之類的原因。沒有作用對象的視窗命令（新郵件、同步等）不受待寄匣影響，程式中沒有待寄匣的特例。原紀錄沒有寫是哪些按鍵，要在待寄匣中實際按一次才能確認沒有別的情況。改善：在待寄匣中改說明「待寄匣中不能使用」，或把待寄的動作接上同一組快捷鍵；前者小，可以單獨修（`src/MailDesk.Desktop/Shell/ShellCommandContext.cs` 加一個原因與字串）。 |
| ENV-01 | 安裝程式的安裝、升級與解除安裝；在安裝過的建置以含空白的 `--profile` 執行「下載並重新啟動」 | 交接 P12；VR 第 9、11 節；在場清單第二節第 1 項 | 需要使用者或環境 | 中 | 規格 15.3、15.4；P12-04 的 AC「安裝、升級、解除安裝都實際執行過」只完成可攜版的部分。會在電腦上建立開始功能表與解除安裝的項目。 |
| ENV-02 | 乾淨的 Windows 環境：安裝、首次啟動、新增帳號、收寄信與升級 | 交接 P12；VR 第 9、11 節；在場清單第二節第 7 項 | 需要使用者或環境 | 中 | P12-07 的 AC（U05）；環境由使用者決定（Windows 沙箱或虛擬機）。重新開機後的第一次啟動時間（Phase 1 只量了已載入過的啟動）一併在這裡量。 |
| ENV-03 | 明確執行的前景測試 | 在場清單第二節第 2 項；交接 P13、P14 草稿 | 需要使用者或環境 | 中 | J01 ～ J08（`KeyboardJourneyTests`）、J03 的鍵盤路徑、`ShellKeyboardTests`、`OperationKeyboardTests`、`OperationMouseTests`、`DraftCardJourneyTests`、`FolderManagementJourneyTests` 的 2 個、C03、Ctrl+,、`PrintHostTests`、`ContactsJourneyTests` 的 F6、`CalendarJourneyTests` 的純鍵盤，以及 Phase 14 需要前景的拖曳與鍵盤（定稿時補上）。另有關閉獨立閱讀視窗後焦點回到清單（`StandaloneReaderTests`，交接 P05）。規格 2.5 第 3 點只有這些旅程涵蓋。 |
| ENV-04 | 真實 Gmail 的寫入 | 交接 P06、P11、P12；在場清單第二節第 3 項 | 需要使用者或環境 | 中 | 通知的「標為已讀」「封存」與復原；還原設定檔的重新登入與恢復核對；本機封存上傳到測試標籤；封存、垃圾桶、移動、永久刪除；標籤的建立、更名、刪除；草稿衝突（M15）；附件的實際下載；觀察伺服器上消失的郵件被孤兒清除的時機（交接 P06）。 |
| ENV-05 | Google 通訊錄與行事曆的真實帳號；Phase 14 的行事曆編輯與邀請收送 | 交接 P13；交接 P14 草稿；在場清單第二節第 3 項 | 需要使用者或環境 | 中 | 需要使用者同意額外的授權範圍；伺服器是否代寄邀請（能力描述）沒有以真實帳號驗證。 |
| ENV-06 | Windows 整合與系統通知的實機走查 | 交接 P11 ～ P14；在場清單第二節第 4、8 項 | 需要使用者或環境 | 小～中 | 系統匣與徽章、關閉時縮到系統匣、第二次啟動、`mailto:` 與預設郵件程式（`DefaultMailProgramSystemTests`）、開機啟動、新郵件通知（`NotificationSystemTests`）、行事曆提醒的通知與稍後提醒、勿擾、改變時區與睡眠之後的重新計算；顯示器拓撲改變、睡眠喚醒、鎖定解鎖後的畫面（交接 P01）。 |
| ENV-07 | 畫面與輸入的在場確認 | 交接 P07、P08、P11 ～ P13；在場清單第二節第 5 項 | 需要使用者或環境 | 中 | U03 在 100% ～ 200% 縮放下的版面；日期選擇器的語言；在設定的飛出視窗中以中文輸入法輸入保護詞；截圖審查（設定中心各頁、需要處理中心、診斷、儲存空間、備份與還原、附件預覽、列印結果、多視窗、邀請卡片在三種主題、帳號設定的通訊錄與行事曆區段、行事曆的端對端截圖）；螢幕開著時重跑 WebRegion 的 11 個像素測試；沒有在真實視窗操作過的功能（診斷匯出、清除與重建的取消、移除帳號、還原核對、需要處理中心的略過）。 |
| ENV-08 | 混合 DPI 的兩台螢幕 | 交接 P01、P11；VR 第 4 節 U03 | 需要使用者或環境 | 小 | 規格 13.9 第 4 點的換算是假設（這台電腦只有一台螢幕）。 |
| ENV-09 | Microsoft 帳號：郵件與通訊錄 | 交接 P04、P13；VR 第 4 節 M14 | 需要使用者或環境 | 中 | 租用戶阻擋。Graph 的 `contacts/delta`、`If-Match` 與欄位上限的行為來自文件以外的資料。F02 標為待環境。 |
| ENV-10 | Claude（Anthropic）的真實端點 | 交接 P10；VR 第 4 節 A01 ～ A08 | 需要使用者或環境 | 小 | 有金鑰時比照 `LocalModelSmokeTests` 加一個煙霧測試（F27）。 |
| ENV-11 | iCloud、Fastmail、Yahoo 的 CardDAV 與 CalDAV，以及其他 IMAP 供應者的實帳 | 交接 P04、P13 | 需要使用者或環境 | 中 | 沒有測試帳號。 |
| ENV-12 | 對外的 DNS 查詢 | 交接 P13 在場清單第 6 項 | 需要使用者或環境 | 小 | `WindowsDnsServiceLookup` 對真實的 SRV 與 TXT 紀錄。 |
| ENV-13 | 真實的螢幕助讀程式；系統層級的即時切換（對比主題、淺深色、強調色、動畫）；中文顯示語言的電腦上的參數錯誤視窗 | 交接 P01、P02「風險」 | 需要使用者或環境 | 小 | 自動化只驗證了 UI Automation 的名稱與注入的來源。另外只驗證了一個 WebView2 執行階段版本（158），對應的測試把目前的行為固定下來，版本改變時會失敗。 |
| ENV-14 | 真實伺服器的特例 | 交接 P04、P06「風險」 | 需要使用者或環境 | 小 | `[ALERT]`、需要應用程式密碼、連線數上限的錯誤文字；使用者標籤是否推進 MODSEQ；SERVERBUG 與 OVERQUOTA。測試伺服器無法產生這些情況。 |
| ENV-15 | OAuth：郵件的重新授權一併要求已授予的範圍 | 交接 P13「後續」 | 需要使用者或環境 | 小 | 規格 4.5 第 6 點寫明「待以真實帳號驗證之後再改」。 |
| ENV-16 | 待使用者決定的問題 | 交接 P12「待使用者決定的問題」；交接 P03、P04、P11；在場清單第一節 | 需要使用者或環境 | 小 | 安裝程式在哪裡驗證；`1.0.0-rc.1` 何時改為 `1.0.0`、更新來源放在哪裡；驗證資料夾中含權杖與郵件的副本是否刪除；已整合的舊 Subagent worktree 是否移除（`.claude/worktrees/` 仍在，部分是 locked）。 |
| ENV-17 | Phase 11「Main 的決定」八點請使用者過目 | 交接 P11「與原計畫不同之處」 | 需要使用者或環境 | 小 | 交接寫明要在 Phase 結束時一併提出，在場清單目前沒有列入。八點的內容、出處與規格的現況在第 5 節，可以直接放進給使用者的清單。 |
| ENV-18 | 程式碼簽章；發行前查核 OpenCC 原生程式庫的上游安全公告 | 交接 P12「後續」；VR 第 8 節 | 需要使用者或環境 | 小 | 簽章需要憑證（規格 15.7 列為範圍外），沒有簽章時 SmartScreen 會警告。 |
| CAN-01 | C01 Microsoft Graph 郵件配接器 | `docs/FEATURE_MATRIX.md` 第 2 節；規格 4.20 | 候選功能 | 大 | 只有在要使用的 Microsoft 帳號不允許 IMAP／SMTP 時才納入；依 ENV-09 的結果評估。 |
| CAN-02 | C02 代理撰寫的自訂檢視 | 功能矩陣第 2 節；規格 11.19 | 候選功能 | 大 | Legacy 的實驗性功能，安全面積大。 |
| CAN-03 | C03 內建模型的下載與推論（含全信箱的向量索引） | 功能矩陣第 2 節；規格 11.19 | 候選功能 | 大 | |
| CAN-04 | C04 稍後處理同步到伺服器 | 功能矩陣第 2 節；規格 10.12 | 候選功能 | 中～大 | 要處理應用程式沒有執行時的喚回。 |
| CAN-05 | C05 關閉討論串檢視（逐封清單） | 功能矩陣第 2 節 | 候選功能 | 大 | 需要另一套清單讀取模型與動作目標的規則。 |
| CAN-06 | C06 應用層加密、S/MIME、OpenPGP | 功能矩陣第 2 節；規格 8.15 | 候選功能 | 大 | 要連同資料庫、內容檔案、索引、備份與金鑰復原一起設計。 |
| CAN-07 | C07 ARM64 與 Windows 10 驗收 | 功能矩陣第 2 節；規格 12.12、15.7 | 候選功能 | 中 | 需要對應的環境。 |
| CAN-08 | C08 以 DNS 與 Autoconfig 偵測伺服器 | 功能矩陣第 2 節；規格 4.2 第 4 點、4.20 | 候選功能 | 中 | Phase 13 已有 `WindowsDnsServiceLookup`（SRV、TXT），可以降低 SRV 部分的成本；MX 與 Autoconfig 的對外請求仍要設計。 |
| CAN-09 | C09 Windows 帳戶管理員的單一登入與 Microsoft 共用信箱 | 功能矩陣第 2 節；規格 4.20 | 候選功能 | 大 | 需要 MSAL 與另一套使用者名稱與權杖的對應。 |
| CAN-10 | C10 Microsoft 行事曆 | 功能矩陣第 2 節；規格 17.14、18.19 | 候選功能 | 大 | 要有可用的 Microsoft 帳號才評估。 |
| CAN-11 | 依 SPF、DKIM、DMARC 判斷寄件者的真實性 | 規格 5.21 | 候選功能 | 中 | 規格列為候選，功能矩陣沒有編號。 |
| DONE-01 | 行事曆檢視切換的停頓（Phase 13 未達標） | 交接 P13「風險」與「待使用者決定的問題」第 1 題 | 已完成 | — | P14-01a：週切換最長約 51 毫秒、檢視互換約 68 毫秒、月切換約 86 毫秒（規格 17.10 第 8 點）。證據：`CalendarStallMeasurements`、`CalendarReuseTests`；`CHANGELOG.md` 未發行段。 |
| DONE-02 | 取消的邀請（`CANCEL`）的處理 | 交接 P13「後續」 | 已完成 | — | P14-05 續做的 `ICalendarCancellations`（`5411bcad`）；規格 18.14 第 8 點。 |
| DONE-03 | 行事曆編輯（X03） | 交接 P13「後續」 | 已完成 | — | 功能矩陣 X03；接縫測試 `CalendarEditingSeamTests`。真實帳號與前景的部分見 ENV-03、ENV-05。 |
| DONE-04 | 一小時事件的第三行被裁切、月檢視的事件不顯示開始時間 | 交接 P13「風險」（小瑕疵） | 已完成 | — | P14-01a；`CHANGELOG.md` 未發行段「一小時事件不再露出半行文字」「月檢視的計時事件以開始時刻開頭」。 |
| DONE-05 | 聯絡人與行事曆納入無障礙稽核 | 交接 P12「風險」（未稽核的「聯絡人」） | 已完成 | — | `tests/MailDesk.WebView.Tests/Accessibility/ContactsAuditTests.cs`；行事曆在 `Calendar/CalendarDragViewTests`、`CalendarEditorPaneViewTests`、`Editing/CalendarProposalViewTests` 等的 `AutomationAudit.Inspect`。 |
| DONE-06 | 五個已知的無障礙缺口（命令選擇區項目的名稱與叫用、收件者欄位的文字輸入、標題列按鈕的名稱、閱讀助手的區塊、設定中心深連結只捲動不選取） | 交接 P09、P10、P11 | 已完成 | — | VR 第 7 節；`ScreenAuditTests.The_command_palette_names_each_command_for_assistive_technology`、`SettingsCenterDeepLinkTests`。 |
| DONE-07 | 閱讀區逐封命令的作用對象與卡片上的逐封動作 | 交接 P06「風險」 | 已完成 | — | 閱讀頁回報有焦點的卡片（`src/web/src/reader/thread-view.ts` 的 `reportFocus`、`cardFocused`），列印以 `FocusedMessage` 為對象；卡片有選單（規格 13.10 第 1 點）。 |
| DONE-08 | 以帳號識別碼保存的 AI 設定在帳號移除或資料庫重建後沿用 | 交接 P10「風險」 | 已完成 | — | 規格 14.6 第 4、5 點；`src/MailDesk.Infrastructure/Maintenance/AccountSettingsCleanup.cs`（含啟動時的清理）；測試見規格 14.11。 |
| DONE-09 | MCP 在框架相依時需要 ASP.NET Core 執行階段 | 交接 P10「風險」 | 已完成 | — | 自足式發行（ADR-0022、VR 第 9 節）。 |
| DONE-10 | 程式寫入、未經編輯器保存的草稿直接寄出時可能讀到空的內文 | 交接 P10「風險」；findings「Phase 10 的未結項目」 | 已完成 | — | 以 `SaveWhenLoaded` 緩解：`src/MailDesk.Presentation/Ai/Proposals/AiProposalExecutor.cs`、`src/MailDesk.Desktop/Reading/MailtoComposer.cs`。 |
| DONE-11 | U02 真實的注音、倉頡輸入與 Excel 貼上 | 交接 P01、P07 | 已完成 | — | findings「使用者在場的實測（12-07 午後）」的手動實測；文件尚未同步，見 IMP-37。 |
| DONE-12 | Phase 1 待決的設計：全文索引識別碼與收信時間的排序、郵件框架的程序配置、網頁與 WPF 的色彩管理 | 交接 P01「風險」 | 已完成 | — | Phase 3 的資料模型；`docs/notes/reader-process-model.md`；`ColorManagementTests`。 |
| DONE-13 | 全文索引的轉換規則版本與重建 | 交接 P03「風險」 | 已完成 | — | 規格 9.5 第 3 點；`src/MailDesk.Infrastructure/Storage/Search/SearchIndex.cs`、`SearchVariantBackfill.cs`。 |
| DONE-14 | Gmail 的「重要郵件」 | 交接 P04、P05 | 已完成 | — | 規格 5.19 第 3 點決定不顯示。 |
| DONE-15 | 效能後續計畫第 1、2 點：無負載重跑、發行預設預先編譯（瀏覽器層的開信時間除外） | 效能報告「後續計畫」 | 已完成 | — | VR 第 6 節（2026-12-08 16:5x ～ 17:49）；`docs/OPERATIONS.md` 的發行預設 ReadyToRun。第 2 點中「`OpenTimeTests` 一起重跑」沒有做，見 GAP-17。 |
| DONE-16 | 沒有被任何帳號參照的機密檔案不會被清理 | 交接 P03「風險」 | 已完成 | — | 交接 P04「風險」記載帳號移除流程依 DPAPI 機密儲存的檔名列舉清理；有其他機密儲存時要在 `ISecretStore` 加入列舉。 |
| DONE-17 | 同步交易的時間（含全文索引時每 50 封 80 ～ 165 毫秒）與批次大小 | 交接 P03「風險」 | 已完成 | — | 規格 3.11 第 3 點依實測定為「同步與背景請求一次處理的郵件以約 50 封為度」。 |
| DONE-18 | 捲動的流暢度沒有量測 | 交接 P01「風險」 | 已完成 | — | VR 第 6 節：清單捲動、搜尋框連續輸入、AI 串流都是 0 次停頓；`ShellScrollPerformanceTests`。 |
| DONE-19 | 經由系統剪貼簿的貼上、拖放、外部連結交給系統瀏覽器沒有驗證 | 交接 P01「風險」 | 已完成 | — | 功能矩陣 F12 完成（Phase 5、7）；外部連結經規格 5.10 的連結確認；剪貼簿的 HTML 依 7.5 第 3 點消毒。 |
| DONE-20 | 寄件身分改變後，討論串的寄件者與收件者沒有重算的路徑（原 DEF-26） | 交接 P03「風險」（交給 Phase 7） | 已完成 | — | **第二輪查證已修好。** `src/MailDesk.Infrastructure/Storage/Identities/IdentityStore.cs` 第 84、121、152 行在身分新增、修改、刪除時呼叫 `RecomputeAccountThreads`；`src/MailDesk.Infrastructure/Storage/Mail/MailStore.Recompute.cs` 第 39 ～ 40 行「帳號本身的位址」包含所有身分。測試：`tests/MailDesk.Infrastructure.Tests/Storage/Identities/IdentityManagerTests.cs` 的 `Adding_an_alias_recomputes_the_senders_and_recipients_of_the_account_threads`（第 147 行）。殘留的顯示問題見 IMP-42。 |

## 3. 第二輪查證的結論

第一輪標為「未查證」的 17 項，對照 `39e86195` 的程式碼與測試。只讀程式碼、Grep 與 CodeGraph，沒有建置或執行測試；另外以唯讀方式查了這台電腦的登錄（DEF-24）。

| 項目 | 結論 | 修正的規模 |
|------|------|------------|
| DEF-08 名稱推測先佔走寄件備份的角色 | 仍存在 | 小～中；要讓已佔走的角色讓位就會動共用的儲存規則 |
| DEF-18 回覆地址的警示不隨收件者更新 | 仍存在；公開後綴的內建清單符合規格 | 小，可以單獨修 |
| DEF-19 附件另存的間歇失敗 | 無法只讀判斷成因；建議的記錄仍未加 | 加記錄：小，可以單獨修；成因要在端對端重現 |
| DEF-20 飛出視窗開著時程式不結束 | 無法只讀判斷；結束流程已改為明確結束，可能已緩解 | 要在快速設定的飛出視窗開著時實測關閉 |
| DEF-21 待寄匣中的「不可用」 | 預期行為（討論串命令沒有作用對象），改列 IMP-43 | 改說明文字：小，可以單獨修 |
| DEF-22 「顯示郵件」選不到垃圾桶與第一批之後的 | 仍存在 | 垃圾桶與垃圾郵件：小，可以單獨修；第一批之後：小～中 |
| DEF-23 重新產生不用當初的改寫方式；範本名稱的底線 | 兩項都仍存在 | 各自小，可以單獨修 |
| DEF-24 預設郵件程式只讀 `UserChoice` | 仍存在；這台電腦目前不受影響 | 小，可以單獨修；驗證要另一個 Windows 版本 |
| DEF-25 只有原始內容時閱讀區沒有內文 | 仍存在（離線時才看得出來） | 小～中 |
| DEF-26 寄件身分改變後不重算討論串 | **已修好**，移到 DONE-20；殘留的顯示問題列為 IMP-42 | — |
| DEF-27 清單變空而還有更多時顯示「沒有郵件」 | 仍存在，多半只是短暫閃現 | 小，可以單獨修 |
| IMP-13 聯絡人的四個細節 | 四項都仍存在 | 各自小，可以單獨修 |
| IMP-29 規則與操作介面的六個細節 | 六項都仍存在 | 多數小；錯誤說明要動操作日誌的失敗原因 |
| IMP-31 外觀的細節 | 仍存在；部分是既有的設計 | 各自小 |
| IMP-38 台灣繁體顯示延伸到新的位置 | 仍存在：行事曆、聯絡人、AI 都沒有接上 | 先決定政策，之後小～中 |
| IMP-39 帳號層級的內文結果；角色名稱兩份資源 | 前者是規格缺口，移到 GAP-18；後者仍存在 | GAP-18 小～中；資源合併小 |
| IMP-40 篩選列方向鍵與拖放停留展開沒有驗證 | 仍沒有測試 | 補測試：小，可以單獨修 |

## 4. U02（真實的注音、倉頡輸入與 Excel 貼上）的查證

**結論：使用者在 12-07 手動確認過，可以視為完成（DONE-11）。**

確認的紀錄：
- `.planning/2026-12-01-maildesk-dotnet-rewrite/findings.md` 第 294 行，「使用者在場的實測（12-07 午後）」一節：「手動實測（12-07，使用者以合成資料的隔離設定檔操作）：撰寫的主旨、內文、收件者以注音與倉頡輸入正常；Excel 貼上正常」。
- `.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-10-ai.md` 第 125 行，「後續工作」：在場實測（含注音、倉頡與 Excel 貼上）「12-07 完成」，剩下的只有資料夾管理、C03、J01 草稿卡片與 J03 鍵盤搜尋的前景重跑。

仍寫成待驗證的文件（本稽核不修改，由 Main 修改）：

| 檔案 | 行 | 目前的內容 |
|------|----|------------|
| `docs/VERIFICATION_REPORT.md` | 65 | U02 列：「真實的注音、倉頡輸入與從 Excel 實際貼上待使用者在場」 |
| `docs/VERIFICATION_REPORT.md` | 155 | F10 列：「完成，部分待在場」，同樣的說明 |
| `docs/VERIFICATION_REPORT.md` | 177 | 未驗證項目表：「真實的注音與倉頡輸入、Excel 貼上」與縮放、日期選擇器同列 |
| `docs/FEATURE_MATRIX.md` | 33 | F10 狀態：「真實的注音、倉頡輸入與 Excel 貼上待環境驗證（只有模擬的組字與剪貼簿樣本）」 |
| `docs/TESTING.md` | 213 | U02 列：「待人工確認」「待環境驗證（模擬的組字與貼上已驗證）」 |
| `.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/project-completion-user-items.md` | 50 | 第二節第 5 項：「真實的注音、倉頡輸入與從 Excel 貼上（U02）」 |

注意事項：
- 歷史交接也列為待在場：`handoffs/phase-12-r1-release.md` 第 91 行、`handoffs/phase-13-contacts-calendar.md` 的在場清單引用 Phase 12 第 5 項。交接是當時的紀錄，是否修改由 Main 決定。
- Phase 8 的「在設定的飛出視窗中以中文輸入法輸入保護詞」是另一項，沒有包含在 12-07 的手動實測中，仍在 ENV-07。

## 5. Phase 11「Main 的決定」八點（ENV-17）

出處：`.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md` 第 92 ～ 100 行（「與原計畫不同之處」中的「Main 的決定」，交接寫明「依授權自行決定，Phase 結束時一併提出」）。

| # | 決定（交接原文的重點） | 出處的行 | 規格的現況 |
|---|------------------------|----------|------------|
| 1 | Ctrl+, 在 Outlook 範本的閱讀作用域仍是「上一個討論串」，其他位置開啟設定中心 | 93 | 已寫進規格 14.2 第 1 點 |
| 2 | Ctrl+P 是視窗作用域：焦點在撰寫區或搜尋框時，也列印目前的討論串。先接受，後續建議改為只在清單與閱讀區作用 | 94 | 已寫進規格 13.10 第 1 點；後續見 IMP-09 |
| 3 | 系統列印對話框不回報列印或取消：只在無法開啟對話框時通知，取消不通知 | 95 | 已寫進規格 13.10 第 5 點 |
| 4 | 獨立閱讀視窗與郵件檔視窗的列印與預覽通知出現在主視窗（既有的通知只在主視窗） | 96 | 已寫進規格 13.10 第 5 點 |
| 5 | 設定檔改用預設值時，啟動的通知列與需要處理中心的項目兩者都保留 | 97 | 規格 14.4 第 2 點把它列為需要處理的來源（引用 2.9 第 6 點） |
| 6 | 需要處理中心的連線錯誤從看到離線起算 30 分鐘，重新啟動後重新計時；新命令 `attention.open`、`app.settings`、`folder.removeAccount`、`reading.print*` 寫入命令表 | 98 | 已寫進規格 14.4 第 2 點；命令見 14.2 第 1 點、14.6 第 4 點、13.10 第 1 點 |
| 7 | 帳號頁開啟智慧整理時轉到 AI 管理視窗（那裡有外傳的同意），帳號頁只能直接關閉 | 99 | 規格 14.2 第 7 點把智慧整理列在帳號的詳細設定中，沒有寫要轉到 AI 管理視窗 |
| 8 | 規格 14.6 依實作更新（重建索引期間的結果、AI 快取在資料庫內）；5.15 的錯開依 13.9 | 100 | 已寫進規格 14.6 第 1、3 點與 5.15 第 5 點；重建索引的後續見 IMP-10 |

給使用者的說法建議：八點都已依實作寫進規格（第 7 點除外，規格沒有寫轉到 AI 管理視窗），請使用者確認是否接受。其中第 2 點有後續的改善提議（IMP-09）。

## 6. 決定（Main，2026-12-11）

篩選的條件：規格或已勾選的驗收條件要求、或結果錯誤；沒有在某個 Phase 的驗收被使用者接受為已知不足；不需要設計決定、新資料、新相依或共用規則的修改；能以測試證明；已對照目前的程式碼確認。同時符合的現在修，其餘寫成提議（`handoffs/project-completion-user-items.md` 第四節）。

### 已修正

| 項目 | 修正 | 整合 |
|------|------|------|
| GAP-05 | 討論串標頭的標籤（P05-07 被勾選但這部分未完成，是誤勾） | P15-02a，`42387efa` |
| GAP-06 | 列印依閱讀區展開的引文（協定的 `quoteToggled`） | P15-02a |
| GAP-07 | 延遲喚回的稍後處理進入需要處理中心 | P15-02b，`13682dd3` |
| GAP-09 | 獨立閱讀視窗即時套用自動標已讀的延遲 | P15-02c，`bd62e50e` |
| GAP-10 | 本機封存帳號可以改識別色 | P15-02b |
| GAP-11 | 郵件檔的文字附件依宣告的字元集 | P15-02a |
| GAP-12、GAP-13 | 獨立閱讀視窗的邀請卡片行事曆動作與退訂 | P14-09，`8c71394e` |
| GAP-14 | 漸進同意的「複製授權網址」 | P15-02b |
| GAP-15 | 時刻文字框還沒生效的輸入算修改 | P14-09 |
| GAP-18 | 帳號問題時閱讀區顯示帳號狀態的說明與動作 | P15-02c |
| DEF-03 | 郵件列的 UIA「選取」只選這一列 | P15-02a |
| DEF-04 | 邀請卡片的行事曆部分依宣告的字元集 | P14-09 |
| DEF-05 | 從獨立視窗「在行事曆中檢視」把主視窗帶到前面 | P15-02b |
| DEF-07 | 撰寫的預設寄件身分的清理 | P15-02b |
| DEF-09 | 浮動與全天系列以 UTC 寫的 `UNTIL` 以本機時區解讀 | P14-09 |
| DEF-10 | `THISANDFUTURE` 例外的提醒套用到之後 | P14-09 |
| DEF-11 | 跨午夜事件的拖曳端點；編輯器開著時不能拖曳 | P14-09 |
| DEF-12 | 自訂重複跟著開始日期 | P14-09 |
| DEF-13 | 暫停中的通訊錄不探索 | P15-02b |
| DEF-14 | 重新加入行事曆只在答案是接受或暫定時提供 | P15-02b |
| DEF-15 | 多個 `UID` 時邀請與資源取同一組（確實不一致，已修） | P15-02b |
| DEF-18 | 回覆地址的警示隨收件者重算 | P15-02b |
| DEF-19（記錄） | 附件另存失敗記錄型別與 HResult | P15-02a |
| DEF-22（垃圾桶、垃圾郵件） | 「顯示郵件」切到那個資料夾 | P15-02a |
| DEF-23 | 撰寫助手的重新產生與選單的底線 | P15-02b |
| DEF-24 | 預設郵件程式先讀 `UserChoiceLatest` | P15-02b |
| DEF-27 | 清單變空而還有更多時載入下一批 | P15-02a |
| IMP-24 | 註解不引用規格與編號（違反專案規範） | Main，`35a46e24`、`0f3823c4` |
| （新） | 有 `THISANDFUTURE` 例外的系列擋掉會寫出錯誤結果的範圍 | P15-02c，`a4e62d83` |
| （新） | 卡片的「從行事曆移除」以真正的服務測試 | P14-09 |

### 寫成提議或交給使用者

- 效能：GAP-01 ～ 04、IMP-01 ～ 04、IMP-06（GAP-01 ～ 04 在 Phase 12 驗收時已被接受為已知不足）。GAP-17 是量測，在最後的檢查中重量。
- 正確性（需要設計、共用規則或結構的修改）：DEF-01、DEF-02、DEF-06、DEF-08、DEF-16、DEF-17、DEF-25、DEF-22 的分頁部分、`THISANDFUTURE` 的完整支援、帳號恢復後自動重新下載內文。
- 規格解讀或資料：GAP-08、GAP-16。
- 需要實際操作才能判斷：DEF-19 的成因、DEF-20。
- 無障礙稽核的涵蓋：IMP-07、IMP-08。
- 其他改善：IMP 其餘各項。候選功能：CAN-01 ～ 11。需要使用者或環境：ENV-01 ～ 18（U02 已由使用者 12-07 確認）。

### 修正之後仍有的已知限制（各批回報，Main 逐項判斷）

| 來源 | 限制 | 決定 |
|------|------|------|
| P15-02a | 「顯示郵件」的批次全在垃圾桶時，切換之前會讀完每個討論串的內容 | 接受（只在使用者按下時，數量是一個批次） |
| P15-02a | 獨立閱讀視窗的標頭沒有標籤 | **已修正**（Main，`49b409fe`，以行程內測試驗證） |
| P15-02b | 延遲喚回的告知項目一天的期限只在稍後處理狀態改變或中心開啟時重算，標題列的數量可能慢一步；項目標題是固定文字 | 接受（與未回覆提醒相同的做法） |
| P15-02b | 等待瀏覽器同意時沒有「取消」 | 接受（帳號精靈與重新登入相同），列入改善 |
| P15-02b | 已接受但沒有可寫入的行事曆時，「重新加入」可能沒有效果，項目保留 | 接受（項目仍可以放棄） |
| P15-02b | 事件與待辦交錯的檔案，行事曆端判為無法解讀，邀請卡片仍會顯示；原文與載入後的事件數對不上時，亂數 `UID` 不會被去掉 | 接受（罕見的檔案；卡片不寫入） |
| P15-02b | `UserChoiceLatest` 在這台電腦不存在，實際行為沒有驗證 | 列入待環境 |
| P15-02c | 帳號恢復之後不自動重新下載內文 | 寫成提議（第四節 B） |
| P15-02c | `SeriesTimesLocked` 的名稱比實際意義窄 | 接受（說明已更新），改名列入改善 |
| P15-02c | 「這一次及之後」的刪除在有 `THISANDFUTURE` 例外的系列仍提供 | 接受（實測三個位置結果都正確，依「只擋會寫出錯誤結果的範圍」） |
| P14-09 | 匯出 `.ics` 仍原樣寫出宣告字元集的位元組 | 寫進 Phase 14 交接的後續（轉成 UTF-8） |
| P14-09 | 自訂重複以比較判斷值是否由開始日期推導；日期選擇器中打到一半的文字沒有檢查；`SingleCoordinatorTests` 的替身說明不準確 | 接受，列入 Phase 14 交接的風險 |
