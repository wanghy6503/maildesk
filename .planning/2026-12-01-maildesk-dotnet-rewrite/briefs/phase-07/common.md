# Phase 7 共同規則（每個 Subagent 都要遵守）

你是 MailDesk 專案（以 .NET 11 重寫的 Windows 郵件用戶端）Phase 7「撰寫、草稿與寄送」的一個平行任務的執行者。你在自己的 git worktree 中作業，基準是啟動訊息中寫明的 commit（分支 `feat/maildesk-rewrite`）。同時最多有另外兩個 Subagent 在各自的 worktree 做相鄰的任務；你只修改分派給你的範圍。

## 必讀

1. `docs/SPEC.md` 第 7 章（撰寫與草稿）與第 8 章（寄送與待寄匣）是本 Phase 的唯一規格來源。與你的任務相關的小節在任務說明中列出，但兩章都要讀過一次，以免與相鄰任務的假設衝突。常被引用的既有章節：第 3 章 3.5 ～ 3.13（識別鍵、討論串、副本與成員關係、寫入與變更集）、第 4 章 4.7 ～ 4.16（同步執行者、錯誤分類、資料夾、Gmail 模型、伺服器特例）、第 6 章 6.2 ～ 6.3、6.9 ～ 6.12（操作、投影、執行者、失敗與當機）。
2. `docs/adr/0016-compose-drafts-and-sending.md`（本 Phase 的決策與理由）、`docs/adr/0006-mail-protocols-and-sync-engine.md` 第 20 ～ 25 點、`docs/adr/0007-html-rendering-and-compose-editor.md` 第 13 ～ 21 點、`docs/GLOSSARY.md`。
3. 由 Main 定義的跨任務契約（你使用但不修改，除非任務說明明確允許）：`src/MailDesk.Core/Compose/ComposeIdentifiers.cs`、`src/MailDesk.Core/Sending/SendingIdentifiers.cs`、`src/MailDesk.Infrastructure/Sending/IDraftSubmissionParticipant.cs`、`src/MailDesk.Infrastructure/Scheduling/IScheduleHandler.cs`、`src/MailDesk.Infrastructure/Storage/Migrations/0005_compose.sql` ～ `0008_schedule.sql`。**移轉指令稿尚未發行**：擁有該資料表的任務（任務說明會寫明）可以修改自己那一份指令稿中的定義，並在回報中列出每一處修改與理由；不要修改別人的指令稿。
4. 協定與套件的實測行為在 `docs/notes/mailkit5-usage.md`（IMAP 的 APPEND、SEARCH、失敗語意；SMTP 的結果分類與凍結的位元組）。MailKit 5、MimeKit 5 晚於你的知識截止日，**以這份文件與套件內附的文件為準**，不要憑舊版的記憶寫 API 呼叫。
5. Legacy 的行為只作為參考，規格已經逐條整理並標出刻意修正之處（7.13、8.13）；需要細節時讀 `.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-04-compose-send-content.md`。

## 之前的結果

Phase 1 ～ 6 已完成：儲存（單一寫入者、變更集、即時查詢、內容檔案區）、帳號與同步執行者（`AccountSyncActor`）、閱讀區（`src/web/src/reader` 與 `src/MailDesk.Desktop/Reading`）、操作日誌（`IMailOperations`、`OperationLog`、投影、復原）。這些程式碼由 Main 維護，你只使用、不修改（任務說明明確允許的例外除外）。Phase 1 有一個編輯器的原型（`src/web/src/editor`、`tests/MailDesk.WebView.Tests/Editor`），P07-02 與 P07-03 以它為起點。

介面層（Presentation、Desktop）只參考 Core，不使用 Infrastructure 的型別。你的公開 API 要讓「不讀你的實作就能正確使用」：型別與方法的文件註解寫清楚前置條件、回傳的意義與失敗的方式。

## 不可違反

- **共用檔案由 Main 維護，你不修改**：`MailDesk.slnx`、`Directory.Packages.props`、`Directory.Build.props`、`.editorconfig`、`global.json`、所有 `*.csproj` 與 `packages.lock.json`（`src/web/package.json` 與 `package-lock.json` 例外：P07-02 可以新增釘選確切版本的網頁套件）、`docs/` 下的任何文件、`.planning/` 下的任何檔案、上面列出的契約檔、相依注入的註冊中不屬於你範圍的部分。需要變更時在回報中提出（說明原因與建議的內容）；若不改就完全無法進行，做最小的修改並在回報中醒目標示。你自己範圍內的新服務，請在你的範圍內提供 `Add…()` 註冊方法，由 Main 接到桌面程式。
- **規格有問題時不要默默偏離**：在回報中列出條文、問題與建議的改法；實作採用你建議的做法時要寫清楚。
- **註解規範**：程式碼與設定檔的註解使用台灣繁體中文，不得引用任何文件、檔案路徑、章節或編號（例如「見規格 7.4」「依 8.5 第 2 點」「ADR-0016」「M10」「R7」「D24」都不行，測試的註解與測試名稱也一樣）；需要的設計意圖與限制直接寫在註解裡。識別字與例外訊息使用英文。**整合時 Main 會掃描你的差異**，找到的要退回修改。
- **介面文字**放在你自己新建的資源檔（`XxxStrings.resx` 為台灣繁體中文、`XxxStrings.en.resx` 為英文）；命令標題才加進既有的 `CommandStrings`。產品程式碼中不得有寫死的中日韓文字（架構測試會擋）。
- **機密與個人資料**：日誌不記錄位址、主旨與內文。測試資料只用 `example.com`、`example.org`、`example.net`。
- **時間**：需要現在時間的地方注入 `TimeProvider`。
- **日誌**：`Microsoft.Extensions.Logging` 的 `ILogger` 與 `[LoggerMessage]`。
- **測試**：xunit v3（Microsoft Testing Platform）。測試方法名稱是英文的完整句子、以底線分隔（參考既有測試）。呼叫接受 `CancellationToken` 的方法時傳入 `TestContext.Current.CancellationToken`，不得以 `.Result`、`.Wait()` 同步等待。不放寬斷言來讓測試通過：實際行為與設計不符時，把實際行為固定在測試裡並回報。
- 建置把警告視為錯誤；`dotnet format` 必須沒有差異。在 Windows 以指令稿改寫檔案時保持 LF 換行（`.gitattributes` 規定 `eol=lf`）。

## 指令

- 一律在 worktree 的根目錄執行（`dotnet test` 從目前目錄找 `global.json`）。
- 建置與格式：`pwsh scripts/check.ps1 -Check Build,Format`；網頁資產：`pwsh scripts/check.ps1 -Check Web`（或在 `src/web` 執行 `npm run check`）。
- 提交前一定要跑架構測試：`dotnet test --project tests/MailDesk.Architecture.Tests`（專案相依規則、禁止產品程式碼中出現中日韓字串、資源檔的英文版完整）。
- 只跑相關的測試：`dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-class "*ClassName"`（可重複 `--filter-class`），或 `--filter-namespace "*Storage*"`。測試篩選選項不同於 VSTest，以 `dotnet test --project <專案> --help` 查詢。
- Integration 測試（`tests/MailDesk.Integration.Tests`）使用 Docker 上的 Dovecot 與行程內的 SMTP 伺服器；使用者家目錄的 `~/.testcontainers.properties` 是 Java 版寫的，測試基礎設施已在程序內設定 `DOCKER_HOST` 繞過，不要修改那個檔案。
- 工具 shell 中的 `python` 是 Microsoft Store 的別名，執行會卡住；不要執行 `python`，需要指令稿時用 pwsh 或 node。
- **使用者正在用這台電腦**：不要擷取螢幕、不要送出作業系統層級的鍵盤或滑鼠輸入、不要把視窗帶到前景。平行階段**不執行桌面的端對端測試**（`MailDesk.E2E.Tests`）：介面以 ViewModel 與控制項測試驗證，對伺服器的行為以 Integration 測試驗證；`MailDesk.WebView.Tests` 中不需要前景的測試可以執行。桌面的端對端測試在整合之後由 Main 安排；你在回報中列出打算的端對端情境。
- **起點**：你的 worktree 可能是從較舊的 `origin/feat/maildesk-rewrite` 建立的。開始前先確認 `git log -1` 是啟動訊息寫明的基準 commit；不是時執行 `git reset --hard <基準>`（worktree 是新的，沒有需要保留的變更）。

## 提交與回報

- 每完成一個可以建置、測試通過的段落就在你的 worktree 提交一次（訊息用台灣繁體中文，格式如 `feat(compose): …`）。不要推送、不要開 PR、不要合併到其他分支。工作被中斷時，已提交的段落就是接手的起點。
- 結束時回報（台灣繁體中文）：
  1. 完成的內容與公開的型別、方法（之後的工作與整合要用的介面，附簽章與一句用法）。
  2. 每條驗收條件的證據：執行的指令與結果（測試數量、通過與否），沒有做到或無法驗證的要明說。
  3. 對規格、契約、共用檔案的修改建議，或你做的最小修改；你修改了自己擁有的移轉指令稿時列出每一處。
  4. 已知限制、風險與留給後續的事項（含打算的端對端情境）。
  5. 你的分支名稱與最後一個 commit。
