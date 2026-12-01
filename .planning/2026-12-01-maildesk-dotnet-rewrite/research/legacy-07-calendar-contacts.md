# Legacy 盤點 07：郵件內會議邀請、行事曆、聯絡人（App 端）

- Legacy 基準：master `7a8ab27`（app 2.0.0）。以下路徑皆相對於 Legacy 根目錄 `E:/public/project/mailspring/mailspring`。
- 範圍：App 端（TypeScript/React）。C++ 同步引擎的 CalDAV/CardDAV/Google People/Graph 同步行為見另一份報告，本文只在契約交界處引用。
- 標記：**[碼]** = 程式碼已確認；**[推]** = 由程式碼推論；**[未確認]** = 無法從 App 端程式碼確認（多半在引擎端）。
- 規模參考 [碼]：`events` 約 1.9K 行、`main-calendar` 約 13K 行、`contacts` 約 3.4K 行（含 spec 為 22K 行）；`app/src/ics-event-helpers.ts` 2262 行、`calendar-utils.ts` 734 行。行事曆是 Legacy 中最新、測試最密的子系統（`app/spec/` 下約 60 個 calendar/ics 相關 spec）。

---

## 1. 郵件內的會議邀請（`events` 套件）

**結論：Legacy 的邀請卡片是「以 ICS 附件為輸入、以使用者同步中的行事曆副本為主」的完整 iTIP 客戶端（REQUEST/CANCEL/REPLY/COUNTER 四種 METHOD、衝突提示、提議新時間、找最新版本），但它高度依賴行事曆資料表；若 MailDesk 先不做行事曆，可以只取「解析＋卡片＋寄 REPLY」的子集，工作量約為 Legacy 的 1/4。**

### 1.1 偵測 ICS

| 項目 | 行為 | 證據 |
|---|---|---|
| 偵測來源 | 只看 `message.files`（附件清單）：先找檔名 `.ics`，再找 `contentType === 'text/calendar'`，最後 `.vcs` | [碼] `app/internal_packages/events/lib/ics-attachment.ts:3-9` |
| inline `text/calendar` MIME part | App 端沒有獨立處理；能否顯示取決於引擎是否把該 part 存成 File 列 | [未確認]（引擎端） |
| 重複附件隱藏 | 同一封信常以多種 MIME 型別附上同一份 ICS；與最佳 ICS **大小相同** 且型別為 `application/ics`/`text/calendar` 的附件都從附件列表移除 | [碼] `app/internal_packages/events/lib/main.tsx:23-35` |
| 掛載位置 | `EventHeaderContainer` 註冊為 `message:BodyHeader`，顯示於郵件本文上方 | [碼] `events/lib/main.tsx:16-19,39` |
| 讀檔 | 從附件磁碟路徑讀 UTF-8；尚未下載則等 `componentDidUpdate` 重試 | [碼] `events/lib/event-header.tsx:343-353,333-341` |
| `.vcs`（vCalendar 1.0） | 會被選為附件，但以 ical.js 解析；1.0 格式多半解析失敗後靜默不顯示 | [推] `ics-attachment.ts:7`、`event-header.tsx:356-364` |
| 收到邀請時刷新行事曆 | 主視窗監聽 DB 變更，新到（`rulesReady`）且含 ICS 的郵件觸發該帳號 `sendSyncCalendarNow`，每帳號每分鐘最多一次（throttle） | [碼] `events/lib/invitation-calendar-refresh.ts:17-51`、`events/lib/main.tsx:41-46` |

### 1.2 解析與 METHOD 正規化

- 解析統一走 `CalendarUtils.parseICSString`（ical.js），並在此處先決定所有 TZID 的時區解析順序：tzdata 已知名稱（含 Windows 名稱）→ 檔案內 VTIMEZONE → floating。[碼] `app/src/calendar-utils.ts:116-132`
- METHOD：只認 `reply`/`cancel`/`counter`，**其餘（含 PUBLISH、ADD、REFRESH、DECLINECOUNTER、缺省）一律當 `request`** 呈現（有 RSVP 按鈕）。[碼] `event-header.tsx:367-372`
- 讀取的欄位：SUMMARY、DTSTART/DTEND（含 DATE 全天）、RRULE（產生「每週一、三」之類摘要）、LOCATION（URL 與 `tel:` 轉為連結）、ORGANIZER（CN→EMAIL 參數→URI）、ATTENDEE（PARTSTAT/ROLE/email）、RECURRENCE-ID、SEQUENCE、DTSTAMP、STATUS、COMMENT（COUNTER 用）、UID。[碼] `event-header.tsx:80-107,112-150,157-164`、`calendar-utils.ts:602-624`
- **DESCRIPTION 不顯示在卡片上**（卡片沒有備註區）。[碼] `event-header.tsx:601-655`（render 未使用 description）

### 1.3 卡片畫面

| 區塊 | 內容 | 證據 |
|---|---|---|
| 標題列 | SUMMARY（CANCEL 時加刪除線樣式）、「View in Calendar」（行事曆有副本時）、下載 .ics 按鈕（因附件已被隱藏，這是唯一存檔途徑） | [碼] `event-header.tsx:611-629` |
| 時間 | 轉換到**使用者時區**後一行顯示並附時區縮寫：「Fri, Sep 4, 2–3PM CDT」；跨日、全天、多日全天各有格式；Windows 時區名以 `windows-iana` 轉 IANA，`Z` 視為 UTC | [碼] `event-header.tsx:167-210` |
| 重複摘要 | 僅能描述單純 FREQ/INTERVAL 與 WEEKLY+BYDAY，其他（如每月第二個週二）只顯示「Repeats」；附 COUNT/UNTIL | [碼] `event-header.tsx:112-150` |
| 地點 | 連結化 URL/tel | [碼] `event-header.tsx:80-107,635-637` |
| 與會者清單 | **卡片上不列出與會者**（只用於判斷「我」與回覆者狀態） | [碼] `event-header.tsx:601-655` |
| 衝突提示 | 只在 REQUEST 且我尚未回 Yes/No 時顯示「Conflicts with …」；檢查的時段是**下一個發生**（系列）或事件本身；排除唯讀日曆、側欄隱藏的日曆、他人擁有的日曆、全天事件、TRANSP:TRANSPARENT、CANCELLED、我已拒絕者；半開區間避免背對背會議誤報 | [碼] `event-header.tsx:516-529,683-713`、`events/lib/rsvp-target.ts:105-154`、`app/src/ics-event-helpers.ts:2186-2262` |
| 提議新時間 | 衝突區內「Propose a new time」連結（我是來賓且日曆上有可寫副本時） | [碼] `event-header.tsx:705-731` |
| 較新版本提示 | 「This invitation was updated/cancelled after this email was sent. View the update」 | [碼] `event-header.tsx:657-670` |
| 回覆信（METHOD:REPLY） | 顯示「X accepted / declined / said maybe」或 delegated/completed | [碼] `event-header.tsx:848-885` |
| 取消信（METHOD:CANCEL） | 「This event has been cancelled by X」；若我的副本落後（伺服器未套用取消）且非單一發生，顯示「Remove from <日曆>」→ `DestroyEventTask` | [碼] `event-header.tsx:887-914` |
| COUNTER（我是主辦） | 顯示被取代的原時間（刪除線）、對方 COMMENT、「Use this time」；不符條件時說明原因（不是我主辦、提議者非來賓、系列提議未指定發生、日曆不可寫） | [碼] `event-header.tsx:735-846`、`rsvp-target.ts:274-326` |

### 1.4 「顯示哪一份」與最新版本

- 同一 UID 可能在我的日曆、會議室日曆、同事日曆都有副本；`resolveRSVPTarget` 只在**確定是我的**時才選定目標，否則回報 `not-on-a-calendar` / `read-only` / `not-ours` / `ambiguous`。判斷「我的」：伺服器 DAV:owner（`Calendar.ownership`）優先，否則日曆名稱等於帳號位址或別名；系列取 master 列而非例外列。[碼] `rsvp-target.ts:35-93`、`calendar-utils.ts:626-655`
- 畫面預設顯示**同步中的日曆副本**，除非副本落後於郵件（`copyIsBehind`：iCloud/Yahoo 不會自動套用外部主辦人寄來的更新）。比較依 RFC 5546 的 SEQUENCE→DTSTAMP，且只在「來賓看得到的差異」（時間、RRULE、EXDATE/RDATE、STATUS、標題、地點）時才算落後；Graph 副本無 SEQUENCE，永不落後。[碼] `events/lib/invitation-versions.ts:39-99`、`event-header.tsx:476-487`
- 找更新版：以「同寄件者、主旨含標題」全文搜尋同帳號其他郵件，必要時觸發下載本文，再把所有 REQUEST/CANCEL 的 VEVENT 按系列與各 RECURRENCE-ID 取最新組裝（處理 Google「只寄移動的那一次」、以 EXDATE 表示取消等差異）。[碼] `invitation-versions.ts:124-216`（`newestInvitation`）、`:223-245`、`event-header.tsx:422-473`

### 1.5 RSVP 流程（接受／暫定／拒絕）

`AnswerSection` 三鍵 → `_onRSVP(status)`。[碼] `event-header.tsx:916-937,1020-1070`

| 步驟 | 行為 | 證據 |
|---|---|---|
| 0. 前置 | 我必須在 ATTENDEE 中（依帳號主位址與別名比對）；寄給群組／通訊群組的邀請顯示「沒有可給的 RSVP」 | [碼] `event-header.tsx:917-928`、`calendar-utils.ts:615-624`、`app/src/flux/stores/account-store.ts:307-319` |
| 1. 寄給誰 | **郵件附件中**的 ORGANIZER email（不用日曆副本的，因 Google 會把共享日曆副本的 ORGANIZER 改寫成 `@group.calendar.google.com`）；iCloud 的 relay 位址 `…@imip.me.com` 照用；無有效主辦人則錯誤對話框 | [碼] `event-header.tsx:1024-1034,152-164` |
| 2. 規劃日曆寫入 `planRSVPWrite` | 有目標副本：更新我的 PARTSTAT（若邀請只針對單一發生，只改該 RECURRENCE-ID 的 VEVENT，沒有就把郵件的 VEVENT 當例外嵌入；副本落後則以郵件版本覆蓋）。無副本且狀態為 ACCEPTED/TENTATIVE、且主辦人不是自己：在選定日曆**建立新副本**（去掉 METHOD、補 Yahoo TRANSP 屬性）。拒絕不會新增 | [碼] `rsvp-target.ts:185-272`、`app/src/ics-event-helpers.ts:1892-1957,1699-1703,1972-1993` |
| 3a. Gmail 且為更新 | 只寫入行事曆（`SyncbackEventTask.forAnswering`），**不寄 REPLY**（Google 自己通知主辦人，避免重複） | [碼] `event-header.tsx:1037-1044`、`app/src/flux/tasks/event-rsvp-task.ts:146-152` |
| 3b. 其他 | 寄 iTIP REPLY（`EventRSVPTask.forReplying`）＋若有規劃則同時寫入行事曆 | [碼] `event-header.tsx:1046-1070,1091-1103` |
| REPLY 內容 | 以「日曆副本（若為整個系列且副本不落後）或郵件 ICS」為底；VCALENDAR 設 `METHOD:REPLY`、`PRODID:-//Mailspring//Calendar//EN`（Google 會丟棄帶自家 PRODID 的 REPLY）；**每個 VEVENT** 只留我自己的 ATTENDEE、設 PARTSTAT、移除 RSVP 參數；ORGANIZER、UID、SEQUENCE、DTSTART 等保留；主旨 `Accepted: <summary>`；不支援附註（REPLY 無 COMMENT） | [碼] `event-header.tsx:582-587`、`event-rsvp-task.ts:58-118` |
| 實際 MIME 組成與寄送 | 由引擎完成（task 只帶 `to`、`subject`、`ics`、`method`） | [未確認]（引擎 `TaskProcessor`） |
| 記錄答案 | 成功後寫入郵件 metadata `event-rsvp` = `{status, time}`；卡片顯示「metadata 時間晚於 DTSTAMP 則用 metadata，否則用 ICS PARTSTAT」→ 讓「只寄信、沒有日曆副本」時按鈕也有狀態 | [碼] `event-rsvp-task.ts:154-178`、`event-header.tsx:940-948` |
| 不可復原 | RSVP 不進 undo（iTIP 無法撤回） | [碼] `event-header.tsx:1090`、`syncback-event-task.ts:133-145` |
| 衝突重試 | 寫入遇 `etag-conflict` 時，取伺服器最新副本重做一次 PARTSTAT 修改（最多一次，等待 30 秒） | [碼] `app/src/flux/tasks/syncback-event-task.ts:238-309` |
| 目的地說明 | 卡片下方說明「Saved to X」/「Yes or Maybe adds it to [下拉選日曆]」/「只會寄信給主辦人」及原因 | [碼] `event-header.tsx:951-1018` |

### 1.6 更新／取消／時區

- **更新（新版 REQUEST）**：靠 1.4 的版本組裝與 `copyIsBehind`；回覆落後副本時，以邀請版本覆蓋副本（同 Thunderbird）。[碼] `rsvp-target.ts:198-256`
- **取消（CANCEL）**：只顯示並提供「從日曆移除」（副本落後時）；不自動刪除。[碼] `event-header.tsx:887-914`
- **時區**：顯示一律轉為使用者時區（`DateUtils.timeZone`）；TZID 解析見 `calendar-utils.ts:116-216`（Windows 名稱用 `windows-iana`；Outlook 顯示名稱如「(UTC-06:00) Central Time」與「Customized Time Zone」無法對應時走檔內 VTIMEZONE）。[碼]

### 1.7 不支援／限制

| 項目 | 狀態 | 證據 |
|---|---|---|
| inline text/calendar（非附件） | 取決於引擎 | [未確認] |
| vCalendar 1.0 `.vcs` | 實質不支援 | [推] |
| METHOD:PUBLISH/ADD/REFRESH/DECLINECOUNTER 的專屬處理 | 無，當 REQUEST | [碼] `event-header.tsx:367-372` |
| 代表群組回覆、委派（DELEGATED）送出 | 不支援 | [碼] `event-header.tsx:917-928` |
| RSVP 附註 | 不支援（只有 COUNTER 可附 COMMENT） | [碼] `event-rsvp-task.ts:58-118,120-144` |
| 卡片列出與會者／描述 | 不顯示 | [碼] `event-header.tsx:601-655` |
| 衝突檢查涵蓋未同步到本機的日曆 | 不涵蓋（只查本機 Event 表） | [碼] `rsvp-target.ts:119-126` |
| 系列中「這次與之後」的回覆 | 不支援（只有單一發生或整個系列） | [碼] `app/internal_packages/main-calendar/lib/core/recurring-event-dialog.ts:3` |

### 1.8 「不做完整行事曆，只做邀請卡片＋RSVP」的最小功能集合

| # | 功能 | 必要性 | 依賴 |
|---|---|---|---|
| M1 | 從附件（與 inline text/calendar part）偵測 ICS，並隱藏重複附件 | 必備 | MIME 解析 |
| M2 | iCalendar 解析＋時區解析（IANA/Windows/檔內 VTIMEZONE） | 必備 | iCal 函式庫、TZ 對照 |
| M3 | 卡片：標題、時間（轉本地時區）、地點連結、重複摘要、主辦人、METHOD 狀態（REQUEST/CANCEL/REPLY） | 必備 | M2 |
| M4 | 判斷「我」（主位址＋別名）、找 ORGANIZER | 必備 | 帳號／別名 |
| M5 | 寄 iTIP REPLY（只留我自己的 ATTENDEE，覆寫 PRODID，主旨前綴），寄給郵件中的 ORGANIZER | 必備 | SMTP 送信、text/calendar; method=REPLY 的 MIME |
| M6 | 本地記錄我的答案（郵件 metadata）讓按鈕保持狀態 | 必備 | 本地 metadata |
| M7 | 新版本/取消提示（同 UID 依 SEQUENCE/DTSTAMP 比較同串或同寄件者郵件） | 建議 | 郵件搜尋 |
| — | 以下需要行事曆資料才有意義：衝突提示、加入日曆、寫回 PARTSTAT、Gmail 只寫日曆不寄信、COUNTER 套用、View in Calendar | 延後 | 行事曆同步 |

> 注意 [推]：Gmail 帳號在「沒有行事曆寫入」時仍會走 3b 寄 REPLY（Legacy 只在有可寫副本時才跳過寄信），所以 M5 單獨存在時行為與 Legacy 的無副本路徑一致，不會漏通知。

---

## 2. 行事曆功能全集（`main-calendar` 套件）

**結論：Legacy 行事曆已是可用的日/週/月檢視＋側邊議程＋事件面板編輯器，支援 CalDAV/Google/Graph 讀寫、拖曳、鍵盤、搜尋、提醒通知與 RSVP/提議時間；主要缺口是重複規則只有 5 種、只能「僅此一次／全部」、不自己寄邀請、時區清單過短、不能建立日曆。**

| 功能 | 完成度 | 說明 | 證據 |
|---|---|---|---|
| 進入點 | 已完成 | 主視窗的 root sheet「Calendar」（非獨立視窗），NavRail 項目、Window 選單 `application:show-calendar` | [碼] `main-calendar/lib/main.tsx:86-121`、`package.json`（windowTypes 僅 default） |
| 日／週／月檢視 | 已完成 | `CalendarView = DAY/WEEK/MONTH`，選擇存於 config；舊版的 Agenda 檢視已改為側邊面板 | [碼] `core/calendar-constants.ts`、`core/mailspring-calendar.tsx:174-178,619-631` |
| 議程（Agenda） | 已完成 | 右側可開關、可調寬的議程面板；點選事件時切換為事件面板 | [碼] `core/agenda-panel.tsx:46-225`、`mailspring-calendar.tsx:245,499-525,1531-1590` |
| 郵件側欄行事曆 | 已完成 | 郵件串側欄可切換為「Calendar」面板，顯示議程；開啟含邀請的郵件時自動顯示該事件（「In this email」） | [碼] `main-calendar/lib/sidebar-calendar-panel.tsx:55-68`、`core/agenda-panel.tsx:172` |
| 年檢視 | 未建置 | | [碼] `plans/calendar-open-gaps.md:41` |
| 導覽 | 已完成 | 今天（mod+t）、上/下一段（mod+←/→；無選取時方向鍵亦可）、迷你月曆、月檢視捲動 | [碼] `main-calendar/keymaps/*.json`、`lib/calendar-menu-commands.tsx:23-57`、`core/calendar-sidebar.tsx` |
| 多日曆 | 已完成 | 側欄依帳號分組列出日曆、核取方塊顯示/隱藏（`mailspring.disabledCalendars`），帳號可摺疊 | [碼] `core/calendar-source-list.tsx` |
| 顏色 | 部分 | 顏色優先序：`calendar.colors.<id>` 使用者設定 → 伺服器同步顏色 → 依 id 雜湊色；但**沒有任何地方寫入使用者顏色**，`CalendarColorPicker` 元件未被使用（死碼） | [碼] `core/calendar-helpers.tsx:70-90,178-194`、`core/calendar-color-picker.tsx`（全專案無引用） |
| 建立事件 | 已完成 | 雙擊/右鍵空白處（30 分鐘對齊；全天列與月格為整天）、拖曳框選、工具列「New Event」、快速新增（自然語言「Coffee next Monday at 9AM」，chrono 解析） | [碼] `mailspring-calendar.tsx:784-881,1157-1183`、`lib/quick-event-popover.tsx:9-81` |
| 事件面板欄位 | 已完成 | Title、Time（日期＋時間挑選器）、All day、Time zone（顯示「你的時間」）、Repeat、Invitees（聯絡人自動完成）、Location（「Add Location or Video Call」）、Notes、Calendar（新事件可選）、Show as（Busy/Free）、Alerts（多筆） | [碼] `core/event-panel.tsx`（標籤見 :760-1356）、`core/calendar-helpers.tsx:704-739` |
| 編輯權限 | 已完成 | 我主辦：全部欄位；來賓：時間（變成提議）、Show as、提醒；唯讀日曆：不可改 | [碼] `core/calendar-helpers.tsx:729-743` |
| 暫存變更（Unsent change） | 已完成 | 有來賓、系列、或提議時，編輯先暫存在面板，按「Send update / Send invitations / Send proposal」才送；離開時對話框詢問 | [碼] `core/unsent-change.ts:14-196`、`core/unsent-change-dialog.ts`、`core/calendar-helpers.tsx:757-769` |
| 刪除 | 已完成 | Delete 鍵/選單/右鍵；依角色顯示「刪除」或「拒絕並移除」、主辦人刪除提示「來賓會收到取消」；多選、跳過唯讀 | [碼] `core/recurring-event-dialog.ts:58-155`、`core/recurring-event-actions.ts:528-610` |
| 重複事件規則 | 部分 | 只提供 none/daily/weekly/monthly/yearly（純 `FREQ=`），**無 INTERVAL、星期、COUNT、UNTIL、自訂**；讀取時以 FREQ 對應選項，改選項會覆寫整條 RRULE（丟失原有 BYDAY 等） | [碼] `core/repeat-selector.tsx:3-51`、`core/event-panel.tsx:393,520-522,633-637`、`plans/calendar-open-gaps.md:21-22` |
| 重複事件顯示 | 已完成 | 完整 RRULE/RDATE/EXDATE/內嵌例外展開（ical.js iterator），含濫用防護的迭代上限 | [碼] `app/src/ics-event-helpers.ts:105-199,2042-2140` |
| 重複事件編輯範圍 | 部分 | 只有「This occurrence only / All occurrences」；**沒有「此次及之後」**（THISANDFUTURE 只用於讀取） | [碼] `core/recurring-event-dialog.ts:3,15-56` |
| 單次例外 | 已完成 | 例外以內嵌 VEVENT（RECURRENCE-ID 用 UTC 或 DATE）寫回同一 resource；重編既有例外為 upsert | [碼] `app/src/ics-event-helpers.ts:879-989` |
| 移動整個系列 | 已完成 | 以被拖動那一次的位移平移 master，並同步平移 EXDATE/RDATE/UNTIL/例外 RECURRENCE-ID；換時區時保持牆上時間 | [碼] `ics-event-helpers.ts:1058-1259` |
| 刪除單次 | 已完成 | 一般發生加 EXDATE；已是例外者移除內嵌 VEVENT 並以其 RECURRENCE-ID 加 EXDATE（不可對例外列發 DELETE，否則整個系列被刪） | [碼] `recurring-event-actions.ts:574-610`、`ics-event-helpers.ts:1340-1377` |
| 與會者 | 已完成 | 加入/移除來賓（保留未見參數如 CUTYPE=RESOURCE）、有來賓時自動寫 ORGANIZER 並把主辦人設為 ACCEPTED 的 ATTENDEE；顯示各來賓狀態圖示、Optional/Organizer 標籤 | [碼] `ics-event-helpers.ts:1415-1547`、`core/attendee-status.tsx`、`core/event-panel.tsx:1029-1086` |
| 邀請寄送 | 部分 | **App 與引擎都不寄 iMIP REQUEST/CANCEL**；只寫進事件，由伺服器排程（Google 有；其他 CalDAV 未驗證；引擎只寄 REPLY 與 COUNTER）。每次主辦人修訂遞增 SEQUENCE | [碼] `plans/calendar-open-gaps.md:23-29`、`ics-event-helpers.ts:652-678` |
| 提醒（VALARM） | 已完成 | 預設：計時事件 -10 分、全天無；9 個預設選項＋自訂顯示；Outlook/Graph 最多 1 筆、其他 5 筆；「無提醒」以 `ACTION:NONE` 佔位（避免 Google 套預設）；修改提醒不遞增 SEQUENCE | [碼] `core/alert-selector.tsx:5-79`、`ics-event-helpers.ts:1549-1693`、`recurring-event-actions.ts:351-372` |
| 提醒通知 | 已完成 | 主程序計時，原生通知（標題、時間、地點），點擊開啟事件；預查 29 天；已觸發記錄於 `calendar.firedAlerts` 避免重載重複；設定 `core.notifications.enabledForCalendarAlerts`；**無 snooze** | [碼] `main-calendar/lib/calendar-alerts.ts:27-35,155-232` |
| 全天事件 | 已完成 | DATE 值、DTEND 為隔日（exclusive）；切換全天時取整天/9–10AM；全天預設 Free | [碼] `ics-event-helpers.ts:225-258`、`core/calendar-helpers.tsx:771-790`、`core/show-as-selector.tsx:6-13` |
| 時區 | 部分 | 事件可指定 TZID（寫入 TZID＋自產 VTIMEZONE）；顯示為使用者時區並在面板標「你的時間」；**可選時區只有約 23 個常用時區＋事件原時區＋本機時區**（例如沒有 Asia/Taipei 於清單中，除非為本機時區）；無第二時區欄 | [碼] `core/timezone-selector.tsx:5-32`、`core/event-panel.tsx:629`、`calendar-utils.ts:217-260` |
| 拖曳 | 已完成 | 移動、調整起/訖；週/日檢視 15 分鐘對齊，全天列與月檢視以天對齊；計時↔全天互拖；來賓拖曳變提議 | [碼] `core/calendar-drag-types.ts:11-130`、`mailspring-calendar.tsx:1010-1412` |
| 鍵盤 | 部分 | Alt+方向鍵移動選取事件、方向鍵切換事件、Delete；**Enter 不開啟事件、New Event 無預設快捷鍵** | [碼] `keymaps`、`mailspring-calendar.tsx:1191-1345`、`plans/calendar-open-gaps.md:30-31` |
| 搜尋 | 已完成 | 標題列搜尋框，Event FTS（title/description/location/participants），排除隱藏日曆，前 10 筆 | [碼] `core/event-search-bar.tsx:69-79`、`app/src/flux/models/event.ts:63-65` |
| 備註格式 | 部分 | Google 的 HTML 描述被壓平為純文字，僅裸 URL 轉連結 | [碼] `plans/calendar-open-gaps.md:32-35`、`core/calendar-helpers.tsx:667` |
| 視訊會議連結 | 已完成 | 從地點/描述擷取 Zoom/Meet/Teams 等 22 種網域 | [碼] `calendar-utils.ts:686-734` |
| RSVP（在行事曆內） | 已完成 | 面板內回覆；系列先問僅此一次/全部；與郵件卡片共用 `recordAndSendRSVP` | [碼] `core/calendar-rsvp.ts:81-188` |
| 提議新時間（來賓） | 已完成 | `ProposeTimePopover` 或面板改時間 → 寄 COUNTER（只留我的 ATTENDEE、PARTSTAT=TENTATIVE、可附 COMMENT），本地不改 | [碼] `core/calendar-rsvp.ts:202-271,368-390`、`app/src/components/propose-time-popover.tsx:45-57`、`ics-event-helpers.ts:1705-1785` |
| 接受提議（主辦） | 已完成 | 面板列出各來賓最新 COUNTER（從收件匣讀），「Use this time」；郵件卡片亦可 | [碼] `core/calendar-rsvp.ts:281-366`、`event-header.tsx:798-846` |
| 從郵件建立事件 | 未建置 | 只有「邀請加入日曆」與「View in Calendar」；沒有「把這封信變成事件」 | [碼] `openNewCalendarEvent` 只有快速新增呼叫（`quick-event-popover.tsx:42`） |
| Undo/Redo | 已完成 | 時間/屬性編輯可復原；Google 對較低 SEQUENCE 回 409，故 undo 會拉齊 SEQUENCE 並補回被新增的 override | [碼] `syncback-event-task.ts:157-220`、`ics-event-helpers.ts:680-752` |
| 手動刷新 | 已完成 | mod+shift+r → `sendSyncCalendarNow` | [碼] `keymaps`、`mailspring-calendar.tsx:1450-1452` |
| 建立日曆、分享、ICS 匯入/匯出、工作（VTODO）、free/busy、工作時間、列印 | 未建置 | | [碼] `plans/calendar-open-gaps.md:39-42` |
| 獨立視窗 | 未建置 | 行事曆僅為主視窗 sheet | [碼] `main-calendar/package.json` |
| 已知 Bug | — | 來賓刪除整個系列不通知任何人（Google 不轉達）；伺服器拒絕但 etag 未變（409/400/403）時本地保留被拒的變更 | [碼] `plans/calendar-open-gaps.md:8-17` |

---

## 3. 行事曆資料模型與同步契約（App 端）

**結論：App 端模型極薄——Event 列只存「整份 ICS 原文＋少數索引欄位」，occurrence 完全在 App 端即時展開；所有寫入都是「整份 ICS 重寫後 PUT 回同一 resource」，SEQUENCE/DTSTAMP/VTIMEZONE 的正確性由 App 端負責。**

### 3.1 模型欄位

**Event**（`app/src/flux/models/event.ts:8-132`）[碼]

| 欄位 | JSON key | 可查詢 | 說明 |
|---|---|---|---|
| `id`, `accountId` | （Model 基底） | ✓ | |
| `calendarId` | `cid` | ✓ | |
| `ics` | `ics` | | 整份 VCALENDAR（master＋內嵌例外＋VTIMEZONE） |
| `icsuid` | `icsuid` | ✓ | UID，master 與例外共用 |
| `recurrenceId` | `rid` | ✓ | master 為空字串；例外列為 RECURRENCE-ID |
| `status` | `status` | ✓ | TENTATIVE/CONFIRMED/CANCELLED |
| `recurrenceStart` / `recurrenceEnd` | `rs` / `re` | ✓ | unix 秒；一次性事件為起訖，系列為**整個系列跨度**（引擎計算）供範圍查詢 |
| `title`, `participants` | — | | 非 attribute；`displayTitle()`、`participantForMe()`、`masterEventUID()` 全專案無呼叫（死碼，且引入 chrono-node） |
| FTS | — | | `searchable=true`，searchFields `title/description/location/participants`（索引由引擎維護 [未確認]） |

**Calendar**（`app/src/flux/models/calendar.ts:17-63`）[碼]：`name`、`description`、`readOnly`（`read_only`）、`ownership`（`owner`：'mine'|'other'|''，DAV:owner）、`path`（collection href，Google 內含日曆位址）、`color`、`order`。

**App 端衍生的 `EventOccurrence`**（不入庫）：`id`（`<eventId>-e<start>`）、`startDate/endDate`（CalendarDate）、計時者另有 `start/end`、`title/location/description`、`isCancelled/isDeclined/isAwaitingMyResponse/isFree/isMine/isException/isRecurring/recurrenceIdStart`、`organizer`、`attendees[]` 等。[碼] `main-calendar/lib/core/calendar-data-source.ts:145-209`、`app/src/calendar-utils.ts:671-684`

### 3.2 ICS 原文與 occurrence 的關係

- 同一 UID 的 master 與所有例外存在**同一個 CalDAV resource**；引擎同步時每一列（master 列與每個例外列）都拿到整份 resource，但 App 端 task 的本地階段只寫自己那一列，因此列與列之間可能暫時不一致；App 以「DTSTAMP 較新者」決定例外取哪份。[碼] `calendar-data-source.ts:492-551`
- 展開：`expandBetween(ics, seriesStart, start, end)` 回傳一次性事件、未移動的例外（以例外本身呈現）、移動過的發生（以新時間呈現），排除 EXDATE；迭代上限依頻率估算（1,000–50,000）。[碼] `ics-event-helpers.ts:2042-2140,105-199`
- 衝突檢查與提醒也是同一套展開。[碼] `ics-event-helpers.ts:2211-2262`、`calendar-alerts.ts:181-184`

### 3.3 範圍查詢

1. `eventsInRangeQuery(start, end, disabled)`：`recurrenceStart/End` 與視窗重疊（四種重疊條件 OR）＋排除隱藏日曆。[碼] `calendar-data-source.ts:295-309`、`calendar-utils.ts:656-669`
2. `CalendarDataSource.buildObservable` 合併查詢結果與日曆屬性（擁有者位址、唯讀）→ `occurrencesForEvents` 展開。[碼] `calendar-data-source.ts:311-328,553-608`
3. `EventRangeSubscription` 對繪製範圍加 margin 天數，只在超出覆蓋範圍時重查（週/日、月、議程各自一份）。[碼] `calendar-data-source.ts:330-371`
4. 邀請卡片用 `nearbyEventsQuery`（同帳號、跨度重疊）。[碼] `rsvp-target.ts:119-126`

### 3.4 寫回任務 payload

| Task | 建構子 | Payload | Undo | 證據 |
|---|---|---|---|---|
| `SyncbackEventTask.forCreating` | event, calendarId, accountId, answer? | 新 `Event`（ics、icsuid、rs/re）；`createdAnswer`（Yahoo 建立時會重設 PARTSTAT，引擎再寫一次） | 不可 | [碼] `syncback-event-task.ts:68-102` |
| `SyncbackEventTask.forUpdating` | event, undoData?, description | 整份新 ics；`undoData`/`newData` = `{ics, recurrenceStart, recurrenceEnd}` 快照 | 有 undoData 即可 | [碼] `syncback-event-task.ts:104-131,157-220` |
| `SyncbackEventTask.forAnswering` | event, answer | 新 ics ＋ `rsvp: {email, status, occurrenceIcs?, retried?, messageId?}` | 不可 | [碼] `syncback-event-task.ts:26-36,133-145` |
| `DestroyEventTask.forRemoving` | events[] | Event 列（引擎依 resource 刪除；例外列會連帶系列） | 不可 | [碼] `destroy-event-task.ts`、`ics-event-helpers.ts:1340-1344` |
| `EventRSVPTask.forReplying / forProposingNewTime` | accountId, to, messageId?, ics, … | `ics`、`icsRSVPStatus`、`to`、`subject`、`method`（REPLY/COUNTER）、`comment` | 不可 | [碼] `event-rsvp-task.ts:19-144` |
| 錯誤鍵 | `etag-conflict`、`ics-incomplete`、`invalid-ics`、`no-calendar`、`not-found` | | | [碼] `syncback-event-task.ts:238-261` |
| 成功後 | 一律 `sendSyncCalendarNow` 取回伺服器最新狀態 | | | [碼] `syncback-event-task.ts:228-233`、`destroy-event-task.ts:37-40` |

App 端在寫回前負責：SEQUENCE（主辦人每次修訂 +1，提醒/來賓自身設定不加）、DTSTAMP（UTC）、VTIMEZONE 與 TZID 一致（`syncVTimezones`）、移除 METHOD、Yahoo 的 `X-YAHOO-USER-STATUS`。[碼] `ics-event-helpers.ts:327-363,652-678,1972-1993`、`recurring-event-actions.ts:169-195`

### 3.5 Provider 差異（App 端可見者）

| Provider | App 端差異 | 證據 |
|---|---|---|
| Google（`gmail`） | 寫入 PARTSTAT 即由 Google 通知主辦人 → 不另寄 REPLY；SEQUENCE 低於伺服器回 409（undo 需拉齊）；保留 PUT 漏掉的 override；ORGANIZER 在次要日曆被改為日曆 id；來賓的系列 TRANSP 被忽略 → 來賓 Show as 直接套單次；無 VALARM 時套用預設提醒（故寫 ACTION:NONE）；伺服器代寄邀請 | [碼] `event-rsvp-task.ts:146-152`、`ics-event-helpers.ts:680-752,1549-1561`、`calendar-helpers.tsx:751-756`、`calendar-data-source.ts:268-288`、`plans/calendar-open-gaps.md:23-27` |
| 一般 CalDAV（iCloud、Yahoo、Fastmail…） | iCloud/Yahoo 不套用外部主辦人郵件更新 → `copyIsBehind`；Yahoo 以 `X-YAHOO-USER-STATUS` 取代 TRANSP、建立時重設 PARTSTAT；無時區資料庫的伺服器需要 VTIMEZONE；伺服器是否代寄邀請未驗證 | [碼] `invitation-versions.ts:72-77`、`ics-event-helpers.ts:1972-1993`、`syncback-event-task.ts:68-72` |
| Microsoft Graph（`office365`/`outlook`） | 引擎把 Graph 事件轉成 ICS 供 App 使用（`GraphICS.cpp` [未確認]）；副本無 SEQUENCE；每事件最多 1 個提醒；Windows 時區名 | [碼] `invitation-versions.ts:72-77`、`alert-selector.tsx:75-79`、`calendar-data-source.ts:524-528` |
| 本機日曆 | App 端**沒有**本機（不同步）日曆的概念；`performLocalSyncbackEvent` 是引擎 task 的「本地階段」而非本機 provider | [碼] 全 App 無 local calendar provider；[未確認] 引擎端 |

---

## 4. 聯絡人功能全集（`contacts` 套件與相關）

**結論：Legacy 聯絡人是「各帳號通訊錄（CardDAV/Google People/Graph）＋從寄出郵件擷取的 Found in Mail」的三窗格管理介面，支援編輯、群組、vCard 匯入匯出；撰寫自動完成走同一張 Contact 表，與管理介面解耦。沒有合併重複、沒有聯絡人詳情中的往來郵件、沒有多通訊錄。**

| 功能 | 完成度 | 說明 | 證據 |
|---|---|---|---|
| 進入點 | 已完成 | 主視窗 root sheet「Contacts」（側欄/清單/詳情三欄），NavRail、Window 選單；非獨立視窗 | [碼] `contacts/lib/main.tsx:58-75,94-148` |
| 視角（Perspective） | 已完成 | `unified`（所有帳號通訊錄）、每帳號 `all`、`group`、`found-in-mail`；「All Contacts」排除 `source='mail'` | [碼] `contacts/lib/Store.ts:101-116,184-211` |
| 來源 | 已完成 | `Contact.source`：`mail`（郵件擷取）、`carddav`、`gpeople`（Google People API）、`graph`（Microsoft Graph） | [碼] `app/src/flux/models/contact.ts:419-423`、`app/src/flux/models/contact-book.ts:19` |
| Found in Mail | 已完成 | 每帳號可停用（`core.contacts.findInMailDisabled`），停用後亦不出現在撰寫自動完成 | [碼] `contacts/lib/FoundInMailEnabledBar.tsx:11-52`、`app/src/flux/stores/contact-store.ts:167-174` |
| 清單與搜尋 | 已完成 | 清單只含 `refs>0 && hidden=false`；搜尋為 JS 端 name/email 子字串比對；排序依地區化顯示名稱（JS `localeCompare`） | [碼] `Store.ts:104-116,148-181` |
| 檢視欄位 | 已完成 | 頭像（Google 非預設相片、vCard PHOTO；iCloud 相片因需驗證而略過）、姓名、暱稱、公司/職稱、Email、電話、網址、地址、生日、關係、備註、群組；快速動作 mailto/tel/網站；底部顯示來源與帳號 | [碼] `contacts/lib/ContactDetailRead.tsx:90-204`、`ContactInfoMapping.ts:21-50,132-143` |
| 編輯 | 已完成（mail 來源唯讀） | 共用 `ContactBase` 表單；依 provider 有上限（Graph：Email 3、電話 5（行動 1/公司 2/住家 2）、地址 3（住家/公司/其他）、網址 1…）；未儲存離開時詢問 | [碼] `ContactInfoMapping.ts:52-60,308-336`、`ContactDetail.tsx:68-80,140-165`、`ContactDetailEdit.tsx` |
| 建立 | 已完成 | 「New Contact」；多帳號時彈出帳號選單；新 vCard 為 3.0 並帶 UID | [碼] `AddContactToolbar.tsx:80-107`、`ContactInfoMapping.ts:573-584` |
| 刪除 | 已完成 | 確認對話框（不可復原）；依帳號分組成多個 `DestroyContactTask` | [碼] `ContactDetailToolbar.tsx:63-92` |
| 群組管理 | 已完成（Graph 無群組） | 側欄建立/重新命名/刪除群組；拖曳聯絡人到群組加入；「Remove from Group」；Graph 帳號不顯示建立群組 | [碼] `ContactPerspectivesList.tsx:83-122,163-175`、`ContactDetailToolbar.tsx:40-50,109,128-137` |
| 匯入 vCard | 已完成（Google 除外） | 選單或拖放 .vcf/.vcard 至清單；多張 vCard 拆分、缺 VERSION 時補 3.0；Graph 帳號轉為 Graph 欄位；Google 帳號拒絕並請使用者到 contacts.google.com；**無去重** | [碼] `VCFImportExport.ts:118-179,213-291`、`ContactList.tsx:162-177`、`main.tsx:84-118` |
| 匯出 vCard | 已完成 | 全部/選取/單筆；拖曳到桌面產生暫存 .vcf；CardDAV 原樣輸出，其他來源合成 vCard 3.0；CRLF | [碼] `VCFImportExport.ts:24-116,181-196`、`ContactList.tsx:104-107`、`ContactListContextMenu.ts:173-182` |
| 合併重複 | 未建置 | 只有自動完成層的 `_distinctByEmail` | [碼] `contact-store.ts:176-190`（contacts 套件無 merge） |
| 多通訊錄 | 未建置 | ContactBook 無名稱；Contact 無 bookId；引擎每帳號只同步一本 CardDAV 通訊錄 | [碼] `contact-book.ts:5-32`、`plans/carddav-02-multiple-address-books.md:5-42` |
| 唯讀通訊錄 | 未處理 | `ContactBook.readonly` 在 App 端無任何讀取者 | [碼] 全 App 無 `.readonly` 使用（`contact-book.ts:9-11`） |
| 撰寫自動完成 | 已完成 | `ContactStore.searchContacts`：FTS（不設 match 上限，背景執行）＋`refs>0`＋`hidden=false`＋依 `refs` 降冪＋依 email 去重（偏好有名稱者）＋外掛擴充點 `ContactSearchResults`（無內建註冊者）；同時搜尋群組名前綴（最多 4 個），選群組時展開成成員 | [碼] `contact-store.ts:17-78`、`app/src/components/participants-text-field.tsx:138-148,234` |
| 事件來賓自動完成 | 已完成 | 同一 `ContactStore.searchContacts` | [碼] `main-calendar/lib/core/event-attendees-input.tsx:80,215` |
| 聯絡人詳情＋近期往來郵件 | 部分 | Contacts 詳情**不顯示**往來郵件；郵件閱讀側欄的 `participant-profile` 才顯示「from:<email>」前 25 串（延遲 1 秒載入）與 Mailspring 雲端 API 的個人資料（需 Identity/Pro） | [碼] `participant-profile/package.json`（isIdentityRequired）、`participant-profile/lib/sidebar-related-threads.tsx:50-67`、`participant-profile/lib/participant-profile-data-source.ts:34-37` |
| Google 舊授權 | 已完成 | 2020-02 以前授權的 Gmail 帳號要求重新授權才能編輯 | [碼] `contacts/lib/GoogleSupport.ts:3-23` |
| 快捷鍵 | 部分 | `core:add-item`（新增）、`core:edit-item`、`core:delete-item`、`core:remove-from-view`、匯出選取 | [碼] `main.tsx:20-56`、`ContactDetailToolbar.tsx:105-116` |
| 獨立視窗 | 未建置 | | [碼] `contacts/package.json` |

`participant-profile` 與聯絡人的關係 [碼]：它是郵件側欄的「聯絡人卡片」角色（`MessageListSidebar:ContactCard`），以 `FocusedContactsStore` 選出目前郵件的焦點聯絡人（依 Contact 表比對同 email 列），顯示雲端富化資料與相關郵件串；不讀寫 Contacts 套件的通訊錄資料。`participant-profile/lib/main.ts:5-8`、`app/src/flux/stores/focused-contacts-store.ts:87-107`。

---

## 5. 聯絡人資料模型與同步契約（App 端）

**結論：Contact 表同時承載「通訊錄條目」與「郵件擷取位址」，provider 原生格式整包放在 `info` JSON，由 App 端的 `ContactInfoMapping` 雙向轉換；寫回只有整筆 contact，粒度粗、群組 undo 有缺陷。**

### 5.1 模型

**Contact**（`app/src/flux/models/contact.ts:405-446`）[碼]

| 欄位 | JSON key | 可查詢 | 說明 |
|---|---|---|---|
| `id`, `accountId` | | ✓ | 郵件擷取者 id 形如 `local-<accountId>-<email>`（`fromString`）[碼] `:471-499` |
| `name` | | | 顯示名稱 |
| `email` | | ✓ | **單一**主 email（多 email 存於 info） |
| `hidden` | `h` | ✓ | 舊資料預設 false [碼] `:532-545` |
| `source` | `s` | ✓ | `mail`/`carddav`/`gpeople`/`graph`；舊資料預設 `mail` |
| `contactGroups` | `gis` | ✓ | 群組 id 陣列，join 表 `ContactContactGroup` |
| `refs` | | ✓ | 往來計數（引擎計算 [未確認]），清單與自動完成都要求 > 0、自動完成依此排序 |
| `info` | | | `ContactInfoVCF {vcf, href}` / `ContactInfoGoogle`（People API person）/ `ContactInfoGraph`（Graph contact 欄位） [碼] `:10-149` |
| FTS | | | `searchFields = ['content']` |

**ContactBook**（`contact-book.ts:5-32`）[碼]：`readonly`（宣告為 String attribute、型別標 boolean，型別不一致）、`source`（'carddav'|'gpeople'|'graph'）；無名稱、無 URL、無顏色。

**ContactGroup**（`contact-group.ts:5-27`）[碼]：只有 `name`。

### 5.2 vCard 保存方式

- CardDAV 聯絡人的**原始 vCard 字串**整份存在 `info.vcf`（含 `href`），App 端用 `vcf` npm 套件解析；解析前把換行正規化為 CRLF、把 VERSION 移到 BEGIN 後（Fastmail 不照規範順序）。[碼] `ContactInfoMapping.ts:67-79`
- 套用變更時**只改有變動的欄位**，其餘 vCard 原文保留（避免有損往返）；N/FN、TITLE、ORG 第一段、NICKNAME、TEL/EMAIL/URL、BDAY、ADR、NOTE；其他未知 key 只記 log。[碼] `ContactInfoMapping.ts:165-223,601-625`
- Google/Graph 同理只改 JSON 中變動的部分；引擎對 Graph 只 PATCH 差異欄位。[碼] `ContactInfoMapping.ts:252-306,469-564`
- 解析失敗時降級為 `fromContact`（只顯示 email/name、唯讀）。[碼] `ContactInfoMapping.ts:586-599`

### 5.3 寫回任務

| Task | Payload | Undo | 證據 |
|---|---|---|---|
| `SyncbackContactTask.forCreating({contact, accountId})` / `forUpdating({contact})` | 整個 Contact（含 info） | 無 | [碼] `app/src/flux/tasks/syncback-contact-task.ts:6-34` |
| `DestroyContactTask.forRemoving({contacts})` | Contact[]（同帳號） | 無（UI 先確認） | [碼] `destroy-contact-task.ts:7-32` |
| `SyncbackContactGroupTask.forCreating(accountId, name)` / `forRenaming(group, name)` | ContactGroup ＋ `previousName` | 宣告有，但 **`previousName` 從未被設定**，undo 會把群組改名為 undefined；建立的 undo 也呼叫改名而非刪除 | [碼] `syncback-contactgroup-task.ts:14-45`（`previousName` 全專案只在此檔出現） |
| `DestroyContactGroupTask.forRemoving(group)` | ContactGroup | undo = 以同名重建（成員關係不會恢復）[推] | [碼] `destroy-contactgroup-task.ts:6-32` |
| `ChangeContactGroupMembershipTask.forMoving({contacts, group, direction})` | 同帳號 contacts、group、add/remove | 反向操作 | [碼] `change-contactgroup-membership-task.ts:6-69` |

### 5.4 唯讀來源

- `source='mail'`：沒有 `info` → `metadata.readonly = true`，不顯示編輯、不能加入群組（拖曳仍可？[未確認]），刪除仍可發 `DestroyContactTask`（引擎對 mail 來源的行為 [未確認]，推測設 `hidden`）。[碼] `ContactInfoMapping.ts:81-106`、`ContactListContextMenu.ts:158-171`、`ContactDetailToolbar.tsx:105`
- 唯讀 CardDAV 通訊錄：App 端未處理（見 4）。
- Google 舊授權：視為唯讀並提示重新授權。[碼] `GoogleSupport.ts:5-23`

---

## 6. 規劃文件摘要（`plans/`）

**結論：行事曆的已知缺口集中在「重複規則 UI、主動寄邀請、鍵盤、備註格式」；CardDAV 的三份計畫是引擎端缺口（多通訊錄、通訊錄 metadata、vCard 解析錯誤處理），截至基準 commit 在 App 模型上仍看得到其未完成（ContactBook 無名稱）。**

| 文件 | 類型 | 重點 | 證據 |
|---|---|---|---|
| `calendar-open-gaps.md`（2026-10-16 核對） | 缺口清單 | Bugs：來賓刪除整個系列不通知主辦人；伺服器拒絕但 etag 不變時本地保留錯誤變更。Partial：重複規則僅 5 種；不寄 iMIP REQUEST/CANCEL（只有 Google 代寄已驗證；undo/redo 以不變 SEQUENCE 送出時其他客戶端行為未測）；Enter 不開事件、New Event 無快捷鍵；備註 HTML 被壓平；CalDAV 伺服器位址只能自動探索。Not built：年檢視、建立日曆、分享、ICS 匯入匯出、VTODO、free/busy、工作時間、第二時區欄、列印 | [碼] `plans/calendar-open-gaps.md:8-42` |
| `caldav-10-vtodo-support.md` | 未來功能（Minor） | 只同步支援 VEVENT 的日曆、忽略 VTODO；計畫新增 `CalendarTask` 模型、探索 VTODO 日曆、同步與寫回、TS 模型；文件自承「是否在 Mailspring 範圍內」待議 | [碼] `plans/caldav-10-vtodo-support.md:1-32,249-256` |
| `carddav-02-multiple-address-books.md` | Critical | `resolveAddressBook` 迴圈覆寫，只保留最後一本（`TODO: Pick the primary one somehow!`）；計畫：回傳全部、ContactBook 加 name、清理已刪除通訊錄、ID 產生、遷移 | [碼] `plans/carddav-02-multiple-address-books.md:5-42,207-237` |
| `carddav-05-addressbook-metadata.md` | Low | PROPFIND 只取 href，沒有 displayname/description/color；UI 無法區分 Personal/Work；計畫補 metadata 與依通訊錄篩選 | [碼] `plans/carddav-05-addressbook-metadata.md:5-34` |
| `carddav-07-vcard-error-handling.md` | Medium | vCard 解析失敗靜默略過（聯絡人「消失」）；計畫：記錄錯誤、容錯解析（折行、QUOTED-PRINTABLE 等）、保存失敗原文、重試、部分還原 | [碼] `plans/carddav-07-vcard-error-handling.md:5-36,250-262` |

> 注意 [推]：三份 CardDAV 計畫描述的是引擎 C++ 程式碼，是否已在引擎中部分修正請以引擎報告為準；App 端可見的事實是 `ContactBook` 仍無 name、Contact 無 bookId。

---

## 7. 結論清單

### 7a. 以使用者價值排序的功能清單

**第一級：郵件用戶端必備（核心郵件階段就該做）**

| 排序 | 功能 | Legacy 對應 | 備註 |
|---|---|---|---|
| 1 | 收件者自動完成（郵件擷取聯絡人＋往來頻率排序＋去重＋群組展開） | `contact-store.ts:39-78`、`participants-text-field.tsx:138-148` | 依賴「寄出郵件擷取」與 `refs` 計數；群組展開可延後 |
| 2 | 會議邀請卡片（偵測、解析、時區、地點連結、重複摘要、CANCEL/REPLY 狀態） | 1.1–1.3 | 見 1.8 M1–M4 |
| 3 | RSVP（REPLY 給 ORGANIZER、本地記住答案） | 1.5 | M5–M6 |
| 4 | 本機聯絡人（Found in Mail 檢視、每帳號停用、隱藏） | `Store.ts`、`FoundInMailEnabledBar.tsx` | 簡化版清單＋詳情即可 |
| 5 | 邀請新版本/取消提示 | 1.4 | M7 |
| 6 | 郵件側欄聯絡人卡片＋相關郵件串（本機查詢，不含雲端富化） | `sidebar-related-threads.tsx` | 雲端富化 API 屬 Mailspring 服務，不應複製 |
| 7 | vCard 附件預覽/匯入成本機聯絡人 | `VCFImportExport.ts` | 可與第二級合併 |

**第二級：完整行事曆/聯絡人同步才需要**

| 排序 | 功能 |
|---|---|
| 1 | 行事曆同步（CalDAV/Google/Graph）＋日/週/月＋議程檢視、顯示/隱藏日曆 |
| 2 | 邀請卡片的進階能力：衝突提示、加入日曆（選日曆）、寫回 PARTSTAT、Gmail 只寫日曆不寄信、View in Calendar |
| 3 | 建立/編輯/刪除事件（標題、時間、全天、地點、備註、來賓、Show as、提醒）、拖曳 |
| 4 | 重複事件（顯示完整展開；編輯僅此一次/全部；**建議新增「此次及之後」**與完整 RRULE 編輯器） |
| 5 | 提醒通知 |
| 6 | 提議新時間（COUNTER）與接受提議 |
| 7 | 通訊錄同步（CardDAV/Google People/Graph）、編輯、群組、vCard 匯出、多通訊錄（Legacy 缺） |
| 8 | 事件搜尋、快速新增（自然語言）、郵件側欄行事曆 |

### 7b. 技術債與不應複製的做法

| # | 做法 | 為何不應複製 | 證據 |
|---|---|---|---|
| D1 | Event 只存整份 ICS 字串，每次繪製/查衝突/提醒都即時重新解析＋展開 | 效能靠層層快取補救（`calendarExpansionInputs` 去抖、迭代上限、skippableBefore）；建議 .NET 端保留 ICS 原文作為寫回來源，但另存正規化欄位與「展開快取（occurrence 表，按視窗補齊）」 | `calendar-data-source.ts:268-288`、`ics-event-helpers.ts:105-199,2121-2140` |
| D2 | master 與例外列各存整份 resource，列間不同步時以 DTSTAMP 比較取捨 | 應以「一個 resource 一列」為主鍵，例外只做索引 | `calendar-data-source.ts:492-551` |
| D3 | 系列 `recurrenceStart/End` 由引擎計算、新建時 App 先填第一次的起訖 | 範圍查詢語意依賴引擎；新事件在同步前範圍可能不正確 [推] | `calendar-helpers.tsx:555-562`、`event.ts:46-60` |
| D4 | 大量 provider 特例散落 UI/helper（Google 409、Yahoo TRANSP、iCloud relay、Graph 1 提醒） | 應集中於 provider adapter／能力描述（capabilities）物件 | 見 3.5 |
| D5 | 重複規則 UI 只寫 `FREQ=X`，改選項覆寫整條 RRULE | 會破壞外部建立的複雜規則；新版需完整 RRULE 編輯或「無法表示時唯讀」 | `repeat-selector.tsx:38-51`、`event-panel.tsx:633-637` |
| D6 | 不自己寄 iMIP REQUEST/CANCEL，完全依賴伺服器排程 | 對非 Google CalDAV 會「來賓收不到邀請」；新版需依 provider 能力決定由用戶端寄 iMIP | `plans/calendar-open-gaps.md:23-29` |
| D7 | 時區選單硬編碼 23 個西方常用時區＋英文顯示名 | 台灣/亞洲使用者不可用；應用完整 IANA 清單＋搜尋＋在地化名稱 | `timezone-selector.tsx:5-32` |
| D8 | 死碼：`CalendarColorPicker`、`calendar.colors.*` 讀而不寫、`Event.displayTitle/participantForMe/masterEventUID`（並引入 chrono-node）、`ContactSearchResults` 擴充點無註冊者、`ContactBook.readonly` 無讀取者 | 不移植 | 見 2、3.1、4 |
| D9 | `SyncbackContactGroupTask` undo 缺 `previousName`；刪群組的 undo 不恢復成員 | 新版 undo 應以完整快照設計 | `syncback-contactgroup-task.ts:14-45`、`destroy-contactgroup-task.ts:28-30` |
| D10 | Contact 表混放「通訊錄條目」與「郵件擷取位址」並以 `source='mail'` 區分；單一 `email` 欄位＋info JSON | 新版建議分開「收件者歷史（autocomplete index）」與「聯絡人（多 email/電話）」兩個模型 | `contact.ts:405-446`、`Store.ts:101-116` |
| D11 | 對話框以 Electron `showMessageBoxSync` 同步阻塞 | WPF 應用非同步對話/內嵌確認 | `recurring-event-dialog.ts:36-51,146-153` |
| D12 | 匯入帳號回退邏輯 `provider !== 'gmail'` 視為 CardDAV（Graph 也非 gmail） | 應以 ContactBook.source 判斷 | `contacts/lib/main.tsx:84-92` |
| D13 | 「找邀請新版本」靠主旨含標題＋寄件者全文搜尋 | 脆弱；新版可在同步時以 UID 建立「邀請郵件索引」 | `invitation-versions.ts:223-245` |
| D14 | `participant-profile` 依賴 Mailspring 雲端 API 與 Pro 身分 | 不在 MailDesk 範圍 | `participant-profile/package.json`、`participant-profile-data-source.ts:34-37` |

### 7c. .NET 重做工作量評估

相對大小：S（≤1 週）、M（1–3 週）、L（3–6 週）、XL（>6 週），以 1 名熟悉領域的工程師估計 [推]。

| # | 工作項 | 大小 | 說明 |
|---|---|---|---|
| W1 | iCalendar 解析/序列化＋時區解析層（IANA/Windows/檔內 VTIMEZONE，產出 VTIMEZONE） | M | .NET 8 起 `TimeZoneInfo` 支援 IANA（ICU）；Windows↔IANA 對照可用 `TimeZoneConverter` |
| W2 | 邀請卡片（M1–M4、M7）＋WPF UI | M | |
| W3 | iTIP REPLY 產生與寄送（MIME `text/calendar; method=REPLY`）＋答案本地記錄 | S | 依賴核心送信 |
| W4 | 收件者自動完成（郵件擷取、refs 計數、FTS、去重、群組展開） | M | 若同步引擎報告已涵蓋擷取，App 端為 S |
| W5 | 本機聯絡人檢視（Found in Mail、停用、隱藏） | S | |
| W6 | 行事曆資料模型＋展開引擎（RRULE/EXDATE/RDATE/例外/THISANDFUTURE、迭代上限、展開快取） | L | 最容易出錯；需大量測試，可移植 Legacy spec 案例 |
| W7 | 日/週/月/議程檢視（WPF 虛擬化、重疊排版、目前時間線） | L | |
| W8 | 事件編輯器（含來賓、提醒、時區、全天、Show as、暫存變更與送出確認） | L | |
| W9 | 重複事件編輯（僅此一次/此次及之後/全部、完整 RRULE 編輯器、系列平移） | L | Legacy 無「此次及之後」與完整 RRULE UI，屬新增 |
| W10 | 拖曳/調整大小/鍵盤操作 | M | |
| W11 | 寫回任務＋undo/redo＋SEQUENCE/DTSTAMP 規則＋錯誤處理（etag 衝突重試） | M | |
| W12 | 進階邀請（衝突、加入日曆、COUNTER 送出/接受、版本落後覆蓋） | M | |
| W13 | 提醒通知（Windows Toast、已觸發記錄、snooze） | S | |
| W14 | 主動寄 iMIP REQUEST/CANCEL（依 provider 能力） | M | Legacy 未做 |
| W15 | CalDAV 用戶端（若引擎改寫於 .NET）／Google Calendar API／Graph | XL | 由同步引擎報告估算，不在此重複 |
| W16 | 聯絡人管理 UI（清單、詳情、編輯表單、provider 欄位上限） | M | |
| W17 | vCard 3.0/4.0 解析與「只改變動欄位」的保留式寫回、匯入匯出、去重/合併 | M | 合併為新增 |
| W18 | 群組管理（Google/CardDAV；Graph 無） | S | |
| W19 | CardDAV/Google People/Graph contacts 同步（含多通訊錄） | L | 引擎端 |

**.NET 函式庫方向** [推]（版本與授權需另行驗證）：

| 需求 | 候選 | 注意 |
|---|---|---|
| iCalendar | `Ical.Net`（RRULE 展開、序列化） | 驗證其對 Windows TZID、DATE 例外、大量迭代的行為；可能仍需自寫展開上限與 VTIMEZONE 產生 |
| 時區 | .NET `TimeZoneInfo`（IANA）、`TimeZoneConverter`、`NodaTime`（tzdb、精確的牆上時間運算） | NodaTime 適合 DST 邊界運算 |
| vCard | `MixERP.Net.VCards`、`FolkerKinzel.VCards`（支援 2.1/3.0/4.0） | 需能保留未知屬性以支援保留式寫回 |
| CalDAV/CardDAV | 無成熟主流套件；可用 `HttpClient`＋`System.Xml.Linq` 自寫 WebDAV（PROPFIND/REPORT/sync-collection） | 與引擎報告一致的 sync-token 策略 |
| Google | `Google.Apis.Calendar.v3`、`Google.Apis.PeopleService.v1` | |
| Microsoft | `Microsoft.Graph` SDK | |
| MIME/送信 | `MimeKit`/`MailKit`（`TextPart("calendar")` 並設 `method=REPLY` 參數） | |
| 自然語言日期（快速新增） | `Microsoft.Recognizers.Text.DateTime` | 可選，或交給 AI 功能 |

### 7d. 最容易出錯的地方

| 主題 | 陷阱 | Legacy 的對策（證據） |
|---|---|---|
| 時區 | Outlook/Exchange 寫 Windows 時區名或「Customized Time Zone」；寄件者的 VTIMEZONE 過期（如墨西哥 2022 廢 DST）；UTC 的 TZID 不可帶 Z；無時區庫的伺服器（Yahoo）把牆上時間當 UTC | 已知名稱一律用 tzdata、未知才用檔內 VTIMEZONE；寫入時同步 VTIMEZONE（`calendar-utils.ts:116-216`、`ics-event-helpers.ts:327-363`） |
| DST 與全天 | 全天 DTEND exclusive；跨 DST 的 23/25 小時日；以毫秒平移整個系列會讓另一側差一小時 | 以「日曆日」而非秒運算（`app/src/calendar-date.ts`、`ics-event-helpers.ts:1214-1233`）；仍有已知限制（`ics-event-helpers.ts:1071-1072`） |
| 重複事件例外 | RECURRENCE-ID 須與系列的值型別（DATE/DATE-TIME）與時區一致，否則伺服器配不到；改 master 時間要同步平移 EXDATE/RDATE/UNTIL/例外 RECURRENCE-ID；對例外列發 DELETE 會刪整個系列；VTIMEZONE 中的 RRULE 會被誤當事件 RRULE | `ics-event-helpers.ts:171-185,365-455,879-989,1058-1138,1340-1377` |
| SEQUENCE/DTSTAMP | 主辦人每次修訂 +1、DTSTAMP 必須 UTC；undo 送舊版時 Google 回 409；修改提醒不應通知來賓 | `ics-event-helpers.ts:30-36,652-752`、`recurring-event-actions.ts:351-372` |
| RSVP 寄送對象 | 寄給「郵件中的 ORGANIZER」而非日曆副本（Google 會改寫）；iCloud relay 位址；寄給群組的邀請無權回覆；REPLY 每個 VEVENT 只能留自己；Google 的 PRODID 會被丟棄；Gmail 已寫日曆時不要重複寄信 | `event-header.tsx:1024-1044`、`event-rsvp-task.ts:79-104,146-152` |
| 單一發生的回覆 | 只針對某次的邀請若寫到 master，Google 會套用到整個系列 | `rsvp-target.ts:231-245`、`ics-event-helpers.ts:1914-1957` |
| 選錯副本 | 同 UID 在多個日曆（會議室、同事）；只能在確定是自己的日曆時寫入 | `rsvp-target.ts:35-93` |
| Provider 差異 | iCloud/Yahoo 不套用外部更新（副本落後）；Yahoo 的 TRANSP；Graph 無 SEQUENCE、單一提醒、無聯絡人群組；Google 聯絡人不能透過 vCard 匯入 | `invitation-versions.ts:72-99`、`alert-selector.tsx:75-79`、`ContactPerspectivesList.tsx:163-175`、`VCFImportExport.ts:249-262` |
| 惡意/異常輸入 | `RRULE:FREQ=SECONDLY` 從 1970 起會無限展開；UID 須用 CSPRNG | `ics-event-helpers.ts:93-199` |
| vCard 往返 | 多值屬性、版本差異、FN/N 同步、NOTE 換行跳脫、非規範的 VERSION 位置 | `ContactInfoMapping.ts:67-79,165-223` |

---

### 附：本報告未能確認的事項

1. 引擎是否把 inline（非附件）`text/calendar` MIME part 存成 File 列供 `bestICSAttachment` 偵測。
2. iTIP REPLY/COUNTER 實際的 MIME 結構（`method` 參數、是否同時附 .ics、From/Sender）由引擎組成。
3. `Event` FTS 索引、`Contact.refs` 計數、系列 `recurrenceStart/End` 的計算方式（引擎）。
4. 對 `source='mail'` 聯絡人發 `DestroyContactTask` 時引擎的行為（推測為設 `hidden`）。
5. 新建立的重複事件在同步前 `recurrenceEnd` 是否被引擎本地階段重算。
6. 三份 CardDAV 計畫是否已在引擎端部分完成（App 端模型仍無通訊錄名稱）。
7. 非 Google 的 CalDAV 伺服器是否代寄邀請（Legacy 自己也標示未驗證）。
