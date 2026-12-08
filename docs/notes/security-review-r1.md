# R1 安全檢視

- 日期：2026-12-08
- 基準：`feat/maildesk-rewrite` 的 `15f606f`（已包含安裝與更新）
- 依據：[信任邊界](../THREAT_BOUNDARIES.md)、[ADR-0007](../adr/0007-html-rendering-and-compose-editor.md)、[ADR-0008](../adr/0008-ai-architecture-and-trust-boundaries.md)、[ADR-0009](../adr/0009-secrets-oauth-and-security-boundaries.md)、[ADR-0012](../adr/0012-web-content-hosting-and-overlays.md)、[ADR-0014](../adr/0014-oauth-implementation.md)、[ADR-0019](../adr/0019-ai-gateway-agent-tools-and-permissions.md)、[ADR-0020](../adr/0020-windows-integration-and-local-archive.md)、[ADR-0021](../adr/0021-settings-diagnostics-backup-restore.md)、[ADR-0022](../adr/0022-packaging-installation-and-updates.md)，以及 Legacy 歷年安全修正的教訓（禁止 `file:` 與自訂協定、外部字串組成的路徑必須在根目錄內、輔助視窗與主閱讀區同一政策、回覆與轉寄不抓遠端圖片、不提供關閉憑證驗證、日誌遮罩機密、不經 shell 啟動外部程式）
- 方法：新增或較少被檢視的面（啟動路由、轉送管道、MCP、OAuth 的回送接收、備份還原、匯出、外部程式的啟動、更新）逐行閱讀程式碼；Phase 5 與 Phase 10 已經以攻擊樣本與紅隊情境驗證過的部分（消毒器的設定、閱讀區瀏覽器政策的細節、撰寫橋接的主機端驗證、AI 的圍欄與提案）以既有的測試與驗證紀錄為證據，只抽查關鍵的程式碼，不重新推導；疑點寫攻擊測試（攻擊樣本）證明實際行為，確認是問題的修正並以同一個測試作為回歸測試。

## 結論摘要

- **沒有發現高風險的問題。** 閱讀、撰寫、OAuth、AI 與 MCP 的主要防線都由程式保證，並有攻擊樣本的測試；這次的檢視確認了它們，並補上下列發現。
- **發現與處理**（依風險排序；編號 F1 起，只在本文件與信任邊界中使用）：

| # | 風險 | 發現 | 處理 | 回歸測試 |
|---|------|------|------|----------|
| F1 | 中 | `mailto:` 協定的命令列是 `"<執行檔>" [--profile "<目錄>"] "%1"`，解析器卻接受網址之後的選項。啟動網址的程式沒有跳脫網址中的引號時，網址可以結束引號再加上選項，例如 `--profile \\<遠端主機>\<分享>`：應用程式就以遠端分享資料夾當設定檔目錄啟動（連線時送出 Windows 的登入雜湊、讀取對方準備的資料庫與設定）。九種夾帶的組合在修正前全部被接受 | 修正：`mailto:` 網址必須是最後一個參數，之後有任何參數就拒絕（`StartupArgumentError.ArgumentAfterMailtoLink`，錯誤訊息兩種語言）。登錄的命令列格式不變，既有的註冊不需要重寫 | Presentation 的 `Security/LaunchArgumentInjectionTests` |
| F2 | 中 | 更新來源只在建置時以參數指定，發行指令稿與執行時都沒有檢查網址的配置。更新套件只以版本清單中的 SHA 驗證，版本清單與套件來自同一個來源、沒有簽章；來源若是明文 `http`，網路上的任何人都能換掉套件 | 修正發行指令稿：只接受 `https` 網址與絕對路徑的目錄（本機或分享資料夾；可攜版的更新驗證使用本機目錄），其他（`http`、`file:`、相對路徑）在發行開始前失敗。執行時的檢查（`UpdateFeed.Read` 拒絕非 `https` 也非絕對路徑的值）屬於更新的程式碼，寫成給 Main 的建議 | 以 PowerShell 逐一代入八種值驗證判斷式，並實際執行發行指令稿確認 `http` 與相對路徑在建置開始前就失敗（見「更新」一節）；沒有自動化測試 |
| F3 | 低 | 單一執行個體的轉送管道接受含 `null` 的 JSON 陣列（例如 `[null]`），原樣交給啟動路由；解析器對 `null` 擲出例外。依程式碼推論，例外會讓接收轉送的迴圈結束，之後的啟動都無法交給既有的執行個體（結束代碼 3），直到重新啟動。只有同一位使用者的程序能連上管道 | 修正：含 `null` 的陣列與其他不合法的訊息一樣忽略，繼續等下一個 | Infrastructure 的 `SingleInstance/SingleInstanceGuardTests.Malformed_message_is_ignored_and_later_ones_still_arrive`（新增 `[null]` 與 `["mailto:…",null]`） |
| F4 | 低 | 匯出、另存 EML、mbox 與 PDF 的預設檔名由主旨產生，移除了控制字元卻沒有移除雙向格式字元；主旨可以讓另存對話框顯示的副檔名與實際的不同（例如看起來是 `.pdf` 的 `.eml`）。附件檔名早已移除這些字元 | 修正：`ExportFileNames.ForSubject` 移除雙向格式字元（與附件檔名相同的範圍） | Core 的 `LocalArchive/ExportFileNamesTests.Bidirectional_formatting_characters_are_removed_from_the_subject` |
| F5 | 低（說明不符） | 更新後端的說明寫「請求中除了架構與作業系統之外不帶任何東西」，既有的測試也只在沒有本機套件時驗證。套件資料夾中有目前版本的完整套件時（安裝過的應用程式通常如此，未在實際的安裝中確認），框架會再帶上 `id=MailDesk.App` 與 `localVersion=<目前版本>`。兩者都不是使用者、裝置或安裝的識別碼（所有安裝都一樣），沒有 `stagingId`，也沒有 Cookie | 以測試固定實際的請求；說明的更正寫成給 Main 的建議 | WebView 的 `Integration/UpdateFeedRequestTests.An_installed_copy_with_a_local_package_adds_only_the_product_name_and_its_version` |
| F6 | 低 | 封裝框架每次啟動都寫入 `%LOCALAPPDATA%\velopack\velopack.log`，不受 `--profile` 隔離 | 不修改：目前內容只有初始化訊息；套件文件說明自訂記錄器是「附加」在預設的記錄檔之外，只有自訂的位置來源才會取代它，要改 `VelopackStartup`（同時進行的任務的範圍），寫成建議 | — |
| F7 | 低（剩餘風險） | MCP 的標準輸入輸出模式連到 `127.0.0.1:<連接埠>` 時帶著權杖，但無法確認對方就是 MailDesk。同一台電腦上的**另一位** Windows 使用者可以在 MailDesk 沒有執行時佔用那個連接埠，收到權杖 | 不修改：需要多人共用的電腦與本機攻擊者；徹底解決要改用有存取控制的具名管道，屬於設計變更。寫進信任邊界的剩餘風險 | — |
| F8 | 低 | 還原時設定檔（AI 端點與外傳同意、規則、MCP 的等級）與資料庫來自備份檔；惡意的備份檔可以預先設定這些狀態。清單最大 256 MiB 會整份讀入記憶體，項目數沒有獨立的上限（由清單大小限制），寫入前不檢查剩餘空間 | 不修改：備份檔是使用者自己選擇的；還原後的暫停讓同步、規則、寄送、背景 AI 與 MCP 在使用者恢復之前都不執行，機密不在備份中（AI 金鑰要重新輸入）；所有項目以串流驗證雜湊與大小，磁碟用盡時以「磁碟已滿」失敗並移除寫入的項目。建議在還原核對中列出 AI 端點 | — |
| F9 | 資訊 | 更新套件沒有程式碼簽章，信任的根是 `https` 的更新來源本身；來源被入侵就能散布任何程式 | 已在 ADR-0022 第 7 點如實說明；建議取得憑證後以 `-SignParams` 簽章 | — |

- **弱點掃描**：NuGet 與 npm 都沒有已知的弱點（見下一節）。
- **信任邊界文件**：[信任邊界](../THREAT_BOUNDARIES.md) 補上撰寫、AI、MCP、啟動路由、列印與預覽、備份還原、OAuth、更新的信任區、邊界（B9 ～ B16）與威脅（T17 ～ T33）。

## 相依套件弱點掃描

| 範圍 | 指令 | 結果 |
|------|------|------|
| 所有產品、測試與工具專案（23 個，含遞移相依） | `dotnet list MailDesk.slnx package --vulnerable --include-transitive`（來源 nuget.org） | 23 個專案都是「has no vulnerable packages given the current sources」 |
| 網頁資產的正式相依（打包進產品的 21 個） | `npm audit --omit=dev`（`src/web`） | `found 0 vulnerabilities`（info、low、moderate、high、critical 都是 0） |

沒有需要升級的套件。掃描只涵蓋 NuGet 與 npm 的公告資料庫；隨附的原生元件不在其中：WebView2 執行階段隨系統的 Evergreen 通道更新；OpenCC 1.4.2 的原生程式庫（`third_party/opencc/opencc.dll`）以原始碼建置，處理不可信的郵件文字（簡繁轉換），它的安全公告要另外追蹤（列入給 Main 的建議）。

## 逐面檢視

每一面寫出檢查的內容、證據與結論。「證據」引用的測試都在本次基準中存在；標為「程式碼」的是閱讀程式碼得到的結論。

### 1. 閱讀器

- **檢查**：消毒、沙箱框架、內容安全政策、資源攔截、導覽與新視窗、遠端圖片代取、連結開啟、右鍵選單、信內尋找的代理；獨立閱讀視窗、郵件檔視窗、列印主機、PDF 與文字預覽、原始郵件檢視是否與主閱讀區同一套政策。
- **證據**：
  - 消毒與沙箱：`Rendering/SanitizationRuleTests`、`Rendering/AttackCorpusTests`（68 個攻擊樣本）；WebView 的 `Reader/ReaderPageTests`（產品配置下 25 個攻擊樣本零突破）、`Reader/ReadingSandboxTests`；實測方法與「沙箱框架獨立程序讓請求層政策失效」「推測性連線」兩個重大發現的對策見[網頁內容驗證紀錄](web-content-verification.md)。
  - 請求與網路：`ReaderHosting/ReaderRequestTests`、`ReaderEnvironmentTests`（黑洞代理伺服器）、`Reading/LoopbackBlackHoleTests`。
  - 遠端圖片：`Reading/RemoteImageFetcherTests`、`Reading/RemoteAddressPolicyTests`。程式碼：`RemoteImageFetcher` 的 `ConnectCallback` 先解析名稱、全部位址都通過 `RemoteAddressPolicy` 才連線，而且連到的就是檢查過的位址，沒有「檢查後再解析一次」的時間差（DNS 重新繫結無法繞過）；IPv6 中嵌入的 IPv4 也以 IPv4 規則檢查。
  - 導覽、連結與右鍵：`ReaderHosting/ReaderNavigationTests`、`ReaderContextMenuTests`、`Reading/Links/LinkConfirmationTests`、`LinkTargetTests`。程式碼：`ShellLinkOpener` 只把 `http`、`https` 交給殼層，`mailto:` 只開新信（`Mailto.TryParse`），其他配置（含 `file:` 與自訂協定）不開啟。
  - 信內尋找：`ReaderHosting/ReaderFindTests`（代理只在尋找期間、以工作階段權杖驗證）。
  - 輔助視窗：獨立閱讀視窗與郵件檔視窗使用同一個閱讀頁與政策（`ReaderHosting/StandaloneReaderPolicyTests`、`MessageFilePolicyTests`）；列印主機與 PDF 預覽使用 `SandboxedDocumentPolicy`（停用指令碼、只提供一份內容、其他請求 403、導覽與新視窗交給連結確認、下載與權限拒絕），並使用閱讀區的瀏覽器環境，對外連線同樣到黑洞（`Printing/PrintHostTests`、`Preview/PdfPreviewTests`）；圖片預覽以 WPF 解碼、文字預覽與原始郵件以唯讀文字方塊顯示，不經過瀏覽器（`Preview/AttachmentTextReaderTests`）。
- **結論**：通過。Legacy 的教訓「輔助視窗與主閱讀區同一政策」「禁止 `file:` 與自訂協定」都成立。

### 2. 編輯器與橋接

- **檢查**：撰寫頁的訊息驗證、貼上與拖放（HTML、檔案、圖片）、內嵌圖片、範本與簽名、回覆與轉寄的引文、閱讀頁與撰寫頁的使用者資料夾分離。
- **證據**：
  - 橋接：`Compose/Editor/ComposeEditorProtocolTests`、`ComposeEditorConnectionTests`；WebView 的 `Editor/EditorBridgeTests`。訊息有型別、工作階段與修訂，未知的型別與欄位雙方都拒絕。
  - 貼上：網頁的 `src/web/src/editor/paste.test.ts`；WebView 的 `Editor/PasteTests`（Word、Excel、網頁、Gmail 的剪貼簿樣本）。程式碼：貼上的 HTML 在惰性文件中解析，只保留 schema 的元素與屬性；遠端圖片與剪貼簿中的 `cid:` 一律丟棄；圖片只接受四種型別、單張 10 MB；具型別的節點（簽名、引文、範本變數）沒有解析規則，貼上不可能產生。
  - 拖放：程式碼：頁面的 `filesDropped` 訊息沒有任何欄位；主機只從瀏覽器隨訊息附帶的檔案物件（`CoreWebView2File`，來自使用者實際拖入的檔案）取得路徑，再只接受完整的絕對路徑（`ComposeEditorPage`、`ComposeEditorConnection.OnFilesDropped`）。頁面因此無法以文字指定要讀取的路徑（`ComposeHosting/ComposeBuiltEditorTests`）。
  - 資源：程式碼：`ComposeBrowserPolicy` 攔下所有請求，只提供編輯器資產（路徑正規化後必須在資產根目錄內）與登記過的內嵌圖片，其他 403；撰寫區的瀏覽器同樣以黑洞代理伺服器啟動；引文的顯示由 `DraftQuoteRenderer` 產生，它的遠端圖片取得器一律拒絕（`NoRemoteImages`），所以回覆與轉寄不會取得遠端圖片（`Compose/DraftCreationTests` 的引文消毒）。
  - 使用者資料夾：閱讀區 `<設定檔>/webview/reader`、撰寫區 `<設定檔>/webview/compose`，不共用 Cookie、儲存與橋接（`ComposeHosting/ComposeHostingTests`）。
  - `mailto:` 帶入的主旨與收件者的顯示名稱可以含百分比編碼的換行；新增的 `Security/HeaderInjectionTests`（Infrastructure）證明組裝寄送的快照與草稿副本時，換行不會變成 `Bcc` 或其他標頭，也不會增加信封的收件者。
- **結論**：通過。

### 3. OAuth 與機密

- **檢查**：PKCE、state、本機回送的接收、權杖的儲存、記憶體與日誌中的權杖、撤銷。
- **證據**：
  - 程式碼：`OAuthProtocol` 的 code verifier 與 state 各是 32 個密碼學安全的隨機位元組；`code_challenge_method=S256`；`LoopbackRedirectReceiver` 只在 `127.0.0.1`（`localhost` 時另加 `::1`）監聽作業系統指派的埠、`ExclusiveAddressUse`、每個連線 10 秒與 8 KiB 上限、state 以固定時間比較、重複參數拒絕、回應頁沒有指令碼並帶 `Referrer-Policy: no-referrer`；整個授權最多 10 分鐘；權杖端點的 `HttpClient` 不跟隨轉址、不使用 Cookie；所有端點在建構時檢查必須是 `https`。
  - 測試：`OAuth/OAuthSignInTests`、`OAuthTokenManagerTests`、`OAuthSecretContainmentTests`、`OAuthProviderDescriptorTests`；`Secrets/SecretStoreTests`、`SecretContainmentTests`。
  - 儲存：refresh token 以 DPAPI（目前使用者範圍，每個機密不同的熵）逐項加密；access token 只在記憶體；日誌只記錄機密的前綴（`SecretPrefix`），檔案日誌在寫入前再經過 `SensitiveDataRedactor`（`Logging/SensitiveDataRedactorTests`）。
  - 撤銷：移除帳號時呼叫供應者的撤銷端點，結果記錄在日誌（不含權杖）。
- **結論**：通過。

### 4. AI

- **檢查**：送出內容的範圍與同意、不可信郵件的圍欄、模型輸出的後處理、工具與提案只能經確認才有副作用、金鑰的保存。
- **證據**：[AI 紅隊驗證紀錄](ai-red-team-verification.md)（以「照做」的假模型重播被郵件誘導的工具呼叫：沒有未經確認的副作用、沒有越權讀取）；架構測試 `NoSideEffectBypassTests`、`ProposalExecutionPathTests`。另外檢查：
  - 端點：程式碼：`AiEndpointAddress` 只接受 `https`，或主機是回送位址的 `http`；不接受使用者資訊、查詢與片段；配接器再檢查一次並且不跟隨轉址，金鑰只送到保存時的來源。
  - 金鑰：程式碼與測試：AI 金鑰存在機密儲存（DPAPI），只放進請求的 HTTP 標頭；沒有任何工具讀得到設定或機密；沒有金鑰時即使環境變數有權杖也不送出（`AnthropicCredentialTests`、`OpenAiCompatibleRequestTests`）；不在備份與診斷匯出中。
  - 輸出的呈現：程式碼：`RestrictedMarkdown` 解析時就丟棄圖片的位址，連結只留下文字與網址的文字；`MarkdownView` 不使用 `Hyperlink` 與圖片元素。模型輸出因此無法載入遠端資源（例如把郵件內容編進圖片網址外洩），也不能被點擊開啟。
- **結論**：通過。

### 5. MCP

- **檢查**：預設關閉、只綁迴路位址、權杖的產生與比對、來源與 Host 標頭（DNS 重新繫結）、存取等級與授權範圍、輸出標示為不可信、標準輸入輸出模式。
- **證據**：`Mcp/McpHttpHostTests`（只在回送位址監聽、其他 Host 403、非回送位址的 Origin 403、權杖錯誤 401、1 MiB、`GET` 405、同時 4 個工作階段、逾時）、`McpServerControlTests`、`McpRedTeamTests`、`McpStdioBridgeTests`。程式碼：權杖是 256 位元的密碼學亂數，存在機密儲存；比對先各取 SHA-256 再以 `FixedTimeEquals` 比較，耗時與長度無關；每個請求重新讀取權杖，重新產生後立即生效；Kestrel 以空的設定建立，環境變數與設定檔不能改變監聽位址；工具結果的郵件內容以不可信的圍欄交出；還原後的暫停期間不啟動。
- **結論**：通過。剩餘風險 F7（其他 Windows 使用者佔用連接埠）。

### 6. 啟動路由

- **檢查**：`mailto:` 與命令列參數（夾帶本機檔案、超長、控制字元）、單一執行個體的轉送管道（誰可以連線、大小上限、驗證）、郵件檔的開啟。
- **證據**：
  - `Startup/LaunchArgumentParsingTests`（`attach`、`attachment`、`from` 忽略；不合法的百分比編碼保留原文；超過 8000 字元截斷；`file:`、`http:` 與非 `.eml` 的位置參數拒絕）。
  - **F1**：新增的 `Security/LaunchArgumentInjectionTests` 證明修正前網址之後的九種選項組合（`--profile` 指向遠端分享資料夾、`--profile=`、`--theme`、`--sample-data`、`--background`、`--restart-after`、`--unattended`、`--mcp-stdio`，以及在既有 `--profile` 之後再夾帶一次）全部被接受；修正後全部拒絕，而登錄的命令列（`--profile` 在網址之前）仍然有效。夾帶的位置參數早已被「最多一個位置參數」拒絕。
  - 轉送管道：程式碼：管道以 `PipeOptions.CurrentUserOnly` 建立（只有同一位使用者的程序能連線）、單則 64 KiB、交換 5 秒逾時、伺服器實例最多 2 個；`Infrastructure/SingleInstance/SingleInstanceGuardTests`。**F3** 的 `null` 元素已修正。
  - 郵件檔：程式碼與規格 13.3 第 7 點：唯讀完整讀入記憶體（50 MB 上限）後關閉，以與閱讀區相同的內容管線與政策顯示（`ReaderHosting/MessageFilePolicyTests`），不寫入資料庫。
  - 安裝與更新的掛鉤參數：`VelopackArguments.Strip` 在解析前移除框架的掛鉤參數（`Integration/VelopackArgumentTests`）。框架是否只處理第一個位置的掛鉤參數無法從套件文件確認；即使夾帶的掛鉤被框架處理，解除安裝的清除也只移除 MailDesk 的系統註冊（`UninstallCleanup`，不刪除設定檔目錄），使用者可以在設定中心重新註冊。
- **結論**：修正 F1、F3 後通過。

### 7. 檔案與路徑

- **檢查**：附件另存與開啟、匯出 EML 與 mbox、匯入、備份與還原、診斷匯出、內容檔案區、外部程式的啟動。
- **證據**：
  - 附件：`Core/Reading/AttachmentFileNameTests`（只取最後一段、移除控制與雙向格式字元、保留名稱加前綴、路徑必須在目的地內）；另存後寫入 `Zone.Identifier`（網際網路區域）；開啟以檔案路徑交給殼層，危險類型先確認。
  - 匯出：檔名由主旨產生（**F4** 修正雙向格式字元）；先寫到目的地旁的暫存檔再改名；mbox 以 mboxrd 跳脫。
  - 匯入：每封先以 MIME 解析器驗證，`MessageFileParser.MaxSize` 限制大小。
  - 備份與還原：程式碼：`BackupArchiveReader` 先驗證格式版本、清單的雜湊、清單的結構，再確認 ZIP 中的項目**恰好**是清單列出的（多出或缺少都拒絕）；項目路徑只能是 `settings.json`、`mail.db` 或 `content/<雜湊>` 且雜湊與內容相符，**寫入的路徑由程式決定，不使用 ZIP 中的名稱**，因此沒有路徑穿越；每個項目以串流讀取，超過清單的大小立即失敗，雜湊不符拒絕；資料庫另外檢查 SQLite 標頭與 schema 版本；還原的資料庫再做 `integrity_check`。暫存區的完成標記與換入日誌讀回時，項目名稱必須在固定的清單中、保留資料夾的名稱必須有固定的前綴而且不含路徑字元。測試：`Backup/BackupIntegrityTests`、`BackupRoundTripTests`、`RestoreStagingTests`；Integration 的 `Restore/RestoreHoldDovecotTests`、`RestoreTwiceDovecotTests`（還原的設定檔在恢復之前沒有任何遠端副作用）。**F8** 為剩餘的限制。
  - 診斷匯出：只含環境、健康檢查、遮罩後的日誌與設定、資料庫的數量；不讀取機密儲存與內容檔案區（`Diagnostics/DiagnosticsExportTests`、`DiagnosticSettingsMaskerTests`；規格的 D39 以已知的測試機密搜尋每個檔案）。
  - 內容檔案區：以內容的 SHA-256 定址，檔名不來自外部字串。
  - 外部程式：程式碼：所有以殼層開啟的對象都經過檢查——連結只有 `http`、`https`（`ShellLinkOpener`），OAuth 與精靈的網頁只有 `https`，其他是固定的文字（`ms-settings:` 的預設應用程式頁、設定檔資料夾、隨附的授權檔）或另存後的附件路徑；啟動自己（開啟還原的設定檔、重新啟動）以 `UseShellExecute = false` 與 `ArgumentList` 逐一傳入參數，不經命令列直譯。
- **結論**：修正 F4 後通過；F8 不修改，理由見摘要。

### 8. 更新

- **檢查**（程式碼在基準中，直接檢視）：更新來源的傳輸安全、套件的驗證、請求不帶識別、掛鉤參數的處理、解除安裝清除的範圍。
- **證據**：
  - 來源：`UpdateFeed` 從組件中繼資料讀取建置時寫入的值；開發建置沒有中繼資料，更新功能不出現、不連線（`UpdateFeedRequestTests.A_development_build_has_no_update_source`、`A_build_without_an_update_source_never_connects`）。值的配置沒有檢查（**F2**）。發行指令稿的新檢查以 PowerShell 逐一代入驗證：`https://example.com/maildesk/releases`、`HTTPS://example.com/x`、`C:\work\feed`、`\\server\share\feed` 接受；`http://example.com/r`、`file:///C:/feed`、`ftp://example.com/x`、相對的 `feed` 拒絕；實際執行 `publish.ps1 -UpdateFeed http://example.com/x` 與 `-UpdateFeed feed`，都在建置開始之前以錯誤結束。`Test-PortableUpdate.ps1` 傳入的是暫存目錄下的絕對路徑，仍然通過。
  - 套件驗證：套件文件（`Velopack.xml`）說明下載的套件以版本清單中的 SHA1／SHA256 比對（`VerifyPackageChecksumAsync`、`ChecksumFailedException`）；沒有簽章驗證。由此推論信任的根是更新來源與它的傳輸（**F2**、**F9**）。
  - 不帶識別：既有的測試證明沒有本機套件時只有 `arch`、`os`、`rid`，標頭只有 `Velopack/1.2.161` 的 User-Agent、沒有 Cookie；新增的測試證明安裝過的應用程式另外帶 `id=MailDesk.App` 與 `localVersion`（**F5**），沒有 `stagingId` 或其他識別碼。
  - 掛鉤與解除安裝：`VelopackStartup` 關閉啟動時自動套用（只在使用者按下後套用）；解除安裝的掛鉤只呼叫與 `--unregister` 相同的註冊清除，設定檔目錄保留（`Integration/UninstallCleanupTests`）；套用更新時重新啟動不帶參數。
  - 記錄檔：**F6**。
- **結論**：修正 F2（發行指令稿）後通過；執行時的檢查與說明的更正寫成建議。

## 給 Main 的建議

1. **`src/MailDesk.Desktop/Updates/UpdateFeed.cs`**（F2 的執行時檢查）：`Read` 只在值是 `https` 的絕對網址，或完整的目錄路徑（`Path.IsPathFullyQualified` 而且不以兩個字元以上的配置名稱加冒號開頭）時傳回它，否則傳回 `null`（更新功能不出現）。`UpdateFeedRequestTests` 直接以 `http://127.0.0.1` 建構後端，不經過 `UpdateFeed.Read`，不受影響。
2. **`src/MailDesk.Desktop/Updates/VelopackUpdateBackend.cs`**（F5）：類別說明改為「請求中只有架構、作業系統、執行階段識別，安裝過的應用程式另加套件識別碼（產品名稱）與目前的版本；沒有使用者、裝置或安裝的識別碼，也沒有 Cookie」。ADR-0022 第 6 點與 `docs/OPERATIONS.md` 若要描述請求內容，也依此寫。
3. **`VelopackStartup` 或 `Program.cs`**（F6）：若要讓封裝框架不寫 `%LOCALAPPDATA%\velopack\velopack.log`，需要以 `VelopackApp.SetLocator` 提供自訂的位置來源（套件文件：`SetLogger` 只是附加，提供自訂位置來源時才會忽略預設的記錄器）。自訂位置來源要重做安裝路徑的偵測，風險高於收益；建議維持現狀，在 `docs/OPERATIONS.md` 說明這個檔案的存在與內容。
4. **規格 13.2 第 1 點**（F1）：加上「`mailto:` 網址必須是最後一個參數；之後有任何參數都是錯誤（登錄的命令列把網址放在最後，之後的參數只可能是網址夾帶的）」。13.4 第 1 點的命令列格式不變。
5. **規格 13.12 第 2 點**（F4）：預設檔名的規則補上「移除控制字元與雙向格式字元」。
6. **還原核對**（F8）：在還原前的盤點或還原核對中列出備份帶來的 AI 端點（主機）與是否已同意外傳，讓使用者在恢復之前看得到。
7. **原生元件的安全公告**：OpenCC（`third_party/opencc`）不在 NuGet 與 npm 的掃描中，處理不可信的郵件文字；發行前查核它的上游公告，並列入發行檢查清單。
8. **程式碼簽章**（F9）：取得憑證後以發行指令稿的 `-SignParams` 簽章安裝程式與執行檔。

## 已知限制

- F1 的修正只在 MailDesk 這一端拒絕夾帶的參數；Windows 與各瀏覽器如何代入 `%1` 沒有逐一實測（不能在使用者的電腦上註冊協定或開啟瀏覽器）。
- F3 的影響（接收迴圈結束、之後的啟動以結束代碼 3 結束）是依程式碼推論，沒有以真實的兩個程序重現。
- 封裝框架是否處理非第一個位置的掛鉤參數，沒有實測（處理掛鉤會結束測試程序）。
- 發行指令稿的檢查以 PowerShell 代入驗證，沒有自動化測試；`Test-PortableUpdate.ps1` 使用本機目錄的更新來源，仍然通過檢查。
