# P05-03 閱讀頁（網頁資產）（建議 Effort：xhigh）

先讀 `briefs/phase-05/common.md`（共同規則），再讀本說明。

## 目標

把 `src/web/src/reader` 的原型改寫成產品的受信任閱讀頁：依規格 5.17 的橋接協定，呈現一個討論串的郵件卡片（5.3、5.4）、每封郵件一個沙箱框架、行內通知與附件列；引文在頁面內切換（5.9 第 6 點）；鍵盤可以走訪；所有固定文字由主機傳入。

## 範圍（只修改這些）

- `src/web/src/reader/`（改寫與新增）、`src/web/src/shared/`（只能新增檔案；既有的 `envelope.ts`、`host.ts`、`tokens.css` 編輯器也在用，不改它們的行為）。
- `src/web/src/reader/fixtures/`（新）：橋接協定每一種訊息至少一份 JSON 範例（主機送出的與頁面送出的），供 vitest 與 Wave 2 的 C# 契約測試共用。
- `tests/MailDesk.WebView.Tests/Reader/` 中與閱讀頁行為直接相關的測試可以更新（訊息型別改名時），但**不修改** `Harness/` 與攻擊樣本，也不改變既有測試釘住的安全事實。

## 協定（你負責 TypeScript 端與範例；C# 端在 Wave 2 依你的範例實作）

- 外框沿用 `shared/envelope.ts`：`type`、`session`、`revision`，只允許列出的欄位；拒絕原因沿用既有的列舉。
- 主機送給頁面：`init`、`showThread`、`updateCard`、`removeCard`、`scrollToCard`、`focusCard`、`clear`；頁面送給主機：`ready`、`rejected`、`toggleCard`、`expandGroup`、`showHidden`、`noticeAction`、`attachmentAction`、`saveAllAttachments`、`detailsToggled`。欄位依規格 5.17 第 2、3 點；你決定確切的欄位名稱與型別，寫成 `reader/protocol.ts` 的型別與驗證函式，並在 `fixtures/` 中為每一種訊息提供範例。驗證要嚴格：每個欄位的型別、字串長度上限、列舉值、陣列長度上限（例如一個討論串最多 500 張卡片、一張卡片最多 100 個附件）。
- 框架：`showThread`／`updateCard` 帶來框架的內容（`frameContent`）與框架的內容安全政策（`frameCsp`），頁面以既有 `frameDocument` 的方式組成 `srcdoc`（政策宣告在最前面、允許頁面量測高度的宣告、`sandbox=""`、`referrerpolicy="no-referrer"`、插入文件之前就設定好沙箱）。引文：內容中末端引文的外層元素帶有 `md-quote` 類別；摺疊時頁面在框架文件中加入隱藏它的樣式並在卡片顯示「⋯」按鈕，切換時重建該框架的 `srcdoc`。色彩處理方式（`theme`、`originalOnPaper`、`mailAdapts`）決定框架的底色與紙面的外框。

## 呈現與互動

1. 卡片依規格 5.3、5.4：摺疊列、展開時的標頭（頭像文字與識別色的 token 名稱由主機給）、收件者摘要與可展開的詳細標頭、行內通知（種類決定圖示與色彩，動作是按鈕）、內文區（骨架、說明文字或框架）、附件列（卡片、進度、「全部另存」）。摺疊群組列與隱藏郵件的提示。
2. 所有來自主機的文字以 `textContent` 設定，不使用 `innerHTML`（框架的 `srcdoc` 除外）。
3. 樣式使用 `shared/tokens.css` 的 CSS 變數（主機會在載入與主題改變時覆寫根元素的變數）；卡片最大寬度 960px、置中；內文字級依設計系統，乘上字級倍率（主機以 CSS 變數傳入）。圓角與留白由頁面繪製。支援 `prefers-reduced-motion` 與主機傳入的減少動態效果。
4. 鍵盤：卡片清單是一個 roving tabindex 的清單（上下鍵在卡片之間移動、Enter 與空白鍵展開或摺疊、Home／End）；通知與附件的按鈕可以 Tab 到；`focusCard` 讓指定卡片取得焦點。所有互動元素有可存取的名稱（來自主機的文字）。
5. 效能：一百封的討論串（每封 20 KB 的內容）可流暢捲動；摺疊的卡片不建立框架；展開時才建立。框架的高度觀察沿用原型的方式（`ResizeObserver` 觀察框架元素，不讀取框架內容）。
6. 頁面收到框架的任何 `postMessage` 一律忽略（沙箱框架不能執行指令碼，收到就表示有問題：回報 `rejected`）。

## 驗收條件

1. vitest：協定的每一種訊息都有接受與拒絕的測試（缺欄位、多欄位、型別錯、超過上限、過期的修訂、不符的工作階段）；`fixtures/` 中的每份範例都通過驗證；引文切換重建 `srcdoc` 且內容安全政策仍在最前面；文字一律以文字節點呈現（以含 `<img onerror>` 的寄件者名稱測試）。
2. WebView 測試（`tests/MailDesk.WebView.Tests/Reader/` 的新類別，使用既有的測試裝置）：在真實 WebView2 中以 `showThread` 顯示 100 封的討論串，捲動到底的過程中受信任頁面最慢一次回應在 100 毫秒內（記錄數值）；框架內無法執行指令碼（沿用既有的攻擊樣本在新頁面上仍全數被擋）；`toggleCard`、`noticeAction`、`attachmentAction` 以開發者工具協定的點擊觸發後，主機收到正確的訊息。
3. `npm run check` 通過；`pwsh scripts/check.ps1 -Check Build,Format,Web` 通過；架構測試通過。
4. 頁面沒有任何寫死的介面文字（`index.html` 的標題也由 `init` 設定）；回報中列出頁面需要的字串鍵與說明，Wave 2 會加入 .NET 的資源檔。

## 注意

- 受信任頁面的內容安全政策在 `reader/index.html`（另見下方「程序配置」）。不得放寬 `script-src`、`frame-src 'none'`、`form-action 'none'`、`base-uri 'none'`。
- 網頁資產不得載入任何外部資源；`vite.config.ts` 不在你的範圍（不產生 `data:` 網址、不產生 source map 的設定維持不變）。
- 不要執行端對端測試；WebView 測試使用既有的測試裝置（它會建立自己的暫存使用者資料夾並在結束時清除）。

## 程序配置（已定案，見 `docs/notes/reader-process-model.md` 與 ADR-0007 第 8 點）

- 郵件框架保留瀏覽器預設的程序隔離，框架不發出任何請求；圖片已由主機以 `data:` 網址寫在 `frameContent` 中。
- 受信任頁面的內容安全政策改為 `default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-src http: https:; form-action 'none'; base-uri 'none'`（規格 5.16 第 7 點）。`frame-src` 不能是 `'none'`：使用者按下郵件中的連結時，政策會先於主機的取消擋下導覽，把郵件換成錯誤頁。
- **框架必須先插入文件並完成排版，之後才指定 `srcdoc`**（目前 `main.ts` 已是這個順序，改寫時保留，並保留它的註解所說明的原因）：反過來時獨立程序的框架高度會錯而且不再修正。`ReaderProcessModelTests` 已把這個行為固定下來。
- 主機只允許框架的 `about:blank`（插入時）與 `about:srcdoc` 導覽，其他一律取消；頁面不需要處理連結點擊。
