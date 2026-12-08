# P13-07 重複事件展開引擎（Effort：max）

先讀 `briefs/phase-13/common.md`。這是攸關正確性與安全邊界的核心項目：展開錯了，行事曆、衝突提示與 Phase 14 的提醒都會錯；展開不會結束，整個應用程式就會卡住。

## 目標

在 P13-06 的解析與時區層之上，建立重複事件的展開：系列跨度的計算、視窗中的每次發生、上限與時限、記憶體中的展開快取，以及「視窗 → 所有行事曆的發生」的查詢服務。下一批的行事曆檢視（P13-09）與邀請卡片的衝突提示（P13-10）都只透過你的查詢服務取得發生。

## 規格

第 17.3 節第 2 點（系列跨度）、17.5（全天與浮動）、17.6（全部）、D52、D54；findings 的「Phase 13 設計調查」中 Ical.Net 的實測（高頻規則從 `DTSTART` 逐一走到視窗而卡住、`MaxUnmatchedIncrementsLimit`、`THISANDFUTURE` 被當成單次例外）。

## 契約（整合後的基準中已有，啟動訊息會寫明檔案）

- P13-06 的正規化型別、資源的解析、時區層與「給 Ical.Net 用的工作複本」。
- Main 在派工前加入的 `src/MailDesk.Infrastructure/Calendar/CalendarContracts.cs`：查詢服務的介面、資源來源的介面（由 P13-08 以資料庫實作；你的測試以記憶體中的假來源）、系列跨度的介面（P13-08 寫入資源時呼叫你的實作）。若你認為契約需要調整，在回報中提出，並在你的範圍內以最小的改動完成。

### 基準中已有的契約與 P13-06 的注意事項

- **契約**：`src/MailDesk.Core/Calendar/CalendarContracts.cs`（`CalendarId`、`CalendarResourceId`、`CalendarWindow`、`CalendarOwnership`、`CalendarExpansion`、`CalendarInfo`、`ICalendarDirectory`、`CalendarOccurrence`、`CalendarOccurrenceFilter`、`CalendarConflictCriteria`、`ICalendarOccurrenceQuery`）與 `src/MailDesk.Infrastructure/Calendar/CalendarContracts.cs`（`CalendarResourceSnapshot`、`CalendarResourcesChangedEventArgs`、`ICalendarResourceSource`、`CalendarSeriesSpan`、`ICalendarSeriesSpans`）。Presentation 只能參考 Core，所以檢視與卡片使用的介面在 Core。需要調整時以最小的改動完成並在回報中說明。
- **P13-06 的公開介面**：Core 的 `CalendarTime`（`At`、`OnDate`、`FloatingAt`）、`CalendarEventComponent`、`CalendarEventGroup`、`CalendarParseResult`；`Infrastructure.Calendar.TimeZones` 的 `CalendarTimeZoneResolver`、`CalendarTimeZoneRegistry.Install()`、`IcalWorkingCopy.ResolveTimeZones(calendar)`（展開前先呼叫）；`Infrastructure.Calendar.ICalendar` 的 `CalendarResourceParser.Parse(text, myAddresses)` 與 `CalendarResourceEditor`（`ForNewResource`、`SetMyAnswer`、`ReplaceWithInvitation`，結果 `CalendarEditResult(Status, Text)`，狀態 Edited、Unreadable、DifferentEvent、NotAnAttendee、Unsupported）；同一個組件可以用 internal 的 `IcalText.Load`（去掉 Ical.Net 自動補上的 `UID` 與 `DTSTAMP`）。
- **命名空間衝突**：`MailDesk.Core.Calendar` 與 `MailDesk.Infrastructure.Calendar` 讓 `Calendar` 在這些命名空間（含測試專案）中解析成命名空間；使用 Ical.Net 的 `Calendar` 時寫 `using IcalCalendar = Ical.Net.Calendar;`。
- **Ical.Net 的行為**：事件以 `UID` 判斷相等（`Contains`、`Remove` 會拿到系列）；`Attendees` 與 `Children` 依位置存取會超出範圍；以名稱 `Properties.Remove` 之後同名的屬性設定不回去；`CalDateTime.ToString` 與 `VTimeZone.TzId` 的設定會查時區、查不到就擲出例外；`Duration` 的各部分已帶正負號；一個屬性可以有多個時間清單。
- **原文的編輯會改為逐行修改**（規格 17.8 第 4 點已更新）：目前的編輯器以 Ical.Net 序列化，遇到會遺失內容的原文（不是 `mailto:` 的與會者或主辦人、讀不懂的屬性值）傳回 `Unsupported`；之後的 P13-06a 會在不改變公開介面的情況下改為逐行修改。

## 獨佔的範圍

- `src/MailDesk.Infrastructure/Calendar/Expansion/`（新）。
- 測試：`tests/MailDesk.Infrastructure.Tests/Calendar/Expansion/`（新）。
- 不改 P13-06 的檔案（需要時在回報中提出）、不改資料庫。

## 要做的事

1. **展開**：輸入是一個資源（識別、ETag、原文或已解析的結果）與一個時間視窗；輸出依 17.6 第 1 點。以 Ical.Net 的規則評估產生日期，呼叫之前用 P13-06 的工作複本把 `TZID` 換成確定的時區；`RDATE`、`EXDATE`、例外的取代（移到視窗外、從視窗外移進來）、`RANGE=THISANDFUTURE`（那一次及之後的發生套用位移、長度與例外改變的屬性；多個 `THISANDFUTURE` 依序疊加）、已取消的發生（`STATUS:CANCELLED` 的例外）。全天的系列以日期運算；浮動的以本機時區解讀（時區由呼叫端傳入，不讀系統）。
2. **上限與時限**（17.6 第 4 點）：`SECONDLY`、`MINUTELY` 只有第一次；估計的增量次數上限 200,000；`MaxUnmatchedIncrementsLimit` 1,000（擲出的例外轉為「標示為部分」）；一個系列在一個視窗最多 2,000 次；任何輸入 1 秒內結束。結果帶有「完整」或「重複太頻繁、只顯示部分／第一次」的標示。
3. **系列跨度**（D52）：第一次發生的開始到最後一次發生的結束；有 `COUNT` 或 `UNTIL` 時計算（受同樣的上限：超過時視為沒有結束），無限的沒有結束；`RDATE` 與移動的例外一併計入。
4. **展開快取**（17.6 第 5 點）：以資源與 ETag 為鍵、記錄已展開的範圍，要求的視窗前後各加 7 天、不在範圍內才補齊；資源改變或刪除時失效；最近使用的 2,000 個資源；執行緒安全。
5. **查詢服務**：給一個視窗與行事曆的篩選（全部、只顯示的、指定的），從資源來源取得跨度重疊的資源（17.6 第 6 點），展開並傳回依開始時間排序的發生（帶顯示需要的欄位：標題、地點、全天、行事曆、狀態、透明度、我的回覆狀態、是否重複、是否為例外、標示）。展開在背景執行緒進行，可以取消。另提供「找出與一個時段重疊的發生」給衝突提示使用（排除條件由呼叫端以參數指定）。
6. **移植 Legacy 的測試案例**：`E:/public/project/mailspring/mailspring/app/spec/` 下與重複事件展開相關的規格檔（例如檔名含 `ics-event-helpers`、`calendar`、`recurr` 的；只讀）。逐一移植與展開、例外、`EXDATE`、`RDATE`、全天、時區、迭代上限有關的案例；改寫為英文的測試名稱，註解不引用來源；不適用的（屬於編輯或介面）在回報中列出並說明。
7. RFC 5545 第 3.8.5.3 節的重複規則範例（每個範例一個測試，以預期的發生日期斷言）。

## 驗收條件

- RFC 5545 的規則範例與移植的 Legacy 案例全數通過（回報中列出數量與不適用的案例）。
- 例外、`EXDATE`、`RDATE`、`THISANDFUTURE`（含疊加）、取消的發生、全天與浮動、跨日光節約時間（牆上時間不變、確切時刻改變）、自訂時區（P13-06 的工作複本）的測試。
- 惡意樣本：`FREQ=SECONDLY` 自 1970 起、`FREQ=MINUTELY`、`FREQ=HOURLY` 自 1970 起而視窗在 2026、永遠不符合的規則、`COUNT=2147483647`、非常多的 `RDATE` 與 `EXDATE`、很多個例外——每一個都在 1 秒內結束並帶有正確的標示（以碼錶斷言，測試本身有逾時）。
- 系列跨度的表格化測試（`COUNT`、`UNTIL`（日期與時刻）、無限、`RDATE` 在跨度之外、例外移出跨度）。
- 快取：同一個視窗不重複展開、ETag 改變時失效、補齊只展開缺少的部分、容量上限。
- 查詢服務：以假來源驗證篩選、排序、取消與重疊查詢。
- 架構測試、`check.ps1 -Check Build,Format`、`dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-namespace "*Calendar*"` 通過。
