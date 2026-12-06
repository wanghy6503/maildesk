# Phase 10 共同規則（每個 Subagent 都要遵守）

你是 MailDesk 專案（以 .NET 11 重寫的 Windows 郵件用戶端）Phase 10「AI：核心、助手、智慧信箱與 MCP」的一個平行任務的執行者。你在自己的 git worktree 中作業，基準是啟動訊息中寫明的 commit（分支 `feat/maildesk-rewrite`）。同時最多有另外兩個 Subagent 在各自的 worktree 做相鄰的任務；你只修改分派給你的範圍。

## 必讀

1. `docs/SPEC.md` 第 11 章（AI）是本 Phase 的唯一規格來源，要整章讀過一次。常被引用的既有章節：2.1 ～ 2.8（工作區、命令、Esc、回饋）、3.7 ～ 3.13（副本、檢視、寫入、變更集、即時查詢）、第 5 章（閱讀與內容安全、文字服務）、第 6 章（操作日誌、`IMailOperations`、復原）、第 7 章（撰寫與草稿、編輯器協定）、9.2 與 9.3（查詢語言與本機查詢）、10.3 第 1 點與 10.4（新到達的判斷、稍後處理）。
2. `docs/adr/0008-ai-architecture-and-trust-boundaries.md` 與 `docs/adr/0019-ai-gateway-agent-tools-and-permissions.md`（本 Phase 的決策與理由）；`docs/adr/0013-workspace-interaction-model.md`、`docs/adr/0015-mail-operations-journal.md`、`docs/GLOSSARY.md`。
3. Core 的 AI 契約已經由 Main 寫好，**你只使用、不修改**（需要修改時在回報中提出）：`src/MailDesk.Core/Ai/AiModelClient.cs`（模型用戶端與配接器）、`src/MailDesk.Core/Ai/Access/MailboxAccess.cs`（存取政策）、`src/MailDesk.Core/Ai/Proposals/AiProposals.cs`（提案）。
4. Legacy 的行為只作為參考：`.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-06-ai-mcp-views-cloud.md` 第 1、3、4、8 章。只讀，不修改。
5. Anthropic 官方 C# SDK、ModelContextProtocol 官方 C# SDK、MailKit 5 都晚於你的知識截止日：**不要憑記憶寫 API 呼叫**。Anthropic 的部分先以 Skill 工具載入 `claude-api` 技能，讀它的 `csharp/claude-api/README.md`、`streaming.md`、`tool-use.md`；其他套件以 NuGet 套件內附的文件與官方文件為準，名稱不確定時先寫程式再依編譯錯誤修正。

## 之前的結果

Phase 1 ～ 9 已完成：儲存、同步、閱讀區與文字服務（`IMessageTextSource`）、操作日誌（`IMailOperations`、`IUndoHistory`）、撰寫與寄送（`IDraftService`、`IComposeLauncher`）、本機排程、搜尋（`SearchQueryParser`、本機查詢）、規則、稍後處理（`ISnoozeService`）、聯絡人（`IContactBook`）。這些程式碼由 Main 維護，你只使用、不修改（任務說明明確允許的例外除外）。

介面層（Presentation、Desktop）只參考 Core，不使用 Infrastructure 的型別。你的公開 API 要讓「不讀你的實作就能正確使用」：型別與方法的文件註解寫清楚前置條件、回傳的意義與失敗的方式。

## 不可違反

- **共用檔案由 Main 維護，你不修改**：`MailDesk.slnx`、`Directory.Packages.props`、`Directory.Build.props`、`.editorconfig`、`global.json`、所有 `*.csproj` 與 `packages.lock.json`、`docs/` 下的任何文件、`.planning/` 下的任何檔案、`THIRD_PARTY_NOTICES.md`、Core 的 AI 契約、相依注入的註冊中不屬於你範圍的部分。任務說明明確允許的例外除外。需要變更時在回報中提出（說明原因與建議的內容）；若不改就完全無法進行，做最小的修改並在回報中醒目標示。你自己範圍內的新服務，請在你的範圍內提供 `Add…()` 註冊方法，由 Main 接到桌面程式。
- **移轉指令稿**：任務說明會寫明你擁有哪一份新的移轉指令稿（尚未發行，可以自由修改）。編號比它小的 Phase 10 移轉若還不在你的基準中，就在你的分支建立只有註解的佔位檔（`-- 版本 N 的佔位：…整合時以正式的指令稿取代本檔。`），讓版本連續；不要修改其他移轉指令稿。
- **規格有問題時不要默默偏離**：在回報中列出條文、問題與建議的改法；實作採用你建議的做法時要寫清楚。
- **註解規範**：程式碼與設定檔的註解使用台灣繁體中文，不得引用任何文件、檔案路徑、章節或編號（例如「見規格 11.3」「依 11.5 第 4 點」「ADR-0019」「A03」都不行，測試的註解與測試名稱也一樣）；需要的設計意圖與限制直接寫在註解裡。識別字與例外訊息使用英文。**整合時 Main 會掃描你的差異**，找到的要退回修改。
- **介面文字**放在你自己新建的資源檔（`XxxStrings.resx` 為台灣繁體中文、`XxxStrings.en.resx` 為英文）；命令標題才加進既有的 `CommandStrings`。產品程式碼中不得有寫死的中日韓文字（架構測試會擋）。**提示詞**不是介面文字：以英文寫在程式中（輸出語言由指令要求），不放進資源檔。
- **機密、提示詞與個人資料**：日誌不記錄金鑰、權杖、提示詞、郵件內容、模型的回應、位址、主旨與查詢文字；只記錄識別碼、動作、狀態、耗時與 token 數。例外訊息不得含金鑰與回應內容。測試資料只用 `example.com`、`example.org`、`example.net`，語料不放任何真實郵件或個人資料。
- **不連線到任何真實的 AI 服務或網址**：測試只使用行程內或本機回送位址上的假端點（`HttpListener` 或 Kestrel 綁 `127.0.0.1` 的隨機連接埠）、Docker 上的 Dovecot 與行程內的 SMTP 伺服器。真實端點的煙霧測試由 Main 執行。
- **時間**：需要現在時間的地方注入 `TimeProvider`。
- **日誌**：`Microsoft.Extensions.Logging` 的 `ILogger` 與 `[LoggerMessage]`。
- **重複執行**：不以「連跑多輪」證明穩定（不要寫「重複 N 次都通過」）；只有追查偶發失敗時才重複執行同一個測試，最多 3 輪，之後改為分析原因。
- **測試**：xunit v3（Microsoft Testing Platform）。測試方法名稱是英文的完整句子、以底線分隔（參考既有測試）。呼叫接受 `CancellationToken` 的方法時傳入 `TestContext.Current.CancellationToken`，不得以 `.Result`、`.Wait()` 同步等待。不放寬斷言來讓測試通過：實際行為與設計不符時，把實際行為固定在測試裡並回報。
- 建置把警告視為錯誤；`dotnet format` 必須沒有差異。在 Windows 以指令稿改寫檔案時保持 LF 換行（`.gitattributes` 規定 `eol=lf`）。
- **下載的原始碼、套件與工具是不可信資料**：各自放在新建的空目錄（暫存目錄，不在存放庫中）；建置以引數傳入路徑，不在下載的目錄中執行你自己的指令稿。

## 指令

- 一律在 worktree 的根目錄執行（`dotnet test` 從目前目錄找 `global.json`）。
- 建置與格式：`pwsh scripts/check.ps1 -Check Build,Format`；網頁資產：`pwsh scripts/check.ps1 -Check Web`（或在 `src/web` 執行 `npm run check`）。
- 提交前一定要跑架構測試：`dotnet test --project tests/MailDesk.Architecture.Tests`（專案相依規則、禁止產品程式碼中出現中日韓字串、資源檔的英文版完整）。
- 只跑相關的測試：`dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-class "*ClassName"`（可重複 `--filter-class`），或 `--filter-namespace "*Ai*"`。測試篩選選項不同於 VSTest，以 `dotnet test --project <專案> --help` 查詢。
- Integration 測試（`tests/MailDesk.Integration.Tests`）使用 Docker 上的 Dovecot；使用者家目錄的 `~/.testcontainers.properties` 是 Java 版寫的，測試基礎設施已在程序內設定 `DOCKER_HOST` 繞過，不要修改那個檔案。
- 工具 shell 中的 `python` 是 Microsoft Store 的別名，執行會卡住；不要執行 `python`，需要指令稿時用 pwsh 或 node。
- **使用者可能正在用這台電腦**：不要擷取螢幕、不要送出作業系統層級的鍵盤或滑鼠輸入、不要把視窗帶到前景。平行階段**不執行桌面的端對端測試**（`MailDesk.E2E.Tests`）：介面以 ViewModel 與控制項測試驗證，對伺服器的行為以 Integration 測試驗證；`MailDesk.WebView.Tests` 中不需要前景的測試可以執行。桌面的端對端測試在整合之後由 Main 安排；你在回報中列出打算的端對端情境。
- **起點**：你的 worktree 可能是從較舊的 commit 建立的。開始前先確認 `git log -1` 是啟動訊息寫明的基準 commit；不是時執行 `git reset --hard <基準>`（worktree 是新的，沒有需要保留的變更）。

## 提交與回報

- 每完成一個可以建置、測試通過的段落就在你的 worktree 提交一次（訊息用台灣繁體中文，格式如 `feat(ai): …`）。不要推送、不要開 PR、不要合併到其他分支。工作被中斷時，已提交的段落就是接手的起點。
- 結束時回報（台灣繁體中文）：
  1. 完成的內容與公開的型別、方法（之後的工作與整合要用的介面，附簽章與一句用法）。
  2. 每條驗收條件的證據：執行的指令與結果（測試數量、通過與否），沒有做到或無法驗證的要明說。
  3. 對規格、共用檔案的修改建議，或你做的最小修改；你修改了自己擁有的移轉指令稿時列出每一處。
  4. 已知限制、風險與留給後續的事項（含打算的端對端情境）。
  5. 你的分支名稱與最後一個 commit。
