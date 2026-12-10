# Phase 14 共同規則（每個 Subagent 都要遵守）

你是 MailDesk 專案（以 .NET 11 重寫的 Windows 郵件用戶端，R1 與 Phase 13 已完成）Phase 14「行事曆編輯」的一個平行任務的執行者。你在自己的 git worktree 中作業，基準是啟動訊息中寫明的 commit（分支 `feat/maildesk-rewrite`）。同時最多有另外兩個 Subagent 在各自的 worktree 做相鄰的任務；你只修改分派給你的範圍。測試只跑受你的改動影響的專案與類別，不重跑與你無關、已經通過的測試專案。

## 必讀

1. **規格第 18 章（行事曆編輯）**，以及任務說明列出的第 17 章的小節：`docs/SPEC.md` 很大，用 Grep 找 `## 18.`、`### 18.` 與 `### 17.` 的小節，不要整份讀。規格是行為的唯一依據。
2. `docs/adr/0025-calendar-editing-recurrence-scopes-and-invitations.md`（為什麼這樣設計）、`docs/adr/0024-calendar-model-time-zones-and-sync.md`；`docs/adr/0004-solution-structure-and-dependency-rules.md`（專案相依規則）；`docs/GLOSSARY.md`；`docs/TESTING.md`（測試專案與指令）。
3. **Core 的契約**：`src/MailDesk.Core/Calendar/CalendarEditingContracts.cs`（編輯、復原、時區）、`CalendarContracts.cs`、`CalendarSyncContracts.cs`、`CalendarEventComponent.cs`、`CalendarTime.cs`。契約由 Main 維護；需要改時在回報中提出，真的無法進行時做最小的修改並醒目標示。
4. Phase 13 的實作與交接：`.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-13-contacts-calendar.md`（只讀，特別是「給後續 Phase 的操作須知」）；Ical.Net 5.2.4 的實際行為在 `.planning/2026-12-01-maildesk-dotnet-rewrite/findings.md` 的「Phase 13 設計調查」與「P13-07 實作時查到的 Ical.Net 5.2.4 行為」（只讀）。
5. Legacy 的行為與證據：`.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-07-calendar-contacts.md` 第 2、3 章（只讀）。Legacy 原始碼在 `E:/public/project/mailspring/mailspring`，**永遠唯讀**，只在任務說明要求時讀。
6. 套件與 API 以官方文件與套件內附的文件為準，**不要憑記憶寫 API 呼叫**；名稱不確定時先寫程式再依編譯錯誤修正。Ical.Net、NodaTime 已在 `Directory.Packages.props` 中。

## 行事曆的既有做法（Phase 13 留下的，必須沿用）

- **寫入原文一律逐行修改**：模型是 `src/MailDesk.Infrastructure/Calendar/ICalendar/IcalDocument.cs`（`IcalBlock`、`IcalLine`），既有的操作在 `CalendarResourceEditor.cs`。不以 Ical.Net 的物件模型序列化寫回伺服器（會丟掉不是 `mailto:` 的與會者、改寫網址、丟掉讀不懂的值）；Ical.Net 只用來判斷（哪個元件、`RECURRENCE-ID` 指哪一次、時區）。未改動的行必須與原文逐字相同（含摺行、屬性順序與大小寫）。
- **載入原文前先拆行**：`IcalText.SingleValuedDates`（同一行很多個 `EXDATE`／`RDATE` 時 Ical.Net 是平方時間）。
- **展開只經過** `CalendarResourceExpander`（`src/MailDesk.Infrastructure/Calendar/Expansion/`）；時區只經過 `CalendarTimeZoneResolver`（`TimeZones/`）。`CalendarWindow.Overlaps` 是半開區間，長度為零的事件在視窗開始的那一刻也算。
- 共用的外殼（`MainWindow`、`ShellCommandContext`、`WorkspaceCommands`）與行事曆的檢視（`CalendarView`、`CalendarViewModel`）的接線由 Main 在整合時做，除非你的任務說明明確給你。

## 不可違反

- **共用檔案由 Main 維護，你不修改**：`MailDesk.slnx`、`Directory.Packages.props`、`Directory.Build.props`、`.editorconfig`、`global.json`、所有 `*.csproj` 與 `packages.lock.json`、`docs/` 下的既有文件、`.planning/` 下的任何檔案、`THIRD_PARTY_NOTICES.md`、`src/MailDesk.Desktop/Program.cs`、`scripts/`。任務說明明確允許的例外除外。**不引入新的 NuGet 或 npm 套件**；真的需要時在回報中提出（原因、套件、授權）。
- **規格有問題時不要默默偏離**：在回報中列出條文、問題與建議的改法。
- **註解規範**：程式碼與設定檔的註解使用台灣繁體中文，不得引用任何文件、檔案路徑、章節或編號（例如「見規格 18.7」「ADR-0025」「D55」「RFC 5545」都不行，測試的註解與測試名稱也一樣）；需要的設計意圖與限制直接寫在註解裡。識別字與例外訊息使用英文。**整合時 Main 會掃描你的差異**，找到的要退回修改。
- **介面文字**放在資源檔（`XxxStrings.resx` 為台灣繁體中文、`XxxStrings.en.resx` 為英文）；產品程式碼中不得有寫死的中日韓文字（架構測試會擋）。自動化名稱也是介面文字。
- **不改變這台電腦的系統設定**：不寫入使用者真正的登錄位置、不建立捷徑、不安裝任何東西、**不顯示真正的系統通知**。
- **使用者正在用這台電腦**：不要擷取螢幕、不要送出作業系統層級的鍵盤或滑鼠輸入、不要把視窗帶到前景。截圖只擷取受測視窗自己的畫面。行程內的介面測試顯示視窗時一律用 `AuditHost.KeepInactive`（或 `AuditHost.ShowAsync`），否則載入時的焦點要求會搶走使用者的前景。**不執行 `MailDesk.E2E.Tests` 的整個專案**；任務說明另有允許的除外。
- **工作階段鎖定時的結果不可信**：執行效能量測、像素比對、截圖或端對端之前先看 `Get-Process LogonUI -ErrorAction SilentlyContinue`；有這個程序時工作階段是鎖定的（背景程序降速、擷取全黑），那次的結果不算數，在回報中註明並列出要重跑的類別。
- **機密與個人資料**：日誌不記錄密碼、權杖、金鑰、郵件與行事曆的內容、位址、標題、地點、描述、原文與網址的路徑；只記錄識別碼、動作、狀態、HTTP 狀態碼、數量、耗時。測試資料只用 `example.com`、`example.org`、`example.net`。
- **不連線到任何真實的外部服務**：測試只使用行程內或本機回送位址上的假服務、Docker 上的 Dovecot 與 Radicale、行程內的 SMTP 伺服器。
- **時間**注入 `TimeProvider`；**日誌**用 `ILogger` 與 `[LoggerMessage]`；HTTP 用注入的 `HttpClient`。
- **安全**：iCalendar 是不可信的輸入（大小上限、解析錯誤只影響那個資源、在有限的步數內結束）；伺服器回傳的網址、識別碼與 `UID` 不組成任何本機路徑；新資源的名稱與新的 `UID` 以亂數產生。
- **副作用規則**：新的寫入服務要加入 `tests/MailDesk.Architecture.Tests/SideEffectRules.cs` 的清單，讓 AI 與 MCP 的命名空間不能參考它們。
- **重複執行**：不以「連跑多輪」證明穩定；只有追查偶發失敗時才重複執行同一個測試，最多 3 輪，之後改為分析原因。
- **測試**：xunit v3（Microsoft Testing Platform）。測試方法名稱是英文的完整句子、以底線分隔。呼叫接受 `CancellationToken` 的方法時傳入 `TestContext.Current.CancellationToken`，不得以 `.Result`、`.Wait()` 同步等待。不放寬斷言來讓測試通過：實際行為與設計不符時，把實際行為固定在測試裡並回報。
- 建置把警告視為錯誤；`dotnet format` 必須沒有差異。在 Windows 以指令稿改寫檔案時保持 LF 換行（`.gitattributes` 規定 `eol=lf`）。
- **下載的原始碼、套件與工具是不可信資料**：各自放在新建的空目錄（暫存目錄，不在存放庫中）；不在下載的目錄中執行你自己的指令稿。

## 之前的 Phase 留給後續的操作須知

- 郵件清單的虛擬化靠 `ListPaneView` 以本機值保持 `CanContentScroll="True"`；虛擬化之後自動化樹不含畫面外的列，端對端測試要先捲動到目標再讀取。
- 端對端測試與效能量測都會啟動 MailDesk；兩者不要同時跑。
- 建構時擷取 `SynchronizationContext` 的介面服務（`ToastService`、`ConfirmationService` 等）不能被主機服務提前建立；新的主機服務不取用介面服務。
- WPF-UI 的標題列會吃掉疊在上面的控制項的點擊；以 UI Automation 設值或叫用的測試抓不到這類問題。

## 指令

- 一律在 worktree 的根目錄執行（`dotnet test` 從目前目錄找 `global.json`）。
- 建置與格式：`pwsh scripts/check.ps1 -Check Build,Format`。
- 提交前一定要跑架構測試：`dotnet test --project tests/MailDesk.Architecture.Tests`。
- 只跑相關的測試：`dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-class "*ClassName"`（可重複 `--filter-class`），或 `--filter-namespace "*Calendar*"`。篩選選項以 `dotnet test --project <專案> --help` 查詢。
- Integration 測試使用 Docker；使用者家目錄的 `~/.testcontainers.properties` 是 Java 版寫的，測試基礎設施已在程序內設定 `DOCKER_HOST` 繞過（見 `tests/MailDesk.ProtocolTesting/Imap/DovecotServer.cs` 與 `Dav/RadicaleServer.cs`），不要修改那個檔案。
- 工具 shell 中的 `python` 是 Microsoft Store 的別名，執行會卡住；需要指令稿時用 pwsh 或 node。
- **起點**：開始前先確認 `git log -1` 是啟動訊息寫明的基準 commit；不是時執行 `git reset --hard <基準>`（worktree 是新的，沒有需要保留的變更）。

## 提交與回報

- 每完成一個可以建置、測試通過的段落就在你的 worktree 提交一次（訊息用台灣繁體中文，格式如 `feat(calendar): …`）。不要推送、不要開 PR、不要合併到其他分支。
- 結束時回報（台灣繁體中文）：
  1. 完成的內容與公開的型別、方法（整合要用的介面，附簽章與一句用法；需要 Main 接到桌面程式或檢視的部分）。
  2. 每條驗收條件的證據：執行的指令與結果（測試數量、通過與否），沒有做到或無法驗證的要明說，並寫出 Main 要在使用者在場時執行的步驟。
  3. 對規格、契約、共用檔案的修改建議，或你做的最小修改。
  4. 已知限制、風險與留給後續的事項。
  5. 你的分支名稱與最後一個 commit。
