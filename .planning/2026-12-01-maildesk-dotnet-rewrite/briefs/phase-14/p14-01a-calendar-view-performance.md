# P14-01a 行事曆檢視的繪製效能（Effort：high）

先讀 `briefs/phase-14/common.md`。

## 目標

Phase 13 的行事曆檢視在切換期間的介面停頓未達標（預算 100 毫秒）：一週 500 個事件約 590 毫秒、一個月 2,000 個事件約 290 毫秒（捲動符合預算）。停頓來自每次切換時拆除並重建所有事件的元素。把它降到預算之內，並修正兩個外觀的小瑕疵。之後的拖曳（P14-04）與編輯器（P14-02）都建立在這個檢視上。

## 規格

第 17.10 節（特別是第 3、4、7、8 點）、ADR-0025 第 15 點（**重用事件的容器、只更新改變的屬性；不改為單一繪製元素**——後者會失去每個事件的自動化名稱、選取與拖曳的點擊判斷）。

## 現況（基準中已有）

- 檢視：`src/MailDesk.Desktop/Calendar/`（`CalendarView.xaml`、`CalendarView.xaml.cs`、`CalendarTimeGridPanel.cs`、`CalendarItemsControl.cs`、`CalendarBrushes.cs`、`CalendarText.cs`）。
- 檢視模型與排版：`src/MailDesk.Presentation/Calendar/`（`CalendarViewModel.cs`、`CalendarItems.cs`、`CalendarFrame.cs`、`CalendarOverlapLayout.cs`、`CalendarPeriods.cs`）。
- 量測：`tests/MailDesk.WebView.Tests/Calendar/CalendarStallMeasurements.cs`（明確執行，以合成資料的假查詢服務；`dotnet test --project tests/MailDesk.WebView.Tests -c Release --explicit only --filter-class "*CalendarStallMeasurements"`）；檢視的測試 `Calendar/CalendarViewTests.cs`、`CalendarScreen.cs`；Presentation 的 `tests/MailDesk.Presentation.Tests/Calendar/`。

## 獨佔的範圍

- 上面列出的 Desktop 與 Presentation 的行事曆檔案（只做效能與兩個外觀修正需要的改動；**不加入編輯、拖曳或新的命令**）。
- 測試：`tests/MailDesk.WebView.Tests/Calendar/`、`tests/MailDesk.Presentation.Tests/Calendar/`（新增或調整與你的改動相關的測試）。
- 不改 Core 與 Infrastructure。

## 要做的事

1. 先量測並找出切換期間停頓的組成（拆除、建立、量測與排列、資料繫結、展開結果的套用），在回報中列出改善前後的分項。
2. **重用事件的容器**：同一個事件（以資源、`UID` 與那一次發生的識別為鍵）在切換或重新查詢後沿用同一個元素，只更新改變的屬性（位置、大小、文字、顏色、標示）；不再出現在畫面中的元素回收到池中重用；只通知真正改變的屬性。保留每個事件的自動化名稱（標題、時間、行事曆）、選取、方向鍵的移動與 Enter（17.10 第 7 點），以及既有的「還有 N 個」與分欄上限（第 3、4 點）。
3. **展開在背景、結果到達前保留上一個畫面**（第 8 點既有的行為）：確認沒有在介面執行緒上做展開或大量的排版計算；排版（重疊的分欄）在背景算好再套用。
4. **外觀**：一小時事件的第三行文字被裁切（行高與內距讓第三行只顯示一半；改為能完整顯示的行數，放不下的以省略號，不顯示半行）；月檢視的計時事件顯示開始時間（例如「09:00 標題」，依介面語言的時間格式）。
5. 量測：週 500 個事件、月 2,000 個事件時切換（上一段、下一段、日／週／月／議程互換）與捲動的介面停頓；中位數、p95、最長停頓；量測時確認工作階段沒有鎖定、記錄 CPU 的負載（其他 Subagent 可能同時在建置，結果偏高時在回報中說明；Main 會在空閒的電腦上再量一次）。

## 驗收條件

- 量測：切換與捲動的最長停頓不超過 100 毫秒（或在回報中以分項說明剩下的來源與它是否受其他行程的負載影響）；量測的指令、條件與數字列在回報中。
- 既有的 `CalendarViewTests`、Presentation 的行事曆測試全數通過；新增的測試證明容器被重用（切換之後同一個事件是同一個元素、元素的數量不隨切換次數增加）而且自動化名稱與選取在重用後正確。
- 截圖（淺色、深色：週、月、一小時事件的三行文字）供 Main 審查。
- 架構測試、`check.ps1 -Check Build,Format`。
