# Phase 6 共同規則（每個 Subagent 都要遵守）

你是 MailDesk 專案（以 .NET 11 重寫的 Windows 郵件用戶端）Phase 6「郵件操作、離線日誌與復原」的一個平行任務的執行者。你在自己的 git worktree 中作業，基準是啟動訊息中寫明的 commit（分支 `feat/maildesk-rewrite`）。同時有其他 Subagent 在各自的 worktree 做相鄰的任務（見下方的分工）；你只修改分派給你的範圍。

## 必讀

1. `docs/SPEC.md` 第 6 章（本 Phase 的唯一規格來源）。與你的任務相關的小節在任務說明中列出，但整章都要讀過一次，以免與相鄰任務的假設衝突。第 3 章的 3.7 ～ 3.13、3.17（副本、旗標、成員關係、寫入與變更集）與第 4 章的 4.9 ～ 4.13（資料夾、Gmail 模型、檢查點、同步規劃與寫入）常被引用。
2. `docs/adr/0015-mail-operations-journal.md`（本 Phase 的決策與理由）、`docs/adr/0006-mail-protocols-and-sync-engine.md` 第 16 ～ 19 點、`docs/adr/0013-workspace-interaction-model.md`、`docs/GLOSSARY.md` 的「同步與操作」。
3. 由 Main 定義的跨任務契約（你使用但不修改）：`src/MailDesk.Core/Operations/`（`OperationPlan.cs`、`OperationFacts.cs`、`MailActions.cs`、`MailOperationServices.cs`）與 `src/MailDesk.Infrastructure/Storage/Migrations/0004_operations.sql`。契約的測試在 `tests/MailDesk.Core.Tests/Operations/OperationPlanTests.cs` 與 `tests/MailDesk.Infrastructure.Tests/Storage/Operations/OperationSchemaTests.cs`。
4. Legacy 的行為只作為參考，規格已經逐列整理並標出刻意修正之處（6.17）；需要細節時讀 `.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-01-data-tasks-bridge.md` 第 2、5、6 章與 `legacy-02-sync-engine.md` 第 3.5 ～ 3.6 節、第 5 章。

## Wave 1 的分工

| 項目 | 範圍 | 與你的關係 |
|------|------|------------|
| P06-02 意圖日誌與投影 | `src/MailDesk.Infrastructure/Storage/Operations/`（新）、`Storage/Mail/` 中投影、孤兒清除、世代重設與刪除集合的部分、`Storage/Reading/` 與 `Storage/Lists/` 的讀取端、`Storage/Maintenance/`，對應的測試 | 寫入與投影；`IMailOperations` 的實作以 `IMailActionPlanner` 介面取得策略，不依賴 P06-03 的實作 |
| P06-03 郵件動作策略 | `src/MailDesk.Core/Operations/` 的新檔案（不改上面列的契約檔）、`tests/MailDesk.Core.Tests/Operations/` 的新檔案 | 純邏輯，不碰任何儲存 |

IMAP 的回寫執行（P06-04）、復原（P06-05）、操作介面（P06-06）在 Wave 2，由其他 Subagent 以你們的公開 API 實作。所以你的公開 API 要讓「不讀你的實作就能正確使用」：型別與方法的文件註解寫清楚前置條件、回傳的意義與失敗的方式。

## 不可違反

- **共用檔案由 Main 維護，你不修改**：`MailDesk.slnx`、`Directory.Packages.props`、`Directory.Build.props`、`.editorconfig`、`global.json`、所有 `*.csproj` 與 `packages.lock.json`、`docs/` 下的任何文件、`.planning/` 下的任何檔案、上面列出的契約檔與 `Migrations/` 下的移轉指令稿、相依注入的註冊中不屬於你範圍的部分。需要變更時在回報中提出（說明原因與建議的內容）；若不改就完全無法進行，做最小的修改並在回報中醒目標示。你自己範圍內的新服務，請在你的範圍內提供 `Add…()` 註冊方法，由 Main 接到桌面程式。
- **規格有問題時不要默默偏離**：在回報中列出條文、問題與建議的改法；實作採用你建議的做法時要寫清楚。
- **同步的寫入路徑不改**：同步仍然只寫已確認狀態（副本、旗標、標籤指派）；投影只在重算時套上操作。需要改動同步寫入的呼叫端時先在回報中提出。
- **註解規範**：程式碼與設定檔的註解使用台灣繁體中文，不得引用任何文件、檔案路徑、章節或編號（例如「見規格 6.3」「ADR-0015」「M07」都不行）；需要的設計意圖與限制直接寫在註解裡。識別字與例外訊息使用英文。
- **介面文字**放在資源檔（`XxxStrings.resx` 為台灣繁體中文、`XxxStrings.en.resx` 為英文）；本 Wave 的兩個任務都不應該需要介面文字。
- **機密與個人資料**：日誌不記錄位址、主旨與內文。測試資料只用 `example.com`、`example.org`、`example.net`。
- **時間**：需要現在時間的地方注入 `TimeProvider`。
- **日誌**：`Microsoft.Extensions.Logging` 的 `ILogger` 與 `[LoggerMessage]`。
- **測試**：xunit v3（Microsoft Testing Platform）。測試方法名稱是英文的完整句子、以底線分隔（參考既有測試）。呼叫接受 `CancellationToken` 的方法時傳入 `TestContext.Current.CancellationToken`，不得以 `.Result`、`.Wait()` 同步等待。不放寬斷言來讓測試通過：實際行為與設計不符時，把實際行為固定在測試裡並回報。
- 建置把警告視為錯誤；`dotnet format` 必須沒有差異。

## 指令

- 一律在 worktree 的根目錄執行（`dotnet test` 從目前目錄找 `global.json`）。
- 建置與格式：`pwsh scripts/check.ps1 -Check Build,Format`。
- 提交前一定要跑架構測試：`dotnet test --project tests/MailDesk.Architecture.Tests`（專案相依規則、禁止產品程式碼中出現中日韓字串、資源檔的英文版完整）。
- 只跑相關的測試：`dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-class "*ClassName"`（可重複 `--filter-class`），或 `--filter-namespace "*Storage*"`。
- 工具 shell 中的 `python` 是 Microsoft Store 的別名，執行會卡住；需要指令稿時用 pwsh 或 node。
- **使用者正在用這台電腦**：不要擷取螢幕、不要送出作業系統層級的鍵盤或滑鼠輸入、不要把視窗帶到前景。本 Wave 不需要執行端對端測試。

## 提交與回報

- 每完成一個可以建置、測試通過的段落就在你的 worktree 提交一次（訊息用台灣繁體中文，格式如 `feat(operations): …`）。不要推送、不要開 PR、不要合併到其他分支。工作被中斷時，已提交的段落就是接手的起點。
- 結束時回報（台灣繁體中文）：
  1. 完成的內容與公開的型別、方法（Wave 2 要用的介面，附簽章與一句用法）。
  2. 每條驗收條件的證據：執行的指令與結果（測試數量、通過與否），沒有做到或無法驗證的要明說。
  3. 對規格、契約、共用檔案的修改建議，或你做的最小修改。
  4. 已知限制、風險與留給後續的事項。
  5. 你的分支名稱與最後一個 commit。
