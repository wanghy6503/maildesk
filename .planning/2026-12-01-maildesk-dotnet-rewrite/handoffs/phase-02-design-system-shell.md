# Phase 2 Handoff：設計系統與應用程式外殼

- 分支：`feat/maildesk-rewrite`（未推送、未開 PR）
- 開始：2026-12-01 16:25
- 完成：2026-12-03 08:15（期間有三次工作階段中斷：12-02 18:40 與 23:21 碰到用量上限、12-03 00:41 之後應用程式被關閉）

## 結論

MailDesk 現在有一個可以示範的外殼：以 `--sample-data` 啟動後，可以瀏覽統一收件匣與各帳號的資料夾、開啟郵件、多選出現批次面板、用命令面板與快捷鍵操作、切換主題、密度、字級與三種閱讀窗格位置；視窗變窄時自動收合資料夾窗格或改為單一窗格。沒有帳號時顯示空狀態。這是使用者檢視外觀方向的第一個檢查點，**請先檢視 `docs/design/screens/` 的定版截圖，或以 `--sample-data` 實際操作**，再決定是否進入 Phase 3。

所有零件都由同一份 tokens 驅動：`src/MailDesk.DesignSystem/Tokens/tokens.json` 產生 WPF 資源與網頁區的 CSS 變數，淺色與深色主題的 318 組對比配對、系統強調色調整後的結果都有測試保證。工作區互動模型（選取即目前項目、多選切換為批次面板、焦點區域、命令作用域、Esc 優先序）定在 ADR-0013 與規格第 2 章，外殼的每一條規則都經由工作脈絡實作並有測試。

## 完成內容

| 項目 | 產出 | 執行者 |
|------|------|--------|
| P02-01 設計語言與互動模型 | [設計系統](../../../docs/design/DESIGN_SYSTEM.md)、[ADR-0013](../../../docs/adr/0013-workspace-interaction-model.md)、規格第 2 章、`tokens.json` | Main |
| P02-02 Tokens 與主題服務 | `tools/MailDesk.TokenGenerator`、`src/MailDesk.DesignSystem/Theming`、產生的 XAML 與 `src/web/src/shared/tokens.css` | Subagent |
| P02-03 基礎控制項 | `src/MailDesk.DesignSystem/Styles`、`Controls` | Subagent |
| P02-04 郵件元件 | `src/MailDesk.DesignSystem/Mail` | Subagent |
| P02-05 Gallery | `tools/MailDesk.Gallery`、[說明](../../../docs/notes/gallery.md) | Subagent |
| P02-06 命令系統 | `src/MailDesk.Presentation/Commands`、`CommandPalette`、`ShortcutHelp`，桌面端的 `Input` | Subagent |
| P02-07 工作脈絡與讀取契約 | `src/MailDesk.Core/Mailbox`、`src/MailDesk.Infrastructure/SampleData`、`src/MailDesk.Presentation/Workspace`、`Mailbox`、`Reading` | Subagent |
| P02-08 應用程式外殼 | `src/MailDesk.Desktop/Shell`、`Views`、`MainWindow`；`src/MailDesk.Presentation/Shell`；外殼的端對端測試 | Subagent（兩次中斷後由 Main 收尾） |
| P02-09 回饋元件與服務 | `src/MailDesk.DesignSystem/Feedback`、`src/MailDesk.Presentation/Feedback` | Subagent |
| P02-10 在地化與設定 | `src/MailDesk.Core/Settings`、`src/MailDesk.Infrastructure/Settings`、`src/MailDesk.Presentation/Localization`、`Startup` | Subagent |
| P02-11 視覺審查與修整 | 下方「視覺審查」；定版截圖 `docs/design/screens/` | Main |
| P02-13 網頁區與覆蓋層 | `src/MailDesk.DesignSystem/Web`、`Overlays`、[說明](../../../docs/notes/web-region.md)、ADR-0012 決策第 7 點 | Subagent |

## 驗收

| 條件 | 證據 | 結果 |
|------|------|------|
| 以範例資料示範：瀏覽清單、開啟郵件、多選批次、命令面板、主題與密度切換、三種版面與窄視窗 | 外殼的端對端測試與定版截圖（`docs/design/screens/`） | 通過 |
| `check.ps1 -Check Build,Format,Test,E2E` 通過（另加 `Web`） | 主線 12-03 08:00 ～ 08:09：Build、Format 通過；Architecture 35、Core 20、DesignSystem 1,067、Infrastructure 162、Presentation 583 全部通過；E2E 48 通過、3 個是明確執行的鍵盤測試；Web 第一次 1 個失敗（測試時序，見風險表），修正後 171 通過、1 個依設計略過 | 通過 |
| 純鍵盤走訪（F6 循環、清單方向鍵、Esc 關閉命令面板） | 12-03 約 07:50 使用者讓出前景時執行 `ShellKeyboardTests`：3 個全部通過 | 通過 |
| 截圖組完整 | 18 張：三種寬度乘兩種主題、浮動資料夾面板、批次面板、閱讀窗格在下方與關閉、命令面板、遮罩、設定面板、緊密密度、最大字級、高對比、沒有帳號、假語系 | 通過 |
| 設計系統文件、互動模型 ADR 與實作一致 | 設計系統第 3.2、3.6、4.3 節依新的 token 與高對比規則更新；外殼的互動規則由工作脈絡實作並有測試 | 通過 |

## 視覺審查

逐張檢視外殼截圖（三種寬度乘兩種主題、批次面板、閱讀窗格在下方與關閉、命令面板、設定面板、緊密密度、最大字級、高對比、沒有帳號、假語系）與 Gallery 的清單、郵件列、設定卡片、按鈕、文字輸入、批次面板頁，對照設計系統第 13 節。修正的問題：

| 問題 | 修正 |
|------|------|
| 標題列搜尋欄撐滿標題列高度、上緣貼齊視窗頂端，寬度只取最小值；最大字級時提示文字被裁切 | 垂直置中，在以視窗中線為中心的範圍內伸展到最大寬度 |
| 設定面板「主題」說明換行後只剩一個字；卡片外框相鄰疊成粗線 | 面板加寬到 560，卡片之間留 4 |
| 批次面板的命令按鈕寬度參差不齊 | 同寬、文字靠左 |
| 高對比下滑過與選取無法區分（兩者都是 Highlight 底色，指示條與底色同色） | 新增 `Selection.Indicator`（高對比為 HighlightText）：選取有指示條、滑過只有底色。規格 3.6 同步補上 |
| 高對比下焦點框是 Highlight，在選取底色上看不見 | 新增 `Focus.Ring`（高對比為 WindowText）；清單與樹狀的選取列上焦點框改用 `Selection.Indicator` |
| 高對比下浮動表面與工具提示仍有陰影 | 高對比時移除 |
| 高對比下隱約按鈕與圖示按鈕沒有外框 | 所有按鈕在高對比下有 `Border.Control`（ButtonText）外框 |
| 高對比下可展開設定卡片滑過時，開啟的切換開關融入 Highlight 底色 | 高對比的滑過改為只畫外框 |
| 深色主題的文字輸入滑過時幾乎看不出變化 | 滑過時底色提亮一階 |
| 郵件列改用單行版型的門檻沒有乘字級倍率 | 門檻改由執行期 token 乘上字級倍率 |

`Focus.Ring` 與 `Selection.Indicator` 在淺色與深色主題中與 `Accent.Fill` 相同，使用系統強調色時三者一起調整，所以一般主題的外觀沒有改變。

## 設計原因

### 焦點框與選取指示條是獨立的 token

原本兩者都直接用 `Accent.Fill`。高對比主題的選取底色就是 Highlight（`Accent.Fill` 在高對比對應的系統色），所以指示條與焦點框畫在選取列上會消失，規格 3.6 要求的「選取、滑過、焦點同時出現仍可分辨」做不到。拆成獨立的語意 token 後，樣式只參考 token，不必在每個元件各自判斷高對比。

### 鍵盤走訪測試標為明確執行

純鍵盤走訪必須真的送出按鍵，按鍵進入系統的輸入佇列，在有人使用的電腦上執行會打斷對方，也會因為前景被搶走而失敗。這組測試集中在 `ShellKeyboardTests`，平常的 `check.ps1` 不執行；執行前要先告知使用者。每送一個按鍵前確認前景仍是受測視窗，不是的時候把結果標為無法驗證而不是通過。

### 外殼任務由 Main 收尾

P02-08 的 Subagent 中斷兩次，第二次接手的 Subagent 只提交了一個 commit 就停止，沒有回報。Main 依驗收條件逐條盤點，只有純鍵盤走訪沒有執行紀錄；其餘以重跑的檢查與親自檢視的截圖確認。

## 與原計畫不同之處

| 原計畫 | 實際 | 原因 |
|--------|------|------|
| P02-08 由 Subagent 完成並回報 | 由 Main 盤點、修正並整合 | 兩次中斷，接手的 Subagent 沒有回報 |
| P02-13 原本不在計畫中 | 新增並在 Wave 2 完成 | 網頁區與覆蓋層的整合需要獨立驗證（ADR-0012） |
| 字級倍率只定義在設計系統 | Presentation 另有一份，以架構測試保證一致 | Presentation 不能參考設計系統，版面自動調整又需要倍率 |

## 風險與未驗證項目

| 項目 | 狀態 | 處理 |
|------|------|------|
| 系統層級的即時切換（對比主題、淺深色、強調色、動畫設定） | 強制高對比、系統色與強調色的套用有測試與截圖；由系統事件觸發的更新沒有實機驗證（會打斷正在使用電腦的人） | Phase 16 的無障礙驗收在專用環境實測 |
| 真實的螢幕助讀程式 | 只驗證了 UI Automation 名稱與識別碼 | Phase 16 |
| 長清單的捲軸拇指 | 五千個項目時拇指縮到系統的最小長度（約 8 DIP），靜止時看起來像一個點；外殼的 50 封範例資料不受影響 | 要讓拇指有較大的最小長度需要自訂捲軸的排列（未實作）；留到 Phase 5 的清單效能工作一起處理 |
| 篩選列的方向鍵、拖放停留自動展開的計時 | 沒有驗證 | Phase 5、6 實作對應功能時 |
| 與基礎控制項重複的圖示按鈕樣式與焦點框（郵件元件自己的一份） | 外觀一致但定義重複 | 之後修改其中一份時合併 |
| 飛出面板與選單在視窗失去作用中狀態時收起 | 這是一般 Windows 應用程式的行為；端對端測試在桌面上其他程式頻繁啟動時可能需要重試 | 測試輔助會重新開啟最多三次 |
| 設計系統的 `ToastTests` 焦點返回 | 在完整測試中偶發失敗一次，單獨重跑五次、整組重跑兩次都通過 | 與視窗失去作用中狀態有關；再次出現時調查 |
| 網頁區的 `WebRegionCoverTests` | 「頁面已顯示但仍在載入時遮罩顯示快照」的測試在畫面先於請求事件出現時失敗一次，是測試的時序問題，已改為先等請求被攔住；「快照逐像素相同」在 9 次中失敗 1 次（之前五輪都通過），未查明 | 再次出現時保留證據並調查 |
| 中文的參數錯誤視窗 | 這台電腦的顯示語言是英文，只驗證了英文 | 在中文環境的機器上確認 |

## 給後續 Phase 的操作須知

- **日常驗證：** `pwsh scripts/check.ps1`；修改介面後加上 `-Check Build,E2E`。端對端測試不取得焦點，但會在桌面開關視窗。
- **鍵盤走訪：** `dotnet test --project tests/MailDesk.E2E.Tests -- --filter-class "*ShellKeyboardTests" --explicit only`，先告知使用者並請對方把輸入法切到英文。
- **修改 tokens：** 改 `tokens.json` 後執行 `dotnet run --project tools/MailDesk.TokenGenerator` 重新產生；新增需要對比的 token 要補進 `contrast.pairs`，測試裡的配對數量會跟著改變。會隨系統強調色改變的 token 要加進 `AccentAdjuster`。
- **截圖：** Gallery 用 `dotnet run --project tools/MailDesk.Gallery -- --export <目錄> --page <識別字> --theme light,dark,high-contrast`；外殼的截圖由 `ShellScreenshotTests` 輸出到 `artifacts/e2e/screenshots`。以 `--no-build` 執行 Gallery 前先建置它，否則用的是舊的設計系統。
- **測試間共用主題：** 設計系統的測試共用一個 STA 執行緒與主題，套用主題與讀取預期值要在同一次 `Invoke` 中完成。
- **工作階段中斷：** Subagent 不會隨新的工作階段恢復。先看 worktree 的提交與未提交變更，再決定接手方式；任務說明放在暫存目錄，工作階段換了之後路徑也會換。

## 後續工作

Phase 3（領域模型與本機儲存）開始前要知道的事：

1. **讀取契約已經存在。** `src/MailDesk.Core/Mailbox` 定義了資料夾樹、討論串清單（分頁與即時更新）與討論串內容的讀取介面，目前由記憶體內的範例資料實作。Phase 3 的儲存要實作同一組介面，外殼不需要改。
2. **全文索引的識別碼與收信時間的排序關係**（Phase 1 遺留）必須在資料模型定案。
3. **設定檔已有版本與移轉機制**（`src/MailDesk.Infrastructure/Settings`），新增的設定區段沿用它。
