# P07-03 編輯器主機與橋接

- **Effort**：high　**依賴**：P07-01、P07-02（網頁端已整合，`b32bba2`）；以 `editor-protocol.md`（含第 8 節的補充）為契約，`w2-api.md` 有網頁端的摘要
- **先讀**：`common.md`、`editor-protocol.md`（整份）、規格 7.5 第 1、4、8 點、7.10 第 4、7、8 點；ADR-0007 第 2、3、13、18 ～ 21 點、ADR-0012（網頁區與覆蓋層）；`docs/notes/web-region.md`、`docs/notes/web-content-verification.md` 的編輯器段落；既有的閱讀區主機（`src/MailDesk.Desktop/Reading/ReaderHost.cs`、`ReaderBridge.cs`、`ReaderAssets.cs`、`ReaderBrowserPolicy.cs`、`ReaderProtocol.cs`）與 `src/MailDesk.DesignSystem/Web/WebRegion.cs` 的作法。

## 目標

在桌面程式中承載編輯器頁面：受信任設定檔的 WebView2、虛擬主機提供的資產、`editor-protocol.md` 的整個主機端（訊息的序列化與驗證、工作階段與修訂、組字中的重試）、內嵌圖片的顯示來源、拖入檔案的路徑、焦點交接、拼字檢查語言、右鍵選單、設計 tokens，以及由命令系統下發的格式快捷鍵；並提供一個不含 WPF 的介面，讓撰寫的 ViewModel（P07-07）驅動編輯器。

## 範圍（獨佔）

- `src/MailDesk.Desktop/Compose/**`（新建）：編輯器的 WPF 主機控制項、橋接、資產、瀏覽器政策、右鍵選單、`AddComposeEditorHost()` 之類的註冊方法。
- `src/MailDesk.Presentation/Compose/Editor/**`（新建）：不含 WPF 的編輯器介面（例如 `IComposeEditor`：設定文件、匯入 HTML、執行命令、取得內容、設定引文顯示與圖片來源、鎖定、聚焦；事件：已改變（含來源）、選取狀態、貼上與匯入報告、貼上的圖片、拖入的檔案路徑、焦點離開、要求確認），以及給 ViewModel 測試用的假實作。
- `tests/MailDesk.WebView.Tests/ComposeHosting/**`（新建；真實 WebView2、不需要前景的測試可以執行）、`tests/MailDesk.Presentation.Tests/Compose/Editor/**`。
- 不碰 `src/web/**`（網頁端是 P07-02）、閱讀區的程式碼（可以參考、抽出共用時在回報中提出，不要直接改閱讀區）。

## 內容

1. **兩個信任區**：編輯器使用與閱讀區不同的使用者資料夾與虛擬主機名稱（例如 `compose.maildesk.invalid` 提供資產），不共用 Cookie、儲存與橋接。編輯器頁面可以執行指令碼（它是應用程式自己的資產），但禁止導覽、新視窗、下載、權限要求與任何對外連線（請求處理只回應資產與內嵌圖片，其他一律拒絕）。
2. **資產**：由建置輸出中的編輯器資產資料夾提供（`npm run build` 的 `dist/editor`，看桌面專案目前怎麼把 `dist/reader` 帶進輸出，照同樣方式加入編輯器：需要改 `MailDesk.Desktop.csproj` 時在回報中提出內容，或做最小修改並標示）。回應帶 `X-Content-Type-Options: nosniff`、`Cache-Control: no-store` 與 `editor-protocol.md` 第 7 節的內容安全政策標頭。
3. **內嵌圖片**：主機以 `setImageSources` 提供的網址由虛擬主機 `https://compose-images.maildesk.invalid/` 提供（編輯器頁面的內容安全政策只允許這個來源，路徑例如 `/<工作階段>/<代號>`），只回應目前工作階段登記過的圖片（由 ViewModel 透過介面登記：代號到檔案路徑或位元組），格式只限 PNG、GIF、JPEG、WebP。
4. **橋接**：`editor-protocol.md` 第 4、6 節的全部訊息；C# 端嚴格驗證編輯器送來的訊息（未知型別、工作階段、多餘欄位、型別錯誤都記錄並忽略）；主機的要求遇到 `composing` 時以短間隔重試（例如 50 毫秒、最多 5 秒），遇到 `stale-revision` 交回呼叫端決定。`requestContent` 以 `requestId` 對應回覆，有逾時。頁面重新載入或 WebView2 程序結束時，未完成的要求以明確的失敗結束，介面可以得知並重新初始化。
5. **拖入檔案**：以 `CoreWebView2.WebMessageReceived` 的附加物件（`CoreWebView2File.Path`）取得路徑，交給介面的事件；不讀取檔案內容。
6. **焦點交接**：`focusLeave` 時把 WPF 焦點移到下一個或上一個主機控制項（由承載的檢視提供目標）；主機呼叫 `focus` 時把焦點交給 WebView2 與編輯器。Tab 順序由 P07-07 的撰寫檢視決定，你提供機制。
7. **快捷鍵**：編輯器擁有焦點時，按鍵先經過桌面程式既有的按鍵解析（撰寫作用域，規格 2.6 與 7.10 的命令表），解析到格式命令時由 ViewModel 以 `runCommand` 下發，按鍵不再交給網頁；文字編輯的組合鍵交給網頁。看 `WebRegion` 的 `AcceleratorKeyPressed` 轉接與閱讀區的作法。命令的登錄（`format.*`、`compose.*` 的識別字與預設綁定）屬於 P07-07；你提供把按鍵交給命令系統的轉接，並以測試用的命令驗證。
8. **拼字檢查**：語言依介面語言（`zh-TW`、`en-US`），以 WebView2 的拼字檢查設定；右鍵選單只保留剪下、複製、貼上、全選與拼字建議（其他預設項目移除）。
9. **外觀**：以 `init` 的 `tokens` 傳入目前主題的 CSS 變數（主題服務已提供網頁用的變數），先濾掉動態相關的 token（編輯器只接受色彩、長度、純數字與字型的值）；主題改變時再送一次 `init`。
10. **生命週期**：同一個主機控制項可以換一份草稿（新的工作階段）而不重建 WebView2；卸載或換草稿時取消訂閱、結束未完成的要求，不重複註冊事件。

## 驗收條件

- 橋接的契約測試（Presentation 或 Desktop 的單元測試）：每種訊息的序列化與解析、不合法訊息被忽略、修訂與工作階段的處理、`composing` 的重試與逾時、`requestContent` 的對應與逾時。
- WebView2 測試（`tests/MailDesk.WebView.Tests/ComposeHosting`）：以一個符合協定的測試頁（不依賴 P07-02 的進度；需要時仿照閱讀區的 `TestTrustedPage.cs`）驗證：資產與內容安全政策標頭、導覽與新視窗被擋、對外請求被擋、內嵌圖片只回應登記過的代號、拖入檔案的路徑（可以用 DevTools 模擬附加物件時才做，否則在回報中說明）、往返後可以取回文件。另外以**建置後的真實編輯器頁面**（P07-02 的版本）驗證 `init`、`setDocument`、`requestContent` 往返、`importHtml`、內嵌圖片的顯示來源，以及主題 token 的過濾。
- 換草稿與卸載時沒有重複的事件處理常式、沒有遺失內容（以計數或測試替身斷言）。
- `pwsh scripts/check.ps1 -Check Build,Format`、相關的 Presentation 與 WebView 測試、架構測試通過。

## 禁止事項

- 不把編輯器與閱讀區放在同一個使用者資料夾或同一個虛擬主機；不允許編輯器頁面導覽或對外連線。
- 不在主機端產生或修改郵件 HTML（序列化只在編輯器）。
