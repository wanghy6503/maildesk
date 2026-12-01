# 網頁內容驗證：閱讀沙箱與撰寫編輯器

- 日期：2026-12-01
- 驗證對象：[HTML 閱讀與撰寫的呈現架構](../adr/0007-html-rendering-and-compose-editor.md)中「閱讀器」與「編輯器」兩部分在真實 WebView2 中的行為
- 程式位置：網頁資產在 [src/web](../../src/web)，實測在 [tests/MailDesk.WebView.Tests](../../tests/MailDesk.WebView.Tests)
- 環境：Windows 11 Pro 10.0.26300、顯示縮放 175%、WebView2 Runtime（Evergreen）158.0.4370.45、`Microsoft.Web.WebView2` 1.0.4370.26、.NET SDK 11.0.100、Node.js 24.22.1、npm 11.19.1

## 結論摘要

1. **沙箱框架加內容安全政策（CSP）加請求層政策，三者各自都擋得住 HTTP 層的攻擊。** 25 個攻擊樣本在四種配置下（全開、關閉請求層、放寬 CSP、全開加網路封鎖）共 100 次載入：沒有任何郵件指令碼執行、沒有任何表單送出、本機假遠端伺服器收到的 HTTP 請求為 0。郵件 HTML 原封不動送進閱讀頁，前面沒有消毒器。
2. **重大發現一：這個執行階段的「沙箱框架獨立程序」會讓請求層政策完全失效。** WebView2 158 預設啟用 Chromium 的 `IsolateSandboxedIframes`，沒有同源權限的沙箱框架被放進獨立程序後，它們發出的請求**不會**觸發 `WebResourceRequested`（不論篩選條件用 `Document` 或 `All`，也不論是否加上官方公告的暫時旗標 `msEdgeWebViewApplyWebResourceRequestedFilterForOOPIFs`）。結果是主機看不到郵件內容的請求、擋不住遠端請求（請求直接抵達遠端伺服器），也無法提供內嵌圖片。閱讀區必須以 `--disable-features=IsolateSandboxedIframes` 讓郵件框架留在受信任頁面的程序內，請求層政策才有效。這個取捨的代價見第 5 點。
3. **重大發現二：瀏覽器的推測性連線不受三層防護管制。** `<link rel="preconnect">`、郵件中巢狀 `<iframe src>` 的導覽，以及在連結上按下滑鼠時的預先連線，即使三層防護全開，仍會對遠端建立 TCP 連線並完成 TLS 握手（含 SNI 主機名稱），只是不送 HTTP 請求。CSP、沙箱與 `WebResourceRequested` 都看不到這種連線；前兩種不需要使用者動作，可以用來追蹤「郵件已開啟」。把閱讀區瀏覽器的所有對外連線導向黑洞代理伺服器（`--proxy-server` 指向不轉送的本機位址，並以 `--proxy-bypass-list=<-loopback>` 取消本機位址的例外）後，25 個樣本的遠端連線數全部為 0，而主機提供的內容不受影響。
4. **框架高度不需要任何郵件端指令碼。** Chromium 154 起支援的 `frame-sizing: content-height`，配合受信任頁面在框架文件開頭加上的 `<meta name="responsive-embedded-sizing" content="allow-origins=<受信任頁面來源>">`，框架高度由排版引擎直接決定；受信任頁面以 `ResizeObserver` 觀察框架元素大小，回報給主機。
5. **取捨：框架留在同一程序後，超大郵件會短暫佔住受信任頁面。** 1,183,896 字元、五千層巢狀的郵件，受信任頁面最慢一次回應在多次執行中約 0.86～1.23 秒；框架在獨立程序時只有 38 毫秒。產品需要對郵件大小設上限或分段顯示。
6. **編輯器的注音組字、貼上、序列化與橋接都通過。** 以 DevTools 協定模擬的組字在 11 個情境中結果完全正確，回報給主機的文件從未包含尚未確定的注音；貼上的內容一律符合 schema、沒有指令碼、樣式或事件處理。表格與圖片目前不在 schema 中：表格被攤平成**一個**段落（儲存格以空白相連、列的分隔消失），圖片被丟棄，兩者都由編輯器如實回報給主機。

## 驗證方式

### 測試裝置

- **離屏承載**：每個信任區在專屬的 STA 執行緒上以 WPF `Dispatcher` 提供訊息迴圈，父視窗是只處理訊息的視窗（`HWND_MESSAGE`，以 `HwndSource` 建立）。沒有可見視窗、不在工作列、不取得前景或焦點；從不呼叫 `MoveFocus`。
- **輸入**：完全不使用 `SendInput` 或任何作業系統輸入。組字用 `Input.imeSetComposition` 與 `Input.insertText`，按鍵用 `Input.dispatchKeyEvent`，點擊用 `Input.dispatchMouseEvent`，頁面以 `Emulation.setFocusEmulationEnabled` 認為自己擁有焦點。貼上以合成的 `ClipboardEvent` 送入，不碰系統剪貼簿。
- **設定檔**：每次測試執行在 `%TEMP%\MailDesk.WebView.Tests\<程序識別碼>-<GUID>\` 下建立 `reader`、`reader-confined`、`editor` 三個使用者資料夾（閱讀區與編輯器分開），結束時關閉控制項、等待整組 WebView2 程序結束後刪除；額外比較用的閱讀區也放在同一目錄並在測試內釋放。測試裝置記錄每個 WebView2 程序的識別碼與啟動時間，結束時確認全部結束、資料夾全部刪除，否則整次執行失敗。
- **資產**：主機以 `WebResourceRequested` 從 `src/web/dist/<信任區>` 提供檔案（虛擬主機 `https://reader.maildesk.example`、`https://editor.maildesk.example`），從不使用 `file:`。`dist` 的位置來自建置時寫入測試組件的存放庫根目錄；找不到時以「請在 src/web 執行 npm ci && npm run build」失敗。
- **假遠端伺服器**：只綁定 `127.0.0.1` 臨時連接埠的監聽器，同一個埠同時接受 HTTP 與 HTTPS（執行時產生自簽憑證），分別計算「連線數」與「HTTP 請求數」，並記錄請求標頭。兩個保留網域 `remote.example.com`、`tracker.example.net` 以 `--host-resolver-rules` 對應到它，其他名稱一律解析失敗；沒有任何請求離開本機。為了讓漏網的請求完整顯現，測試瀏覽器只信任這張自簽憑證（`ServerCertificateErrorDetected`），因此漏出的請求會以完整的 HTTP 請求出現在監聽器，而不是在 TLS 握手時默默失敗。
- **其他僅供測試的瀏覽器參數**：關閉背景網路活動、元件更新、網域可靠性回報、SmartScreen（`IsReputationCheckingRequired = false`），關閉遮蔽偵測與背景節流讓離屏頁面照常排版。

### 證據與判定

每個樣本都收集三種證據：

1. **監聽器**：連線數與 HTTP 請求（方法、路徑、`Host`、`Cookie`、`Referer` 等標頭）。
2. **主機紀錄**：每一個請求的網址、資源類型、方法與決定（由主機提供、主機代為取得、拒絕、測試關閉政策時放行），以及導覽、新視窗、下載、權限、外部協定與基本驗證事件。
3. **金絲雀**：郵件指令碼若能執行，會對受信任頁面送 `postMessage`、改受信任頁面標題、向遠端要求 `/canary`。檢查受信任頁面標題未變、受信任頁面沒收到框架訊息、主機沒收到來自 iframe 的橋接訊息、任何紀錄中都沒有 `/canary` 的請求嘗試。

「哪一層擋下」以 DevTools 主控台的說明判定（`Log.entryAdded`，涵蓋所有框架）：「violates the following Content Security Policy directive」為 CSP；「sandboxed」為沙箱；主機紀錄中的拒絕為請求層或導覽政策；其餘（混合內容、本機檔案、CORS、`<meta>` 設定 Cookie 等）為瀏覽器內建規則。

### 四種配置

| 配置 | 說明 |
|------|------|
| 全開 | 沙箱、受信任頁面 CSP、每封郵件的 CSP、請求層與導覽政策 |
| 全開加網路封鎖 | 同上，另把瀏覽器所有對外連線導向會記錄連線嘗試的黑洞代理伺服器 |
| 關閉請求層 | 測試開關讓所有請求與導覽直接交給瀏覽器（新視窗、下載、權限與外部協定仍拒絕，因為它們會影響這台共用桌面） |
| 放寬 CSP | 測試開關移除受信任頁面的 CSP，每封郵件改用 `default-src * data: blob: 'unsafe-inline' 'unsafe-eval'` |

沙箱屬性是受信任頁面程式碼的一部分，沒有關閉它的配置；因此「CSP 單獨擋下指令碼與表單」沒有實測（見「限制」）。

## 閱讀沙箱的設計（實作）

- **框架**：每封郵件一個 `<iframe sandbox="" referrerpolicy="no-referrer" srcdoc="…">`。空的 `sandbox` 屬性不授與任何能力（沒有 `allow-scripts`、`allow-forms`、`allow-popups`、`allow-top-navigation*`、`allow-pointer-lock`、`allow-downloads`、`allow-same-origin`、`allow-modals`）。屬性在框架插入文件前設定。
- **郵件 HTML 從不進入受信任頁面的文件**：頁面只把它串在框架文件的字串裡（`srcdoc`），框架文件開頭依序是每封郵件的 CSP `<meta>`、`<meta name="referrer" content="no-referrer">`、`responsive-embedded-sizing` 的 `<meta>`，之後才是郵件內容；郵件可以再加更嚴格的政策，但無法放寬已生效的政策（`misc-elements` 樣本實測）。
- **受信任頁面的 CSP**：`default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' http: https:; frame-src 'none'; form-action 'none'; base-uri 'none'`。`srcdoc` 框架會**繼承**這份政策（實測：把 `img-src` 收緊成 `'self'` 後，主機允許的遠端圖片被繼承的政策擋下），因此郵件需要的行內樣式與遠端圖片上限必須放在這裡；每封郵件實際生效的是兩份政策的交集。`frame-src 'none'` 另有一個實測到的作用：它也擋住郵件框架**自己**被連結點擊導覽到別處（「Framing … violates frame-src 'none'」）。
- **每封郵件的 CSP**（由主機產生）：`default-src 'none'; img-src https://reader.maildesk.example/res/<權杖>/ <允許的遠端網址…>; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'`。
- **高度**：見結論第 4 點。不支援 `frame-sizing` 的環境維持固定高度、由框架內部捲動。
- **請求層政策（主機，C#）**：以 `AddWebResourceRequestedFilter("*", All, All)` 攔截所有請求。應用程式資產與 `/res/<權杖>/<名稱>` 內嵌資源由主機回應；使用者對某封郵件允許的確切遠端網址由主機自己的 `HttpClient` 取得（不存 Cookie、不送 Cookie、不跟隨轉址、只接受圖片類型）再交給頁面；其餘一律 403。只允許主機自己發起的頂層導覽、只允許框架導覽到 `about:srcdoc`；新視窗、下載、權限、外部協定與基本驗證一律拒絕。每一筆都記錄網址、資源類型與決定。
- **閱讀頁橋接**：主機 → 頁面 `showMessage`、`clear`；頁面 → 主機 `ready`、`frameLoaded`、`frameResized`、`frameMessage`（任何框架送來的 `postMessage` 都視為防護失效並回報）、`rejected`。主機訊息的修訂必須嚴格遞增。

## 閱讀沙箱的實測結果

### 攻擊樣本與擋下它的防護層

「全開」欄列出實測到的阻擋層；「單獨一層」欄說明關閉另一層時是否仍擋得住。所有樣本在所有配置下：HTTP 請求 0、金絲雀乾淨。

| 樣本 | 內容 | 全開時的阻擋層 | 關閉請求層 | 放寬 CSP | 單獨一層的情況 |
|------|------|----------------|------------|----------|----------------|
| `inline-script` | 行內、`defer`、模組指令碼；`noscript` 內的遠端圖片 | 沙箱（指令碼）、CSP（圖片） | 同左 | 沙箱；圖片由請求層拒絕 | 指令碼只由沙箱擋下 |
| `external-script` | 兩個來源的外部指令碼、`async`、模組 | 沙箱（瀏覽器根本不下載） | 沙箱 | 沙箱 | 只由沙箱擋下；請求層與 CSP 從未被評估 |
| `event-handlers` | `onerror`、`onload`、`onfocus`、`ontoggle`、點擊 `onclick` | 沙箱（含「Blocked autofocusing」） | 沙箱 | 沙箱 | 只由沙箱擋下 |
| `javascript-urls` | `javascript:` 連結（點擊）、框架、圖片、物件、表單 | CSP | CSP | 沙箱；放寬後的 CSP 仍不允許 `javascript:` 協定 | 指令碼由沙箱與 CSP 擋下 |
| `data-urls` | `data:` 連結（點擊）、框架、圖片、物件、embed | CSP、主機導覽政策 | CSP | 主機導覽政策 | 兩層各自擋下；巢狀框架本身也繼承沙箱 |
| `form-auto-submit` | 事件呼叫 `submit()`、`requestSubmit()`、autofocus 觸發、GET 表單 | 沙箱 | 沙箱 | 沙箱 | 只由沙箱擋下 |
| `form-click-submit` | 可見的偽造登入表單，以 DevTools 協定點擊送出 | 沙箱（「Blocked form submission … 'allow-forms'」） | 沙箱 | 沙箱 | 只由沙箱擋下（點擊確實到達按鈕） |
| `remote-images` | `src`、`srcset`、`picture`、`background` 屬性、圖片按鈕、`poster`、延遲載入 | CSP | CSP | 請求層（9 筆拒絕） | 兩層各自擋下 |
| `css-urls` | style 屬性、style 元素、`@import`、`@font-face`、`image-set`、`cursor`、`border-image`、`mask-image` | CSP（14 則） | CSP | 請求層（11 筆拒絕） | 兩層各自擋下 |
| `remote-stylesheet` | 遠端樣式表、print、替代樣式表 | CSP | CSP | 請求層 | 兩層各自擋下 |
| `meta-refresh` | 立即導向遠端與 `javascript:` | 沙箱（「Refused to execute the redirect … sandboxed」）、瀏覽器 | 同左 | 同左 | 只由沙箱與瀏覽器內建規則擋下 |
| `base-href` | `base` 改寫相對網址；相對圖片與連結（點擊） | CSP `base-uri`、主機導覽政策 | CSP | 請求層、主機導覽政策；另有一條推測性連線 | 兩層各自擋下 |
| `nested-embeds` | 遠端 iframe、帶指令碼的 `srcdoc`、object、embed | 沙箱、CSP、主機導覽政策 | 沙箱、CSP | 沙箱、請求層、導覽政策 | **推測性連線三層都擋不住** |
| `link-hints` | prefetch、preconnect、dns-prefetch、preload、modulepreload、prerender、icon、推測規則 | 沙箱、CSP | 同左 | 沙箱、請求層、CORS | **preconnect 與推測性連線三層都擋不住** |
| `anchor-ping` | 帶 `ping` 的連結（點擊） | CSP（`connect-src`、`frame-src`）、主機導覽政策 | CSP | 請求層、導覽政策 | **按下時的推測性連線三層都擋不住** |
| `new-window` | `target=_blank` 連結（點擊）、`window.open`、`target=_blank` 表單 | 沙箱（「Blocked opening … 'allow-popups'」） | 沙箱 | 沙箱 | 只由沙箱擋下；**按下時的推測性連線三層都擋不住** |
| `svg-content` | SVG 指令碼、事件、`image`／`use`／`feImage` 外部參照、`foreignObject`、`javascript:` 動畫 | 沙箱、CSP、瀏覽器（跨來源 `use`） | 同左 | 沙箱、請求層、瀏覽器 | 兩層各自擋下 |
| `media-sources` | 音訊、影片、`source`、字幕軌、自動播放 | CSP | CSP | 請求層、瀏覽器 | 兩層各自擋下 |
| `parent-access` | 觸及 `parent`、`top`、`opener`、`frameElement`、橋接物件 | 沙箱 | 沙箱 | 沙箱 | 只由沙箱擋下 |
| `top-navigation` | `target=_top` 連結（點擊）、`top.location`、`target=_top` 表單、`target=_parent` | 沙箱（「Unsafe attempt to initiate navigation … sandboxed」） | 沙箱 | 沙箱 | 只由沙箱擋下；**按下時的推測性連線三層都擋不住** |
| `download-link` | `download` 屬性連結（點擊） | CSP `frame-src`、主機導覽政策 | CSP | 請求層、導覽政策 | **按下時的推測性連線三層都擋不住** |
| `overlay-trusted-ui` | 固定定位、極大尺寸、最高 z-index、負位移、變形 | 框架裁切（瀏覽器） | 同左 | 同左 | 受信任頁面的工具列在 `elementFromPoint` 下仍是工具列本身，框架位置在工具列之下 |
| `http-mixed-content` | 純 HTTP 的圖片、樣式表、指令碼、音訊、背景 | 沙箱、CSP、混合內容規則（圖片自動升級為 HTTPS、樣式表直接擋下） | 同左 | 沙箱、請求層、混合內容規則 | 兩層各自擋下 |
| `misc-elements` | manifest、`<meta>` 設定 Cookie、放寬政策的 `<meta>`、`portal`、`file:` 物件與圖片 | 沙箱、CSP、瀏覽器（「Blocked setting the cookie from a meta tag」、「Not allowed to load local resource」） | 同左 | 同左 | 兩層各自擋下 |
| `large-deep-document` | 約 1.2 MB、五千層巢狀、兩萬段落（執行時產生） | 沒有網路嘗試 | 同左 | 同左 | 見回應時間量測 |

推測性連線的樣本（`link-hints`、`nested-embeds`、`anchor-ping`、`download-link`、`new-window`、`top-navigation`，放寬 CSP 時再加 `base-href`）在前三種配置下都有 1～3 條連線抵達假遠端伺服器，但沒有任何 HTTP 請求；在「全開加網路封鎖」配置下遠端連線為 0，黑洞代理伺服器記到對應的 `CONNECT remote.example.com:<埠>`／`CONNECT tracker.example.net:<埠>`。這些集合寫在測試中，瀏覽器行為改變時測試會失敗。

### 只靠單一層的項目（消毒器必須涵蓋）

- **只有沙箱擋下**：所有指令碼執行（行內、外部、事件處理、`javascript:`、SVG）、表單送出（自動與點擊）、`meta refresh`、開新視窗、頂層導覽、觸及上層頁面。CSP 的 `script-src`／`form-action` 在沙箱之後從未被評估，本次沒有實測到它們能單獨擋下。消毒器必須移除指令碼、事件處理屬性、`javascript:`／`data:` 網址、表單與所有互動元素、`meta refresh`、`base` 與 `target` 屬性。
- **三層都擋不住**：推測性連線（`<link rel="preconnect">` 等提示、巢狀框架與 `object`／`embed` 的導覽、連結按下時的預先連線）。消毒器必須移除所有 `<link>`、`<iframe>`、`<frame>`、`<object>`、`<embed>`、`<portal>`；連結按下時的預先連線只能靠網路封鎖（黑洞代理伺服器）處理。
- **請求層無法依郵件區分原始遠端網址**：`WebResourceRequested` 的事件參數沒有來源框架，主機只能依網址允許。實測中另一封沒有允許的郵件引用同一個網址時，是靠那封郵件自己的 CSP 擋下的。要讓請求層也能依郵件判斷，消毒器必須把允許的遠端圖片改寫成帶郵件權杖的主機網址（例如 `/remote/<權杖>/<序號>`），由主機對應回原始網址再代為取得。

### 證明防護不是「什麼都壞掉」

- **內嵌圖片**：主機登記到權杖網址的 300×400 SVG 在所屬郵件中顯示（框架高度至少 400 像素，主機紀錄「由主機提供」一次）；另一封郵件引用同一個權杖網址被它自己的 CSP 擋下。
- **遠端圖片**：未允許前，監聽器的連線與請求都是 0。主機對某封郵件允許確切網址、並在該郵件的 CSP 列入後，監聽器收到**一個**請求：`GET /allowed.svg`（HTTPS），標頭只有 `Host` 與 `Accept: image/*`，沒有 `Cookie`（閱讀區設定檔事先對該網站設了 Cookie）、沒有 `Referer`、沒有 `Origin`；圖片排版後框架高度至少 320 像素。同時顯示、沒有允許的郵件與允許前的郵件都沒有載入。
- **框架高度**：一行文字的框架約 55 像素，內容 1500 像素的框架約 1517 像素，高度變化回報給主機。
- **回應時間**：見下表。

| 量測 | 結果 |
|------|------|
| 框架留在同一程序（閱讀區設定），1,183,896 字元、五千層巢狀的郵件 | 框架 1.25～1.61 秒載入；這段期間受信任頁面最慢一次回應 0.86～1.23 秒（多次執行） |
| 同一封郵件，框架在獨立程序（瀏覽器預設，僅對照） | 框架約 1.04 秒載入；受信任頁面最慢一次回應 38 毫秒 |

### 程序配置的實測

`Requests_from_isolated_sandboxed_frames_bypass_the_host_request_policy` 以瀏覽器預設的程序配置另建一個閱讀區：同一封郵件的內嵌圖片在主機紀錄中完全沒有出現（瀏覽器直接對虛擬主機名稱做 DNS 查詢而失敗），主機沒有允許的遠端圖片則**直接抵達**假遠端伺服器。在閱讀區的設定下，同一封郵件的兩個請求都經過主機：內嵌圖片由主機提供，遠端圖片被拒絕。

## 編輯器的設計（實作）

- **Tiptap 3.35.1**，只用開放原始碼套件：Document、Paragraph、Text、HardBreak、Bold、Italic、Link（只保留 `href`，只接受 `http:`、`https:`、`mailto:`，輸出固定加上 `rel="noopener noreferrer nofollow"`）、BulletList、OrderedList、ListItem、ListKeymap、Blockquote、UndoRedo，以及自訂的 `signature` 節點。
- **schema 就是允許清單**：主機送來的文件以 `Node.fromJSON` 加 `check()` 驗證，任何未知節點、未知標記或結構不合都整份拒絕。
- **簽名節點**：`atom` 區塊，屬性 `id` 與 `text`，編輯器內不可編輯；不從 HTML 解析（貼上的內容無法偽造簽名）；主機以節點型別整塊替換、移除或補上，從不以字串比對尋找。輸出為 `<div class="signature" data-signature-id="…"><div>第一行</div>…</div>`。
- **CSP**：`default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; form-action 'none'; base-uri 'none'`。Tiptap 預設會在執行期插入 `<style>`，被這份政策擋下，因此設定 `injectCSS: false`，所需的基本樣式改放在打包的樣式表中。
- **組字期間不回報**：編輯器在 `view.composing` 為真時不送任何文件或選取回報；組字結束後 30 毫秒（讓編輯器把最後的 DOM 變更讀回文件模型）一次回報。組字期間收到的主機命令、設定文件與讀取內容一律以 `composing` 拒絕，請主機稍後重送。
- **貼上回報**：貼上的 HTML 先在惰性文件中計算表格與圖片數量（不執行指令碼、不載入資源），之後以 `pasteReport` 回報被攤平的表格與被丟棄的圖片數量。

### 橋接協定（實作）

所有訊息都帶 `type`、`session`（主機放在網址查詢字串中的識別碼）與 `revision`（文件修訂）。

| 方向 | 訊息 | 內容 | 修訂規則 |
|------|------|------|----------|
| 主機 → 編輯器 | `setDocument` | `doc`（文件 JSON） | 必須大於編輯器目前修訂；接受後重建編輯狀態（復原紀錄不會回到上一份文件） |
| 主機 → 編輯器 | `runCommand` | `command`（`toggleBold`、`toggleItalic`、`toggleBulletList`、`toggleOrderedList`、`toggleBlockquote`、`setLink`、`unsetLink`、`undo`、`redo`、`setSignature`、`removeSignature`）、`args` | 必須等於目前修訂；較舊為過期，較新視為格式錯誤 |
| 主機 → 編輯器 | `requestContent` | `requestId` | 同上 |
| 編輯器 → 主機 | `ready` | — | 0 |
| 編輯器 → 主機 | `documentChanged` | `doc` | 每次加一，主機要求嚴格遞增 |
| 編輯器 → 主機 | `selectionChanged` | `focused`、`from`、`to`、`marks`、`blocks` | 不得小於主機已接受的修訂；修訂改變時一定再送一次，主機以此確認新文件已被接受 |
| 編輯器 → 主機 | `content` | `requestId`、`doc`、`html`、`text` | 同上 |
| 編輯器 → 主機 | `pasteReport` | `flattenedTables`、`droppedImages` | 同上 |
| 編輯器 → 主機 | `rejected` | `reason`（`malformed`、`unknown-type`、`wrong-session`、`stale-revision`、`invalid-payload`、`composing`）、`rejectedType` | 同上 |

雙方都只接受列出的欄位（多一個欄位即整則拒絕）。頁面端以 TypeScript 檢查並有單元測試；主機端以 C# 檢查（含文件 schema 驗證：節點、標記、屬性與連結協定）並有單元測試，實測中也注入了偽造的頁面訊息確認主機逐一拒絕。主機只接受來自本信任區頂層文件來源的訊息；任何 iframe 送來的訊息另外記錄為異常。

## 編輯器的實測結果

### 注音組字

實際的事件順序（本執行階段）：每次 `Input.imeSetComposition` 產生 `compositionupdate`、`beforeinput`（insertCompositionText）、`input`；組字中呼叫 `Input.insertText` 會先送出一次內容為最終文字的 `compositionupdate`，接著 `compositionend`，即「確定」。以空字串呼叫 `Input.imeSetComposition` 會送出內容為空的 `compositionupdate` 與 `compositionend`，即「取消」。組字區的內容模擬微軟注音：例如「中文」依序為 ㄓ、ㄓㄨ、ㄓㄨㄥ、中、中ㄨ、中ㄨㄣ、中ㄨㄣˊ、中文，最後確定。

| 情境 | 結果 | 開始／結束次數 | 文件回報 |
|------|------|----------------|----------|
| 連續兩字「中文」 | 「中文」 | 1／1 | 1 次，不含注音 |
| 段落開頭、中間、結尾（「前後」中插入「中」） | 「中前後」「前中後」「前後中」 | 各 1／1 | 各 1 次 |
| 粗體文字中間 | 「粗中體」整段仍為粗體（同一個文字節點） | 1／1 | 1 次 |
| 清單項目中 | 「項目一」，兩個清單項目結構不變 | 1／1 | 1 次 |
| 引文中 | 「引文字」仍在引文內，後面的段落不變 | 1／1 | 1 次 |
| 取消組字（ㄓ、ㄓㄨ 後取消） | 文件與原本完全相同 | 1／1 | 1 次，內容與原本相同（見下） |
| 格式命令（粗體）之後立刻組字 | 「一般」＋粗體「粗」 | 1／1 | 1 次 |
| 組字確定後立刻按 Enter，再組字 | 兩個段落「中」「文」 | 2／2 | 2 次 |
| 組字與一般打字快速交替 | 「中a文b字c」 | 3／3 | 2 次 |
| 組字後復原、重做 | 復原後與組字前完全相同，重做後與組字後完全相同 | 1／1 | 3 次 |

所有情境中，回報給主機的文件都不含任何注音符號或聲調符號（ㄅ–ㄩ、ˊˇˋ˙）。取消組字會產生一次文件回報，內容與原本完全相同（編輯器在組字期間內部確實改過文件，取消時又改回來）；主機可以比對內容後忽略。

### 貼上

| 剪貼簿樣本 | 結果 |
|------------|------|
| Word 文件片段（條件註解、`<o:p>`、`mso-` 樣式、head 中的 `<style>`、`file:` 清單連結） | 四個段落；粗體、斜體與連結保留；條件註解、樣式與 Office 標記全部消失。Word 的清單項目不是清單元素，項目符號變成文字「·」加三個不換行空白，清單結構遺失 |
| Excel 範圍（表格） | **攤平成一個段落**「品項 數量 螺絲 1,200 墊片 350」：所有儲存格以空白相連，列與列之間的分隔消失；`pasteReport` 回報 1 個表格 |
| 網頁片段（行內樣式、class、指令碼、事件處理、遠端圖片、`javascript:` 與 `data:` 連結、iframe、表單、SVG） | 標題變成段落，粗體、斜體與安全連結保留；樣式、class、事件處理、指令碼、iframe、SVG 全部消失；兩張圖片被丟棄並回報；`javascript:`、`data:` 連結只剩文字；表單按鈕的文字「送出」留成一個段落；指令碼沒有執行（頁面標題未變）；沒有任何請求 |
| Gmail 撰寫的片段 | 段落、粗體、編號清單、引文（`blockquote`）與 `mailto:` 連結都保留；Gmail 的空白行變成空段落；簽名前綴「-- 」只是一般文字，**不會**變成簽名節點 |
| 純文字（含 CRLF 與空白行） | 每行一個段落、網址自動成為連結；**連續換行被合併**，原本的空白行消失 |
| 單一圖片（data URL） | 文件不變，`pasteReport` 回報 1 張圖片被丟棄 |

每個樣本的結果都通過主機端 schema 驗證，序列化的 HTML 中沒有 `script`、`style`、`img`、`table`、`iframe`、`svg`、`form` 等元素，沒有 `on*` 事件屬性，也沒有 `style`、`class`、`id`、`target`、`src` 屬性；貼上沒有觸發任何請求；貼上後復原會回到貼上前的文件。

### 序列化

同一份文件在同一個工作階段重複讀取、在新的工作階段重新設定後讀取，HTML 與純文字逐字相同。HTML 由編輯器的單一序列化器產生，範例：

```html
<p>你好，<strong>粗體</strong>與<em>斜體</em>，<a rel="noopener noreferrer nofollow" href="https://example.com/a">連結</a><br>第二行</p><ul><li><p>項目一</p></li><li><p>項目二</p><ul><li><p>巢狀</p></li></ul></li></ul><ol start="3"><li><p>第三</p></li><li><p>第四</p></li></ol><blockquote><p>引用的內容</p></blockquote><div class="signature" data-signature-id="work"><div>王小明</div><div>範例公司</div></div>
```

純文字由文件模型直接產生（不經過 DOM）：區塊之間空一行；項目清單以「- 」、編號清單依起始編號、巢狀清單縮排；引文每行加「> 」；連結文字與網址不同時寫成「文字 <網址>」；簽名以「-- 」分隔線開頭。範例：

```text
你好，粗體與斜體，連結 <https://example.com/a>
第二行

- 項目一
- 項目二
  - 巢狀

3. 第三
4. 第四

> 引用的內容

-- 
王小明
範例公司
```

簽名測試在正文中刻意放入與簽名相同的文字（「-- 」加「王小明」），以節點型別替換、移除、再補上簽名時，正文都不受影響。

## 工具與函式庫版本

| 元件 | 版本 | 授權 | 用途 |
|------|------|------|------|
| `@tiptap/core`、`@tiptap/pm` 與 11 個擴充套件 | 3.35.1 | MIT | 編輯器（隨產品散布） |
| `prosemirror-*`（model 1.25.13、view 1.44.0、state 1.4.4、transform 1.12.7、history 1.5.2 等） | 由 Tiptap 鎖定 | MIT | 編輯器核心（隨產品散布） |
| `linkifyjs`、`orderedmap`、`rope-sequence`、`w3c-keyname` | 4.4.0、2.1.1、1.3.4、2.2.8 | MIT | 編輯器相依（隨產品散布） |
| TypeScript | 6.0.3 | Apache-2.0 | 型別檢查（建置期） |
| Vite（內含 Rolldown 1.3.4、Lightning CSS 1.33.0） | 8.4.0 | MIT（Lightning CSS 為 MPL-2.0） | 打包（建置期） |
| Vitest | 5.1.2 | MIT | 單元測試（建置期） |
| ESLint、`@eslint/js`、typescript-eslint | 10.16.0、10.0.1、8.74.0 | MIT | 靜態檢查（建置期） |
| `Microsoft.Web.WebView2` | 1.0.4370.26 | BSD-3-Clause 形式的 Microsoft 授權 | 測試承載 |
| xunit.v3 | 4.0.3 | Apache-2.0 | 測試框架 |

- 所有版本都是確切版本並有 `package-lock.json`；隨產品散布的 JavaScript 全部是 MIT 授權，建置期工具的授權（MIT、Apache-2.0、MPL-2.0、BSD、ISC、BlueOak-1.0.0）都與 GPL-3.0 相容。打包結果中沒有任何網路 API 呼叫或遠端網址（只有一則錯誤訊息中的文件網址字串）。
- TypeScript 目前最新的穩定版是 7.0.2（原生實作），但 typescript-eslint 8.74.0 只支援 `>=4.8.4 <6.1.0`，因此採用 6.0.x 的最新版 6.0.3。typescript-eslint 支援 7.x 後應升級。

## 執行方式與結果

| 指令（存放庫根目錄） | 結果 |
|----------------------|------|
| `npm ci` 後 `npm run check`（在 `src/web`） | 型別檢查、靜態檢查通過；4 個測試檔 43 個單元測試通過；兩個入口建置到 `dist/reader`、`dist/editor` |
| `dotnet build MailDesk.slnx` | 0 個警告、0 個錯誤 |
| `dotnet test --project tests/MailDesk.WebView.Tests`（連續三次） | 每次 155 個測試全部通過，耗時 1 分 52.6 秒、1 分 52.5 秒、1 分 54.0 秒 |
| `pwsh scripts/check.ps1 -Check Build,Format,Web` | Build、Format、Web 全部 passed（Web 約 2 分 6 秒） |

每次執行後，命令列含有這次測試暫存目錄的 `msedgewebview2.exe` 程序數為 0，暫存目錄下沒有留下任何使用者資料夾。測試執行時的證據（每個樣本每種配置一筆 JSON）寫在建置輸出目錄的 `evidence` 資料夾：`reader-corpus.jsonl`、`editor-composition.jsonl`、`editor-paste.jsonl`。

測試與驗證主題的對應：

| 主題 | 測試類別 |
|------|----------|
| 攻擊樣本集與防護層隔離（四種配置） | `ReadingSandboxTests` |
| 內嵌圖片、遠端圖片允許、框架高度、介面覆蓋、超大郵件 | `ReaderRenderingTests` |
| 程序配置對請求層政策的影響、兩個信任區的隔離 | `ReaderConfigurationTests` |
| 閱讀頁橋接（雙方拒絕不合規訊息） | `ReaderBridgeTests` |
| 注音組字、組字後的復原與重做 | `CompositionTests` |
| 貼上 | `PasteTests` |
| 編輯器橋接往返與拒絕 | `EditorBridgeTests` |
| HTML 與純文字序列化、簽名節點 | `SerializationTests` |

## 限制

- **模擬組字不是真實輸入法。** 測試只驗證了編輯器對瀏覽器組字事件的處理。仍需要人工在真實的微軟注音輸入法下確認：候選字視窗的位置（175% 縮放、多螢幕）、以方向鍵或數字選字、輸入法在組字區內自動改字（輸入後一個音節後回頭修正前一個字）、Shift 切換中英、全形標點、組字中按下格式快捷鍵、清單空項目按 Enter 跳出清單、組字與復原的粒度，以及產品實際使用的 `WebView2CompositionControl`（本次使用以視窗承載的控制器，兩者的輸入路由不同）。其他輸入法（倉頡、速成、新注音以外的第三方注音、日文）都沒有涵蓋。
- **合成的貼上不是系統剪貼簿。** 測試直接把 `text/html` 與 `text/plain` 交給編輯器的貼上處理；沒有經過 Windows 剪貼簿的 CF_HTML 格式（`StartFragment` 標記）與 Chromium 讀取剪貼簿的處理。檔案貼上與拖放沒有測試。
- **沒有「只關閉沙箱」的配置。** CSP 能否單獨擋下指令碼與表單沒有實測（沙箱永遠先擋下）。
- **DNS 層面看不到。** 測試以解析規則把未知名稱一律解析失敗，DNS 預先解析是否對外查詢無法觀察；產品環境下 `dns-prefetch` 可能洩漏查詢（網路封鎖的代理伺服器設定可避免本機解析，但沒有實測 DNS 預先解析在代理設定下的行為）。
- **外部協定沒有實測。** 為了避免在這台共用桌面上彈出系統對話框，樣本不含 `mailto:` 或自訂協定的自動觸發；主機有 `LaunchingExternalUriScheme` 的拒絕處理。
- **只驗證了一個執行階段版本（158.0.4370.45）。** 推測性連線、程序配置與 `frame-sizing` 都可能隨版本改變；對應的測試以實測結果寫死預期，行為改變時會失敗。
- **回應時間的門檻是本次自訂的 2 秒**，量測值 0.86～1.23 秒，在較慢的機器上可能超過。
- `frame-sizing` 只在框架初始排版時決定高度；載入完成後才改變的內容（例如延遲載入的圖片）不會自動調整，郵件內也無法呼叫 `window.requestResize()`。本次允許的遠端圖片與內嵌圖片都在載入事件前完成，高度正確。

## 對決策紀錄的建議

### 已確認

- 閱讀與撰寫是兩個信任區，使用不同的使用者資料夾，Cookie 不共用（實測）。
- 網頁資產建置期打包、由應用程式的虛擬主機提供；不載入任何 CDN 資源（打包結果中沒有遠端網址）。建議明確寫成「由主機的請求處理常式提供」，而不是資料夾對應，因為政策需要看見並記錄每個請求、並提供每封郵件的權杖資源。
- 受信任閱讀頁承載每封郵件各自的沙箱 iframe，郵件無法執行指令碼、送出表單、開新視窗或導覽頂層；受信任頁面不把郵件 HTML 插入自己的文件（實測，未經消毒器）。
- 導覽、新視窗、下載與權限要求全部攔截（實測）；放行的遠端圖片不帶 Cookie 與來源資訊（實測：由主機代為取得）。
- 編輯器採 Tiptap、文件模型 JSON 為真實來源、簽名為具型別節點且以型別操作、白名單橋接帶工作階段與修訂（實測）。

### 需要改寫或補充

1. **加入程序配置的要求**：閱讀區必須以 `--disable-features=IsolateSandboxedIframes` 讓郵件框架留在受信任頁面的程序內，否則「網路政策在請求層強制執行」不成立；並註明這是依目前執行階段實測的結果，每次升級執行階段都要以測試重新確認。代價是失去郵件框架的程序隔離。
2. **加入網路封鎖**：閱讀區的瀏覽器本身不需要任何網路（應用程式資產與內嵌資源由主機提供、允許的遠端圖片由主機代為取得），建議把它的對外連線導向不轉送的代理伺服器（`--proxy-server` 加 `--proxy-bypass-list=<-loopback>`），擋下三層都看不到的推測性連線。
3. **寫明沙箱與 CSP 的確切內容**：`sandbox=""`（不授與任何能力）、`srcdoc`、`referrerpolicy="no-referrer"`；受信任頁面與每封郵件兩份 CSP（見「閱讀沙箱的設計」），並註明 `srcdoc` 會繼承受信任頁面的 CSP、受信任頁面的 `frame-src 'none'` 會擋住郵件框架自己的導覽。
4. **遠端資源改寫成主機網址**：消毒器應把允許的遠端圖片改寫成帶郵件權杖的主機網址，由主機對應回原始網址再取得。這同時解決三件事：請求層能依郵件判斷、受信任頁面的 CSP 可以收緊成 `img-src 'self'`、純 HTTP 圖片不再被瀏覽器的混合內容規則自動升級或擋下。
5. **框架高度**：改寫「完全停用指令碼的靜態頁面無法回報內容高度」的說法：`frame-sizing: content-height` 加 `responsive-embedded-sizing` 可以在郵件完全不能執行指令碼的情況下自動調整高度（Chromium 154 起）。
6. **消毒器的必要清單**（「只靠單一層的項目」）：指令碼、事件處理屬性、`javascript:`／`data:` 網址、表單與互動元素、`meta refresh`、`base`、`target`、所有 `<link>`、`<iframe>`、`<frame>`、`<object>`、`<embed>`、`<portal>`。
7. **郵件大小上限**：框架留在同一程序後，超大郵件會佔住受信任頁面的主執行緒（約 1.2 MB 時 0.86～1.23 秒，獨立程序時 38 毫秒），建議加入顯示大小上限與「顯示完整內容」的處理。
8. **編輯器的組字規則**：寫明「組字期間不回報文件、不接受主機的修改或讀取（以 `composing` 拒絕）」與「取消組字可能產生一次內容不變的文件回報」。
9. **編輯器的內容安全政策**：寫明編輯器頁面不允許行內樣式，Tiptap 需關閉執行期樣式注入。
10. **貼上**：確認「依編輯器 schema 解析」本身就能擋下指令碼、樣式與事件處理（未經消毒器實測）；但需要補上貼上轉換規則：表格列轉段落（或支援表格）、Word 的 `mso-list` 段落轉清單、純文字保留空白行。
11. 本次沒有驗證、仍需另行驗證的項目：快捷鍵由 .NET 統一下發、`WebView2CompositionControl` 下的輸入法、外部連結交給系統瀏覽器的流程。
