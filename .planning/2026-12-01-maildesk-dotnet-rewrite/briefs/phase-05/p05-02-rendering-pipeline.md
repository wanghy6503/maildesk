# P05-02 內容消毒與轉換管線（建議 Effort：max）

先讀 `briefs/phase-05/common.md`（共同規則），再讀本說明。

## 目標

實作規格 5.6 ～ 5.13 的內容管線：`IMessageRenderer` 是郵件內容唯一的 HTML 產生路徑（5.1 第 2 點），把已解碼的內文轉成可以放進沙箱框架的框架文件。它是整個產品最大攻擊面的第一道防線：寧可移除，不可放過。

## 範圍（只修改這些）

- `src/MailDesk.Infrastructure/Rendering/`（新）：管線、消毒設定、CSS 處理、資源改寫與追蹤像素、引文偵測、自動連結、色彩處理的判斷、大小與深度的上限、快取、`AddMessageRendering()` 註冊方法（由 Main 接到桌面程式）。協定資料表（引文標記的各語言詞彙、追蹤服務的主機名稱清單）各放在只含那張表的檔案。
- `tests/MailDesk.Infrastructure.Tests/Rendering/`（新）：單元與快照測試、攻擊樣本集與真實郵件樣本集（樣本放在測試專案內，內嵌為資源或複製到輸出目錄）。

## 契約（使用，不修改）

- `src/MailDesk.Core/Reading/MessageRendering.cs`：`IMessageRenderer`、`MessageRenderRequest`、`MessageRenderContext`、`BodyText`、`InlinePartInfo`、`RenderedMessage`、`ColorTreatment`、`RenderProblem`／`RenderProblemKind`、`ReaderColorScheme`。
- `src/MailDesk.Infrastructure/Reading/MessagePartContent.cs`：`IMessagePartContent.OpenAsync(message, section)`，讀取已下載的內嵌部分（你的註冊方法以 `TryAddSingleton<IMessagePartContent, MessagePartContent>()` 註冊它）。
- `src/MailDesk.Infrastructure/Reading/RemoteImages.cs`：`IRemoteImageFetcher`（由 P05-04 實作；你的測試用替身）。只有 `RemoteContentAllowed` 為真而且 `HasJunkPlacement` 為假時呼叫。
- 套件：`AngleSharp` 1.11.0 與 `HtmlSanitizer` 11.0.74 已加入 Infrastructure（`AngleSharp.Css` 由後者帶入）。HtmlSanitizer 的 API 以套件內附的文件與原始碼為準（版本在你的知識截止之後，不要憑記憶）。

## 要點

1. **順序固定**（5.6 第 3 點），每一步都在 AngleSharp 的文件樹上進行，序列化之後不再以字串修改（5.7 第 7 點）。純文字走 5.6 第 4 點。
2. **消毒**完全依 5.7 的清單（元素、只保留內容的元素、屬性、連結網址、CSS）。HtmlSanitizer 的預設值比規格寬，必須逐項設定（清空預設清單後只加入規格列出的），並以測試證明預設清單沒有漏進來。`input` 的 `submit`／`button`／`reset` 以 `value` 文字取代、`button` 的文字保留（S1）。
3. **圖片**（5.8 第 1、7、8 點，ADR-0007 第 8 點）：`cid:` 對應內嵌部分（去掉角括號、解碼百分比編碼、不分大小寫）；已下載的部分以 `IMessagePartContent` 讀取，依內容的開頭判斷是 PNG／GIF／JPEG／WebP 才以 `data:` 網址寫入；單張 5 MB、每封合計 25 MB（內嵌與遠端合計、依出現順序）；超過或格式不支援的改為佔位並列入 `InlineSectionsForAttachments`；未下載的列入 `PendingInlineSections`。郵件自己寫的 `data:` 網址一律移除。佔位保留 `width`／`height` 屬性，不顯示破圖。
4. **遠端資源**（5.8 第 3 ～ 6 點）：`img` 的 `src`、`background` 屬性、CSS `background`／`background-image` 中的 `url()`。預設改為佔位、計入 `RemoteResourceCount`；放行時以 `IRemoteImageFetcher` 平行取得（同時最多 6 個、每張逾時由取得端負責）並以 `data:` 寫入，失敗的維持佔位。追蹤像素依 5.8 第 6 點對所有寄件者移除（放行後也移除）、計入 `TrackersRemoved`、不計入遠端資源數。
5. **引文**（5.9）：標記、只摺疊末端、整封是引文時不摺疊、轉寄的內容不摺疊、純文字的 `>` 行；可摺疊的末端引文以一個帶 `md-quote` 類別的外層元素包起來（歸屬行一起包），`HasQuote`／`QuoteFoldedByDefault` 依規則設定。
6. **自動連結**（5.10 第 1 點）與 **文字與網址不符的連結**計數（5.11 第 4 點、5.10 第 3 點的條件）。
7. **色彩處理的判斷**（5.12 第 2 點）：只判斷並輸出 `Colors`；框架的底色與紙面由閱讀頁依它繪製。`ShowOriginalColors` 為真時一律 `OriginalOnPaper`（純文字除外）。
8. **上限**（5.13）：1,000,000 字元（截斷在元素邊界，`Untruncated` 時不截）、深度 256（子樹以文字取代）、元素 50,000。AngleSharp 處理極深巢狀時注意遞迴造成的堆疊溢位：你的走訪一律不用遞迴，並以五千層的樣本證明。
9. **框架的內容安全政策**固定為 `default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'`（5.16 第 8 點）。
10. **快取**（5.6 第 5 點）：記憶體、最近 100 封，鍵含內文部分的內容雜湊、管線版本、顯示設定、放行狀態；遠端圖片取得失敗的結果不快取。
11. **失敗隔離**（5.6 第 6 點）：一個部分失敗不影響其他部分；不擲出例外（取消除外）；日誌只記郵件識別碼、部分編號與原因。

## 驗收條件

1. **攻擊樣本集**（至少 60 個，涵蓋 `tests/MailDesk.WebView.Tests/Reader/Samples/` 的 24 個與更多：大小寫與實體編碼的 `javascript:`、`data:`／`vbscript:` 連結、SVG 與 MathML 中的指令碼、`<math><mtext><table><mglyph><style>` 這類解析器差異（mutation XSS）、`noscript` 與 `template` 的內容、`style` 中的 `expression`、`behavior`、`@import`、`image-set()`、`-moz-binding`、跳脫過的 `url(\6a avascript…)`、`position: fixed` 的覆蓋、`meta refresh`、`base`、`form`／`button formaction`、`srcset`、`ping`、`target`、`dialog`、`details` 的事件、事件屬性的各種寫法、深層巢狀）：每個樣本的輸出以快照測試固定，並另以規則斷言輸出中沒有任何事件屬性、指令碼、表單元素、非允許的協定、外部的 `url()`、郵件自己的 `data:` 網址。
2. **真實郵件樣本集**（至少 15 封，自行撰寫或改寫為不含真實個人資料、只用 `example.*` 網域的郵件：電子報的表格版型、Outlook／Gmail／Apple Mail／Thunderbird 的回覆與轉寄、中文 Big5 與 UTF-8、純文字、有內嵌圖片與 `cid:`、有追蹤像素）：快照測試固定輸出；內嵌圖片寫成 `data:`；引文偵測符合 5.9。
3. 引文、自動連結、文字與網址不符、色彩處理的判斷、上限、圖片的上限與格式判斷，各有表格化的規則測試。
4. 原始內容不變：測試以內容雜湊證明管線處理前後，內容檔案與輸入的內文文字都沒有被修改。
5. 效能：一封 1 MB 的電子報在 200 毫秒內完成（記錄數值）；五千層巢狀的郵件不造成堆疊溢位、在 1 秒內完成。
6. `Build,Format`、架構測試、Infrastructure 的相關測試通過。

## 注意

- 這個任務只產生框架文件；不碰瀏覽器（P05-04）與閱讀頁（P05-03）。你的輸出會被 P05-03 的頁面放進 `srcdoc`，再由 WebView 測試以真實瀏覽器驗證；你可以在回報中建議要加入 WebView 測試的樣本。
- 在地化：管線產生的文字（例如「無法顯示這段內容」）放在 `RenderingStrings.resx`／`.en.resx`。
