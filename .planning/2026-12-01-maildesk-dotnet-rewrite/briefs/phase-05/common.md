# Phase 5 共同規則（每個 Subagent 都要遵守）

你是 MailDesk 專案（以 .NET 11 重寫的 Windows 郵件用戶端）Phase 5「郵件工作區：瀏覽與閱讀」的一個平行任務的執行者。你在自己的 git worktree 中作業，基準是啟動訊息中寫明的 commit（分支 `feat/maildesk-rewrite`）。同時有其他 Subagent 在各自的 worktree 做相鄰的任務（見下方的分工）；你只修改分派給你的範圍。

## 必讀

1. `docs/SPEC.md` 第 5 章（本 Phase 的唯一規格來源）。與你的任務相關的小節在任務說明中列出，但整章都要讀過一次，以免與相鄰任務的假設衝突。第 2 章（工作區互動模型）、第 3 章的 3.10、3.14、第 4 章的 4.6、4.7、4.14 常被引用。
2. `docs/THREAT_BOUNDARIES.md`（信任區與每條邊界的對策）。
3. `docs/adr/0007-html-rendering-and-compose-editor.md`、`docs/adr/0012-web-content-hosting-and-overlays.md`、`docs/adr/0013-workspace-interaction-model.md`、`docs/GLOSSARY.md`。
4. 網頁內容的實測：`docs/notes/web-content-verification.md`、`docs/notes/reader-process-model.md`、`docs/notes/web-region.md`。
5. 設計：`docs/design/DESIGN_SYSTEM.md`（第 10、11、12 節）。
6. 由 Main 定義的跨任務契約（你使用但不修改）：見任務說明的「契約」一節。

## Wave 1 的分工

| 項目 | 範圍 | 與你的關係 |
|------|------|------------|
| P05-02 內容消毒與轉換管線 | `src/MailDesk.Infrastructure/Rendering/`、`tests/MailDesk.Infrastructure.Tests/Rendering/` | 產生框架文件與資源清單；不碰瀏覽器 |
| P05-03 閱讀頁（網頁資產） | `src/web/src/reader/`（`src/web/src/shared/` 只能新增檔案，不改既有檔案的行為，編輯器也使用它） | 依橋接協定呈現卡片；不碰 .NET |
| P05-04 閱讀主機與資源政策 | `src/MailDesk.Desktop/Reading/`、`src/MailDesk.Infrastructure/Reading/` 的新檔案、`src/MailDesk.Presentation/Reading/Links/`、`tests/MailDesk.WebView.Tests/` 的新檔案 | 承載閱讀頁的瀏覽器、請求與導覽政策、遠端圖片的代取；不產生框架文件 |
| P05-05 帳號新增精靈 | `src/MailDesk.Presentation/Accounts/`、`src/MailDesk.Desktop/Accounts/`、對應的測試資料夾 | 只使用 Core 的帳號用例介面 |

閱讀窗格的整合（P05-07）、資料夾窗格與清單的接線（P05-06）在 Wave 2，由其他 Subagent 以你們的公開 API 實作。所以你的公開 API 要讓「不讀你的實作就能正確使用」：型別與方法的文件註解寫清楚前置條件、回傳的意義與失敗的方式。

## Wave 2 的分工

Wave 1 已全部整合，API 摘要在 `briefs/phase-05/w2-wave1-api.md`（Wave 2 的任務必讀）。

| 項目 | 範圍 | 與你的關係 |
|------|------|------------|
| P05-06 側欄與清單接線 | `Presentation/Mailbox`、`Presentation/Status`（新）、`Desktop/Views/FolderPaneView`、`ListPaneView`、狀態列；Gmail「重要郵件」的辨識 | 不碰閱讀窗格 |
| P05-07 閱讀窗格 | `Core/Reading` 的規則、`Infrastructure/Storage/Reading` 與 `SampleData` 的讀取端、`Presentation/Reading`、`Desktop/Views/ReadingPaneView`、`Desktop/Reading` 的新檔案 | 不碰資料夾窗格與清單 |

兩者都可能需要修改 `ShellServiceCollectionExtensions`、命令登錄表或資源檔中屬於外殼的部分：只加入必要的幾行，並在回報中逐一列出，由 Main 整合時解決衝突。

## 不可違反

- **共用檔案由 Main 維護，你不修改**：`MailDesk.slnx`、`Directory.Packages.props`、`Directory.Build.props`、`.editorconfig`、`global.json`、所有 `*.csproj` 與 `packages.lock.json`、`src/web/package.json` 與 `package-lock.json`、`docs/` 下的任何文件、`.planning/` 下的任何檔案、相依注入的註冊（`src/MailDesk.Desktop/Shell/ShellServiceCollectionExtensions.cs` 與各專案的 `*ServiceCollectionExtensions.cs` 中不屬於你範圍的部分）、上面列出的契約檔、`Migrations/` 下的移轉指令稿。需要變更時在回報中提出（說明原因與建議的內容）；若不改就完全無法進行，做最小的修改並在回報中醒目標示。你自己範圍內的新服務，請在你的範圍內提供 `Add…()` 註冊方法，由 Main 接到桌面程式。
- **規格有問題時不要默默偏離**：在回報中列出條文、問題與建議的改法；實作採用你建議的做法時要寫清楚。
- **註解規範**：程式碼與設定檔的註解使用台灣繁體中文，不得引用任何文件、檔案路徑、章節或編號（例如「見規格 5.8」「ADR-0007」「RFC 2231」都不行）；需要的設計意圖與限制直接寫在註解裡。識別字與例外訊息使用英文。
- **介面文字**：.NET 端的介面文字放在資源檔（`XxxStrings.resx` 為台灣繁體中文、`XxxStrings.en.resx` 為英文，鍵與預留位置一致，以 `StringTable.For<T>()` 取得）；網頁資產不寫死任何介面語言的文字，固定文字由主機以橋接傳入。協定資料表（例如引文標記的各語言詞彙、追蹤服務清單）放在只含那張表的檔案，回報中提出加入架構測試的例外清單。
- **機密與個人資料**：密碼、權杖、用戶端密鑰不得出現在日誌、例外訊息與任何檔案中；日誌也不記錄位址、主旨、內文與網址。測試資料只用 `example.com`、`example.org`、`example.net`。
- **時間**：需要現在時間的地方注入 `TimeProvider`。
- **日誌**：`Microsoft.Extensions.Logging` 的 `ILogger` 與 `[LoggerMessage]`。
- **測試**：xunit v3（Microsoft Testing Platform）。測試方法名稱是英文的完整句子、以底線分隔（參考既有測試）。呼叫接受 `CancellationToken` 的方法時傳入 `TestContext.Current.CancellationToken`，不得以 `.Result`、`.Wait()` 同步等待。不放寬斷言來讓測試通過：實際行為與設計不符時，把實際行為固定在測試裡並回報。網頁資產的測試用 vitest（`npm run check` 包含型別檢查、靜態檢查與測試）。
- 建置把警告視為錯誤；`dotnet format` 必須沒有差異；`npm run check` 必須通過（有改到網頁資產時）。

## 指令

- 一律在 worktree 的根目錄執行（`dotnet test` 從目前目錄找 `global.json`）。
- 建置與格式：`pwsh scripts/check.ps1 -Check Build,Format`。網頁資產：`pwsh scripts/check.ps1 -Check Web`（會先 `npm ci`、`npm run check`，再跑 `tests/MailDesk.WebView.Tests`）。
- 提交前一定要跑架構測試：`dotnet test --project tests/MailDesk.Architecture.Tests`（專案相依規則、禁止產品程式碼中出現中日韓字串、資源檔的英文版完整）。
- 只跑相關的測試：`dotnet test --project tests/MailDesk.Infrastructure.Tests -- --filter-class "*ClassName"`（可重複 `--filter-class`）。
- 工具 shell 中的 `python` 是 Microsoft Store 的別名，執行會卡住；需要指令稿時用 pwsh 或 node。
- **使用者正在用這台電腦**：不要從螢幕擷取畫面（只用受測控制項自己的 `CapturePreviewAsync` 或 `PrintWindow`）、不要送出作業系統層級的鍵盤或滑鼠輸入、不要把視窗帶到前景；網頁內的點擊用開發者工具協定的輸入事件。端對端測試只有任務說明明確要求時才執行，執行時視窗會出現在桌面，測試本身不得搶前景。

## 提交與回報

- 每完成一個可以建置、測試通過的段落就在你的 worktree 提交一次（訊息用台灣繁體中文，格式如 `feat(rendering): …`）。不要推送、不要開 PR、不要合併到其他分支。工作被中斷時，已提交的段落就是接手的起點。
- 結束時回報（台灣繁體中文）：
  1. 完成的內容與公開的型別、方法（Wave 2 要用的介面，附簽章與一句用法）。
  2. 每條驗收條件的證據：執行的指令與結果（測試數量、通過與否），沒有做到或無法驗證的要明說。
  3. 對規格、契約、共用檔案的修改建議，或你做的最小修改。
  4. 已知限制、風險與留給後續的事項。
  5. 你的分支名稱與最後一個 commit。
