# 完工稽核：未完成項目的盤點

- 日期：2026-12-11
- 基準：`feat/maildesk-rewrite` 的 `39e86195`（程式碼與 `512a2f26` 相同，之後只改了規劃檔）
- 性質：唯讀盤點。只分類並附上證據，不決定要不要做。沒有執行建置或測試。
- 方法：
  - 逐份讀 Phase 1 ～ 14 交接的「風險與未驗證項目」「後續工作」（Phase 11 ～ 13 另讀「與原計畫不同之處」「待使用者決定的問題」）。
  - 讀 `docs/VERIFICATION_REPORT.md` 第 6、7、11 節、`docs/notes/performance-r1.md` 的分析與後續計畫、`docs/FEATURE_MATRIX.md` 的狀態欄、`findings.md` 的未結項目、`progress.md` 中 P14-07 的整合紀錄。
  - 以 Grep 與 CodeGraph 查證程式碼、測試與 `CHANGELOG.md` 的「未發行」段，對照 `docs/SPEC.md` 的條次。
- 「未查證是否已修」：Phase 1 ～ 10 的長尾項目沒有逐一查證程式碼，依據欄會註明。這些項目照樣列出，不猜成已完成。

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
| 規格缺口 | 16 |
| 缺陷 | 24 |
| 改善 | 37 |
| 需要使用者或環境 | 18 |
| 候選功能 | 11 |
| 已完成 | 16 |
| **合計** | **122** |

### 最重要的 5 項（依對使用者的影響）

1. **介面停頓（GAP-01 ～ GAP-04）**：開撰寫視窗最長 326 毫秒、搜尋與返回每次 100 ～ 190 毫秒、初次同步期間最長 478 毫秒，這些都是每天的操作。
   - 預算出自 P12 的 AC 與重寫建議書，`docs/SPEC.md` 沒有郵件端的一般停頓預算。
   - AC 允許「未達標者有分析與後續計畫」，所以 Phase 12 在程序上已經驗收。
2. **安裝程式與乾淨環境沒有實際執行（ENV-01、ENV-02）**：P12-04、P12-07 的 AC 只完成可攜版的部分，這是改為 `1.0.0` 的前提，需要使用者決定驗證的地點。
3. **討論串標頭沒有標籤（GAP-05）**：規格 5.2 第 1 點要求，使用 Gmail 的帳號每天都會看到。Phase 5 留為未完成，之後沒有交接提到補上。
4. **郵件列的 UI Automation「Select」是切換（DEF-03）**：輔助技術呼叫「只選這一項」時會累積多選，之後的封存或刪除會作用在多個討論串。
5. **Google 與 Graph 新增聯絡人不是冪等（DEF-01）**：回應遺失時重送，會在使用者的雲端通訊錄中建立重複的聯絡人。

### 不確定的判斷

1. **效能預算的強度**：`docs/SPEC.md` 的郵件端只有 5.22 驗證表的「開信 p95 目標 300 毫秒」（已達標）與行事曆的 17.10 第 8 點（已達標）。
   - 冷啟動約 3 秒與 100 毫秒停頓出自 P12 的 AC 與重寫建議書。建議書用的是「約」「目標」，停頓那條只限定在「同步／AI／OpenCC 執行時」。
   - 我把 GAP-01 ～ 04 列為規格缺口（引用已接受的 AC）。其中只有 GAP-01（初次同步）落在建議書原文的情境內；GAP-02、GAP-03 是否在建議書的範圍內不明確。
   - IMP-01、IMP-02（冷啟動 p95、第一次繪製）列為改善：中位數達標，第一次繪製發生在可以操作之前。
2. **GAP-08 協定層級的詳細記錄**：規格 14.5 第 4 點的措辭是限制（「只記錄命令的名稱、回應的狀態與耗時」）。我解讀為隱含「要有」；若解讀為「有的話必須如此」，它就是改善。
3. **GAP-16 時區名稱**：規格 18.3 第 2 點寫的是「Windows 以介面語言提供的顯示名稱」，但 Windows 只依作業系統語言提供，字面的要求可能本來就做不到，也可以改寫規格。
4. **GAP-10 本機封存的識別色**：只引用 14.1 第 1 點的一般條文，沒有專門條次。
5. **IMP-07 無障礙未稽核的畫面**：P12-02 的 AC 要求「自訂控制項都有自動化對等項」，但未稽核不等於已知違規，所以列為改善。實際跑一次稽核之後可能會產生規格缺口。
6. **DEF-06、DEF-07** 列為缺陷或改善都說得通：前者是告知遺失，後者平常無害。
7. **DEF-08 資料夾角色**：Phase 6 觀察到現象，成因是推論，沒有查證。
8. **未查證是否已修**：DEF-19 ～ 24、IMP-13 的三項、IMP-29、IMP-31 等。
9. **U02 的文件不一致**：findings 記錄 12-07 使用者以注音、倉頡輸入與 Excel 貼上手動確認正常，但 VR、功能矩陣 F10 與在場清單仍列為待在場。我判為已完成（DONE-11），文件同步列在 IMP-37。

### 不列入的內容

- 規格各章「不在本章範圍」中沒有標為候選的項目（例如備份加密、mbox 與 PST 匯入、`.ics` 匯入、事件搜尋）：它們是範圍外，不是未完成。
- 交接中已在同一個 Phase 內處理完的整合問題。

## 2. 盤點表

依分類排序：規格缺口（GAP）、缺陷（DEF）、改善（IMP）、需要使用者或環境（ENV）、候選功能（CAN）、已完成（DONE）。規模：小＝半天內，中＝一兩天，大＝需要設計或多個 Subagent。

| 編號 | 項目 | 來源 | 分類 | 規模 | 依據與說明 |
|------|------|------|------|------|------------|
| GAP-01 | 初次同步期間的介面停頓：一萬封時 9 次超過 100 毫秒，最長 478 毫秒 | 交接 P12「風險」「後續」；VR 第 6 節；效能報告「後續計畫」第 5 點 | 規格缺口 | 中 | P12 的 AC「沒有持續超過 100 毫秒的介面停頓」；重寫建議書「同步／AI／OpenCC 執行時，鍵盤與清單導覽不出現持續超過 100 ms 的主執行緒停頓」，本項落在原文的情境內。成因沒有拆解：同步送到外殼的變更（清單、資料夾計數、需要處理中心）在介面執行緒上的成本。Phase 13、14 沒有處理（`CHANGELOG.md` 未發行段沒有相關項目）。 |
| GAP-02 | 開關撰寫視窗（4 次，最長 326 毫秒）與獨立閱讀視窗（182 毫秒）的停頓 | 交接 P12；VR 第 6 節；效能報告「開關獨立閱讀與撰寫視窗的停頓」與後續第 4 點 | 規格缺口 | 中 | 同 GAP-01 的 AC；建議書的條文限定在同步、AI、OpenCC 執行時，視窗開關是否在範圍內不明確。成本是新視窗第一次的版面配置與繪製；撰寫視窗要延後建立不立即可見的部分。 |
| GAP-03 | 切換檢視（搜尋與返回）每次約有一次 100 ～ 190 毫秒的停頓 | 交接 P12；VR 第 6 節；效能報告「搜尋與切換檢視時的短停頓」 | 規格缺口 | 中 | P12 的 AC。清空舊列與建立新列都在介面執行緒上；後續方向是先換上新的列再釋放舊的。 |
| GAP-04 | 開信期間偶有 119 ～ 163 毫秒的停頓 | VR 第 6 節；效能報告後續第 6 點 | 規格缺口 | 小～中 | P12 的 AC。量測時以輔助技術列舉清單列，干擾沒有拆開；先以控制通道重新量，可能不需要改產品。開信本身 p95 140 毫秒，達到規格 5.22 驗證表的 300 毫秒。 |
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
| DEF-01 | Google 與 Graph 新增聯絡人不是冪等 | 交接 P13「風險」與「後續」 | 缺陷 | 中 | 用戶端不能指定識別碼，回應遺失時重送會在伺服器建立重複的聯絡人。`src/MailDesk.Infrastructure/Contacts/Sync/ContactSyncStore.cs` 註解中的「新增以同一個穩定識別重送」只對 CardDAV 成立。交接的建議是重送前先查是否已存在。 |
| DEF-02 | Google 刪除聯絡人時不帶版本 | 交接 P13「風險」 | 缺陷 | 小 | 規格 16.9 第 3 點要求刪除帶 `If-Match`；People API 的刪除沒有版本參數（平台限制），他處剛修改的聯絡人仍會被刪除。可以考慮刪除前讀一次 etag 比對。 |
| DEF-03 | 郵件列的 UI Automation「Select」實作成切換 | 交接 P05「風險」（延到無障礙驗收） | 缺陷 | 小 | `src/MailDesk.DesignSystem/Mail/MailRow.cs` 第 452 行，`Select()` 等同 Ctrl 加點擊。UIA 的 `Select` 語意是「只選這一項」；輔助技術或語音控制呼叫它時會累積多選，之後的封存、刪除會作用在多個討論串。Phase 12 的稽核只查名稱與模式，沒有查語意。 |
| DEF-04 | 邀請卡片的行事曆動作一律以 UTF-8 解碼行事曆原文 | progress 的 P14-07 整合紀錄（限制） | 缺陷 | 小 | `src/MailDesk.Infrastructure/Invites/InviteCalendarActionService.cs` 第 249 行；同一個資料夾的 `StorageMessageInvites` 依宣告的字元集解碼。`text/calendar` 部分宣告 Big5 等字元集時，提議、接受或拒絕提議、從行事曆移除會讀到亂碼的標題與地點，可能寫回行事曆或寄出。 |
| DEF-05 | 從獨立閱讀視窗「在行事曆中檢視」不把主視窗帶到前景 | 交接 P13「風險」（小瑕疵） | 缺陷 | 小 | `src/MailDesk.Desktop/Calendar/CalendarServiceCollectionExtensions.cs` 的 `CalendarNavigator` 只切換行事曆，沒有啟用主視窗，使用者看不到結果（規格 17.9 第 1 點）。 |
| DEF-06 | 通訊錄在伺服器消失、待送出變更被捨棄的通知只存在記憶體 | 交接 P13「風險」（只存在記憶體的狀態）與「後續」（通知持久化） | 缺陷 | 小 | 規格 16.7 第 7 點要列入需要處理中心。重新啟動後項目消失，使用者可能不知道修改被捨棄（`src/MailDesk.Core/Contacts/ContactSync.cs` 的 `RemovedAddressBook`）。 |
| DEF-07 | `compose.DefaultIdentity` 沒有清理 | 交接 P11「風險」與「後續」；findings「P11-12 留下的事項」 | 缺陷 | 小 | 帳號移除後偏好指向不存在的身分；`src/MailDesk.Core/Compose/IdentitySelection.cs` 找不到時傳回空，平常無害。郵件資料庫重建而設定檔保留時，識別碼重新編號，可能指到另一個身分。規格 14.6 第 5 點的意圖涵蓋這個情況，但字面只寫帳號識別碼。`src/MailDesk.Presentation/Maintenance/InterfaceSettingsCleaners.cs` 沒有撰寫的區段。 |
| DEF-08 | 資料夾角色：名稱推測可能先佔走角色，帶 `\Sent` 屬性的資料夾變成一般（未查證） | 交接 P06「風險」 | 缺陷 | 小 | Dovecot 上同時有帶 `\Sent` 的「Sent」與名稱「Sent Items」時觀察到。`src/MailDesk.Infrastructure/Protocols/Imap/FolderClassifier.cs` 只回傳角色、不帶來源（屬性或名稱），跨資料夾時先到者佔用（規格 4.9 第 4 點）。寄件副本可能存到錯的資料夾。先寫測試重現。 |
| DEF-09 | 行事曆引擎：浮動或全天的系列遇到 UTC 的 `UNTIL` 時，截止那一天附近可能差一天；`THISANDFUTURE` 之後的時間移動沒有特別處理 | 交接 P14 草稿「風險」（引擎） | 缺陷 | 小～中 | 檢視可能多一次或少一次發生；分割的寫回可能與其他用戶端不一致。 |
| DEF-10 | 行事曆提醒：`THISANDFUTURE` 的例外只套用到自己 | 交接 P14 草稿「風險」（提醒） | 缺陷 | 小 | 之後的發生仍以原系列的提醒觸發。 |
| DEF-11 | 行事曆拖曳：跨午夜事件在第二天那一段的上緣拖曳也會設定開始；編輯器開著時仍可以用滑鼠拖曳 | 交接 P14 草稿「風險」（檢視） | 缺陷 | 小 | 前者改到錯的端點；後者可能與編輯器中未儲存的修改衝突（規格 18.3 第 5 點）。 |
| DEF-12 | 自訂重複規則不跟著開始日期走 | 交接 P14 草稿「風險」（編輯器） | 缺陷 | 小 | 改了開始日期之後，例如每週的星期幾仍是舊值，系列的第一次可能不在開始那一天。 |
| DEF-13 | 還原後的暫停期間，通訊錄仍可以開啟同步並執行探索 | 交接 P13「風險」（Subagent 回報的限制） | 缺陷 | 小 | 只有讀取的請求，同步迴圈不啟動；行事曆則回報「還原後暫停中」，兩邊不一致（規格 14.8 第 5 點）。 |
| DEF-14 | 需要處理中心的「重新加入行事曆」在本機答案是拒絕時不加入，項目也不消失 | 交接 P13「風險」 | 缺陷 | 小 | 項目無法以這個動作處理掉。 |
| DEF-15 | 一個行事曆檔有多個 `UID` 時，邀請解析器與資源解析器是否取同一組，沒有驗證 | 交接 P13「風險」 | 缺陷 | 小 | 未驗證的風險：卡片與行事曆中的事件可能對不上。先寫測試。 |
| DEF-16 | WebDAV 的並行限制以每個連線物件計算，不是每個帳號 | 交接 P13「風險」 | 缺陷 | 小 | 通訊錄與行事曆同時同步時，對同一台伺服器的並行數可能超過設計值，比較容易遇到 429。 |
| DEF-17 | 會議邀請（R1）：凍結成功與寫入答案是兩個交易 | 交接 P09「風險」 | 缺陷 | 小 | 兩者之間當機時回覆已經寄出，卡片卻仍顯示未回覆，使用者可能再回覆一次。「匯出保留原檔的 `METHOD`」一併評估。 |
| DEF-18 | 撰寫：回覆地址的警示在移除那位收件者之後仍然顯示；公開後綴是內建的小型清單 | findings「Phase 9 的未結項目」 | 缺陷 | 小 | 後者可能把某些網域的可註冊網域算錯，影響規格 10.8 第 2 點的警示。未查證是否已修。 |
| DEF-19 | 附件另存的間歇失敗（目的檔案出現後隨即消失） | 交接 P05「風險」；交接 P06；findings「未結項目索引」 | 缺陷 | 小～中 | 成因未查明。交接的建議是在寫入失敗與取消刪除不完整的檔案時記錄原因；`src/MailDesk.Desktop/Reading/WpfAttachmentFiles.cs` 沒有這兩種記錄，另存路徑的其他檔案未查證。 |
| DEF-20 | 設定的飛出視窗開著時要求主視窗關閉，程式沒有結束 | 交接 P09「風險」；findings | 缺陷 | 小 | 在規則旅程中觸發；一般使用時（Alt+F4、工作列關閉）是否重現待查。未查證是否已修。 |
| DEF-21 | 在待寄匣中按視窗作用域的快捷鍵，出現「不可用」 | 交接 P07「風險」 | 缺陷 | 小 | 未查證是否已修。 |
| DEF-22 | 「顯示郵件」不會選取只在垃圾桶或垃圾郵件中的郵件，以及第一批之後才載入的郵件 | 交接 P06「風險」 | 缺陷 | 小 | 命令看起來沒有作用。未查證是否已修。 |
| DEF-23 | 撰寫助手：「重新產生」使用面板目前選的改寫方式，而不是當初的方式；範本選單的名稱沒有跳脫底線 | findings「Phase 10 的未結項目」 | 缺陷 | 小 | 前者與說明不一致；後者的底線被當成快速鍵。未查證是否已修。 |
| DEF-24 | 預設郵件程式的偵測只讀 `UserChoice\ProgId` | findings「Phase 11 的未結項目」 | 缺陷 | 小 | 較新的 Windows 可能另有 `UserChoiceLatest`，偵測結果可能錯。這台電腦可以只讀登錄來確認。 |
| IMP-01 | 冷啟動的 p95：發行建置 3.25 秒（中位數 2.53 秒，達標）；開發建置中位數 3.29 秒、p95 3.90 秒 | VR 第 6 節；交接 P12；效能報告後續第 3 點 | 改善 | 中 | P12 的 AC「約 3 秒內可以操作」與重寫建議書「約 3 秒」：發行建置的中位數達標，p95 略超過。後續：非必要的主機服務延到第一次繪製之後（先以計時量修正後的分段）、跳躍清單延到閒置時。 |
| IMP-02 | 每次啟動顯示主視窗後，有一次 1.1 ～ 2.3 秒的第一次繪製 | VR 第 6 節 | 改善 | 中 | 量測把它記為超過 100 毫秒的停頓，但發生在「可以操作」之前，屬於冷啟動的成本，與 IMP-01 一起處理。分類的不確定見摘要。 |
| IMP-03 | 瀏覽器元件的子程序：開過 50 封之後 37 個程序、工作集 2.4 GB | VR 第 6 節；效能報告後續第 7 點 | 改善 | 中 | 郵件框架保留獨立程序是既定的設計；離開的討論串的程序要更早釋放，降低記憶體尖峰。 |
| IMP-04 | 長時間執行的控制代碼 +47、私有記憶體 +30 MB | VR 第 6 節 | 改善 | 小 | 受管理堆積沒有增加，判斷是原生端的快取；以更長的執行確認。 |
| IMP-05 | 設計系統的清單樣式在分組時關閉 `CanContentScroll` | 效能報告後續第 8 點 | 改善 | 小 | `src/MailDesk.DesignSystem/Styles/Lists.xaml` 第 172 ～ 174 行仍在。郵件清單另外處理過；其他分組的清單沒有虛擬化。 |
| IMP-06 | 大量資料的效能：內文檔案逐一清空到磁碟、快取回收與預抓的查詢沒有索引、大型 Gmail 的存在核對、UID 稀疏的回補、極大的討論串、搜尋涵蓋範圍 | 交接 P03、P04、P08「風險」 | 改善 | 中～大 | 交接都寫「量測後再做」。量到的數字：十萬封的內文檔案清空到磁碟約 272 秒；涵蓋範圍在十萬封時 0.3 ～ 0.5 秒送達。極大的討論串每個交易都整串重讀。`src/MailDesk.Infrastructure/Storage/Migrations/` 中相關的索引只有 `message_by_thread`。 |
| IMP-07 | 無障礙：沒有納入自動化稽核的畫面 | 交接 P12「風險」與「後續」；VR 第 7、11 節 | 改善 | 中 | 移動與標籤選擇器、資料夾名稱等小對話框、詢問信箱、待寄匣、信內尋找列、每日簡報、AI 提案、信箱存取視窗、附件預覽、原始郵件、帳號精靈的 OAuth 步驟。`tests/MailDesk.WebView.Tests` 中 `AutomationAudit.Inspect` 的標籤都沒有這些（聯絡人與行事曆已納入，見 DONE-05）。P12-02 的 AC「自訂控制項都有自動化對等項」要求全部，但這是驗證缺口，不代表已知違規；`docs/SPEC.md` 沒有逐畫面的無障礙條文。 |
| IMP-08 | 行事曆格線與議程中的事件文字不再是自動化樹中的文字項目 | 交接 P14 草稿「風險」（檢視） | 改善 | 小 | 按鈕的名稱已含全部內容。 |
| IMP-09 | Ctrl+P 改為只在清單與閱讀區作用 | 交接 P11「Main 的決定」第 2 點與「後續」；交接 P12「後續」 | 改善 | 小 | 規格 13.10 第 1 點已寫明是視窗作用域（焦點在撰寫區或搜尋框時也列印目前的討論串），現況合規。 |
| IMP-10 | 重建全文索引改為先標舊再逐批補上，期間搜尋列顯示「索引更新中」 | 交接 P11、P12「後續」 | 改善 | 中 | 規格 14.6 第 3 點已依實作改寫：重建期間結果只含已重寫的郵件，進度只在「資料與維護」顯示。9.7 第 3 點的「索引更新中」只針對索引版本的補上。 |
| IMP-11 | `SnoozeReplyRecorder` 以預設值整段覆寫 `snooze` 區段 | 交接 P11「風險」與「後續」 | 改善 | 小 | `src/MailDesk.Infrastructure/Snooze/SnoozeReplyRecorder.cs` 第 67 行。`SnoozePreferences`（`src/MailDesk.Core/Snooze/SnoozeTimes.cs`）目前只有 `WakeOnReply` 一個欄位，現在無害；之後加欄位時會清掉其他值。 |
| IMP-12 | 獨立閱讀視窗的快捷鍵只路由尋找與 Ctrl+P | 交接 P05「風險」 | 改善 | 小 | `src/MailDesk.Desktop/Reading/StandaloneReaderWindow.xaml.cs` 的 `HandleFindKey`；以 Esc 或 Ctrl+W 關閉、回覆與封存等快捷鍵都不作用。規格 5.15 沒有要求。 |
| IMP-13 | 聯絡人：表單中按 Esc 不取消；導覽軌沒有標示目前的工作區；「前往聯絡人」沒有快捷鍵；狀態列在聯絡人模式仍顯示郵件數量 | findings「Phase 9 的未結項目」；交接 P13「風險」 | 改善 | 小 | Esc 已查證仍沒有處理（`src/MailDesk.Desktop/Contacts/` 沒有 Esc 的處理），其餘三項未查證。行事曆編輯器的 Esc 有規格（18.15 第 5 點），聯絡人的 16.14 沒有寫。 |
| IMP-14 | 行事曆詳情的查詢移到 Core 與 Infrastructure | 交接 P13「後續」 | 改善 | 小～中 | 仍在 `src/MailDesk.Desktop/Calendar/CalendarEventDetailsSource.cs`（桌面端以原文解析）。 |
| IMP-15 | 電話連結的處理 | 交接 P13「後續」 | 改善 | 小 | 規格沒有要求；5.7 第 5 點在郵件中移除 `tel:` 連結。 |
| IMP-16 | Phase 14 的重構：`CalendarOccurrence` 帶上我的角色；來賓欄位與 `RecipientFieldsView` 共用按鍵與輸入法的轉接；欄位比較移到 Core；提醒的重新計算只讀一次原文 | 交接 P14 草稿「後續」與「風險」（提醒） | 改善 | 小～中 | 可維護性與效率。 |
| IMP-17 | 來賓欄位沒有應用程式內的剪貼簿格式、右鍵選單與拖曳 | 交接 P14 草稿「風險」（編輯器） | 改善 | 小 | 與收件者欄位不一致。 |
| IMP-18 | 月檢視選取的一行事件，外框加粗後裁掉約 2 px | 交接 P14 草稿「風險」（檢視） | 改善 | 小 | 外觀。 |
| IMP-19 | Ical.Net 解析失敗的例外一律視為無法解讀 | 交接 P14 草稿「風險」（引擎） | 改善 | 小 | 可能掩蓋引擎本身的錯誤；記錄時應區分兩者。 |
| IMP-20 | 行事曆收信觸發的頻率限制只存在記憶體 | 交接 P13「風險」 | 改善 | 小 | 重新啟動後歸零，影響小。 |
| IMP-21 | 測試的缺口：備份與還原（J08）、移除正開著視窗的帳號、`CalendarMailArrivals` 與「從行事曆移除」的真實路徑、沒有帳號時以 `--compose` 啟動 | 交接 P11、P12、P13；progress 的 P14-07；findings「Phase 11 的未結項目」 | 改善 | 中 | J08 與移除帳號沒有例行的端對端類別，`tests/MailDesk.E2E.Tests` 中只有明確執行的 `KeyboardJourneyTests`。`CalendarMailArrivals` 沒有以真正的同步來源端對端驗證。「從行事曆移除」的整合測試用替身。沒有帳號時以 `--compose` 啟動沒有端對端。 |
| IMP-22 | 偶發的測試失敗 | 交接 P02、P11、P13 | 改善 | 小 | `StandaloneReaderPolicyTests` 收到閱讀頁的 `favicon.ico`（建議排除閱讀頁自己網域的這個請求）；DesignSystem 的 `ToastTests`、`DialogHostTests` 的焦點返回；`WebRegionCoverTests`；計時測試在負載下失敗。 |
| IMP-23 | 測試基礎設施 | 交接 P01、P13；findings | 改善 | 小 | `DOCKER_HOST` 的繞過有兩份（`DovecotServer`、`RadicaleServer`）；端對端的 UI Automation 查詢每次列舉整個桌面；沒有 Desktop 的測試專案；未處理的例外沒有常駐的自動化測試。 |
| IMP-24 | 註解引用規格條次或編號 | 交接 P06「風險」（既有的註解違規） | 改善 | 小 | 違反專案規範。以 grep 找到仍在：`src/MailDesk.Presentation/Reading/ReadingViewModel.cs`（第 1002、1031、1050 行）、`src/MailDesk.Infrastructure/Storage/Operations/OperationLog.cs`（第 596、609 行）、`src/MailDesk.DesignSystem/Mail/MailRow.cs`（第 311 行「依規格」）；測試 `tests/MailDesk.Infrastructure.Tests/Storage/Mail/MailOracle.cs`、`Storage/Crash/StorageCrashTests.cs`、`Storage/Operations/OperationTransitionTests.cs`、`tests/MailDesk.Integration.Tests/Sync/SyncHarness.cs`。 |
| IMP-25 | 安全強化 | 交接 P12「風險」與「後續」；交接 P10 | 改善 | 中～大 | 還原核對列出備份帶來的 AI 端點與是否已同意外傳；MCP 標準輸入輸出模式改用有存取控制的具名管道（設計變更）；複製的權杖會留在剪貼簿歷程。規格 14.8 沒有要求列出 AI 端點，而且還原後 AI 金鑰要重新輸入。VR 第 8 節記為剩餘風險。 |
| IMP-26 | 在地化的細節：Infrastructure 的資源入口不支援假語系；格式文化移到 `Program.UseInterfaceCulture`；`App` 建立之前的啟動訊息使用 Windows 的地區格式 | 交接 P12「風險」與「後續」 | 改善 | 小 | 介面文字已都經過資源檔（VR 第 7 節）。 |
| IMP-27 | 診斷與需要處理中心的細節：「上次完整同步」只涵蓋這次執行；第三方元件的偵錯輸出沒有逐一驗證遮罩；提醒的項目沒有主旨；智慧整理只計 `Failed`；略過鍵由來源下次讀取時才清除 | 交接 P11「風險」 | 改善 | 小 | |
| IMP-28 | AI 的已知限制 | 交接 P10「風險」；findings「Phase 10 的未結項目」 | 改善 | 中 | 撰寫助手每次改參數就重讀選取（編輯器只記 32 個範圍）；詢問信箱的 token 上限累計每一輪；存取政策的限制（排除上層不連帶子資料夾、搬移與標籤的目的地不檢查排除、反射與 `dynamic` 的旁路）；撰寫面板沒有模型的選擇。 |
| IMP-29 | 規則與操作介面的細節：拖曳排序沒有插入位置的指示線；帳號節點的右鍵選單沒有「管理規則」；重跑只在管理視窗開著時進行；活動明細的錯誤說不出是來源、目的地還是標籤；刪除資料夾只有朗讀、沒有畫面上的進度；全部標為已讀與未讀篩選 | findings「Phase 9 的未結項目」；交接 P06「風險」 | 改善 | 小 | 未查證是否已修。 |
| IMP-30 | 回覆地址（可註冊網域）與可疑寄件者（子網域）兩種網域比較不一致 | 交接 P09「風險」；findings | 改善 | 小 | 規格 10.8 第 2 點與 5.11 第 1 點各自定義，現況合規；要統一就要改規格。 |
| IMP-31 | 外觀的細節：閱讀頁捲軸與 WPF 的細捲軸不同；長清單的捲軸拇指縮到約 8 DIP；圖示按鈕樣式在兩處重複定義；垃圾桶的未讀計數；只寄給密件副本的郵件顯示「(No recipients)」 | 交接 P02、P05「風險」 | 改善 | 小 | 未查證是否已修。 |
| IMP-32 | 待寄匣：窄視窗的版面；捨棄沒有復原 | 交接 P07「風險」 | 改善 | 小 | 規格 8.9 沒有要求捨棄可以復原。 |
| IMP-33 | 啟動時還原上次的檢視 | 交接 P05「風險」 | 改善 | 小 | 規格沒有要求，現況一律從統一收件匣開始。 |
| IMP-34 | 未回覆提醒：撰寫時的選擇不隨草稿保存；新信要等寄件副本同步下來才建立提醒 | 交接 P09「風險」 | 改善 | 小 | 規格 10.5 第 1 點已記載為現行行為。 |
| IMP-35 | 主視窗的列印主機保留上一份文件到下一次列印；清除快取之後，同步的預抓可能在背景重新下載近期的內文 | 交接 P11「風險」 | 改善 | 小 | 記憶體與流量。 |
| IMP-36 | 冗餘與剩餘風險：`ServerQuirks.UnreliableCopyUid` 沒有被讀取；`velopack.log` 不受 `--profile` 隔離 | 交接 P12「風險」 | 改善 | 小 | 前者依規範只提出、不刪除；後者 VR 第 8 節記為剩餘風險（只有初始化訊息）。 |
| IMP-37 | 文件的定稿與同步 | 交接 P14 草稿；在場清單；findings「使用者在場的實測（12-07 午後）」 | 改善 | 小 | Phase 14 交接的結論、驗收與在場清單要定稿。在場清單要補上 Phase 14 的項目與第四節。U02 已由使用者手動確認，但 VR 第 4、10（F10）、11 節、`docs/FEATURE_MATRIX.md` 的 F10 與在場清單第二節第 5 項仍列為待在場。交接 P14 草稿的「風險」沒有列入 GAP-12 與 DEF-04 的限制。 |
| ENV-01 | 安裝程式的安裝、升級與解除安裝；在安裝過的建置以含空白的 `--profile` 執行「下載並重新啟動」 | 交接 P12；VR 第 9、11 節；在場清單第二節第 1 項 | 需要使用者或環境 | 中 | 規格 15.3、15.4；P12-04 的 AC「安裝、升級、解除安裝都實際執行過」只完成可攜版的部分。會在電腦上建立開始功能表與解除安裝的項目。 |
| ENV-02 | 乾淨的 Windows 環境：安裝、首次啟動、新增帳號、收寄信與升級 | 交接 P12；VR 第 9、11 節；在場清單第二節第 7 項 | 需要使用者或環境 | 中 | P12-07 的 AC（U05）；環境由使用者決定（Windows 沙箱或虛擬機）。 |
| ENV-03 | 明確執行的前景測試 | 在場清單第二節第 2 項；交接 P13、P14 草稿 | 需要使用者或環境 | 中 | J01 ～ J08（`KeyboardJourneyTests`）、J03 的鍵盤路徑、`ShellKeyboardTests`、`OperationKeyboardTests`、`OperationMouseTests`、`DraftCardJourneyTests`、`FolderManagementJourneyTests` 的 2 個、C03、Ctrl+,、`PrintHostTests`、`ContactsJourneyTests` 的 F6、`CalendarJourneyTests` 的純鍵盤，以及 Phase 14 需要前景的拖曳與鍵盤（定稿時補上）。規格 2.5 第 3 點只有這些旅程涵蓋。 |
| ENV-04 | 真實 Gmail 的寫入 | 交接 P06、P11、P12；在場清單第二節第 3 項 | 需要使用者或環境 | 中 | 通知的「標為已讀」「封存」與復原；還原設定檔的重新登入與恢復核對；本機封存上傳到測試標籤；封存、垃圾桶、移動、永久刪除；標籤的建立、更名、刪除；草稿衝突（M15）；附件的實際下載。 |
| ENV-05 | Google 通訊錄與行事曆的真實帳號；Phase 14 的行事曆編輯與邀請收送 | 交接 P13；交接 P14 草稿；在場清單第二節第 3 項 | 需要使用者或環境 | 中 | 需要使用者同意額外的授權範圍；伺服器是否代寄邀請（能力描述）沒有以真實帳號驗證。 |
| ENV-06 | Windows 整合與系統通知的實機走查 | 交接 P11 ～ P14；在場清單第二節第 4、8 項 | 需要使用者或環境 | 小～中 | 系統匣與徽章、關閉時縮到系統匣、第二次啟動、`mailto:` 與預設郵件程式（`DefaultMailProgramSystemTests`）、開機啟動、新郵件通知（`NotificationSystemTests`）、行事曆提醒的通知與稍後提醒、勿擾、改變時區與睡眠之後的重新計算。 |
| ENV-07 | 畫面與輸入的在場確認 | 交接 P07、P08、P11 ～ P13；在場清單第二節第 5 項 | 需要使用者或環境 | 中 | U03 在 100% ～ 200% 縮放下的版面；日期選擇器的語言；在設定的飛出視窗中以中文輸入法輸入保護詞；截圖審查（設定中心各頁、需要處理中心、診斷、儲存空間、備份與還原、附件預覽、列印結果、多視窗、邀請卡片在三種主題、帳號設定的通訊錄與行事曆區段、行事曆的端對端截圖）；螢幕開著時重跑 WebRegion 的 11 個像素測試；沒有在真實視窗操作過的功能（診斷匯出、清除與重建的取消、移除帳號、還原核對、需要處理中心的略過）。 |
| ENV-08 | 混合 DPI 的兩台螢幕 | 交接 P01、P11；VR 第 4 節 U03 | 需要使用者或環境 | 小 | 規格 13.9 第 4 點的換算是假設（這台電腦只有一台螢幕）。 |
| ENV-09 | Microsoft 帳號：郵件與通訊錄 | 交接 P04、P13；VR 第 4 節 M14 | 需要使用者或環境 | 中 | 租用戶阻擋。Graph 的 `contacts/delta`、`If-Match` 與欄位上限的行為來自文件以外的資料。F02 標為待環境。 |
| ENV-10 | Claude（Anthropic）的真實端點 | 交接 P10；VR 第 4 節 A01 ～ A08 | 需要使用者或環境 | 小 | 有金鑰時比照 `LocalModelSmokeTests` 加一個煙霧測試（F27）。 |
| ENV-11 | iCloud、Fastmail、Yahoo 的 CardDAV 與 CalDAV，以及其他 IMAP 供應者的實帳 | 交接 P04、P13 | 需要使用者或環境 | 中 | 沒有測試帳號。 |
| ENV-12 | 對外的 DNS 查詢 | 交接 P13 在場清單第 6 項 | 需要使用者或環境 | 小 | `WindowsDnsServiceLookup` 對真實的 SRV 與 TXT 紀錄。 |
| ENV-13 | 真實的螢幕助讀程式；系統層級的即時切換（對比主題、淺深色、強調色、動畫）；中文顯示語言的電腦上的參數錯誤視窗 | 交接 P02「風險」 | 需要使用者或環境 | 小 | 自動化只驗證了 UI Automation 的名稱與注入的來源。 |
| ENV-14 | 真實伺服器的特例 | 交接 P04、P06「風險」 | 需要使用者或環境 | 小 | `[ALERT]`、需要應用程式密碼、連線數上限的錯誤文字；使用者標籤是否推進 MODSEQ；SERVERBUG 與 OVERQUOTA。測試伺服器無法產生這些情況。 |
| ENV-15 | OAuth：郵件的重新授權一併要求已授予的範圍 | 交接 P13「後續」 | 需要使用者或環境 | 小 | 規格 4.5 第 6 點寫明「待以真實帳號驗證之後再改」。 |
| ENV-16 | 待使用者決定的三個問題 | 交接 P12「待使用者決定的問題」；在場清單第一節 | 需要使用者或環境 | 小 | 安裝程式在哪裡驗證；`1.0.0-rc.1` 何時改為 `1.0.0`、更新來源放在哪裡；驗證資料夾中含權杖與郵件的副本是否刪除。 |
| ENV-17 | Phase 11「Main 的決定」八點請使用者過目 | 交接 P11「與原計畫不同之處」 | 需要使用者或環境 | 小 | 交接寫明要在 Phase 結束時一併提出，在場清單目前沒有列入。其中 Ctrl+P（IMP-09）與「取消列印不通知」已寫進規格 13.10。 |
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
| DONE-15 | 效能後續計畫第 1、2 點：無負載重跑、發行預設預先編譯 | 效能報告「後續計畫」 | 已完成 | — | VR 第 6 節（2026-12-08 16:5x ～ 17:49）；`docs/OPERATIONS.md` 的發行預設 ReadyToRun。 |
| DONE-16 | 沒有被任何帳號參照的機密檔案不會被清理 | 交接 P03「風險」 | 已完成 | — | 交接 P04「風險」記載帳號移除流程依 DPAPI 機密儲存的檔名列舉清理；有其他機密儲存時要在 `ISecretStore` 加入列舉。 |
