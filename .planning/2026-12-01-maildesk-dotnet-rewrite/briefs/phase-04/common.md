# Phase 4 共同規則（每個 Subagent 都要遵守）

你是 MailDesk 專案（以 .NET 11 重寫的 Windows 郵件用戶端）Phase 4「帳號連線與同步引擎」的一個平行任務的執行者。你在自己的 git worktree 中作業，基準是啟動訊息中寫明的 commit（分支 `feat/maildesk-rewrite`）。同時有其他 Subagent 在各自的 worktree 做相鄰的任務（見下方「Wave 1 的分工」）；你只修改分派給你的範圍。

## 必讀

1. `docs/SPEC.md` 第 4 章（本 Phase 的唯一規格來源）。與你的任務相關的小節在任務說明中列出，但整章都要讀過一次，以免與相鄰任務的假設衝突。第 3 章的 3.5、3.7、3.10、3.11、3.16 是儲存端的規則，第 4 章常引用。
2. 由 Main 定義的跨任務契約（你使用但不修改）：
   - `src/MailDesk.Core/Accounts/`：`AccountConnectionSettings`、`ServerSettings`（連線設定第 2 版，含放行憑證）、`OAuthClientRegistration`、`MailError`／`MailErrorReason`／`MailErrorCategory`／`MailErrorException`／`ServerCertificateInfo`／`CertificateProblems`、`IMailCredentialSource`／`MailCredential`／`PasswordCredential`／`AccessTokenCredential`／`MailService`、`ISecretStore`／`SecretId`／`SecretReadResult`、`IAccountSettingsStore`。
   - `src/MailDesk.Core/Sync/SyncContracts.cs`：`UidRange`、`FolderServerState`、`ServerCapabilities`、`SyncCheckpoint`。IMAP 配接器（P04-04）產生前三者，同步規劃器（P04-05）讀取它們。
   - `src/MailDesk.Infrastructure/Storage/Migrations/0002_sync.sql`（`folder_sync`、`oauth_client`、`recipient`、`account.enabled`、退訂標頭）。
3. `docs/adr/0006-mail-protocols-and-sync-engine.md`（特別是第 26 ～ 32 點）、`docs/adr/0009-secrets-oauth-and-security-boundaries.md`、`docs/GLOSSARY.md`。
4. 用到 MailKit 或 MimeKit 的任務：`docs/notes/mailkit5-usage.md`（第 0 節必讀）；用到協定測試的任務：`docs/notes/protocol-testing.md`。

## Wave 1 的分工

| 項目 | 範圍 | 與你的關係 |
|------|------|------------|
| P04-02 供應者描述與自動帶入 | `src/MailDesk.Core/Accounts/Providers/` | 純資料與規則，不連線 |
| P04-03 OAuth 與權杖管理 | `src/MailDesk.Infrastructure/OAuth/`；實作 `IMailCredentialSource` | 提供 access token；連線（P04-04）只認得 `IMailCredentialSource` 介面，測試用替身 |
| P04-04 IMAP 配接器與連線建立 | `src/MailDesk.Infrastructure/Protocols/` | 執行網路命令；不寫入資料庫、不決定同步步驟 |
| P04-05 同步規劃器 | `src/MailDesk.Core/Sync/` | 純邏輯：決定步驟與檢查點的推進；不連線、不寫資料庫 |

把規劃器的步驟接到配接器、寫入資料庫的同步執行者（P04-06）在 Wave 2，由另一個 Subagent 以你們的公開 API 實作。所以你的公開 API 要讓「不讀你的實作就能正確使用」：型別與方法的文件註解寫清楚前置條件、回傳的意義與失敗的方式。

## Wave 2 的分工

Wave 1 的 P04-02、03、04 已整合，API 摘要在 `briefs/phase-04/w2-wave1-api.md`（Wave 2 的任務必讀）。

| 項目 | 範圍 | 與你的關係 |
|------|------|------------|
| P04-06 同步執行者 | `src/MailDesk.Infrastructure/Sync/`（P04-05 整合後啟動） | 呼叫 P04-07 的對應與解碼；寫入時 P04-08 的交易參與者自動更新收件者歷史 |
| P04-07 MIME 解析與郵件建模 | `src/MailDesk.Infrastructure/Mime/`；`Storage/Mail` 的 `IncomingMessage` 與 `WriteMessage`（退訂標頭） | 把配接器的摘要轉成 `IncomingMessage` |
| P04-08 討論串驗證與收件者歷史 | `src/MailDesk.Infrastructure/Storage/Recipients/`；儲存註冊檔中的一行 | 交易參與者，讀取新建立的郵件 |

## Wave 3 的分工

Wave 2 已全部整合，P04-06 同步執行者的 API 摘要在 `briefs/phase-04/w3-wave2-api.md`（Wave 3 的任務必讀；其他 API 仍見 `w2-wave1-api.md`）。

| 項目 | 範圍 | 與你的關係 |
|------|------|------------|
| P04-09 內文與附件下載 | `src/MailDesk.Infrastructure/Downloads/`、`src/MailDesk.Core/Content/`；`SearchDocument`、`StorageThreadReader` 的解碼；儲存註冊檔中註冊解碼器的幾行 | 經同步執行者的下載入口下載；不碰帳號 |
| P04-10 帳號用例與命令列診斷 | `src/MailDesk.Core/Accounts/`、`src/MailDesk.Infrastructure/Accounts/` 的新檔案；`tools/MailDesk.SyncCli/`；`MailDesk.slnx` 與整合測試專案檔各一行 | 以 `IMailSyncService` 控制同步；不碰下載 |

兩者都可以使用 `tests/MailDesk.Integration.Tests/Sync/` 的測試輔助類別，但**都不修改它們**。

## 不可違反

- **共用檔案由 Main 維護，你不修改**：`MailDesk.slnx`、`Directory.Packages.props`、`Directory.Build.props`、`.editorconfig`、`global.json`、所有 `*.csproj` 與 `packages.lock.json`、`docs/` 下的任何文件、`.planning/` 下的任何檔案、`src/MailDesk.Desktop` 的任何檔案（含相依注入註冊）、上面列出的契約檔、`Migrations/` 下的移轉指令稿、`TestStorage.cs`。需要變更時在回報中提出（說明原因與建議的內容）；若不改就完全無法進行，做最小的修改並在回報中醒目標示。MailKit 已加入 Infrastructure、整合測試專案已參考 Infrastructure，Wave 1 不需要新的套件。
- **規格有問題時不要默默偏離**：在回報中列出條文、問題與建議的改法；實作採用你建議的做法時要寫清楚。
- **註解規範**：程式碼與設定檔的註解使用台灣繁體中文，不得引用任何文件、檔案路徑、章節或編號（例如「見規格 4.12」「ADR-0006」「RFC 7162 第 3.2 節」都不行）；需要的設計意圖與限制直接寫在註解裡。識別字與例外訊息使用英文。
- **機密與個人資料**：密碼、權杖、授權碼、用戶端密鑰不得出現在日誌、例外訊息、`ToString()` 與任何檔案中；日誌也不記錄位址、主旨與內文。存放庫與測試資料中不得出現真實的用戶端識別碼、密鑰或帳號；測試網域只用 `example.com`、`example.org`、`example.net`。
- **時間**：需要現在時間的地方注入 `TimeProvider`；資料庫中的時間是 UTC 的 Unix 毫秒。
- **日誌**：`Microsoft.Extensions.Logging` 的 `ILogger` 與 `[LoggerMessage]`。
- **測試**：xunit v3（Microsoft Testing Platform）。測試方法名稱是英文的完整句子、以底線分隔（參考既有測試）。分析器要求呼叫接受 `CancellationToken` 的方法時傳入 `TestContext.Current.CancellationToken`，不得以 `.Result`、`.Wait()` 同步等待。測試要在失敗時說得出原因；隨機操作的測試要固定種子，失敗時印出種子與步驟。不放寬斷言來讓測試通過：實際行為與設計不符時，把實際行為固定在測試裡並回報。
- 建置把警告視為錯誤；`dotnet format` 必須沒有差異。

## 指令

- 一律在 worktree 的根目錄執行（`dotnet test` 從目前目錄找 `global.json`）。
- 建置與格式：`pwsh scripts/check.ps1 -Check Build,Format`。
- 提交前一定要跑架構測試：`dotnet test --project tests/MailDesk.Architecture.Tests`。它檢查專案的相依規則，也禁止產品程式碼中出現中日韓字串（介面文字必須在資源檔；協定資料表放在只含那張表的檔案，回報中提出加入例外清單）。
- 只跑相關的測試：`dotnet test --project tests/MailDesk.Core.Tests -- --filter-class "*ClassName"`（可重複 `--filter-class`）；Infrastructure 的單元測試在 `tests/MailDesk.Infrastructure.Tests`，需要 Dovecot 容器或重播伺服器的測試在 `tests/MailDesk.Integration.Tests`（需要 Docker；`DOCKER_HOST` 的處理已在測試基礎設施中）。
- 工具 shell 中的 `python` 是 Microsoft Store 的別名，執行會卡住；需要指令稿時用 pwsh 或 node。
- 不要執行端對端測試、不要開啟任何視窗或瀏覽器、不要搶前景（使用者正在用這台電腦）。

## 提交與回報

- 每完成一個可以建置、測試通過的段落就在你的 worktree 提交一次（訊息用台灣繁體中文，格式如 `feat(sync): …`）。不要推送、不要開 PR、不要合併到其他分支。工作被中斷時，已提交的段落就是接手的起點。
- 結束時回報（台灣繁體中文）：
  1. 完成的內容與公開的型別、方法（Wave 2 的同步執行者與帳號用例要用的介面，附簽章與一句用法）。
  2. 每條驗收條件的證據：執行的指令與結果（測試數量、通過與否），沒有做到或無法驗證的要明說。
  3. 對規格、契約、schema、共用檔案的修改建議，或你做的最小修改。
  4. 已知限制、風險與留給後續的事項。
  5. 你的分支名稱與最後一個 commit。
