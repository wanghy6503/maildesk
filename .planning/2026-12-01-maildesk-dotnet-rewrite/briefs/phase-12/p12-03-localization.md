# P12-03 在地化完整性（Effort：medium）

先讀 `common.md`。規格：用 Grep 找「介面語言」「假語系」「日期」「時間格式」「文化」；既有的機制：資源檔與 `src/MailDesk.Presentation/Localization/`（`StringTable`、`InterfaceCulture`、`PseudoLocalization`，啟動參數 `--pseudo-locale`）、架構測試 `tests/MailDesk.Architecture.Tests/LocalizationCompletenessTests.cs`（寫死的中日韓文字、英文版完整、預留位置一致）。

## 目標

1. **完整性**：在既有的架構測試之外，找出它抓不到的寫死介面文字：XAML 中的 `Text`、`Content`、`Header`、`ToolTip`、`AutomationProperties.Name`、`Title` 等屬性的英文常值（只有中日韓文字會被既有測試擋下）、程式碼中組成介面文字的英文常值、網頁資產（`src/web` 的閱讀頁與編輯器）中使用者看得到的文字、日誌以外的例外訊息被顯示給使用者的地方。能自動檢查的加成架構測試（允許你修改 `tests/MailDesk.Architecture.Tests/` 中在地化相關的測試），找到的全部移到資源檔。
2. **截字檢查**：在假語系下（文字加長約三成），以行程內建立的檢視（沿用設定中心逐頁建立檢視的測試作法，視窗不取得前景）找出必要操作的文字被截斷或被裁切：按鈕、選單、分頁、欄位標籤、對話框的動作、狀態列、通知列、設定中心的項目。判斷方式自訂（例如比較文字在無限寬度下的需要寬度與實際寬度，排除刻意使用省略號的郵件清單欄位），涵蓋主視窗外殼、設定中心各頁、帳號精靈、撰寫視窗、規則、寄件身分、AI 管理、需要處理中心與主要對話框。英文與台灣繁體中文也各跑一次。找到的修正版面（換行、最小寬度改為自動、工具提示補全文），不是縮短翻譯。
3. **日期、時間與數字**：盤點介面中所有日期、時間、相對時間（「3 分鐘前」）、檔案大小、數量的格式化：一律依介面文化（台灣繁體中文用台灣的慣例，英文用英文的慣例）；以不變文化格式化的地方逐一判斷是否刻意（例如稽核紀錄的時間戳）並寫在回報中。確認 WPF 繫結的 `StringFormat` 與日期選擇器使用介面文化（WPF 元素的 `Language` 預設是 en-US，要確認應用程式是否已設定）。以兩種文化各寫測試。
4. **兩種語言的實際畫面**（不需要前景）：以 `--pseudo-locale` 與英文各啟動一次隔離設定檔（範例資料），以 UI Automation 讀取主要畫面的文字，確認沒有沒經過資源檔的文字（假語系下沒有方括號的文字）；截圖只擷取受測視窗自己的畫面，放在 `artifacts/` 下供 Main 審查（不需要你審查畫面美觀）。這一步允許你啟動 MailDesk，但不要把視窗帶到前景、不要送出作業系統層級的輸入。

## 你擁有的範圍

- 資源檔與需要修改的 XAML、介面程式碼（Presentation、Desktop、DesignSystem），**除了**同時進行的任務正在修改的：`src/MailDesk.Desktop/Program.cs`、`Installation/`、`Updates/`、`Performance/`、「關於」頁。P12-02（無障礙）可能同時修改相同的 XAML：只改你需要的屬性，保持差異最小
- `src/web` 中使用者看得到的文字的在地化（沿用閱讀頁與編輯器既有的文字傳遞方式）
- 測試：`tests/MailDesk.Architecture.Tests/` 的在地化測試、`tests/MailDesk.WebView.Tests/Localization/`、`tests/MailDesk.Presentation.Tests/Localization/`（新增）

## 驗收條件

1. 沒有寫死的介面文字（含英文常值與網頁資產），能自動檢查的由測試守住。
2. 假語系、英文、台灣繁體中文下必要操作都不被截斷（截字檢查的測試與修正前的清單）。
3. 日期、時間、數字的格式依介面文化，有測試；刻意使用不變文化的地方逐一說明。
4. 兩種語言與假語系的畫面截圖在 `artifacts/` 下，路徑列在回報中。
5. Build、Format、架構測試與受影響專案的相關測試全部通過。
