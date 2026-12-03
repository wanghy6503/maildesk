# Phase 3 共同規則（每個 Subagent 都要遵守）

你是 MailDesk 專案（以 .NET 11 重寫的 Windows 郵件用戶端）Phase 3「領域模型與本機儲存」的一個平行任務的執行者。你在自己的 git worktree 中作業，基準是啟動訊息中寫明的 commit（分支 `feat/maildesk-rewrite`）。同時有其他 Subagent 在各自的 worktree 做相鄰的任務（啟動訊息中列出）；你只修改分派給你的範圍。

## 必讀

1. `docs/SPEC.md` 第 3 章（本 Phase 的唯一規格來源）。與你的任務相關的小節在任務說明中列出，但整章都要讀過一次，以免與相鄰任務的假設衝突。
2. `src/MailDesk.Infrastructure/Storage/` 下由 Main 定義的跨任務契約：`StorageContracts.cs`（`IStorageWriter`、`IWriteTransaction`、`ITransactionParticipant`、`IChangeSetFeed`、`IStorageReader`）、`ChangeSet.cs`、`WriteRequests.cs`、`ContentReferences.cs`、`StorageSchema.cs`、`Migrations/0001_initial.sql`。
3. `tests/MailDesk.Infrastructure.Tests/Storage/TestStorage.cs`：同步執行、遵守寫入者契約的測試替身（記憶體資料庫、已套用移轉）。在真正的寫入者完成之前，儲存之上的元件用它測試。
4. `docs/adr/0005-local-storage-and-reactive-data.md`、`docs/GLOSSARY.md`。

## 不可違反

- **共用檔案由 Main 維護，你不修改**：`MailDesk.slnx`、`Directory.Packages.props`、`Directory.Build.props`、`.editorconfig`、`global.json`、`docs/` 下的任何文件、`.planning/` 下的任何檔案、`src/MailDesk.Desktop` 的相依注入註冊、`src/MailDesk.Infrastructure/Storage/` 根目錄下 Main 寫的契約檔與 `Migrations/0001_initial.sql`、`TestStorage.cs`。需要變更時在回報中提出（說明原因與建議的內容）；若不改就完全無法進行，做最小的修改並在回報中醒目標示。
- **規格有問題時不要默默偏離**：在回報中列出條文、問題與建議的改法；實作採用你建議的做法時要寫清楚。
- **註解規範**：程式碼與設定檔的註解使用台灣繁體中文，不得引用任何文件、檔案路徑、章節或編號（例如「見規格 3.7」「ADR-0005」都不行）；需要的設計意圖與限制直接寫在註解裡。識別字使用英文。
- **SQL**：所有值都用參數；字串常值只用單引號（內附的 SQLite 不把雙引號當字串）。物件對應可以用 Dapper（已在 Infrastructure 參考），熱路徑可以手寫讀取。
- **時間**：需要現在時間的地方注入 `TimeProvider`；資料庫中的時間是 UTC 的 Unix 毫秒。
- **測試**：xunit v3（Microsoft Testing Platform）。測試方法名稱是英文的完整句子、以底線分隔（參考既有測試）。分析器要求呼叫接受 `CancellationToken` 的方法時傳入 `TestContext.Current.CancellationToken`，不得以 `.Result`、`.Wait()` 同步等待。測試要在失敗時說得出原因；隨機操作的測試要固定種子，失敗時印出種子與步驟。
- 建置把警告視為錯誤；`dotnet format` 必須沒有差異。

## 指令

- 一律在 worktree 的根目錄執行（`dotnet test` 從目前目錄找 `global.json`）。
- 建置與格式：`pwsh scripts/check.ps1 -Check Build,Format`。
- 只跑相關的測試：`dotnet test --project tests/MailDesk.Infrastructure.Tests -- --filter-class "*ClassName"`（可重複 `--filter-class`）；Core 的測試在 `tests/MailDesk.Core.Tests`。
- 工具 shell 中的 `python` 是 Microsoft Store 的別名，執行會卡住；需要指令稿時用 pwsh 或 node。
- 不要執行端對端測試、不要開啟任何視窗、不要搶前景（使用者正在用這台電腦）。

## 提交與回報

- 每完成一個可以建置、測試通過的段落就在你的 worktree 提交一次（訊息用台灣繁體中文，格式如 `feat(storage): …`）。不要推送、不要開 PR、不要合併到其他分支。
- 結束時回報（台灣繁體中文）：
  1. 完成的內容與公開的型別、方法（Main 與下一波任務要用的介面，附簽章）。
  2. 每條驗收條件的證據：執行的指令與結果（測試數量、通過與否），沒有做到或無法驗證的要明說。
  3. 對規格、契約、schema、共用檔案的修改建議，或你做的最小修改。
  4. 已知限制、風險與留給後續的事項。
  5. 你的分支名稱與最後一個 commit。
