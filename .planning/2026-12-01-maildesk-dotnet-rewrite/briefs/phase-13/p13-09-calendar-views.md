# P13-09 行事曆檢視（Effort：high）

先讀 `briefs/phase-13/common.md`。

## 目標

在主視窗加入「行事曆」工作區模式：日、週、月與議程檢視、重疊事件的排版、目前時間線、多個行事曆的顯示與顏色、迷你月曆與導覽、唯讀的事件詳情，以及純鍵盤導覽與效能預算。

## 規格

第 17.10 節（全部）、17.2 第 4 點（顏色）、17.4 第 5 點（時區的顯示）、17.6 第 4 點（「重複太頻繁」的標示）、17.9 第 1 點（「在行事曆中檢視」的跳轉，P13-10 呼叫你的導覽）、2.1 ～ 2.7（工作區、選取、焦點、命令、Esc）、5.10（連結的確認）、10.9 第 4 點與 R1 聯絡人模式的做法（`WorkspaceContext.ShowContacts`、`MainWindow` 的窗格與導覽軌）。

## 契約（整合後的基準中已有，啟動訊息會寫明檔案）

- P13-07 的發生查詢服務（視窗 → 依開始時間排序的發生，可取消、背景執行）。
- P13-08 的行事曆清單（名稱、顏色、隱藏、能力、同步狀態）、本機顏色與隱藏的設定、立即同步、變更通知。

## 基準中已有的實際介面（P13-07、P13-08 已合併）

- **發生的查詢**：Core `src/MailDesk.Core/Calendar/CalendarContracts.cs` 的 `ICalendarOccurrenceQuery`（`GetOccurrencesAsync(CalendarWindow, CalendarOccurrenceFilter, ct)` 傳回依開始時間排序的 `CalendarOccurrence`，每一個帶 `Expansion`（完整、部分、只有第一次，部分與只有第一次要在事件上標示）與 `HasUnsyncedChange`；`FindConflictsAsync`；`Changed` 事件）。本機時區取自 `TimeProvider.LocalTimeZone`；`CalendarWindow.Overlaps` 是半開區間，長度為零的事件在視窗開始的那一刻也算。實作在 `src/MailDesk.Infrastructure/Calendar/Expansion/`，登錄是 `services.AddCalendarExpansion()`（需要 `AddCalendarSync()` 先登錄）。
- **行事曆清單與顯示設定**：`ICalendarDirectory`（Core 的 `CalendarContracts.cs`：`GetCalendarsAsync`、`Changed`；`CalendarInfo` 有名稱、顏色、隱藏、唯讀、擁有者）；`ICalendarDisplaySettings`（`src/MailDesk.Core/Calendar/CalendarSyncContracts.cs`：`SetColorAsync`、`SetHiddenAsync`）。
- **同步**：`ICalendarSync`（同一個檔案）：`ViewOpened()`（開啟行事曆檢視時呼叫，上次同步超過 2 分鐘時同步）、`SyncNow(account?)`、`GetStatuses()` 與 `StatusChanged`。同步狀態的需要處理由 P13-05 負責，你只在檢視中顯示同步中與錯誤的狀態。
- Desktop 的組合根（`Program.cs` 與服務登錄）由 Main 接上 `AddCalendarSync()`、`AddCalendarExpansion()`；你的測試以假的實作。
## 獨佔的範圍

- `src/MailDesk.Presentation/Calendar/`、`src/MailDesk.Desktop/Calendar/`（新）。
- 工作區與外殼的最小改動：`WorkspaceContext` 加入行事曆的模式（比照聯絡人：顯示時關閉其他模式）、`MainWindow` 加入窗格與導覽軌的項目與 F6 的區域、命令的登錄（新的作用域「行事曆」與 17.10 第 7 點的快捷鍵，兩個範本；檢查與既有快捷鍵的衝突，有衝突時在回報中提出替代）。P13-05 同時在改聯絡人的檢視，`MainWindow` 的合併由 Main 處理，你只加入不改既有的部分。
- 資源檔 `CalendarStrings`（新）。
- 測試：`tests/MailDesk.Presentation.Tests/Calendar/`、`tests/MailDesk.WebView.Tests/Calendar/` 與 `Accessibility/` 中加入新畫面、`tests/MailDesk.E2E.Tests/` 的行事曆旅程與截圖（只單獨執行你新增的類別）、效能量測（比照 Phase 12 的 `Performance` 量測類別，接到 `-Check Perf` 的方式請找出既有的做法；量測與端對端不要同時跑）。
- 不改 Infrastructure 與 Core（需要時在回報中提出）；不做編輯（Phase 14）。

## 要做的事

1. **檢視**（17.10 第 2 ～ 6 點）：日、週（一週的第一天依介面語言的文化）、月（「還有 N 個」）、議程（30 天、可以往後載入）；全天列；重疊事件的分欄排版（同一群互相重疊的事件平分寬度，演算法以純函式實作並以表格化測試驗證）；目前時間線；開啟時捲到上午 8 點或目前時間；行事曆的顏色與深色、高對比；「尚未同步」與「重複太頻繁」的標示。
2. **左側窗格**：迷你月曆（選日期跳轉）、依帳號分組的行事曆清單（顏色、顯示的核取方塊、右鍵選單改顏色與恢復伺服器的顏色）、沒有開啟同步的帳號的提示（連到帳號設定）。
3. **詳情**（唯讀，17.10 第 6 點）：時間以本機時區、原時區不同時另外顯示；地點與描述中的網址經 5.10 的確認開啟；描述是純文字（不可信內容，不以 HTML 呈現）。
4. **導覽**：提供「前往某個行事曆事件的某一次發生」的方法（P13-10 呼叫）；命令面板的「前往行事曆」。
5. **鍵盤**（17.10 第 7 點）與焦點：方向鍵在事件之間移動、Enter 開詳情、Esc 關閉、F6 循環；每個事件有自動化名稱（標題、時間、行事曆）。
6. **效能**（17.10 第 8 點）：月與週的繪製以虛擬化或限定元素數量實作；展開在背景、結果到達前保留上一個畫面；量測一週 500 個與一個月 2,000 個事件時切換期間與捲動的介面停頓（以合成資料的假查詢服務）。

## 驗收條件

- Presentation：期間的計算（日、週依文化的第一天、月、議程的分頁）、導覽與今天、重疊排版的表格化測試（兩個、三個交錯、全部重疊、背對背不重疊、跨午夜）、行事曆的顯示與隱藏、顏色的優先序、詳情的文字（時區、重複摘要、標示）、命令的可用性與快捷鍵、跳轉到某一次發生。
- WebView 的無障礙稽核涵蓋新畫面、零違規；英文沒有截斷。
- E2E（單獨執行）：以假資料開啟行事曆、切換四種檢視、選取事件開詳情、隱藏一個行事曆；截圖（淺色、深色、週、月、議程、詳情）供 Main 審查；純鍵盤導覽的測試寫成明確執行並列在回報中。
- 效能：量測的結果（中位數、p95、最長停頓）與量測條件列在回報中；未達 100 毫秒時說明原因與改善方向。
- 架構測試（含在地化守門）、`check.ps1 -Check Build,Format`。
