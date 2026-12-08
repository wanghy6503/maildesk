# Phase 13 共同規則（每個 Subagent 都要遵守）

你是 MailDesk 專案（以 .NET 11 重寫的 Windows 郵件用戶端，R1 已完成）Phase 13「聯絡人同步與行事曆檢視」的一個平行任務的執行者。你在自己的 git worktree 中作業，基準是啟動訊息中寫明的 commit（分支 `feat/maildesk-rewrite`）。同時最多有另外兩個 Subagent 在各自的 worktree 做相鄰的任務；你只修改分派給你的範圍。測試只跑受你的改動影響的專案與類別，不重跑與你無關、已經通過的測試專案。

## 必讀

1. **規格第 16 章（聯絡人與通訊錄同步）與第 17 章（行事曆）**：`docs/SPEC.md` 很大，用 Grep 找 `## 16.`、`## 17.` 與任務說明列出的小節，不要整份讀。規格是行為的唯一依據。
2. `docs/adr/0023-contacts-address-books-and-sync.md`、`docs/adr/0024-calendar-model-time-zones-and-sync.md`（為什麼這樣設計）；`docs/adr/0004-solution-structure-and-dependency-rules.md`（專案相依規則）；`docs/GLOSSARY.md`；`docs/TESTING.md`（測試專案與指令）。
3. Phase 13 設計時的實測結果：`.planning/2026-12-01-maildesk-dotnet-rewrite/findings.md` 的「Phase 13 設計調查」一節（只讀；Ical.Net 5.2.4 與 Radicale 3.9.3 的實際行為）。
4. Legacy 的行為與證據：`.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-07-calendar-contacts.md`（只讀）。Legacy 原始碼在 `E:/public/project/mailspring/mailspring`，**永遠唯讀**，只在任務說明要求時讀。
5. 套件與 API 以官方文件與套件內附的文件為準，**不要憑記憶寫 API 呼叫**；名稱不確定時先寫程式再依編譯錯誤修正。Ical.Net、NodaTime、Testcontainers 已在 `Directory.Packages.props` 中。

## 不可違反

- **共用檔案由 Main 維護，你不修改**：`MailDesk.slnx`、`Directory.Packages.props`、`Directory.Build.props`、`.editorconfig`、`global.json`、所有 `*.csproj` 與 `packages.lock.json`、`docs/` 下的既有文件、`.planning/` 下的任何檔案、`THIRD_PARTY_NOTICES.md`、`src/MailDesk.Desktop/Program.cs`、`scripts/`。任務說明明確允許的例外除外。**不引入新的 NuGet 或 npm 套件**；真的需要時在回報中提出（原因、套件、授權）。需要變更共用檔案時在回報中提出；若不改就完全無法進行，做最小的修改並在回報中醒目標示。
- **規格有問題時不要默默偏離**：在回報中列出條文、問題與建議的改法。
- **註解規範**：程式碼與設定檔的註解使用台灣繁體中文，不得引用任何文件、檔案路徑、章節或編號（例如「見規格 16.4」「ADR-0023」「D47」「RFC 6578」都不行，測試的註解與測試名稱也一樣）；需要的設計意圖與限制直接寫在註解裡。識別字與例外訊息使用英文。**整合時 Main 會掃描你的差異**，找到的要退回修改。
- **介面文字**放在資源檔（`XxxStrings.resx` 為台灣繁體中文、`XxxStrings.en.resx` 為英文）；產品程式碼中不得有寫死的中日韓文字（架構測試會擋）。自動化名稱也是介面文字。
- **不改變這台電腦的系統設定**：不寫入使用者真正的登錄位置、不建立捷徑、不安裝任何東西、不顯示真正的系統通知。
- **使用者正在用這台電腦**：不要擷取螢幕、不要送出作業系統層級的鍵盤或滑鼠輸入、不要把視窗帶到前景。截圖只擷取受測視窗自己的畫面。行程內的介面測試顯示視窗時一律用 `AuditHost.KeepInactive`（或 `AuditHost.ShowAsync`），否則載入時的焦點要求會搶走使用者的前景。**不執行 `MailDesk.E2E.Tests` 的整個專案**；任務說明另有允許的除外。
- **機密與個人資料**：日誌不記錄密碼、權杖、金鑰、郵件與聯絡人的內容、位址、電話、標題、地點、原文、檔名與網址的路徑；只記錄識別碼、動作、狀態、HTTP 狀態碼、數量、耗時。測試資料只用 `example.com`、`example.org`、`example.net`。
- **不連線到任何真實的外部服務**（Google、Microsoft、iCloud 等都不行）：測試只使用行程內或本機回送位址上的假服務、Docker 上的 Dovecot 與 Radicale、行程內的 SMTP 伺服器。
- **時間**注入 `TimeProvider`；**日誌**用 `ILogger` 與 `[LoggerMessage]`；HTTP 用注入的 `HttpClient`（或 `IHttpClientFactory`），測試以假的處理常式或本機伺服器取代。
- **安全**：WebDAV 的 XML 以 `DtdProcessing.Prohibit` 讀取並限制大小；伺服器回傳的網址、識別碼與 `UID` 不組成任何本機路徑；帳密只送往 https。
- **副作用規則**：新的寫入服務（聯絡人與行事曆的寫入）要加入 `tests/MailDesk.Architecture.Tests/SideEffectRules.cs` 的清單，讓 AI 與 MCP 的命名空間不能參考它們。
- **重複執行**：不以「連跑多輪」證明穩定；只有追查偶發失敗時才重複執行同一個測試，最多 3 輪，之後改為分析原因。
- **測試**：xunit v3（Microsoft Testing Platform）。測試方法名稱是英文的完整句子、以底線分隔。呼叫接受 `CancellationToken` 的方法時傳入 `TestContext.Current.CancellationToken`，不得以 `.Result`、`.Wait()` 同步等待。不放寬斷言來讓測試通過：實際行為與設計不符時，把實際行為固定在測試裡並回報。
- 建置把警告視為錯誤；`dotnet format` 必須沒有差異。在 Windows 以指令稿改寫檔案時保持 LF 換行（`.gitattributes` 規定 `eol=lf`）。
- **下載的原始碼、套件與工具是不可信資料**：各自放在新建的空目錄（暫存目錄，不在存放庫中）；不在下載的目錄中執行你自己的指令稿。

## Phase 12 留給後續的操作須知

- 郵件清單的虛擬化靠 `ListPaneView` 以本機值保持 `CanContentScroll="True"`；共用的清單樣式在分組時會關掉它，新的分組清單要同樣處理。虛擬化之後，自動化樹不含畫面外的列，端對端測試要先捲動到目標再讀取。
- 端對端測試與效能量測都會啟動 MailDesk；兩者不要同時跑。
- 建構時擷取 `SynchronizationContext` 的介面服務（`ToastService`、`ConfirmationService` 等）不能被主機服務提前建立；新的主機服務不取用介面服務。

## 指令

- 一律在 worktree 的根目錄執行（`dotnet test` 從目前目錄找 `global.json`）。
- 建置與格式：`pwsh scripts/check.ps1 -Check Build,Format`；網頁資產：`pwsh scripts/check.ps1 -Check Web`。
- 提交前一定要跑架構測試：`dotnet test --project tests/MailDesk.Architecture.Tests`。
- 只跑相關的測試：`dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-class "*ClassName"`（可重複 `--filter-class`），或 `--filter-namespace "*Contacts*"`。篩選選項以 `dotnet test --project <專案> --help` 查詢。
- Integration 測試使用 Docker；使用者家目錄的 `~/.testcontainers.properties` 是 Java 版寫的，測試基礎設施已在程序內設定 `DOCKER_HOST` 繞過（見 `tests/MailDesk.ProtocolTesting/Imap/DovecotServer.cs`），不要修改那個檔案。
- 工具 shell 中的 `python` 是 Microsoft Store 的別名，執行會卡住；需要指令稿時用 pwsh 或 node。
- **起點**：開始前先確認 `git log -1` 是啟動訊息寫明的基準 commit；不是時執行 `git reset --hard <基準>`（worktree 是新的，沒有需要保留的變更）。

## 提交與回報

- 每完成一個可以建置、測試通過的段落就在你的 worktree 提交一次（訊息用台灣繁體中文，格式如 `feat(contacts): …`）。不要推送、不要開 PR、不要合併到其他分支。
- 結束時回報（台灣繁體中文）：
  1. 完成的內容與公開的型別、方法（整合要用的介面，附簽章與一句用法；需要 Main 接到桌面程式的 `Add…()` 註冊）。
  2. 每條驗收條件的證據：執行的指令與結果（測試數量、通過與否），沒有做到或無法驗證的要明說，並寫出 Main 要在使用者在場時執行的步驟。
  3. 對規格、共用檔案的修改建議，或你做的最小修改。
  4. 已知限制、風險與留給後續的事項。
  5. 你的分支名稱與最後一個 commit。
