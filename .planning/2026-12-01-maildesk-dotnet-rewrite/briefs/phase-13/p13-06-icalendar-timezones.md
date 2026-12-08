# P13-06 iCalendar 與時區層（Effort：high）

先讀 `briefs/phase-13/common.md`。

## 目標

建立行事曆資源的解析（原文 → 正規化的事件元件）、時區處理層，以及 Phase 13 兩種寫入需要的原文編輯；並讓既有的邀請解析改用同一個時區層。下一批的「重複事件展開引擎」（P13-07）在你的時區層之上展開，「行事曆同步」（P13-08）以你的解析結果寫入資料庫、以你的編輯器產生寫入的內容。

## 規格

第 17.3 節（資源與事件元件）、17.4（時區）、17.5（全天與浮動）、17.6 第 3 點（展開前的時區替換，由你提供）、17.8 第 3、4 點（加入行事曆與寫回回覆狀態對原文的改動），以及 10.7 第 2 點（R1 的卡片仍要成立）。findings 的「Phase 13 設計調查」記錄了 Ical.Net 5.2.4 的實測（自訂時區在展開時擲出例外、`TimeZoneResolvers.TimeZoneResolver` 是可設定的全域委派、往返保留未知屬性但改變順序）。

## 獨佔的範圍

- `src/MailDesk.Core/Calendar/`（新）：正規化的型別。
- `src/MailDesk.Infrastructure/Calendar/TimeZones/`、`src/MailDesk.Infrastructure/Calendar/ICalendar/`（新）。
- `src/MailDesk.Infrastructure/Invites/CalendarInviteParser.cs`：改為使用時區層（公開行為與既有測試不變；新的樣本可以讓結果更正確，回報差異）。
- 測試：`tests/MailDesk.Core.Tests/Calendar/`、`tests/MailDesk.Infrastructure.Tests/Calendar/`（新）；既有的 `Invites/*` 測試必須繼續通過。
- 不改資料庫、不做展開（P13-07）、不做同步。

## 要做的事

1. **正規化的型別**（Core）：17.3 第 2 點的事件元件（例外的識別與 `THISANDFUTURE`、開始與結束、原時區的 `TZID` 與解析後的時區識別碼、標題、地點、純文字描述、狀態、透明度、主辦人、與會者、我的位址與回覆狀態、序號、時間戳記、是否重複）。時間的表示要能區分三種：確切的時刻（加時區）、全天的日期、浮動的牆上時間。回覆狀態可以沿用 `src/MailDesk.Core/Invites/` 既有的列舉。系列跨度由 P13-07 計算，你的型別可以不含它（P13-08 存在另一欄）。
2. **時區層**（17.4）：
   - 解析順序：IANA（NodaTime 的 `Tzdb`）→ Windows 名稱（CLDR 對照，既有的 `CalendarInviteParser.ZoneOf` 已有）→ 檔內的 `VTIMEZONE` 轉成 NodaTime 的時區（依 `STANDARD`、`DAYLIGHT` 的 `DTSTART`、`RRULE`、`RDATE`、`TZOFFSETFROM`、`TZOFFSETTO`；只有一個觀測時是固定位移）→ 浮動。已知的名稱不採用檔內的定義。`/` 前綴、引號、`UTC`／`Etc/UTC`／`GMT`、值帶 `Z` 的處理（17.4 第 3 點）；不存在與重複的牆上時間（17.4 第 4 點）。
   - **給 Ical.Net 用的工作複本**：一個函式把資源的 `Calendar` 物件中每個 `TZID` 換成解析後的識別碼；自訂的時區以合成的識別碼（例如以 `VTIMEZONE` 內容的雜湊命名）登錄到一個執行緒安全的登錄表，並提供把 `TimeZoneResolvers.TimeZoneResolver` 設為「先查登錄表、再交給預設」的安裝方法（只安裝一次、可重複呼叫）。原文不受影響。以一個測試證明：安裝後，含「Customized Time Zone」的事件可以被 Ical.Net 展開而不擲出例外。
3. **資源的解析**：原文 → 依 `UID` 分組的事件元件（17.3 第 2 ～ 4 點）；上限 1 MB；無法解析時傳回明確的失敗（不擲出未分類的例外，沿用 `CalendarInviteParser.IsParseFailure` 的分類）；描述的 HTML 去掉標記成為純文字、上限 64 KB；「我的位址」以呼叫端傳入的帳號身分清單比對與會者。沒有 `UID` 的資源視為無法解讀（Ical.Net 會自動產生 `UID`，沿用既有的 `HasUid` 檢查）；沒有 `DTSTAMP` 時不以現在時間補上。
4. **原文的編輯器**（以 Ical.Net 的物件模型修改後序列化，未知屬性保留，順序可以改變）：
   - 去掉 `METHOD`（加入行事曆）。
   - 設定我的 `ATTENDEE` 的 `PARTSTAT` 並去掉 `RSVP`：針對整個系列（系列與每個例外，例外有自己的值時依 17.8 第 4 點）或只針對某一次（只改那一次的例外；沒有時以傳入的邀請 `VEVENT` 新增例外，`RECURRENCE-ID` 的值型別與時區必須與系列的 `DTSTART` 一致）。
   - 以邀請的版本取代副本中對應的元件（整個系列或那一次）。
   - 不遞增 `SEQUENCE`（來賓的回覆不是主辦人的修訂）。
5. Legacy 的時區相關測試案例可以參考並移植（`E:/public/project/mailspring/mailspring/app/spec/` 下檔名含 `calendar-utils`、`ics` 的規格檔，只讀），移植時改寫為英文的測試名稱，註解不引用來源。

## 驗收條件

- 時區樣本測試：Windows 名稱（`Taipei Standard Time`）、Outlook 的顯示名稱（`(UTC+08:00) Taipei`）加檔內 `VTIMEZONE`、`Customized Time Zone` 加含日光節約規則的 `VTIMEZONE`、**已知名稱搭配過期的 `VTIMEZONE`**（例如 `America/Mexico_City` 檔內仍有日光節約，2023 年的事件以時區資料庫計算）、浮動、跨日光節約時間的不存在與重複的牆上時間、`UTC` 的各種寫法與 `Z`、帶 `/` 前綴的 `TZID`。
- 全天的事件：結束日不含、沒有 `DTEND` 時為 1 天、跨日光節約時間的日子長度仍是整天。
- 解析：多個 `UID`、沒有 `UID`、沒有 `DTEND` 而有 `DURATION`、例外與 `THISANDFUTURE` 的識別、HTML 描述、超過上限、我的位址比對。
- 編輯器：只改某一次時系列與其他例外的內容不變（以元件逐一比較）、新增的例外的 `RECURRENCE-ID` 與系列一致（DATE 與 DATE-TIME、時區）、`VALARM` 與 `X-` 屬性保留、`METHOD` 去掉、`SEQUENCE` 不變。
- 工作複本：自訂時區可以被 Ical.Net 展開；登錄表的重複安裝無害、多執行緒下正確。
- 既有的 `Invites/*` 測試通過（`dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-namespace "*Invites*"`）；架構測試、`check.ps1 -Check Build,Format` 通過。
