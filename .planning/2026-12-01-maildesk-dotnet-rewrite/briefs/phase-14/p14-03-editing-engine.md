# P14-03 事件編輯的引擎（Effort：max）

先讀 `briefs/phase-14/common.md`。

## 目標

在 Infrastructure 建立事件編輯的**純函式引擎**：從原文讀出可以編輯的事件、建立新事件的原文、在任何原文上套用一次編輯（三種範圍）、刪除、分割、復原的快照比較，並判斷「已套用／早已套用／已分歧」。之後 P14-05（意圖、送出、衝突、復原）、P14-04（拖曳）、P14-07（邀請）都呼叫你的引擎；它沒有儲存、網路與時鐘（現在的時刻由呼叫端傳入），以大量的表格化測試證明。

## 規格

第 18.1、18.2、18.4 ～ 18.9 節（全部）、18.6、18.11 第 2、3 點、18.14 第 8 點（來賓刪除某一次）；17.3 第 2 點（正規化的欄位、我的位址）、17.4（時區層）、17.6（展開與上限）、17.8 第 4 點（逐行修改、`RECURRENCE-ID` 寫成系列的形式）。

## 獨佔的範圍

- `src/MailDesk.Infrastructure/Calendar/Editing/`（新）。
- `src/MailDesk.Infrastructure/Calendar/ICalendar/` 的既有檔案（`IcalDocument.cs`、`IcalText.cs`、`CalendarResourceParser.cs`、`CalendarResourceEditor.cs`）**只能新增成員**（例如 `IcalLine` 的建構與跳脫、摺行的寫出），不改既有的行為；既有的測試必須照樣通過。
- 測試：`tests/MailDesk.Infrastructure.Tests/Calendar/Editing/`（新）。
- 不改 Core（契約有問題時回報）；不改儲存、同步、寫入服務（P14-05）、介面（P14-02、P14-04）。

## 公開的介面（P14-05 依這個寫；名稱可以依實作調整，但形狀與語意要保留，改動在回報中寫明）

```csharp
namespace MailDesk.Infrastructure.Calendar.Editing;

/// 編輯涉及的欄位（看到的值與改成的值不同的欄位）
public enum CalendarFieldKind { Summary, Location, Description, Time, Transparency, Guests, Alarms, Recurrence }

/// 套用的結果
public enum CalendarApplyStatus
{
    Applied,          // 有寫入：Text 是新的原文（或 DeletesResource）
    AlreadyApplied,   // 改變的欄位已是改成的值：不寫入、不遞增序號
    Diverged,         // 規格 18.7 第 3 點；DivergedFields 列出欄位
    NotFound,         // 原文中沒有這個 UID 或那一次（已被刪除）
    NotAllowed,       // 角色不允許（來賓改標題等）
    ScopeNotAvailable,// 範圍不能用（規則不能整體移到其他日期、多個規則的分割、改規則時只有這一次）
    InvalidFields,    // 欄位不合規格 18.3 第 4 點
    Unreadable,       // 原文或內容無法解讀（結構錯誤、太大）
}

public sealed record CalendarApplyResult(CalendarApplyStatus Status, string? Text = null)
{
    public bool DeletesResource { get; init; }                          // 刪除整個資源（Text 為 null）
    public IReadOnlyList<CalendarFieldKind> DivergedFields { get; init; } = [];
    public IReadOnlyList<CalendarFieldKind> ChangedFields { get; init; } = [];   // 實際寫入的欄位（邀請與序號用）
}

/// 編輯的情境：我的位址（帳號的身分與行事曆使用者位址）、主辦人（新增來賓時寫入的我）、現在的時刻（UTC，寫 DTSTAMP 用）、
/// 行事曆是否可寫入、提醒的上限、是否寫入 Google 的 ACTION:NONE 佔位、是否強制覆寫（不比較看到的值）。
public sealed record CalendarEditContext(
    IReadOnlyList<string> MyAddresses,
    InvitePerson? Organizer,
    DateTimeOffset Now,
    bool CalendarWritable,
    int MaxAlarms = 5,
    bool WriteNoAlarmPlaceholder = false,
    bool Force = false);

/// 一次編輯
public sealed record CalendarEventUpdate(string Uid, CalendarTime? Occurrence, CalendarEditScope Scope, CalendarEventFields Seen, CalendarEventFields Changed);

/// 讀出的事件（EditableCalendarEvent 中與儲存無關的部分；P14-05 補上資源、行事曆、能力與尚未同步）
public sealed record CalendarEventSnapshot(
    string Uid, CalendarTime? Occurrence, CalendarEventRole Role, bool IsRecurring, bool IsException, bool IsFirstOccurrence,
    CalendarEventFields Fields, bool RecurrenceEditable, string? RecurrenceText, bool AlarmsEditable, bool CanSplit, bool CanMoveSeriesDates);

public static class CalendarEventEditor
{
    public static CalendarEventSnapshot? Read(string text, string uid, CalendarTime? occurrence, CalendarEditContext context);
    public static CalendarApplyResult Create(CalendarEventFields fields, string uid, CalendarEditContext context);   // 新資源的原文
    public static CalendarApplyResult Update(string text, CalendarEventUpdate update, CalendarEditContext context);
    public static CalendarApplyResult Delete(string text, string uid, CalendarTime? occurrence, CalendarEditScope scope, CalendarEventFields seen, CalendarEditContext context);
    /// 這一次及之後：Original 是截止後的原系列，Remainder 是新資源（新的 UID），兩者都經過 18.7 的比較（Status 是共同的結果）
    public static CalendarSplitResult Split(string text, CalendarEventUpdate update, string newUid, CalendarEditContext context);
    /// 復原：current 是伺服器目前的原文（不存在時 null），expected 與 target 是快照（不存在時 null）
    public static CalendarApplyResult Restore(string? current, string? expected, string? target, CalendarEditContext context);
}

public sealed record CalendarSplitResult(CalendarApplyStatus Status, string? Original, string? Remainder)
{
    public IReadOnlyList<CalendarFieldKind> DivergedFields { get; init; } = [];
}
```

`Delete` 的「看到的值」用來比較：目標目前的任何欄位（18.7 第 1 點的欄位）不等於看到的值時是已分歧（他人修改之後才刪除，要讓使用者確認）。`Restore` 的比較依 18.11 第 2 點（忽略 `SEQUENCE`、`DTSTAMP`、`LAST-MODIFIED` 與摺行）。

## 要做的事

1. **讀取**（`Read`）：依 18.2 判斷角色（`CalendarWritable`、`ORGANIZER`、我的位址的比對與 17.3 第 2 點相同）；目標的欄位（18.7 第 2 點：例外時取例外，否則取系列，時間是那一次的開始與結束；時區是解析後的 IANA，無法辨識時是原文的名稱）；可以表示的規則（18.4 第 1 點，解析成 `CalendarRecurrenceRule`）與提醒（18.5，解析成 `CalendarAlarm`）；`IsFirstOccurrence`、`CanSplit`（18.8 第 4 點）、`CanMoveSeriesDates`（18.8 第 3 點）。來賓的 `Guests` 是除了主辦人以外的所有與會者；主辦人時不含我自己。
2. **規則與提醒的文字**：`RRULE` 值與 `CalendarRecurrenceRule` 互轉（可以表示的子集合；參數順序與大小寫不影響比較；寫出時 `UNTIL` 依 18.8 第 7 點的形式）；`VALARM` 區塊的讀取（可以表示與否）與寫出（`ACTION:DISPLAY`、`DESCRIPTION`、`TRIGGER`）；Google 的 `ACTION:NONE` 佔位（`WriteNoAlarmPlaceholder`）。
3. **新事件**（`Create`，18.6）：含 IANA 時區的 `VTIMEZONE` 產生（依時區資料庫，涵蓋事件的年份；先查 Ical.Net 是否有可用的產生方式，沒有時自己以 NodaTime 的轉換點產生 `STANDARD`／`DAYLIGHT`）。每個用到的 `TZID` 都要有 `VTIMEZONE`（測試要檢查：容器伺服器不一定會因為缺少而拒絕）。輸出以 CRLF 分行、超過 75 個位元組的行摺行。
4. **三種範圍的修改**（`Update`，18.7、18.8 第 2、3 點、18.9）：只有這一次（新增或修改例外）、所有的發生（時間以牆上時間平移，`EXDATE`、`RDATE`、`RECURRENCE-ID`、`UNTIL` 一起平移；未移動過的例外一起平移；`WEEKLY` 的 `BYDAY` 輪轉；其他欄位同步到沒有改過的例外；來賓以差異套用；規則改變時去掉不再對應的例外與排除日期（以 `CalendarResourceExpander` 判斷）；改成不重複；全天與計時互換時所有日期值的形式一起換；時區改變時帶入新的 `VTIMEZONE`）。序號與時間戳記依 18.9（「現在」是 `context.Now`）。描述改變時去掉 `X-ALT-DESC`。文字的寫出依 iCalendar 的跳脫（反斜線、分號、逗號、換行）。來賓的修改：新增的 `ATTENDEE`（`CN`、`ROLE`、`PARTSTAT=NEEDS-ACTION`、`RSVP=TRUE`），移除的整行去掉，其他行（含不是 `mailto:` 的與會者、`CUTYPE=RESOURCE` 等未知參數）逐字保留；第一次加入來賓時寫入 `ORGANIZER` 與我的 `ATTENDEE`，來賓全部移除時去掉它們。
5. **三種結果**（18.7 第 3、4 點）：每個欄位的比較方式依 18.7 第 4 點；`Force` 時不比較看到的值（但目標不存在仍是 `NotFound`）。`ChangedFields` 只列實際寫入的欄位。
6. **刪除**（18.8 第 5 點）與**分割**（18.8 第 4 點，`COUNT` 的分配以展開計算）。
7. **復原的比較**（`Restore`，18.11 第 2 點與 18.9 第 5 點）。
8. 角色的限制：來賓只能改提醒與顯示為（其他改變的欄位 → `NotAllowed`），刪除只能 `AllOccurrences`；唯讀一律 `NotAllowed`。
9. 效能：1 MB 的原文、5,000 個例外或排除日期的系列，`Read` 與 `Update` 在 1 秒內（暖機後）；任何輸入在有限的步數內結束（展開沿用上限）。

## 驗收條件

- 表格化測試涵蓋：每種範圍 × 每種欄位的修改；計時（帶時區、UTC、浮動）、全天、Outlook 的 Windows 時區名稱與自訂 `VTIMEZONE` 的系列；跨日光節約時間的「所有的發生」平移（每週一 9 點在前後仍是 9 點；例外與 `EXDATE` 一起移動）；`BYDAY` 輪轉；不能整體移動日期的規則 → `ScopeNotAvailable`；規則改變時不再對應的例外與排除日期被去掉、仍對應的保留；改成不重複；全天與計時互換；分割（`COUNT` 與 `UNTIL` 兩種、第一次 = 所有的發生、例外與排除日期的分配、新的 `UID`、兩個檔案都有需要的 `VTIMEZONE`）；刪除（單次的 `RDATE`、`EXDATE`、例外、之後、整個）；來賓的限制。
- 每個測試都確認**未改動的行逐字相同**（含不是 `mailto:` 的與會者、未知屬性與參數、`X-` 屬性、無法表示的規則與提醒、其他 `UID` 的元件）。
- 三種結果：他人改了同一個欄位 → 已分歧（列出欄位）；他人改了其他欄位 → 已套用而且他人的修改保留；已是改成的值 → 早已套用（原文不變、序號不變）；`Force` 覆寫。
- 序號與時間戳記：主辦人改來賓看得到的內容時遞增、只改提醒不遞增、來賓不改；復原的序號是目前的值加一。
- 以既有的解析器（`CalendarResourceParser`）與展開（`CalendarResourceExpander`）讀回每個輸出，結果符合預期（例如平移後的每次發生、分割後兩個系列的發生合起來等於原來的）。
- 惡意與大型輸入的時限測試；架構測試；`check.ps1 -Check Build,Format`。
- Ical.Net 的行為若與 findings 不同（或你發現新的問題），寫在回報中。
