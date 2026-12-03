# P05-04 閱讀主機與資源政策（建議 Effort：xhigh）

先讀 `briefs/phase-05/common.md`（共同規則），再讀本說明。

## 目標

實作規格 5.16 的閱讀區瀏覽器政策、5.8 第 5 點的遠端圖片代取、5.10 第 2 ～ 4 點的連結開啟確認，以及閱讀頁與主機之間的訊息傳輸（5.17 第 1、5 點的外框層級）。Wave 2 的閱讀窗格（P05-07）與獨立閱讀視窗（P05-08）都建立在你的元件上，它們只需要「給我一個已套用政策、已載入閱讀頁的網頁區與一條驗證過的訊息通道」。

## 範圍（只修改這些）

- `src/MailDesk.Desktop/Reading/`（新）：閱讀區瀏覽器的環境選項（使用者資料夾 `<設定檔>/webview/reader`、啟動參數）、套用在 `WebRegion` 上的政策（在 `CoreWebView2Initialized` 時套用）、受信任頁面的資產提供、閱讀頁的載入與訊息通道、右鍵選單、連結確認的對話框與開啟、`AddReaderHost()` 註冊方法（由 Main 接到桌面程式）。
- `src/MailDesk.Infrastructure/Reading/`（新檔案；既有的 `MessagePartContent.cs`、`RemoteImages.cs` 是契約，不修改）：`IRemoteImageFetcher` 的實作、本機黑洞監聽、`AddRemoteImages()` 註冊方法。
- `src/MailDesk.Presentation/Reading/Links/`（新）：連結確認的判斷（可開啟的協定、使用者引發與否、網域的顯示與 punycode、文字與網址不符、「這個網域不再詢問」的保存，以 `ISettingsStore` 的一個新區段保存）與它的 ViewModel、資源檔。
- 測試：`tests/MailDesk.Infrastructure.Tests/Reading/`、`tests/MailDesk.Presentation.Tests/Reading/Links/`、`tests/MailDesk.WebView.Tests/` 的新類別（`Harness/` 可以新增檔案，不改既有檔案的行為）。

## 契約與既有元件（使用，不修改）

- `IRemoteImageFetcher`、`RemoteImageResult`、`RemoteImage`、`RemoteImageOutcome`（`Infrastructure/Reading/RemoteImages.cs`）。
- `WebRegion`、`WebRegionEnvironmentOptions`（`src/MailDesk.DesignSystem/Web/`）：承載、遮罩快照、設計 tokens 的傳入都由它處理；你的政策掛在它的 `CoreWebView2Initialized` 事件上。`WebRegionEnvironmentOptions` 依值共用瀏覽器環境，閱讀區要有自己的一組（不同的使用者資料夾與參數）。
- Phase 1 的原型（只在測試中）：`tests/MailDesk.WebView.Tests/Harness/RequestPolicy.cs`、`WebViewHost.cs`、`WebViewTestRun.cs`（黑洞代理的參數）。可以參考它們的做法，但產品程式碼不參考測試專案。
- 實測結論：`docs/notes/reader-process-model.md`。特別是：保留沙箱框架的程序隔離（**不要**加入 `--disable-features=IsolateSandboxedIframes`）；框架不發出任何請求；框架導覽只在 `CoreWebView2.FrameNavigationStarting` 處理（不要另外訂閱 `CoreWebView2Frame.NavigationStarting`）；`AreDefaultContextMenusEnabled` 要在第一次導覽之前保持為真，`ContextMenuRequested` 中設 `Handled = true`；圖片上的右鍵不回報來源。

## 要點

1. **環境**（5.16 第 1、3 點）：`<設定檔>/webview/reader`；參數 `--force-color-profile=srgb` 加上把所有連線（含迴路）導向本機黑洞的代理參數。黑洞是主機開啟的 TCP 監聽，接受連線後立即關閉、不讀取不轉送；它的埠由作業系統指派，生命週期與應用程式相同。
2. **設定**（5.16 第 4 點）：沿用原型的關閉清單；語言為介面語言。
3. **資產**（5.16 第 5 點）：`https://reader.maildesk.invalid/` 以 `WebResourceRequested` 從輸出目錄的 `web/reader` 提供（不使用資料夾對應，因為要逐一決定並加上標頭）；只接受 GET 與自己的來源；路徑正規化後必須在資產資料夾內；其他請求一律 403；回應標頭 `X-Content-Type-Options: nosniff`、`Cache-Control: no-store`、`Referrer-Policy: no-referrer`；`index.html` 的回應另外帶受信任頁面的內容安全政策標頭（與頁面中的宣告相同，5.16 第 7 點）。
4. **導覽與其他要求**（5.16 第 6 點）：頂層只允許預期的那一次；框架只允許 `about:srcdoc` 與 `about:blank`；使用者引發的框架導覽取消後以事件交給連結處理（帶網址與 `IsUserInitiated`），非使用者引發的取消並記錄（不記網址）；新視窗、下載、權限、外部協定、基本驗證、憑證錯誤一律拒絕。
5. **右鍵選單**（5.17 第 4 點）：依 `ContextMenuTarget` 以原生選單呈現連結（開啟——走連結確認、複製連結）、`mailto:`（複製位址）、選取的文字（複製）。
6. **訊息通道**（5.17 第 1、5 點）：每次載入頁面產生新的工作階段識別（以查詢字串傳給頁面）；只接受來源是受信任頁面的訊息；外框驗證（`type`、`session`、`revision`、只允許列出的欄位、大小上限）；送出時修訂遞增；頁面回報的過期修訂丟棄。訊息內容的型別由 Wave 2 依 P05-03 的範例實作；你提供以 JSON 物件送收的通道，並讓上層能註冊「接受哪些型別、每種型別允許哪些欄位」。
7. **遠端圖片代取**（5.8 第 5 點）：`HttpClient` 配合 `SocketsHttpHandler.ConnectCallback` 在連線前檢查解析出的位址（迴路、私有、鏈路本機、CGNAT、多播、廣播、未指定、IPv4 對應的 IPv6），轉址自己處理（最多 3 次、每次重新檢查）；不帶 Cookie、認證、`Referer`、`Origin`；固定的通用 User-Agent；只接受 PNG／JPEG／GIF／WebP（依內容的開頭判斷）；單張 5 MB（讀取時就中止，不先讀完）；逾時 15 秒；同時最多 6 個；同一封郵件的同一個網址在這次執行只取得一次（記憶體快取，合理的總量上限）。
8. **連結確認**（5.10 第 2 ～ 4 點）：只有使用者引發的 `http`、`https`、`mailto`；顯示實際網址、醒目的網域、國際化網域同時顯示 Unicode 與 punycode；文字與網址不符時警告（文字由呼叫端提供；框架導覽事件拿不到連結文字時就不顯示這項警告，在回報中說明）；「這個網域不再詢問」持久保存，垃圾郵件中的郵件與有警告時不提供；`mailto:` 只提供複製位址。開啟以系統預設的瀏覽器開啟網址（`ShellExecute`，不經過命令列）。

## 驗收條件

1. WebView 測試（真實 WebView2，使用測試裝置建立的暫存設定檔與一個測試用的受信任頁面或建置好的 `web/reader`）：資產以外的請求全部 403（含路徑穿越、其他來源、非 GET）；回應標頭正確；郵件框架不發出任何請求；使用者在框架中點擊連結（開發者工具協定的滑鼠事件）時主機收到連結事件、導覽被取消、郵件留在原處；新視窗、下載、權限要求都被拒絕；右鍵事件被處理而且沒有顯示瀏覽器的選單；只接受受信任頁面來源的訊息、拒絕不符的工作階段與過期的修訂；快速連續送出兩次顯示請求時，頁面只顯示後者、主機丟棄前者的回應；閱讀區的使用者資料夾與既有的網頁區（以及模擬的撰寫區）不同、Cookie 不共用；黑洞代理下沒有任何連線到達測試用的遠端伺服器。
2. 遠端圖片代取的單元與整合測試（本機的測試 HTTP 伺服器；位址檢查以可注入的名稱解析或連線回呼測試）：每一種被拒絕的位址（含轉址到私有位址）、格式嗅探（宣告是圖片但內容是 HTML 或 SVG）、超過 5 MB 時中止、逾時、轉址次數、快取、不帶 Cookie 與來源標頭、同時請求數。
3. 連結確認的 ViewModel 與規則測試：協定、使用者引發、punycode、不符的警告、不再詢問的保存與它不提供的情形、`mailto:`。
4. `Build,Format`、架構測試、`check.ps1 -Check Web` 通過。

## 注意

- 本 Phase 不做列印（F19 在第 13 章）；原計畫中的「列印用文件」移出本項。
- 不修改 `WebRegion`；若必須（例如需要它公開某個事件），做最小的修改並在回報中醒目標示。
- 不碰閱讀頁的網頁資產（P05-03）與內容管線（P05-02）。
