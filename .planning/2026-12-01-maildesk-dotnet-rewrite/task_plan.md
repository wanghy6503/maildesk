# Task Plan: MailDesk — 以 .NET 重寫 Mailspring 的現代化 AI 郵件用戶端

本檔是任務的持久路線圖。任何 Phase 都必須先取得使用者授權才能開始；每完成一個 Phase 就暫停等待下一次授權。

## Goal

以 .NET 重新設計並重寫 Legacy Mailspring，交付功能完整、整合 AI、具高度現代化 UI/UX 的 Windows 桌面郵件用戶端 MailDesk；保留 Legacy 中有價值的行為，不複製它的技術債與不必要功能。

## Next Step

**Phase 6 已完成（12-05 19:30），暫停等待使用者指令。** 下一個是 Phase 7（撰寫與草稿），開始前要取得使用者授權；開始時先讀 `handoffs/phase-06-mail-operations.md` 的「後續工作」與「風險與未驗證項目」（閱讀區的逐封命令與卡片按鈕、附件另存的間歇失敗記錄適合在 Phase 7 一起處理）。使用者對 Phase 6 的自主測試與整合提交授權只限 Phase 6，Phase 7 起需要前景或模擬輸入的測試恢復先告知。
Gmail 驗證用的設定檔（含登入權杖與真實郵件）保留在存放庫外的 `%LOCALAPPDATA%\MailDesk.Verification\gmail\profile`，驅動腳本在同一資料夾；絕不複製進存放庫或 Planning Files。

## Current Phase

Phase 6：郵件操作、離線日誌與復原——完成（2026-12-04 18:39 ～ 12-05 19:30）。Phase 7（撰寫與草稿）尚未開始，等待使用者授權。

## 計畫讀法

- **Checklist 項目格式：** `P<Phase 兩位數>-<項次>`，括號內依序為執行者、建議 Effort、依賴項目。
- **執行者：** `Main` 表示由主代理親自完成（架構、跨模組決策、整合、驗收）；`Sub·Wn` 表示委派給全新的一次性 Subagent，同一個 Wave（`Wn`）內的項目平行執行，同時最多 4 個。
- **Effort：** `max` 用於定義架構或攸關資料正確性的設計；`xhigh` 用於邊界情況多的複雜實作；`high` 用於一般功能實作；`medium` 用於直接的實作或需要判斷的文件；`low` 用於機械性工作。
- **AC：** 驗收條件，全部要以實際執行的指令、測試或截圖證明。
- **情境編號：** `M01`–`M21`、`O01`–`O07`、`A01`–`A08`、`U01`–`U06` 指重寫建議書第 7.2 節的高風險情境；`J01`–`J08` 指 UI/UX 建議書第 6 節的使用者旅程；`F01`–`F30` 與後續編號見 `docs/FEATURE_MATRIX.md`。
- **Legacy 依據：** 各項目提到的 Legacy 行為，細節與證據在 `research/legacy-01` ～ `legacy-07`。

## 里程碑與 Phase 總覽

| 里程碑 | Phase | 名稱 | 前置 Phase |
|--------|-------|------|------------|
| M1 核心郵件 | 1 | 基礎建設與技術風險驗證 | — |
| M1 | 2 | 設計系統與應用程式外殼 | 1 |
| M1 | 3 | 領域模型與本機儲存 | 1（介面契約來自 2） |
| M1 | 4 | 帳號連線與同步引擎 | 3 |
| M1 | 5 | 郵件工作區：瀏覽與閱讀 | 2、4 |
| M1 | 6 | 郵件操作、離線日誌與復原 | 5 |
| M1 | 7 | 撰寫與草稿 | 6 |
| M1 | 8 | 寄送與待寄匣 | 7 |
| R1 完整版 | 9 | 搜尋 | 6 |
| R1 | 10 | 規則、稍後處理、提醒與聯絡人 | 8、9 |
| R1 | 11 | AI 核心與助手 | 8 |
| R1 | 12 | AI 進階：智慧信箱與 MCP | 9、11 |
| R1 | 13 | OpenCC 台灣繁體顯示 | 9 |
| R1 | 14 | Windows 整合與多視窗 | 8 |
| R1 | 15 | 設定中心、診斷與備份還原 | 10–14 |
| R1 | 16 | R1 驗收：效能、無障礙、封裝與發行 | 1–15 |
| 擴充 | 17 | 聯絡人同步 | 16 |
| 擴充 | 18 | 行事曆檢視與同步 | 16（探索與同步沿用 17 的元件） |
| 擴充 | 19 | 行事曆編輯 | 18 |

Phase 依編號順序執行。Phase 9 之後的順序可依使用者的優先需求調整，調整時更新本表與相依說明。Phase 1 ～ 8 完成即達成 M1（可日常收寄信），Phase 16 完成即達成 R1。

## 執行規範

### 每個 Phase 的固定流程

1. 取得使用者授權後，記錄開始時間，把該 Phase 設為 `in_progress`，重新 attest 計畫。
2. 重讀本檔、`findings.md` 與上一個 Phase 的 Handoff。
3. Main 完成該 Phase 的設計定稿與跨模組契約；新增或異動的架構決策建立 ADR。
4. 依 Wave 委派 Subagent。每個任務的說明都包含：目標、獨佔的目錄範圍、要讀的 research 報告與文件、AC、建議 Effort、禁止事項。
5. Main 整合：全方案建置、格式檢查、依風險選定範圍的測試、端對端測試與截圖審查。
6. 逐條核對 AC 與 Phase 驗收，把執行的指令與結果記錄在 `progress.md`。
7. 更新 `docs/SPEC.md`、`docs/FEATURE_MATRIX.md`、相關 ADR 與 `CHANGELOG.md`。
8. 建立 `handoffs/phase-<NN>-<slug>.md`（完成內容、設計原因、驗證結果、風險、後續工作），在本檔註記後才把 Phase 設為 `complete`，記錄完成時間與耗時，重新 attest。
9. 提交 Git commit，然後暫停等待使用者指令。

### 平行工作協定

- 同一個 Wave 的任務各自擁有不重疊的目錄；跨專案的介面契約由 Main 在 Wave 開始前定義。
- 共用檔案（方案檔、集中套件版本檔、相依注入註冊、共用資源字典、語系資源）由 Main 維護；Subagent 需要變更時在回報中提出，由 Main 整合。
- 每個 Subagent 使用自己的建置輸出目錄，避免同時建置互相鎖檔；目錄重疊風險高的任務改用獨立的 git worktree。
- Subagent 不修改 Planning Files，只回報結果；`task_plan.md` 由 Main 單一維護。
- 程式碼與設定檔的註解不引用任何文件、路徑、編號或識別資訊；設計意圖與限制直接寫在註解裡。

### 完成定義（每個項目都適用）

- 程式碼與對應的測試都已完成，沒有以待辦註記掩蓋的未完成行為。
- 建置零警告（警告視為錯誤）、格式檢查通過。
- AC 逐條有實際證據；需要真實帳號或外部服務而無法驗證的部分，明確標示為待環境驗證，不以模擬結果代替。
- 相關文件已更新。

### 驗證指令

- 統一入口：`pwsh scripts/check.ps1 -Check <範圍>`，範圍包含 `Build`、`Format`、`Test`、`Web`、`Integration`、`E2E`、`Perf`（指令稿在 Phase 1 建立）。
- 平時只跑與修改直接相關的測試；修改共用核心、儲存 schema、安全邊界或 Phase 驗收時才跑完整範圍。
- 端對端測試與截圖會在互動式桌面開啟視窗，一律使用隔離的設定檔目錄。

### Git 與文件

- Phase 1 開始時建立 `feat/maildesk-rewrite` 分支，之後每個 Phase 的 commit 都落在這個分支；不開 PR，`main` 的合併時機由使用者決定。
- `../mailspring` 與 `../docs` 永遠唯讀；`../docs` 內的 OAuth 用戶端設定檔屬於機密，不得複製進存放庫、Planning Files 或日誌。
- 文件一律使用台灣繁體中文，專案內的引用使用相對路徑。

## Phases

### Phase 1: 基礎建設與技術風險驗證

- **里程碑：** M1　**前置：** 無
- **目標：** 建立可重現的建置、測試與驗證基礎，並以實測確認 UI 堆疊、WebView2、MailKit 5、SQLite 中文搜尋與編輯器輸入法這幾個高風險假設。
- **時間：** 開始 2026-12-01 09:58｜完成 2026-12-01 15:31｜耗時 5 小時 33 分鐘（含 12:49 ～ 15:23 的閒置）
- **Handoff：** `handoffs/phase-01-foundation.md`

- [x] **P01-01 工具鏈就緒**（Main｜`low`｜依賴：—）
  - 內容：安裝並釘選 .NET 11 SDK；確認 Docker、Node、Visual Studio 建置工具可用；建立 `feat/maildesk-rewrite` 分支；把 ADR-0001 ～ 0011 依使用者回饋改為已採納或修訂。
  - AC：在存放庫根目錄執行 `dotnet --version` 得到 11.0.x；`docs/DEVELOPMENT.md` 列出所有前置需求與實測版本。
- [x] **P01-02 存放庫與方案骨架**（Main｜`medium`｜依賴：P01-01）
  - 內容：`.gitignore`（含工具索引與 Planning 執行期狀態檔）、`.gitattributes`、`.editorconfig`、`global.json`、`Directory.Build.props`（可為 Null 參考型別、分析規則、警告視為錯誤）、集中套件版本與 lock file、方案檔、五個產品專案與測試／工具專案骨架、`LICENSE`、`README.md`、`CHANGELOG.md`、`THIRD_PARTY_NOTICES` 骨架。
  - AC：`dotnet build` 零警告零錯誤；`dotnet format --verify-no-changes` 通過；所有套件釘選確切版本且 lock file 已產生。
- [x] **P01-03 品質關卡指令稿**（Sub·W1｜`medium`｜依賴：P01-02）
  - 內容：`scripts/check.ps1`，以參數選擇 Build、Format、Test、Web、Integration、E2E、Perf，輸出摘要並以結束碼表示成敗。
  - AC：在乾淨的工作目錄一次跑完 Build、Format、Test；刻意加入警告、格式錯誤、失敗測試各一次，指令稿都回報失敗。
- [x] **P01-04 架構守門測試**（Sub·W1｜`medium`｜依賴：P01-02）
  - 內容：以測試檢查各組件的實際參考符合 ADR-0004 的相依表。
  - AC：暫時讓 Core 參考 Infrastructure 時測試失敗，還原後通過。
- [x] **P01-05 協定測試基礎設施**（Sub·W1｜`xhigh`｜依賴：P01-02）
  - 內容：以容器啟動真實 IMAP 測試伺服器（具備 CONDSTORE、QRESYNC、IDLE、MOVE、UIDPLUS、SPECIAL-USE）與測試帳號；可在指定協定節點切斷或延遲的 TCP 代理；可編寫行為的行程內 SMTP 伺服器；協定對話重播工具；信箱灌資料的輔助函式。
  - AC：範例整合測試經代理完成登入、附加、抓取；代理可在指定指令後切斷連線；SMTP 伺服器可模擬接受、拒收、資料傳送後斷線；`check.ps1 -Check Integration` 通過。
- [x] **P01-06 UI 自動化與截圖基礎設施**（Sub·W1｜`high`｜依賴：P01-02）
  - 內容：端對端測試專案，以 UI Automation 啟動應用程式（隔離設定檔）、尋找視窗與元素、擷取截圖、關閉；提供以啟動參數切換主題的輔助。
  - AC：煙霧測試通過並產出可檢視的 PNG 截圖。
- [x] **P01-07 驗證：UI 堆疊**（Main｜`xhigh`｜依賴：P01-02）
  - 內容：依 ADR-0003 的驗證清單實作最小外殼：Mica 視窗、標題列內嵌搜尋框、導覽、`WebView2CompositionControl`、原生彈出層覆蓋網頁內容、焦點移動、175% 縮放、主題切換、冷啟動量測。
  - AC：驗證清單逐項附截圖或量測數據；ADR-0003 更新為已採納，或改用退路方案並記錄原因。
- [x] **P01-08 驗證：MailKit 5 行為**（Sub·W2｜`xhigh`｜依賴：P01-05）
  - 內容：對測試伺服器驗證 capability 集合、QRESYNC 開啟與 VANISHED 收集、IDLE 與中斷、MOVE、指定 UID 清除、依結構按部分下載、附加並取得 UID、取消語意、寄送結果物件；產出給實作者閱讀的 `docs/notes/mailkit5-usage.md`。
  - AC：每項行為都有通過的整合測試或已記錄的限制；筆記涵蓋與 4.x 的差異。
- [x] **P01-09 驗證：SQLite 與中文全文搜尋**（Sub·W2｜`high`｜依賴：P01-02）
  - 內容：確認內附 SQLite 版本與 FTS5 trigram；量測三字以上中文查詢與一到二字補查在一萬與十萬筆合成資料下的時間；量測 WAL 單一寫入者的吞吐量。
  - AC：量測數據記錄在案；短詞補查策略有明確結論並回寫 ADR-0005。
- [x] **P01-10 驗證：閱讀沙箱與編輯器**（Sub·W2｜`xhigh`｜依賴：P01-02）
  - 內容：建立網頁資產的建置流程（TypeScript、型別檢查、靜態檢查、單元測試、lock file）；閱讀頁原型（沙箱 iframe、內容安全政策、請求層攔截）；編輯器原型（Tiptap、橋接往返、以開發者工具協定模擬注音組字、貼上 HTML）。
  - AC：攻擊樣本（指令碼、表單送出、遠端圖片、meta refresh、CSS 外部資源）全部被阻擋且有請求紀錄為證；組字模擬不吃字不重複；橋接往返測試通過；ADR-0007 更新狀態。
- [x] **P01-11 可執行外殼與主機**（Main｜`high`｜依賴：P01-07）
  - 內容：通用主機、日誌（輪替、遮罩）、設定檔目錄與 `--profile` 參數、單一執行個體與啟動參數轉送、未處理例外的處理、空白的主題化主視窗。
  - AC：以隔離設定檔啟動成功；第二次啟動會喚起既有視窗；日誌不含敏感資料；端對端煙霧測試通過。
- [x] **P01-12 文件骨架與決策定案**（Main｜`medium`｜依賴：P01-07 ～ P01-10）
  - 內容：`docs/SPEC.md` 大綱、`docs/ARCHITECTURE.md`、`docs/TESTING.md`（含情境與測試名稱對照表骨架）、`docs/GLOSSARY.md`；依驗證結果更新所有 ADR 的狀態，決策有變就新增 ADR。
  - AC：ADR-0001 ～ 0011 都有最終狀態；文件內的專案內連結皆為相對路徑且有效。
- [x] **P01-13 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行完整檢查、self-contained 發行煙霧測試；撰寫 Handoff；更新 CHANGELOG 與 Planning Files；提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [x] `pwsh scripts/check.ps1 -Check Build,Format,Test,Web,Integration,E2E` 全部通過，輸出記錄在 `progress.md`。
- [x] ADR-0003、0005、0006、0007 的驗證項目都有證據，狀態已定案。
- [x] self-contained 發行物可在開發機啟動並顯示主視窗。
- **Status:** complete

### Phase 2: 設計系統與應用程式外殼

- **里程碑：** M1　**前置：** Phase 1
- **目標：** 定出視覺語言與互動骨架，並以範例資料驗證：外殼看起來現代、一致，鍵盤與滑鼠操作符合單一的選取與命令模型。這是使用者檢視外觀方向的第一個檢查點。
- **時間：** 開始 2026-12-01 16:25｜完成 2026-12-03 08:15｜耗時約 40 小時（含三次工作階段中斷與夜間閒置）
- **Handoff：** `handoffs/phase-02-design-system-shell.md`

- [x] **P02-01 設計語言與互動模型定稿**（Main｜`max`｜依賴：—）
  - 內容：`docs/design/DESIGN_SYSTEM.md`：語意色彩（淺色、深色、高對比）與對比計算、字型階層、間距、圓角、動態、圖示、密度、各元件的狀態規格、版面斷點與窗格尺寸；新增 ADR 定義工作區互動模型（選取即目前項目、多選切換為批次面板、焦點區域、命令作用域、Esc 優先序）。
  - AC：兩種主題的文字對比至少 4.5:1、必要非文字元素至少 3:1（附計算表）；互動模型逐一對照 J01 ～ J08 沒有矛盾。
  - 產出：`docs/design/DESIGN_SYSTEM.md`、ADR-0013、`docs/SPEC.md` 第 2 章、`src/MailDesk.DesignSystem/Tokens/tokens.json`（tokens 的唯一來源，含 290 組對比配對）。
- [x] **P02-02 Tokens 與主題服務**（Sub·W1｜`high`｜依賴：P02-01）
  - 內容：固定順序的資源字典、主題服務（跟隨系統、淺色、深色、高對比、系統強調色）、密度與字級服務；由 `tokens.json` 產生 XAML 資源與網頁用的 CSS 變數；對 WPF-UI 調色盤的橋接字典。與 P02-05 由同一個 Subagent 執行。
  - AC：執行期切換主題、密度、字級後 Gallery 全部頁面即時更新；產生的 XAML、CSS 與來源一致有測試保證；`contrast.pairs` 的每一組配對與系統強調色的調整結果都有測試驗證。
- [x] **P02-03 基礎控制項樣式**（Sub·W2｜`high`｜依賴：P02-02）
  - 內容：按鈕家族、文字輸入、下拉、核取與切換、選單與右鍵選單、工具提示、捲軸、清單與樹狀基礎、分段控制、飛出視窗、進度與骨架、徽章、設定卡片。對話框與通知類的元件歸 P02-09。
  - AC：Gallery 每個控制項頁面呈現所有適用狀態；鍵盤焦點清楚可見；高對比模式可用。
  - 註：高對比可用但有不足（清單列的滑過、按下、選取無法區分；焦點框用 Highlight；陰影仍在；隱約按鈕沒有外框；設定卡片滑過時切換開關融入底色），連同捲軸拇指過小、深色文字輸入滑過太淡，移到 P02-11 修正。
- [x] **P02-04 郵件專用元件**（Sub·W2｜`xhigh`｜依賴：P02-02）
  - 內容：頭像、帳號標記、郵件列（標準與緊密；未讀、選取、焦點、待同步、附件、星號、草稿、討論串數量）、日期群組標頭、篩選 chip、搜尋欄（範圍與條件 token）、批次命令列、附件項目、收件者 token、空狀態、行內通知、狀態標籤、導覽項目（計數、展開、拖放目標）。
  - AC：Gallery 逐元件逐狀態呈現；每個元件有 UI Automation 名稱；24 DIP 大字不截字；郵件列不使用逐列的昂貴效果。
  - 註：高對比下郵件列的滑過與選取無法區分、單行版型門檻沒有乘字級倍率、與基礎控制項重複的圖示按鈕樣式與焦點框，移到 P02-11。未驗證：篩選列的方向鍵、拖放停留自動展開的計時、真實的螢幕助讀程式與系統高對比。
- [x] **P02-05 Gallery 與截圖輸出**（Sub·W1｜`medium`｜依賴：P02-01）
  - 內容：Gallery 工具程式的外框與導覽、以反射探索頁面（各任務在自己的資料夾新增頁面，不需要共用的註冊檔）、主題／密度／字級切換、以參數批次輸出每頁截圖。與 P02-02 由同一個 Subagent 執行。
  - AC：一個指令輸出全部頁面在淺色與深色下的 PNG。
- [x] **P02-06 命令系統與快捷鍵**（Sub·W1｜`xhigh`｜依賴：P02-01）
  - 內容：命令登錄表（識別字、標題、作用域、依作用對象計算的可執行條件）；快捷鍵服務（Gmail 風格與 Outlook 風格範本、單鍵快捷鍵開關、文字輸入中自動抑制、使用者自訂、衝突偵測）；命令面板與快捷鍵速查；由登錄表產生選單與右鍵選單。
  - AC：作用域解析與衝突偵測有單元測試；命令面板可列出並執行命令；自訂綁定重啟後仍在；範本內沒有無實作的綁定。
  - 註：自訂綁定的保存已由單元測試與序列化往返測試驗證；寫入設定檔後重啟仍生效的端對端驗證在 P02-08（外殼把快捷鍵設定接到設定儲存時）。
- [x] **P02-07 工作脈絡與讀取契約**（Sub·W1｜`xhigh`｜依賴：P02-01）
  - 內容：郵件檢視描述（種類、帳號、資料夾或標籤、篩選、搜尋）、選取模型、焦點區域與循環、清單與閱讀的返回堆疊、每個檢視的游標與捲動保存；在 Core 定義資料夾樹、討論串清單（分頁與即時更新）、討論串內容的讀取介面，並提供記憶體內的範例資料實作。
  - AC：ViewModel 測試涵蓋點擊、Ctrl、Shift 與鍵盤選取規則、移除後前進到相鄰項目、背景更新不清空選取。
- [x] **P02-08 應用程式外殼**（Sub·W3｜`xhigh`｜依賴：P02-02 ～ P02-07、P02-09、P02-10、P02-13）
  - 內容：主視窗：標題列與全域搜尋、情境命令列、導覽軌、帳號與資料夾窗格、清單窗格、閱讀窗格承載區、助手窗格承載區、狀態列；閱讀窗格在右側、下方、關閉三種版面；依可用寬度自動收合導覽與切換清單／閱讀，但不覆寫使用者保存的偏好；窗格大小可用鍵盤調整；視窗位置保存並確保還原在可見螢幕內。
  - AC：以 `--sample-data` 啟動時顯示範例資料，否則顯示沒有帳號的空狀態；三種寬度乘兩種主題的截圖；版面偏好重啟後保留；端對端測試以純鍵盤走訪各區域；開啟對話框與命令面板時遮罩蓋住閱讀區的網頁內容，關閉後內容恢復。
  - 註：Subagent 中斷兩次，接手的 Subagent 提交一次後停止且沒有回報；Main 盤點後修正標題列搜尋欄、設定面板與端對端測試的彈出層重試（`7500cf8`），以 squash 整合為 `0450e05`。純鍵盤走訪在使用者讓出前景時執行，3 個通過。
- [x] **P02-09 回饋元件與服務**（Sub·W2｜`high`｜依賴：P02-02）
  - 內容：以彈出層呈現、含復原與倒數的短暫通知（滑鼠停留暫停）、可堆疊且去重的通知列、確認對話框服務與對話框的樣式、活動與狀態列模型、需要處理的數量標記。
  - AC：ViewModel 測試；Gallery 展示；讀屏通知不會每秒重複朗讀。
- [x] **P02-10 在地化與設定基礎**（Sub·W1｜`medium`｜依賴：P01-11）
  - 內容：資源檔在地化（預設台灣繁體中文，提供英文）、假語系測試；有版本的設定檔、升級移轉與損壞時的預設回退；啟動參數錯誤與未處理例外的使用者可見畫面。
  - AC：外殼所有文字來自資源；切換英文後沒有寫死的中文；設定檔損壞時以預設值啟動並保留損壞檔備份。
- [x] **P02-13 網頁區元件與覆蓋層整合**（Sub·W2｜`xhigh`｜依賴：P02-02）
  - 內容：封裝標準 WebView2 控制項的網頁區元件（以快照取代、把目前的 tokens 以 CSS 變數傳給受信任頁面）、覆蓋層協調者（強制回應介面開啟前凍結視窗內的網頁區）；實測並決定網頁內容是否停用色彩管理，結果回寫 ADR-0012；Gallery 的網頁區示範頁。
  - AC：截圖證明遮罩蓋住網頁區、關閉後內容恢復且可操作；同一個表面色在網頁區與 WPF 的擷取像素一致，或記錄差異與原因；主題切換後網頁區的顏色跟著改變。
  - 註：截圖與色彩管理的結論已檢視並回寫 ADR-0012（`0b3b8ca`）。負載下遮罩偶爾退回底色的問題已修正（`b6fe6c0`：改以 `DOMContentLoaded` 判斷已有內容，新增扣住圖片請求的回歸測試），修正後 WebView 測試連跑五輪全部通過。
- [x] **P02-11 視覺審查與修整**（Main｜`xhigh`｜依賴：P02-02 ～ P02-10、P02-13）
  - 內容：輸出 Gallery 與外殼截圖，對照設計規格與概念稿逐張審查（對齊、間距節奏、對比、截字、焦點、密度），修正後重新輸出。
  - AC：審查清單全數通過；定版截圖存放在 `docs/design/screens/`。
  - 註：新增 `Focus.Ring`、`Selection.Indicator` 兩個 token 解決高對比下選取、滑過、焦點無法區分；移除高對比的陰影、補上按鈕外框、設定卡片滑過改為外框；深色文字輸入滑過提亮；批次面板按鈕同寬；郵件列單行門檻乘字級倍率。定版截圖 18 張在 `docs/design/screens/`。未修：長清單的捲軸拇指最小長度、郵件元件與基礎控制項重複的圖示按鈕樣式（見 Handoff）。
- [x] **P02-12 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [x] 以範例資料啟動的外殼可示範：瀏覽清單、開啟郵件、多選出現批次命令列、命令面板、主題與密度切換、三種版面與窄視窗。
- [x] `check.ps1 -Check Build,Format,Test,E2E` 通過；截圖組完整。
- [x] 設計系統文件、互動模型 ADR 與實作一致。
- **Status:** complete

### Phase 3: 領域模型與本機儲存

- **里程碑：** M1　**前置：** Phase 1（讀取介面契約來自 Phase 2）
- **目標：** 實作 ADR-0005：單一寫入者、變更集、即時查詢、郵件與副本分離的資料模型、內容檔案區，並讓外殼改由資料庫供應資料。
- **時間：** 開始 2026-12-03 08:21｜完成 2026-12-03 12:02｜耗時 3 小時 41 分鐘
- **Handoff：** `handoffs/phase-03-domain-storage.md`

- [x] **P03-01 領域模型與 schema 設計**（Main｜`max`｜依賴：—）
  - 內容：在 `docs/SPEC.md` 定稿實體、識別、不變條件、第一版 schema、索引、計數維護方式、變更集契約與寫入優先級；必要時更新 ADR。
  - AC：每個不變條件都對應到 schema 約束或指定的測試；Legacy 報告列出的資料模型缺陷逐項有對策。
  - 產出：規格第 3 章（13 條不變條件各附保證方式、18 項 Legacy 缺陷對策）；`Storage/Migrations/0001_initial.sql`；跨任務契約 `StorageSchema`、`IStorageWriter`、`IWriteTransaction`、`ITransactionParticipant`、`IChangeSetFeed`、`IStorageReader`、`ChangeSet`／`ChangeSetBuilder`、`IContentReferenceSource`；`ProfileLayout` 的資料庫、內容、機密、備份路徑；測試替身 `TestStorage`（同步執行的寫入者，供 W1 平行開發）；ADR-0005 的識別碼排序定案；用語表。
- [x] **P03-02 儲存核心**（Sub·W1｜`xhigh`｜依賴：P03-01）
  - 內容：連線工廠與 pragma、移轉執行器（升級前備份）、分優先級的單一寫入佇列、交易介面、提交後發布變更集、唯讀連線。
  - AC：測試涵蓋寫入順序與優先級、交易中途失敗回復、移轉可重複執行、寫入期間並行讀取。
  - 註：整合為 `fc9761f`。39 個測試；Subagent 以故意改壞實作確認測試抓得到四種錯誤。一次啟動的所有移轉放在同一個交易（規格 3.11 第 10 點已改）。整合時一個測試偶發失敗（以執行緒編號判斷讀取不在呼叫端，但測試本身就在執行緒集區上），改以閘門驗證後全套連跑八次通過。接線須知：啟動時先執行 `MigrationRunner.Migrate()` 再取用寫入者；`StorageWriter.Dispose()` 會等佇列清空，不得在介面執行緒呼叫。
- [x] **P03-03 郵件儲存**（Sub·W1｜`xhigh`｜依賴：P03-01）
  - 內容：帳號（含兩個檢視集合與識別色）、資料夾與標籤、郵件與識別鍵、副本、歸入討論串、成員關係與計數（提交前重算被動到的討論串）、MIME 部分與下載完整性、無副本郵件的延遲清除、快取回收的資料庫部分、內容參照來源。
  - AC：隨機操作序列後，計數永遠等於重新計算的結果；Gmail 單一副本規則成立；同一資料夾的合法重複副本不被合併。
  - 註：整合為 `d494baf`。性質測試 200 個種子 × 40 步，每一步與測試端獨立實作的從頭計算比對（Subagent 植入四種錯誤確認測試抓得到）；Core 46、Infrastructure 69 個郵件相關測試。寫入一萬封（50 封一個交易、不含全文索引）約 2.3 秒。整合時依回報在 schema 加入原始內容的抓取時間與雜湊索引（原本剛抓取的原始內容會被立即回收），並新增回歸測試；規格補上角色衝突、參照取樣細節、`uses_labels` 只能在沒有集合時改變、刪除帳號的變更集。已知限制：極大的討論串每個交易都整串重讀；快取回收沒有收信時間的索引（每小時一次、背景）；身分改變時重算帳號的所有討論串尚無路徑（Phase 7）。
- [x] **P03-04 內容檔案區**（Sub·W1｜`high`｜依賴：P03-01）
  - 內容：內容定址儲存、暫存檔與原子改名、依參照來源的孤兒清理（只清本次啟動之前建立的檔案）、回收後刪除不再被參照的檔案。下載完整性三態與每部分狀態屬於郵件資料，移到 P03-03；回收與清理的排程接線移到 P03-06。
  - AC：寫入途中強制終止後重啟仍一致；孤兒檔被清理；草稿與待寄內容不會被回收。
  - 註：整合為 `5551a6a`。38 個測試（含子程序在寫入途中被終止）。Subagent 發現並處理一個會違反 D11 的競爭：上次留下的孤兒檔在本次執行又被寫入，參照尚未提交前被清理刪掉；改為本次執行寫入過的內容一律不刪，規格 3.14 第 4、6 點已補上。`startedAt` 必須用系統時鐘（與檔案建立時間比較），P03-06 接線時注意；`ContentStore` 要註冊為單例。
- [x] **P03-05 即時查詢引擎**（Sub·W2｜`xhigh`｜依賴：P03-02、P03-03）
  - 內容：以 SQLite 實作 `IThreadListSource`：檢視解析為集合、各集合鍵集分頁後合併、篩選、訂閱變更集、去抖動、世代、以識別碼比對差異。Presentation 已有套用清單變動的 ViewModel（P02-07），不另做可觀察集合配接。
  - AC：新增、更新、移除、重新排序的差異測試；過期結果被丟棄；一萬封資料下清單分頁查詢的 p95 有量測紀錄（P03-07 的基準情境在整合時量測）。
  - 註：整合為 `62202ca`。49 個測試（含真正寫入者的並行測試、100 個種子的隨機操作與以追蹤取得實際查詢的 `EXPLAIN QUERY PLAN`）。Subagent 自己量測一萬封（兩帳號、真正的寫入者與讀取端、每頁 50 串）：第一頁 p95 0.9～1.2 毫秒、後續頁 1.3～2.0 毫秒、已載入約 500 項的重新查詢 7～12 毫秒；PerfLab 的正式紀錄待 P03-07。規格補上空清單的重新查詢與重新解析造成的移除原因。已知限制：重新查詢的成本與已載入範圍成正比；已載入的項目全被移除而 `HasMore` 為真時清單是空的（外殼的空狀態目前不看 `HasMore`）。
- [x] **P03-06 讀取模型實作**（Sub·W3｜`high`｜依賴：P03-03、P03-05、P02-07）
  - 內容：以 SQLite 實作資料夾樹與計數（即時）、討論串內容；以相依注入切換範例資料與資料庫；有角色的資料夾以在地化名稱顯示；內容檔案的啟動清理與每小時回收的接線。討論串清單移到 P03-05。
  - AC：外殼以合成資料庫啟動並即時反映資料變更。
  - 註：整合為 `cac8ace`。資料夾窗格（即時、去抖動）、討論串內容（字元集解碼、內容檔遺失時修正參照）、`AddMailboxStorage` 組合、背景維護（啟動清理、每小時孤兒清除與快取回收）、啟動移轉與失敗處理（結束代碼 1）、字碼頁登錄、角色名稱在地化；Subagent 發現並修正外殼在訊息迴圈開始前載入時，資料庫讀取的接續動作在集區執行緒上改動介面集合（安裝介面執行緒的同步內容）。即時反映以與桌面程式相同的組合驗證（`MailboxStorageCompositionTests`）；端對端 `MailDatabaseTests` 以一萬封資料庫驗證清單、捲動到第三頁之後、開啟討論串，以及版本較新的資料庫拒絕啟動且檔案不變。整合時修正狀態列在資料庫模式一律顯示「尚未新增帳號」，移除不再被產品使用的空白讀取實作。範例資料中角色為封存的「所有郵件」依規格 3.9 第 9 點改顯示「封存」，Phase 2 的定版截圖有這一處不同。
- [x] **P03-07 合成資料產生器與效能基準**（Sub·W2｜`high`｜依賴：P03-03）
  - 內容：以固定種子產生多帳號、多資料夾、含中文與長 HTML 的討論串與附件中繼資料，經由產品的寫入路徑寫進設定檔目錄；PerfLab 的寫入量與讀取模型情境（讀取模型以工廠注入，整合時換成 SQLite 的實作）。
  - AC：可產生一萬與十萬封資料集；清單開啟、分頁、計數查詢的基準報告已記錄。
  - 進度：產生器與兩個 PerfLab 情境已整合（`03ec63e`）；整合時把全文索引加進產生器的交易參與者，讓資料與量測都經過產品的完整寫入路徑。一萬與十萬封以從頭計算核對一致、同參數逐位元組相同。寫入量（不含全文索引時）一萬封 25 秒、十萬封 274 秒，瓶頸是每個內文檔案都清空到磁碟（十萬封約十六萬個檔案），不是交易。P03-11 時把讀取模型情境換成 SQLite 實作並量測（`ad97233`）：一萬與十萬封下資料夾窗格計數 p95 不到 0.4 毫秒、各檢視開啟加第一頁與後續每頁 p95 在 1.2 毫秒內；含全文索引的寫入一萬封 17 秒、十萬封 227 秒（交易中位數 80～114 毫秒）。
- [x] **P03-08 全文索引骨架**（Sub·W2｜`high`｜依賴：P03-03、P01-09）
  - 內容：以郵件為單位的 FTS5 表（主旨、寄件者、收件者、內文，預留正規化欄位）、索引維護介面與重建。
  - AC：新增、更新、刪除的索引測試；重建結果與增量結果一致。
  - 註：整合為 `a38f076`。91 個測試；重建與增量以 fts5vocab 逐詞元比對一致；PerfLab 改用產品的文字轉換後 `fts-correctness` 逐行相同。整合時把 Phase 1 中文搜尋測試裡的轉換複本改為產品實作。留給 P03-06：啟動時登錄 `CodePagesEncodingProvider`（產品目前沒有登錄）、`SearchIndex` 登錄在 `MailStore` 之後。留給 Phase 9：轉換規則的索引版本與重建時機、查詢排除孤兒。
- [x] **P03-09 設定、機密與帳號儲存**（Sub·W1｜`high`｜依賴：P03-01）
  - 內容：DPAPI 逐項加密的機密儲存（`secrets/`）、帳號連線設定（帶版本的 JSON，只含機密的參照）的讀寫、與 P02-10 設定檔的整合。帳號列的建立與刪除屬於 P03-03。
  - AC：機密不出現在設定檔與日誌；解不開的機密回報為需要重新驗證，不被空值覆寫。
  - 註：整合為 `68911b2`。Core 27、Infrastructure 44 個測試；`SecretContainmentTests` 以真正的設定存放區與檔案日誌走一次流程後掃描設定檔、日誌與資料庫。連線設定含不認得的列舉值時整份判為需要重新設定（與介面偏好退回預設值不同，規格 3.16 已補）。留給 Phase 4：清理沒有被任何帳號參照的機密檔案；E2E 測試的 ProtectedData 間接相依由 8.0.0 提升為 11.0.0，整合外殼時要跑一次 E2E。
- [x] **P03-10 當機一致性驗證**（Main｜`xhigh`｜依賴：P03-02 ～ P03-09）
  - 內容：在關鍵點注入失敗（內容檔已寫入但尚未提交、移轉中途、變更集發布前），重啟後檢查一致性。
  - AC：情境測試通過並記錄在驗證文件（對應 M08 的儲存部分）。
  - 進度：等待 Wave 2 期間先完成（`4ca6a31`）。新增子程序 `tests/MailDesk.StorageCrashHost`，以產品的儲存程式碼寫入並停在指定位置後被真的強制終止：交易工作中途、重算之後提交之前、提交之後發布變更集期間、內容檔已寫入而參照未提交、參照已提交、移轉交易中途（以 WAL 的大小確認在交易中）。6 個測試連跑三次通過；`docs/TESTING.md` 的 M08 已記錄。P03-08 整合後子程序加入全文索引的參與者，重啟後確認兩個索引恰好每封郵件一列（`a38f076`）。
- [x] **P03-11 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。
  - 註：驗收中修正兩個 Phase 2 的偶發測試（狀態列活動面板在測試視窗不是作用中視窗時收起；設定存放區的佔用測試在執行緒集區忙碌時釋放太晚），定版截圖以 Phase 3 的外殼重新輸出。

**Phase 驗收**

- [x] `check.ps1 -Check Build,Format,Test,Perf` 通過；效能基準數據已記錄。（Build、Format、Test 2,349 個於 12:00 通過；Perf 於 11:54 通過，報告在 `artifacts/perf/`；E2E 於 11:46 通過 50 個。）
- [x] 外殼以一萬封合成資料運作：清單捲動、開啟討論串、資料變更即時反映。（端對端 `MailDatabaseTests` 以一萬封資料庫驗證清單、捲動到第三頁之後與開啟討論串；資料變更即時反映以與桌面程式相同的註冊方法組成容器驗證，`MailboxStorageCompositionTests`。外部程序寫入資料庫不經過應用程式的寫入者，所以外殼的端對端測試不驗證即時更新。）
- [x] SPEC 的資料模型章節與實作一致。（各項整合時逐條核對並修訂第 3 章，3.20 列出每條規則的測試。）
- **Status:** complete

### Phase 4: 帳號連線與同步引擎

- **里程碑：** M1　**前置：** Phase 3
- **目標：** 實作 ADR-0006 的讀取路徑：帳號設定與驗證、OAuth、IMAP 同步（初次與增量）、內文按需下載、討論串與聯絡人擷取，並以真實帳號驗證。
- **時間：** 開始 2026-12-03 12:15｜完成 2026-12-03 18:44｜耗時 6 小時 29 分鐘
- **Handoff：** `handoffs/phase-04-accounts-sync.md`
- **需要使用者協助：** P04-11 需要在瀏覽器完成一次 Google 登入；若要驗證 Microsoft 帳號，需提供應用程式識別碼。

- [x] **P04-01 同步設計定稿**（Main｜`max`｜依賴：—）
  - 內容：在 SPEC 定稿同步執行者狀態機、同步規劃演算法、連線管理、錯誤分類、內文政策、討論串規則、聯絡人擷取、伺服器特例表、Gmail 模型；新增 ADR 決定 OAuth 的實作方式（自行實作通用流程或採用函式庫）。
  - AC：Legacy 同步引擎報告列出的 21 項風險逐項有對策或明確不適用的理由。
  - 產出：規格第 4 章（4.1 ～ 4.21：同步只讀取的原則、供應者描述與自動帶入、連線設定第 2 版與登入檢查、TLS 與放行憑證、OAuth、帳號的新增停用移除與重新授權、同步執行者與 8 個帳號狀態、6 類 22 個原因的錯誤分類與退避、資料夾與角色、Gmail 模型、同步檢查點、同步規劃、寫入與孤兒清除、內文與附件、收件者歷史、13 項伺服器特例、命令列診斷、`0002` 的資料表與 D14 ～ D17、21 項 Legacy 風險的對策、驗證對照）；ADR-0014（OAuth 自行實作，提議）；ADR-0006 第 26 ～ 32 點；`Storage/Migrations/0002_sync.sql`；跨任務契約：`OAuthClientRegistration`、連線設定第 2 版（放行憑證、OAuth 用戶端、D17）與設定文件第 2 版、`MailError`／`MailErrorException`／`ServerCertificateInfo`、`IMailCredentialSource`／`MailCredential`；用語表 13 個詞；功能矩陣候選 C08、C09。
  - 註：21 項風險見規格 4.19（第 18 項不適用：沒有子程序與執行模式；第 19 項屬於 Phase 17、18，本章只約束自動帶入不對外送出網域）。分工依設計調整（下方各項目已改寫）：連線的建立集中在 P04-04；登入檢查的編排與憑證放行的流程移到 P04-10；P04-02 只剩描述、自動帶入與手動設定的規則；連線設定第 2 版與 `0002` 由本項定義，W1 的四個項目不必互等。
- [x] **P04-02 供應者描述與自動帶入**（Sub·W1｜`medium`｜依賴：P04-01）
  - 內容：規格 4.2：內建的供應者描述（Google、Microsoft、iCloud、Yahoo、Fastmail）、依網域自動帶入與預填、手動設定時連接埠帶入加密方式的規則。連線設定第 2 版的模型與設定文件已由 P04-01 完成；連線的建立與放行憑證在 P04-04，登入檢查的編排在 P04-10。
  - AC：描述表、網域比對、預填與連接埠規則的表格化測試；自動帶入不發出任何網路請求（測試以沒有網路的替身驗證）。
  - 結果（13:28 回報、13:29 整合）：`Core/Accounts/Providers`（`MailProviders` 五個內建描述、`ProviderAutofill` 的自動帶入與連接埠規則、建議值以 `ToServerSettings` 組成連線設定）；89 個測試。「不連線」以 IL 掃描證明（命名空間內所有型別只參考允許清單的命名空間，並禁止時鐘、環境與原生呼叫），比替身更完整。留給 P04-11 確認：iCloud 的使用者名稱（收信與寄信可能不同形式，目前一律完整位址）、Microsoft 的寄信主機（`smtp.office365.com`:587）、Gmail 寄信用 465。Phase 5 的資源檔要補 5 個 `ProviderSetupHelp_*` 鍵。
- [x] **P04-03 OAuth 與權杖管理**（Sub·W1｜`xhigh`｜依賴：P03-09、P04-01）
  - 內容：規格 4.5、ADR-0014：授權碼＋PKCE＋loopback 流程（`TcpListener`、作業系統指派的埠）、Google 與 Microsoft 的 OAuth 描述、用戶端登錄（`oauth_client`）的匯入與讀寫、權杖快取與刷新與輪替、撤銷、權杖端點錯誤的分類（`MailError`）、`IMailCredentialSource` 的實作（密碼與 access token）。
  - AC：以假的授權伺服器測試完整流程、刷新輪替、權杖被撤銷、state 不符、未授予郵件範圍、用戶端無效；日誌不含授權碼、權杖與密鑰（對應 M14 的邏輯部分）。
  - 結果（約 13:59 回報、14:01 整合）：Core 的 `IOAuthAuthorizer`（登入、撤銷、`ForgetAccessToken`；結果分為成功、取消、逾時、登入的是另一個帳號、失敗，state 不符以 `RejectedRedirects` 呈現而不結束流程）與 `IOAuthClientRegistry`（匯入、為帳號複製用戶端、列出機密）；Infrastructure 的 `OAuth/`（描述、`LoopbackRedirectReceiver`、`OAuthTokenManager`、`OAuthClientRegistry`、`AddOAuth()`）與 `Accounts/MailCredentialSource`；150 個測試，假的授權伺服器會核對 PKCE 與授權碼只能用一次，IPv4 與 IPv6 都實測。規格 4.5 補上它決定的錯誤歸類（429、`server_error`、沒有 refresh token、授權端點的錯誤）與輪替寫入失敗後的行為，4.21 填入測試類別。留給 P04-10：桌面程式註冊 `DpapiSecretStore` 與 `AddOAuth()`；重新授權的順序（登入 → 以新機密做登入檢查 → 取代原本的機密 → 刪除新機密 → `ForgetAccessToken`）；可考慮重新授權時加 `login_hint`。留給 P04-11：轉址位址省略根路徑、範圍字串與錯誤回應的實測。
- [x] **P04-04 IMAP 配接器與連線建立**（Sub·W1｜`xhigh`｜依賴：P01-08、P04-01）
  - 內容：規格 4.4、4.7 第 2 ～ 4 點、4.9、4.10、4.16：IMAP 與 SMTP 的連線建立（TLS 驗證與放行憑證的比對、以 `IMailCredentialSource` 驗證、Coremail 的 ID、ENABLE QRESYNC；SMTP 只到登入為止）、MailKit 例外轉為 `MailError`、capability 模型、資料夾列舉與角色判定（含多語系名稱表、Gmail 模型）、摘要抓取（完整與旗標摘要、Gmail 擴充、PREVIEW）、結構與按部分下載（分段範圍）、IDLE 包裝（`IdleAsync` 加兩個期限）、VANISHED 與斷線前摘要的收集、不完整回應的偵測、特例掛點。
  - AC：對 Dovecot 的整合測試通過；自簽憑證的 TLS 測試伺服器驗證放行憑證；Gmail 擴充與伺服器特例以重播測試覆蓋；整個配接器只送唯讀命令（逐字稿檢查）。
  - 結果（約 14:15 回報、14:18 整合）：`Infrastructure/Protocols`：`ImapConnector`／`ImapSession`（列出資料夾與分類、EXAMINE、STATUS、旗標與完整摘要、存在的 UID 與數量、1 MB 分段下載、IDLE 的兩個期限、未經請求的變更）、`SmtpConnector`（只到登入）、例外分類、特例、協定紀錄、`AddMailProtocols()`。抓取不擲例外，錯誤與斷線前收到的摘要都在 `FetchResult`，不完整或 CHANGEDSINCE 的結果讀 `ExistingUids` 會擲例外。單元 292 個、整合 59 個（Dovecot、TLS 中繼、重播）通過。整合時架構的在地化測試擋住資料夾名稱表的中日韓字串：表移到只放它的 `FolderClassifier.CommonNames.cs`，測試的例外清單加入這個檔案。規格 4.9 第 4 點補上名稱表只用於不使用標籤的帳號、4.16 的 Dovecot 特例延伸到 STATUS，4.21 填入測試類別。只能從文字分辨的錯誤與 MailKit 的限制記在 `findings.md`。
- [x] **P04-05 同步規劃器**（Sub·W1｜`max`｜依賴：P04-01）
  - 內容：規格 4.11、4.12 的純邏輯（Core）：依檢查點、伺服器狀態、能力與本機事實產生一個資料夾一輪的步驟（世代、變更、新郵件、存在核對、推進 MODSEQ、回補、核對掃描、不完整回應）、一輪的資料夾順序、孤兒清除的時間界線（4.13 第 4 點）。
  - AC：單元測試涵蓋 M01、M02、M06 的邏輯；以模型伺服器做隨機變異測試（新信、刪除、旗標、世代改變、中途斷線），不漏信、不誤刪。
  - 結果（約 14:45 回報；淺掃的修改約 15:08 回報；15:15 整合）：`Core/Sync`（`SyncPlanner.StartRound`、`FolderRound.Opened`／`Apply`、步驟型別一對一對應配接器的操作、`SyncRoundSchedule`、`OrphanSweep`）。Core 測試增為 369 個：單元 76 個、40 個能力組合 × 12 個種子的模型隨機測試（約 24 萬個步驟，含稀疏的 UID、中途斷線與當機），注入的 15 種錯誤都被抓到。它提出的 12 點規格漏洞中 11 點接受並寫進規格；第 7 點（淺掃以數值範圍取最大的 400 個 UID）在 UID 稀疏時只涵蓋少數郵件，而 Microsoft 365 沒有 CONDSTORE 正走這條路徑，請它改為本機最新的 400／100 個副本（`FolderRoundInput.NewestLocalUids`、`FetchFlagsStep.Uids`）。4.21 填入測試類別。稀疏資料夾的回補較慢，留給 P04-11 量測（`findings.md`）。
- [x] **P04-06 同步執行者**（Sub·W2｜`xhigh`｜依賴：P04-04、P04-05、P03-03）
  - 內容：規格 4.7、4.8、4.13：每帳號的序列化執行迴圈、三條連線、依計畫執行並與檢查點同交易寫入、交易大小以時間調整、IDLE 與輪詢、喚醒與睡眠與網路變化、退避與驗證失敗的重試、資料夾的退避、狀態與進度的發布、孤兒清除、帳號監督者。
  - AC：整合測試：初次同步、其他用戶端造成的新信／旗標變更／刪除／搬移都正確反映；IDLE 期間可插入命令（M05）；停用 capability 後的退回路徑正確（M06）；重建信箱造成世代改變（M02）；整個同步期間逐字稿沒有寫入類命令。
  - 結果（約 16:28 回報、16:36 整合）：Core 的 `AccountSyncStatus`（8 個狀態、進度、錯誤、正在退避的資料夾）與 `IMailSyncService`（訂閱、啟動與停止帳號、立即同步、重試、設定改變、從睡眠恢復）；`Infrastructure/Sync`（`AccountSyncActor`、`MailSyncSupervisor`（含給 P04-09 的 `RunDownloadAsync`）、`SyncCheckpointStore`、`FolderSyncWriter`、`LabelDirectory`、`SyncVerifier`（唯讀比對伺服器與資料庫，給 P04-10 的 `verify`）、交易大小、退避、驗證失敗的重試與狀態轉換的純規則、`AddMailSync()`）。`MailStore.PurgeOrphans` 改為依帳號與時間界線，`StorageMaintenance` 不再清除孤兒。Dovecot 整合測試 22 個（初次同步 1,648 封與比對、其他用戶端的變化、M05、M06、M02、斷線與停滯、密碼被拒的重試序列、資料夾持續失敗時孤兒保留、中途停止後收件者歷史不重複）都檢查逐字稿只有讀取命令；單元測試涵蓋交易大小、退避、重試序列、每個錯誤原因的狀態轉換、標籤對應、監督者的重新啟動間隔。整合時完整的單元測試範圍（Architecture 35、Core 369、DesignSystem 1,067、Infrastructure 1,366 加 5 個略過、Presentation 586）與同步的整合測試都通過。規格 4.8 第 6 點補上帳號層級的伺服器狀況、4.12 補上未經請求的旗標變更、4.21 填入測試類別；架構文件更新孤兒清除的位置。限制（BYE 只在閒置連線上立即重連、連線數上限只認得 `[LIMIT]`、Gmail 沒有執行者層級的端到端測試）記在 `findings.md`，留給 P04-11。
- [x] **P04-07 MIME 解析與郵件建模**（Sub·W2｜`xhigh`｜依賴：P03-04）
  - 內容：規格 4.14 第 1、6 點與 4.13 第 6、7 點：部分的角色判定（內文版本選擇、內嵌、附件）、字元集處理（含 Big5、GB18030、錯誤宣告；啟動時登錄字碼頁並放寬標頭長度上限）、摘要、附件中繼資料、退訂標頭的保存（`IncomingMessage` 與寫入加上兩個欄位）、單一郵件的資料問題不影響其他郵件。重要度標頭沒有讀取的用途，不處理。
  - AC：樣本集的快照測試（編碼標頭、巢狀 multipart、錯誤字元集），對應 O07 的解碼部分。
  - 結果（約 15:00 回報、15:12 整合）：`Infrastructure/Mime`（`IncomingMessageMapper.Map` 回傳郵件、摘要與問題清單且不因單一郵件擲例外、`PartRoles`、`FileNames`、`MailCharsets` 別名表、`BodyTextDecoder`、`TransferDecoding`、`MessageSnippet`／`HtmlText`、`MimeStartup.Configure()`）；`IncomingMessage` 加退訂標頭並由 `WriteMessage` 寫入。快照 15 個、MIME 單元 80 個、Dovecot 9 個樣本（逐部分下載核對）、超長標頭的整合測試。整合時 Main 補上：`0003_part_encoding.sql` 與 `MessagePart.TransferEncoding`（原本沒有記錄傳輸編碼，下載後無從解碼）與 `PartTransferEncodingTests`；桌面程式啟動改呼叫 `MimeStartup.Configure()`。規格 3.10、4.14 第 1 與 6 點（字元集的例外與退回）、4.18、4.21 更新；架構文件的資料夾表更新。留給 P04-09：讀取與全文索引改用新的解碼器、註冊 `BodyTextDecoder`。限制記在 `findings.md`。
- [x] **P04-08 討論串驗證與收件者歷史**（Sub·W2｜`high`｜依賴：P03-03）
  - 內容：歸入討論串已由 P03-03 實作，本項補上規格 3.6 的表格化測試；主要工作是收件者歷史（規格 4.15）：交易參與者、排除規則、排名查詢。
  - AC：歸併規則與計分規則的表格化測試；收件者歷史不跨帳號共用（D16）。
  - 結果（約 14:37 回報、14:39 整合）：`Storage/Recipients`（`RecipientHistoryRecorder` 交易參與者排在郵件儲存與全文索引之後、`IRecipientHistoryReader.FindAsync` 排名查詢、`RecipientRules` 排除規則）；103 個收件者歷史測試、38 個 3.6 的表格化測試（實作與規格逐點相符）。修改了範圍外的 `MailboxStorageCompositionTests`（參與者數量 2 → 3），理由正當。規格 4.15 補上它決定的細節（非位址的值排除、 via  不分大小寫、回覆權杖以第一個 `+` 判斷、顯示名稱與最後往來時間的規則），3.20 與 4.21 填入測試類別。已知取捨：第一次出現在 Gmail 垃圾郵件、之後才移到所有郵件的郵件不會被計算；排名查詢沒有索引（每帳號排序全部紀錄，數千筆約毫秒）。
- [x] **P04-09 內文與附件下載服務**（Sub·W3｜`high`｜依賴：P04-06、P04-07）
  - 內容：規格 4.14：背景預抓政策、開啟討論串時的優先下載、副本的選擇、附件按需下載（進度與取消、分段寫入暫存檔）、完整原始內容下載、記憶體中的失敗退避。
  - AC：整合測試；含 50 MB 附件的郵件只下載內文仍可閱讀，完整性狀態正確，離線匯出原始檔時列出缺少的部分（M17）。
  - 結果（約 17:13 回報；修正約 17:26 回報；17:31 整合）：Core 的 `IMessageContentService`（按需的內文與內嵌部分、附件、匯出原始郵件，結果與缺少的部分）；`Infrastructure/Downloads`（`MessageContentDownloader` 依收件匣、其他、垃圾郵件與垃圾桶的順序選副本並在世代不同或不存在時換下一份，以管線串接下載、解碼與 `ContentStore.WriteAsync`；`ContentPrefetcher` 背景預抓與記憶體中的退避；經監督者下載入口的窄介面；`AddContentDownloads()`）；全文索引與閱讀改用 `BodyTextDecoder` 與 `HtmlText`，既有呼叫端不必修改。審查發現下載連線的驗證錯誤被當成單一郵件的失敗，預抓會為每封郵件送出一次錯誤的登入（可能讓供應者鎖住帳號），以及預抓測試的競爭；交回修正：新增 `AccountError`，帳號層級的結果讓整批與整輪停止、不退避並暫停到帳號再成為已同步，每個步驟前確認帳號在同步，測試改為不依賴時序（Downloads 單元測試連跑 25 次通過）。M17 在 Dovecot 上通過（50 MB 附件只下載內文、離線匯出列出缺少的部分、恢復後與伺服器逐位元組相同）。整合時 `Build,Format`、完整的單元測試範圍（Architecture 35、Core 403、DesignSystem 1,067、Infrastructure 1,440 加 5 個略過、Presentation 586）與整個整合測試專案 343 個都通過。規格 3.15 第 3 點、4.14 第 6、7 點、4.21 更新；限制記在 `findings.md`。
- [x] **P04-10 帳號用例與狀態投影**（Sub·W3｜`high`｜依賴：P04-02、P04-03、P04-06）
  - 內容：規格 4.3 第 5 點、4.6、4.7 第 8 點、4.17：登入檢查的編排與憑證放行、新增（含重新連線）、停用、移除、重新授權的用例；機密的清理；同步狀態與錯誤轉為可行動的狀態；命令列診斷 `tools/MailDesk.SyncCli`。
  - AC：登入檢查不寄送任何郵件（SMTP 測試伺服器沒有收到 MAIL 命令）；移除帳號 A 不影響帳號 B 的資料與共用設定（M19）；錯誤狀態可由測試觸發並恢復；`verify` 對測試伺服器回報一致。
  - 結果（約 17:15 回報、17:21 整合）：Core 的 `IAccountUseCases`（密碼與 OAuth 的新增含重新連線、停用與啟用、移除、兩種重新授權、放行憑證）、`ISignInCheck`、`ISecretReferenceSource`、`AccountStatusProjection`（狀態轉成說明的資源鍵、可執行的動作與需要的資料）；Infrastructure 的 `Accounts/`（`AccountUseCases`、`MailSignInCheck`、`SecretCleanup` 與背景服務、兩個參照來源、`AddAccountUseCases()`）；`tools/MailDesk.SyncCli`（`accounts`、`import-client`、`add-password`、`add-oauth`、`sync [--until-idle]`、`verify`、`--protocol-log`，共用執行個體鎖）。登入檢查的 SMTP 逐字稿只有 EHLO、AUTH、QUIT；M19 以逐表比對證明另一個帳號完全不變；錯誤狀態（密碼被拒、機密無法解密、不受信任的憑證、連線中斷）都可觸發並恢復；命令列對 Dovecot 的 `verify` 一致時 0、有差異時 1。整合時 `Build,Format`、Architecture 35、Core 403、Infrastructure 1,392（5 個略過）、Integration 的 Accounts 與 SyncCli 18 個都通過。規格 4.3 第 5 點、4.4 第 5 點（放行前先以指紋重新檢查，通過才寫入）、4.7 第 5 點（需要應用程式密碼與未授予範圍改為重新登入）、4.21 更新；限制記在 `findings.md`。
- [x] **P04-11 實帳驗證**（Main｜`xhigh`｜依賴：P04-02 ～ P04-10）
  - 內容：以使用者的 Google OAuth 用戶端完成登入、權杖刷新、初次與增量同步、標籤對應；條件允許時驗證 Microsoft 帳號；建立 `docs/PROVIDER_MATRIX.md`。
  - AC：驗證結果與證據記錄在案；無法驗證的項目標為待環境驗證並說明原因。
  - 結果（17:40 開始、18:40 完成）：使用者決定現在進行 Google、略過 Microsoft、驗證後保留暫存區的設定檔目錄。以 `tools/MailDesk.SyncCli` 完成 OAuth 登入（使用者在瀏覽器授權）、登入檢查（IMAP 與 SMTP 465 的 XOAUTH2，沒有寄信）、權杖刷新、初次同步（約 7 分半；所有郵件約 1,800 封、垃圾桶約 8,200 封、垃圾郵件 24 封）、增量同步（約 15 秒）、IDLE（新信與旗標變更幾秒內觸發快速同步）、強制結束後從檢查點繼續、其他用戶端的新信、已讀、星號、封存、重要標記；協定紀錄只有讀取命令。找到並修正四個問題：`SyncCli accounts` 在沒有檢查點時失敗（`087f5ac`）；Gmail 的 LIST-STATUS 多算郵件數使每一輪都做存在核對（`FolderRound.Opened` 依開啟時的郵件數重新規劃）；在 IMAP 中隱藏的標籤反覆建立與刪除使指派遺失（`FolderListingWriter` 保留仍有指派的標籤）；`SyncVerifier` 略過本機沒有集合的標籤（改為回報差異）。以核對掃描補回指派後，改良的比對工具確認與伺服器完全一致。Gmail 的 LIST 不回報 `Important`（留給 Phase 5）。結果記在新的 `docs/PROVIDER_MATRIX.md`；規格 4.9、4.10、4.12、4.16、4.21 更新；ADR-0014 改為已採納；`TESTING.md` 的 M14 改為 Gmail 已驗證。
- [x] **P04-12 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。
  - 結果（18:39 ～ 18:44）：`check.ps1 -Check Build,Format,Test,Integration` 通過（Architecture 35、Core 404、DesignSystem 1,067、Infrastructure 1,442 加 5 個略過、Presentation 586、Integration 343）；`docs/TESTING.md` 的情境對照（17:38）；Handoff、CHANGELOG（同步、帳號、內文下載、收件者歷史、命令列診斷、決策；修正孤兒清除的描述）。端對端測試沒有執行（使用者正在使用這台電腦），列為 Phase 5 開始前的工作。

**Phase 驗收**

- [x] `check.ps1 -Check Build,Format,Test,Integration` 通過。
- [x] M01、M02、M05、M06、M14、M17、M19 已驗證並在驗證文件對應到測試（M01、M02、M19 的 Phase 4 部分；M14 的 Microsoft 待環境驗證）。
- [x] 以命令列診斷入口對測試伺服器與真實 Gmail 帳號完成同步，資料庫內容與伺服器一致。
- **Status:** complete

### Phase 5: 郵件工作區：瀏覽與閱讀

- **里程碑：** M1　**前置：** Phase 2、Phase 4
- **目標：** 完成「新增帳號 → 看到信箱 → 安全地閱讀郵件與附件」的完整流程，落實 ADR-0007 的閱讀器。本 Phase 只讀不寫，郵件狀態變更在 Phase 6。
- **時間：** 開始 2026-12-03 19:12｜完成 2026-12-04 18:02｜耗時約 22 小時 50 分鐘（含夜間閒置、等待 API 用量上限重設，以及等待使用者回覆與登入）
- **Handoff：** `handoffs/phase-05-workspace-reading.md`

- [x] **P05-01 閱讀體驗與安全政策定稿**（Main｜`max`｜依賴：—）
  - 內容：閱讀窗格規格（討論串標頭、郵件卡片、展開規則、引文摺疊、附件、行內通知）、內容管線各步驟與順序、橋接協定、`docs/THREAT_BOUNDARIES.md` 第一版；以實測定案郵件框架的程序配置（保留瀏覽器的程序隔離並把資源內嵌在框架文件，或關閉隔離由主機提供每個請求），並更新 ADR-0007。
  - AC：Legacy 內容管線報告的安全缺口 S1 ～ S8 逐項有對策。
  - 產出（19:05 ～ 19:58）：規格第 5 章（5.1 ～ 5.22，S1 ～ S8 的對策在 5.20）；`docs/THREAT_BOUNDARIES.md`（7 個信任區、8 條邊界、16 項威脅）；程序配置以 Subagent 的實測定案為保留隔離、圖片以 `data:` 寫進框架文件（`docs/notes/reader-process-model.md`、`ReaderProcessModelTests` 43 個與 3 個明確執行的量測，整合為 `3d02fba`），ADR-0007 第 5、7、8 點修訂；實測另外找到三件與配置無關的事並寫進規格：`frame-src 'none'` 讓點擊連結時郵件被錯誤頁取代（改為 `http: https:`）、框架導覽事件不能重複訂閱、圖片上的右鍵不回報來源（不提供圖片動作）。Wave 1 的基準（`be77283`）：AngleSharp、AngleSharp.Css、HtmlSanitizer；建置時打包閱讀頁；契約 `IMessagePartContent`（含 4 個測試）、`Core/Reading/MessageRendering.cs`（`IMessageRenderer` 等）、`IRemoteImageFetcher`。
- [x] **P05-02 內容消毒與轉換管線**（Sub·W1｜`max`｜依賴：P05-01、P04-07）
  - 內容：消毒 allowlist、資源改寫與遠端內容佔位、追蹤像素移除、引文偵測（多語標記）、自動連結、深色模式調整、衍生內容快取、顯示轉換的掛點。
  - AC：攻擊樣本集全部被中和（快照測試）；真實郵件樣本集呈現正確；引文偵測規則測試通過；原始內容雜湊在處理前後不變。
  - 結果（約 21:38 回報、21:48 整合為 `f11f28f`）：`Infrastructure/Rendering`（`MessageRenderer`：HtmlSanitizer 的預設清單清空後依規格逐項設定、CSS 消毒、`cid:` 與已放行的遠端圖片以 `data:` 寫入、追蹤像素、多語引文、自動連結、色彩判斷、上限、記憶體快取、失敗隔離）。攻擊樣本 68 個（三種情況下以規則斷言）、真實郵件樣本 20 封（含 Big5）、Rendering 共 791 個測試；原始內容雜湊不變；1 MB 電子報中位數 89 毫秒、五千層巢狀 151 毫秒。它找到解析器在字元數上限內的兩種資源耗盡結構，加上每部分 3 秒的解析時間上限（規格 5.13 第 4 點）。整合時把重複的圖片格式判斷合併到 `ImageSignature`、在外殼註冊 `AddMessageRendering()`；規格 5.7、5.9、5.13 依實作補充。架構 35、Infrastructure 2,352（5 個明確執行的量測略過）通過。
- [x] **P05-03 閱讀頁（網頁資產）**（Sub·W1｜`xhigh`｜依賴：P05-01、P01-10）
  - 內容：受信任的閱讀頁：郵件卡片、沙箱 iframe、高度自適應、展開與摺疊、引文切換、遠端內容提示、附件卡片、選取與複製、鍵盤導覽、右鍵選單橋接、設計 tokens。
  - AC：橋接契約測試；一百封的長討論串可流暢捲動；郵件框架內無法執行指令碼。
  - 結果（約 21:10 回報、21:24 整合為 `aaa810c`）：`src/web/src/reader`（`protocol.ts` 的型別與嚴格驗證、17 份範例、`thread-view.ts` 的卡片清單、`frame.ts` 的框架文件）；vitest 193 個（協定的接受與拒絕、範例、文字節點、引文切換後政策仍在最前面、框架的建立順序）；WebView 的 `ReaderPageTests`（產品配置下 25 個攻擊樣本零突破、開發者工具協定的點擊觸發各種頁面訊息、點擊連結後郵件留在原處、一百封全部展開的捲動）。同時載入的框架上限讓顯示階段最慢回應由 379 降為 21 ～ 62 毫秒；捲動的最慢回應 43 ～ 137 毫秒（受桌面負載影響），測試改為 250 毫秒才失敗。「以原色顯示」改為討論串標頭的切換（規格 5.12 第 3 點）。`Build,Format,Web` 通過（vitest 227、WebView 341 加 4 個明確執行的量測）。
- [x] **P05-04 閱讀主機與資源政策**（Sub·W1｜`xhigh`｜依賴：P01-10）
  - 內容：WebView2 承載控制項與生命週期、與編輯器隔離的設定檔、資源政策（瀏覽器沒有對外網路、受信任頁面的資產、使用者依郵件或寄件者允許後由主機取得遠端圖片、垃圾郵件一律不取得）、導航／新視窗／下載／權限攔截、右鍵選單、閱讀頁的訊息通道、連結開啟確認。（列印用文件移到第 13 章的 F19；內嵌資源改由內容管線以 `data:` 寫進框架文件，見 P05-01。）
  - AC：在真實 WebView2 內以測試證明未允許的請求被攔截；連結一律交給系統瀏覽器；快速切換郵件時過期回應被丟棄。
  - 結果（約 20:47 回報、20:57 整合為 `b6f8f73`）：`Desktop/Reading`（`ReaderHost.Attach(WebRegion, ReaderBridgeSchema, LinkConfirmation) → ReaderPage`：政策、資產、右鍵選單、訊息通道）、`Infrastructure/Reading`（`RemoteImageFetcher`、`RemoteAddressPolicy`、`ImageSignature`、本機黑洞）、`Presentation/Reading/Links`（連結確認）。WebView 94 個（資產以外 403、框架零請求、攻擊樣本零連線、點擊連結取消後郵件留在原處、新視窗與下載與權限拒絕、通道的各種拒絕、過期回應丟棄、三個使用者資料夾不共用 Cookie）、遠端圖片 114 個（整合時補上 NAT64 與 6to4）、連結確認 72 個。外殼的網頁區改用 `webview/shell`。
- [x] **P05-05 帳號新增精靈**（Sub·W1｜`high`｜依賴：P04-10、P02-08）
  - 內容：歡迎頁、供應者選擇、OAuth 與手動設定表單、OAuth 用戶端註冊的匯入與設定指引、登入／收信／寄信分別呈現的驗證結果、初次同步進度、錯誤與重試。
  - AC：端對端測試以手動設定在測試伺服器建立帳號並看到收件匣；以假的授權伺服器走完 OAuth 流程。
  - 結果（約 20:15 回報、20:23 整合為 `ec4ba0b`）：`Presentation/Accounts`（精靈的 ViewModel、`IAccountWizardPlatform`、`NewAccountInboxSelection`、149 個資源鍵）與 `Desktop/Accounts`（檢視、Windows 的檔案選擇、剪貼簿與開啟網頁）；進入點 `account.add`、清單空狀態、資料夾窗格底部。ViewModel 146 個、整合 3 個（Dovecot 手動新增並同步、自簽憑證的信任、假授權伺服器的授權碼交換；Dovecot 沒有 XOAUTH2，收信伺服器回報驗證失敗並固定在測試中）、端對端 3 個（只用 UI Automation 的模式，不送按鍵）。OAuth 成功到同步的完整路徑待真實帳號驗證（P05-09）。密碼欄的樣式留給 P05-09。
- [x] **P05-06 側欄與清單接線**（Sub·W2｜`high`｜依賴：P03-06、P04-06、P02-08）
  - 內容：資料夾樹與統一檢視、計數、收合、篩選、日期群組、郵件列投影（參與者摘要與時間格式規則）、同步狀態顯示、空信箱／首次同步／離線狀態。
  - AC：同步造成的變更即時出現在清單；參與者摘要與時間格式有 ViewModel 測試。
  - 結果（12-04 13:35 回報、約 46 分鐘；14:31 整合為 `b218e9d`）：`Presentation/Status`（`SyncStatusViewModel`、`AccountStatusViewModel`、`AccountStatusText`、`AccountCommands`、37 個資源鍵）；資料夾窗格的帳號節點顯示狀態圖示、說明與動作，沒有顯示名稱時顯示位址，收合保存在設定 `folderPane`；清單加上初次同步與離線的空狀態、依檢視角色的「沒有郵件」文案；參與者摘要把帳號自己的位址顯示為「我」；Gmail「重要郵件」在資料夾樹的讀取端排除（分類器一次只看一個資料夾，判斷不了「唯一」）。新增命令 `account.enable`、`reconfigure`、`signInAgain`、`viewCertificate`、`showHelp`（後四個在設定中心之前只以浮動訊息說明）。整合後 `Build,Format`、架構 35、Presentation 1,212、Infrastructure 的 `MailboxDirectoryTests` 18、整合的 `MailboxPaneCompositionTests` 1、端對端 11（`FolderPaneStatusTests`、`ShellStartupTests`、`AccountWizardTests`）通過。郵件標籤列中的 `\Important` 與寄件身分的「我」留給後續（見 `findings.md`）。
- [x] **P05-07 閱讀窗格**（Sub·W2｜`xhigh`｜依賴：P05-03、P05-04、P03-06）
  - 內容：討論串標頭與動作、郵件展開規則（未讀、最後一封、最後草稿）、寄件與收件細節、附件（下載、開啟、另存、全部另存、來源區域標記、危險類型警示）、遠端圖片控制、內文未下載與離線狀態。
  - AC：端對端測試：開啟含內嵌圖片與附件的郵件、允許遠端圖片、儲存附件；附件檔名的路徑穿越與保留字測試通過。
  - 結果（12-04 12:48 啟動、中途因用量上限停止，14:31 恢復後約 46 分鐘於 15:17 回報；15:29 整合為 `1701387`）：`Core/Reading`（`LinkTextMismatch`——內容管線與連結確認兩份重複的判斷改為呼叫它、`AttachmentFileNames`、`DangerousFileTypes`、`SuspiciousMessages`、`IRemoteContentAllowList`）；讀取端（`StorageThreadReader` 的新欄位、`StorageBodySource`、`StorageThreadContentWatcher`、寄件者放行存在設定 `remoteContent`、範例資料的 HTML 郵件與部分內容）；`ReadingViewModel` 改寫（卡片、展開與隱藏、按需下載、通知、放行、可疑郵件、附件、以原色顯示、400 毫秒內即時更新）；`Desktop/Reading`（`ReaderProtocol`、`ReadingPaneHost`、`WpfAttachmentFiles`、`AddReadingPane()`）；`ReaderPage.Reload()` 以新的工作階段復原渲染程序當掉。新命令 `reading.openInNewWindow`（執行留給 P05-08）、`expandAll`、`collapseAll`、`originalColors`。整合時解決與 P05-06 在 `ShellContext`、`ShellCommandBindingTests` 的衝突（兩邊都保留）、補上 `ReadingTesting` 的建構子參數、修正「全部另存」到磁碟根目錄時路徑檢查誤判；規格 5.3 第 2 點、5.8 第 3 點依回報補充。`Build,Format`、架構 35、Core 507、Presentation 1,244、Infrastructure 2,364（`LimitRuleTests` 在全專案執行時間歇失敗一次，單獨執行通過）、WebView 366、端對端 12（`ReadingPaneTests`、`FolderPaneStatusTests`、`ShellStartupTests`、`MailDatabaseTests`）通過。討論串標頭的標籤、帳號層級內文結果接上狀態投影、角色名稱的兩份資源留給後續（見 `findings.md`）。
- [x] **P05-08 獨立閱讀視窗**（Sub·W3｜`medium`｜依賴：P05-07）
  - 內容：以共用的閱讀元件開啟獨立視窗，與主視窗共用服務與安全政策。
  - AC：獨立視窗與主閱讀區的請求政策相同（測試證明）；關閉後焦點回到來源郵件。
  - 結果（12-04 15:37 啟動、約 28 分鐘於 16:05 回報；16:11 整合為 `67c90a4`）：`Presentation/Reading`（`ReadingViewModel` 可固定顯示一個討論串、`IsThreadGone`、`OpenFullContent` 與 `ShowFullContentAsync`；協調者 `StandaloneReaderWindows`：去重、位置共用設定 `readerWindow` 並錯開、關閉後焦點、`CloseAll`）、`Desktop/Reading`（`StandaloneReaderWindow`、`AddStandaloneReader()`）、`Shell/DialogConfirmations`、`WindowPlacementStore` 可指定區段、清單右鍵選單加入「在新視窗中開啟」。依 Main 在 P05-09 審查中發現的缺陷，`ReadingPaneHost` 依網頁區的主題設定閱讀區配色（之前從未接上，深色與高對比主題下 HTML 郵件一律放在白色紙面上）。整合後 `Build,Format`、架構 35、Presentation 1,263、WebView 14（`StandaloneReaderPolicyTests` 5：同一使用者資料夾、資產以外 403、攻擊樣本零請求、新視窗與下載拒絕、連結交給這個視窗的確認；與既有的 Reader 請求、導覽、重新載入）、端對端 `StandaloneReaderTests` 與 `ReadingPaneTests` 3 通過、1 略過（焦點回到清單需要 MailDesk 在前景，否則標為未驗證；Subagent 執行時在前景下驗證通過）。獨立視窗的快捷鍵路由、附件對話框的擁有者留給後續（見 `findings.md`）。
- [x] **P05-09 讀信旅程驗收與視覺審查**（Main｜`xhigh`｜依賴：P05-02 ～ P05-08）
  - 內容：以測試伺服器與真實 Gmail 帳號走完 J01 的唯讀路徑與 J07；輸出清單與閱讀的截圖（兩種主題、三種版面、窄視窗）並審查；量測已快取郵件的開啟時間。
  - AC：旅程通過；截圖審查清單通過；開信 p95 有量測紀錄。
  - 結果（12-04 15:40 ～ 17:37）：Dovecot 的 J01 唯讀旅程（`ReadingJourneyTests`：經代理新增帳號、同步、HTML 郵件與內嵌圖片、附件列出、整段逐字稿沒有寫入、離線重新啟動仍可讀）；截圖組 26 張審查（修正密碼欄樣式、單窗格的返回按鈕、標頭與卡片對齊，並發現閱讀區配色從未接上、交給 P05-08）；開信 p95 約 126 ～ 132 毫秒（`OpenTimeTests`，目標 300）。真實 Gmail（使用者自己在精靈完成匯入與登入）：OAuth 到同步、收件匣、開啟 HTML 郵件後未讀不變；審查找到並修正六項——郵件框架出現自己的捲軸（根元素可捲動的三個成因）、GitHub 通知因檔名連結被標為可疑、篩選晶片的自動化切換不篩選、資料夾窗格的自動化名稱是型別名稱、有角色的標籤用標籤圖示、隱藏上層的標籤與同名項目無法分辨。修復連線（重新登入）以假授權伺服器與 Dovecot 的測試涵蓋，沒有以真實帳號讓授權失效；附件的實際下載沒有以真實帳號驗證。細節見 `findings.md` 的 P05-09 段。
- [x] **P05-10 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。
  - 結果（12-04 16:25 ～ 18:05）：第一次完整檢查的三個時間敏感測試改為穩定（`4081d6b`）；真實 Gmail 的修正（`6093f6a`）之後重跑完整檢查：Build、Format、Test、Web、Integration 通過，E2E 70 個中 65 通過、3 個明確執行的略過、2 個失敗——`MailDatabaseTests` 由修正造成（輔助樹多了同名的資料項目節點，計數改為只看導覽項目），`ReadingPaneTests` 的附件另存間歇失敗（目的檔案出現後消失，單獨三次通過，記入交接的風險）；重跑通過。交接、CHANGELOG、TESTING、PROVIDER_MATRIX、FEATURE_MATRIX（並補上 Phase 2、4 沒有填的狀態）、定版截圖 27 張。

**Phase 驗收**

- [x] `check.ps1 -Check Build,Format,Test,Web,Integration,E2E` 通過（E2E 的兩個失敗修正或重跑後通過，見 P05-10）。
- [x] 主閱讀區與獨立視窗遵守同一內容政策（U04 的閱讀部分）；攻擊樣本集零突破。
- [x] 可從乾淨的設定檔新增帳號並閱讀真實郵件；截圖組通過審查。
- **Status:** complete

### Phase 6: 郵件操作、離線日誌與復原

- **里程碑：** M1　**前置：** Phase 5
- **目標：** 實作操作日誌與樂觀更新、所有郵件整理動作、資料夾管理與多層復原，確保離線、衝突與當機時不誤刪、不漏做、不重做。
- **時間：** 開始 2026-12-04 18:39｜完成 2026-12-05 19:30｜耗時 約 24 小時 50 分鐘（含 12-05 02:50 ～ 08:59 的夜間暫停與 10:40 ～ 18:13 依使用者指示的暫停）
- **Handoff：** `handoffs/phase-06-mail-operations.md`

- [x] **P06-01 操作模型定稿**（Main｜`max`｜依賴：—）
  - 內容：意圖目錄、動作策略表（依帳號能力與檢視情境把封存、刪除、垃圾郵件、搬移、標籤、從檢視移除轉成低階指令）、樂觀投影、前置條件與 epoch、失敗分類與復原、Undo 語意；更新 SPEC。
  - AC：策略表涵蓋 Legacy 報告整理的每一列規則，並標示刻意修正之處。
  - 結果（12-04 18:39 ～ 19:12，`d2df01e`）：規格第 6 章（6.1 ～ 6.19；策略表 6.5、從檢視移除與拖放 6.6、Legacy 規則的對照 6.17 共 67 列，每列標示沿用、修正、不適用或延後並寫出修正的理由）；ADR-0015（已採納，修訂 ADR-0006 第 18 點：沒有 MOVE 也沒有 UIDPLUS 時不提供搬移與永久刪除）；`0004_operations.sql`（批次、操作、目標，D18 ～ D22 中能以檢查條件表達的部分）；Core 的 `Operations` 契約（`OperationPlan`、`PlannedOperation`、`OperationTarget`、`CopyRef` 三種來源、五種 `OperationIntent`、`ThreadFacts` 等事實、`MailAction`、`IMailActionPlanner`、`IMailOperations`）；測試 `OperationPlanTests` 19 個、`OperationSchemaTests` 34 個；用語表 9 個新詞；Wave 1 的任務說明 `briefs/phase-06/`（共同規則、P06-02、P06-03）。`Build`（0 警告）、`Format`、架構 35、Core `OperationPlanTests` 19、Infrastructure 的 Storage 命名空間 598 通過（3 個明確執行的量測略過）。
- [x] **P06-02 意圖日誌與投影**（Sub·W1｜`max`｜依賴：P06-01、P03-03）
  - 內容：待辦操作的儲存、已確認狀態加待辦意圖的投影、對帳時的鎖定語意、相依關係、嘗試紀錄。
  - AC：過時的同步結果不覆蓋待辦意圖；離線操作與其他用戶端同時修改時保留本機意圖且不覆寫整份旗標（M07）。
  - 結果（12-04 19:16 ～ 約 20:35，分支 `worktree-agent-a5852a8337ca72646` 的 `53c1d1f`；20:38 squash 整合，`b25be26`）：`Infrastructure/Storage/Operations`（`OperationLog` 的寫入與 16 種轉換、`IOperationReader`、`MailOperations`、投影的純函式與讀取、`AddMailOperations()`）；旗標、成員關係與計數依有效副本與標籤、清單的待同步與需要處理、閱讀區的位置依投影；世代重設與刪除集合讓操作失敗、孤兒清除略過未結束操作、背景維護清除 24 小時前結束的操作。測試 79 個加隨機操作 200 個種子（含 M07 與過時同步結果的情境），一萬封上封存 50 個討論串 26.9 毫秒（預算 100）。Main 整合時補上 `MailActionPlanner.ResolveKind`、`OperationOutcome.Action` 與策略的註冊。主工作目錄 `Build,Format`、Core 752、架構 35、Infrastructure 2,452（6 個明確執行的量測略過）、Integration `AccountRemovalTests` 通過。規格 6.2 第 5 點、6.3 第 1、5 點、6.10 第 5 點依回報定案。
- [x] **P06-03 郵件動作策略**（Sub·W1｜`xhigh`｜依賴：P06-01）
  - 內容：純邏輯的動作策略，依能力與檢視產生意圖；已讀與星號一律是明確目標值。
  - AC：表格化測試鎖定策略表的每一列；同信多標籤與合法副本的計數正確（M03）；Gmail 的封存、移除標籤、丟垃圾桶三者副作用不同且正確（M04）。
  - 結果（12-04 19:16 ～ 約 19:57，分支 `worktree-agent-a467a00d2ca4b608b` 的 `069dbf9`；20:00 squash 整合，`bc00a29`）：`Core/Operations/MailActionPlanner`（`IMailActionPlanner` 的實作）、`MailActionAvailability`（`Evaluate` 傳回 7 種不可用原因、`DropAction`）、`MailViewPlacement`；測試 206 個（`MailActionPlannerFolderTests` 57、`MailActionPlannerLabelTests` 40、`MailActionPlannerBatchTests`、`MailActionAvailabilityTests` 72）。主工作目錄 `Build,Format` 通過、Core 739、架構 35 通過。規格 6.4 第 3 點、6.5 封存列與第 1、4 點、6.7 第 2 點、6.19 依回報釐清。
- [x] **P06-04 IMAP 回寫執行**（Sub·W2｜`xhigh`｜依賴：P04-04、P06-02）
  - 內容：旗標與標籤更新（只加減單一旗標、不用條件式更新，規格 6.10 第 2 點）、搬移（MOVE 或複製＋標記刪除＋指定 UID 清除；依 ADR-0006 第 18 點，沒有 MOVE 或 UIDPLUS 時不得呼叫 MailKit 的 `MoveToAsync`、`ExpungeAsync(uids)`）、以同步觀察目的資料夾繫結新 UID、結果不明時的核對、明確的清空資料夾。資料夾的建立、更名、刪除移到 P06-07（12-04 決定）。
  - AC：序號變動時操作仍指向正確 UID（M01）；UIDVALIDITY 改變後舊操作停止（M02）；搬移部分成功或回覆遺失時不盲目重做（M09）；協定紀錄斷言整個測試過程沒有送出一般 EXPUNGE。
  - 結果（12-05 00:28 ～ 約 01:47；01:13 被 Main 停止，01:18 由新的 Subagent 接手同一個 worktree；分支 `worktree-agent-ad8f908927840d1a2` 的 `3f19382`，5 個 commit；01:52 squash 整合，`20f54f9`）：`ImapSession.Write.cs`（SELECT、單一旗標或標籤的 `UID STORE`、`UID MOVE`、`UID COPY`、`UID EXPUNGE <uids>`、只給沒有 UIDPLUS 的清空資料夾的一般 `EXPUNGE`、核對用的 `UID SEARCH`；缺少能力時送出前就拒絕）、`ServerCapabilities.Move`／`UidPlus`、`ImapErrorClassifier` 的寫入回應碼、`GmailLabel.StoreValue`；`AccountSyncActor.Operations.cs`（以 `IChangeSetFeed` 喚醒、每件工作之前先送出、世代不符不送命令、非冪等命令先改為送出中、核對、沒有 MOVE 時依進度從下一步繼續、以目的資料夾的新郵件步驟繫結、Gmail 所有郵件的防護）、`OperationFailurePolicy`。測試：Infrastructure `Protocols`＋`Sync` 433（新增寫入命令、失敗政策），Integration `Operations` 35（Dovecot 上的 M01、M02、M05、M07、M09、每種操作、清空資料夾、重新啟動、6.11 第 1 點每一列；重播伺服器的 Gmail 標籤逐字命令；每個測試斷言沒有一般 EXPUNGE）。主工作目錄 `Build,Format`、架構 35、Infrastructure `Protocols`＋`Sync` 453、Integration `Operations`＋`Sync`＋`Accounts` 78 通過。未在執行者上端對端：SERVERBUG 退避 3 次後失敗、OVERQUOTA、Gmail 的 SetLabel。繫結以郵件為鍵與其他建議見 `findings.md` 的 P06-04 段。
- [x] **P06-05 復原與重做**（Sub·W2｜`high`｜依賴：P06-02、P06-03）
  - 內容：多層復原堆疊、反向意圖、依實際副本清單的精確還原、不可復原的操作、與 Snackbar 的整合。
  - AC：搬移復原把每份副本送回原資料夾；部分失敗後的復原行為正確；自動標已讀不進入復原堆疊。
  - 結果（12-05 00:28 ～ 約 01:03，中間因用量上限停約 2 分鐘；分支 `worktree-agent-a3eef11b3733adb04` 的 `0f0a22e`；01:06 squash 整合，`145eea3`）：`Storage/Operations/UndoHistory`（`IUndoHistory` 的實作，堆疊 50、在寫入交易中以 `OperationLog.ReadBatch` 讀出批次當時的狀態、取消等待中與失敗的、反向批次只在有反向操作時建立）、`UndoPlan`（反向的純函式：設定旗標與標籤設回原本的值、搬移以繫結的副本移回、送出中與等待目的地以待定副本相依、Gmail 移回後補上仍存在的原本標籤）。帳號移除後的項目在復原時發現批次沒有操作就丟棄並繼續下一個（變更集不帶帳號移除的區別）。測試：`UndoPlanTests` 34、`UndoHistoryTests`、`UndoPropertyTests` 8（隨機動作、模擬執行者的轉換與復原交錯，快照回到動作之前）。主工作目錄 `Build,Format`、架構 35、Infrastructure `Storage` 700 通過（4 個明確執行的量測略過）。Snackbar 的整合在 P06-06。
- [x] **P06-06 操作介面**（Sub·W2｜`xhigh`｜依賴：P06-03、P02-06、P02-08）
  - 內容：已讀、星號、封存、刪除、垃圾郵件、搬移（可搜尋並建立的選擇器）、標籤（三態選擇器）、永久刪除（獨立確認）、從檢視移除；滑過快速動作（可自訂）、右鍵選單、拖放到資料夾、跨帳號批次（顯示將處理與略過的數量與原因）、移除後前進到相鄰項目、可設定延遲的自動標已讀。
  - AC：ViewModel 測試；以測試伺服器完成 J01 與 J02 的端對端測試；全程可用鍵盤操作；命令不可用時可取得原因。
  - 第一段結果（12-05 00:28 ～ 約 01:52；01:13 被 Main 停止，01:18 由新的 Subagent 接手同一個 worktree；分支 `worktree-agent-ad1b7057b74c09aa9` 的 `d667459`，7 個 commit；01:58 squash 整合，`b63368f`）：命令（從檢視移除、垃圾郵件與不是垃圾郵件、標籤、永久刪除、逐封的已讀、星號、刪除、復原與兩種快捷鍵範本）、`MailCommandAvailability`（七種原因與帳號停用，命令列、選單、快速動作、命令面板同一個原因）、`MailOperationService`（永久刪除確認、復原堆疊、短暫通知）、移動與標籤選擇器、`QuickActionsViewModel`、`MailMenus`、`MailDropTargets`、`AutoMarkRead` 與未讀篩選的保留、移除後前進、`WorkspaceOperationFacts`；設定 `quickActions` 與自動標已讀延遲；Desktop 的接線（`AddMailOperationsInterface()`、`MailOperationsShell`、覆蓋介面、清單放開時才選取）。主工作目錄 `Build,Format`、架構 35、Presentation 1,444、DesignSystem 1,071、Core `Settings`＋`Operations` 248 通過。限制與建議見 `findings.md` 的 P06-06 段。
  - 第二段結果（12-05 01:58 ～ 約 02:40，同一個 Subagent、worktree 重設到 `b63368f`，3 個 commit；02:50 squash 整合，`5a0b2d8`）：`OperationJourneyTests`（J01、J02，只用 UI Automation，每一步以 IMAP 查 Dovecot：自動標已讀寫入 `\Seen` 且不通知、標為未讀、封存與移除後前進、通知的復原、待同步到完成、有 `UID MOVE` 沒有一般 `EXPUNGE`；跨帳號批次面板的數量與帳號數、移動與標籤的不可用原因、略過的數量與原因、復原、伺服器上只有可操作帳號的郵件被封存）、明確執行的 `OperationKeyboardTests`（快速動作、右鍵選單鍵、移動選擇器的搜尋與 Enter、Ctrl+Z 兩次）；修正 `Toast` 的自動化介面與清單右鍵選單（右鍵選單鍵打不開）；`ReadingJourneyTests` 的設定檔改為手動標已讀。Subagent 的 worktree 整套端對端 73 個全部通過（含明確執行的鍵盤測試，沒有因前景略過）。Main 整合時改寫 9 處引用章節或旅程編號的註解；主工作目錄 `Build,Format`、架構 35、Presentation 1,444、DesignSystem 1,072、端對端 `OperationJourneyTests` 2 通過。未在端對端驗證：滑鼠路徑（放開時才選取、拖放）、標籤選擇器、永久刪除確認對話框、快捷鍵觸發不可用命令的說明、設定的兩張卡片、閱讀窗格的逐封選單（見 `findings.md`）。
- [x] **P06-07 資料夾與標籤管理**（Sub·W3｜`high`｜依賴：P06-04）
  - 內容：建立、更名、刪除、巢狀（含 IMAP 的 CREATE／RENAME／DELETE、執行者立即執行的入口與集合的寫入，規格 6.14）；資料夾角色對應；清空垃圾桶與垃圾郵件；全部標為已讀。
  - AC：對測試伺服器的端對端測試通過；使用者指定的角色不被同步覆蓋。
  - 結果（12-05 08:59 ～ 約 10:20；約 09:26 前一個 session 中斷，09:31 由新的 Subagent 接手同一個 worktree；分支 `worktree-agent-aa5224a08497516ee` 的 `074d78a`，基準之後 6 個 commit：前任 3 個、接手 3 個；squash 整合為 `2611248`）：Core 的 `FolderManagement.cs`（`IFolderManagement`、`FolderCommandAvailability`、`FolderNames`、`FolderCommandResult` 與失敗原因）；Infrastructure 的 `ImapSession.Folders.cs`（CREATE、RENAME、DELETE、單一資料夾的 LIST）、`AccountSyncActor.FolderCommands.cs`（命令連線上立即執行，排在操作之後、同步步驟之前，執行過就重新列出資料夾並中斷這一輪；沒送出的以無法連線結束、送出後斷線為結果不明）、`MailSyncSupervisor.RunFolderCommandAsync`、`MailStore.RenameCollection`、`Folders/`（服務、查詢、`AddFolderManagement()`）；Presentation 的 `Folders/`（作用對象、可用性、執行者、右鍵選單、名稱輸入、指定用途、選擇器的建立列）、`folder.*` 6 個命令（Ctrl+Shift+E、F2、導覽中的 Delete）；Desktop 的 `FolderManagementShell`、兩個覆蓋介面、`FolderPaneView` 的焦點與右鍵選單。接手者修正前任的 7 處（最重要：更名之後執行者仍用舊路徑，等待中的搬移會失敗）。全部標為已讀的寫入：一萬封、2,000 個未讀討論串約 410 ～ 475 毫秒（Debug、記憶體內 SQLite）。整合時解決 `ShellContext`、`ShellServiceCollectionExtensions` 的接線衝突（兩邊都保留），移除因此沒有產品程式使用的 `WorkspaceContext.TargetFolder` 與它的測試。主工作目錄 `Build,Format`、架構 35、Core 871、Presentation 1,588、DesignSystem 1,077、Infrastructure 2,604（7 個明確執行的略過）、Integration `Folders`＋`Operations`＋`Sync`＋`Accounts` 116 通過。桌面端對端（12-05 18:15 ～ 18:35，Main）：`FolderManagementJourneyTests` 3 個旅程（2 個明確執行的鍵盤旅程、1 個只用 UI Automation 的移動選擇器旅程）涵蓋全部 8 個情境並以 IMAP 斷言 Dovecot，全部通過；找到並修正 2 個產品錯誤（名稱輸入的送出按鈕一直停用、較舊的新討論串不出現在已全部載入的清單，`9a0e3e1`），測試 `02470a7`。
- [x] **P06-08 活動與需要處理**（Sub·W3｜`high`｜依賴：P06-02）
  - 內容：待同步與失敗操作的檢視（以郵件或資料夾為單位）、重試與放棄、離線佇列指示、行內通知。
  - AC：失敗操作顯示原因與合法動作；以代理切斷連線後操作排入佇列，恢復後自動送出。
  - 結果（12-05 08:59 ～ 約 10:10；約 09:26 前一個 session 中斷，09:31 由新的 Subagent 接手同一個 worktree、保留未提交的介面工作；分支 `worktree-agent-ab6593e6a3dd4ded2` 的 `f64970f`，基準之後 5 個 commit：前任 2 個、接手 3 個；squash 整合為 `9ed978e`）：Infrastructure 的 `OperationActivity`（`IOperationActivity` 的實作）、`IOperationReader` 的全帳號未結束批次與討論串的失敗批次、`OperationLog.CanRetry` 改為 internal 並排除伺服器不支援（活動明細與日誌共用）；Presentation 的 `ActivityDetails/`（`ActivityViewModel`、`ActivityBatchViewModel`、`ActivityNavigation`——顯示郵件切到該帳號的所有郵件並選取、`PendingSyncTracker`——3 秒延遲、`ReadingActivityNotice`、`ActivityText` 與資源檔）、`StatusBarService.PendingChanges`（優先於連線警示）、`AccountStatusIcon.Disabled`；DesignSystem 的 `ActivityPanel.Details`、`ShellStatusBar` 面板內的焦點循環與 Esc；Desktop 的 `ActivityShell`、`ActivityDetailsView`、`ReadingNoticeBinder`（主視窗與獨立閱讀視窗）。目錄由 `Activity` 改為 `ActivityDetails`（避免遮住既有的 `Feedback.Activity`）。主工作目錄 `Build,Format`、架構 35、Presentation 1,518（第一次 1 個間歇失敗，重跑 4 次都通過）、DesignSystem 1,077、Infrastructure `Storage` 715（4 略過）、Integration `Operations` 49 通過。端對端情境 6 個見 `findings.md`。
- [x] **P06-09 當機復原驗證**（Main｜`xhigh`｜依賴：P06-02 ～ P06-08）
  - 內容：在日誌寫入、遠端執行、檢查點推進等關鍵位置強制終止，重啟後驗證。
  - AC：不漏信、不重複執行、不出現已完成但缺資料的狀態（M08）。
  - 結果（12-05 08:59 ～ 09:10，與 Wave 3 平行；`dd48da0`）：子程序 `tests/MailDesk.OperationCrashHost`（以產品的寫入者、郵件儲存、操作日誌與同步執行者經故障注入代理連到 Dovecot；交易參與者在指定狀態的交易提交前輸出訊號並停住，或由測試在代理看到命令時終止）；Integration `Operations/OperationCrashTests` 10 個情境：意圖的交易提交前（意圖與效果都不在）與提交後、改為送出中的交易、`UID MOVE` 送達伺服器之前、伺服器做完搬移而回覆送回之前（重啟後只核對、不再送 MOVE）、沒有 MOVE 時複製之後與記錄複製進度的交易（重啟後 `UID COPY` 只有一次）、改為等待目的地的交易、繫結的交易、寫入旗標結果的交易。每個情境斷言終止後日誌的狀態（證明終止在中途）與重啟後：每封郵件只在目的地一次、其他留在來源、搬移完成且每個目標繫結到目的地真正存在的副本、郵件識別碼不變、沒有孤兒、資料庫與伺服器一致（`SyncVerifier`）、沒有一般 EXPUNGE。連跑 3 次各 10 個通過（約 25 秒）。目的資料夾新郵件步驟本身（檢查點）的交易中終止由 Phase 4 的 M08 同步部分涵蓋；繫結是之後的獨立交易，已在本項涵蓋。`docs/TESTING.md` 的 M08 列更新。
- [x] **P06-10 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。
  - 結果（12-05 18:13 ～ 19:30）：P06-07 的桌面端對端（`02470a7`）與真實 Gmail 走查（附件另存、標籤加上再去掉，已還原）找到並修正 3 個產品錯誤（`9a0e3e1`、`6bd5933`）；完整檢查中 Integration 的 2 個 Phase 4 能力測試期待值過時，修正後重跑通過（`966346f`）；明確執行的 7 個鍵盤與滑鼠測試通過；CHANGELOG、功能矩陣、規格（6.14、6.15 的空白與 6.19 驗證表）、設計系統文件、供應者與測試文件更新（`8fd0eaa`、`2f1576b`）；交接文件完成。

**Phase 驗收**

- [x] `check.ps1 -Check Build,Format,Test,Integration,E2E` 通過（Integration 修正 2 個過時的期待值後重跑 420 全部通過；E2E 另以 `--explicit only` 跑 7 個明確執行的測試）。
- [x] M01、M02、M03、M04、M07、M08、M09 已驗證並對應到測試（`docs/TESTING.md`、規格 6.19；M04 的真實 Gmail 只驗證標籤）。
- [x] J01 與 J02 可完整操作；復原可還原可逆操作，永久刪除有獨立確認。
- **Status:** complete

### Phase 7: 撰寫與草稿

- **里程碑：** M1　**前置：** Phase 6
- **目標：** 完成撰寫體驗：編輯器、收件者欄位、回覆與轉寄的欄位推導、附件與內嵌圖片、簽名與範本，以及本機優先、可同步到伺服器並保留衝突副本的草稿。寄送在 Phase 8。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-07-compose-drafts.md`（尚未建立）

- [ ] **P07-01 撰寫設計定稿**（Main｜`max`｜依賴：—）
  - 內容：撰寫介面規格（內嵌回覆與獨立視窗、欄位分層、附件、保存狀態）、編輯器文件模型與節點定義、橋接協定、草稿修訂模型與遠端同步／衝突演算法、回覆與轉寄推導規則的規格化。
  - AC：Legacy 撰寫報告的規則 R1 ～ R21 逐條決定沿用、修正或捨棄，並寫成可測試的敘述。
- [ ] **P07-02 編輯器（網頁資產）**（Sub·W1｜`max`｜依賴：P07-01、P01-10）
  - 內容：格式功能（粗體、斜體、底線、刪除線、色彩、字級、清單、縮排、引文、連結、內嵌圖片、基本表格、程式碼、分隔線、對齊、清除格式）、具型別節點（簽名、原信引文區塊、轉寄標頭、範本變數）、貼上管線、圖片拖放、純文字模式、HTML 與純文字序列化器。
  - AC：序列化器與貼上樣本（Word、Excel、Gmail、Outlook）的單元測試；組字模擬測試；回覆與轉寄保留原信內嵌圖片。
- [ ] **P07-03 編輯器主機與橋接**（Sub·W1｜`xhigh`｜依賴：P07-01）
  - 內容：受信任設定檔的 WebView2 編輯器主機、帶工作階段與修訂編號的訊息橋接、焦點交接、拼字檢查語言、右鍵選單、主題 tokens、由命令系統下發的快捷鍵。
  - AC：橋接契約測試；端對端測試輸入後可取回文件；關閉視窗或切換主機時不重複註冊事件、不遺失內容。
- [ ] **P07-04 草稿領域與推導規則**（Sub·W1｜`xhigh`｜依賴：P07-01）
  - 內容：新信、回覆、全部回覆、轉寄、以附件轉寄、`mailto:`、再次寄送的草稿建立規則；主旨前綴（含常見的在地化前綴）；寄件身分與別名選擇；在地化的引文標頭；完整的 References 鏈；Message-ID 產生；未修改草稿的判定。
  - AC：規則的表格化測試；`mailto:` 解析測試。
- [ ] **P07-05 草稿儲存與遠端同步**（Sub·W2｜`max`｜依賴：P07-04、P03-03、P06-04）
  - 內容：本機修訂與自動儲存、當機復原、同步到伺服器草稿資料夾、其他用戶端修改時保留衝突副本、附件暫存與大小限制、未修改草稿在關閉時丟棄。
  - AC：編輯中強制終止後可取回最後內容；兩端同時修改同一草稿時兩個版本都可找回（M15）；遠端變更不覆蓋使用者正在編輯的欄位。
- [ ] **P07-06 收件者編輯器**（Sub·W2｜`xhigh`｜依賴：P02-04、P04-08）
  - 內容：地址 token、貼上多地址的解析、驗證、欄位間拖曳、鍵盤編修、依往來頻率排名的自動完成（去重）、輸入法相容、UI Automation 支援。
  - AC：控制項測試涵蓋斷詞、解析、去重與跨欄位唯一；端對端測試以鍵盤與貼上操作。
- [ ] **P07-07 撰寫介面**（Sub·W3｜`xhigh`｜依賴：P07-03、P07-04、P07-06）
  - 內容：撰寫檢視（閱讀區內嵌回覆與獨立視窗共用）、寄件身分選擇、副本與密件副本的展開、主旨顯示規則、格式工具列、附件清單（加入、移除、進度、拖放與貼上檔案）、本機與遠端分開顯示的保存狀態、丟棄、彈出為獨立視窗。
  - AC：多帳號時不猜測寄件帳號；已有值的副本欄位一定可見；端對端測試完成回覆草稿的建立、編輯、關閉與重開。
- [ ] **P07-08 簽名、寄件身分與範本**（Sub·W4｜`high`｜依賴：P07-02、P07-07）
  - 內容：每個帳號的多個寄件身分與別名、簽名（每身分預設、內嵌圖片）、範本（主旨與內容、變數填值、管理介面）。
  - AC：切換寄件身分時自動換成該身分的預設簽名且不破壞內文；範本不改變收件者、身分與附件。
- [ ] **P07-09 草稿清單與復原入口**（Sub·W3｜`medium`｜依賴：P07-05）
  - 內容：跨帳號的草稿檢視、開啟與刪除、衝突標示、當機後的復原提示。
  - AC：草稿計數正確；衝突草稿可分別開啟。
- [ ] **P07-10 撰寫旅程驗收與視覺審查**（Main｜`xhigh`｜依賴：P07-02 ～ P07-09）
  - 內容：中文輸入法、Excel 表格貼上、長檔名附件的實測（U02）；撰寫畫面截圖審查；當機復原示範。
  - AC：輸入法不吃字不重複；表格與附件合理保存；截圖審查通過。
- [ ] **P07-11 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Web,Integration,E2E` 通過。
- [ ] M15 與 U02 已驗證；草稿可在本機與測試伺服器的草稿資料夾之間同步。
- [ ] 新信、回覆、全部回覆、轉寄的欄位與引文符合規格。
- **Status:** pending

### Phase 8: 寄送與待寄匣

- **里程碑：** M1　**前置：** Phase 7
- **目標：** 實作可靠寄送：凍結快照、提交與寄件副本兩組狀態機、送出前倒數、延後寄送、待寄匣與異常處理。完成後達成 M1（可日常收寄信）。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-08-send-outbox.md`（尚未建立）
- **需要使用者協助：** P08-09 需要以真實帳號寄信到指定的測試收件者。

- [ ] **P08-01 寄送設計定稿**（Main｜`max`｜依賴：—）
  - 內容：提交與寄件副本的狀態轉移表與當機規則、快照格式、各供應者的寄件副本政策、本機排程設計、待寄匣的狀態用語與合法動作表、錯誤分類。
  - AC：每個狀態都有進入條件、離開條件與使用者可採取的動作；Legacy 寄送風險逐項有對策。
- [ ] **P08-02 MIME 組裝與快照**（Sub·W1｜`xhigh`｜依賴：P07-02、P07-04）
  - 內容：以 MimeKit 組裝 alternative、related、mixed 結構；內嵌圖片、Unicode 檔名附件、標頭；密件副本只存在於信封；不可變的快照儲存（MIME 位元組、信封收件者、寄件身分、設定版本）；依 ADR-0006 第 21、23 點，快照為規範形式，Message-ID 以寄件者網域自行產生。
  - AC：黃金樣本測試；密件副本不外洩、多附件與內嵌圖片與中文檔名完整（M13）。
- [ ] **P08-03 提交狀態機**（Sub·W1｜`max`｜依賴：P08-01）
  - 內容：狀態機與持久化、當機復原（提交中重啟進入結果待確認）、取消語意、提交前的身分與帳號有效性檢查。
  - AC：狀態轉移的窮舉測試；排程後停用身分或更換登入設定時轉為需要處理，不改用其他身分（M21）。
- [ ] **P08-04 SMTP 傳輸**（Sub·W2｜`xhigh`｜依賴：P08-03、P01-05）
  - 內容：連線與驗證、任一收件者被拒即在傳送內容前中止、結果對應（已接受、結果不明、可重試、永久失敗）、逾時設定；依 ADR-0006 第 23 點設定 `LocalDomain`，不送出電腦名稱。
  - AC：以可編寫行為的 SMTP 伺服器驗證連線前、收件者階段、內容傳送後斷線的分類都正確，結果不明時不自動重送（M10）。
- [ ] **P08-05 寄件副本**（Sub·W2｜`xhigh`｜依賴：P08-03、P06-04）
  - 內容：寄件副本狀態機；Gmail 不額外保存；其他供應者先查詢伺服器是否已保存再附加；清除晚到的重複副本；明確失敗只重試副本；結果不明先核對。
  - AC：伺服器已接受但副本失敗或回覆遺失時不重送郵件（M11）；Gmail 不產生重複的寄件副本（M12）。
- [ ] **P08-06 本機排程服務**（Sub·W1｜`xhigh`｜依賴：P03-02）
  - 內容：持久化排程（可注入時間來源）：送出前倒數、延後寄送、錯過排程的偵測、供提醒功能使用的掛點。
  - AC：以時間推移測試驗證；睡眠或關機跨過排程時間時標為已錯過並等待使用者處理（M16 的寄送部分）。
- [ ] **P08-07 寄送介面**（Sub·W3｜`xhigh`｜依賴：P08-03、P08-06、P07-07）
  - 內容：送出前檢查（阻擋與警告）、附件仍在加入時的等待、可聚焦的倒數通知與立即送出、延後寄送選擇器、寄送並封存、送出後對原信標記已回覆或已轉寄。
  - AC：端對端測試經測試伺服器寄出並收到；倒數尾端取消以服務結果為準，畫面不會顯示已取消卻仍寄出。
- [ ] **P08-08 待寄匣與異常處理**（Sub·W3｜`high`｜依賴：P08-03、P08-05）
  - 內容：待寄匣檢視（等待、排程、需要處理、完成）、提交與副本分列呈現、依狀態提供合法動作（核對、人工確認、重試副本、返回草稿並提示重複寄送風險）、還原暫停旗標的預留。
  - AC：每個狀態的可用動作有 ViewModel 測試；結果待確認的流程有端對端測試；不存在不分狀態的全部重送。
- [ ] **P08-09 實帳寄送驗證**（Main｜`xhigh`｜依賴：P08-02 ～ P08-08）
  - 內容：以真實 Gmail 帳號寄到測試收件者，確認寄件副本不重複；更新 `docs/PROVIDER_MATRIX.md`。
  - AC：證據記錄在案；無法執行時標為待環境驗證。
- [ ] **P08-10 M1 里程碑驗收**（Main｜`xhigh`｜依賴：全部）
  - 內容：J01 ～ J05 與 J07 的端對端走查；UI/UX 建議書列出的資料與狀態斷言中適用的項目逐條核對；效能快照；更新功能矩陣。
  - AC：一封測試信從伺服器進來、顯示、回覆、送出並核對，原件未被修改；當機可找回草稿。
- [ ] **P08-11 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Web,Integration,E2E` 通過。
- [ ] M10、M11、M12、M13、M16（寄送部分）、M21 已驗證並對應到測試。
- [ ] 功能矩陣中屬於 M1 的項目全部完成或有明確的待環境驗證註記。
- **Status:** pending

### Phase 9: 搜尋

- **里程碑：** R1　**前置：** Phase 6
- **目標：** 提供在工作區內完成的搜尋：查詢語言、本機全文索引（含中文）、遠端補查、涵蓋範圍提示、儲存搜尋，以及離開搜尋時回到原位置。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-09-search.md`（尚未建立）

- [ ] **P09-01 搜尋設計定稿**（Main｜`xhigh`｜依賴：—）
  - 內容：查詢語言規格（沿用 Legacy 語法並修正否定優先序、支援前置減號與更多欄位）、語法樹、本機查詢規劃、涵蓋範圍模型、遠端搜尋策略、介面規格（範圍 chip、建議、返回原位）。
  - AC：語法規格含每個運算子在本機與遠端的支援對照；Legacy 搜尋的已知缺陷逐項有對策。
- [ ] **P09-02 查詢語言與規劃**（Sub·W1｜`xhigh`｜依賴：P09-01）
  - 內容：解析器、語法樹、轉成 FTS 與結構化條件的查詢計畫；中文三字以上走 trigram，一到二字走縮小範圍後的補查。
  - AC：語法的表格化測試；附件條件使用可索引欄位。
- [ ] **P09-03 索引管線**（Sub·W1｜`high`｜依賴：P03-08、P05-02）
  - 內容：由消毒後的內容抽取文字、內文到達時增量索引、附件檔名、重建工具、記錄哪些郵件的內文已索引。
  - AC：長主旨、兩字姓名、英文技術詞、混合標點的查詢測試；涵蓋範圍數字正確。
- [ ] **P09-04 遠端搜尋**（Sub·W1｜`xhigh`｜依賴：P04-04）
  - 內容：轉成 IMAP SEARCH 或 Gmail 原生查詢、把命中的郵件抓回本機後由本機查詢產生結果、取消、分批與上限。
  - AC：對測試伺服器的整合測試；Gmail 以重播測試覆蓋；遠端與本機語意差異有標示。
- [ ] **P09-05 搜尋介面**（Sub·W2｜`xhigh`｜依賴：P09-02、P02-08）
  - 內容：搜尋欄的範圍 chip 與可移除的條件 token、建議（聯絡人、資料夾、運算子、最近搜尋）、結果沿用清單與閱讀區並標示命中、各種狀態（無結果、內文未下載、短詞補查中、遠端搜尋中）、一鍵擴大到垃圾桶與垃圾郵件、儲存搜尋、離開時還原原檢視的游標與選取與捲動、Esc 優先序。
  - AC：J03 端對端測試；切換範圍時過期結果不倒灌（ViewModel 測試）；組字期間不送出半完成的查詢。
- [ ] **P09-06 信內尋找**（Sub·W2｜`medium`｜依賴：P05-03）
  - 內容：在目前討論串內尋找文字，與閱讀頁橋接。
  - AC：可在展開的郵件間前後跳轉並標示命中。
- [ ] **P09-07 效能驗收**（Main｜`high`｜依賴：P09-02 ～ P09-06）
  - 內容：一萬與十萬封資料下的搜尋時間（冷、暖、短詞、取消、切換範圍）。
  - AC：已索引搜尋的 p95 有量測紀錄並與目標比較；短詞查詢超出預算時標示未完成而非無結果。
- [ ] **P09-08 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Integration,E2E,Perf` 通過。
- [ ] J03 可完整操作；搜尋結果說明本機涵蓋範圍。
- [ ] 中文一到二字與三字以上查詢都能找回應命中的郵件（O06 的原文部分）。
- **Status:** pending

### Phase 10: 規則、稍後處理、提醒與聯絡人

- **里程碑：** R1　**前置：** Phase 8、Phase 9
- **目標：** 補齊日常生產力功能：來信規則、稍後處理、未回覆提醒、本機聯絡人、會議邀請卡片與回覆、退訂與安全提示。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-10-rules-snooze-contacts.md`（尚未建立）

- [ ] **P10-01 設計定稿**（Main｜`high`｜依賴：—）
  - 內容：規則模型與執行語意、稍後處理與提醒的本機狀態模型、聯絡人範圍、會議邀請的最小功能集合、各功能的介面規格。
  - AC：每項功能明確標示「僅存在於此電腦」的範圍與限制。
- [ ] **P10-02 規則引擎**（Sub·W1｜`xhigh`｜依賴：P10-01）
  - 內容：條件（寄件者、收件者、主旨、內文純文字、附件）與動作（已讀、星號、搬移、標籤、封存、丟垃圾桶）、全部或任一比對、每帳號有序執行、停止處理後續規則、只套用於新到達的郵件、內文尚未取得時記為待評估、規則版本與已處理紀錄、正規表示式逾時、失敗時停用並說明原因、模擬執行。
  - AC：規則的表格化測試；重試不會重複搬移；首次大量歷史同步不自動搬動信箱。
- [ ] **P10-03 規則介面**（Sub·W2｜`high`｜依賴：P10-02）
  - 內容：規則清單與排序、條件與動作編輯器、模擬執行預覽、對資料夾重跑（進度與取消）、停用原因呈現。
  - AC：端對端測試建立規則並對新到郵件生效；模擬執行不產生任何遠端變更。
- [ ] **P10-04 稍後處理**（Sub·W1｜`xhigh`｜依賴：P08-06）
  - 內容：本機稍後處理狀態（從收件匣與統一收件匣隱藏，仍可在稍後處理、全部郵件與搜尋找到）、到期或收到新回覆時喚回、時間預設與日期選擇、未讀徽章的計數定義、錯過時間的處理。
  - AC：到期與新回覆的喚回規則以時間推移測試驗證（M16 的稍後處理部分）；徽章數與檢視一致。
- [ ] **P10-05 未回覆提醒**（Sub·W2｜`high`｜依賴：P08-06、P08-07）
  - 內容：寄送時設定提醒、期限內無回覆則提醒並把討論串帶回、收到回覆自動取消、提醒檢視。
  - AC：時間推移測試；取消提醒與清除通知是兩個不同動作。
- [ ] **P10-06 本機聯絡人**（Sub·W1｜`high`｜依賴：P04-08）
  - 內容：聯絡人檢視（往來擷取與手動編輯）、詳情與近期往來討論串、新增／編輯／刪除、基本 vCard 匯入匯出、與收件者自動完成整合。
  - AC：vCard 往返測試；介面明示為本機範圍，不暗示雲端雙向同步。
- [ ] **P10-07 會議邀請卡片與回覆**（Sub·W2｜`xhigh`｜依賴：P05-07、P08-07）
  - 內容：偵測並解析郵件中的邀請（請求、取消、回覆）、以卡片顯示時間（含時區）、地點、主辦人與與會者、接受／暫定／拒絕並寄出回覆給主辦人、在本機記住答案、同一邀請有較新版本時提示；匯出為行事曆檔交給外部程式。
  - AC：樣本邀請（含時區、全天、重複、取消）的解析測試；回覆郵件的內容與收件者正確；不宣稱已寫入任何行事曆。
- [ ] **P10-08 退訂與安全提示**（Sub·W1｜`medium`｜依賴：P05-02）
  - 內容：退訂（一鍵退訂不帶 Cookie 不跟隨轉址、其次郵件、其次網頁）、回覆地址網域與寄件者不同的警示、連結文字與實際網址不符的警示。
  - AC：規則測試；警示檢查討論串內所有郵件。
- [ ] **P10-09 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Integration,E2E` 通過。
- [ ] M16 完整驗證；規則、稍後處理、提醒在應用程式重啟後狀態正確。
- [ ] 功能矩陣中對應的項目完成。
- **Status:** pending

### Phase 11: AI 核心與助手

- **里程碑：** R1　**前置：** Phase 8
- **目標：** 落實 ADR-0008：多供應者與多模型設定、AI 任務閘道、閱讀與撰寫助手，並以情境測試證明來源綁定、未完整狀態與信任邊界都正確。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-11-ai-core.md`（尚未建立）
- **需要使用者協助：** P11-10 的真實端點驗證需要一組 API 金鑰或可用的本機模型端點。

- [ ] **P11-01 AI 設計定稿**（Main｜`max`｜依賴：—）
  - 內容：先載入 `claude-api` skill 並閱讀其 C# 文件；在 SPEC 定稿 AI 閘道、任務狀態、三層設定、提示詞範本與版本、不可信內容的隔離方式、摘要輸出結構、確定性的後處理、快取鍵與生命週期、資料外傳的同意流程、費用與預算；更新 ADR-0008 的狀態。
  - AC：A01 ～ A08 逐項對應到設計；Legacy AI 報告的缺陷（失敗靜默、快取鍵不含內容、未經同意的大型下載、權杖明文）逐項有對策。
- [ ] **P11-02 設定模型與 AI 閘道**（Sub·W1｜`max`｜依賴：P11-01）
  - 內容：供應者、模型設定檔、郵件動作的模型與儲存；任務狀態機與持久化；互動與背景兩級的優先佇列、並行上限、取消、分段逾時、依伺服器指示的有限重試、每日與每月預算；以來源、內容雜湊、提示詞版本、供應者與模型為鍵的結果快取；把失敗原因帶回介面。
  - AC：狀態轉移與預算的單元測試；郵件或帳號刪除時對應的 AI 快取一併刪除；費用未知時不顯示為零。
- [ ] **P11-03 Anthropic 配接器**（Sub·W1｜`xhigh`｜依賴：P11-01）
  - 內容：使用官方 SDK：串流、推理強度設定、結構化輸出、拒絕與各種結束原因、用量、token 計數；不送出該模型不接受的參數。
  - AC：以本機假端點測試串流、截斷、拒絕、錯誤碼；程式中的型別與方法名稱都出自官方文件。
- [ ] **P11-04 OpenAI 相容與 Ollama 配接器**（Sub·W1｜`xhigh`｜依賴：P11-01）
  - 內容：依模型設定檔送出參數；串流解析（UTF-8 跨區塊、兩種換行、多行資料、空增量、結束標記、中途錯誤）；模型清單為選用；不支援結構化輸出時改用「提示加驗證加重試一次」；端點與路徑組合；轉址與來源政策；本機回送位址可用明文。
  - AC：模型清單不支援時仍可手動填模型（A01）；不支援結構化輸出、用量或 token 欄位差異時行為正確且錯誤可理解（A02）；跨區塊文字不損壞、取消與斷線狀態正確（A03）；端點失敗、網址改變或跨來源轉址時不外傳到另一服務（A07）。
- [ ] **P11-05 輸入建構與後處理**（Sub·W2｜`xhigh`｜依賴：P11-02、P05-02）
  - 內容：由未經顯示轉換的閱讀模型抽取文字；單封、選取文字、整串三種範圍；不可信內容的圍欄與清洗；長討論串逐封處理再彙整並保存來源識別；實際送出內容的預覽模型；附件預設不送；確定性的後處理（值必須出現在原文、日期與金額解析、列舉對齊）與引用驗證。
  - AC：超長、部分未下載、分段失敗、任務建立後才到的新回信都標示為未完整或快照外（A05）；捏造的來源與期限被標示，未知值不自動建立任何項目（A06）。
- [ ] **P11-06 AI 設定介面**（Sub·W2｜`high`｜依賴：P11-02）
  - 內容：供應者（Claude、OpenAI 相容、Ollama 範本）、模型設定檔、各動作的預設模型、預算、逐功能開關與「哪些功能會把什麼送到哪裡」的總覽、使用固定無敏感文字的連線測試、清除 AI 快取。
  - AC：金鑰只存在機密儲存；連線測試不使用任何郵件內容；沒有設定 AI 時其餘功能完整可用。
- [ ] **P11-07 閱讀助手**（Sub·W3｜`xhigh`｜依賴：P11-02、P11-05、P05-07）
  - 內容：閱讀區的行內助手卡片與側邊面板；摘要單封與整串（重點、對方的要求、是否需要我處理）、翻譯（對照呈現、本機語言偵測決定是否提示）、擷取待辦、建議回覆、針對此討論串提問；模型選擇；來源摘要；串流呈現（消毒後的 Markdown）；各種狀態；複製、重試、加入草稿、建立提醒（提案後確認）。
  - AC：切換郵件後舊結果不套到新郵件；部分結果標示未完整；輸出中的網址不自動開啟、遠端圖片不載入（A08 的閱讀部分）。
- [ ] **P11-08 撰寫助手**（Sub·W3｜`xhigh`｜依賴：P11-02、P07-07）
  - 內容：依指示起草、改寫選取文字（潤飾、精簡、擴寫、語氣、翻譯、文法修正）、主旨建議；採用前以差異比較呈現並再次核對草稿修訂；組字期間不套用任何裝飾。
  - AC：草稿在產生建議後變更時不覆寫新內容（A08 的草稿部分）；任何路徑都不會自動寄出或變更收件者與寄件身分。
- [ ] **P11-09 自訂動作**（Sub·W3｜`medium`｜依賴：P11-02）
  - 內容：使用者自訂的提示詞範本（範圍與輸出類型），沿用同一套任務、權限與結果機制。
  - AC：自訂動作無法取得任何工具或擴張權限。
- [ ] **P11-10 AI 情境驗收**（Main｜`xhigh`｜依賴：P11-02 ～ P11-09）
  - 內容：以夾帶惡意指令的郵件驗證沒有對應的權限與副作用（A04）；A01 ～ A08 全數走查；以真實端點或本機模型做煙霧測試；助手畫面截圖審查。
  - AC：A01 ～ A08 全部通過並對應到測試；真實端點無法驗證時標為待環境驗證。
- [ ] **P11-11 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Web,Integration,E2E` 通過。
- [ ] A01 ～ A08 已驗證並對應到測試。
- [ ] J06 可完整操作；每次外傳前都能檢視實際送出的內容、端點與模型。
- **Status:** pending

### Phase 12: AI 進階：智慧信箱與 MCP

- **里程碑：** R1　**前置：** Phase 9、Phase 11
- **目標：** 在同一個權限核心上提供需要查找信箱的助手、自然語言搜尋、選用的智慧整理，以及讓外部代理使用信箱的 MCP 伺服器；所有寫入都只以提案呈現並由使用者確認。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-12-ai-advanced-mcp.md`（尚未建立）

- [ ] **P12-01 設計定稿**（Main｜`max`｜依賴：—）
  - 內容：工具面、信箱存取政策（唯讀、整理、草稿、寄送四級；帳號與資料夾範圍；排除優先）、提案與確認模型、MCP 伺服器的傳輸與權杖、稽核；新增 ADR 記錄代理工具與權限模型。
  - AC：Legacy MCP 報告的缺口（寄信無逐次確認、權杖明文、回傳內容未標示不可信、無設定時全部開放）逐項有對策。
- [ ] **P12-02 信箱存取政策與工具**（Sub·W1｜`xhigh`｜依賴：P12-01、P09-02）
  - 內容：存取政策、輸出序列化閘門（預設純文字並加上不可信標記）、持久化稽核；唯讀工具（帳號、資料夾、搜尋、計數、討論串與郵件、附件中繼資料與文字、身分、聯絡人）；提案工具（建立草稿、回覆草稿、封存、搬移、標籤、已讀與星號、稍後處理）。
  - AC：未授權與不存在回傳相同訊息；批次中任一被擋即整批拒絕；預設不開放任何帳號。
- [ ] **P12-03 提案與確認流程**（Sub·W1｜`high`｜依賴：P12-01、P06-06）
  - 內容：提案實體與檢視（列出受影響的郵件與動作）、確認後經既有命令執行並可復原、整理類可選擇在本次對話內記住、寄送一律以草稿交給使用者。
  - AC：沒有任何程式路徑可以略過確認直接造成副作用（測試證明）。
- [ ] **P12-04 「詢問信箱」助手**（Sub·W2｜`xhigh`｜依賴：P12-02、P11-02）
  - 內容：本機執行的代理迴圈、對話介面（顯示工具呼叫軌跡與連回郵件的引用）、步數與預算上限、取消。
  - AC：回答中的引用都可開啟對應郵件；夾帶指令的郵件無法讓助手洩漏其他郵件或執行未確認的動作。
- [ ] **P12-05 自然語言搜尋**（Sub·W2｜`high`｜依賴：P09-05、P11-02）
  - 內容：把自然語言描述轉成查詢條件，以可編輯的條件 chip 呈現後才執行。
  - AC：轉換結果一定可被查詢解析器接受；使用者可在執行前修改。
- [ ] **P12-06 智慧整理（選用）**（Sub·W2｜`xhigh`｜依賴：P11-02、P11-05）
  - 內容：預設關閉、逐帳號啟用並設定預算：清單中的一句話重點與需要處理提示（只顯示快取）、結構化擷取卡片（包裹、收據、訂位；結構化標記優先，模型其次，並套用幻覺過濾）、由摘要彙整的每日簡報。
  - AC：未啟用時不產生任何背景外傳；啟用後受預算限制；不自動搬動或標記郵件。
- [ ] **P12-07 MCP 伺服器**（Sub·W3｜`xhigh`｜依賴：P12-02、P12-03）
  - 內容：以官方 SDK 實作本機 HTTP（只綁回送位址、驗證主機標頭、權杖存於機密儲存、請求大小上限）與內建的標準輸入輸出模式；設定介面（啟用、等級、帳號與資料夾、稽核檢視、外部用戶端的設定協助且不把權杖寫入第三方設定檔）；整理類以上只產生待確認的提案。
  - AC：預設關閉；以一個 MCP 用戶端實測連線、搜尋、讀信、建立草稿；寄送類呼叫只會留下草稿。
- [ ] **P12-08 紅隊驗收**（Main｜`xhigh`｜依賴：P12-02 ～ P12-07）
  - 內容：以要求外洩、寄信、刪除的惡意郵件測試助手與 MCP 伺服器；檢查稽核紀錄。
  - AC：零未確認的副作用、零越權讀取；結果記錄在驗證文件。
- [ ] **P12-09 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Integration,E2E` 通過。
- [ ] 紅隊情境全數通過；MCP 用戶端互通實測完成。
- [ ] 所有背景式智慧功能預設關閉，啟用路徑有清楚的資料外傳說明。
- **Status:** pending

### Phase 13: OpenCC 台灣繁體顯示

- **里程碑：** R1　**前置：** Phase 9
- **目標：** 提供可關閉、可追溯、不影響收寄信的簡體轉台灣繁體顯示，並讓簡體原詞與台灣用語都能搜尋到同一封郵件。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-13-opencc.md`（尚未建立）

- [ ] **P13-01 選型與設計定稿**（Main｜`xhigh`｜依賴：—）
  - 內容：新增 ADR：比較官方 OpenCC 原生函式庫（由釘選的原始碼與字典自行建置）與受管理實作的轉換一致性、封裝成本與維護性後定案；顯示政策的優先序、快取鍵、保護詞、搜尋正規化。
  - AC：以官方命令列工具的輸出作為黃金樣本比較候選方案，結論有數據支持。
- [ ] **P13-02 轉換引擎封裝**（Sub·W1｜`xhigh`｜依賴：P13-01）
  - 內容：依定案方案封裝轉換器（原生方案包含建置指令稿、來源與字典雜湊、安全的控制代碼管理與序列化呼叫）；錯誤時回退原文並回報可診斷的狀態。
  - AC：黃金樣本測試；中文使用者名稱與安裝路徑、缺字典、錯誤架構下可正常載入或回退原文且不阻斷收寄信（O04）。
- [ ] **P13-03 顯示管線整合**（Sub·W2｜`xhigh`｜依賴：P13-02、P05-02）
  - 內容：三種模式（不轉換、台灣字形、台灣字形與常用詞彙）；主旨、清單摘要、閱讀內文（只處理允許的文字節點）、搜尋摘要與通知使用同一政策；優先序為單封檢視、帳號覆寫、全域設定；單封原文切換；複製原文與複製顯示文字；保留段落的純文字閱讀模式；回覆與轉寄預設沿用原文。
  - AC：三種模式切換後各處顯示一致且原件雜湊不變（O01）；網址、內嵌資源、標記、樣式與程式碼不被改動（O02）；跨行內標籤的詞彙限制有記錄，純文字模式可整段轉換（O03）。
- [ ] **P13-04 快取與搜尋正規化**（Sub·W2｜`high`｜依賴：P13-02、P09-03）
  - 內容：衍生內容快取鍵納入引擎、字典與保護詞版本；全文索引的原始欄位與正規化欄位；查詢同時比對兩者並去重；版本不一致時的處理與重建。
  - AC：字典或保護詞升級後快取失效、索引可重建且不重複轉換（O05）；簡體詞、台灣詞與一到二字查詢都找得到應命中的郵件（O06）。
- [ ] **P13-05 設定與保護詞**（Sub·W3｜`medium`｜依賴：P13-03）
  - 內容：首次設定時的模式選擇、全域與帳號覆寫、保護詞清單與版本。
  - AC：保護詞變更立即反映在顯示與搜尋。
- [ ] **P13-06 驗收**（Main｜`high`｜依賴：P13-02 ～ P13-05）
  - 內容：O01 ～ O07 全數走查（O07 的解碼部分已在 Phase 4 驗證，此處驗證解碼後的轉換）；畫面截圖審查。
  - AC：全部通過並對應到測試。
- [ ] **P13-07 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,E2E` 通過。
- [ ] O01 ～ O07 已驗證並對應到測試。
- [ ] 關閉轉換時，行為與未安裝此功能完全相同。
- **Status:** pending

### Phase 14: Windows 整合與多視窗

- **里程碑：** R1　**前置：** Phase 8
- **目標：** 讓 MailDesk 成為完整的 Windows 桌面應用：通知、系統匣、工作列、`mailto:`、開機啟動、多視窗狀態、列印、附件預覽、EML 匯入匯出與本機封存。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-14-windows-integration.md`（尚未建立）

- [ ] **P14-01 設計定稿**（Main｜`high`｜依賴：—）
  - 內容：通知政策（哪些郵件通知、合併規則、動作、隱私選項、系統勿擾）、系統匣行為、啟動路由（單一執行個體、`mailto:`、檔案）、視窗狀態模型、列印與預覽的安全政策、本機封存模型。
  - AC：Legacy 系統整合報告列為必須保留的行為逐項有對應；權宜實作逐項有替代作法。
- [ ] **P14-02 通知**（Sub·W1｜`xhigh`｜依賴：P14-01）
  - 內容：新郵件通知（只通知啟動後新到、在收件匣、未讀、非自己寄出的郵件；多封合併）、動作按鈕（標為已讀、封存、開啟）、讀取後移除、隱藏主旨與內文的隱私選項、逐帳號設定、音效開關、遵守系統勿擾。
  - AC：通知動作經既有命令執行並可復原；通知文字套用與清單相同的顯示政策；全部文字已在地化。
- [ ] **P14-03 系統匣、工作列與啟動**（Sub·W1｜`high`｜依賴：P14-01）
  - 內容：系統匣圖示與選單、關閉主視窗縮到系統匣的設定、依 DPI 繪製的工作列未讀徽章與計數定義、跳躍清單、開機啟動（需使用者明確勾選）、睡眠喚醒後立即同步。
  - AC：關閉主視窗後同步持續；完全結束後背景工作全部停止；開機啟動預設關閉。
- [ ] **P14-04 啟動路由與預設郵件程式**（Sub·W1｜`xhigh`｜依賴：P01-11、P07-04）
  - 內容：第二次啟動的參數轉送與路由；`mailto:` 解析（視為不可信，不接受夾帶本機檔案的參數）；開啟 EML 檔；尚無帳號時排隊而不丟棄；每使用者的郵件處理程式註冊並引導到系統的預設應用程式設定；解除安裝時清除註冊。
  - AC：`mailto:` 的表格化解析測試；端對端測試從命令列觸發撰寫視窗。
- [ ] **P14-05 多視窗狀態**（Sub·W2｜`high`｜依賴：P05-08、P07-07）
  - 內容：閱讀與撰寫視窗依類型記住大小與位置、還原前檢查仍在可見螢幕內、關閉後的焦點返回規則。
  - AC：開啟多個閱讀與撰寫視窗後仍只有一個同步與寄送協調者（測試證明）；螢幕配置改變後視窗不會出現在可見範圍外。
- [ ] **P14-06 列印與附件預覽**（Sub·W2｜`high`｜依賴：P05-04）
  - 內容：以安全渲染服務產生列印文件、列印與另存 PDF；圖片、PDF、文字類附件的沙箱預覽；Office 文件不啟用巨集，交給外部程式或只顯示抽取的文字。
  - AC：列印與預覽的請求政策與主閱讀區相同（測試證明，U04 的列印與預覽部分）。
- [ ] **P14-07 EML 匯入匯出與本機封存**（Sub·W2｜`xhigh`｜依賴：P04-09、P03-03）
  - 內容：檢視原始郵件與標頭；單封匯出 EML（先補抓完整原始內容，離線缺件時說明）；資料夾匯出為 EML 或 mbox（進度與取消）；匯入 EML 到本機封存帳號（不建立假的遠端識別、不參與遠端對帳、不自動上傳）；明確執行才上傳到帳號。
  - AC：匯入後進行遠端同步，本機郵件不被誤刪、不被上傳（M20）；未下載完整內容時不會把重新拼裝的內容標成原始郵件。
- [ ] **P14-08 驗收**（Main｜`high`｜依賴：P14-02 ～ P14-07）
  - 內容：通知、系統匣、`mailto:` 的實機走查；可用的縮放比例下的版面檢查（U03，無法取得的螢幕組合標為待環境驗證）；U04 全項。
  - AC：走查結果與截圖記錄在案。
- [ ] **P14-09 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Integration,E2E` 通過。
- [ ] M20、U04 已驗證；U03 在可取得的環境完成並列出未驗項目。
- [ ] 功能矩陣的 F19、F20、F23、F24 完成。
- **Status:** pending

### Phase 15: 設定中心、診斷與備份還原

- **里程碑：** R1　**前置：** Phase 10 ～ 14
- **目標：** 把所有設定集中到一致的設定中心，提供需要處理的集中檢視、診斷、快取管理，以及不會造成重複寄送或遠端副作用的備份與還原。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-15-settings-maintenance.md`（尚未建立）

- [ ] **P15-01 設計定稿**（Main｜`high`｜依賴：—）
  - 內容：設定中心的資訊架構；Legacy 設定鍵逐項決定保留、改名或捨棄的對照表；診斷模型；備份格式與還原後暫停的狀態機；快取政策。
  - AC：對照表涵蓋 Legacy 報告列出的所有設定鍵。
- [ ] **P15-02 設定中心**（Sub·W1｜`high`｜依賴：P15-01）
  - 內容：左側分類加搜尋的設定外框；一般、帳號與寄件身分、外觀與版面、閱讀與中文顯示、撰寫與寄送、通知與提醒、快捷鍵（搜尋、依作用域分類、衝突檢查、恢復預設）、規則、AI、資料與維護、關於。
  - AC：先前各 Phase 的設定都可在此找到；變更即時生效且不需要套用按鈕；全部選項有說明文字。
- [ ] **P15-03 需要處理中心**（Sub·W1｜`high`｜依賴：P06-08、P08-08）
  - 內容：彙整帳號錯誤、失敗的操作、待寄匣異常、錯過的排程、被停用的規則、未完整的 AI 任務；以實體識別去重；深連結到對應位置與合法動作。
  - AC：同一問題重新整理後不重複出現；每個項目都能導向正確的處理動作。
- [ ] **P15-04 診斷與健康檢查**（Sub·W1｜`medium`｜依賴：P15-01）
  - 內容：健康檢查（瀏覽器元件、資料庫完整性、索引狀態、帳號連線）、遮罩後的診斷匯出、限時自動關閉的詳細記錄。
  - AC：診斷匯出不含機密、內文與完整提示詞（U06 的診斷部分）。
- [ ] **P15-05 備份與還原**（Sub·W2｜`xhigh`｜依賴：P15-01、P08-03）
  - 內容：備份設定與不可重建的資料（草稿、待寄快照、規則、範本、提醒、聯絡人、AI 自訂動作、保護詞），可選擇包含已下載郵件的完整快照；使用資料庫的一致性備份並建立內容檔案清單；不含機密；還原到新的設定檔後暫停同步、規則、遠端寫入與所有寄送，待寄項目進入暫停，經使用者核對後才恢復。
  - AC：同一份備份重複還原兩次，沒有任何新增的郵件副作用（M18）；明文內容與完整性說明正確（U06 的備份部分）。
- [ ] **P15-06 快取與帳號資料管理**（Sub·W2｜`high`｜依賴：P15-01）
  - 內容：快取用量檢視與清除（衍生內容、超出政策的內文、AI 快取）、索引重建、移除帳號前列出受影響的草稿與待寄項目。
  - AC：清除快取不影響草稿與待寄內容；移除帳號不刪除其他帳號仍使用的共用設定。
- [ ] **P15-07 驗收**（Main｜`high`｜依賴：P15-02 ～ P15-06）
  - 內容：J08 走查；M18、M19、U06 驗證；設定對照表逐項核對。
  - AC：全部通過並記錄。
- [ ] **P15-08 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Integration,E2E` 通過。
- [ ] M18、U06 已驗證並對應到測試；J08 可完整操作。
- [ ] 功能矩陣的 F28、F29、F42 完成。
- **Status:** pending

### Phase 16: R1 驗收：效能、無障礙、封裝與發行

- **里程碑：** R1　**前置：** Phase 1 ～ 15
- **目標：** 以量測與全情境回歸證明 R1 可交付：效能、無障礙、在地化、安全檢視、安裝與升級、文件與實作一致。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-16-r1-release.md`（尚未建立）

- [ ] **P16-01 效能驗收與調校**（Sub·W1｜`xhigh`｜依賴：—）
  - 內容：以兩個帳號共一萬封的合成資料量測冷啟動、已快取開信、已索引搜尋、同步與 AI 進行中的介面停頓、整個程序樹的記憶體與 CPU；長時間執行（含睡眠與重連）檢查連線、訂閱與視窗是否累積；針對未達標項目調校。
  - AC：冷啟動約 3 秒內可操作、開信 p95 300 毫秒內、搜尋 p95 500 毫秒內、沒有持續超過 100 毫秒的介面停頓；未達標者有分析與後續計畫。量測條件完整記錄。
- [ ] **P16-02 無障礙與鍵盤驗收**（Sub·W1｜`high`｜依賴：—）
  - 內容：UI Automation 名稱、角色與模式的稽核；主要旅程的純鍵盤走查；高對比與文字放大；修正發現的問題。
  - AC：J01 ～ J08 可只用鍵盤完成；自訂控制項都有自動化對等項；狀態不只以顏色表達。
- [ ] **P16-03 在地化完整性**（Sub·W1｜`medium`｜依賴：—）
  - 內容：台灣繁體中文與英文的完整性檢查、假語系下的截字檢查、日期時間格式。
  - AC：沒有寫死的介面文字；兩種語言下必要操作都不被截斷。
- [ ] **P16-04 安裝與更新**（Sub·W2｜`xhigh`｜依賴：—）
  - 內容：新增 ADR 決定封裝與更新機制；每使用者安裝；啟動時檢查瀏覽器元件、原生元件與 schema；升級前備份與移轉；解除安裝的清理；不帶使用者識別的更新檢查；產生第三方聲明；記錄程式碼簽章的現況與影響。
  - AC：安裝、升級（含 schema 移轉）、解除安裝都實際執行過；無法降級時有清楚說明。
- [ ] **P16-05 安全檢視**（Sub·W2｜`xhigh`｜依賴：—）
  - 內容：依威脅邊界文件與 Legacy 歷年安全修正的教訓，檢視閱讀器、編輯器、橋接、OAuth、機密、MCP、啟動路由與更新；相依套件弱點掃描；修正發現的問題。
  - AC：檢視報告逐項有結論；高風險發現全部修正並有回歸測試。
- [ ] **P16-06 文件定稿**（Sub·W2｜`medium`｜依賴：—）
  - 內容：`docs/OPERATIONS.md`（安裝、設定、備份、還原、重新授權、升級、故障處理）、`docs/PROVIDER_MATRIX.md`、`docs/THREAT_BOUNDARIES.md`、`docs/SPEC.md`、`README.md` 的最終版。
  - AC：文件描述與實際行為逐項核對一致。
- [ ] **P16-07 乾淨環境安裝驗證**（Main｜`high`｜依賴：P16-04）
  - 內容：在不含開發工具的乾淨 Windows 環境安裝、首次啟動、新增帳號、升級。
  - AC：不依賴開發機的隱含套件（U05）；環境無法取得時標為待環境驗證並說明。
- [ ] **P16-08 全情境回歸與矩陣稽核**（Main｜`xhigh`｜依賴：P16-01 ～ P16-07）
  - 內容：重跑 M、O、A、U 全部情境與 J01 ～ J08；`docs/VERIFICATION_REPORT.md` 記錄環境、結果、失敗與未驗證項目；逐項稽核功能矩陣。
  - AC：重大資料正確性問題為零；矩陣中 R1 範圍的項目全部完成或有明確的待環境驗證註記。
- [ ] **P16-09 R1 發行與交接**（Main｜`medium`｜依賴：全部）
  - 內容：版本號與發行說明、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1` 全部範圍通過。
- [ ] 驗證報告完成，所有未驗證項目都有原因與後續作法。
- [ ] 安裝包可在乾淨環境安裝並完成收寄信。
- **Status:** pending

### Phase 17: 聯絡人同步

- **里程碑：** 擴充　**前置：** Phase 16
- **目標：** 把本機聯絡人擴充為可與 CardDAV、Google、Microsoft 通訊錄雙向同步的完整聯絡人管理。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-17-contacts-sync.md`（尚未建立）
- **需要使用者協助：** 真實通訊錄的驗證需要對應帳號的授權。

- [ ] **P17-01 設計定稿**（Main｜`xhigh`｜依賴：—）
  - 內容：新增 ADR：把「收件者歷史」與「聯絡人」分成兩個模型、通訊錄來源與能力描述、多通訊錄、保留未知屬性的 vCard 寫回、唯讀來源的處理。
  - AC：Legacy 聯絡人報告的技術債逐項有對策。
- [ ] **P17-02 vCard 引擎**（Sub·W1｜`xhigh`｜依賴：P17-01）
  - 內容：vCard 3.0 與 4.0 的解析與序列化、欄位對應、只改動變更欄位的保留式寫回。
  - AC：多值屬性、版本差異、換行跳脫的往返測試；未知屬性不遺失。
- [ ] **P17-03 CardDAV 同步**（Sub·W1｜`xhigh`｜依賴：P17-01）
  - 內容：服務探索（不退回明文）、增量同步與退回比對、多通訊錄、帶版本條件的寫回與衝突處理；以容器中的測試伺服器驗證。
  - AC：新增、修改、刪除、衝突的整合測試通過；探索過程不以明文送出帳密。
- [ ] **P17-04 Google 與 Microsoft 通訊錄**（Sub·W1｜`xhigh`｜依賴：P17-01、P04-03）
  - 內容：額外授權範圍的漸進同意、各自的增量同步與寫回、群組能力差異。
  - AC：以假服務測試同步邏輯；真實帳號驗證結果記錄在案或標為待環境驗證。
- [ ] **P17-05 聯絡人管理介面**（Sub·W2｜`high`｜依賴：P17-02、P10-06）
  - 內容：清單、詳情、編輯表單（依來源限制欄位）、群組管理、搜尋、合併重複、匯入匯出。
  - AC：唯讀來源不提供無效的編輯入口並說明原因；群組可在收件者欄位展開。
- [ ] **P17-06 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Integration,E2E` 通過。
- [ ] 對測試伺服器完成雙向同步；功能矩陣的 X01 完成。
- **Status:** pending

### Phase 18: 行事曆檢視與同步

- **里程碑：** 擴充　**前置：** Phase 16
- **目標：** 建立行事曆的資料模型、時區與重複事件展開、同步與唯讀檢視，並讓會議邀請卡片能提示衝突與加入行事曆。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-18-calendar-view-sync.md`（尚未建立）

- [ ] **P18-01 設計定稿**（Main｜`max`｜依賴：—）
  - 內容：新增 ADR：保留行事曆原文作為寫回來源並另存正規化欄位與展開快取、一個資源一筆紀錄、時區處理層、供應者能力描述、同步策略。
  - AC：Legacy 行事曆報告的技術債與「最容易出錯的地方」逐項有對策。
- [ ] **P18-02 iCalendar 與時區層**（Sub·W1｜`xhigh`｜依賴：P18-01）
  - 內容：解析與序列化、IANA 與 Windows 時區名稱對應、檔內時區定義的處理、全天事件的日曆日運算。
  - AC：Windows 時區名稱、過期的時區定義、跨日光節約時間的樣本測試通過。
- [ ] **P18-03 重複事件展開引擎**（Sub·W2｜`max`｜依賴：P18-02）
  - 內容：重複規則、排除日期、額外日期、例外事件的展開；迭代上限；依檢視視窗補齊的展開快取。
  - AC：規格樣本與 Legacy 測試案例移植後全數通過；惡意的高頻重複規則不會造成無限展開。
- [ ] **P18-04 行事曆同步**（Sub·W1｜`xhigh`｜依賴：P18-01、P17-03）
  - 內容：CalDAV 的探索與增量同步（Google 行事曆走相同協定）、同步範圍、頻率限制與退避；Microsoft 行事曆視帳號情況納入。
  - AC：對容器中的測試伺服器完成初次與增量同步；伺服器提供的識別字不用於組成路徑。
- [ ] **P18-05 行事曆檢視**（Sub·W3｜`xhigh`｜依賴：P18-03）
  - 內容：日、週、月與議程檢視、重疊事件排版、目前時間線、多行事曆的顯示與顏色、導覽與迷你月曆、事件詳情。
  - AC：大量事件下捲動流暢；截圖審查通過；純鍵盤可導覽。
- [ ] **P18-06 邀請卡片進階**（Sub·W3｜`high`｜依賴：P18-03、P10-07）
  - 內容：時間衝突提示、加入指定的行事曆、在行事曆中檢視、把回覆狀態寫回行事曆（依供應者能力決定是否另外寄出回覆）。
  - AC：只在確定是自己的行事曆副本時寫入；針對單次發生的邀請不影響整個系列。
- [ ] **P18-07 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Integration,E2E` 通過。
- [ ] 重複事件與時區的回歸測試集全數通過；功能矩陣的 X02 完成。
- **Status:** pending

### Phase 19: 行事曆編輯

- **里程碑：** 擴充　**前置：** Phase 18
- **目標：** 提供事件的建立、編輯與刪除，包含重複事件的三種編輯範圍、提醒通知，以及由用戶端寄送邀請與提議新時間。
- **時間：** 開始 —｜完成 —｜耗時 —
- **Handoff：** `handoffs/phase-19-calendar-editing.md`（尚未建立）

- [ ] **P19-01 設計定稿**（Main｜`xhigh`｜依賴：—）
  - 內容：事件編輯模型、重複事件的編輯語意（僅此一次、此次及之後、全部）、序號與時間戳規則、寫回與衝突處理、由用戶端或伺服器寄送邀請的判斷。
  - AC：每種編輯範圍對原文的變更規則明確且可測試。
- [ ] **P19-02 事件編輯器**（Sub·W1｜`xhigh`｜依賴：P19-01）
  - 內容：標題、時間、全天、時區（完整清單與搜尋、在地化名稱）、地點、備註、來賓、狀態、提醒；暫存變更與送出確認。
  - AC：無法以介面表示的重複規則以唯讀呈現而不被覆寫。
- [ ] **P19-03 重複事件編輯**（Sub·W1｜`max`｜依賴：P19-01、P18-03）
  - 內容：完整的重複規則編輯器；三種編輯範圍的原文變更；系列平移時同步調整排除日期與例外事件。
  - AC：刪除單次發生不刪除整個系列；編輯任一欄位不重設重複規則；回歸測試全數通過。
- [ ] **P19-04 拖曳與鍵盤操作**（Sub·W1｜`high`｜依賴：P18-05）
  - 內容：拖曳移動與調整長度、快速建立、對應的鍵盤操作。
  - AC：跨日光節約時間邊界的拖曳結果正確。
- [ ] **P19-05 寫回、復原與衝突**（Sub·W2｜`xhigh`｜依賴：P19-02、P19-03）
  - 內容：帶版本條件的寫回、衝突時重新讀取並提示、以完整快照實作的復原與重做。
  - AC：其他用戶端同時修改時不靜默覆寫；復原後伺服器狀態與本機一致。
- [ ] **P19-06 提醒通知**（Sub·W2｜`medium`｜依賴：P14-02）
  - 內容：事件提醒的系統通知、已觸發紀錄、稍後提醒。
  - AC：應用程式重啟後不重複提醒；錯過的提醒有合理處理。
- [ ] **P19-07 邀請寄送與提議新時間**（Sub·W3｜`xhigh`｜依賴：P19-05、P08-03）
  - 內容：依供應者能力決定由用戶端寄出邀請與取消通知、提議新時間與接受提議。
  - AC：伺服器不代寄時來賓仍會收到邀請；不重複寄送。
- [ ] **P19-08 Phase 驗收與交接**（Main｜`medium`｜依賴：全部）
  - 內容：執行檢查、撰寫 Handoff、更新 CHANGELOG 與 Planning Files、提交 commit。
  - AC：見下方 Phase 驗收。

**Phase 驗收**

- [ ] `check.ps1 -Check Build,Format,Test,Integration,E2E` 通過。
- [ ] 重複事件編輯的回歸測試集全數通過；功能矩陣的 X03 完成。
- **Status:** pending

## 未排入 Phase 的候選項目

以下項目記錄在 `docs/FEATURE_MATRIX.md` 的候選區，只有在條件成立或使用者提出時才排入新的 Phase：Microsoft Graph 郵件配接器（Microsoft 帳號不允許 IMAP／SMTP 時）、代理撰寫的自訂檢視、內建模型下載與推論、稍後處理同步到伺服器資料夾、關閉討論串檢視、郵件內容加密與 S/MIME／OpenPGP、ARM64 與 Windows 10 驗收、以 DNS 與 Autoconfig 偵測伺服器、Windows 帳戶管理員的單一登入與 Microsoft 共用信箱。

## 需要使用者協助的時點

| Phase | 事項 | 無法取得時的處理 |
|-------|------|------------------|
| 1 | 安裝 .NET 11 SDK（winget 可能出現系統權限提示） | 改用官方指令稿安裝到專案內的隔離目錄 |
| 4 | 在瀏覽器完成一次 Google 登入；提供 Microsoft 應用程式識別碼（選用） | 相關項目標為待環境驗證 |
| 8 | 指定測試收件者並同意以真實帳號寄出測試信 | 相關項目標為待環境驗證 |
| 11 | 提供一組 AI 端點的金鑰，或可用的本機模型端點 | 以本機假端點完成測試，真實端點標為待環境驗證 |
| 16 | 提供乾淨的 Windows 環境（或同意使用系統內建的沙箱環境） | 相關項目標為待環境驗證 |
| 17 | 通訊錄帳號的授權 | 相關項目標為待環境驗證 |

## Key Questions

使用者於 2026-12-01 授權 Phase 1 時回覆：三題都依建議執行。

1. **目標框架。** 已定案：.NET 11。（替代方案 .NET 10 LTS 保留為驗證遇到阻斷性問題時的退路。）
2. **UI 框架。** 已定案：WPF 搭配 WPF-UI 與自有設計系統，Phase 1 實測相容性。
3. **行事曆與通訊錄同步的排程。** 已定案：排在 R1 之後的擴充 Phase 17 ～ 19；R1 內含會議邀請卡片與回覆、本機聯絡人與自動完成。

## Decisions Made

| Decision | Rationale |
|----------|-----------|
| Plan 採 Gated＋Slug：`.planning/2026-12-01-maildesk-dotnet-rewrite/` | 使用者指定 |
| 全新重寫、不沿用 C++ 引擎、以功能矩陣管理範圍 | ADR-0001 |
| .NET 11、Windows 11 x64、套件釘選確切版本 | ADR-0002 |
| WPF＋WPF-UI＋自有設計系統＋Gallery 截圖審查 | ADR-0003 |
| Core／Infrastructure／Presentation／DesignSystem／Desktop 五專案；單一命令系統；單一程序 | ADR-0004 |
| SQLite 單一寫入者、變更集與即時查詢、郵件與副本分離、內容定址檔案區 | ADR-0005 |
| IMAP／SMTP（MailKit 5）、capability 驅動、操作日誌、提交與寄件副本雙狀態機、本機排程 | ADR-0006 |
| WebView2 閱讀器（受信任頁面＋沙箱 iframe）與 Tiptap 編輯器（文件模型為真實來源） | ADR-0007 |
| AI 以單一抽象接多供應者；Claude 走官方 SDK；模型只能提案不能造成副作用；MCP 預設關閉 | ADR-0008 |
| DPAPI 逐項加密；OAuth 用戶端由使用者提供；不提供忽略憑證錯誤的選項 | ADR-0009 |
| 真實 IMAP 伺服器加故障注入；截圖審查列為驗收；不以覆蓋率取代行為證明 | ADR-0010 |
| 授權採 GPL-3.0-or-later | ADR-0011 |
| 先做設計系統與外殼（Phase 2），再做儲存與同步 | 使用者最重視 UI/UX，及早提供外觀方向的檢查點；介面以讀取契約與範例資料先行，利於平行開發 |
| 清單以討論串為單位；自動標已讀沿用 Legacy（可設定延遲或改為手動） | 與 Legacy 行為一致；與第一版 .NET 實作的「開信不標已讀」不同，以設定保留該選項 |
| 稍後處理、提醒、延後寄送全部採本機排程 | 不依賴雲端；應用程式未執行時不會動作，介面明示此限制 |
| 不讀取 `../mailspring.codex` 的原始碼 | 未被指定為輸入；本專案只依據 Legacy 與 `../docs` |
| Phase 內的 commit 落在 `feat/maildesk-rewrite` 分支；規劃階段的檔案留待 Phase 1 一併提交 | 依使用者的 Git 規範：改動超過三個檔案開分支、只在要求時 commit |
| Legacy 的識別碼公式不需相容 | 該公式是為了對上 Mailspring 雲端 metadata，本專案不使用該雲端 |
| Subagent 一律在各自的 git worktree 作業，Phase 內分次提交 | 部分任務的驗收需要刻意破壞建置再還原，共用工作目錄會互相干擾；worktree 需要先有 commit |
| 網頁內容改用標準 `WebView2` 控制項；覆蓋層以彈出層與快照取代解決 | ADR-0012：`WebView2CompositionControl` 實測會讓靜態頁面停在空白或舊畫面 |
| 介面自動化只擷取受測視窗自己的畫面，不從螢幕擷取 | 螢幕擷取會拍到使用者其他視窗的內容，也受遮擋影響 |
| 中文全文搜尋採兩個不存內容的索引依查詢分流 | ADR-0005 第 19 項：實測 trigram 無法回答一到二字的查詢，補查掃描在十萬封時要 0.5 到 1 秒 |
| 單一執行個體以具名管道的第一個實例作為鎖 | 具名互斥鎖必須在取得它的執行緒釋放，與非同步程式不相容；管道同時是傳遞啟動參數的通道 |
| Phase 1 不提供使用者可見的錯誤畫面 | 介面文字必須來自資源檔，在地化基礎在 Phase 2；目前以結束代碼與日誌表達 |
| 閱讀區的瀏覽器沒有對外網路，使用者允許的遠端圖片由主機取得 | ADR-0007 第 7 點：預先連線這類行為會在沒有請求的情況下向遠端主機建立連線，沙箱、內容安全政策與請求攔截都擋不住 |
| 郵件框架的程序配置留到 Phase 5 以實測定案 | ADR-0007 第 8 點：關閉隔離才能讓主機看見框架的請求，但會失去程序邊界；保留隔離並內嵌資源是另一條路，尚未量測 |
| npm 指令稿改由 PowerShell 執行 | `cmd.exe` 對環境變數有長度上限，這台機器的 `PATH` 夠長到讓它找不到 `node_modules` 內的工具 |
| 沒有 MOVE 或 UIDPLUS 時不呼叫 MailKit 的 `MoveToAsync`、`ExpungeAsync(uids)`；IDLE 自備看門狗 | ADR-0006 第 8、18 點：實測這兩個 API 會退回一般 EXPUNGE 並清除其他用戶端剛標記刪除的郵件；IDLE 期間 MailKit 察覺不到失效的連線 |
| 選取就是作用對象：一個清單只有一組選取，版面只決定「開啟」把內容放在哪裡；命令的可用性一定附帶原因 | ADR-0013：消除 Legacy 焦點、游標、選取三種概念隨版面改變的問題，並讓命令不依賴畫面上的按鈕 |
| 自訂不透明的表面色與文字色，以計算保證對比；WPF-UI 的調色盤只經由橋接字典沿用 | WPF-UI 的中性色帶透明度，對比取決於底色，無法事先保證；`tokens.json` 的 290 組配對由測試逐一驗證 |
| Phase 2 的 Wave 重新編排：W1 為 P02-02＋05、06、07、10；W2 為 03、04、09、13；W3 為 08 | 基礎控制項、郵件元件與 Gallery 頁面都需要先有 tokens 與 Gallery 外框；命令系統、工作脈絡與在地化只依賴 P02-01，可以提前 |
| 新增 P02-13（網頁區元件與覆蓋層整合），對話框與通知的樣式由 P02-03 移到 P02-09 | ADR-0012 要求的快照切換與色彩管理實測原本沒有對應的項目；通知類元件的樣式與行為由同一個任務負責才不會在平行作業時重疊 |
| 預設啟動顯示沒有帳號的空狀態，範例資料以 `--sample-data` 啟動 | 產品目前確實沒有帳號；預設顯示假郵件日後有機會被當成真實資料 |
| 郵件操作的命令在 Phase 2 就有定義與可用性規則，執行在 Phase 6、7 接上 | 外觀檢查點需要呈現完整的命令列；沒有帳號或範例資料時命令停用並說明原因，這是之後也成立的真實規則 |
| Esc 與返回依後進入的先退出：閱讀檢視先回到清單，再離開搜尋 | 原規格的順序會讓從搜尋結果開啟的閱讀檢視一次退出兩層，違反「一層一層退出」（P02-06 的 Subagent 指出） |
| 強制回應的覆蓋介面開啟期間只解析取消用的命令 | 否則命令面板開著時，視窗層級的快捷鍵仍會在背後的工作區執行 |
| 命令不可用時不攔截輸入，只呈現停用的外觀並提供原因；使用者仍然啟動時由命令系統回應 | 按鈕與快捷鍵走同一條路徑，使用者按下去一定得到原因，不會毫無反應 |
| 設定檔在啟動時無法讀取（例如被鎖住）就不啟動，結束代碼 1 | 以預設值繼續的話，之後的寫入會蓋掉使用者原本讀不到的設定 |
| 主題服務自己建立橋接字典並停用 WPF-UI 的強調色更新與系統主題監看 | WPF-UI 會把強調色寫進應用程式最上層蓋過橋接；它的監看不理會使用者的主題設定（P02-02 實測） |
| 網頁區預設以 `--force-color-profile=srgb` 啟動瀏覽器（ADR-0012 決策第 7 點） | 預設的色彩轉換讓網頁與 WPF 的表面色差 1 ～ 5 階、強調色明顯偏移，快照與即時畫面也不同；停用後三者逐像素相同，代價是廣色域圖片被限制在 sRGB |
| 新增語意 token `Focus.Ring`（高對比為 WindowText）與 `Selection.Indicator`（高對比為 HighlightText），淺色與深色與 `Accent.Fill` 相同並隨系統強調色調整 | 高對比的選取底色就是 Highlight，直接用強調色的焦點框與指示條會消失；拆成語意 token 後元件不必各自判斷高對比 |
| 需要前景與模擬按鍵的端對端測試標為明確執行，執行前告知使用者 | 按鍵會打斷正在使用電腦的人，前景被搶走時測試也無法成立 |
| P02-03、P02-04 的高對比不足與重複樣式不擋整合，集中到 P02-11 修正 | 兩者都可用、沒有功能缺失；同一類問題（滑過與選取無法區分）跨兩個模組，一起修才能一致 |
| 郵件識別碼由收信時間產生（收信秒數左移 20 位元再加同一秒內的序號），同時是全文索引的 rowid；比對同一封郵件改用另一欄的識別鍵 | 搜尋第一頁可以依 rowid 由新到舊列舉並在取滿時停止（1–3 毫秒，對比依時間排序的 110–150 毫秒）；識別鍵不含資料夾與接收時間，修正 Legacy 搬移後識別改變的問題 |
| 所有檢視都以「討論串在集合中的成員關係」表達；星號與所有郵件是每個帳號兩個本機的檢視集合；計數是討論串數 | 一套查詢、一套計數、一套變更判斷；跨帳號檢視是同角色集合的聯集，計數直接相加；粗體列、未讀篩選、未讀計數三者一致 |
| 討論串在每個交易提交前整列重算，再以成員關係的新舊差異更新計數 | 討論串小、重算簡單且不會漂移；Legacy 每次變更都重算整串，這裡每個交易每串只算一次 |
| 機密存在 `secrets/` 的逐項 DPAPI 檔案，不放資料庫 | 備份或匯出資料庫時不會帶出機密；單一檔案損毀只影響一個機密 |
| Phase 3 的 Wave 重新編排：W1 為 P03-02、03、04、09；W2 為 05、07、08；W3 為 06；P03-01 提供同步執行的測試替身 `TestStorage` | 03、09 只依賴契約，有替身就不必等寫入者；08 只依賴 03，可以提前；06 需要 03 與 05 |
| 有角色的資料夾以介面語言的角色名稱顯示，Gmail 的所有郵件以封存的角色呈現；定版截圖以 Phase 3 的外殼重新輸出 | 伺服器上的名稱因供應者與語言而異；與 Apple Mail 對 Gmail 所有郵件的呈現相同；外觀的其他部分沒有改變 |
| Phase 4 的歷史同步以單一交易約 50 毫秒決定批次大小，而不是固定 50 封 | 全文索引在同一個交易中維護後，每 50 封的交易中位數 80 ～ 114 毫秒，執行中的交易不被中斷，使用者的操作要等它 |
| OAuth 自行實作授權碼＋PKCE＋loopback（`TcpListener`、作業系統指派的埠），不採用 MSAL 與 `Google.Apis.Auth`（ADR-0014，提議） | MSAL 不公開 refresh token、以自己的快取管理，與「refresh token 是一個機密、輪替後立即取代」不合；Google 的函式庫預設明文存放權杖、只涵蓋 Google；需要的協定只是幾個表單請求，自行實作可以完整地以假的授權伺服器測試 |
| 同步與下載只送唯讀命令；刪除以數量核對；MODSEQ 只推進到一輪開始時的值；交易大小依上一批的時間調整；孤兒等帳號的每個資料夾都處理過才清除（ADR-0006 第 26 ～ 30 點） | 同步的錯誤與重試不會改變伺服器；大型資料夾不必定期深掃找刪除；一輪中途的變更不會遺漏；回應全文索引讓交易變長的實測；被搬移的郵件不會在目的地被看到之前被清除 |
| Phase 4 的分工調整：連線的建立集中在 P04-04；登入檢查與憑證放行移到 P04-10；P04-02 只剩描述與自動帶入（改為 `medium`）；P04-08 以收件者歷史為主；連線設定第 2 版與 `0002` 移轉由 P04-01 定義 | 原本 P04-02 與 P04-04 都要建立連線、P04-02 與 P04-03 都要改連線設定，平行作業會重複實作或互等；討論串歸併已在 P03-03 完成 |
| Wave 1 之前由 Main 在 Core 的 `Sync` 定義 `UidRange`、`FolderServerState`、`ServerCapabilities`、`SyncCheckpoint`；MailKit 加入 Infrastructure、整合測試專案參考 Infrastructure | IMAP 配接器（P04-04）產生、同步規劃器（P04-05）讀取同一組型別，平行作業不會各定義一份；UIDNEXT 缺少時的估計值要標示出來，否則最新的郵件被刪除會被誤判為世代改變；套件鎖定檔在基準 commit 定案，四個任務都不必修改共用檔 |
| 關閉主視窗後在執行緒集區上停止主機（`d152f4b`） | 主視窗出現前裝上的介面同步內容在訊息迴圈停止後仍在主執行緒；接上同步服務之後主機服務的停止有真正讓出的等待，接續動作排回不再處理訊息的執行緒而死結（Phase 5 開始前的端對端測試發現） |
| 郵件框架保留瀏覽器預設的程序隔離，圖片由內容管線以 `data:` 寫進框架文件（ADR-0007 第 8 點） | 實測網路封鎖同樣涵蓋獨立程序的框架、攻擊樣本結果相同；保住郵件內容與持有橋接的受信任頁面之間的程序邊界，不依賴可能被移除的瀏覽器開關；超大郵件卡住受信任頁面的時間由約 700 毫秒降為 58 毫秒。代價（多圖郵件較慢、記憶體較多）以摺疊不建立框架與圖片的單張 5 MB、每封 25 MB 上限限制；`blob:` 實測無法載入 |
| 受信任頁面的 `frame-src` 是 `http: https:` 而不是 `'none'` | 實測 `'none'` 讓使用者點擊郵件連結時，政策先於主機的取消擋下導覽，郵件被錯誤頁取代；瀏覽器沒有對外網路、頁面只建立 `srcdoc` 框架，放寬不會讓框架載入遠端內容 |
| Phase 5 的 Wave：W1 為 P05-02、03、04、05；W2 為 06、07；W3 為 08 | 帳號精靈只依賴 Phase 4 的用例，提前到 W1 讓同時執行的任務達到 4 個；閱讀窗格（07）需要 02 ～ 04 的公開 API；06 與 07 都碰外殼，放在同一波由 Main 協調 |
| 內容管線使用 HtmlSanitizer（以 AngleSharp 解析），預設清單清空後只加入規格列出的元素、屬性與 CSS | ADR-0007 要求以維護中的解析器與消毒器套用 allowlist；HtmlSanitizer 的預設值比規格寬，逐項設定並以測試證明預設清單沒有漏進來 |
| 寄件者的遠端內容放行保存在設定檔（區段 `remoteContent`），不在資料庫 | 它是使用者偏好而不是郵件資料；範例資料模式沒有資料庫也要能用；第 14 章的管理介面與連結確認的「不再詢問」在同一處讀寫 |
| 討論串中的郵件依規則每一封都要隱藏時，不隱藏任何一封（規格 5.3 第 2 點補充） | 否則從搜尋結果等檢視開啟一個全部在垃圾郵件或垃圾桶中的討論串時，閱讀區整個空白 |
| 主視窗關閉時一併關閉所有獨立閱讀視窗（P05-08） | 規格沒有寫明；程式以 `application.Run(window)` 執行，預設在最後一個視窗關閉才結束，不處理的話關閉主視窗後只剩獨立視窗而程式繼續同步 |
| 已確認狀態與操作日誌分開，介面看到的是投影；不鎖定副本（ADR-0015 第 1 點） | 過時的同步結果蓋不掉使用者的操作成為資料模型的性質；失敗時介面自然回到真實狀態；同步的寫入路徑不改，投影只在既有的重算中套上 |
| 搬移的新副本以同步觀察目的資料夾、依識別鍵繫結，不採用 COPYUID；結果不明時以目的地與來源的實際狀態核對（ADR-0015 第 5、6 點） | 三條搬移路徑（MOVE、複製退回、Gmail）共用一個完成條件；Yahoo 的 COPYUID 會錯配；核對不盲目重做複製（M09） |
| 沒有 MOVE 也沒有 UIDPLUS 的伺服器不提供搬移與永久刪除（修訂 ADR-0006 第 18 點） | 「標記刪除後即停止」讓來源副本留在伺服器，同步不追蹤 `\Deleted`、核對掃描又把它補回，郵件同時出現在兩處；為少見的伺服器改動同步的存在核對不划算 |
| 不使用標籤的帳號以檢視所在的資料夾為作用範圍；Gmail 的刪除與垃圾郵件作用在整個討論串；Gmail 的不是垃圾郵件回到收件匣、移到標籤只去掉目前的標籤（規格 6.5、6.17） | 各自符合資料夾式用戶端與 Gmail 的慣例；修正 Legacy 搬走寄件備份副本、把郵件封存而不是回到收件匣、清掉使用者其他標籤的副作用 |
| 資料夾與標籤的管理需要連線、不進日誌；復原堆疊在記憶體中、不提供重做（規格 6.13、6.14） | 結構的改變只有伺服器知道合法與否，失敗要立即看到；重新啟動後的堆疊使用者已不記得，重做等於再執行一次命令 |
| P06-01 由 Main 定義 Core 的操作契約（`Core/Operations`）與 `0004` 移轉，Wave 1 為 P06-02、P06-03 | 日誌與投影（02）和策略（03）以同一組型別交接，平行作業不各定義一份；資料表在基準 commit 定案，兩個任務都不必改移轉 |
| 資料夾的建立、更名、刪除從 P06-04 移到 P06-07（P06-07 改為 `high`）；P06-04 的旗標更新不用條件式更新 | 它們不進日誌、由執行者立即執行，與日誌的回寫是兩條獨立的路徑；P06-04 已有寫入命令、繫結、核對與 5 個高風險情境，P06-07 在 Wave 3、P06-04 之後，修改同樣的 IMAP 與執行者檔案不會衝突。條件式更新與規格 6.10 第 2 點「保留本機意圖」相反，計畫原文是 P06-01 定稿前寫的 |
| 沒有單一來源資料夾的檢視（星號、所有郵件、搜尋結果）中，不使用標籤的帳號的封存只處理收件匣的副本；草稿也不隨討論串永久刪除；`message.delete` 只在垃圾桶的檢視改為永久刪除（規格 6.4、6.5、6.7，P06-03 回報的疑點） | 6.5 封存列照字面會把已歸檔到其他資料夾的副本搬進封存，與 6.17 第 7 列要修正的 Legacy 行為相同；討論串層級的命令不應毀掉草稿；在一般檢視中不經確認就永久刪除不允許 |
| 寄件備份與草稿作為搬移目的地是呼叫端的錯誤（擲出例外），不是略過的原因 | 移動選擇器與拖放本來就不提供它們；不為不可能經由介面發生的輸入在契約中加一個略過原因 |
| 搬移在伺服器完成時只改為等待目的地，來源的已確認副本保留到繫結的交易才移除（規格 6.10 第 5 點，P06-02 回報的矛盾） | 投影要靠來源副本算出待定副本與它的旗標；在伺服器完成時就移除，郵件會在繫結前消失或在目的地顯示為未讀。另一個作法要在 `operation_target` 多存旗標並改移轉。殘餘的視窗（來源同步先發現副本已不在）只會暫時顯示真實的位置，不會漏信 |
| 「從檢視移除」與拖放解析成的實際動作由 Core 的 `MailActionPlanner.ResolveKind` 提供，`OperationOutcome.Action` 帶回、批次的說明寫實際動作 | 短暫通知要說「已封存」而不是「已從這個檢視移除」；轉換規則只在策略一處，介面與日誌不各自重寫 |
| 復原的契約是 Core 的 `IUndoHistory`（堆疊與復原合一：`Push(requested, outcome)` 依 `CanUndo` 決定是否加入，`UndoLatestAsync`、`UndoAsync(batch)`），由 P06-05 在 Infrastructure 實作；活動明細的服務（讀取、重試、放棄）延到 Wave 3 與 P06-08 一起定義（12-05） | 復原要在寫入交易中依批次當時的狀態決定，介面不需要讀批次；`Push` 收 `OperationOutcome`，「哪些結果不加入」只在一處判斷，介面不會把自動標已讀推進堆疊。Wave 2 沒有活動明細的使用者，等 P06-04 的失敗原因定案再定義重試的可用性。名稱不用 `IUndoStack`：CA1711 不允許以 Stack 結尾 |
| 搬移的繫結以郵件為鍵（同一資料夾有同一封郵件的多份副本被一起搬走時只繫結一份）留到 Wave 3 開始前由 Main 修正：`BindMove` 改以目標為鍵、執行者依來源 UID 順序配對目的地的新副本、相依操作對每份繫結副本展開（12-05）。08:45 修正（`2572b59`）：`BindMove` 收每封郵件的新副本、配對在日誌的 `PairMoved`；待定副本的一個目標指該搬移為郵件產生的每一份，策略不產生重複目標，`PlannedOperation` 的檢查不放寬 | 要改 P06-02 的 API 與 `PlannedOperation` 的檢查，屬於 Main 維護的 Wave 1 程式碼；已確認狀態與伺服器一致，只有復原少移回一份，條件罕見，不擋 Wave 2 的整合 |
| 網路、驗證、暫時無法服務的失敗不寫入操作的嘗試紀錄；只記錄錯誤、不增加次數的寫入方法與 P06-08 的活動明細一起定義（12-05）。08:57 由 Main 加入 `OperationLog.RecordError`，執行者在維持等待中時呼叫（`b21bb09`） | 這些失敗交給帳號狀態、不計入操作的失敗；`RecordAttempt` 一定會增加次數，現在寫入會讓重試次數被網路問題耗盡 |
| P06-06 分兩段：平行階段只做介面與 ViewModel 測試，J01、J02 的端對端測試在三個任務整合之後由同一個 Subagent 撰寫並執行（12-05） | 平行階段 P06-06 的 worktree 沒有復原的實作與 IMAP 回寫，App 無法啟動、伺服器也不會改變；整合後由已有介面脈絡的 Subagent 寫端對端測試，比 Main 重新熟悉介面便宜 |
| 活動明細的契約是 Core 的 `IOperationActivity`（`GetBatchesAsync`、`GetFailedBatchesAsync(thread)`、`CountUnfinishedAsync`、`RetryAsync`、`AbandonAsync`、`Changed`），一列是一個批次在一個帳號；資料夾管理的契約（`IFolderManagement` 等）由 P06-07 自行在 Core 定義（12-05） | 活動明細的讀取、重試、放棄在 Infrastructure、使用者在介面，跨兩層所以由 Main 先定義；資料夾管理的服務與介面都在 P06-07 的範圍內、沒有其他使用者，由它定義、Main 整合時審查 |
| 標籤選擇器只提供一般標籤，不需要 `\Important`、`\Sent`、`\Draft` 的對應；取消指定用途讓資料夾成為一般、角色來源仍是使用者指定；停用的帳號不算需要處理（12-05） | 重要郵件在資料夾窗格已不顯示、寄件備份與草稿有角色，選擇器本來就列不到它們；取消指定是使用者表示「這不是寄件備份」，若改回偵測，下一次 LIST 就把角色還回去；停用是使用者的選擇，不是需要行動的問題 |
| Wave 3 兩個任務的介面文字各放在自己的新資源檔，只有 P06-07 新增命令；平行階段不跑桌面端對端，對伺服器的行為以 Integration 測試驗證，桌面端對端在整合後依序執行（12-05） | 兩個任務都改 Presentation 與 Desktop，共用的資源檔與命令表是最容易衝突的地方；兩個任務同時開視窗會互相搶焦點 |
| 舊 session 中斷後，兩個 Wave 3 任務由新的 Subagent 接手同一個 worktree（不重設、保留未提交的修改），不另開 worktree（12-05 09:31） | 前任已提交的段落與未提交的介面工作都是有效的進度；Subagent 的識別碼只在建立它的 session 內有效 |
| 有意義的圖示與浮動面板一律要有自己的自動化介面：閱讀區的待同步圖示改用設計系統的 `StatusIcon`（以圖片出現），活動面板與對話框的表面以具名的窗格、對話框出現（12-05） | 端對端測試三次找到同一類缺陷（`Toast`、`DialogHost`、活動面板、待同步圖示）：一般的 `Border` 與圖示沒有自動化介面，設在上面的識別碼與名稱都不會出現，螢幕閱讀程式讀不到 |
| 使用者授權：Phase 6 剩下的測試（含需要前景、真正鍵盤滑鼠輸入的端對端與真實 Gmail 走查）直接執行、不必通知，由 Main 完全決策並自動執行到 Phase 6 完成（12-05 10:3x） | 使用者的指示；只限 Phase 6，之後的 Phase 依原本的桌面規則（先告知） |
| 標籤選擇器的三態以集合的識別碼判斷：閱讀內容的郵件加上依投影所在集合的識別碼（`ThreadMessage.Collections`），不另開 Core 的讀取契約（12-05） | 真實 Gmail 上以顯示名稱錯配，帶有的標籤無法去掉；閱讀端本來就以識別碼投影、只是對外只給名稱，加一個屬性是最小的修正，計數仍經由同一個閱讀讀取 |
| 較舊的新討論串不出現的修正放在清單窗格（`HasMore` 變為真時檢查是否接近底部），不改即時查詢的界線（12-05） | 即時查詢的界線語意與它的測試是 Phase 3 定稿的；問題只在填不滿畫面時沒有捲動可以觸發載入，視圖層補上觸發即可 |
| 真實 Gmail 的寫入只做標籤加上再以同一個選擇器去掉；封存、垃圾桶、移動、永久刪除不對真實信箱執行（12-05） | 使用者授權的是最小、可還原的寫入；其他動作改變信件位置，重播與 Dovecot 已涵蓋命令的正確性 |

## Errors Encountered

| Error | Attempt | Resolution |
|-------|---------|------------|
| 讀取大型文件時單次輸出被截斷 | 1 | 以 offset／limit 分段讀完 |
| 聚合搜尋的次要供應者回報沒有可用金鑰 | 1 | 主要供應者的結果已足夠，改以官方網域限定查證 |
| 進度檔的時間原以估計值填寫 | 1 | 以檔案時間戳與系統時間校正為實際時間 |
| 把相依的工具呼叫放在同一批：寫入失敗後仍執行了提交，方案檔帶著衝突標記進了 commit | 1 | 立即修正檔案並 amend；之後相依的步驟一律分開執行 |
| UI 探測工具從螢幕擷取畫面，拍到使用者其他視窗的內容，且結果受遮擋影響而誤判 | 2 | 刪除所有螢幕擷取的檔案；改為只擷取受測視窗自己的畫面，診斷紀錄不含其他應用程式的資訊 |
| UI 探測的顏色比對條件過嚴，在有色彩管理的螢幕上誤判為影格遺失 | 1 | 以標準控制項做對照實驗發現同樣失敗，改為比較色相；撤回該項對合成控制項的指控並重測 |
| 設計系統的測試在整合後偶發失敗：預期值與實際值來自不同主題 | 1 | 主題由整個測試組件共用、測試類別平行執行；套用主題與讀取預期的 token 值改在同一次 `Invoke`，規則寫進 Subagent 的共同規則 |
| 偶發失敗的測試沒有留下名稱 | 1 | 在獨立的 worktree 背景重跑五輪並逐輪保存完整輸出，找出是 `WebRegionCoverTests` 的兩個測試 |
| 網頁區在頁面已顯示、載入未完成時被蓋住，只顯示底色（負載下偶發） | 1 | 已有內容的判斷由 `NavigationCompleted` 改為 `DOMContentLoaded`；以扣住圖片請求的測試穩定重現並驗證 |
| 端對端測試的選單與飛出面板在擷取或叫用前自行收起（視窗失去作用中狀態） | 2 | 測試輔助找不到彈出層時重新開啟，最多三次；仍失敗的兩個在使用者讓出前景時通過 |
| 新增 token 後設計系統測試大量失敗 | 1 | 測試寫死每個主題的對比配對數量（145），改為新的數量（159），設計文件同步更新 |
| 網頁區「載入中遮罩」測試偶發 `held` 為空 | 1 | 畫面先於請求事件出現的時序問題，改為先等請求被攔住再判斷 |
| 設定檔的取代偶發「拒絕存取」（行程外的程式短暫開著剛寫好的檔案） | 1 | 取代被拒絕時短暫重試，合計不到一秒（`0798b21`）；以短暫佔用檔案的測試穩定重現並驗證 |
| 第一版 SQL 把表格層級的 CHECK 放在欄位之間（Phase 3） | 1 | 移到所有欄位之後；以套用移轉到空資料庫的測試把關 |
| 讀取端的測試以執行緒編號判斷不在呼叫端執行，十輪中失敗三次 | 1 | 測試本身在執行緒集區上，改以閘門驗證「查詢被擋住時已經返回」 |
| 整合時鎖定檔衝突（兩個任務都改了 Infrastructure 測試專案的參考） | 1 | 保留兩邊的參考後重新產生鎖定檔；之後的差異只有換行時還原 |
| 完整檢查中兩個 Phase 2 的測試偶發失敗（活動面板在測試視窗不是作用中視窗時收起；設定檔佔用的釋放排在忙碌的執行緒集區上太晚） | 1 | 前者讓面板在測試中保持開啟，後者改由專用執行緒釋放；之後完整檢查與連跑都通過 |
| 進度檔的時間以估計值填寫（Phase 3 再次發生） | 3 | 以檔案時間戳與提交時間校正；寫入時間前先取系統時間 |
| Subagent 的 worktree 從 `origin/feat/maildesk-rewrite`（`0313aad`，P06-01 之前）建立，不是本機的 `a700769` | 1 | P06-03 自行 `git reset --hard a700769`，P06-02 也已在 `a700769` 之上；之後的啟動訊息寫明「先確認並重設到基準 commit」 |
| 以 Python 在 Windows 改寫存放庫檔案時文字模式把換行改成 CRLF，格式檢查失敗（12-05） | 1 | 以 `tr -d '\r'` 轉回 LF；之後以 Python 寫檔一律 `newline=""` |
| 真實 Gmail 的標籤去掉沒有產生操作，標籤留在真實郵件上約 9 分鐘（12-05） | 2 | 查出是選擇器的三態錯配（產品錯誤），修正後以同一個選擇器去掉、重新同步確認還原 |
| 提交 P06-03 的整合被權限分類器拒絕（使用者的全域規則：要求時才提交） | 1 | 不繞過，請使用者決定；使用者回覆 Phase 6 期間整合後直接提交，提交為 `bc00a29` |

## Notes

- Phase 狀態只使用 `pending`、`in_progress`、`complete`；狀態改變時同步更新 Next Step 並重新 attest。
- 重大決策前重讀 Goal、Next Step 與相關 ADR。
- 錯誤即時記錄；失敗的作法不重複嘗試，三次失敗後回報使用者。
- MailKit 5、Microsoft.Extensions.AI 11、Anthropic SDK 13 等都晚於模型的知識截止日，實作時以套件內附文件與官方文件為準。
- 外部來源的內容只寫入 `findings.md` 與 `research/`，不寫入本檔。
