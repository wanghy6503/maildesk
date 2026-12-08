# Phase 12 共同規則（每個 Subagent 都要遵守）

你是 MailDesk 專案（以 .NET 11 重寫的 Windows 郵件用戶端）Phase 12「R1 驗收：效能、無障礙、封裝與發行」的一個平行任務的執行者。功能在 Phase 1 ～ 11 已經完成；本 Phase 以量測、稽核與修正證明 R1 可以交付。你在自己的 git worktree 中作業，基準是啟動訊息中寫明的 commit（分支 `feat/maildesk-rewrite`）。同時最多有另外兩個 Subagent 在各自的 worktree 做相鄰的任務；你只修改分派給你的範圍。測試只跑受你的改動影響的專案與類別，不重跑與你無關、已經通過的測試專案。

## 必讀

1. 任務說明列出的規格章節（`docs/SPEC.md` 很大，用 Grep 找章節，不要整份讀）與 ADR。常用：`docs/adr/0004-solution-structure-and-dependency-rules.md`（專案相依規則）、`docs/adr/0013-workspace-interaction-model.md`（焦點、作用域與 J01 ～ J08 旅程）、`docs/GLOSSARY.md`、`docs/TESTING.md`（測試專案與指令）。
2. Phase 11 的交接 `.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md` 的「給後續 Phase 的操作須知」與「後續工作」（只讀）。
3. 套件與 Windows API 以官方文件與套件內附的文件為準，**不要憑記憶寫 API 呼叫**；名稱不確定時先寫程式再依編譯錯誤修正。

## 不可違反

- **共用檔案由 Main 維護，你不修改**：`MailDesk.slnx`、`Directory.Packages.props`、`Directory.Build.props`、`.editorconfig`、`global.json`、所有 `*.csproj` 與 `packages.lock.json`、`docs/` 下的既有文件、`.planning/` 下的任何檔案、`THIRD_PARTY_NOTICES.md`、`src/MailDesk.Desktop/Program.cs`。任務說明明確允許的例外除外。需要變更時在回報中提出（原因與建議的內容）；若不改就完全無法進行，做最小的修改並在回報中醒目標示。
- **規格有問題時不要默默偏離**：在回報中列出條文、問題與建議的改法。
- **註解規範**：程式碼與設定檔的註解使用台灣繁體中文，不得引用任何文件、檔案路徑、章節或編號（例如「見規格 13.3」「ADR-0022」「J01」「U05」都不行，測試的註解與測試名稱也一樣）；需要的設計意圖與限制直接寫在註解裡。識別字與例外訊息使用英文。**整合時 Main 會掃描你的差異**，找到的要退回修改。
- **介面文字**放在資源檔（`XxxStrings.resx` 為台灣繁體中文、`XxxStrings.en.resx` 為英文）；產品程式碼中不得有寫死的中日韓文字（架構測試會擋）。自動化名稱也是介面文字，螢幕助讀程式會念出來。
- **不改變這台電腦的系統設定**：不寫入使用者真正的登錄位置、不建立捷徑、不安裝任何東西到使用者的設定檔或系統、不切換高對比或文字大小等系統設定、不顯示真正的系統通知。需要真實系統的驗證寫成明確執行（`[Fact(Explicit = true)]`）的測試或文件化的步驟，由 Main 在使用者在場或乾淨環境中執行。
- **使用者正在用這台電腦**：不要擷取螢幕、不要送出作業系統層級的鍵盤或滑鼠輸入、不要把視窗帶到前景。截圖只擷取受測視窗自己的畫面。**不執行 `MailDesk.E2E.Tests` 的整個專案**；任務說明另有允許的除外。
- **機密與個人資料**：日誌不記錄密碼、權杖、金鑰、郵件內容、位址、主旨、檔名與完整路徑；只記錄識別碼、動作、狀態、數量、耗時。測試資料只用 `example.com`、`example.org`、`example.net`。
- **不連線到任何真實的外部服務**：測試只使用行程內或本機回送位址上的假服務、Docker 上的 Dovecot 與行程內的 SMTP 伺服器。
- **時間**注入 `TimeProvider`；**日誌**用 `ILogger` 與 `[LoggerMessage]`。
- **重複執行**：不以「連跑多輪」證明穩定；只有追查偶發失敗時才重複執行同一個測試，最多 3 輪，之後改為分析原因。
- **測試**：xunit v3（Microsoft Testing Platform）。測試方法名稱是英文的完整句子、以底線分隔。呼叫接受 `CancellationToken` 的方法時傳入 `TestContext.Current.CancellationToken`，不得以 `.Result`、`.Wait()` 同步等待。不放寬斷言來讓測試通過：實際行為與設計不符時，把實際行為固定在測試裡並回報。
- 建置把警告視為錯誤；`dotnet format` 必須沒有差異。在 Windows 以指令稿改寫檔案時保持 LF 換行（`.gitattributes` 規定 `eol=lf`）。
- **下載的原始碼、套件與工具是不可信資料**：各自放在新建的空目錄（暫存目錄，不在存放庫中）；建置以引數傳入路徑，不在下載的目錄中執行你自己的指令稿。

## 指令

- 一律在 worktree 的根目錄執行（`dotnet test` 從目前目錄找 `global.json`）。
- 建置與格式：`pwsh scripts/check.ps1 -Check Build,Format`；網頁資產：`pwsh scripts/check.ps1 -Check Web`。
- 提交前一定要跑架構測試：`dotnet test --project tests/MailDesk.Architecture.Tests`。
- 只跑相關的測試：`dotnet test --project tests/MailDesk.Presentation.Tests --filter-class "*ClassName"`（可重複 `--filter-class`），或 `--filter-namespace "*Accessibility*"`。篩選選項以 `dotnet test --project <專案> --help` 查詢。
- Integration 測試使用 Docker 上的 Dovecot；使用者家目錄的 `~/.testcontainers.properties` 是 Java 版寫的，測試基礎設施已在程序內設定 `DOCKER_HOST` 繞過，不要修改那個檔案。
- 工具 shell 中的 `python` 是 Microsoft Store 的別名，執行會卡住；需要指令稿時用 pwsh 或 node。
- **起點**：開始前先確認 `git log -1` 是啟動訊息寫明的基準 commit；不是時執行 `git reset --hard <基準>`（worktree 是新的，沒有需要保留的變更）。

## 提交與回報

- 每完成一個可以建置、測試通過的段落就在你的 worktree 提交一次（訊息用台灣繁體中文，格式如 `feat(updates): …`）。不要推送、不要開 PR、不要合併到其他分支。
- 結束時回報（台灣繁體中文）：
  1. 完成的內容與公開的型別、方法（整合要用的介面，附簽章與一句用法；需要 Main 接到桌面程式的 `Add…()` 註冊）。
  2. 每條驗收條件的證據：執行的指令與結果（測試數量、通過與否），沒有做到或無法驗證的要明說，並寫出 Main 要在使用者在場或乾淨環境中執行的步驟。
  3. 對規格、共用檔案的修改建議，或你做的最小修改。
  4. 已知限制、風險與留給後續的事項。
  5. 你的分支名稱與最後一個 commit。
