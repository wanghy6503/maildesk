# P13-08 行事曆的儲存、同步與寫入（Effort：high）

先讀 `briefs/phase-13/common.md`。

## 目標

建立行事曆的資料表與儲存、CalDAV 的探索與增量同步（含 Google 的 CalDAV 端點）、Phase 13 僅有的兩種寫入（加入行事曆、寫回回覆狀態）的意圖佇列與條件寫入，以及與既有機制的接線。下一批的檢視（P13-09）與邀請卡片（P13-10）透過你的服務取得行事曆清單、我的副本，並新增寫入的意圖。

## 規格

第 17.2 節（行事曆與能力描述）、17.3（資源與事件元件的儲存）、17.7（開啟同步、探索與同步）、17.8（寫入）、17.11（與既有機制的接線）、17.12（資料表與 D51 ～ D53）；16.5 與 16.7 第 6 點（開啟與關閉、錯誤的處理，行事曆比照）；4.6 第 4 點（帳號移除）、14.8 第 5 點（還原後的暫停）、4.8（錯誤與退避）。

## 契約（整合後的基準中已有，啟動訊息會寫明檔案）

- P13-03 的 WebDAV 核心（探索、增量同步、`calendar-multiget`、條件寫入、來源限制、Basic 與 Bearer 驗證）與 Radicale 測試伺服器。
- P13-06 的資源解析、時區層與原文的編輯器。
- `src/MailDesk.Infrastructure/Calendar/CalendarContracts.cs`（Main）：你以資料庫實作「資源來源」的介面，寫入資源時呼叫「系列跨度」的介面（P13-07 實作；你的測試用簡單的假實作）。
- 供應者描述中的 CalDAV 端點（Main 在派工前加入 `MailProviderDescriptor`）。

### 基準中已有的契約與 P13-06 的注意事項

- **契約**：`src/MailDesk.Core/Calendar/CalendarContracts.cs`（`CalendarId`、`CalendarResourceId`、`CalendarWindow`、`CalendarOwnership`、`CalendarExpansion`、`CalendarInfo`、`ICalendarDirectory`、`CalendarOccurrence`、`CalendarOccurrenceFilter`、`CalendarConflictCriteria`、`ICalendarOccurrenceQuery`）與 `src/MailDesk.Infrastructure/Calendar/CalendarContracts.cs`（`CalendarResourceSnapshot`、`CalendarResourcesChangedEventArgs`、`ICalendarResourceSource`、`CalendarSeriesSpan`、`ICalendarSeriesSpans`）。Presentation 只能參考 Core，所以檢視與卡片使用的介面在 Core。需要調整時以最小的改動完成並在回報中說明。
- **P13-06 的公開介面**：Core 的 `CalendarTime`（`At`、`OnDate`、`FloatingAt`）、`CalendarEventComponent`、`CalendarEventGroup`、`CalendarParseResult`；`Infrastructure.Calendar.TimeZones` 的 `CalendarTimeZoneResolver`、`CalendarTimeZoneRegistry.Install()`、`IcalWorkingCopy.ResolveTimeZones(calendar)`（展開前先呼叫）；`Infrastructure.Calendar.ICalendar` 的 `CalendarResourceParser.Parse(text, myAddresses)` 與 `CalendarResourceEditor`（`ForNewResource`、`SetMyAnswer`、`ReplaceWithInvitation`，結果 `CalendarEditResult(Status, Text)`，狀態 Edited、Unreadable、DifferentEvent、NotAnAttendee、Unsupported）；同一個組件可以用 internal 的 `IcalText.Load`（去掉 Ical.Net 自動補上的 `UID` 與 `DTSTAMP`）。
- **命名空間衝突**：`MailDesk.Core.Calendar` 與 `MailDesk.Infrastructure.Calendar` 讓 `Calendar` 在這些命名空間（含測試專案）中解析成命名空間；使用 Ical.Net 的 `Calendar` 時寫 `using IcalCalendar = Ical.Net.Calendar;`。
- **Ical.Net 的行為**：事件以 `UID` 判斷相等（`Contains`、`Remove` 會拿到系列）；`Attendees` 與 `Children` 依位置存取會超出範圍；以名稱 `Properties.Remove` 之後同名的屬性設定不回去；`CalDateTime.ToString` 與 `VTimeZone.TzId` 的設定會查時區、查不到就擲出例外；`Duration` 的各部分已帶正負號；一個屬性可以有多個時間清單。
- **原文的編輯會改為逐行修改**（規格 17.8 第 4 點已更新）：目前的編輯器以 Ical.Net 序列化，遇到會遺失內容的原文（不是 `mailto:` 的與會者或主辦人、讀不懂的屬性值）傳回 `Unsupported`；之後的 P13-06a 會在不改變公開介面的情況下改為逐行修改。

## 獨佔的範圍

- `src/MailDesk.Infrastructure/Storage/Migrations/0024_calendars.sql`（新）與它的結構測試。
- `src/MailDesk.Infrastructure/Calendar/Storage/`、`src/MailDesk.Infrastructure/Calendar/Sync/`、`src/MailDesk.Infrastructure/Calendar/Writes/`（新），以及一個 `AddCalendar…()` 的服務登錄擴充方法（Main 接到桌面程式）。
- 帳號設定中行事曆的區段（型別與儲存）：請先找出帳號設定的保存方式（3.16、`IAccountSettingsStore`），以最小、向後相容的方式加入；介面不在你的範圍。
- 帳號移除（`DeleteAccount`）與還原後的暫停：在既有的清除與閘門中加入行事曆。請找出它們的實作與測試（Phase 11 的備份還原與 P11-12），比照既有的資料表加入。
- 測試：`tests/MailDesk.Infrastructure.Tests/Calendar/Storage|Sync|Writes/`、`tests/MailDesk.Integration.Tests/Calendar/`（新）。
- 不做介面、不做展開（P13-07）、不改 P13-03、P13-06 的檔案（需要時在回報中提出）。

## 要做的事

1. **移轉 `0024`**：17.12 的四張表（欄位依 17.3 第 2 點；系列跨度的索引供範圍查詢；外鍵與 `ON DELETE CASCADE` 讓帳號與行事曆的刪除連帶刪除）。移轉的測試比照既有的 schema 測試。
2. **儲存**：同步的寫入（17.3 第 3 點、D51：資源的原文、ETag 與它的事件元件在同一個交易中更新；無法解讀與太大的資源計數）；資源來源介面的實作（跨度重疊的資源）；行事曆清單（含能力、擁有者、本機的顏色與隱藏——本機的顏色與隱藏存在設定，17.12 的說明）；我的副本的查詢（17.8 第 2 點）；變更通知（檢視與卡片訂閱）。
3. **開啟與關閉**（17.7 第 1 點）：開啟時探索（P13-03 的探索，CalDAV），成功後建立行事曆並開始第一次同步；關閉時在一個交易中刪除。Google 帳號使用 Google 的 CalDAV 端點與 Bearer 驗證（access token 的取得以注入的委派提供；OAuth 的漸進同意在 P13-04，你的測試以假的委派與假的 Google 端點）；Microsoft 帳號回報不支援。
4. **同步**（17.7 第 3 ～ 5 點）：每個行事曆依 16.7 第 2 點的步驟（`calendar-multiget` 每批 50）；時機、退避、`Retry-After`、錯誤只影響行事曆同步；行事曆消失時刪除；「需要處理」的項目（請找出需要處理中心的登記方式，比照既有的來源）。不與郵件的同步執行者共用迴圈。
5. **能力描述**（17.2 第 3 點）：依供應者與伺服器回報的屬性決定；已知供應者的差異集中在一張表。擁有者的判斷依 17.2 第 2 點。
6. **寫入的意圖**（17.8）：編輯器傳回 `Unsupported` 或 `Unreadable` 時不寫入、放棄那筆意圖並列入需要處理（原因「這份行事曆的內容無法安全地修改」）；加入行事曆與寫回回覆狀態，持久排隊；以 P13-06 的編輯器產生內容、P13-03 的條件寫入送出；衝突時讀回並重新套用一次、連續 5 輪衝突與 404、403 的處理；只寫入擁有者是自己、可寫入的副本（D53，在送出前再檢查一次）；寫入成功後以回應或讀回更新資源。提供新增意圖的服務（P13-10 呼叫）與「這個資源有尚未同步的變更」的查詢。
7. **接線**：帳號移除、還原後的暫停（暫停期間不同步、不送出）、副作用規則（寫入的服務加入 `SideEffectRules`）、日誌（17.11 第 5 點）。

## 驗收條件

- 對 Radicale（Integration）：探索、兩個行事曆、初次同步、新增修改刪除後的增量、權杖失效的退回比對、無法解讀的資源不影響其他資源；加入行事曆（`If-None-Match: *`）與寫回回覆狀態（`If-Match`），伺服器上的內容符合 17.8 第 3、4 點；其他用戶端先修改時（以測試直接改伺服器）衝突後重新套用成功；只針對某一次的回覆只改那一次。
- 以假伺服器或假來源（Infrastructure.Tests）：Google 的 Bearer 與端點、Microsoft 回報不支援、擁有者的判斷、我的副本的選擇、D53 的拒絕（擁有者不明、唯讀）、連續衝突與 404、403 的處理、暫時錯誤的退避與 `Retry-After`、還原後的暫停、帳號移除與關閉同步的刪除（D49 比照）、伺服器的網址與 `UID` 不組成路徑（資源名稱是亂數）。
- 移轉的結構測試；架構測試（含副作用規則）；`check.ps1 -Check Build,Format`；你新增的測試類別與既有的備份還原、帳號移除測試通過。
