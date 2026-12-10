# P14-02 事件編輯器（Effort：high）

先讀 `briefs/phase-14/common.md`。

## 目標

建立事件編輯器的檢視模型與檢視：新事件與既有事件的編輯、時區選擇器、重複規則的編輯器、提醒與來賓、暫存與送出、範圍的對話框與捨棄修改的確認，以及 `ICalendarTimeZones` 的實作。**只新增檔案**：P14-01a 同時在改行事曆的檢視（`CalendarView`、`CalendarViewModel`），編輯器接進檢視的右側窗格與工具列由 Main 在整合時做。

## 規格

第 18.2、18.3、18.4（第 2、3 點的介面）、18.5（第 1、2 點的介面）、18.8 第 1 點（範圍的對話框）、18.15、18.12 第 5 點（來賓與唯讀的說明）；17.4（時區）、17.10 第 6 點（重複摘要的文字沿用 `CalendarRecurrenceText`）；2.5 ～ 2.7（焦點、命令、Esc）。

## 契約（基準中已有）

- `src/MailDesk.Core/Calendar/CalendarEditingContracts.cs`：`ICalendarEditing`（`LoadAsync`、`GetWritableCalendarsAsync`、`GetDefaultCalendarAsync`、`CreateAsync`、`UpdateAsync`、`DeleteAsync`）、`EditableCalendarEvent`、`CalendarEventFields`、`CalendarRecurrenceRule`、`CalendarAlarm`、`CalendarEditScope`、`CalendarEventRole`、`CalendarEventEditResult` 與 `CalendarEditOutcome`、`ICalendarTimeZones`、`CalendarTimeZoneInfo`。編輯服務由 P14-05 實作；**你的測試以假的實作**。
- 既有的介面元件：收件者的輸入（`src/MailDesk.DesignSystem/Mail/RecipientInput.cs`、`src/MailDesk.Presentation/Compose/Recipients/`，含聯絡人的自動完成 `IRecipientContactSource`）——來賓的欄位重用它們，不要另寫一套；確認對話框（`src/MailDesk.Presentation/Feedback/Confirmation.cs` 的 `IConfirmationPresenter`）；行事曆的文字與重複摘要（`src/MailDesk.Presentation/Calendar/CalendarRecurrenceText.cs`、`CalendarStrings`）只讀取、不修改。

## 獨佔的範圍

- `src/MailDesk.Presentation/Calendar/Editing/`（新）、`src/MailDesk.Desktop/Calendar/Editing/`（新）、資源檔 `CalendarEditingStrings`（新，放在 Presentation 的 `Calendar/Editing/`）。
- `src/MailDesk.Infrastructure/Calendar/TimeZones/CalendarTimeZoneCatalog.cs`（新，`ICalendarTimeZones` 的實作）與它的登錄（新的檔案中的 `AddCalendarTimeZones()` 擴充方法；Main 接到桌面程式）。
- 測試：`tests/MailDesk.Presentation.Tests/Calendar/Editing/`、`tests/MailDesk.Infrastructure.Tests/Calendar/TimeZones/CalendarTimeZoneCatalogTests.cs`、`tests/MailDesk.WebView.Tests/Calendar/Editing/`（無障礙稽核與英文截斷，比照 `Calendar/CalendarViewTests` 與 `Accessibility/` 的做法）。
- **不修改既有的檔案**（`CalendarView.xaml`、`CalendarViewModel.cs`、`MainWindow`、命令與外殼）；需要的接點在回報中寫明，Main 接線。

## 要做的事

1. **`CalendarTimeZoneCatalog`**：時區資料庫的所有正式名稱（NodaTime 的 Tzdb 正式識別碼，不含別名）；在地化的名稱：有 Windows 對照時（沿用 `TimeZoneNames` 的對照）取 `TimeZoneInfo` 的顯示名稱（Windows 以介面語言提供），否則是 IANA 名稱；位移；`ToInstant`、`ToWall` 的不存在與重複時間依 17.4 第 4 點（與時區層的結果一致，測試比對）；`LocalZoneId` 由 Windows 的本機時區對應。
2. **編輯器的檢視模型**：
   - 兩個入口：新事件（行事曆、開始與結束，可以由檢視的時間格決定；預設依 18.3 第 7 點）與既有事件（`EditableCalendarEvent`）。
   - 欄位與驗證（18.3 第 1 ～ 4 點）、全天的切換（18.3 第 3 點）、時區（選擇器可以搜尋名稱、城市與位移，例如輸入「台北」「Taipei」「+8」都找得到 `Asia/Taipei`；原時區無法辨識時顯示原名稱）、行事曆的選擇（只有新事件）。
   - **依角色限制**（18.2）：來賓只能改提醒與顯示為，其他欄位唯讀並有說明，且有「提議新時間」的入口（只發出要求，實作在 P14-07）；唯讀不開啟編輯器。
   - **重複規則的編輯器**（18.4 第 3 點）：可以表示的規則可以編輯；不能表示的以文字唯讀顯示（`EditableCalendarEvent.RecurrenceText` 加上重複摘要）並停用選擇器、說明「這個重複規則只能在其他應用程式中修改」；只有使用者確定時才改變規則；例外（只有這一次）時停用。
   - **提醒**（18.5）：預設選項、自訂、數量上限（`MaxAlarms`）；不能表示時唯讀。
   - **來賓**：重用收件者的輸入與自動完成；顯示每位來賓的回覆狀態；位址驗證。
   - **暫存與送出**（18.3 第 5 點）：「儲存」或「傳送」（有來賓而我是主辦人時，說明來賓會收到更新）、有修改時離開先確認捨棄；重複的事件儲存前詢問範圍（18.8 第 1 點的規則：第一次沒有「這一次及之後」、`CanSplit` 為否時沒有、改規則時沒有「只有這一次」、`CanMoveSeriesDates` 為否而日期改變時只有「只有這一次」並說明）；結果的處理（`CalendarEditOutcome` 的每個值都有對使用者的說明；`Queued` 時關閉編輯器並回報給呼叫端）。
   - **刪除**：範圍的詢問與確認（有來賓時說明「來賓會收到取消」；來賓是「從我的行事曆移除」）。
3. **檢視**（`UserControl`，放在右側窗格的寬度 320 ～ 400 DIP；比照行事曆詳情與設計系統的樣式）：所有控制項有自動化名稱、純鍵盤可以完成；Esc 關閉（有修改時先確認）；英文介面沒有截斷。
4. 給 Main 接線的入口：檢視模型的建立方法、它的 `Closed`／`Saved` 事件（或等價的回呼）、需要的服務清單。

## 驗收條件

- Presentation：預設值（下一個半小時、1 小時、本機時區、預設的行事曆與提醒）；全天的切換；驗證；角色的限制；規則編輯器的每種組合轉成 `CalendarRecurrenceRule` 與從它載入；不能表示的規則唯讀而且送出的 `Changed.Recurrence` 等於 `Seen.Recurrence`（不被改寫）；提醒的上限與唯讀；範圍的對話框依規則提供的選項；捨棄修改的確認；每個 `CalendarEditOutcome` 的說明。
- Infrastructure：時區的清單（含 `Asia/Taipei`、在地化名稱、不含別名）、搜尋用的資料、`ToInstant` 與 `ToWall` 在日光節約時間開始與結束時的結果與時區層一致。
- WebView：編輯器（新事件、既有事件、來賓、唯讀的規則）的無障礙稽核零違規、英文沒有截斷；截圖（淺色、深色）供 Main 審查。
- 架構測試（含在地化守門）、`check.ps1 -Check Build,Format`。
