# Phase 4 Handoff：帳號連線與同步引擎

- 分支：`feat/maildesk-rewrite`（未推送、未開 PR）
- 開始：2026-12-03 12:15
- 完成：2026-12-03 18:44（耗時 6 小時 29 分鐘；其中 12:50 ～ 13:18 是 P04-01 完成後等待使用者決定是否提交，17:39 ～ 18:23 之間有三段等待使用者在瀏覽器登入與在 Gmail 網頁製造變化）

## 結論

MailDesk 現在可以連上真實的郵件帳號並以唯讀的方式同步：以密碼或 OAuth 新增帳號（登入檢查不寄送任何郵件）、每個帳號一個同步執行者（命令、IDLE、下載三條連線）、初次與增量同步、IDLE 與輪詢、錯誤分類後的重試與退避、8 種帳號狀態、內文的背景預抓與附件、原始郵件的按需下載，以及停用、移除、重新授權與機密清理。所有同步的規則（檢查點與資料同一個交易、只送讀取命令、不完整的回應不推論刪除、世代改變以識別鍵找回郵件）在 [規格第 4 章](../../../docs/SPEC.md#4-帳號連線與同步)，由規劃器的模型隨機測試與 Dovecot 上的整合測試證明；Gmail 以使用者的真實帳號驗證，結果記在 [供應者相容性](../../../docs/PROVIDER_MATRIX.md)。

桌面程式已接上這些服務：主機在資料庫移轉後啟動同步的監督者、內容的預抓與機密的清理。但還沒有任何介面可以新增帳號或顯示同步狀態（Phase 5）；開發與驗證時以 `tools/MailDesk.SyncCli` 操作。使用者操作（旗標、搬移、刪除）在 Phase 6，寄信在 Phase 8。

## 完成內容

| 項目 | 產出 | 執行者 | 提交 |
|------|------|--------|------|
| P04-01 同步設計定稿 | 規格第 4 章、ADR-0014（OAuth 自行實作）、`0002_sync.sql`、連線設定第 2 版、錯誤分類、跨任務契約（`Core/Sync/SyncContracts.cs`） | Main | `2d3f3c4`、`25976e9` |
| P04-02 供應者描述與自動帶入 | `Core/Accounts/Providers` | Subagent | `11e9fdd` |
| P04-03 OAuth 與權杖管理 | `Infrastructure/OAuth`、`Accounts/MailCredentialSource` | Subagent | `a0205bd` |
| P04-04 IMAP 配接器與連線建立 | `Infrastructure/Protocols`（IMAP 與 SMTP 的連線、TLS 與憑證放行、唯讀的 IMAP 操作、伺服器特例） | Subagent | `6ce328f` |
| P04-05 同步規劃器 | `Core/Sync`（步驟的規劃與檢查點的推進，純函式） | Subagent | `876232f` |
| P04-06 同步執行者 | `Infrastructure/Sync`（執行者、監督者、檢查點、寫入、比對工具）；孤兒改由同步依帳號清除 | Subagent | `c2ae297` |
| P04-07 MIME 建模 | `Infrastructure/Mime`；Main 補上 `0003_part_encoding.sql`（部分的傳輸編碼） | Subagent、Main | `dde0fbb` |
| P04-08 收件者歷史 | `Storage/Recipients`；歸入討論串的表格化測試 | Subagent | `bb7d869` |
| P04-09 內文與附件下載 | `Core/Content`、`Infrastructure/Downloads`；全文索引與閱讀共用內文解碼器 | Subagent（審查後交回修正一次） | `835ce2a` |
| P04-10 帳號用例與命令列診斷 | `Core/Accounts`、`Infrastructure/Accounts` 的用例、登入檢查、機密清理、狀態投影；`tools/MailDesk.SyncCli` | Subagent | `b2b22ea` |
| 桌面程式的接線 | 機密儲存、OAuth、同步、下載與帳號用例的註冊；從睡眠恢復時通知同步；組成測試 | Main | `8b1e9b3` |
| P04-11 實帳驗證 | Gmail 的讀取路徑；四個問題的修正；`docs/PROVIDER_MATRIX.md` | Main（使用者在瀏覽器登入並在 Gmail 網頁製造變化） | `087f5ac`、`dde7f71` |
| P04-12 驗收與交接 | 本文件、CHANGELOG、`docs/TESTING.md` 的情境對照 | Main | `0d0be10`、交接的提交 |

## 驗收

| 條件 | 證據 | 結果 |
|------|------|------|
| `check.ps1 -Check Build,Format,Test,Integration` 通過 | 18:39 ～ 18:43 `Build,Format` 通過；Architecture 35、Core 404、DesignSystem 1,067、Infrastructure 1,442（5 個明確執行的量測略過）、Presentation 586；Integration 343（Docker 上的 Dovecot、重播伺服器、SMTP 測試伺服器與 TLS 測試中繼）。各 Subagent 整合時也都跑過相關範圍，P04-06 與 P04-09 的整合跑了完整的單元測試範圍與整個整合測試專案 | 通過 |
| M01、M02、M05、M06、M14、M17、M19 已驗證並在驗證文件對應到測試 | `docs/TESTING.md` 的情境表：M05、M06、M17 已驗證；M14 的邏輯與 Gmail 的實帳已驗證（Microsoft 待環境驗證）；M01、M02 的同步部分、M19 的帳號資料部分完成（其餘部分屬於 Phase 6、15） | 通過（Phase 4 的範圍） |
| 以命令列診斷對測試伺服器與真實 Gmail 帳號完成同步，資料庫與伺服器一致 | 測試伺服器：Integration 的 `SyncCli/SyncCliTests`（Dovecot 上 `add-password`、`sync --until-idle`、`verify` 一致時 0、其他用戶端造成差異時 1）。Gmail：初次同步、增量同步、IDLE、其他用戶端的變化之後 `verify` 一致；修正隱藏標籤之後以核對掃描補回指派，改良的比對工具確認完全一致（`docs/PROVIDER_MATRIX.md`） | 通過 |

## 設計原因

### 規劃器是純函式，執行者只照它的規則寫入

同步正確性的規則（世代、已同步範圍、MODSEQ 只推進到這一輪開始時的值、不完整的回應不推論刪除、檢查點與資料同一個交易）全部在 `Core/Sync` 的規劃器裡，以模型伺服器做 40 個能力組合 × 12 個種子的隨機變異（約 24 萬個步驟，含稀疏的 UID、中途斷線與當機）。執行者不判斷規則，只執行步驟、寫入規劃器算出的檢查點。所以實帳發現的 Gmail 計數問題只要改規劃器一處、加一個單元測試。

### 同步只送讀取命令

資料夾以 EXAMINE 開啟、內容只用 `BODY.PEEK`、不送任何寫入類命令；每個整合測試都檢查所有連線的逐字稿，Gmail 的協定紀錄也確認。同步的錯誤、重試或當機都不會改變伺服器上的郵件；使用者操作在 Phase 6 另有自己的路徑。

### 孤兒改由同步依帳號清除

Phase 3 的背景維護每小時無條件清除失去所有副本超過 24 小時的郵件。某個資料夾持續失敗時，被其他用戶端搬進那個資料夾的郵件會在被看到之前清除、之後重新下載而換了識別碼。現在由同步執行者在帳號的每個資料夾都成功處理過之後，依「現在減 24 小時」與「各資料夾最近一次成功的開始時間」中較早者清除。

### 帳號層級的錯誤不讓郵件退避

P04-09 第一版把下載連線的驗證錯誤當成單一郵件的失敗。使用者在網頁上改了密碼而同步執行者的既有連線仍然有效時，預抓會為每封候選郵件建立一次連線、送出一次錯誤的登入，可能讓供應者鎖住帳號。現在驗證、政策、伺服器暫時無法服務與連線數上限讓整批與整輪停止，預抓暫停到帳號再成為已同步（規格 4.14 第 7 點）。

### OAuth 自行實作通用流程

各供應者的差異只在描述檔（端點、範圍、轉址主機名稱、錯誤代碼）；授權碼、PKCE、轉址接收器與權杖的保存都在本專案控制之下（ADR-0014，Gmail 實測後改為已採納）。

## 與原計畫不同之處

| 原計畫 | 實際 | 原因 |
|--------|------|------|
| P04-02 建立連線並做登入檢查、P04-03 改連線設定 | 連線的建立集中在 P04-04，登入檢查的編排與憑證放行在 P04-10，連線設定第 2 版與 `0002` 由 P04-01 定義 | 避免平行作業重複實作或互等 |
| P04-08 驗證討論串並做收件者歷史 | 歸入討論串已在 P03-03 完成，本項補上表格化測試，主要工作是收件者歷史 | 依實際進度 |
| MIME 部分只記錄角色與大小 | 整合 P04-07 時加入 `0003_part_encoding.sql`（傳輸編碼） | 按部分下載的位元組是未解碼的，沒有傳輸編碼就無從解碼 |
| 桌面程式的接線由 Subagent 處理 | Main 在 Wave 3 之後接上 | 需要 P04-06、09、10 全部整合 |
| P04-11 只驗證並記錄 | 驗證中修正了四個問題（見 `docs/PROVIDER_MATRIX.md`） | 實帳才看得到的 Gmail 行為 |

## 風險與未驗證項目

| 項目 | 狀態 | 處理 |
|------|------|------|
| Microsoft、iCloud、Yahoo、Fastmail | 沒有以實帳驗證 | Microsoft 在使用者提供應用程式識別碼時驗證；其他在有測試帳號時驗證 |
| Gmail 的「重要郵件」 | LIST 不回報 `\Important`，標籤無法辨識，`\Important` 一律略過 | Phase 5 的標籤介面決定辨識方式；在那之前不要顯示空的「重要郵件」標籤 |
| 大型 Gmail 帳號的存在核對 | 刪除一封郵件就要以每段 10,000 個 UID 搜尋整個所有郵件；UID 跨度上百萬時要數百段 | 量測後考慮以 ESEARCH 的 COUNT 二分找出有差異的範圍 |
| UID 稀疏的資料夾回補 | 回補每段是固定的 UID 數，不論範圍內有幾封 | 量測後考慮先以 `UID SEARCH` 找出存在的 UID 再分批 |
| 預抓查詢 | 沒有合適的索引，每次觸發掃描帳號的全部郵件 | 量測後以新的移轉加入索引 |
| 只能從文字分辨的錯誤 | `[ALERT]`、需要應用程式密碼、連線數上限的文字都沒有以實帳觸發；BYE 只在閒置連線上立即重連 | 遇到時以協定紀錄判斷 |
| 使用者標籤的改變是否推進 MODSEQ | 系統標籤、星號、封存已實測；使用者標籤沒有直接觀察到 | 每日的核對掃描是最後的保障 |
| 內文與附件的實帳下載 | 命令列診斷沒有下載命令；Dovecot 上的 M17 已驗證 | Phase 5 介面接上後以實帳確認 |
| 桌面程式的啟動 | 接線以組成測試驗證，沒有執行端對端測試（使用者正在使用這台電腦） | Phase 5 開始前執行 `check.ps1 -Check E2E` |
| 機密清理 | 依 DPAPI 機密儲存的檔名列舉 | 有其他機密儲存時在 `ISecretStore` 加入列舉 |
| 已整合的 Subagent worktree | `.claude/worktrees/` 下仍保留 | 使用者同意後移除 |

## 給後續 Phase 的操作須知

- **介面讀取同步狀態**：訂閱 `IMailSyncService`（`Core/Sync/AccountSyncStatus.cs`），以 `AccountStatusProjection.Project` 取得說明的資源鍵（`AccountStatus_<狀態>[_<原因>]`）與可以執行的動作；文字在 Phase 5 的資源檔。
- **帳號的新增與管理**：`IAccountUseCases`（新增、停用與啟用、移除、重新授權、放行憑證）與 `ISignInCheck`；不要繞過它們直接寫帳號設定或機密。
- **閱讀區**：`IMessageContentService` 請求內文與內嵌部分、下載附件、匯出原始郵件；結果是帳號層級時（`NeedsConnection`、`AccountNotSyncing`、`AccountError`）顯示帳號的狀態，不要逐封重試。
- **命令列診斷**：設定檔目錄放在存放庫之外；`import-client google <用戶端設定檔>`（設定檔留在原處，不複製）→ `add-oauth google` → `sync <帳號> --until-idle` → `verify <帳號>`。`--protocol-log` 的紀錄含帳號位址與伺服器回應，只放在暫存位置。
- **測試**：建立郵件用戶端之前呼叫 `MimeStartup.Configure()`；它改變整個程序的 MimeKit 預設值，整合測試中使用它的類別加入 `ProcessWideMimeSettings` 集合。同步的整合測試以 `tests/MailDesk.Integration.Tests/Sync/SyncHarness` 組成環境。
- **新增資料表**以新的移轉（`0004_*.sql`），不修改既有的。

## 後續工作

Phase 5（郵件工作區：瀏覽與閱讀）開始前要知道的事：

1. 同步的資料已經在郵件資料庫中，Phase 3 的清單與讀取模型直接讀到；介面需要的是帳號的新增精靈（P05-05）、同步狀態的顯示與「重要郵件」的辨識。
2. Phase 5 開始前執行一次端對端測試，確認接上同步服務後應用程式能正常啟動與結束。
3. Gmail 的驗證用設定檔目錄保留在工作階段的暫存區（使用者的決定），重新開機或清理後可能消失；之後的實帳驗證以 `add-oauth` 重新新增即可。
