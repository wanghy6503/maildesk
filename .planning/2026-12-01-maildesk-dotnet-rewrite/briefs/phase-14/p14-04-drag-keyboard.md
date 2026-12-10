# P14-04 拖曳、鍵盤與行事曆的命令（Effort：high）

先讀 `briefs/phase-14/common.md`。

## 目標

在行事曆檢視上以拖曳與鍵盤移動、調整事件，從時間格建立事件，並加入行事曆的編輯命令（新增、編輯、刪除、復原、重做）與它們的快捷鍵；移動的結果立即顯示，跨日光節約時間的結果正確。

## 規格

第 18.12 節（全部）、18.8 第 1、6 點（範圍的詢問）、18.11 第 5 點（復原、重做與短暫通知）、18.15 第 1 ～ 3 點；17.4 第 4 點（不存在與重複的牆上時間）、17.10 第 3、4、7 點；2.5 ～ 2.7（焦點、命令、作用域、Esc）。

## 基準中已有的實際介面

- 檢視（P14-01a 之後重用容器）：`src/MailDesk.Desktop/Calendar/`、`src/MailDesk.Presentation/Calendar/`。編輯器（P14-02）已由 Main 接進右側窗格：啟動訊息會寫明開啟新事件與編輯既有事件的方法。
- Core 的 `ICalendarEditing`（`LoadAsync` 取得看到的值、`UpdateAsync`、`DeleteAsync`、`CreateAsync`）、`ICalendarUndo`（`UndoAsync`、`RedoAsync`、`CanUndo`、`CanRedo`、`Changed`）、`ICalendarTimeZones`（牆上時間與確切時刻的換算）。實作由 P14-05 同時進行：**你的測試以假的實作**，整合時 Main 接上真的。
- 命令系統與快捷鍵：`src/MailDesk.Presentation/` 的 `CommandIds`、`WorkspaceCommands`、`CalendarCommands.cs`，作用域「行事曆」（Phase 13 已有）；郵件的 `edit.undo` 目前作用在郵件的復原堆疊。
- 短暫通知（`ToastService`）與確認（`IConfirmationPresenter`）。

## 獨佔的範圍

- `src/MailDesk.Desktop/Calendar/`、`src/MailDesk.Presentation/Calendar/`（拖曳、點擊判斷、鍵盤、命令；不改 P14-02 的 `Editing/` 子目錄，需要時回報）。
- 命令與快捷鍵的登錄：`CommandIds`、`WorkspaceCommands`、命令的預期清單測試（新增；`edit.undo` 與重做依目前的工作區分派到行事曆的堆疊，郵件的行為不變）。
- 資源字串 `CalendarStrings`（新增）。
- 測試：`tests/MailDesk.Presentation.Tests/Calendar/`、`tests/MailDesk.WebView.Tests/Calendar/`、`tests/MailDesk.E2E.Tests/Calendar/`（只單獨執行你新增或改動的類別；需要前景的鍵盤與滑鼠測試寫成明確執行）。
- 不改 Core、Infrastructure、編輯器的內部。

## 要做的事

1. **拖曳**（18.12 第 1、2、5、6 點）：日與週的事件本體移動、上下緣調整、15 分鐘對齊（Alt 時 1 分鐘）、拖到全天列與從全天列拖出、月檢視以天對齊；拖曳中的預覽與時間提示；Esc 取消；放下時以 `ICalendarEditing.LoadAsync` 取得看到的值、計算改成的時間（本機時區的牆上時間 → 確切時刻，經 `ICalendarTimeZones`；計時事件移動時保持經過的時間長度；事件原時區與本機不同時時區不變）、重複的事件詢問範圍（依 `EditableCalendarEvent` 的 `CanSplit`、`CanMoveSeriesDates`、`IsFirstOccurrence`）、呼叫 `UpdateAsync`；結果不是排入時回到原位並說明。來賓與唯讀不能拖曳。
2. **從時間格建立**（第 3 點）：空白時間格的框選或按兩下，以那段時間開啟新事件的編輯器；全天列與月的格子是那一天的全天事件。
3. **鍵盤**（第 4 點）：Alt+方向鍵移動、Alt+Shift+上下方向鍵調整結束、Delete 刪除（範圍與確認）、F2 編輯、Ctrl+N（Outlook 範本）與 C（Gmail 範本）新事件；檢查與既有快捷鍵的衝突，有衝突時在回報中提出替代。
4. **復原與重做**（18.11 第 5 點）：行事曆的工作區中 `edit.undo`（Ctrl+Z）與重做（Ctrl+Y、Ctrl+Shift+Z）作用在 `ICalendarUndo`；每次成功的編輯顯示短暫通知（「已移動」「已刪除」等加上標題）帶「復原」（以 `CalendarEventEditResult.UndoEntry` 呼叫 `UndoAsync`）。
5. 工具列的「新增事件」與詳情的「編輯」「刪除」（18.15 第 1、2 點；來賓與唯讀的差異）。

## 驗收條件

- Presentation（純邏輯）：放下位置換成時間（對齊、全天互換、月檢視）；**跨日光節約時間邊界的移動**（例如把週六 9 點的一小時事件拖到週日 9 點，經過日光節約時間開始或結束；結果的牆上時間與長度正確）；不存在與重複的牆上時間；原時區與本機不同的事件；範圍的選項；來賓與唯讀不能拖曳；鍵盤命令的可用性與快捷鍵；`edit.undo` 依工作區分派；短暫通知的復原。
- WebView：拖曳的點擊判斷（行程內以模擬的滑鼠事件，不送出系統層級的輸入）與預覽；新的按鈕與命令的無障礙稽核零違規、英文沒有截斷。
- E2E（明確執行，列在回報中給 Main 在使用者在場時執行）：以滑鼠拖曳移動一個事件、以鍵盤移動並復原。
- 架構測試、`check.ps1 -Check Build,Format`。
