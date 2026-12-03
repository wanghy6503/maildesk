# 閱讀區郵件框架的程序配置實測

- 日期：2026-12-03
- 回答的問題：[HTML 閱讀與撰寫的呈現架構](../adr/0007-html-rendering-and-compose-editor.md)決策第 8 點：每封郵件的沙箱框架要與受信任閱讀頁同一個程序，還是保留瀏覽器預設的獨立程序
- 程式位置：實測在 [ReaderProcessModelTests.cs](../../tests/MailDesk.WebView.Tests/Reader/ReaderProcessModelTests.cs)，量測用的郵件在 [ProcessModelMail.cs](../../tests/MailDesk.WebView.Tests/Reader/ProcessModelMail.cs)，程序記憶體在 [BrowserProcesses.cs](../../tests/MailDesk.WebView.Tests/Harness/BrowserProcesses.cs)；閱讀頁在 [src/web/src/reader/main.ts](../../src/web/src/reader/main.ts)
- 環境：Windows 11 Pro 10.0.26300；Intel Core i7-11800H（8 核 16 執行緒）、64 GB 記憶體、Intel UHD 與 NVIDIA GeForce RTX 3050 Laptop；顯示縮放 175%（WebView 1024×768 實體像素，即 586×439 CSS 像素）；WebView2 Runtime（Evergreen）158.0.4370.45（測試中由 `CoreWebView2Environment.BrowserVersionString` 取得）；`Microsoft.Web.WebView2` 1.0.4370.26；.NET SDK 11.0.100；Node.js 24.22.1。這台桌面同時有人在使用，量測期間機器負載沒有控制。

## 結論摘要

1. **建議採用 B（保留獨立程序、內嵌資源寫進框架文件）**，前提是本分支對閱讀頁的一項修改（先插入框架、完成排版後才指定 `srcdoc`，見第 3 點）以及下方「採用 B 的條件」。理由與取捨見[建議](#建議)。
2. **網路封鎖對獨立程序的框架同樣有效。** 25 個攻擊樣本在 B 下沒有任何指令碼執行、沒有表單送出，假遠端伺服器收到的 HTTP 請求與 TCP 連線都是 0；6 個推測性連線樣本的連線全部改送到黑洞代理伺服器，與 A 相同。
3. **B 需要改閱讀頁：框架必須先在文件中完成排版，才能指定 `srcdoc`。** 原型原本先指定 `srcdoc` 再插入框架；獨立程序的框架因此在還不知道自己寬度時就排版，`frame-sizing` 得到 1 像素或「每個字一行」的高度（約 560 字的段落 11,918 像素），而且不再修正。改成「插入、強制排版、再指定 `srcdoc`」後，兩種配置的高度完全相同。同一程序的框架不受順序影響。
4. **blob: 做法（C）不可行。** 受信任頁面自己的請求確實經過主機，但沙箱框架（不透明來源）載入受信任頁面建立的 `blob:` 網址時被拒絕（「Not allowed to load local resource」）；同一程序的框架也一樣，原因是來源而不是程序。
5. **連結點擊、右鍵選單、自動導覽在主機端看到的事件，兩種配置完全相同。** 另外發現三件與配置無關、但產品必須處理的事：受信任頁面的 `frame-src 'none'` 會在主機取消導覽之前先擋下，並把郵件框架換成錯誤頁（郵件內容消失）；若程式另外訂閱第一層框架自己的 `CoreWebView2Frame.NavigationStarting` 而沒有在那裡取消，`FrameNavigationStarting` 裡的取消就失效；`AreDefaultContextMenusEnabled` 要到下一次導覽才生效。
6. **量測：B 消除了超大郵件對受信任頁面的佔用，代價是記憶體、圖片多的郵件的顯示時間，以及大量郵件同時送進來時受信任頁面的佔用。** 1.18 MB、五千層巢狀的郵件，受信任頁面最慢一次回應從 700 毫秒降到 58 毫秒（中位數）；30 張圖片約 3 MB 的電子報顯示時間從 50 毫秒變成 277 毫秒、記憶體多 57 MB；100 封郵件的討論串記憶體多 147 MB（392 → 539 MB），受信任頁面最慢回應從 321 毫秒變成 519 毫秒。B 多一個轉譯器程序（所有郵件框架共用一個）。

## 比較的三種做法

三種做法都在「閱讀區瀏覽器沒有對外網路」的前提下（所有連線導向不轉送的黑洞代理伺服器，見 ADR 決策第 7 點）。

| 做法 | 程序配置 | 內嵌圖片 | 受信任頁面的 `img-src` | 每封郵件的 `img-src` |
|------|----------|----------|------------------------|----------------------|
| A 同一程序 | `--disable-features=IsolateSandboxedIframes` | 主機以 `WebResourceRequested` 回應每封郵件的權杖網址 `/res/<權杖>/<名稱>` | `'self' http: https:`（原型現狀） | 該封郵件的權杖路徑 |
| B 獨立程序、內嵌 | 瀏覽器預設（保留隔離） | 寫進框架文件的 `data:image/png;base64,…`，框架不發出任何請求 | `'self' data:` | `data:` |
| C 獨立程序、blob | 瀏覽器預設 | 受信任頁面向主機取得圖片、建立 `blob:` 網址，框架引用它 | `'self' blob:`，另加 `connect-src 'self'` | `blob:` |

B 的受信任頁面政策在測試中由主機回應閱讀頁時替換（`ReaderProtocol.ReplaceTrustedPageCsp`），沒有改動產品的 `index.html`；其餘指令與原型相同（`frame-src 'none'` 等）。

## 方法

沿用 [網頁內容驗證紀錄](web-content-verification.md)的測試裝置：離屏的 WebView2（只處理訊息的父視窗，不取得焦點）、每個閱讀區自己的暫存使用者資料夾、只綁定本機的假遠端伺服器（分開計算 TCP 連線與 HTTP 請求）、黑洞代理伺服器（記錄 `CONNECT` 嘗試）。新增的部分：

- **B 的閱讀區**：`WebViewTestRun.GetIsolatedConfinedReaderAsync()` 第一次使用時才建立，保留沙箱框架的獨立程序並加上黑洞代理伺服器，與其他閱讀區一起釋放並檢查程序與資料夾。A 使用既有的「閱讀區加網路封鎖」。
- **確認程序配置真的不同**：以 DevTools 的 `Target.getTargets` 計算跨程序 iframe 目標數（A 為 0，B 每個框架 1 個），並以 `GetProcessInfos()` 計算轉譯器程序數。
- **圖片是否顯示**：以 `CapturePreviewAsync` 只擷取 WebView 自己的畫面（不擷取螢幕），在圖片中央取 5×5 像素平均，比較色相（綠色 100°～140°、飽和度 ≥ 0.6、明度 ≥ 0.5），並確認圖片旁邊不是綠色。顯示器有色彩描述檔，所以不比較確切的值。
- **輸入**：點擊、連按兩下與右鍵都用 `Input.dispatchMouseEvent`，不使用作業系統輸入、不取得焦點。受信任頁面在捕獲階段監聽 `mousedown` 與 `contextmenu`：收到就代表點擊落在受信任頁面的 iframe 元素上而沒有進入框架，測試會重送（最多 6 次）並在證據中記錄次數。
- **主機事件**：另外登記 `NavigationStarting`、`FrameNavigationStarting`、`FrameNavigationCompleted`、`NewWindowRequested` 的處理常式，只記錄網址、`IsUserInitiated` 與主機政策處理後的 `Cancel`／`Handled`，不改變任何決定。
- **量測**：三種郵件，A、B 交替各 3 次，每次都是全新的瀏覽器（新的使用者資料夾），結束後確認程序與資料夾都已清除。
  - 顯示時間：從送出第一則 `showMessage` 到所有框架回報 `frameLoaded`。框架的 `load` 事件會等框架內的圖片載入完成。
  - 受信任頁面最慢的一次回應：顯示期間每 25 毫秒以 `ExecuteScriptAsync` 讀取受信任頁面的一個元素，取最長的往返時間（與既有的回應時間量測相同）。
  - 私有記憶體：所有載入完成再等 1 秒後，把命令列含有這次使用者資料夾的 `msedgewebview2.exe` 的私有記憶體（`PrivateMemorySize64`）加總。命令列以 `NtQueryInformationProcess` 讀取。命令列比對到的程序比 `GetProcessInfos()` 多一個（A 6 對 5、B 7 對 6）。
  - 轉譯器程序數：`GetProcessInfos()` 中種類為 `Renderer` 的程序。

量測用的郵件：

| 郵件 | 內容 |
|------|------|
| 電子報 | 30 則短文，各一張 184×184 的雜訊 PNG（約 101 KB，無法壓縮），圖片合計約 3.05 MB；B 的框架文件約 408 萬字元 |
| 超大巢狀郵件 | 既有的 1,183,896 字元、五千層巢狀、兩萬段落的郵件，沒有圖片 |
| 討論串 | 100 封郵件，每封約 20 KB（UTF-8）的 HTML 加兩張 32×32 雜訊 PNG（各約 3 KB，每封都不同）；A 合計約 144 萬字元並由主機回應 200 個圖片請求，B 合計約 199 萬字元 |

## 實測結果：行為

以下都是實測事實；「推論」另列於[推論與未驗證的部分](#推論與未驗證的部分)。

### a. 攻擊樣本與網路封鎖

| 項目 | A 同一程序 | B 獨立程序、內嵌 | C |
|------|------------|------------------|---|
| 25 個樣本：指令碼執行、表單送出 | 無（既有的 `ReadingSandboxTests` 網路封鎖配置） | 無 | 未執行（做法不可行） |
| 假遠端伺服器的 HTTP 請求／TCP 連線 | 0／0 | 0／0 | — |
| 推測性連線樣本（`link-hints`、`nested-embeds`、`anchor-ping`、`download-link`、`new-window`、`top-navigation`） | 改送到黑洞代理伺服器 | 同左，同樣這 6 個 | — |
| 主機請求層看到的郵件子資源請求 | 有，未允許的一律 403 | **0**：框架的子資源請求完全不經過主機，全部由內容安全政策與沙箱擋下 | — |
| `base-href`（點擊相對連結） | 只有對 `reader.maildesk.example` 的推測性連線 | 同左 | — |

### b. 內嵌圖片

| 項目 | A | B | C |
|------|---|---|---|
| 200×100 純綠圖片在框架內顯示 | 是（擷取色相 117°、飽和度 0.96） | 是（同左） | **否**：主控台「Not allowed to load local resource: blob:https://reader.maildesk.example/…」，同一程序的框架也一樣 |
| 主機收到的請求 | 1 個（權杖網址，由主機提供） | 0 | 受信任頁面自己的 `fetch` 1 個（由主機提供） |
| 黑洞代理伺服器的連線 | 0 | 0 | 0 |
| 跨程序 iframe 目標 | 0 | 1 | A 設定下 0、B 設定下 1 |

### c. 框架高度（`frame-sizing: content-height`）

| 內容（CSS 像素） | A | B（本分支的閱讀頁：先插入再指定 `srcdoc`） | B（原型原本的順序：先指定 `srcdoc` 再插入） |
|------------------|---|-------------------------------------------|---------------------------------------------|
| 「一行」 | 55 | 55 | 1 或 78（每個字一行），每次不同 |
| 200×100 圖片 | 117 | 117 | 117 或 1 |
| 1500 像素高的區塊 | 1517 | 1517 | 1517（觀察到的兩次都正確） |
| 約 560 字、沒有空白的段落 | 421～444 | 421～444 | 1 或 11,918 |
| 載入後把討論串寬度縮成 300 像素 | 高度不變 | 高度不變 | — |

- 原型原本的順序下，A 的高度一律正確（55、444）；只有 B 受影響。改順序後 `frameLoaded` 回報的是框架文件的載入（1500 像素的框架回報 ≥ 1500），不是插入時的空白文件。
- 段落高度 421 或 444 取決於排版當下受信任頁面是否已出現捲軸（寬度 586 或 571）；兩種配置都只在載入時決定一次高度，之後寬度改變不會重新計算。
- 「插入後立即以 `getBoundingClientRect()` 強制排版」、「插入後等一個或兩個動畫影格」三種做法在 B 下三次都得到正確高度；本分支採用第一種（不依賴動畫影格）。
- 改順序的副作用：插入框架時會先出現一次 `FrameNavigationStarting`（`about:blank`、`IsUserInitiated` 為假），目前的導覽政策只允許 `about:srcdoc`，所以會取消它；空白文件仍然完成（`FrameNavigationCompleted` 成功），隨後的 `about:srcdoc` 不受影響。攻擊樣本的證據因此每個樣本多一筆「導覽被拒絕」。

### d. 連結點擊與自動導覽

| 情境 | A | B |
|------|---|---|
| 使用者按下框架內的一般連結 | `CoreWebView2.FrameNavigationStarting`，網址完整，`IsUserInitiated` 為真；沒有 `NavigationStarting` 或 `NewWindowRequested` | 相同 |
| 受信任頁面 `frame-src` 只允許連結來源，主機取消 | `FrameNavigationCompleted` 為 `OperationCanceled`，框架沒有再觸發 `load`，高度不變（郵件仍在） | 相同 |
| 受信任頁面 `frame-src 'none'`（原型現狀），主機取消 | 主控台「Framing … violates … frame-src 'none'」，`FrameNavigationCompleted` 狀態為 `Unknown`，框架再觸發一次 `load`、高度由 77 變成 151：**郵件被錯誤頁取代** | 相同 |
| 按下連結時的推測性連線 | 每次點擊 1 條 `CONNECT` 到黑洞代理伺服器，遠端 0 | 相同 |
| `target=_blank` 連結 | 沙箱擋下（主控台「… 'allow-popups' permission is not set」），主機**沒有任何事件** | 相同 |
| `meta refresh`（沒有使用者動作） | 沙箱擋下（「Refused to execute the redirect …」），主機沒有事件 | 相同 |
| 郵件內的巢狀 iframe（沒有使用者動作） | 也是以 `CoreWebView2.FrameNavigationStarting` 回報（第二層框架同樣如此），`IsUserInitiated` 為假，主機取消，之後內容安全政策也擋下 | 相同 |
| 另外訂閱第一層框架自己的 `CoreWebView2Frame.NavigationStarting` 且不在那裡取消（`frame-src` 只允許連結來源） | `FrameNavigationStarting` 已取消，導覽仍繼續；文件請求抵達主機的請求處理常式並被拒絕（403），框架被換掉 | 相同；**獨立程序框架的導覽請求仍經過 `WebResourceRequested`**（子資源請求則不經過） |

另外記錄：主機以 `ExecuteScriptAsync` 在受信任頁面執行過指令碼後，受信任頁面發起的 `about:srcdoc` 導覽回報 `IsUserInitiated` 為真（沒有執行過時為假）。

### e. 右鍵選單

主機在 `ContextMenuRequested` 中一律設定 `Handled = true`，沒有顯示任何瀏覽器選單。

| 項目 | A | B |
|------|---|---|
| `AreDefaultContextMenusEnabled = true`，框架內空白處 | 事件觸發：`Kind = Page`、`FrameUri = about:srcdoc`、`PageUri` 為受信任頁面 | 相同 |
| 連按兩下選取「SelectMe」後按右鍵 | `Kind = SelectedText`、`SelectionText = "SelectMe "` | 相同 |
| 連結上 | `LinkUri` 為完整網址、`LinkText` 為連結文字 | 相同 |
| 圖片上 | `Kind = Image`，但**沒有來源網址**（`HasSourceUri` 為假；權杖網址與 `data:` 都一樣） | 相同 |
| `IsRequestedForMainFrame` | 所有位置都是假，連受信任頁面本身也是 | 相同 |
| 執行中把設定改為真、沒有重新載入 | 事件完全不觸發（連受信任頁面也不觸發）：設定要到下一次導覽才生效 | 相同 |
| `AreDefaultContextMenusEnabled = false`（重新載入後） | 事件不觸發（框架與受信任頁面都不觸發）；頁面的 DOM `contextmenu` 事件照常 | 相同 |

## 實測結果：量測

每格是 3 次的中位數／最大值。記憶體是載入完成 1 秒後整組程序的私有記憶體；送出郵件前的基準兩種配置都是 135～139 MB。

| 郵件 | 指標 | A 同一程序 | B 獨立程序、內嵌 |
|------|------|------------|------------------|
| 電子報（30 張圖片約 3 MB） | 顯示時間 | 50／68 毫秒 | 277／291 毫秒 |
| | 受信任頁面最慢回應 | 14／16 毫秒 | 86／96 毫秒 |
| | 私有記憶體 | 167／170 MB | 224／225 MB |
| | 轉譯器程序 | 1 | 2 |
| 超大巢狀郵件（1.18 MB、五千層） | 顯示時間 | 642／703 毫秒 | 591／665 毫秒 |
| | 受信任頁面最慢回應 | 700／759 毫秒 | 58／78 毫秒 |
| | 私有記憶體 | 462／463 MB | 447／450 MB |
| | 轉譯器程序 | 1 | 2 |
| 討論串（100 封、各約 20 KB 加兩張小圖） | 顯示時間 | 959／1080 毫秒 | 1102／1140 毫秒 |
| | 受信任頁面最慢回應 | 321／334 毫秒 | 519／560 毫秒 |
| | 私有記憶體 | 392／394 MB | 539／540 MB |
| | 轉譯器程序 | 1 | 2 |

- 每次執行的原始數字（含工作集、程序數、主機回應的請求數）在證據檔 `reader-process-model.jsonl`。
- 超大巢狀郵件在 A 的受信任頁面最慢回應（約 0.7 秒）比 Phase 1 紀錄的 0.86～1.23 秒短；本次的閱讀頁多了「插入後強制排版」，機器狀態也不同，兩者不宜直接比較。

## 推論與未驗證的部分

以下是由實測推得、但沒有直接量測的判斷：

- **B 的程序邊界保護的是橋接。** A 中郵件內容與持有 `chrome.webview` 橋接的受信任頁面在同一個轉譯器程序；若郵件 HTML 觸發轉譯引擎的漏洞，攻擊者取得的程序可以直接對主機送橋接訊息。B 中郵件在另一個程序，主機收到的框架訊息另外標示來源（測試裝置已把任何 iframe 的訊息視為異常）。本次沒有實測漏洞利用。
- **B 的額外成本主要來自「圖片經過受信任頁面傳送」。** 電子報與討論串在 B 下的受信任頁面佔用與記憶體增加，推測來自：主機把 `data:` 網址放進 `showMessage` 的 JSON（電子報約 4 MB）、受信任頁面解析並把整份字串設為 `srcdoc`、框架程序再解析與解碼一次；圖片在兩個程序各有一份字串。超大巢狀郵件沒有圖片，B 的記憶體反而略少。討論串在 B 下的受信任頁面佔用較高，也可能與 100 個跨程序框架各自回報高度、受信任頁面因此重新排版有關；沒有分析各部分的比例。
- **`img-src data:` 讓任何 `data:` 圖片都能顯示。** 瀏覽器無法分辨主機產生的 `data:` 與郵件自己寫的 `data:`，也無法以政策限制 `data:` 的內容型別；只允許 PNG、GIF、JPEG、WebP 必須由主機在產生時檢查（依檔頭而不是宣告的型別），郵件自己的 `data:` 網址必須由消毒器移除（ADR 決策第 5 點已要求）。
- **`frame-src 'none'` 的問題與程序配置無關。** 要讓「使用者點擊連結 → 主機取得網址交給系統瀏覽器」時郵件不消失，可以放寬受信任頁面的 `frame-src`（讓主機的取消成為擋下框架導覽的那一層，網路封鎖與請求處理常式的 403 仍在其後），或保留 `'none'` 並在框架被換掉時由受信任頁面重新指定 `srcdoc`。本次只實測了「只允許連結所在的來源」這種放寬方式。
- **寬度改變不會重新計算高度**，兩種配置都一樣；閱讀窗格可調整寬度時，需要在寬度改變後重建框架或改用其他高度策略。受信任頁面若預留捲軸寬度，可以避免捲軸出現造成的一行誤差（未實測）。

未驗證：

- 真實的滑鼠與鍵盤輸入（本次只用 DevTools 合成事件）；`WebView2CompositionControl` 下的輸入路由。
- 合成點擊在 B 修正閱讀頁之前有時落在受信任頁面的 iframe 元素上；當時框架高度只有 1 像素，推測是同一個原因。修正之後所有點擊都在第一次就進入框架，測試中的重送機制保留作為保險。
- 其他執行階段版本；`IsolateSandboxedIframes` 的分組方式（本次 B 的所有郵件框架都在同一個額外程序）可能隨版本改變。
- 記憶體壓力下的行為、長時間閱讀後的記憶體回收、低階機器上的時間。
- 同一張圖片在多封郵件出現時的重複成本（本次每封郵件的圖片都不同）。

## 建議

採用 **B：保留沙箱框架的獨立程序，郵件需要的圖片由主機寫進框架文件**。

理由：

1. ADR 要的是「瀏覽器沒有對外網路、郵件內容由主機提供」；B 在這個前提下完全成立：網路封鎖涵蓋獨立程序的框架，攻擊樣本的結果與 A 相同，主機看得到並能取消所有導覽（包含獨立程序框架的導覽請求），連結點擊與右鍵選單提供的資訊也與 A 相同。
2. B 保住郵件內容與受信任頁面（以及它持有的橋接）之間的程序邊界，也不依賴一個執行階段日後可能移除的開關；A 兩者都放棄。
3. B 讓超大郵件不再佔住受信任頁面（700 毫秒降到 58 毫秒），這正是 A 在 Phase 1 留下的主要代價。
4. B 的代價（記憶體、圖片多的郵件顯示較慢、一次送入大量郵件時受信任頁面的佔用）都與送進去的資料量成正比，可以由產品規則限制；A 的代價（程序邊界、開關依賴）無法以產品規則彌補。

採用 B 的條件：

- 保留本分支對閱讀頁的修改：先插入框架並完成排版，才指定 `srcdoc`；並把 `about:blank` 的初始導覽納入導覽政策的考量（允許或忽略）。
- 受信任頁面政策改為 `img-src 'self' data:`（不再需要 `http:`、`https:`），每封郵件政策為 `img-src data:`；主機只產生 PNG、GIF、JPEG、WebP 的 `data:` 網址並依檔頭驗證，消毒器移除郵件自己的 `data:` 網址。
- 設定每封郵件與每個討論串可內嵌的圖片總量上限，討論串預設只展開需要的郵件，其餘摺疊、展開時才送出內容。
- 主機的導覽處理只在一個地方取消，或在所有訂閱的導覽事件中都取消（見 d 的最後一列）。
- 另外決定 `frame-src 'none'` 造成郵件被錯誤頁取代的處理方式（兩種配置都需要）。
- 每次升級執行階段都重新執行 `ReaderProcessModelTests`；行為改變時測試會失敗。

若最後選 A：本分支的閱讀頁修改不是必要的，可以還原；但 `frame-src 'none'`、導覽事件重複訂閱與右鍵選單設定的三項發現仍然適用。

## 執行方式

| 指令（存放庫根目錄） | 結果 |
|----------------------|------|
| `npm ci`、`npm run build`（在 `src/web`） | 建置到 `dist/reader`、`dist/editor` |
| `dotnet test --project tests/MailDesk.WebView.Tests -c Debug --filter-class MailDesk.WebView.Tests.Reader.ReaderProcessModelTests` | 43 個測試通過（3 個量測測試需要明確指定，未執行） |
| `dotnet test --project tests/MailDesk.WebView.Tests -c Debug --filter-class MailDesk.WebView.Tests.Reader.ReaderProcessModelTests --explicit only` | 3 個量測測試通過 |
| `dotnet test --project tests/MailDesk.WebView.Tests -c Debug`（整個專案，不含需要明確指定的測試） | 218 個測試中 214 個通過、4 個略過（需要明確指定），3 分 28 秒；之後沒有殘留的 `msedgewebview2.exe` |
| `npm run check`（在 `src/web`） | 型別檢查、靜態檢查通過；43 個單元測試通過；建置完成 |
| `pwsh scripts/check.ps1 -Check Build,Format` | Build、Format 都通過 |

證據寫在建置輸出目錄的 `evidence` 資料夾：`reader-process-model.jsonl`（行為與量測）、`reader-corpus.jsonl`（攻擊樣本，B 的模式為 `IsolatedInlinedWithNetworkConfinement`），以及擷取畫面 `process-model-*.png`。
