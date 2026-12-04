# 外殼定版截圖

以 `--sample-data` 啟動的外殼，經過[設計系統](../DESIGN_SYSTEM.md)第 13 節的審查清單逐張檢查後定版。顯示比例 175%，只擷取受測視窗自己的畫面（圓角呈現為直角）。由 `tests/MailDesk.E2E.Tests` 的 `ShellScreenshotTests`、`ShellOverlayTests` 與 `StandaloneReaderTests` 輸出；外觀改變後重新執行並審查，再替換這裡的檔案。

| 檔案 | 內容 |
|------|------|
| `width-1440-light.png`、`width-1440-dark.png` | 寬 1440：所有窗格，選取一個討論串 |
| `width-1040-light.png`、`width-1040-dark.png` | 寬 1040：資料夾窗格自動收合 |
| `width-760-light.png`、`width-760-dark.png` | 寬 760：單一窗格 |
| `folder-flyout.png` | 窄視窗中以浮動面板開啟的資料夾窗格 |
| `batch-panel.png` | 多選三個討論串時的批次面板 |
| `reading-pane-bottom-light.png`、`reading-pane-bottom-dark.png` | 閱讀窗格在下方：郵件卡片最寬 960 置中，標頭與卡片對齊 |
| `reading-pane-off-light.png`、`reading-pane-off-dark.png` | 閱讀窗格關閉：清單佔滿工作區 |
| `reading-view-off-light.png`、`reading-view-off-dark.png` | 閱讀窗格關閉時開啟討論串：閱讀檢視取代清單，標頭有返回按鈕 |
| `reading-view-760-light.png`、`reading-view-760-dark.png` | 寬 760 的單一窗格中開啟討論串 |
| `standalone-light.png`、`standalone-dark.png` | 獨立閱讀視窗 |
| `command-palette.png` | 命令面板；遮罩蓋住整個視窗，網頁區以快照呈現 |
| `overlay-covered.png` | 覆蓋層測試的擷取：命令面板開啟期間，閱讀區的網頁內容由快照取代並被遮罩蓋住 |
| `settings-flyout.png` | 設定飛出面板 |
| `density-compact.png` | 緊密密度 |
| `text-size-largest.png` | 最大字級（版面自動收合資料夾窗格） |
| `high-contrast.png` | 強制高對比 |
| `no-accounts.png` | 沒有帳號的空狀態 |
| `pseudo-locale.png` | 假語系：介面文字都經過轉換，有角色的資料夾以角色名稱顯示（同樣經過轉換）；一般資料夾的名稱、郵件內容與日期屬於資料與地區格式 |

2026-12-03（Phase 3）重新輸出：有角色的資料夾改以介面語言的角色名稱顯示，所以範例資料中角色為封存的「所有郵件」顯示為「封存」，假語系中的角色資料夾也經過轉換；範例資料的時間以啟動當下產生，日期分組與時間不同。其餘外觀沒有改變。

2026-12-04（Phase 5）重新輸出：清單與閱讀窗格接上閱讀頁（郵件以卡片呈現，HTML 郵件放在沙箱框架中，深色主題下沒有指定顏色的郵件跟著主題）；閱讀窗格在下方與關閉改為兩種主題各一張，新增閱讀窗格關閉與窄視窗時開啟討論串的閱讀檢視、獨立閱讀視窗；返回按鈕與標頭對齊依審查修正。範例資料的時間以啟動當下產生。
