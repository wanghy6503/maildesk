# P14-06 提醒通知（Effort：high）

先讀 `briefs/phase-14/common.md`。

## 目標

事件的提醒（`VALARM`）以系統通知提醒使用者：排程、已觸發的記錄（重新啟動不重複）、錯過的提醒、稍後提醒、設定、按通知前往那一次發生。

## 規格

第 18.13 節（全部）、18.16 第 1 ～ 3 點、18.17（`0026` 與 D59）；17.9 第 1 點（「在行事曆中檢視」的導覽）；新郵件通知的既有規則（隱私選項、勿擾、只在執行中處理動作、結束時清除，規格第 13 章的通知小節，以 Grep 找「通知」）。

## 基準中已有的實際介面

- 發生的查詢：Core `ICalendarOccurrenceQuery`（`CalendarContracts.cs`）；行事曆清單 `ICalendarDirectory`（擁有者、隱藏）。發生沒有提醒的資料：提醒要從資源的原文讀取——P14-03 的引擎（`src/MailDesk.Infrastructure/Calendar/Editing/`）有 `VALARM` 的讀取，沿用它或它的內部函式（需要公開時做最小修改並回報）；原文以 `CalendarStore` 讀取。
- 新郵件通知：`src/MailDesk.Presentation/Notifications/`（`NewMailNotifier`、`NotificationPreferences`（隱私、音效、勿擾的判斷在 `NotificationSystemState`）、`NotificationToastXml`、`NotificationsPage`）、`src/MailDesk.Desktop/Notifications/`（`WindowsNotificationPresenter`、`NotificationsPageView`）。**呈現介面 `INotificationPresenter` 的型別是新郵件的**：為行事曆定義自己的通知型別與呈現介面（ADR-0025 第 14 點），Windows 的實作可以和新郵件共用底層的通知管理員（同一個應用程式識別），但不改新郵件的型別。
- 導覽：行事曆的「前往某一次發生」（`src/MailDesk.Presentation/Calendar/CalendarOccurrenceNavigation.cs` 的介面）。

## 獨佔的範圍

- `src/MailDesk.Core/Calendar/CalendarReminderContracts.cs`（新，提醒的服務與設定的契約）。
- `src/MailDesk.Infrastructure/Calendar/Reminders/`（新）與移轉 **`0026_calendar_alarms.sql`**（`StorageSchemaTests` 的資料表清單一併更新；`0025` 由 P14-05 同時建立，整合時由 Main 處理編號與清單的合併）。
- `src/MailDesk.Presentation/Calendar/Reminders/`（新）、`src/MailDesk.Presentation/Notifications/` 中通知設定的「行事曆提醒」（`NotificationPreferences` 加一個設定、`NotificationsPage` 加一個開關，只加不改既有的行為）與資源字串。
- `src/MailDesk.Desktop/Notifications/` 中行事曆通知的 Windows 呈現（新的類別；`NotificationsPageView.xaml` 加開關）與登錄的擴充方法（新的檔案；Main 接到桌面程式）。
- 測試：`tests/MailDesk.Infrastructure.Tests/Calendar/Reminders/`、`tests/MailDesk.Presentation.Tests/Calendar/Reminders/`、`tests/MailDesk.Presentation.Tests/Notifications/`（設定）、`tests/MailDesk.WebView.Tests/` 中通知設定頁的稽核。
- 不改行事曆的檢視、編輯與寫入（P14-01a、P14-02、P14-04、P14-05）。

## 要做的事

1. **排程**（18.13 第 1、2 點）：查詢之後 24 小時的發生、讀出它們的提醒（`DISPLAY`、`AUDIO`；相對開始、相對結束、絕對時間；`REPEAT` 只取第一次）、在最近的觸發時間叫醒（`TimeProvider` 的計時器）；行事曆改變（`ICalendarOccurrenceQuery.Changed`）、本機時區改變、系統從睡眠恢復時重新計算。排除：不是自己的、隱藏的行事曆、已取消、我已拒絕。
2. **記錄**（`0026`，18.13 第 3 點）：已觸發（行事曆、`UID`、那一次的識別、觸發時刻）；觸發時刻改變時是新的提醒；記錄的保留期限（例如事件結束 30 天後清除）。
3. **錯過的提醒**（第 4 點）：啟動與恢復時，觸發時刻已過、事件還沒結束的合併成一則；已結束的記為已觸發、不提醒。
4. **稍後提醒**（第 5 點）：通知上的「稍後提醒」（5 分鐘）；記錄在資料庫，重新啟動後仍有效。
5. **通知**（第 6 點）：標題、時間、地點；隱私選項（只顯示「行事曆提醒」）、勿擾與音效沿用新郵件的設定與判斷；按通知顯示主視窗、切到行事曆並選取那一次發生；結束時清除通知中心的行事曆通知。
6. **設定**（第 7 點）：「行事曆提醒」預設開啟；關閉時不排程、不記錄。
7. 還原後的暫停期間照常提醒（只讀本機的資料）；帳號移除時記錄一併刪除。

## 驗收條件

- Infrastructure（以假的時間與假的呈現介面）：觸發時間的計算（三種 `TRIGGER`、全天、跨日光節約時間、重複事件的每一次）；重新啟動之後不重複（記錄）；事件被移動後是新的提醒；錯過的提醒合併、已結束的不提醒；稍後提醒在重新啟動後觸發；排除的條件；設定關閉時不排程；時區改變與睡眠恢復時重新計算。
- Presentation：通知的文字（隱私的兩種、全天、沒有地點）、按通知的導覽、設定的開關與保存。
- **不顯示真正的系統通知**：Windows 的呈現以單元測試檢查產生的通知內容（比照 `NotificationToastXml` 的測試），不呼叫系統。
- WebView：通知設定頁的無障礙稽核零違規、英文沒有截斷。
- 架構測試、`check.ps1 -Check Build,Format`。
