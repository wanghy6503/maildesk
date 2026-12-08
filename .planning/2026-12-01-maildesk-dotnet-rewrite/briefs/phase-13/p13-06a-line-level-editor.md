# P13-06a 原文的逐行編輯（Effort：high）

先讀 `briefs/phase-13/common.md`。

## 目標

`src/MailDesk.Infrastructure/Calendar/ICalendar/CalendarResourceEditor.cs` 的三個操作（`ForNewResource`、`SetMyAnswer`、`ReplaceWithInvitation`）目前以 Ical.Net 的物件模型修改後序列化。P13-06 的實測：Ical.Net 5.2.4 序列化時會丟掉不是 `mailto:` 的主辦人與與會者（`urn:x-uid:`、主體的網址）、在網址前加上 `mailto:`、丟掉讀不懂的屬性值；所以目前遇到這些內容時傳回 `Unsupported` 而不寫入。這樣 CalDAV 伺服器上常見的副本（Apple、Fastmail 的伺服器會寫入 `urn:x-uid:` 的與會者）都無法寫回。

改為**逐行修改原文**：只改動需要的屬性行與整個元件區塊，其他行逐字保留。Ical.Net 與時區層只用來「判斷」（哪些是代表的 `UID` 的事件、`RECURRENCE-ID` 指的是哪一次、時區定義是否相同），不用來「寫出」。

## 規格

第 17.8 節第 3、4 點（已改為逐行修改；第 4 點最後一段說明為什麼）、第 17.4 節（時區）。ADR-0024 第 7 點。行為的其他部分與目前編輯器的 XML 文件註解相同：那些註解描述的行為（只留下代表的 `UID`、整個系列與每個例外都改成同一個答案、只針對某一次時新增的例外的 `RECURRENCE-ID` 改寫成系列 `DTSTART` 的形式並帶上時區、同名而內容不同的時區定義的換名規則、不補上 `UID` 與 `DTSTAMP`、不改 `SEQUENCE` 與 `DTSTAMP`）全部保留。

## 獨佔的範圍

- `src/MailDesk.Infrastructure/Calendar/ICalendar/`：`CalendarResourceEditor.cs` 與你新增的檔案（例如逐行的文件模型）；`IcalText.cs` 只在它的成員因你的改動不再使用時移除那些成員。
- `src/MailDesk.Infrastructure/Calendar/TimeZones/`：只讀；需要改時在回報中提出。
- 測試：`tests/MailDesk.Infrastructure.Tests/Calendar/ICalendar/CalendarResourceEditor*`；以及 `tests/MailDesk.Infrastructure.Tests/Calendar/Writes/CalendarWriteTests.cs` 中斷言 `urn:x-uid:` 的副本會列入需要處理（`CalendarWriteOutcome.UnsafeContent`）的那一個測試：改為斷言寫入成功、那一行逐字保留；另外以結構錯誤的副本保留一個「列入需要處理」的測試。
- **公開介面不變**：`CalendarEditStatus`、`CalendarEditResult`、三個方法的簽章與語意。另一個 Subagent（P13-08，行事曆同步）同時以這個介面寫程式，它把 `Unsupported` 與 `Unreadable` 當作「不寫入並列入需要處理」。`Unsupported` 這個列舉值保留（即使你的實作不再傳回它，也不要刪除），在回報中說明它還會在什麼情況出現。

## 基準中已有的 P13-08

行事曆的同步與寫入已經合併：`src/MailDesk.Infrastructure/Calendar/Writes/`（`CalendarWriteService` 建立意圖時、`CalendarChangeSender` 送出前，都以這個編輯器產生內容；`Unsupported` 與 `Unreadable` 對應 `CalendarAttentionReason.UnsafeContent`）。你不改它們；完成後跑 `--filter-namespace "*Calendar*"`（含 `Writes`、`Sync`、`Storage`）確認都通過，並跑 Integration 的 `--filter-class "*CalendarRadicaleTests"`（需要 Docker；Radicale 會接受與保存 `urn:x-uid:` 的與會者，可以加一個對 Radicale 寫回這種副本的情境，放在同一個測試類別中）。

## 要做的事

1. **逐行的文件模型**（內部型別）：以 CR、LF 或 CRLF 分行（與 `IcalText.Lines` 相同，其他分行字元不算）；接回摺行；以 `BEGIN`／`END` 建立元件的巢狀結構；每一個邏輯行保留它在原文中的實體行（包括原來的摺行方式），未改動的行寫出時逐字相同。屬性名稱與參數名稱不分大小寫；參數值可以用雙引號括住 `:`、`;`、`,`。結構錯誤（`BEGIN` 與 `END` 不成對、名稱不符、最上層不是單一的 `VCALENDAR`）視為無法以這種方式修改。
2. **改動的行**：只重新產生改動的那一行；它的屬性名稱、其他參數（順序、原來的大小寫與引號）與值保持原樣，只改 `PARTSTAT`（有就換值，沒有就加上）並去掉 `RSVP`。重新產生的行依 75 個位元組摺行（以 UTF-8 計算，不切開多位元組字元、也不切開代理字組），續行以一個空白開頭。整份輸出以 CRLF 分行（目前的 `CalendarEditResult` 文件寫的是 CRLF），結尾有 CRLF。
3. **三個操作**：
   - `ForNewResource`：去掉 `VCALENDAR` 的 `METHOD` 行；去掉代表的 `UID` 以外的事件與其他元件（`VTODO`、`VFREEBUSY` 等）；`VTIMEZONE` 全部保留。
   - `SetMyAnswer`：目標元件（整個系列時是這個 `UID` 的系列與每個例外；只針對某一次時是那一次的例外）中，第一個與我的身分相等的 `ATTENDEE` 行（比對方式與目前相同：`CalendarInviteParser.AddressOf` 與 `AddressEquivalence.AreEquivalent`，依 `myAddresses` 的順序）。只針對某一次而副本沒有那一次的例外時，把邀請原文中那個 `VEVENT` 區塊整個加入：它的 `RECURRENCE-ID` 行改寫成系列 `DTSTART` 的形式（日期、UTC、同一個 `TZID` 的牆上時間或浮動；保留 `RANGE` 參數），它用到的 `VTIMEZONE` 區塊取自邀請的原文一併帶入。
   - `ReplaceWithInvitation`：整個系列時，副本中這個 `UID` 的所有 `VEVENT` 區塊換成邀請原文中這個 `UID` 的所有 `VEVENT` 區塊；只針對某一次時換掉（或新增）那一次的例外。時區定義的帶入與換名規則與目前相同；換名時改寫的是帶入的區塊中所有帶 `TZID` 參數的行（`DTSTART`、`DTEND`、`DUE`、`RECURRENCE-ID`、`EXDATE`、`RDATE` 等，包括子元件）與帶入的 `VTIMEZONE` 的 `TZID` 行。
   - 新增的區塊放在哪裡由你決定（例如新的例外放在同一個 `UID` 的最後一個事件之後、新的 `VTIMEZONE` 放在第一個非時區的元件之前），在程式的註解中寫出理由。
4. 「邀請」的原文也可能有 `urn:x-uid:` 的與會者、讀不懂的值：帶入的區塊同樣逐字保留。
5. 判斷的部分可以沿用現有的程式（`IcalText.Load`、`CalendarInviteParser.EventsOf`、`CalendarTimeZoneResolver`、`ZonedValues`、`TimeZoneNames`）；物件模型與原文的區塊以出現的順序對應（`IcalText.Load` 已經檢查最上層元件的數量與名稱一致）。Ical.Net 對讀不懂的與會者在清單中留下空的項目，不要依它的索引對應原文的行。

## 驗收條件

- P13-06 的編輯器測試全數通過；其中斷言 `Unsupported` 的測試（`Content_that_would_not_be_written_back_as_it_is_is_not_edited`、`An_organizer_that_is_not_a_mail_address_is_not_edited`）改為斷言可以寫入而且那些行逐字保留，並在回報中說明改了哪些測試。
- 新的測試：
  - 含 `urn:x-uid:`、主體網址（`https://example.com/principals/...`）的與會者與主辦人、讀不懂的屬性值的副本可以寫入，那些行逐字相同。
  - 未改動的行逐字相同（包括原來的摺行、`X-` 屬性與參數的大小寫、`VALARM`、屬性的順序）：以「去掉改動的行之後，輸出與原文的行序列相同」的方式斷言。
  - 我的 `ATTENDEE` 行：參數值有引號括住的 `:`、`;`、`,`（例如 `CN="Doe, Jane: PM"`）；本來就是摺行；參數名稱小寫（`partstat=`、`rsvp=TRUE`）；沒有 `PARTSTAT`；有多個 `RSVP`；含中日韓文字的 `CN` 讓改動的行超過 75 個位元組時正確摺行且不切開字元。
  - 原文用 LF 或 CR 分行時輸出為 CRLF，內容相同。
  - 結構錯誤的原文（`END` 不成對）傳回 `Unreadable` 或 `Unsupported`（選一個並說明），不擲出例外。
- 架構測試、`check.ps1 -Check Build,Format` 通過；`dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-namespace "*Calendar*"` 與 `--filter-namespace "*Invites*"` 通過。
