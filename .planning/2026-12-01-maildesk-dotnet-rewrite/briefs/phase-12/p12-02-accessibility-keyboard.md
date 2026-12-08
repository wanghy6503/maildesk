# P12-02 無障礙與鍵盤驗收（Effort：high）

先讀 `common.md`。規格：第 2 章中的命令、焦點區域、Esc 與快捷鍵（2.1 ～ 2.7，用 Grep 找「自動化」「螢幕助讀」「焦點」「高對比」「文字大小」）；`docs/adr/0013-workspace-interaction-model.md`（決策 2 ～ 7 與 J01 ～ J08 的對照表）；`docs/adr/0003-ui-framework-and-design-system.md`。

## 目標

1. **自動化稽核（不需要前景）**：寫一組在行程內執行的稽核測試，以 WPF 的自動化對等項（`UIElementAutomationPeer` 等）走訪每個主要畫面的自動化樹，找出：可互動的控制項沒有名稱；名稱是資料物件的型別文字（例如 `CommandPaletteItem { CommandId = … }`、含命名空間或 `{` 的字串）；只有圖示的按鈕沒有名稱；自訂控制項沒有對等項或沒有對應的模式（叫用、切換、選取、值、展開摺疊）；裝飾用的元素出現在控制項檢視中。畫面至少包含：主視窗外殼（範例資料）、設定中心的每一頁（沿用 `SettingsCenterViewTests` 逐頁建立檢視的作法）、帳號精靈、撰寫視窗、獨立閱讀視窗、規則、寄件身分與 AI 管理視窗、命令選擇區、需要處理中心、上傳目的地、備份與還原的對話框。視窗可以在畫面外或不啟用的狀態建立，不得取得前景。稽核列出的問題全部修正，測試固定為零違規。
2. **已知的缺口**（Phase 9 ～ 11 留下，都要修）：
   - 命令選擇區的清單項目沒有可讀的名稱，也只能以 Enter 或按兩下執行：項目名稱為命令標題（加上快捷鍵說明）；滑鼠單擊即執行；自動化可以叫用。
   - 收件者欄位（`RecipientInput`）的文字輸入不在自動化樹中：讓螢幕助讀程式與自動化能找到並輸入文字（例如輸入項目的自動化對等項回傳內部的文字方塊）；加一個以自動化設定收件者的測試。
   - WPF-UI 標題列的最大化、最小化、關閉按鈕只有識別碼沒有名稱（主視窗、撰寫、規則、寄件身分、AI 管理、設定中心等所有使用 WPF-UI 標題列的視窗）。
   - 閱讀助手面板的預覽內容與結果區塊是版面元素、沒有自動化對等項：給它們有名稱的群組或區域。
   - 設定中心的深連結只捲動不選取：設定中心的頁面契約（`src/MailDesk.Presentation/Settings/Center/SettingsCenterPages.cs`）可以加一個**選用的**介面讓頁面接收項目識別碼並選取／聚焦該項目；既有頁面不實作也要照常運作。在回報中寫明契約的變更。
3. **狀態不只以顏色表達**：稽核未讀、星號、旗標、錯誤與警告、帳號狀態、寄送狀態、離線、需要處理的數量、選取與焦點等，凡只以顏色區分的，加上形狀、圖示、文字或字重，並讓自動化名稱或說明包含該狀態。
4. **高對比與文字大小**：Windows 開啟高對比時，介面使用系統色彩（文字、背景、框線、焦點框、選取、停用狀態），並在切換時即時套用；先找出既有的作法（`src/MailDesk.DesignSystem/Mail/HighContrastMode.cs`、主題服務、閱讀區的 `MessageRendering` 高對比選項）再擴充，不要另起一套。高對比狀態以可替換的來源注入，測試以假的來源切換（**不得切換這台電腦的系統設定**）。文字大小：確認 Windows 的「文字大小」與應用程式的字級偏好（`TextSize`、`FontScale`）如何互動，放大到最大時主要畫面不截斷必要操作；行為寫在回報中。
5. **純鍵盤旅程**：J01 ～ J08 各有一個以純鍵盤完成的端對端測試。先盤點既有的明確執行測試（`tests/MailDesk.E2E.Tests` 中的 `ShellKeyboardTests`、`OperationKeyboardTests`、`SearchJourneyTests`、`DraftCardJourneyTests`、`ComposeJourneyTests`、`FolderManagementJourneyTests`、`SettingsCenter/SettingsCenterJourneyTests`），缺的旅程補上，放在 `tests/MailDesk.E2E.Tests/Accessibility/`，全部標為明確執行（需要前景，由 Main 在使用者在場時以 `--explicit only` 執行）。**你不執行它們**，只要能建置；在回報中列出每個旅程對應的測試與按鍵路徑。純鍵盤無法完成的步驟是產品缺陷，要修。
6. **Tab 順序與焦點可見**：在行程內檢查主要畫面的可互動控制項都能以 Tab 到達（`IsTabStop`、`KeyboardNavigation`、隱藏或停用的控制項不攔截），焦點框在深色、淺色與高對比下都可見。

## 你擁有的範圍

- `src/MailDesk.Presentation/`、`src/MailDesk.Desktop/`、`src/MailDesk.DesignSystem/` 中為了無障礙需要的修改（XAML、自動化對等項、樣式、資源檔），**除了**：`src/MailDesk.Desktop/Program.cs`、`src/MailDesk.Desktop/Installation/`、`src/MailDesk.Desktop/Updates/`、`src/MailDesk.Desktop/Performance/`、「關於」頁（`AboutPage.cs`、`AboutPageView.xaml`），這些屬於同時進行的其他任務
- 設定中心頁面契約的選用介面（如上）
- 測試：`tests/MailDesk.DesignSystem.Tests/Accessibility/`、`tests/MailDesk.WebView.Tests/Accessibility/`、`tests/MailDesk.Presentation.Tests/Accessibility/`、`tests/MailDesk.E2E.Tests/Accessibility/`（新增），以及因你的修改而需要更新的既有測試

## 驗收條件

1. 稽核測試涵蓋上列畫面，零違規；修正前的違規清單（畫面、元素、問題）附在回報中。
2. 第 2 點的五個缺口都修正並有測試。
3. 自訂控制項都有自動化對等項與對應的模式（逐一列出控制項與它的模式）。
4. 只以顏色表達的狀態清單與各自的修正。
5. 高對比以假的來源切換的測試；文字大小的行為說明。
6. J01 ～ J08 的純鍵盤端對端測試（明確執行、可建置）與按鍵路徑清單。
7. Build、Format、架構測試與受影響專案的相關測試全部通過（DesignSystem、Presentation、WebView 中不需要前景的部分）。
