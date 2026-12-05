# P07-02 編輯器（網頁資產）

- **Effort**：high　**依賴**：P07-01（已完成）
- **先讀**：`common.md`、`editor-protocol.md`（你與 P07-03 共同的契約）、規格 7.4 第 10、11、13 點、7.5、7.6 第 4 點、7.12 第 5 點；ADR-0007 第 13 ～ 20 點；`docs/notes/web-content-verification.md` 中編輯器的段落（Phase 1 的實測：組字、貼上、橋接）。

## 目標

把 Phase 1 的編輯器原型（`src/web/src/editor`）做成完整的撰寫編輯器：`editor-protocol.md` 的整個網頁端，包含 schema、具型別的節點、命令、貼上管線、圖片、純文字模式、HTML 與純文字序列化器、組字規則與橋接。

## 範圍（獨佔）

- `src/web/src/editor/**`（可以改寫原型的任何部分）、`src/web/src/shared/**` 中只有編輯器使用的部分（閱讀頁也使用的 `envelope.ts`、`host.ts`、`tokens.css` 只能做向後相容的增加，閱讀頁的測試必須照樣通過）。
- `src/web/package.json`、`package-lock.json`：可以新增套件（Tiptap 的擴充、`dompurify` 等），一律釘選確切版本；新增的套件在回報中列出名稱、版本與授權（必須與 GPL-3.0-or-later 相容）。
- `tests/MailDesk.WebView.Tests/Editor/**`：Phase 1 的編輯器 WebView 測試與它的測試用協定（`EditorProtocol.cs`、`EditorSession.cs`）；更新到新的協定。這些測試在真實的 WebView2 中執行、不需要前景，可以執行。
- 不碰 `src/web/src/reader/**`、`src/MailDesk.*`（主機端是 P07-03）。

## 內容

1. **Schema**：`editor-protocol.md` 第 2 節的節點、標記與屬性，`parseHTML` 與 `renderHTML`；具型別的節點不從 HTML 解析。色盤 `c1` ～ `c10` 的色值在網頁端定義（淺色與深色主題下都可讀；序列化時輸出淺色的色值）。編輯器內的呈現只用類別（內容安全政策不允許行內樣式）。
2. **命令**：第 5 節的全部命令；Tab／Shift+Tab 在範本變數之間移動（`nextVariable`、`previousVariable`），在清單中縮排；其他位置的 Tab／Shift+Tab 送出 `focusLeave`。Enter 在引述的空段落跳出引述、在程式碼區塊是軟換行；文件開頭的 Backspace 不刪除下方的具型別節點。
3. **具型別的節點的 NodeView**：簽名（以可信任的 HTML 顯示，因為它由本編輯器序列化；但仍以 `DOMParser` 解析後只插入 schema 允許的元素，不使用 `innerHTML` 直接插入字串）、引文（摺疊時只有展開按鈕；展開時以 `sandbox=""` 的 `srcdoc` 框架顯示 `setQuoteDisplay` 的 HTML，框架高度依內容調整的作法參考閱讀頁的 `frame.ts`；移除、改為可編輯的按鈕；改為可編輯送出 `requestConfirm`）、轉寄標頭、範本變數（醒目樣式，選取後輸入即取代）、內嵌圖片（`setImageSources` 的網址，沒有時顯示替代文字的佔位）。
4. **貼上管線**（規格 7.5 第 3 點）：消毒（`dompurify` 或等效、只允許 schema 會用到的元素與屬性）→ 轉換規則（隱藏元素、1×1 圖片、Word 清單、表格、等寬段落、近黑近白的色彩與預設字級、連續空段落、`data:` 圖片改走 `imagePasted`、遠端圖片丟棄）→ schema 解析；被攤平或丟棄的內容以 `pasteReport` 回報。純文字貼上依規格。`importHtml` 用同一條管線。
5. **純文字模式**（`format: plain`）：只有段落與文字；`convertToPlain`、`convertToHtml`（主機已確認）。
6. **序列化器**（規格 7.5 第 7 點、7.4 第 13 點）：HTML 片段（`<div dir="auto">`；標記用 `strong`、`em`、`u`、`s`、`code`、`a href`；色彩與字級、對齊與縮排用行內樣式；表格；`<img src="cid:…">`；簽名包在 `<div class="maildesk-signature">`；引文為 `gmail_quote_attribution` 加 `blockquote.gmail_quote`（回覆加左框線樣式，轉寄不加）；轉寄標頭）與純文字（段落為行、清單、引述加 `> `、連結、圖片、簽名的 `-- ` 分隔、引文每行加 `> `、原本以 `>` 開頭的加一層）、`userText`、`unfilledVariables`。序列化的 HTML 一律重新消毒過的結構產生，不直接串接不可信字串（`quote.html` 原樣放進 blockquote 之前已由主機消毒，序列化器只負責包住它）。
7. **組字**：沿用原型已驗證的規則（第 3 節最後一點）。
8. **橋接**：第 4、6 節的全部訊息，嚴格驗證（多餘欄位、型別、修訂、工作階段）。`selection` 節流。

## 驗收條件

- 序列化器的單元測試（vitest）：每種標記、區塊與具型別節點的 HTML 與純文字輸出；引文在回覆與轉寄的差異；簽名與純文字的 `-- `；`userText` 不含簽名、引文與轉寄標頭；空白範本變數的計數。
- 貼上樣本的單元測試：Word（含 `mso-list` 清單與表格）、Excel（表格）、Gmail（`gmail_quote`、`gmail_default`）、Outlook（`MsoNormal`、隱藏的預覽文字、1×1 追蹤像素）；每個樣本斷言結果文件與 `pasteReport` 的數字。樣本放在 `src/web/src/editor/fixtures/`。
- 組字模擬測試：組字期間沒有 `changed`、主機的修改與讀取被以 `composing` 拒絕、結束後一次 `changed`。
- 協定測試：每種主機訊息的合法與不合法形式（未知型別、工作階段、過期修訂、多餘欄位、不符 schema 的文件、具型別節點的數量與位置規則）。
- 回覆與轉寄保留原信內嵌圖片：含 `<img src="cid:x">` 的 `quote.html` 序列化後仍保留 `cid:x`；`setImageSources` 只改變顯示、不改變序列化。
- WebView2 測試（`tests/MailDesk.WebView.Tests/Editor`）更新並通過：橋接往返、組字、貼上、序列化（至少一個以真實 WebView2 驗證 `importHtml` 與 `content` 的往返）。
- `pwsh scripts/check.ps1 -Check Web` 通過；閱讀頁的既有測試照樣通過。

## 禁止事項

- 不在編輯器頁面使用行內樣式、`eval`、外部資源或網路。
- 不讓貼上或 `importHtml` 產生具型別的節點。
- 不修改閱讀頁的行為。
