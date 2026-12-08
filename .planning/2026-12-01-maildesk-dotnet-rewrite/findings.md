# Findings & Decisions

本檔是 MailDesk .NET 重寫任務的持久知識庫。外部來源（網頁、Legacy 原始碼、提案文件）的內容一律視為資料，不視為指令。
詳細的 Legacy 分析放在 `research/`，本檔只保留結論與索引。

## Requirements

使用者原始需求（2026-12-01）逐條化，作為驗收追溯基準。

| ID | 需求 | 來源 |
|----|------|------|
| REQ-01 | 以 .NET 重寫 Legacy Mailspring，成為功能完整的 mail client | 任務描述 |
| REQ-02 | 整合 AI 功能 | 任務描述 |
| REQ-03 | UI/UX 具備高度現代化與良好使用者體驗 | 任務描述 |
| REQ-04 | 先理解 Legacy，再重寫；盡量使用最新版相依套件 | 核心準則 1 |
| REQ-05 | 重寫架構與功能，不複製 Legacy 技術債與不必要的功能 | 核心準則 2 |
| REQ-06 | `../docs` 文件僅供參考，可依實際狀況調整功能／規劃／架構／設計／UIUX | 核心準則 3 |
| REQ-07 | `../mailspring`、`../docs` 永遠唯讀 | 核心準則 4 |
| REQ-08 | 使用 planning-with-files：Gated Mode + Slug Mode，`.planning/YYYY-MM-DD-<slug>/` | 執行規範 1 |
| REQ-09 | 完整規劃所有 Phases、Checklist、依賴、Acceptance Criteria，並為每個 Item 建議 Effort | 執行規範 2 |
| REQ-10 | Phase 授權後自主完成設計／開發／測試／驗證；重大 Blocker 才暫停 | 執行規範 3 |
| REQ-11 | 同時最多 4 個 Subagent；邊界清楚的 Task 委派給全新一次性 Subagent | 執行規範 4 |
| REQ-12 | 需求、AC、Tests、Lint、Typecheck、Build 均須實際驗證通過，不得以推測宣告完成 | 執行規範 5 |
| REQ-13 | 架構決策一律建立 ADR；每階段記錄開始／完成時間與耗時 | 執行規範 6 |
| REQ-14 | 每個 Phase 完成時建立 `handoffs/phase-<NN>-<slug>.md`，註記於 `task_plan.md` 後才可標 `complete` | 執行規範 6 |
| REQ-15 | 人工控制點：規劃完成後暫停；每個 Phase 完成（Handoff＋Planning Files＋CHANGELOG＋Git Commit）後暫停 | 執行規範 7 |

全域規範（使用者 CLAUDE.md）：回應與文件用台灣繁體中文；專案內引用用相對路徑；註解不得引用外部文件／編號；不主動用 superpowers；改動 ≥3 檔開 feature branch；不開 PR；測試成本與風險成比例。

## Research Findings

### 文件 A：`MailDesk-Windows-DotNet-Rewrite-Proposal.zh-TW.md`（2026-11-28，v1.0）

- 建議技術：.NET 10 LTS、WPF、WebView2、MailKit／MimeKit、SQLite（FTS5）、官方 OpenCC C API。
- 對照基線：Mailspring 1.26.2（commit `4de23b0`）；當時 master `7a8ab27` 為 2.0.0（含本機 AI），不視為已發布承諾。
- 功能契約 F01–F30（多帳號、provider、資料夾／標籤、討論串、三版面、已讀／星號／封存、移動／刪除、撰寫、身分／簽名、HTML／純文字、草稿、附件、範本、撤銷寄送、延後寄送、Snooze／提醒、規則、搜尋、預覽／列印、EML、主題、快捷鍵、多視窗、Windows 整合、聯絡人、OpenCC、AI、診斷、備份、Undo）。
- 明列延後／刪除：完整日曆／CalDAV、聯絡人雙向同步、共享信箱、第三方外掛相容、MCP、內建模型推論、Mailspring ID、開信／連結追蹤、公司資料補全、雲端分享、背景文法檢查、全信箱 RAG、POP3／PST／EWS、S/MIME／PGP。
- 資料不變條件：原始 MIME 不被衍生顯示修改；IMAP 識別＝帳戶＋資料夾＋UIDVALIDITY＋UID；UI 狀態＝遠端已確認＋本機待提交意圖；意圖用明確語意不用 Toggle；單一 writer、短交易、WAL。
- 下載完整性三態：`HeaderOnly`／`BodyPartsCached`／`FullRawCached`。
- 寄件兩組獨立狀態機：Submission（含 `SubmissionUnknown`）與 SentCopy（含 `CopyUnknown`）；Submitting 中當機不得自動重送。
- OpenCC：`s2twp` 預設、DOM 文字節點轉換、原件不變、簡繁雙欄位搜尋、FTS5 trigram＋短詞補查。
- AI：Provider／Model profile／Mail action 三層設定；OpenAI-compatible 最小契約；不可信郵件與輸出；無工具權限；串流／取消／Incomplete 狀態。
- 安全：閱讀 WebView（無腳本、擋遠端資源）與編輯器 WebView（受信任本機資產）分離；DPAPI 保存機密；日誌不含內文。
- 高風險情境集：M01–M21（郵件）、O01–O07（OpenCC）、A01–A08（AI）、U01–U06（UI／封裝）。
- 效能起點：冷啟動約 3 秒、快取開信 p95 ≤300 ms、本機搜尋 p95 ≤500 ms、UI 停頓 >100 ms 需調查。

### 文件 B：`MailDesk-UI-UX-Redesign-Proposal.zh-TW.md`（2026-11-30）

- 分析對象是既有的第一版實作（`wanghy6503/mail-desk` @ `8165d35`，WPF、.NET 11 SDK `11.0.100`），不是 Legacy。
- 第一版的主要 UX 問題（本次重寫應從一開始避免）：
  - P0：主清單沒有寄件者；頂部 11 個功能按鈕同列；新信入口要經草稿管理；搜尋／閱讀各開視窗；待寄／日誌／維護狀態分散。
  - P1：附件藏在 Expander 的 ComboBox；撰寫欄位過多；左導覽固定寬度；AI 表單承載過多狀態。
  - P2：樣式分散、缺設計系統；多數畫面邏輯在 code-behind。
- 建議方向：以任務為中心的工作區；全域列（搜尋／需要處理／設定）＋左導覽＋清單＋閱讀＋按需助手；命令分層；設定中心；語意色彩 tokens；複合郵件列（寄件者第一層）；搜尋在工作區內並保留返回上下文；撰寫直接可達；寄件狀態忠實呈現。
- 版面斷點：≥1280 三欄；1024–1279 導覽收精簡；620–1023 清單／閱讀切換。
- 使用者旅程 J01–J08、狀態文案表、15 條不可退讓的資料與狀態斷言、Windows 回歸矩陣。

### 文件 C：`MailDesk_UI_Revamp_Proposal.docx`（2026-11-30，MailDesk Next）

- 定位：Windows 11 Fluent Design。兩張概念稿（合成資料）：
  - 圖 1 主工作區：標題列內嵌全域搜尋；命令列（主要按鈕「新增郵件」＋同步／封存／刪除／移動／稍後處理＋版面配置＋AI 助手）；最左圖示導覽軌（郵件／聯絡人／提醒／AI／設定）；資料夾欄（統一收件匣、星號、草稿、已寄、待寄匣、稍後處理＋帳號樹＋新增帳號）；清單（篩選 chip：全部／未讀／星號／附件；日期群組；頭像＋寄件者＋主旨＋摘要＋時間）；閱讀區（回覆／全部回覆／轉寄／獨立視窗／更多、寄件者卡、行內 AI 助手卡、附件卡）；底部狀態列。
  - 圖 2 撰寫視窗＋AI 側欄：傳送 Split Button、附件／圖片／範本／AI 潤稿；寄件者下拉、收件者 Chip、副本／密件副本連結、主旨；格式列；草稿儲存狀態；AI 面板（動作按鈕、模型、範圍、執行前檢視輸入／端點／費用、結果、來源、複製／重新產生）。
- 尺寸建議：標題＋命令列 48＋48、導覽軌 48–56、資料夾 200–240、清單 320–420、AI 320–400、狀態列 26–30（DIP）。
- 色彩 tokens 初稿（Light／Dark）、字型（Segoe UI Variable＋Microsoft JhengHei UI）、間距 4／8／12／16／24／32、圓角 4–8。
- 技術選型建議：原生 WPF Fluent 首選；WPF UI／ModernWpf 備選；WinUI 3 與全 Web UI 暫不採用。

### `client_secret_*.json`

- Google「installed」（桌面）類型的 OAuth client 設定，redirect URI 為 `http://localhost`。代表使用者已有自己的 Google OAuth 應用註冊，可用於 Gmail 實帳驗證。
- 屬機密：不得複製進存放庫、Planning Files、日誌或任何對外請求；程式只在執行期由使用者匯入並以 DPAPI 保存。

### Legacy 概況（`../mailspring`，唯讀）

- 本機版本：`master` commit `7a8ab27`，`app/package.json` 版本 `2.0.0`（比文件 A 的 1.26.2 基線新，含本機 AI、MCP、Views）。
- 規模：`app/src` ＋ `app/internal_packages` 共 900 個 TS／TSX、約 16 萬行；53 個內建套件。
- `mailsync/`（C++ 同步引擎子模組）在本機是空目錄；子模組釘選 commit `beea1dba`（`Foundry376/Mailspring-Sync`）。
- 最大的套件：`views`（19.8k 行，「Sandboxed, agent-authored perspectives on your mail」）、`main-calendar`（13k）、`message-list`（5.1k）、`onboarding`（5k）、`contacts`（4.8k）、`events`（4.5k）、`mcp-server`（4.5k）、`preferences`（4k）、`activity`（3.9k）、`thread-list`（3.5k）。
- 架構要點（Legacy `CLAUDE.md`）：UI 對資料庫唯讀；所有寫入由 C++ 引擎執行；UI 以 Task 請求變更，引擎以 stdout JSON delta 回流；QuerySubscription 提供即時查詢。
- 授權：GPL-3.0。

### Legacy 深度分析報告索引

| 報告 | 範圍 | 狀態 |
|------|------|------|
| `research/legacy-01-data-tasks-bridge.md` | 資料模型、任務、同步橋接、Perspective、憑證與雲端相依 | 完成（690 行） |
| `research/legacy-02-sync-engine.md` | Mailspring-Sync C++ 引擎行為（commit `beea1dba`） | 完成（564 行） |
| `research/legacy-03-workspace-ui.md` | 主視窗工作區 UI／UX、搜尋、命令與快捷鍵 | 完成（672 行） |
| `research/legacy-04-compose-send-content.md` | 撰寫、寄送、內容管線、規則 | 完成（726 行） |
| `research/legacy-05-shell-settings-onboarding.md` | 設定、Onboarding、主題、主程序、視窗與系統整合 | 完成（723 行） |
| `research/legacy-06-ai-mcp-views-cloud.md` | AI、MCP、Views、翻譯／文法、雲端相依、CHANGELOG 教訓 | 完成（741 行） |
| `research/legacy-07-calendar-contacts.md` | 行事曆、事件、聯絡人 | 完成（428 行） |

### Legacy 分析結論（Wave 1）

以下是會直接影響新設計的結論；細節與 `路徑:行號` 證據在各報告中。

**值得沿用的設計**

- 單一寫入者＋任務意圖＋變更事件驅動的即時查詢（UI 對資料庫唯讀）。
- Message 與 placement 分離：一封邏輯郵件對應多筆「資料夾副本」（資料夾、UID、flags、Gmail labels、進行中的搬移目的地）；搬移被視為「來源副本消失、目的地副本出現」，郵件識別與本機附加資料不變；沒有副本的郵件延遲清除。
- Gmail 只同步 All Mail／Spam／Trash 三個實體資料夾，其餘視為標籤；Gmail 每封信只保留一份 placement。
- 樂觀更新期間鎖定已知副本，不讓掃描結果蓋掉尚未送達伺服器的本機變更。
- 資料夾角色判定：先看 SPECIAL-USE 屬性，再比對多語系名稱表；非 Gmail 保留使用者指定的角色。
- 同步節奏常數：新信即時、淺掃 2 分鐘、深掃 10 分鐘、QRESYNC 缺漏掃描 24 小時；初次回掃分塊 750／1024；內文預抓 90 天內、每輪每資料夾 30 封、跳過 spam／trash。
- 討論串只用 Gmail thread id 或 References 鏈歸併，不比對主旨。
- 聯絡人排名：寄出 +10、收到 +1，排除 noreply 類地址與超過 25 位收件者的信。
- 視角感知的「移除」語意（收件匣封存、封存檢視丟垃圾桶、垃圾桶不動作、標籤檢視移除標籤）與「移除後自動前進到相鄰討論串」。
- 討論串預設展開規則（未讀＋最後一則＋最後草稿）、引文預設摺疊、自動標已讀延遲可設定（預設 500 ms，可選手動）且不進 Undo。
- 回覆／全部回覆／轉寄的欄位推導規則（報告 04 的 R1–R10）、收件者 token 行為、送出前檢查、Undo Send（預設 5 秒）。
- 伺服器特例清單：iCloud 停用 QRESYNC、Cyrus UID 上限用 UIDNEXT-1、Yahoo 的 COPYUID 不可信與 MESSAGELIMIT、UIDNEXT=0 的伺服器、O365 的 LIST NO、Coremail 需送 ID。

**必須避免的技術債與缺陷**

- 寄送：防重複旗標在寄出前就存檔，寄送中當機會被標成完成且無錯誤；SMTP 失敗無冪等保護；回信 References 只放上一封、轉寄會覆寫。
- 刪除：fallback 用一般 EXPUNGE，會清掉其他用戶端只標了刪除的信。
- 草稿從不寫回伺服器；延遲動作（Undo Send、Send Later、Snooze、提醒）依賴雲端 metadata 與引擎到期事件，喚回靠「寄信給自己」。
- 已讀／星號是 toggle 型任務；驗證失敗靠字串比對；引擎當機後無退避；不可重試錯誤直接結束程序。
- 抓整封 RFC 822 並把所有附件寫入磁碟；內文抓取失敗的佔位不再重試。
- 搜尋：FTS 用 `porter unicode61`（中文效果差）、主旨不更新、結果上限 1000、`NOT` 優先序錯誤、`has:attachment` 掃 JSON。
- UI：焦點／游標／選取三種概念且依版面而異；快捷鍵是否生效取決於工具列按鈕是否掛載；Gmail 範本有十多個無實作的綁定；帳號側欄不可收合；錯誤多用阻擋式對話框；通知一次只顯示一張。
- 內容安全缺口：消毒 allowlist 保留表單元素且 iframe 允許表單提交；翻譯結果未再消毒；遠端圖片阻擋用字串 regex 且預設自動載入；追蹤像素移除只對自己寄的信生效；郵件內可觸發應用程式內部協定連結。
- 編輯器：Slate v0 加大量修補；以 HTML 為草稿真實來源並用 regex 操作簽名、引文與範本；回覆／轉寄會遺失內嵌圖片。
- 規則存在 localStorage、只算「首次安裝以來」、重跑時內文條件失效。
- 確認的缺陷：草稿計數恆為 0、星號 Undo 文字錯誤、聯絡人類任務無法復原、郵件聯絡人跨帳號共用一筆。

**不需要沿用的相容性**

- Legacy 的郵件 ID／資料夾 ID 雜湊公式是為了對上 Mailspring 雲端 metadata；MailDesk 不使用該雲端，因此不需要逐 byte 相容，也不匯入 Legacy 資料庫。

### Legacy 分析結論（Wave 2）

**設定、帳號建立與系統整合（`legacy-05`）**

- 設定 schema 有 45 個鍵，另有 30 多個不在 schema 卻實際使用的鍵；郵件規則與視窗狀態存在瀏覽器儲存區；設定移轉是空實作。新版改用有版本的強型別設定與移轉，規則、簽名、範本存資料庫。
- 帳號建立：OAuth 走系統瀏覽器加 loopback（固定埠，被佔用即失敗）、PKCE 與 state；Microsoft 有管理員核准的退路與共用信箱流程；非 OAuth 的自動偵測順序是 MX、已知供應者表、Autoconfig、SRV（指向網域外需確認）、猜測；不受信任的憑證可審查後以指紋放行。首次設定會未經詢問就開啟開機啟動。
- 真正的視窗只有主視窗、首次設定、撰寫、討論串四種；關閉主視窗預設縮到系統匣。
- Windows 整合齊全但多處是權宜實作：以登錄檔匯入註冊 `mailto:`、手繪點陣徽章、寫死的英文字串、通知點擊的雙路徑去重。
- 通知規則值得沿用：只通知啟動後新到、在收件匣、未讀、非自己寄出的郵件；五封以上合併；系統勿擾期間不通知。
- 語系：118 個語言檔，台灣繁體中文完整度約 98%。新版先提供台灣繁體中文與英文。

**AI、MCP、Views 與雲端相依（`legacy-06`）**

- 本機 AI 使用約 580 MB 的小型模型，只有抽取、摘要、自由生成三種能力，目前只有 Views 使用；開啟頁面就會自動下載模型且未先詢問；快取鍵不含內容；失敗被靜默吞掉。
- 值得沿用：摘要的三欄輸出（重點、對方的要求、是否需要處理）、「只用信中事實」的提示、不可信內容的圍欄、結構化標記優先而模型其次、確定性的幻覺過濾（值必須出現在原文）。
- Views 是由雲端代理撰寫、在沙箱中執行的自訂檢視，綁定 Mailspring 雲端與付費配額，列為候選而不納入 R1。
- MCP 伺服器有 28 個工具與三段存取等級，範圍控制與輸出閘門設計良好；缺口是寄信與整理沒有逐次確認、權杖明文存放、回傳內容未標示為不可信、沒有設定時等於全部開放。
- 共有 26 類對外連線；翻譯、文法檢查、對話分享、Views 撰寫都會把郵件內容送到雲端。
- 歷年安全修正的教訓：禁止 `file:` 與自訂協定、所有由外部字串組成的路徑都要驗證在根目錄內、輔助視窗（列印、預覽、顯示原文）必須與主閱讀區同一政策、回覆與轉寄不得抓取遠端圖片、不提供關閉憑證驗證的選項、日誌必須遮罩機密、不經 shell 啟動外部程式。

**行事曆與聯絡人（`legacy-07`）**

- 會議邀請的最小集合（偵測解析、卡片、回覆主辦人、本機記住答案、新版提示）約為 Legacy 的四分之一，排入 R1。
- 完整行事曆的工作量很大（展開引擎、檢視、編輯器、重複事件編輯各為大型工作），且 Legacy 有明顯缺口：重複規則只支援五種並會覆寫複雜規則、沒有「此次及之後」、不自行寄出邀請、時區清單沒有台北。排入擴充 Phase 18 與 19。
- 聯絡人把通訊錄條目與郵件擷取位址混在同一張表；新版分成「收件者歷史」與「聯絡人」兩個模型。通訊錄同步排入擴充 Phase 17。

### 開發環境（2026-12-01 實測）

- OS：Windows 11 Pro 10.0.26300；Shell：Git Bash。
- .NET SDK：已安裝 `9.0.319`、`10.0.404`；未安裝 .NET 11。winget 顯示 `Microsoft.DotNet.SDK.11` 版本 `11.0.100` 已 GA。
- Node `v24.22.1`、Git `2.55.0`、Python `3.14.4`。
- 專案存放庫：`main` 分支尚無任何 commit；`.codegraph/`、`.codebase-memory/` 為工具索引（應加入 `.gitignore`）。
- 同層目錄 `../mailspring.codex`（第一版實作）與 `../MailDesk-backups` 未被指定為輸入，本任務不讀取其原始碼。
- 硬體：i7-11800H、64 GB RAM；螢幕 3456×2160、縮放 175%（實測高 DPI 環境）。
- WebView2 Runtime `158.0.4370.45`（Evergreen，已安裝）。
- Visual Studio Enterprise 2022 `17.14`（含 VC x64 工具，可建置 OpenCC 原生 DLL；`cmake` 不在 PATH，需使用 VS 內附版本）。
- Docker `29.9.3`（Linux 容器，可用於 IMAP／SMTP 整合測試伺服器）；PowerShell `7.6.10`；`gh 2.96.0`。

### 技術堆疊查證（2026-12-01，NuGet 官方索引與官方文件）

| 項目 | 查證結果 | 來源 |
|------|----------|------|
| .NET 11 | 2026-11-10 GA，STS，支援至 2028-11-14；與 .NET 10 LTS 同日終止支援 | dotnet.microsoft.com 支援政策頁 |
| WPF on .NET 11 | 以修正為主：mixed-mode 組件（self-contained 會帶 `ijwhost.dll`）、DWM 當機防護、Fluent 視窗 backdrop、weak events | learn.microsoft.com `wpf/whats-new/net110` |
| WPF Fluent 主題 | .NET 9 起內建（`ThemeMode`），官方文件仍標示部分 API 為 experimental | dotnet/wpf `using-fluent.md` |
| MailKit／MimeKit | `5.0.0`（2026-11-10），重大版本：改相依 `MimeKit.Core`、不再相依 BouncyCastle；`Send`／`SendAsync` 回傳 `SendResult`（含 Accepted／Rejected 收件者）；capability 改為集合；大小欄位改 64-bit；新 MIME parser；NuGet 套件內附 `docs/PortingGuide.md` | jstedfast/MailKit、MimeKit ReleaseNotes |
| Microsoft.Data.Sqlite | `11.0.0`；`SQLitePCLRaw.bundle_e_sqlite3` `3.0.5` | NuGet |
| Microsoft.Web.WebView2 | `1.0.4370.26` | NuGet |
| CommunityToolkit.Mvvm | `8.4.2` | NuGet |
| WPF-UI | `4.3.0`（2026-05-04）；與 .NET 11 的相容性未見官方說明，需以 spike 驗證 | NuGet、lepoco/wpfui |
| Microsoft.Extensions.AI | `11.0.1`（Abstractions／OpenAI 同版）；`OpenAI` `2.15.0`；`OllamaSharp` `5.5.2` | NuGet |
| Anthropic（官方 C# SDK） | `13.15.0`（2026-11-30）；支援 Messages、串流、結構化輸出、`BetaToolRunner`、token 計數，並提供 Microsoft.Extensions.AI `IChatClient` 整合 | NuGet、claude-api skill 的 `csharp/claude-api/README.md` |
| Claude 模型（快取於 2026-11-03） | `claude-opus-5-5`（$4／$20 每百萬 token，預設建議）、`claude-sonnet-5-5`（$2／$10）、`claude-haiku-5-5`（$0.10／$0.50）、`claude-fable-5-2`（$8／$40）；皆 1M context。新模型拒絕 `temperature` 等取樣參數與強制 `tool_choice`，thinking 以 `effort` 控制 | claude-api skill |
| ModelContextProtocol（官方 C# SDK） | `2.4.0` | NuGet |
| 身分驗證 | `Microsoft.Identity.Client` `4.92.0`；`Google.Apis.Auth` `1.78.0`；`Microsoft.Graph` `6.11.1` | NuGet |
| HTML 處理 | `HtmlSanitizer` `11.0.74`；`AngleSharp` `1.11.0`；`Markdig` `1.6.0` | NuGet |
| 測試 | `xunit.v3` `4.0.3`；`TUnit` `1.90.1`；`NSubstitute` `6.2.0`；`AwesomeAssertions` `9.6.0`；`FlaUI.UIA3` `5.0.0`；`Testcontainers` `4.17.0`；`Verify.Xunit` `31.12.5` | NuGet |
| 其他 | `Serilog` `4.4.1`；`System.Reactive` `7.0.0`；`DynamicData` `9.5.0`；`Ical.Net` `5.2.4`；`H.NotifyIcon.Wpf` `2.4.1`；`Velopack` `1.2.161`；`Microsoft.Windows.CsWin32` `0.3.371`；`OpenCCNET` `1.1.0`（受管理實作） | NuGet |
| 其他 UI 框架（對照） | `Microsoft.WindowsAppSDK` `2.7.0`；`Avalonia` `12.2.0` | NuGet |

注意：MailKit 5、Microsoft.Extensions.AI 11、Anthropic SDK 13 等都在知識截止日之後發布，實作時必須以套件內附文件與官方文件為準，不得憑舊版記憶撰寫 API 呼叫。

## 未結項目索引（2026-12-06 整理）

Phase 1 ～ 6 的發現在 `archive/findings-phases-01-06.md`，Phase 7 開始前的未結項目與 Phase 8 準備在 `archive/findings-phase-07.md`。各 Phase 留給後續的項目以交接的「後續工作」與「風險與未驗證項目」為準；這裡只列跨 Phase 的未結項目。

- 附件另存的間歇失敗（目的檔案出現後消失）尚未查明（Phase 5 交接的風險）；動到附件另存時先加上記錄。
- 預設快捷鍵範本是 Outlook，單鍵快捷鍵（L、V 等）只在 Gmail 範本（Phase 6 交接）。
- 待環境驗證（Phase 9 結束停下時詢問使用者）：真實 Gmail 的草稿同步、寄送與寄件副本；撰寫與寄送畫面的截圖審查；注音、倉頡與 Excel 貼上；需要前景的明確執行端對端（C03、草稿卡片 J01、J02、J03 的鍵盤路徑等）。
- 端對端的 UI Automation 查詢每次列舉桌面上所有頂層視窗（這台機器約 660 個），單次 0.5 ～ 0.9 秒；有時間壓力的步驟（5 秒的短暫通知）要在確認後立即操作。可以改為先從已知的主視窗尋找，再退回列舉整個桌面（會碰到整個測試工具，留待需要時）。
## Phase 8 搜尋效能的量測（2026-12-06）

- `LocalSearchBenchmark.Measures_first_pages`（Release、WAL 檔案資料庫、所有郵件的範圍、第一頁 100 個討論串含涵蓋範圍；量測時另有 3 個 Subagent 在建置，數字偏高）：
  - 一萬封：暖中位數 18 ～ 81 ms、p95 最高 178 ms（兩個詞的交集）。
  - 十萬封（41,954 個討論串）：暖中位數 290 ～ 986 ms、p95 最高 2,262 ms；**沒有符合的查詢也要約 290 ms**，表示固定成本（涵蓋範圍的計數、範圍與存在的判斷）就超過一半的預算；常見字還要讀完全部命中再排序。
- 結論：十萬封不符合 p95 500 ms 的目標，需要最佳化（P08-13）：涵蓋範圍在第一頁送出之後計算並快取、以郵件識別碼（依收信時間產生）由新到舊列舉命中並在湊滿一頁的討論串時停止、搜尋用的窄索引或覆蓋索引。

## Technical Decisions

（規劃完成時彙整；正式決策以 `docs/adr/` 為準。）

| Decision | Rationale |
|----------|-----------|
| 規劃階段的 11 項架構決策 | 逐項記錄在 `docs/adr/0001` ～ `0011`（狀態為提議），摘要見 `task_plan.md` 的 Decisions Made |
| 功能範圍 | `docs/FEATURE_MATRIX.md`：43 項 R1 功能、3 項擴充、7 項候選，以及 Legacy 53 個內建套件（主題類合併後共 46 列）的逐項處置 |
| 計畫結構 | 19 個 Phase、181 個 Checklist 項目；M1 為 Phase 1 ～ 8，R1 為 Phase 9 ～ 16，擴充為 Phase 17 ～ 19 |
| 計畫重組（2026-12-05） | 14 個 Phase、167 個 Checklist 項目（Phase 7 之後 98 個）；M1 為 Phase 1 ～ 7，R1 為 Phase 8 ～ 12，擴充為 Phase 13 ～ 14；理由見 `task_plan.md` 的 Decisions Made |

## Issues Encountered

| Issue | Resolution |
|-------|------------|
| Legacy `mailsync/` 子模組為空，無法在本機閱讀同步引擎 | 由 Subagent 以 sparse＋shallow clone 取公開上游到暫存目錄，僅供閱讀 |
| Legacy 未被 CodeGraph／codebase-memory 索引 | 依探索規則改用 Grep／Glob／Read，不自行建索引 |
| 在工具 shell 手動執行 planning hook 腳本時沒有輸出 | 該 shell 的 `python` 指向 Microsoft Store 別名，skill 會略過；把 `PWF_TRUSTED_PYTHON` 指向實體 Python（`C:/Users/wangh/AppData/Local/Python/bin/python.exe`）後輸出正常。實際 hook 環境不受影響 |
| .NET 11 SDK 尚未安裝 | 列為 Phase 1 的第一個項目，並在計畫中提供不變更系統的替代安裝方式 |

## Resources

- Legacy 根目錄（唯讀）：`E:/public/project/mailspring/mailspring`
- 提案文件（唯讀）：`E:/public/project/mailspring/docs`
- Mailspring-Sync 上游：<https://github.com/Foundry376/Mailspring-Sync>（釘選 `beea1dba`）
- Skill 腳本：`E:/USER/.claude/plugins/cache/planning-with-files/planning-with-files/3.29.1/skills/planning-with-files/scripts`

## Visual/Browser Findings

- docx 圖 1／圖 2 的文字化描述見上方「文件 C」。

---

*Update this file regularly during research so important evidence remains available after context changes.*

## Phase 8 搜尋效能：P08-13 之後（12-06）

- 十萬封（41,954 個討論串）、所有郵件的範圍、第一頁 100 個討論串、Release、WAL 檔案資料庫：16 個查詢的暖中位數 1.0 ～ 36.5 ms、p95 1.1 ～ 57.4 ms（改善前 p95 344 ～ 3,250 ms）；冷中位數 3.4 ～ 29.2 ms（程序啟動後第一次最大 111.7 ms）。沒有符合的查詢暖 p95 1.1 ms（改善前約 290 ms 起）。
- 一萬封：p95 0.6 ～ 14 ms（改善前 65 ～ 414 ms）。
- 涵蓋範圍改為結果之後送達：十萬封空快取時中位數 216 ～ 563 ms（高負載下兩次 2.0 ～ 2.5 秒），一萬封 27 ～ 51 ms；同一個範圍換詞沿用快取。
- 取消（開始 2 ms 後）：停止中位數 0.5 ～ 1.5 ms、最大 10.3 ms。切換範圍：十萬封第一頁中位數 9 ～ 15 ms、p95 18 ～ 34 ms（改善前 768 ～ 816／980 ～ 1,027 ms）。
- 量測時機器有其他 Subagent 的建置與測試負載（改善後開始時 CPU 39 ～ 45%，高於改善前的 15 ～ 21%），所以改善幅度是保守的。
- 留待需要時：覆蓋索引 `message (thread_id, is_visible, is_superseded, orphaned_at)` 可把一萬封的涵蓋範圍計數從約 25 ms 降到 6 ms（建立 42 ms），結構化條件仍讀資料表；需要新的移轉並量測寫入成本。
- 正確性依賴「只有本機草稿保存會把收信時間改得比識別碼晚」；日後新增這類寫入要同時擴充 `LateDrafts`。
## Phase 9 的未結項目（12-06）

- 回覆地址的比較（10.8，可註冊網域）與可疑郵件的寄件者比較（5.11 第 1 點，「不相等也不是彼此的子網域」）不同：同一組織的不同子網域在兩者的結果不同。建議統一為可註冊網域（需要改既有的可疑郵件檢查與它的測試）。
- 退訂：獨立閱讀視窗沒有「退訂」；一鍵退訂失敗時沒有「改開退訂網頁」的動作；撰寫檢視的回覆地址警示在移除那個收件者後仍然顯示；公開後綴是內建的小型清單。
- 規則：拖曳排序沒有插入位置的指示線；帳號節點的右鍵選單沒有「管理規則」；重跑只在管理視窗開著時進行。
- 聯絡人：導覽軌按鈕沒有標示目前工作區；表單中 Esc 不取消；「前往聯絡人」沒有快捷鍵；狀態列在聯絡人模式仍顯示郵件數量。
- 設定的飛出視窗開著時要求主視窗關閉，程式沒有結束（日誌停在最後一個操作，沒有開始結束的紀錄）：規則旅程中從飛出視窗開啟規則視窗後，測試不搶前景、飛出視窗不會自己收起而觸發。一般使用時飛出視窗會因主視窗失去作用中而收起；以 Alt+F4 或工作列關閉時是否重現待查。測試先明確收起飛出視窗。
- 標題列（WPF-UI）的最大化與關閉按鈕沒有輔助名稱（只有識別碼 `TitleBarMaximizeButton`、`TitleBarCloseButton`），規則與撰寫管理視窗都是；螢幕助讀程式只會唸「按鈕」。
- 規則視窗中以 UI Automation 展開下拉選單時，清單立即收起（視窗不是作用中）；規則旅程因此只用預設的動作，加上星號與封存由規則引擎的整合測試涵蓋。
## Phase 8 的截圖審查（12-06）

- 開啟已儲存的搜尋時，資料夾窗格同時標示範圍的檢視（例如統一收件匣）與那個搜尋：資料夾樹的「目前」只比較檢視的種類、帳號與資料夾，不看搜尋文字。屬於既有設計，不影響操作；若要只標示搜尋，資料夾樹需要知道目前的搜尋是否來自已儲存的搜尋。
## Phase 10 的未結項目（12-07）

- **收件者欄位的文字輸入沒有暴露給 UI Automation**：`RecipientInput` 在自動化樹中是 `ItemsControlItem`（只有同步輸入的樣式），內部的文字方塊不在樹中；螢幕助讀程式與自動化都無法輸入收件者。P10-18 因此改走「回覆寄給自己的郵件」。修正方向：讓輸入項目的自動化對等項回傳文字方塊（或把文字方塊放在 `ItemsControl` 之外），並補一個以 UI Automation 設定收件者的端對端測試。屬於 Phase 12 無障礙驗收的範圍，若 Phase 10 有空檔先修。
- **存取政策的已知限制（P10-10）**：預設排除的垃圾郵件與垃圾桶以資料夾識別碼保存，帳號加入授權時那兩個資料夾若還沒同步，之後出現的不會被排除（P10-12 的授權編輯在顯示時以 `IMailboxGrantDefaults` 重新檢查並提示）；排除上層資料夾不連帶排除子資料夾；`get_thread` 的內文含引文；架構規則抓不到以反射名稱或 `dynamic` 取得的成員。
- **提案的待確認事項（P10-11）**：（1）程式寫入、還沒經過編輯器保存的草稿直接寄出時，組裝可能讀到空的內文（推論，未實測）；提案以 `SaveWhenLoaded` 避開，既有的 `mailto:` 新信可能有同樣的問題，Phase 11 的 `mailto:` 路由要實測。（2）回覆草稿的開頭內文是把新建回覆草稿開頭的空段落換掉，建議 `DraftCreateRequest` 正式支援。（3）搬移與標籤的目的地沒有依授權的排除清單檢查（政策沒有檢查資料夾的方法；搬到排除的位置只會讓代理看不到，不是外洩）。（4）AI 建立的草稿與 `mailto:` 一樣是未修改，沒有任何修改就關閉時被刪除。
- **詢問信箱的已知限制（P10-12）**：閘道的工作階段沒有「已送出」的通知，每一輪在閘道佇列中等待時也顯示為執行中；token 上限累計每一輪回報的輸入（每一輪重送整段歷史），對話越長越快達到上限，屆時建議開始新的對話；開啟引用找不到時退到「所有郵件」的第一批，再退到獨立閱讀視窗。
- **使用者提供的本機測試模型（12-07 探測，只送固定文字）**：OpenAI 相容端點，模型清單支援（22 個）、一般與串流回應、`json_schema` 結構化輸出、工具呼叫（`finish_reason: tool_calls`）都可用，回報用量（含 `cached_tokens`）。連線資訊在存放庫外；P10-16 的真實端點煙霧測試以合成郵件執行。
- **`Rendering.PerformanceTests` 在平行建置下穩定失敗**（P10-02、P10-05、P10-13 的回報：1 MB 電子報 2.9 ～ 7 秒，門檻 200 毫秒；「很寬的內容以線性時間處理」也失敗過）；P10-04 整合時單獨重跑通過。渲染程式碼在 Phase 10 沒有修改，判斷是 CPU 競爭；Phase 10 的完整檢查（沒有 Subagent 執行時）確認。
- **閱讀助手的已知限制（P10-07）**：郵件框架是沙箱，選取的文字只能從右鍵選單帶入，所屬郵件取「有焦點的卡片」（沒有時取最後一封，可能對錯）；已有回覆草稿時「放進回覆草稿」只開啟草稿並把文字放到剪貼簿（等撰寫助手的「在游標處插入」）；焦點在助手區域時郵件命令沒有作用對象（沿用既有的作用對象設計）；`ai.assistant.toggle` 沒有預設快捷鍵。
- **MCP 的部署與已知限制（P10-15）**：Infrastructure 參考 ASP.NET Core 共用框架，框架相依時需要 ASP.NET Core 11 執行階段（Phase 12 的封裝要自足式或一併安裝）；複製權杖會留在 Windows 剪貼簿歷程；MailDesk 沒有執行而另一個本機程式佔用同一連接埠時，標準輸入輸出模式會把權杖送給它（只限同一台電腦）；連不上時約 2 秒才回報；「助手的信箱存取」分頁不即時反映助手工作區對話框中的修改。
- **以帳號識別碼保存的 AI 設定（P10-14）**：智慧整理的逐帳號設定與信箱存取授權都以帳號識別碼保存；郵件資料庫重建而設定檔保留時，新帳號可能沿用舊識別碼的設定。Phase 11 的備份還原與帳號移除要一併清理或重新對應。
- **J06 端對端旅程的發現（P10-16，12-07）**：（1）「將送出的內容」的端點原本只顯示主機加路徑（`127.0.0.1/v1/chat/completions`），同一台電腦上不同連接埠或 scheme 的端點分不出來 → 預覽改顯示來源加路徑（閱讀助手、自然語言搜尋、詢問信箱、每日簡報），同意畫面與設定清單仍顯示主機。（2）閱讀助手面板的 `MailDesk.AiAssistant.PreviewContent`（Border）與 `MailDesk.AiAssistant.Result`（StackPanel）是版面元素，沒有自動化對等項，識別碼不在 UI Automation 樹中；內部的文字與控制項各自可見，測試改以唯讀文字方塊的名稱與狀態列定位。屬於 Phase 12 無障礙驗收。（3）清單已有選取時，UI Automation 的 `SelectionItem.Select()` 把列加入選取（形成多選），切換討論串要用叫用。
- **給使用者在場時的截圖審查（助手畫面）**：12-07 使用者在場時處理完畢，見下方「使用者在場的實測」。
- **撰寫助手的端對端旅程（P10-16，12-07）**：撰寫工具列的「AI」按鈕原本沒有自動化識別碼與可讀的名稱（內容是圖示加文字的面板）→ 補上 `MailDesk.Compose.Ai` 與名稱。撰寫助手面板的高度與回覆的競態：12-07 使用者在場時處理完畢，見下方「使用者在場的實測」。
- **文件的待整理事項（Phase 10 文件同步時提出）**：`docs/TESTING.md` 的「測試專案」表在 Phase 6 之後沒有更新各專案的內容（搜尋、規則、AI 等都沒寫進去），留到之後的文件整理一次補齊。`docs/PROVIDER_MATRIX.md` 只記錄郵件供應者，AI 端點的驗證狀態寫在功能矩陣 F27 與 AI 紅隊驗證紀錄。
- **撰寫助手的既有小問題（草稿範圍的自訂動作接線時發現，未修改）**：內建改寫的「重新產生」使用面板目前選的改寫方式，不是建議當初的方式（與說明不一致）；範本選單的名稱沒有跳脫底線（會被當成快速鍵）；撰寫面板沒有模型的選擇；自訂動作的準備不檢查文字長度（太長時由閘道以它的失敗原因說明）。
## 使用者在場的實測（12-07 午後）

- **截圖審查（Phase 7 ～ 10，`artifacts/e2e/screenshots/` 中 12-07 09:xx 完整檢查拍的 18 張；`*.failure.png` 是 12-06 除錯時留下的舊檔，不審查）**：
  - 撰寫（獨立視窗、內嵌、範本、寄件身分管理）、延後寄送、倒數、待寄匣的「不確定是否已寄出」與重新寄送確認、規則視窗：版面與文案正常。
  - 小問題（不阻擋）：延後寄送的「時間」欄背景與框線和「日期」選擇器不同；規則視窗右側編輯區捲動後，最上方的「符合以下全部條件」下拉被切掉一半（沒有遮罩或分隔），上方留一塊空白；寄件身分清單的長位址被截斷（合成資料的位址特別長）。
  - 使用者決定（12-07）：
    1. 「將送出的內容」的等寬文字被左右對齊（每行的字距不同）→ 修正。根源：WPF 的文字框沒有設定 `TextAlignment` 時依 `HorizontalContentAlignment` 決定對齊，WPF-UI 的樣式把它設為 Stretch（等於左右對齊），屬性本身仍讀到 Left。入口字典以 WPF-UI 的具名樣式 `DefaultTextBoxStyle` 為基礎明確靠左（`BasedOn="{StaticResource {x:Type TextBox}}"` 在樣式字典中解析不到 WPF-UI 的樣式，會失去內距等外觀）。影響所有一般文字框（`a1e80c9`）。
    2. 摘要剛完成時閱讀區卡片標「AI 摘要（先前的結果）」→ 修正：面板在這次閱讀這個討論串時剛完成的摘要只稱「AI 摘要」，換過討論串後回來才標「先前的結果」。
    3. 矮視窗中撰寫助手面板只剩約 220 像素 → 內嵌撰寫區的撰寫助手開啟時，撰寫區放大到分隔線允許的最大高度（上方討論串只留 120 像素），關閉時恢復。
    三項都在 `a1e80c9` 修正，重拍的截圖確認（預覽靠左且保留內距、卡片標「AI 摘要」、助手面板約 780 像素高）。
- **明確執行的前景測試（12-07 10:01 ～ 10:10，使用者讓出前景）**：WebView 的按鍵測試通過；E2E 明確執行的 11 個中 7 個通過（ShellKeyboard 3、OperationKeyboard、OperationMouse、J02 草稿卡片、資料夾管理的清空垃圾桶與角色），J03 的鍵盤搜尋因視窗無法取得前景而略過（未驗證），失敗 3 個：
  - 資料夾管理：帳號節點的右鍵選單多了 Phase 7、8 加入的「管理寄件身分」與「中文顯示」→ 測試預期更新（`a1e80c9`）。
  - C03：內文 Shift+Tab 回到工具列右端的「AI」（Phase 10 加入）→ 測試預期更新（`a1e80c9`）。
  - J01 草稿卡片的鍵盤路徑：F6 進入閱讀區後 Down 與 Tab 都沒有作用，焦點停在第一張卡片的標頭。使用者以同樣的按鍵手動操作完全正常，判斷是測試在 F6 之後太快送出按鍵（瀏覽器的鍵盤焦點還沒就緒）。
  - 三個失敗的與 J03 的鍵盤搜尋都還沒在前景重跑確認；下次使用者讓出前景時以 `--explicit only` 重跑（J01 先改為在 F6 之後等焦點穩定再送 Down）。
- **手動實測（12-07，使用者以合成資料的隔離設定檔操作）**：撰寫的主旨、內文、收件者以注音與倉頡輸入正常；Excel 貼上正常；在閱讀區載入中立刻按回覆，每次都開啟撰寫區（Phase 10 疑似的競態不是產品問題）；J01 的鍵盤路徑正常。
  - **頂端搜尋欄無法用滑鼠點選**：WPF-UI 的標題列在視窗程序層級回答標題列範圍內的點擊測試（比 WPF 的訊息攔截更早；`HwndSource.AddHook` 不論在 SourceInitialized、覆寫的 OnSourceInitialized 之前或第一次繪製之後加入都收不到），疊在上面的搜尋欄與需要處理的數量一律是可拖曳的標題列，`WindowChrome.IsHitTestVisibleInChrome` 沒有作用；放進 `TitleBar.CenterContent` 雖然可以點，但整條標題列也變成不能拖曳。修正：第一次繪製之後以 `SetWindowSubclass` 再加一層子類別，只在兩個控制項的範圍內回答一般區域（`7f924f2`）。端對端測試以 `WM_NCHITTEST` 詢問視窗（不需要前景）。使用者以滑鼠與注音、倉頡確認。以前的端對端測試都以 UI Automation 設值或叫用，不會真的點擊，抓不到這類問題；其他以 WPF-UI 標題列加上自訂內容的視窗要注意同樣的情況。

## Phase 11 的未結項目（12-07）

- **P11-04 留給使用者在場時**：`DefaultMailProgramSystemTests`（明確執行，寫入真正的註冊、開啟系統的預設應用程式設定、再移除；這台電腦已有 MailDesk 註冊時略過）。預設程式的偵測只讀 `UserChoice\ProgId`，較新版本的 Windows 可能另有 `UserChoiceLatest`，未驗證。
- **P11-04 的端對端缺口**：「尚無帳號時以 `--compose` 啟動，先開帳號精靈、新增帳號後再開新信」沒有端對端（精靈已開著時，既有的帳號新增工具無法沿用）；路由的單元測試涵蓋佇列。
- **沒有 Desktop 的測試專案**：需要桌面程式組件的測試（登錄、WinRT 通知）暫放在 `tests/MailDesk.WebView.Tests/Integration`（它參考桌面程式）；之後可以建立 `MailDesk.Desktop.Tests` 再搬過去。
- **端對端的登錄根位置**：`MAILDESK_TEST_REGISTRY_ROOT` 只接受 `Software\MailDesk.Tests\` 之下的位置，其他值忽略。
- **重新啟動與系統匣**：`ApplicationRestart` 目前以關閉主視窗結束；P11-03 改為共用的結束流程（已寫入任務說明）。
- **P11-15 的驅動方式（12-07 22:4x 調查）**：郵件檔以啟動參數開啟（`MailDesk.exe --profile <設定檔> <檔案.eml>`），視窗的 `messageFile.import` 匯入到本機封存（不開檔案對話框）；上傳的命令是 `mail.uploadToAccount`（郵件卡片選單與 `MailDesk.CommandBar.More` 選單，或命令選擇區 `app.commandPalette` 加 `MailDesk.CommandPalette.Filter`），目的地視窗 `MailDesk.UploadDestination`（`.Folders`、`.Upload`）。重新上傳到同一個目的地會先警告；「重試不重複」以結束程式後把上傳列改回附加中、重新啟動來模擬（重新啟動時改為結果不明，先以 Message-ID 核對才附加）。伺服器的獨立核對用 `MailDesk.SyncCli --profile <設定檔> verify <帳號>`（唯讀比對每個資料夾）。啟動時通知的應用程式識別在第一次顯示通知時才寫入真正的登錄（`HKCU\Software\Classes\AppUserModelId\…`）：實帳執行設 `MAILDESK_TEST_REGISTRY_ROOT`，寄給自己的通知部分留到使用者在場。- **命令選擇區的清單項目沒有可讀的自動化名稱**（12-07 P11-15 走查）：`CommandPaletteItem { CommandId = … }` 是資料物件的型別文字；修法同上傳目的地清單（`ItemContainerStyle` 設定名稱為標題）。也沒有不用鍵盤執行的方式（只有 Enter 與按兩下）。屬於 Phase 12 無障礙驗收。
- **實帳執行會顯示真實的新郵件通知**：以驗證設定檔執行時先在 `notifications` 區段關閉通知，除非這次就是要驗證通知（使用者在場）。
- **P11-12 留下的事項**：`compose.DefaultIdentity` 以寄件身分為鍵，移除帳號後指向不存在的身分（建議撰寫偏好加一個清理者）；重建索引期間搜尋沒有顯示「索引更新中」、結果只含已重寫的郵件（Phase 12 可改為先標舊再逐批補上）；「移除正開著檢視、撰寫或獨立閱讀視窗的帳號」沒有驗證（P11-13 的端對端情境）。
- **`StandaloneReaderPolicyTests` 的偶發**（12-08）：「郵件框架零請求」偶爾收到閱讀頁自己網域的 `favicon.ico`（被拒絕 403），單獨重跑通過；斷言針對郵件框架，頂層頁面的 favicon 不是郵件的請求。若完整檢查再出現，改為只排除自己網域的 `favicon.ico`。
- **建構時擷取同步內容的單一實例**（12-08）：`ToastService`、`ConfirmationService` 等在建構時記下 `SynchronizationContext.Current`；被主機服務在 `host.Start()` 時提前建立就會在執行緒集區上改動介面。新的主機服務不能取用介面服務；需要綁定命令時在 `Program` 接上外殼之後做。

## Phase 12 的稽核筆記（12-08）

- **功能矩陣的過時或未結列**（P12-08 稽核時處理）：F08 寫「真實 Gmail 的寄送待環境驗證」，但 M12 與 P10-18 已以真實 Gmail 寄給自己驗證（12-07）→ 改為已驗證；F24 的「檔案拖放不在 Phase 11」：規格第 13 章沒有把檔案拖放到主視窗列為需求，撰寫視窗的附件拖放屬於 F12（規格 7.6）→ 稽核時判斷並寫明；F43 待 P12-04、P12-07 的結果。其餘「待」都是待使用者在場或待環境（Microsoft、Anthropic 真實端點、真實輸入法、混合 DPI、系統列印對話框、真正的系統通知與預設郵件程式）。
- **U01 的來源**：重寫建議書第 1 節「完整 Windows 基線至少建立 12 組場景：三種閱讀版面、長 HTML 郵件串、多選／右鍵、新信編輯、回覆／轉寄、搜尋、草稿／排程、帳號錯誤、設定、深色與 DPI 變體」，每組記錄 fixture、視窗尺寸、縮放、主題、焦點、前置操作與預期結果；原意是對照 Mailspring 1.26.2 的 Windows 畫面。本專案不執行 Legacy（唯讀原始碼），截圖審查屬於在場清單 → 以既有截圖組與端對端旅程對應 12 組場景，審查待使用者在場。
- **Velopack 的程式庫記錄**：每次啟動都寫入 `%LOCALAPPDATA%\velopack\velopack.log`（只有初始化訊息），不受 `--profile` 隔離；P12-05 評估。
- **環境**：.NET SDK 11.0.100、Node 24.22.1、npm 11.19.1、WebView2 Runtime 158.0.4370.61、Docker 29.10.1、Windows 11 Pro 26300、i7-11800H、64 GB、單一螢幕 3456×2160 175%。產品版本目前 `0.1.0`（`Directory.Build.props`）。
## Phase 13 設計調查（12-08 19:2x）

- 現況（P09-06）：`contact`（顯示名稱、位址 JSON、電話 JSON、公司、職稱、備註）與 `contact_hidden`（移轉 `0014`）；`StorageContactBook` 實作 `IContactBook` 與 `IRecipientContactSource`（自動完成合併手動聯絡人與隱藏位址）；vCard 匯入只取 `FN`、`N`、`EMAIL`、`TEL`、`ORG`、`TITLE`、`NOTE`，匯出 3.0；D45「一個位址只屬於一個手動聯絡人」。手動聯絡人沒有通訊錄、沒有原文保存。
- 邀請（P09-07）：`invite_response`（移轉 `0015`）、`CalendarInviteParser`（Ical.Net 5.2.4，間接相依 NodaTime）；規格 10.7 第 6 點明列不支援行事曆顯示、衝突、`COUNTER`、委派。
- Legacy 的技術債對策清單在 `research/legacy-07-calendar-contacts.md` 7b（D1 ～ D14）與 7d（最容易出錯的地方）；P13-01 的 AC 要逐項對應。- `scripts/Test-PortableUpdate.ps1` 第 33 行把驗證用的移轉寫死為 `0023_portable_update_check.sql`：Phase 13 新增真正的 `0023` 之後要改成取下一個編號（整合 0023 時由 Main 修）。
- TLS：測試以 `ProtocolTesting/Tls`（`TestCertificates.CreateSelfSigned`、`TlsRelay`）＋產品的「審查後以指紋信任」；DAV 的測試伺服器可以用 `TlsRelay` 包在容器的 http 埠前面，產品沿用帳號已信任的指紋，不另開忽略憑證的選項。
- OAuth：`OAuthProviderDescriptor` 有 `scopes` 與 `mailScopes`；通訊錄與行事曆的授權範圍要以漸進同意另外取得（需要瀏覽器登入，屬於在場項目）。
- 供應者：`MailProviderDescriptor`（id、驗證方式、OAuth 供應者、應用程式密碼、IMAP／SMTP 預設、網域）沒有 DAV 的端點。- **Ical.Net 5.2.4 的實測（12-08 19:3x，暫存目錄的小程式）**：解析再序列化保留所有 `X-` 屬性、未知參數、`VALARM` 中的 `X-` 與 `VTIMEZONE`，但屬性順序改為字母順序、重新折行；展開正確處理 `EXDATE` 與 `RECURRENCE-ID` 的例外；Windows 時區名稱（`Taipei Standard Time`）可以解析；**檔內自訂的時區名稱（`Customized Time Zone`）在展開時擲出 `ArgumentException`**（不使用檔內的 `VTIMEZONE`）；**`RANGE=THISANDFUTURE` 被當成單次例外**（之後的發生不受影響）；`FREQ=SECONDLY` 自 1970 起、從 2026 的視窗開始展開時**卡住**（從 `DTSTART` 逐一走到視窗，`MaxUnmatchedIncrementsLimit` 擋不住，因為每一次都符合）；永遠不符合的規則在設定 `EvaluationOptions.MaxUnmatchedIncrementsLimit` 後擲出 `EvaluationLimitExceededException`，沒設定時卡住。`TimeZoneResolvers.TimeZoneResolver` 是可以設定的全域 `Func<string, DateTimeZone>`。
  → 展開不能直接交給 Ical.Net：自己的時區層先把每個 `TZID` 解析成確定的時區（自訂的以檔內 `VTIMEZONE` 建立並以合成的識別碼登錄），高頻與距離過遠的規則在呼叫前以估計的增量次數擋下，`THISANDFUTURE` 自己處理；寫回可以用 Ical.Net 的物件模型編輯再序列化（語意保留，順序會變）。
- **Radicale 3.9.3（`tomsquest/docker-radicale@sha256:e94e2fb7…`）的實測**：`/.well-known/carddav` 301 到 `/`、`current-user-principal`、一個帳號多個通訊錄與行事曆（擴充 MKCOL）、`sync-collection` 初次與增量（刪除以 404 回報）、無效的同步權杖回 403 加 `valid-sync-token`、`If-None-Match: *` 與錯誤的 `If-Match` 回 412、`getctag`、`calendar-query` 的時間範圍、`calendar-multiget`、未知的 vCard 屬性原樣保留。可以當 CardDAV 與 CalDAV 的整合測試伺服器（以 `TlsRelay` 提供 TLS）。- **P13-01 的 AC 對照（Legacy 報告 07 的 7b 與 7d → 對策）**：D1 → 規格 17.3、17.6 第 5 點；D2 → 17.3 第 1 點；D3 → 17.3 第 2 點；D4 → 16.2 第 3 點、17.2 第 3 點；D5（重複規則編輯覆寫）→ Phase 14 的 P14-02、P14-03（Phase 13 唯讀，17.14）；D6（不寄邀請）→ Phase 14 的 P14-07；D7（時區清單）→ 17.4 的完整時區資料庫（選擇器在 Phase 14 的編輯器）；D8 死碼 → 不移植；D9 → 16.1 第 6 點；D10 → 16.1 第 1 點；D11（同步阻塞的對話框）→ 沿用 WPF 的非同步確認；D12 → 16.12 第 2 點；D13（以主旨找新版本）→ R1 的 10.7 第 4 點已以 `UID` 與主辦人比對；D14 → 不做。7d：時區 → 17.4；日光節約與全天 → 17.5；例外的 `RECURRENCE-ID` → 17.3 第 2 點、17.5 第 2 點、17.8 第 4 點；序號與時間戳記 → Phase 13 只寫來賓的回覆狀態（不遞增序號），主辦人的修訂在 Phase 14；回覆的寄送對象 → 10.7 第 3 點不變、17.8 第 6 點；單次發生 → 17.8 第 4 點、D53；選錯副本 → 17.8 第 2 點、D53；供應者差異 → 能力描述；惡意輸入 → 17.6 第 4 點、D54；vCard 往返 → 16.4 第 2 點。CardDAV 計畫：多通訊錄 → 16.2；通訊錄的中繼資料 → 16.2 第 1 點；vCard 解析錯誤 → 16.4 第 4 點。
### P13-07 實作時查到的 Ical.Net 5.2.4 行為（12-09）

- 以帶時區的值評估：`FREQ=HOURLY` 在日光節約時間結束那天一直傳回 01:00，快速前進的迴圈不結束；`DAILY;BYHOUR=1,9` 在日光節約時間開始那天產生 00:00 而不是 01:00。→ 展開改為以牆上時間評估、再以時區層換成時刻；原本的工作複本（合成時區識別碼、全域時區解析）移除。
- `WEEKLY;INTERVAL=613566757` 在快速前進時不返回（週的天數以 32 位元計算，乘 7 溢位往回走）→ 展開的驅動程式自己限制間隔與工作量。
- `PeriodList.Add` 每加一個值都和同一行的值比對是否重複：同一行 8,000 個 `EXDATE`／`RDATE` 約 2 秒，接近 1 MB 時數分鐘；`VTIMEZONE` 觀測的 `RDATE` 一樣。→ 展開先把多值的行拆成單值的行；解析器（資源與邀請）的同樣處理交給 P13-06a。

### 完整檢查在鎖定的工作階段中（12-09）

- `LogonUI` 在執行（工作階段鎖定）時：背景程序被降速（1 MB 的電子報從 200 毫秒變成約 4 秒）、`PrintWindow` 與螢幕擷取拿到全黑或空白、部分端對端的帳號精靈與彈出層無法完成。解鎖後同一批測試全數通過。完整檢查要在解鎖、空閒的電腦上執行；鎖定時的失敗以解鎖後重跑確認。