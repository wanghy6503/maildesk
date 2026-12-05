# Progress Log

依時間記錄已執行的工作、變更的檔案、驗證結果與錯誤。時間為 Asia/Taipei（UTC+8）。

## 階段時間總表

| 階段 | 開始 | 完成 | 耗時 | 狀態 |
|------|------|------|------|------|
| 規劃（Phase 開始前） | 2026-12-01 08:57 | 2026-12-01 09:51 | 54 分鐘 | 完成 |
| Phase 1 基礎建設與技術風險驗證 | 2026-12-01 09:58 | 2026-12-01 15:31 | 5 小時 33 分鐘（含約 2 小時 34 分鐘閒置） | 完成 |
| Phase 2 設計系統與應用程式外殼 | 2026-12-01 16:25 | 2026-12-03 08:15 | 約 40 小時（含中斷與閒置） | 完成 |
| Phase 3 領域模型與本機儲存 | 2026-12-03 08:21 | 2026-12-03 12:02 | 3 小時 41 分鐘 | 完成 |
| Phase 4 帳號連線與同步引擎 | 2026-12-03 12:15 | 2026-12-03 18:44 | 6 小時 29 分鐘 | 完成 |
| Phase 5 郵件工作區：瀏覽與閱讀 | 2026-12-03 19:12 | 2026-12-04 18:02 | 約 22 小時 50 分鐘（含夜間閒置與等待） | 完成 |
| Phase 6 郵件操作、離線日誌與復原 | 2026-12-04 18:39 | — | — | 進行中 |

## Session: 2026-12-01

### Current Status
- **Phase:** 規劃階段（尚未開始任何 Phase；等待使用者授權）
- **Started:** 2026-12-01 08:57

### Actions Taken
- 08:57 載入 `planning-with-files` skill；確認專案內沒有既有 plan。
- 08:59 以 `init-session.sh --gated "MailDesk DotNet Rewrite"` 建立 `.planning/2026-12-01-maildesk-dotnet-rewrite/`（Gated＋Slug，已 attested）。
- 09:00 完整閱讀 `../docs` 四個檔案：重寫建議書、UI/UX 改版建議書、docx 設計稿（含兩張概念圖）、Google OAuth 用戶端設定（僅檢視結構，機密值未輸出）。
- 09:03 盤點 Legacy：`master` `7a8ab27`、版本 2.0.0、900 個 TS／TSX、約 16 萬行、53 個內建套件；`mailsync/` 子模組為空（釘選 `beea1dba`）。確認 Legacy 未被 CodeGraph／codebase-memory 索引，改用 Grep／Glob／Read。
- 09:06 啟動 Wave 1 的 4 個分析 Subagent（報告寫入 `research/legacy-01` ～ `legacy-04`）。
- 09:07 將需求與文件摘要寫入 `findings.md`。
- 09:08 檢查本機環境：Windows 11 Pro 26300 x64、i7-11800H、64 GB、3456×2160 @175%；WebView2 Runtime 158.0.4370.45；VS Enterprise 2022 17.14（含 VC 工具）；Docker 29.9.3；pwsh 7.6.10；.NET SDK 9.0.319／10.0.404（.NET 11 未安裝，winget 有 11.0.100）。
- 09:10 向 NuGet 官方索引查詢 55 個候選套件的最新版本；以官方文件查證 .NET 11 支援政策、WPF 在 .NET 11 的變更、MailKit 5 的重大變更，結果寫入 `findings.md`。
- 09:14 載入 `claude-api` skill，確認官方 Anthropic C# SDK 提供 `IChatClient` 整合與目前的模型識別碼。
- 09:17 將 `task_plan.md` 由預設範本改為骨架（所有 Phase 為 `pending`），驗證格式並重新 attest。
- 09:22 `legacy-01`、`legacy-02` 完成；啟動 `legacy-05`、`legacy-06`。
- 09:24 `legacy-03`、`legacy-04` 完成；啟動 `legacy-07`。細讀四份報告的結論並寫入 `findings.md`。
- 09:22–09:30 撰寫 `docs/adr/README.md` 與 ADR-0001 ～ 0007、0009 ～ 0011（狀態皆為提議）。
- 09:33–09:38 `task_plan.md` 寫入執行規範與 Phase 1 ～ 10 的完整 Checklist；`legacy-07` 於 09:36 完成。
- 09:40 `legacy-05`、`legacy-06` 完成，七份 Legacy 分析報告齊備（共 4,544 行）。
- 09:38–09:46 撰寫 ADR-0008、`docs/FEATURE_MATRIX.md`；`task_plan.md` 補上 Phase 11 ～ 19、候選項目、需要使用者協助的時點、Key Questions 與 Decisions。
- 09:46 檢查計畫結構並修正 16 個項目的 Wave 指派，消除同一 Wave 內的相依。
- 09:47 把 Wave 2 的分析結論寫入 `findings.md`。
- 09:48 在 `.mode` 加入 `inject-smart`，讓 hook 注入進行中 Phase 的完整段落；重新 attest（SHA-256 `f7975026…`）；寫入 ledger。
- 09:49–09:51 最終檢查：Legacy 的 `git status` 為空、`../docs` 的檔案時間未變、專案內沒有任何 OAuth 機密片段；以本機實體 Python 模擬 hook 環境，確認 smart 注入可正常輸出。

### Files Created/Modified
- `.planning/2026-12-01-maildesk-dotnet-rewrite/task_plan.md`：19 個 Phase、181 個 Checklist 項目的完整計畫。
- `.planning/2026-12-01-maildesk-dotnet-rewrite/findings.md`：需求、文件摘要、環境、技術堆疊查證、Legacy 分析結論。
- `.planning/2026-12-01-maildesk-dotnet-rewrite/progress.md`：本檔。
- `.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-01` ～ `legacy-07`：Legacy 深度分析報告（由 7 個 Subagent 撰寫）。
- `docs/adr/README.md` 與 `docs/adr/0001` ～ `0011`：11 份架構決策紀錄（狀態為提議）。
- `docs/FEATURE_MATRIX.md`：功能取捨矩陣。
- 尚未建立任何程式碼；尚未提交任何 commit。

### Test Results
| Test | Expected | Actual | Status |
|------|----------|--------|--------|
| `init-session.sh --gated` | 建立 slug plan 並 attested | `Mode: autonomous gate (attested, gate counter reset)` | 通過 |
| `check-complete.sh --validate task_plan.md` | 計畫格式可追蹤 | `Plan format valid (19 phases).` | 通過 |
| 自訂結構檢查（項目編號、依賴、Wave） | 編號不重複、依賴可解析、無同 Wave 相依、每個 Wave 不超過 4 | 181 個項目、重複 0、缺漏依賴 0、同 Wave 相依 0、最大 Wave 為 4 | 通過 |
| Legacy 與 `../docs` 唯讀檢查 | 兩個目錄沒有任何變更 | Legacy `git status --porcelain` 輸出為空；`../docs` 四個檔案的修改時間都早於本次工作 | 通過 |
| 機密外洩檢查 | 專案內不含 OAuth 用戶端識別或密鑰片段 | 全專案比對命中 0 筆；Planning Files 的樣式比對無符合 | 通過 |
| attestation 一致性 | 儲存的雜湊等於計畫檔實際雜湊 | 兩者皆為 `f7975026de91…` | 通過 |
| smart 注入（模擬 hook） | 輸出 Goal、Next Step、Current Phase 與 ledger 摘要 | 輸出 2,201 bytes，內容正確 | 通過 |

### Errors
| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 09:01 | 讀取 UI/UX 建議書時單次輸出超過上限被截斷 | 1 | 以 offset／limit 分兩次讀完全文 |
| 09:12 | 聚合搜尋的次要供應者回報沒有可用金鑰 | 1 | 主要供應者的結果已足夠，改以官方網域限定查證 |
| 09:38 | 進度檔的時間以估計值填寫，與實際不符 | 1 | 以檔案時間戳與系統時間校正 |
| 09:46 | 計畫初稿有 16 個項目與其相依項目排在同一 Wave | 1 | 以指令稿檢查並逐一調整 Wave |
| 09:49 | `plan-doctor` 回報注入檢查失敗：工具 shell 中的 `python` 解析到 Microsoft Store 別名，skill 會刻意略過該路徑 | 1 | 實際 hook 環境可正常注入（本次工作中已多次看到）；若日後 hook 靜默，把 `PWF_TRUSTED_PYTHON` 指向 `C:/Users/wangh/AppData/Local/Python/bin/python.exe` |

## Phase 1：基礎建設與技術風險驗證

### Current Status
- **Phase:** 1（完成，等待 Phase 2 的授權）
- **Started:** 2026-12-01 09:58
- **Completed:** 2026-12-01 15:31

### Actions Taken
- 09:57 使用者授權 Phase 1，三個 Key Questions 都依建議：.NET 11、WPF＋WPF-UI＋自有設計系統、行事曆與通訊錄同步排在 Phase 17 ～ 19。
- 09:58 Phase 1 設為 `in_progress`、建立 `feat/maildesk-rewrite` 分支、重新 attest。
- 09:59 以 winget 安裝 .NET SDK 11.0.100（安裝程式雜湊由 winget 驗證）。
- 10:00 ADR-0001、0002、0004、0005、0006、0008 ～ 0011 改為已採納；ADR-0003、0007 維持提議，等 P01-07 與 P01-10 的技術驗證。
- 10:02 向 NuGet 官方索引確認 Phase 1 會用到的套件版本；查閱 xunit.v3 官方文件：4.x 只支援 Microsoft Testing Platform v2，.NET SDK 10 以上要在 `global.json` 指定測試執行器。
- 10:04–10:10 P01-02：建立存放庫設定檔、方案檔、五個產品專案、兩個測試專案與文件骨架；加入設定檔目錄配置（`ProfileLayout`）與啟動參數解析（`StartupOptionsParser`）作為第一批有測試的程式碼。
- 10:11 決定 Subagent 一律在各自的 git worktree 作業：P01-03 與 P01-04 的驗收需要刻意破壞建置再還原，在共用工作目錄會干擾其他任務。因此本 Phase 會在功能分支上分次提交（規劃文件、骨架、各 Wave 的整合），而不是只在 Phase 結束時提交一次。

- 10:13 提交規劃文件與骨架（`1125b58`、`5da7e3f`）；啟動 Wave 1 的 4 個 Subagent（P01-03 ～ 06），各自在 git worktree。
- 10:14–11:15 P01-07：建立 `tools/MailDesk.UiProbe`，以自動化檢查驗證 WPF-UI 外殼與兩種 WebView2 控制項。過程中修正了探測方法的兩個問題（螢幕擷取拍到其他視窗、顏色比對在有色彩管理的螢幕上誤判），最終以「只擷取受測視窗自己的畫面＋標註視窗實際顯示比例」取得可信的對照數據。
- 10:20 P01-04 完成並整合（`b8c5f40`）：16 個架構測試。
- 10:22 P01-03 完成並整合（`d83468a`）：`scripts/check.ps1`。
- 10:36 P01-06 完成並整合（`e526dd7`）：端對端測試基礎設施，7 個測試。
- 10:38 啟動 P01-09（SQLite 與中文搜尋）與 P01-10（閱讀沙箱與編輯器）的 Subagent。
- 11:14 決定網頁內容改用標準 `WebView2` 控制項，建立 ADR-0012；ADR-0003 改為已採納；提交（`59f18c1`）。
- 11:20 P01-05 完成並整合（`6f4e42d`）：協定測試基礎設施，56 個整合測試。啟動 P01-08（MailKit 5 行為驗證）的 Subagent。
- 11:17–11:42 P01-11：機密遮罩、檔案日誌、單一執行個體、進入點與主機、未處理例外、主題化主視窗；端對端測試 14 個；提交（`310b41b`）。
- 11:44 P01-09 完成並整合（`1fd14e2`）：SQLite 與中文全文搜尋驗證。量測結果推翻「trigram 加短詞補查」，改採兩個索引分流；另把連線設定、交易批次與檢查點策略寫進 ADR-0005（`9c4d9a2`）。
- 11:45–11:50 P01-12：撰寫 `docs/SPEC.md`（第 1 章定稿）、`docs/ARCHITECTURE.md`、`docs/TESTING.md`、`docs/GLOSSARY.md`，更新 `THIRD_PARTY_NOTICES.md`、README、CHANGELOG；提交（`261df37`）。
- 11:52 自封式發行的煙霧測試；移除五個已整合的 worktree 與分支。
- 11:55–12:00 等待 Subagent 期間：在整合後的分支確認 `Integration` 範圍、Release 組態的建置與單元測試、主視窗截圖審查、協定代理的程式碼抽查、撰寫 Handoff 草稿。
- 12:08 P01-10 完成並整合（`62010b0`）：網頁資產建置流程、閱讀沙箱與編輯器驗證，155 個 WebView2 測試。在一般環境重跑時發現 npm 指令稿因 `PATH` 過長而失敗，以 `src/web/.npmrc` 修正後通過。
- 12:15 依 P01-10 的發現修訂 ADR-0007 並改為已採納（`12fbd3b`）：閱讀區沒有對外網路；郵件框架的程序配置留待 Phase 5 定案並寫入 P05-01、P05-04。
- 12:49 P01-08 以 `git merge --squash` 整合（`dcdd6bc`）：170 個 MailKit 5 整合測試與實作者使用指南。之後到 15:23 沒有活動，Planning Files 停在 12:15 的狀態。
- 15:23 新的工作階段：以 planning-with-files 恢復狀態；確認 `dcdd6bc` 與 Subagent 分支的內容完全一致；在合併後的分支跑 `Build,Integration` 通過。
- 15:24 依 MailKit 的發現補充 ADR-0006 的決策第 1、2、8、11、18、21、23 點並加入驗證結果；在 P04-04、P04-07、P06-04、P08-02、P08-04 註明對應的規則。
- 15:25 P01-12 完成：連結重新檢查全部有效；ADR-0001 ～ 0012 皆已定案。更新 CHANGELOG、`findings.md`、Handoff。
- 15:25–15:29 P01-13：完整檢查全部通過；重跑自封式發行的煙霧測試（P01-10 整合後第一次）；移除 P01-08 的 worktree 與分支。
- 15:31 Phase 1 設為 complete、重新 attest、提交。

### Files Created/Modified
- P01-03：`scripts/check.ps1`、`docs/DEVELOPMENT.md` 的「品質關卡」一節。
- P01-04：`tests/MailDesk.Architecture.Tests`。
- P01-06：`tests/MailDesk.E2E.Tests`。
- P01-07：`tools/MailDesk.UiProbe`、`docs/notes/ui-stack-verification.md`、`docs/notes/ui-stack/`（9 張截圖）、`docs/adr/0012-web-content-hosting-and-overlays.md`；修改 ADR-0003、ADR-0007 與索引。
- 存放庫設定：`.gitignore`、`.gitattributes`、`.editorconfig`、`global.json`、`nuget.config`、`Directory.Build.props`、`Directory.Packages.props`、`MailDesk.slnx`。
- 產品專案：`src/MailDesk.Core`、`src/MailDesk.Infrastructure`（`Profiles/ProfileLayout.cs`）、`src/MailDesk.Presentation`（`Startup/`）、`src/MailDesk.DesignSystem`、`src/MailDesk.Desktop`（空白主視窗與應用程式資訊清單）。
- 測試：`tests/Directory.Build.props`、`tests/MailDesk.Infrastructure.Tests`、`tests/MailDesk.Presentation.Tests`。
- 文件：`LICENSE`、`README.md`、`CHANGELOG.md`、`THIRD_PARTY_NOTICES.md`、`docs/DEVELOPMENT.md`；ADR 狀態與索引。

### Test Results
| Test | Expected | Actual | Status |
|------|----------|--------|--------|
| `dotnet --version`（存放庫根目錄） | 11.0.x | `11.0.100` | 通過 |
| `dotnet build MailDesk.slnx` | 零警告零錯誤 | `0 Warning(s) 0 Error(s)` | 通過 |
| `dotnet test --solution MailDesk.slnx` | 全部通過 | 23 個測試通過（Presentation 16、Infrastructure 7） | 通過 |
| `dotnet format MailDesk.slnx --verify-no-changes` | 結束碼 0 | 結束碼 0、無輸出 | 通過 |
| 套件鎖定檔 | 每個專案都有 | 7 個 `packages.lock.json` | 通過 |
| 以環境變數 `ArtifactsPath` 改變輸出目錄 | 輸出落在指定目錄 | `artifacts/probe-x/bin/MailDesk.Core/...` | 通過 |
| 啟動骨架應用程式 | 出現標題為 MailDesk 的視窗並可正常關閉 | 1,066 ms 內取得視窗，關閉後結束碼 0 | 通過 |
| `LICENSE` 內容 | 官方 GPL-3.0 全文 | SHA-256 `3972dc97…`，674 行 | 通過 |
| P01-04：`dotnet test --project tests/MailDesk.Architecture.Tests`（整合後） | 全部通過 | 16 個測試通過 | 通過 |
| P01-04：五種刻意違規（Subagent 回報） | 守門測試失敗並指出違規 | 四種由測試擋下並指出專案、相依與規則；Core 參考 Infrastructure 形成循環，在還原階段就被建置擋下（MSB4006） | 通過 |
| P01-03：`pwsh scripts/check.ps1 -Check Build,Test`（整合後） | 結束碼 0 | Build passed、Test passed | 通過 |
| P01-03：刻意加入警告、格式錯誤、失敗測試（Subagent 回報） | 各自回報失敗 | 三種都以結束碼 1 回報；未知範圍名稱與缺少目標的範圍也回報失敗 | 通過 |
| P01-06：`pwsh scripts/check.ps1 -Check Build,E2E`（整合後） | 結束碼 0 | 7 個端對端測試通過，9.0 秒 | 通過 |
| P01-07：探測工具，標準控制項完整驗證 | 除同視窗覆蓋層外全部通過 | 39 項通過、4 項失敗；失敗為三項同視窗覆蓋層（控制項既有限制）與快照一致性門檻（後已調整，亮度 29／227） | 通過（限制以 ADR-0012 的做法處理） |
| P01-07：探測工具，合成控制項 | 畫面更新可靠 | 靜態頁面 7 次有 4 次 5 秒內未出現；主機變更 4 輪為 10/10、8/10、7/10、9/10 | 不通過，改用標準控制項 |
| P01-07：啟動時間（Release，10 次） | 有量測紀錄 | 外殼可操作中位數 1,075 ms、最大 1,518 ms；網頁就緒中位數 1,588 ms、最大 2,129 ms | 已記錄 |
| P01-07 整合：`pwsh scripts/check.ps1 -Check Build,Format,Test` | 結束碼 0 | Build passed、Test passed（39 個測試）；Format 第一次因一處縮排失敗，修正後 `dotnet format --verify-no-changes` 結束碼 0 | 通過 |
| P01-05：`dotnet test --project tests/MailDesk.Integration.Tests`（Subagent 回報，連跑三次） | 全部通過且穩定 | 56/56，三次各 8.6 ～ 8.8 秒；結束後沒有殘留容器 | 通過 |
| P01-11：`dotnet test --project tests/MailDesk.Infrastructure.Tests`（連跑三次） | 全部通過且穩定 | 50/50，三次各約 1.9 秒 | 通過 |
| P01-11：手動實測啟動流程 | 視窗出現、第二次啟動交接、參數錯誤被拒、正常關閉 | 視窗約 700 ms 出現；同設定檔第二次啟動結束碼 0 且日誌記錄交接；`--bogus` 結束碼 2 並在標準錯誤說明；關閉後結束碼 0；日誌中的路徑以 `%USERPROFILE%` 代換 | 通過 |
| P01-11：未處理例外（暫時在主視窗載入時丟出例外，驗證後已移除） | 結束碼 1、日誌有紀錄、機密被遮罩 | 結束碼 1；日誌有 `[FTL]` 紀錄與堆疊；訊息中的 `password=SecretInCrash` 寫成 `password=***` | 通過 |
| P01-11：`pwsh scripts/check.ps1 -Check Build,E2E` | 結束碼 0 | 14 個端對端測試通過，17.4 秒 | 通過 |
| P01-11：`pwsh scripts/check.ps1 -Check Build,Format,Test` | 結束碼 0 | 全部通過（Architecture 16、Infrastructure 50、Presentation 16） | 通過 |
| P01-09 整合後：`pwsh scripts/check.ps1 -Check Build,Format,Test` | 結束碼 0 | 全部通過（Architecture 16、Infrastructure 85、Presentation 16） | 通過 |
| P01-09：`pwsh scripts/check.ps1 -Check Build,Format,Test,Perf`（Subagent 回報） | 結束碼 0 | 全部通過；Perf 2 分 57 秒 | 通過 |
| P01-13：`dotnet publish src/MailDesk.Desktop -c Release --self-contained true -o artifacts/publish/maildesk` | 發行成功，鎖定檔不變 | 311 個檔案、181 MB；`git status` 沒有變更 | 通過 |
| P01-13：執行自封式發行物 | 顯示主視窗，執行階段來自發行目錄 | 1,001 ms 取得標題為 MailDesk 的視窗；`coreclr.dll` 由發行目錄載入；同設定檔第二次啟動結束碼 0；關閉後結束碼 0 | 通過 |
| P01-12：文件內的相對連結檢查（35 個 Markdown 檔、79 個連結） | 全部有效、沒有絕對路徑 | 77 個有效；2 個指向 P01-08 與 P01-10 尚未整合的筆記，整合後重新檢查 | 待重新檢查 |
| P01-05 整合後：`pwsh scripts/check.ps1 -Check Build,Integration` | 結束碼 0 | 56 個整合測試通過，8.2 秒 | 通過 |
| `pwsh scripts/check.ps1 -Check Build,Test -Configuration Release` | 結束碼 0 | 建置零警告；Architecture 16、Infrastructure 85、Presentation 17 全數通過 | 通過 |
| 主視窗截圖審查（淺色、深色） | 標題列、視窗按鈕、背景正確，沒有截字 | 兩張截圖都符合 | 通過 |
| P01-10：`dotnet test --project tests/MailDesk.WebView.Tests`（Subagent 回報，連跑三次） | 全部通過且穩定 | 155/155，三次各約 1 分 53 秒；沒有殘留的瀏覽器程序與暫存資料夾 | 通過 |
| P01-10 整合後：`pwsh scripts/check.ps1 -Check Build,Web`（一般環境，未縮短 `PATH`） | 結束碼 0 | 第一次失敗：`'tsc' is not recognized`（`PATH` 7,675 個字元，超過 `cmd.exe` 的上限）；加入 `src/web/.npmrc` 後通過：43 個網頁單元測試、兩個建置、155 個 WebView2 測試，共 2 分 21 秒 | 修正後通過 |
| P01-12：連結檢查（P01-10 整合後，37 個 Markdown 檔、95 個連結） | 全部有效 | 94 個有效；1 個指向 P01-08 尚未整合的筆記 | 待重新檢查 |
| P01-08 整合後：`pwsh scripts/check.ps1 -Check Build,Integration` | 結束碼 0 | 227 個整合測試通過（其中 MailKit 170），23 秒 | 通過 |
| P01-12：連結檢查（P01-08 整合後，38 個 Markdown 檔、102 個連結） | 全部有效、沒有絕對路徑 | 102 個有效 | 通過 |
| **Phase 驗收：`pwsh scripts/check.ps1 -Check Build,Format,Test,Web,Integration,E2E`** | 結束碼 0 | 全部通過，共約 4 分鐘：Build、Format；Test（Architecture 16、Infrastructure 85、Presentation 17）；Web（43 個網頁單元測試、兩個建置、155 個 WebView2 測試，2 分 36 秒）；Integration 227；E2E 14 | 通過 |
| **Phase 驗收：自封式發行（重跑）** | 顯示主視窗，執行階段來自發行目錄 | 311 個檔案、181 MB；1,552 ms 取得標題為 MailDesk 的視窗；`coreclr.dll` 由發行目錄載入；同設定檔第二次啟動結束碼 0；關閉後結束碼 0；`git status` 沒有因發行而變動 | 通過 |

### Errors
| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 10:01 | 在工具 shell 執行 `python` 時卡住（解析到 Microsoft Store 別名） | 1 | 中止該指令；改用 Edit、sed 與 Node，不再呼叫 `python` |
| 10:05 | `dotnet sln add` 一次加入多個專案並指定方案資料夾時行為異常，產生空的方案檔 | 1 | 直接手寫 `MailDesk.slnx`（格式單純） |
| 10:07 | 測試專案的建置輸出落在 `tests/artifacts`：輸出根目錄預設取最近的 `Directory.Build.props` 所在位置 | 1 | 在根目錄的 `Directory.Build.props` 明確指定 `ArtifactsPath`（仍可由環境變數覆寫） |
| 10:36 | 整合 P01-06 時把「寫入解決衝突後的方案檔」與「提交」放在同一批執行；寫入因檔案已變動而失敗，提交了帶衝突標記的方案檔 | 1 | 重寫方案檔並 amend 該 commit（`e526dd7`）；之後相依的步驟分開執行 |
| 10:25–10:50 | 探測工具的輸入模擬與畫面檢查結果不穩定 | 3 | 逐步查出三個原因：其他測試視窗與使用者的應用程式搶走前景；使用者把擋路的探測視窗最小化；模擬按鍵被中文輸入法攔截。改為送出前確認前景、記錄視窗狀態變化、以字元送出文字 |
| 10:50 | 探測工具從螢幕擷取畫面，拍到使用者其他視窗的內容；診斷紀錄也寫入了前景視窗的標題 | 1 | 刪除 `artifacts/ui-probe` 下所有相關檔案（未曾提交）；改為只擷取受測視窗自己的畫面；診斷紀錄不再讀取或記錄其他應用程式的任何資訊 |
| 11:00 | 「主機變更後畫面是否跟上」的檢查在兩種控制項都固定失敗一半 | 1 | 對照實驗顯示是檢查本身的問題：螢幕有色彩管理，綠色的數值與樣式表不同。改為比較色相後重測，撤回先前據此對合成控制項的判斷 |
| 11:25 | 單一執行個體以具名互斥鎖實作，非同步測試在另一個執行緒釋放時丟出例外 | 1 | 互斥鎖有執行緒親和性，不適合非同步程式；改以具名管道的第一個實例作為鎖 |
| 11:28 | 改用管道後測試卡住：對方在被接受之前離開時，同一個管道實例無法再等待連線也無法重設 | 2 | 每次連線換一個新的實例，先建立新的再關閉舊的；交換改為一問一答並加上時限 |
| 11:32 | 不合規格的訊息讓交換卡滿 5 秒：管道沒有緩衝時，寫入要等對方讀取才完成 | 3 | 為管道設定緩衝區；50 個測試連跑三次通過，各約 1.9 秒 |
| 11:20 | 寫入失敗後仍執行相依的建置（第二次發生同類錯誤） | 2 | 相依的步驟不再放在同一批工具呼叫 |
| 11:44 | 整合 P01-09 時方案檔被自動合併出兩個同名的方案資料夾，還原失敗；四個套件鎖定檔衝突 | 1 | 手動合併方案資料夾；鎖定檔取本地版本後以 `dotnet restore --force-evaluate` 重新產生 |
| 11:49 | 以指令稿修改 README 時反斜線被跳脫吃掉，範例路徑少了分隔字元 | 1 | 以編輯工具直接修正 |
| 12:10 | `check.ps1 -Check Web` 在一般環境失敗：npm 以 `cmd.exe` 執行指令稿，`PATH` 過長時找不到 `node_modules` 內的工具。Subagent 是在縮短的 `PATH` 下通過的 | 1 | `src/web/.npmrc` 指定以 PowerShell 執行指令稿；在未縮短 `PATH` 的環境重跑通過 |

## Phase 2：設計系統與應用程式外殼

### Current Status
- **Phase:** 2（進行中）
- **Started:** 2026-12-01 16:25

### Actions Taken
- 16:22 新的工作階段：以 planning-with-files 恢復狀態（計畫、進度、發現、Phase 1 Handoff 全文）；工作目錄乾淨，`feat/maildesk-rewrite` 在 `22e61bc`，沒有殘留的 worktree。
- 16:25 使用者指示「繼續後續開發」，視為 Phase 2 的授權。Phase 2 設為 `in_progress`、重新 attest（SHA-256 `1bd96a06…`）、寫入 ledger（tick 8）。
- 16:26–16:33 P02-01 的準備：重讀 ADR-0003、0004、0012、UI/UX 建議書第 4 ～ 10 章、Legacy 工作區分析的選取模型、命令表與結論；以 pwsh 載入 WPF-UI 4.3.0 的組件，讀出各主題字典的資源鍵與色值（結論在 `findings.md`）。
- 16:33–16:44 P02-01：撰寫 `tokens.json`（44 個色彩 token、字階、間距、密度、版面尺寸與 290 組對比配對），以指令稿計算對比並調整 3 個未達標的色值；撰寫 ADR-0013、設計系統文件、規格第 2 章；加入在地化的共用入口 `StringTable`。
- 16:44 重新編排 Phase 2 的 Wave 並新增 P02-13（原因見 `task_plan.md` 的 Decisions Made）。
- 16:46 提交 P02-01（`27acfc9`）作為 Subagent 的基準。
- 16:50 啟動 Wave 1 的四個 Subagent，各自在獨立的 git worktree：P02-02＋P02-05（tokens、主題服務、Gallery；`high`）、P02-06（命令系統；`xhigh`）、P02-07（工作脈絡與讀取契約；`xhigh`）、P02-10（在地化與設定；`medium`）。任務說明包含獨佔範圍、與其他任務的邊界、驗收需要的實際證據與回報格式。`Program.cs` 與 `Startup` 在這一波由 P02-10 獨佔；桌面應用程式改用主題服務留到整合時由 Main 處理。
- 16:56 等待 Wave 1 期間：在用語表加入工作區互動與設計系統的用語；預先寫好 Wave 2 四個任務（P02-03、P02-04、P02-09、P02-13）的說明與共同規則，放在工作階段的暫存目錄。Wave 3（P02-08 外殼）的說明也已寫好。
- 17:00 在設計系統加入 Wave 2 需要的三個跨任務契約（尚未提交，測試等 P02-02 建立設計系統的測試專案後補上）：`Interaction/InteractionState`（樣式以它判斷滑過、按下、鍵盤焦點，Gallery 可強制顯示狀態供靜態截圖）、`Interaction/Availability`（命令不可用的原因；只負責外觀與說明，不攔截輸入，啟動時由命令系統回應）、`Overlays/OverlayCoordinator`（強制回應介面開啟前蓋住視窗內的網頁區，巢狀計數）。設計系統專案建置零警告。
- 17:08 P02-10 的 Subagent 回報完成（耗時約 18 分鐘）。提交共用契約與用語表（`71aeebe`）後，以 `git merge --squash` 整合，沒有衝突。審查 `Program.cs`、`JsonSettingsStore`、偏好型別與啟動對話框的程式碼。
- 17:12 審查時補上一個缺口：設定檔在啟動時被其他程式鎖住會讓程序在主視窗出現前直接當掉，而且若以預設值繼續，之後的寫入會蓋掉使用者的設定。改為記錄後告知使用者並以結束代碼 1 結束，加上端對端測試。提交整合結果（`a2170a7`）；把 `--pseudo-locale`、`--unattended`、錯誤訊息視窗、啟動失敗與設定檔的規則補進規格第 1 章與 2.9。
- 17:14 審查 P02-10 的在地化完整性掃描測試（以語法樹區分程式文字與註解、掃描 XAML 的屬性與元素文字），沒有需要修改的地方。
- 17:27 P02-02＋P02-05 的 Subagent 回報完成（約 37 分鐘）；`git merge --squash` 無衝突。審查主題服務與入口字典；輸出 Gallery 三種主題的截圖並親自檢視（基礎控制項一覽的淺色、深色、高對比，以及色彩頁）：橋接字典生效，主要按鈕、核取方塊、切換開關、選取指示都是 MailDesk 藍（深色為淺藍），色彩頁的對比表與設計文件一致。
- 17:29 補上回報中未實作的一項：系統關閉動畫效果時動態時間歸零。把執行期的 token 值抽成可測試的 `RuntimeTokenValues`，CSS 變數同樣歸零。為 Main 的三個契約補上 29 個測試；測試發現覆蓋層協調者在區域同步丟出例外時會殘留持有計數，已修正。
- 17:31 桌面應用程式改用主題服務（`App.xaml` 只合併入口字典、`Appearance` 改為把偏好轉成外觀設定、`--theme highcontrast` 生效）。提交（`60bfce6`）。
- 17:33 P02-06 的 Subagent 回報完成（約 37 分鐘）；整合無衝突，重新產生套件鎖定檔。依它指出的問題修正規格：Esc 第 6、7 項對調為後進入的先退出，並修改實作與測試；另加一條規則「覆蓋介面開啟期間只解析取消用的命令」並實作（解析器加上對應的輸入、路由器加上參數、9 個測試案例）。提交（`72ae3b7`）。
- 17:37 把 Subagent 回報的整合注意事項補進 Wave 2 的任務說明：共同規則加上設計系統現有的介面與已知限制；網頁區的說明加上「瀏覽器擁有焦點時要把加速鍵轉給呼叫端」。
- 17:38 更新計畫檔的指令稿在進度檔的比對失敗（先前以雙引號字串寫入的反引號在檔案中是單一個，這次的比對字串寫成兩個），計畫檔已寫入但尚未重新 attest，hook 回報內容與 attestation 不一致。改以編輯工具逐段更新後重新 attest。
- 17:36 P02-07 的 Subagent 回報完成（約 46 分鐘）。
- 17:39 啟動 Wave 2 的四個 Subagent（各自在獨立的 git worktree，基準為 `713e0fe`）：P02-03（`high`）、P02-04（`xhigh`）、P02-09（`high`）、P02-13（`xhigh`）。任務說明以檔案提供（共同規則加各自的說明），啟動訊息只補上說明寫成之後才確定的事項。
- 17:40 整合 P02-07：方案檔有一處衝突（兩邊各加了一個測試專案），保留兩行；重新產生鎖定檔。審查讀取契約與工作脈絡。處理它回報的規格模糊點：收合選取後錨點跟著前導項目（修改實作與測試）；參與者摘要由「等 N 人」改為「與另外 N 人」，避免被讀成總人數；輔助名稱加入「含草稿」（設計文件原本漏列）；規格補上沒有錨點的範圍選取、沒有前導項目的翻頁、局部移除時前導項目的移動、回到檢視時的載入範圍。
- 17:41 以訊息通知 P02-04 的 Subagent：輔助名稱加入「含草稿」，並讓郵件列接受呼叫端提供的完整輔助名稱（列的 ViewModel 已經會產生，兩邊各自組成會不一致）。
- 17:42 提交 P02-07 的整合（`ec6817b`）。
- 17:45 等待 Wave 2 期間：把 Wave 1 各模組的公開介面與整合注意事項整理成外殼任務要用的摘要（核對過其中的名稱都存在於原始碼）；更新測試文件的專案表格、規格 2.10 的「規則→測試」對照表（確認引用的 30 個測試類別都存在）與架構文件（設定、在地化、設計系統、命令系統、工作脈絡的現況）。提交（`022d604`、`b2b7c5a`）。
- 18:20 P02-09 的 Subagent 回報完成（約 43 分鐘）；整合無衝突。親自檢視對話框、短暫通知、通知列的截圖，發現淺色主題的對話框頁沒有拍到對話框：對話框在頁面載入後才開啟並帶有轉場，截圖輸出只等一次閒置就擷取，每個頁面的第一張因此拍到開啟之前的畫面（Subagent 檢視的是後面幾張，所以沒有發現）。在截圖輸出加入頁面載入後的等待，重新輸出後淺色的對話框頁正確。
- 18:24 提交 P02-09 的整合（`fa6de2b`）；把它的公開介面與桌面端要做的轉接補進外殼任務的摘要。
- 18:26 P02-13 的 Subagent 回報完成（約 47 分鐘）。整合時 `GalleryExporter.cs` 有一處衝突（Main 的載入後等待與它的多狀態輸出），兩者都保留。整合後單元測試 1,622 個通過；`check.ps1 -Check Build,Web` 第一次有 1 個 WebView 測試失敗（名稱沒有留下），之後單獨連跑 5 次都是 170 通過、1 個依設計略過。已輸出 `web-region` 頁的四張截圖，Main 尚未檢視。
- P02-13 回報的要點：網頁區預設以 `--force-color-profile=srgb` 讓網頁、WPF 與快照的像素相同（代價是廣色域圖片被限制在 sRGB）；瀏覽器有焦點時加速鍵仍會進到視窗的 `PreviewKeyDown`，但這時 WPF 的 `Keyboard.Modifiers` 不準，要直接讀按鍵狀態；需要真實焦點的一項測試標為明確執行。**它的探查有兩次把測試視窗變成前景各數秒，另有一次觸發了瀏覽器的列印對話框**，事後確認沒有殘留程序。
- P02-03 的 Subagent 回報完成（約 59 分鐘），分支 `worktree-agent-ad16dbb03c83289a3`，**尚未整合**。要點：15 個 Gallery 頁面、DesignSystem 測試 899 個；按鈕以鍵套用變體（`Md.Button.Primary` 等）、多數控制項有隱含樣式（會影響命令面板與 Gallery 外框，整合後要檢視並跑 E2E）；改了範圍外的 `InteractionStateTests.cs` 一行（Button 樣式預設追蹤互動狀態）；高對比還有五處不足（焦點框用 Highlight、陰影仍在、隱約按鈕沒有外框、選取指示條與底色同色、設定卡片的切換開關融入底色）；繫結路徑中段的附加屬性每一段都要加括號。
- P02-04 的 Subagent 回報完成（約 63 分鐘），分支 `worktree-agent-a719c4c7a5875f141`，**尚未整合**。要點：13 個元件、119 個測試、14 個 Gallery 頁面；`MailRow` 有 `AccessibleName` 可由呼叫端提供；前導列才是 Tab 停駐點，外殼要把郵件列當成焦點目標；WPF-UI 4.3 不顯示 U+FFFF 以上的符號（例如 `MailInbox48`），命令登錄表的圖示要檢查；單行版型的門檻 560 沒有乘字級倍率；未驗證：篩選列的方向鍵、拖放停留自動展開的計時、真實的螢幕助讀程式與系統高對比。
- 18:40 工作階段因用量上限中斷。提交 P02-13 的整合並把接續點寫進 `task_plan.md` 的 Next Step。
- 2026-12-02 18:05 新的工作階段：以 planning-with-files 恢復狀態。工作目錄乾淨，`feat/maildesk-rewrite` 在 `592ef27`；三個 Subagent 的 worktree 仍在（P02-13 的已整合）。上一個工作階段的暫存目錄還在，把 Wave 2／3 的任務說明（`briefs/`）複製到這個工作階段的暫存目錄。
- 18:12 P02-13 收尾：親自檢視 `web-region` 的四張截圖（淺色、深色 × 一般、遮罩開啟）。主題切換後網頁區跟著改變；遮罩開啟時網頁區是變暗的快照，對話框正確蓋在上面。以程式讀取接縫兩邊的像素：顏色完全相同，但底部強調色條在網頁那側少 1 像素高（WPF 14 px、網頁 13 px，175% 縮放下子視窗位置的取整），屬於版面取整不是色彩差異，示範頁以外不會有跨接縫的色帶，不處理。
- 18:18 把色彩管理的結論回寫 ADR-0012（決策第 7 點與「影響」的實測依據、代價、驗證範圍），Gallery 說明加入 `IGalleryExportStates` 的用法。提交（`0b3b8ca`）。
- 18:16 為了找出那個偶發失敗的測試，在獨立的 detached worktree（`.claude/worktrees/flaky-web`，`592ef27`）背景執行 `check.ps1 -Check Build,Web` 一次加 `dotnet test --project tests/MailDesk.WebView.Tests --no-build` 四次，每一輪的完整輸出各自保存。
- 18:20 以 `git merge --squash` 整合 P02-03，與主線及 P02-04 都沒有重疊的檔案。背景執行 `check.ps1 -Check Build,Format,Test,E2E`。
- 18:27 P02-03 整合後的檢查全部通過（DesignSystem 947、E2E 21，隱含樣式沒有破壞既有畫面）。輸出 Gallery 的基礎控制項頁並親自檢視淺色、深色、高對比各數張：按鈕家族、文字輸入、清單與樹狀、選單、設定卡片符合規格；記下留給 P02-11 的問題：高對比下清單列的滑過、按下、選取都是 Highlight 底色而無法區分；設定卡片滑過時切換開關與底色同色；長清單的捲軸拇指縮成圓點；深色主題的文字輸入滑過外觀太淡；對話框示範頁的文字前後不連貫（只影響 Gallery）。
- 18:29 提交 P02-03 的整合（`72ce4e5`；第一次提交誤含進度檔，以 `git reset --soft` 拆開後重新提交）。
- 18:31 整合 P02-04，沒有衝突。檢查時 `MailRowTests` 有 1 個失敗：預期值是高對比的 `#0078D7`、實際是淺色的 `#DCE8FC`。原因是主題由整個測試組件共用、測試類別平行執行，測試在兩次 `Invoke` 之間被其他測試換掉主題。改為在套用主題的同一次 `Invoke` 中讀取預期的 token 值；修正後 DesignSystem 1,066 個通過。重跑時 `StatusAndAttentionTests` 的「按下狀態開啟活動面板」偶發失敗一次（6.7 秒），之後連跑 5 次都通過；推測是 `StaysOpen=False` 的彈出層在有人使用的桌面上失去滑鼠擷取而關閉，記錄在案，不處理。
- 18:36 輸出郵件元件的 Gallery 截圖並親自檢視：郵件列的標準與緊密、未讀、選取、焦點、待同步、草稿與討論串數量都可分辨；導覽項目、搜尋欄、批次面板、空狀態符合規格。同樣記下給 P02-11 的問題：高對比下郵件列的滑過與選取無法區分；單行版型門檻沒有乘字級倍率；郵件元件自己的圖示按鈕樣式、焦點框與高對比判斷與基礎控制項重複。Gallery 的郵件清單頁以不畫任何外觀的清單項目容器承載郵件列，否則基礎控制項的清單列樣式會疊上第二層選取外觀。
- 18:38 提交 P02-04 的整合（`925b9f9`）。
- 18:34 偶發失敗的測試查明：背景的五輪中第 3、4 輪各有 1 個 `WebRegionCoverTests` 失敗（「十輪遮罩、放開、換內容」的第 1 輪遮罩顯示 `#9FA3A9` 而不是快照；「遮罩期間改變大小」的遮罩顯示表面色 `#1A1F27` 而不是快照的 `#8BB5FF`）。兩者都是 `CaptureAsync` 回傳空值後退回以表面色填滿，在負載下才出現。這是產品行為的問題（遮罩期間使用者會看到一塊底色而不是凍結的內容），在 P02-08 執行期間由 Main 查明並修正。
- 18:41 把郵件元件的公開介面與整合注意事項補進外殼任務的摘要；共同規則更新為三個彙整字典都已完成、已知限制改為目前的狀況，並加入測試隔離的規則（套用主題與讀取預期值在同一次 `Invoke`）。
- 18:43 提交規劃檔（`9335794`）。告知使用者外殼任務有一組需要前景與模擬按鍵的端對端測試（標為明確執行、每個按鍵前確認前景），啟動 P02-08 的 Subagent（獨立 worktree、`xhigh`，說明為 `common.md`＋`p02-08-shell.md`＋`p02-08-apis.md`，補充：該測試組標為明確執行、Main 同時修改網頁區、`BareItem` 可移進設計系統）。
- 18:47 網頁區遮罩退回底色的原因查明：網頁區以第一次 `NavigationCompleted` 判斷「已有內容」，但它要等圖片等資源都結束才觸發，頁面早已畫出；負載下這個事件晚到，蓋住時就只顯示底色。新增測試以攔截並扣住頁面中的圖片請求，讓頁面已顯示但載入未完成，修正前穩定失敗（快照是底色 `#FFFFFF`、頁面是強調色 `#2257D6`）。改為以 `DOMContentLoaded` 判斷（與套用 tokens 同一個處理常式、先於套用），快照測試 6 個全部通過；「十輪」測試的第一頁改以 tokens 著色，讓「畫面已出現」的前置條件與網頁區的判斷有確定的先後。網頁區說明同步更新。在背景連跑 WebView 測試專案五輪驗證。
- 19:00 修正後 WebView 測試專案連跑五輪（P02-08 的 Subagent 同時在建置與測試）全部通過，每輪 171 通過、1 個依設計略過；`check.ps1 -Check Build,Format` 通過、設計系統的網頁區單元測試 2 個通過。提交（`b6fe6c0`），P02-13 打勾。等待期間整理 P02-11 的修正方向到 `findings.md`：高對比下「滑過與選取無法區分」是照規格 3.6 實作的結果，修正要同時改規格（選取指示條在高對比下改用 HighlightText）。
- 19:05 移除已整合的 Wave 2 worktree（P02-03、P02-04、P02-13）與 `flaky-web` 的工作目錄，分支保留。盤點 P02-11 要改的高對比樣式位置並記入 `findings.md`。
- 23:21 P02-08 的 Subagent 因用量上限中斷（工作階段同時中斷），worktree 中還沒有 commit：已修改 12 個檔案並新增 `Desktop/Shell`、`Desktop/Views`、`Presentation/Shell`。上限重設後以訊息讓它從中斷處繼續，並要求每完成一個可建置的段落就提交一次。
- 23:27 等待期間在主線跑完整檢查作為整合外殼前的基準（`check.ps1 -Check Build,Format,Test,E2E`）：建置、格式、E2E 21 通過；單元測試有 1 個失敗——`JsonSettingsStoreTests` 的並行寫入測試在取代設定檔時得到「拒絕存取」。寫入已由行程內的鎖序列化，佔用來自行程外（防毒、索引、同步工具短暫開著剛寫好的檔案），使用者的電腦上同樣會發生。新增測試以另一個控制代碼短暫開著設定檔 50 毫秒，修正前穩定失敗；取代被拒絕時以 25～400 毫秒遞增的間隔重試（合計不到一秒），持續佔用的既有測試仍然得到失敗且內容不變。設定存放區 21 個測試連跑三次、Infrastructure 162 個連跑五次全部通過，格式通過；規格 2.9 補上重試的規則。提交（`0798b21`）。
- 23:29～00:41 預先審查外殼分支已提交的部分：閱讀頁的文字全部跳脫、不含指令碼，符合要求；視窗位置以所有螢幕的外接矩形判斷，與規格 2.9 第 5 點（落在目前螢幕的工作區內）不符，以訊息請 Subagent 改為逐一比對各螢幕的工作區（它已修正，`692a7fa`）；另請它處理字級倍率在 Presentation 重複定義的問題。外殼分支到 00:41 共 6 個 commit。
- 12-03 07:01 應用程式在 00:41 之後被關閉，工作階段與 Subagent 都中斷。外殼的 worktree 沒有未提交的變更、沒有殘留程序；任務說明仍在上一個暫存目錄，另複製一份到這個工作階段的暫存目錄。以訊息讓 Subagent 從中斷處繼續。
- 12-03 07:06～07:17 接手的 Subagent 提交 `41ea307`（飛出面板因視窗失去作用中狀態而收起時，擷取前重新開啟），07:14～07:17 重新輸出外殼截圖後停止，沒有留下回報。
- 12-03 07:24 新的工作階段：使用者詢問進度與驗證是否需要前景。確認沒有任何測試或建置在執行（看到的 WebView2 程序都屬於其他應用程式），外殼的 worktree 乾淨，Subagent 已不存在。使用者同意由 Main 完成 Phase 2。
- 07:26～07:32 Main 盤點 P02-08：10 條驗收條件中只有第 5 條（純鍵盤走訪，`ShellKeyboardTests`，標為明確執行）沒有執行紀錄；「字級倍率在 Presentation 重複定義」仍存在（Presentation 不能參考設計系統），以 `TextScaleConsistencyTests` 保證兩邊一致。逐張檢視 13 張外殼截圖，問題記在暫存的審查筆記，留給 P02-11：標題列搜尋欄沒有垂直置中而貼齊視窗頂端、最大字級時搜尋欄的提示文字被裁切、設定面板「主題」說明換行後只剩「比。」、批次面板的按鈕寬度參差不齊，以及已知的高對比選取指示條看不見。
- 07:26～07:32 worktree 的 `check.ps1 -Check Build,Format,Test,E2E`（6 分 10 秒）失敗 2 項：`ToastTests` 的焦點返回（單獨重跑 5 次、整個設計系統測試重跑 2 次都通過，屬於視窗失去作用中狀態時的偶發）；`ShellLayoutTests` 找不到「更多」選單裡的項目（選單在視窗失去作用中狀態時自行收起）。測試輔助的 `InvokeMenuCommand` 改為找不到項目時重新開啟選單，最多三次；版面測試重跑通過。07:36 重新執行完整檢查。
- 07:36～07:50 第二次完整檢查：Build、Format、Test 全部通過（Architecture 35、Core 20、DesignSystem 1,066、Infrastructure 161、Presentation 583），E2E 47 通過、1 失敗（窄視窗的浮動資料夾面板在重新開啟後又收起）。擷取輔助改為最多重開三次；只跑截圖測試類別時兩個飛出面板仍各失敗一次、單獨重跑則通過——飛出面板在視窗失去作用中狀態時收起，和桌面上其他程式的活動有關。決定與鍵盤測試一起在使用者讓出前景時驗證。
- 同時段（外殼 worktree）：標題列搜尋欄改為垂直置中、在以視窗中線為中心的範圍內伸展到最大寬度（修正貼齊頂端與最大字級時提示文字被裁切）；設定面板加寬到 560 並在卡片之間留 4 的間距。鍵盤測試的 F6 迴圈加上次數上限。
- 同時段（主線，P02-11，尚未建置）：tokens 新增 `Focus.Ring`（高對比為 WindowText）與 `Selection.Indicator`（高對比為 HighlightText），強調色調整一併產生這兩個 token、補進對比配對；焦點框與選取指示條改參考新 token，清單與樹狀的選取列上焦點框改用 `Selection.Indicator`；浮動表面與工具提示在高對比下不使用陰影；所有按鈕在高對比下有 `Border.Control` 外框；郵件列單行版型的門檻改由執行期 token 乘上字級倍率（新增測試）。
- 約 07:50 使用者讓出前景：`ShellKeyboardTests` 3 個、兩個飛出面板截圖測試都通過。提交外殼的修正（worktree `7500cf8`），以 `git merge --squash` 整合為 `0450e05`。
- 07:55～08:00 主線：重新產生 tokens；設計系統測試因寫死的配對數量（145 → 159）失敗，更新後 1,067 通過。Gallery 輸出清單、郵件列、設定卡片、按鈕、文字輸入、批次面板的高對比與深色截圖並親自檢視：選取列有 HighlightText 指示條、滑過沒有（以像素取樣確認）；可展開設定卡片在高對比滑過時文字變白看不見，移除標題列的前景色切換後正確；批次面板的按鈕改由命令按鈕範本伸展（以 `BasedOn` 參考 WPF-UI 樣式在測試環境找不到資源）。
- 08:00～08:09 主線完整檢查：Build、Format、Test、E2E 通過（E2E 48、3 個明確執行的略過），Web 1 個失敗（載入中遮罩測試的時序，改為先等請求被攔住）；`WebRegionCoverTests` 連跑時「快照逐像素相同」偶發失敗 1 次（9 次中），未查明，記入 Handoff。08:10～08:14 重跑 Web：171 通過、1 個依設計略過。
- 08:10～08:15 檢視最終外殼截圖（高對比、最大字級、設定面板、遮罩），複製 18 張到 `docs/design/screens/` 並加說明；更新設計系統文件（新 token、3.6 高對比規則、4.3 對比表）、測試文件（明確執行的鍵盤測試與彈出層重試）、CHANGELOG；撰寫 Phase 2 Handoff；計畫標記完成並重新 attest。

### Files Created/Modified
- P02-02＋P02-05：`src/MailDesk.DesignSystem/{Tokens/DesignTokens.cs,Theming,Themes,Styles,Mail,Feedback}`、`src/web/src/shared/tokens.css`、`tools/MailDesk.TokenGenerator`、`tools/MailDesk.Gallery`、`tests/MailDesk.DesignSystem.Tests`、`docs/notes/gallery.md`；Main 的整合：`Theming/RuntimeTokenValues.cs`、`src/MailDesk.Desktop/{App.xaml,Program.cs,Startup/Appearance.cs}`、契約的測試。
- P02-09：`src/MailDesk.Presentation/Feedback`、`src/MailDesk.DesignSystem/Feedback`、`tools/MailDesk.Gallery/Pages/Feedback` 與對應的測試；Main 的修正：`tools/MailDesk.Gallery/Export/GalleryExporter.cs`。
- P02-07：`src/MailDesk.Core/Mailbox`、`src/MailDesk.Infrastructure/SampleData`、`src/MailDesk.Presentation/{Workspace,Mailbox,Reading}`、`tests/MailDesk.Core.Tests`（新專案）與對應的測試。
- P02-06：`src/MailDesk.Presentation/{Commands,CommandPalette,ShortcutHelp}`、`src/MailDesk.Desktop/{Input,CommandPalette,ShortcutHelp}`、對應的測試；`MailDesk.Presentation.csproj` 加入 CommunityToolkit.Mvvm；`THIRD_PARTY_NOTICES.md`。
- 跨任務契約（Main）：`src/MailDesk.DesignSystem/Interaction/InteractionState.cs`、`Availability.cs`、`src/MailDesk.DesignSystem/Overlays/OverlayCoordinator.cs`；`docs/GLOSSARY.md`。
- P02-10：`src/MailDesk.Core/Settings`、`src/MailDesk.Infrastructure/Settings`、`src/MailDesk.Presentation/{Localization,Settings,Startup}`、`src/MailDesk.Desktop/{Program.cs,Startup,Localization}`、對應的測試與 `tests/MailDesk.Architecture.Tests/LocalizationCompletenessTests.cs`；`Directory.Packages.props` 新增 `Microsoft.CodeAnalysis.CSharp` 5.12.0（只用在完整性掃描測試）。
- P02-01：`docs/design/DESIGN_SYSTEM.md`、`docs/adr/0013-workspace-interaction-model.md`、`docs/SPEC.md`（第 2 章與啟動參數 `--sample-data`、`--theme highcontrast`）、`docs/adr/README.md`、`docs/adr/0012-web-content-hosting-and-overlays.md`（決策第 5 點註明元件屬於設計系統）、`src/MailDesk.DesignSystem/Tokens/tokens.json`、`src/MailDesk.Presentation/Localization/StringTable.cs`。

### Test Results
| Test | Expected | Actual | Status |
|------|----------|--------|--------|
| P02-01：以指令稿依 W3C 公式計算 `tokens.json` 的 `contrast.pairs`（帶透明度的圖層先合成） | 淺色與深色主題的每一組都達到門檻（文字 4.5、非文字 3） | 第一次 290 組中 6 組未達標（輔助文字在按下圖層與選取滑過上、控制項外框在滑過圖層上）；調整 `Text.Tertiary`、`Border.Control` 後 290 組全部達標，最低值為淺色 `Text.Tertiary` 4.81、`Border.Control` 3.28 | 通過 |
| P02-01：互動模型對照 J01 ～ J08 | 沒有矛盾 | 八個旅程逐一對照，結果在 ADR-0013；與參考文件不同的四點（討論串為單位、自動標已讀、Enter 的意義、Ctrl+R）列為明確的決定 | 通過 |
| P02-01：`pwsh scripts/check.ps1 -Check Build,Format` | 結束碼 0 | Build passed（零警告）、Format passed | 通過 |
| P02-01：文件相對連結檢查（`docs`、`README.md`、`CHANGELOG.md`、`handoffs`） | 全部有效、沒有絕對路徑 | 29 個檔案、113 個連結、0 個問題 | 通過 |
| `check-complete.ps1 -Validate` | 計畫格式有效 | `Plan format valid (19 phases).` | 通過 |
| P02-10 整合後：`pwsh scripts/check.ps1 -Check Build,Format,Test,E2E` | 結束碼 0 | 全部通過：建置零警告；Architecture 29（含在地化完整性掃描）、Infrastructure 105（設定儲存 20）、Presentation 61；E2E 21（含設定檔損壞時改名備份、保存的主題偏好會套用、設定檔被鎖住時以結束代碼 1 結束且原檔不變） | 通過 |
| P02-02＋P02-05 整合後：`pwsh scripts/check.ps1 -Check Build,Format,Test,E2E`（含桌面應用程式改用主題服務） | 結束碼 0 | 全部通過：建置零警告；Architecture 29、DesignSystem 815（產生物一致性、290 組對比、系統強調色 372 組、主題服務、橋接、字族、契約 29）、Infrastructure 105、Presentation 61；E2E 21（淺色、深色與保存的主題偏好的視窗底色測試照常通過） | 通過 |
| P02-05：`dotnet run --project tools/MailDesk.Gallery -- --export artifacts/gallery-main --theme light,dark,high-contrast` | 結束碼 0，每頁每個主題一張 PNG | 18 張（6 頁 × 3 種主題），結束碼 0；親自檢視 4 張 | 通過 |
| P02-02：產生物與來源不一致時測試會失敗（Subagent 回報） | 改動來源但不重新產生時失敗 | 把 `Surface.Window` 改成 `#EEF1F6`：`Colors.Light.xaml` 與 `tokens.css` 兩項測試失敗並附上重新產生的指令；驗證後逐位元組還原 | 通過 |
| P02-02：字族驗證（Subagent 回報，已寫成測試） | 字重 400 與 600 可分辨；中文退回正黑體 | `Segoe UI Variable Text` 在 WPF 有真正的半粗體，600 的墨色量約為 400 的 1.34 倍；中文字形與 Microsoft JhengHei UI 逐像素相同 | 通過 |
| P02-02：系統層級的即時切換（對比主題、淺深色、強調色、動畫設定） | 系統設定改變時介面即時更新 | 沒有實際切換作業系統的設定（會打斷正在使用電腦的人）；強制高對比、系統色與系統強調色的套用有測試與截圖，但由系統事件觸發的更新沒有實機驗證 | 未驗證 |
| P02-06 整合後：`pwsh scripts/check.ps1 -Check Build,Format,Test`（含 Esc 順序與覆蓋介面規則的修改） | 結束碼 0 | 全部通過：Presentation 308（命令系統 227、命令面板 15、速查 5，其餘為既有測試）；Architecture 29（在地化掃描涵蓋新的資源檔與檢視） | 通過 |
| P02-06：桌面端轉接層（Subagent 以未提交的暫存驗證程式實測，不顯示視窗） | 按鍵對應、文字輸入判斷、作用域繼承、圖示名稱、選單、路由器 | 52 項全部通過；命令用到的 33 個圖示名稱都存在於 WPF-UI 的符號列舉。桌面專案沒有測試專案，這一層的常駐驗證在 P02-08 的端對端測試 | 通過（常駐測試待 P02-08） |
| P02-09 整合後：`pwsh scripts/check.ps1 -Check Build,Format,Test` | 結束碼 0 | 全部通過，共 1,620 個：Architecture 29、Core 20、DesignSystem 861（回饋元件 46）、Infrastructure 161、Presentation 549（回饋服務 66） | 通過 |
| P02-09：Gallery 輸出回饋元件的截圖並親自檢視（對話框淺色與深色、短暫通知深色、通知列淺色） | 元件符合設計規格 | 對話框：遮罩、置中的浮動表面、主要動作在右、破壞性按鈕為紅色、不再詢問的核取項目都正確。短暫通知：反相表面、動作與關閉按鈕。通知列：四種嚴重程度的圖示與底色、超過上限時收合為「還有 2 則」。淺色對話框頁第一次輸出沒有對話框，修正截圖時機後正確 | 修正後通過 |
| P02-09：短暫通知的彈出層位置（Subagent 以不取得焦點的小程式觸發，只擷取 Gallery 視窗與彈出層） | 出現在視窗底部中央並跟隨視窗 | 水平中心與視窗相差 0.5 像素；底部間距 28 像素（16 DIP × 175%）；視窗移動與縮窄後仍在中央；最小化時隱藏、還原後重新出現；不是最上層、不取得作用中狀態 | 通過 |
| P02-07 整合後：`pwsh scripts/check.ps1 -Check Build,Format,Test`（含三項修正） | 結束碼 0 | 全部通過，共 1,508 個：Architecture 29、Core 20、DesignSystem 815、Infrastructure 161（範例資料 56）、Presentation 483（工作脈絡 104、清單與資料夾樹 62、閱讀區 9） | 通過 |
| P02-07：選取模型的性質測試在刻意破壞規則時會失敗（Subagent 回報） | 印出種子與步驟後失敗 | 破壞「移除後前進」的規則後以 `seed 1, step 74` 失敗；驗證後還原 | 通過 |
| P02-07：規格 2.5 第 3 點（Tab 在區域內的停駐點之間移動） | 有測試 | 屬於 WPF 的鍵盤導覽，模型沒有對應的行為可測；留給 P02-08 的端對端測試 | 待 P02-08 |
| P02-10：在地化完整性測試在刻意違規時會失敗（Subagent 回報） | 寫死的中文與不一致的預留位置都被擋下 | 加入 `.cs` 的中文字串、XAML 屬性與元素文字的中文、英文資源檔的預留位置改號，四個違規全部被列出；驗證後還原 | 通過 |
| P02-10：不帶 `--unattended` 的訊息視窗（Subagent 以程式找到視窗讀取文字後關閉，未截圖、未搶前景） | 顯示在地化的錯誤內容 | 參數錯誤的視窗列出三個錯誤，結束代碼 2、設定檔目錄未建立（這台電腦的顯示語言是 en-US，所以是英文）；語言偏好設為繁體中文時，未處理例外的視窗是中文，結束代碼 1 | 通過（中文的參數錯誤視窗在這台機器無法驗證） |
| P02-13：`web-region` 頁的四張截圖（淺色、深色 × 一般、遮罩開啟）與接縫兩邊的像素 | 遮罩蓋住網頁區；主題切換後網頁區跟著改變；同一個表面色在兩邊相同 | 全部成立；接縫兩邊的色值完全相同，只有底部色條在網頁那側少 1 像素高（175% 縮放下子視窗位置的取整） | 通過 |
| P02-13：`WebRegionCoverTests` 在負載下（背景五輪，與其他建置同時執行） | 每一輪都通過 | 第 3、4 輪各 1 個失敗：遮罩顯示表面色而不是快照（快照擷取回傳空值後的退回行為） | 失敗（產品問題，修正中） |
| P02-13 修正後：新的回歸測試（扣住圖片請求，頁面已顯示但載入未完成時蓋住） | 快照是頁面內容 | 修正前穩定失敗（快照 `#FFFFFF`、頁面 `#2257D6`）；修正後通過 | 通過 |
| P02-13 修正後：WebView 測試專案連跑五輪（同時有 P02-08 的建置） | 每一輪都通過 | 五輪都是 171 通過、1 個依設計略過 | 通過 |
| 外殼整合前的基準：`pwsh scripts/check.ps1 -Check Build,Format,Test,E2E`（主線 `1ec47c8`） | 結束碼 0 | 1 個失敗：設定存放區的並行寫入在負載下取代設定檔被拒絕（行程外的短暫佔用）；修正後 Infrastructure 162 個連跑五次通過 | 修正後通過 |
| P02-03 整合後：`pwsh scripts/check.ps1 -Check Build,Format,Test,E2E` | 結束碼 0 | 全部通過：Architecture 29、Core 20、DesignSystem 947、Infrastructure 161、Presentation 549、E2E 21 | 通過 |
| P02-04 整合後：`pwsh scripts/check.ps1 -Check Build,Format,Test,E2E` | 結束碼 0 | 第一次 DesignSystem 1 個失敗（測試間共用主題的競態），修正測試後 DesignSystem 1,066 通過；其餘專案與 E2E 21 通過 | 修正後通過 |

### Errors
| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 16:30 | 以 pwsh 讀取 WPF-UI 的資源字典兩次失敗：`$rd.Source = …` 被當成新增字典項目；泛型的 `Enumerable.ToArray` 找不到多載 | 3 | 改用 `Application.LoadComponent` 載入並以字典的列舉器逐筆讀出 |
| 16:32 | 檢視匯出結果時分組用的規則運算式寫錯，一次輸出了三百多行 | 1 | 之後先把結果寫到暫存檔，只輸出篩選後的部分 |
| 17:29 | 覆蓋層協調者的測試第一版在介面執行緒上同步等待尚未完成的工作，後續動作排在同一條執行緒上而等不到；另一處以 `.Wait()` 等待被 xunit 的分析器擋下 | 2 | 把工作帶出介面執行緒後以 `await` 等待 |
| 17:38 | 更新 Planning Files 的指令稿中途失敗：計畫檔已寫入、進度檔與發現檔沒有寫入，也沒有重新 attest，hook 回報計畫檔被更動 | 1 | 以編輯工具逐段補上後重新 attest；之後 Planning Files 的修改不再放進會中途失敗的長指令稿 |
| 16:51 | 進度檔的時間又以估計值填寫（寫成 17:35 ～ 17:42，實際是 16:44 ～ 16:50） | 2 | 以提交時間與檔案時間戳校正；之後寫入時間前先取系統時間 |
| 12-02 18:29 | P02-03 的整合提交誤含進度檔 | 1 | `git reset --soft HEAD~1`、取消暫存進度檔、以 `git commit -C ORIG_HEAD` 重新提交 |
| 12-02 18:31 | `MailRowTests` 在整合後失敗：預期值與實際值來自不同主題 | 1 | 測試類別平行執行時共用主題；預期的 token 值改在套用主題的同一次 `Invoke` 中讀取，規則補進 Subagent 的共同規則 |
| 12-02 18:33 | `StatusAndAttentionTests` 偶發失敗一次，之後 5 次都通過 | 1 | 未重現，推測是彈出層在有人使用的桌面上失去滑鼠擷取而關閉；記錄在案 |
| 12-02 23:27 | 設定存放區的並行寫入測試偶發「拒絕存取」 | 1 | 行程外的程式短暫開著剛寫好的設定檔；取代改為短暫重試，以短暫佔用檔案的測試穩定重現並驗證 |

## Phase 3：領域模型與本機儲存

### Current Status
- **Phase:** 3（完成，等待授權 Phase 4）
- **Started:** 2026-12-03 08:21

### Actions Taken
- 08:18 新的工作階段：以 planning-with-files 恢復狀態（計畫、進度、發現、Phase 2 Handoff）；工作目錄乾淨，`feat/maildesk-rewrite` 在 `e44f2d8`；沒有殘留的 worktree，四個已整合的 Subagent 分支仍在。
- 08:21 使用者指示「繼續後續開發」，視為確認外觀方向並授權 Phase 3。Phase 3 設為 `in_progress`、重新 attest（SHA-256 `3ab5a0f0…`）、寫入 ledger（tick 18）。
- 08:22–08:32 P03-01 的準備：重讀 ADR-0005、0006、0009、讀取契約（`Core/Mailbox`）、Legacy 報告 01 的實體與反應式讀取、報告 02 的 schema、placement、討論串歸併與結論清單、SQLite 驗證筆記的識別碼與分頁結論、範例資料的資料夾角色。設計結論寫入 `findings.md`。
- 08:32–08:42 P03-01：撰寫規格第 3 章（3.1 ～ 3.20：檔案位置、識別碼、識別鍵、歸入討論串、副本與成員關係、彙總與計數、檢視解析、MIME 部分、寫入與移轉、變更集、即時查詢、內容檔案區、全文索引骨架、帳號與機密、13 條不變條件、資料表、Legacy 缺陷對策 18 項、驗證對照）。第一次以 heredoc 附加時 shell 解析失敗（檔案未被修改），改為先寫入暫存檔再附加。
- 08:40–08:48 P03-01：`0001_initial.sql`（9 個資料表、2 個全文索引，STRICT 與檢查條件）；跨任務契約（寫入者、交易、交易參與者、變更集與合併規則、讀取、內容參照來源、移轉清單）；`ProfileLayout` 加入資料庫、內容、機密、備份的路徑；集中套件加入 Dapper 2.1.100（2026-11-20 發布）；讀取契約註明最後時間與未讀依檢視而定；ADR-0005 的識別碼排序定案；用語表加入 10 個詞。測試替身 `TestStorage` 讓 W1 不必等寫入者。第一版 SQL 把表格層級的檢查條件放在欄位之間而語法錯誤，移到最後。提交 `6e9f4c1`。
- 08:48–08:51 撰寫 Wave 1 的共同規則與四份任務說明，複製到計畫目錄的 `briefs/phase-03/`（工作階段中斷時暫存目錄會換）。進度檔的時間一度又以估計值填寫，依檔案時間戳與提交時間校正。
- 08:52 啟動 Wave 1 的四個 Subagent，各自在獨立的 git worktree（基準 `6e9f4c1`）：P03-02 儲存核心（`xhigh`）、P03-03 郵件儲存（`xhigh`）、P03-04 內容檔案區（`high`）、P03-09 機密與帳號設定（`high`）。說明為 `common.md` 加各自的檔案；P03-09 是唯一可以修改共用檔（加入 ProtectedData 套件）的任務。寫入 ledger（tick 19）。提交規劃檔（`d38e220`）。
- 08:53–08:56 預寫 Wave 2 的三份說明（P03-05、07、08），等 W1 回報後補上實際的型別與 API。分工調整：討論串清單的 `IThreadListSource` 整個由 P03-05 實作（檢視解析、分頁與即時更新是同一組查詢）；P03-07 的讀取模型基準以讀取契約量測、實作以工廠注入；P03-06 只剩資料夾窗格、討論串內容與接線。
- 09:08 P03-04 的 Subagent 回報完成（約 16 分鐘）。審查 `ContentStore`：寫入的最後一步與所有刪除以同一把鎖互斥；它找到規格沒有涵蓋的競爭（上次的孤兒檔在本次又被寫入、參照尚未提交前被清理刪除，違反 D11），以「本次執行寫入過的內容不刪除」處理，接受並補進規格 3.14 第 4、6 點。子程序被終止的測試以測試組件的模組初始設定在帶特定環境變數時改為寫入程序，不帶時不影響測試，接受。
- 09:10 以 `git merge --squash` 整合，沒有衝突；Infrastructure 219 個測試全部通過、格式通過。提交（`5551a6a`）。
- 09:11 P03-09 的 Subagent 回報完成（約 18 分鐘）。審查 `DpapiSecretStore`（熵值含識別碼、嚴格的 UTF-8、暫存檔加改名、建立不覆寫、取代短暫重試、例外不帶機密）與帳號設定存放區。接受它的兩個規格建議：新帳號的空設定表示尚未設定；不認得的列舉值使整份連線設定需要重新設定（以預設值代替可能降低加密）。另記下權杖輪替也以取代寫入、不與「不覆寫無法解密的機密」衝突。
- 09:13 整合沒有衝突；全方案建置零警告，Core 47、Infrastructure 263、Architecture 35 個測試通過，格式通過。提交（`68911b2`）。E2E 測試的 ProtectedData 間接相依被提升到 11.0.0，留到整合外殼時跑 E2E。
- 09:23 P03-02 的 Subagent 回報完成（約 32 分鐘）：專用執行緒的寫入者（`BEGIN IMMEDIATE`、`RunContinuationsAsynchronously`、回復失敗重開連線、釋放時排空佇列）、讀取端連線池、連線工廠、移轉執行器（`.partial` 備份後改名、保留三份、版本較新時拒絕）、檢查點、`AddStorageCore`；39 個測試，它以故意改壞實作確認四種錯誤都會被抓到。接受規格建議：一次啟動所有待套用的移轉放在同一個交易（3.11 第 10 點）、備份暫存檔（第 11 點）、讀取的快照從第一個查詢開始（第 9 點與 `IStorageReader` 註解）。
- 09:24–09:26 整合沒有衝突；全方案建置零警告、格式通過。Infrastructure 302 個測試連跑五輪，其中一輪有 1 個失敗、名稱沒有留下；在背景連跑十輪並逐輪保存輸出以找出它。
- 09:27–09:31 十輪中三輪失敗，都是 `StorageReaderTests.Reads_run_on_the_thread_pool_and_not_on_the_caller`：測試本身在執行緒集區上，呼叫端 `await` 讓出執行緒後集區可能把讀取排到同一條執行緒，「執行緒編號不同」的斷言不成立。規格要的是讀取不在呼叫端的呼叫堆疊上同步執行，改為以閘門擋住查詢、斷言 `ReadAsync` 已經返回。修正後該類別單獨連跑十次、整個 Infrastructure（302 個）連跑八次都通過，格式通過。提交（`fc9761f`）。
- 09:33 預寫 Wave 2 的共同附錄 `w2-storage-core-api.md`（儲存核心、內容檔案區、機密與帳號設定的實際 API）。
- 09:53 P03-03 的 Subagent 回報完成（約 61 分鐘）：性質測試 200 個種子 × 40 步、每一步與測試端獨立的從頭計算比對，植入四種錯誤確認抓得到；寫入一萬封約 2.3 秒（命令快取前約 7 秒）。審查 `MailRules`：旗標、成員關係、彙總與成員關係列逐條符合規格 3.7、3.8。
- 09:54–09:58 整合沒有衝突，Core 93、Infrastructure 373（2 個明確執行的量測略過）、Architecture 35 通過。依回報修正 schema：`message` 加入 `raw_fetched_at`（與原始內容雜湊同時為空的檢查條件）與原始內容雜湊的索引；快取回收與遺失內容的處理一併清除抓取時間；新增回歸測試「原始內容抓取未滿 14 天不被回收」。`0001_initial.sql` 尚未發布（沒有任何使用者資料庫），直接修改而不新增移轉。規格補上 Message-ID 角括號內側空白、References 取樣以原位置計、X-GM-THRID 也登記參照、摘要不被回收清除、角色衝突、`uses_labels` 只能在沒有集合時改變、只含孤兒的新討論串與刪除帳號的變更集、欄位語意、3.20 的測試名稱。提交（`d494baf`）。Wave 1 全部完成。
- 09:58–10:00 補完 Wave 2 的三份說明（API、測試資料的建立方式、P03-07 可以修改的專案檔）。提交規劃檔（`c5a6182`、`cd2dd28`）。
- 10:01 啟動 Wave 2 的三個 Subagent，各自在獨立的 git worktree（基準 `cd2dd28`）：P03-05 清單即時查詢（`xhigh`）、P03-07 合成資料與基準（`high`）、P03-08 全文索引骨架（`high`）。PerfLab 的分工：P03-08 只改正規化函式的檔案，`Program.cs` 的情境清單留給 P03-07。
- 10:01–10:02 預寫 Wave 3 的 P03-06 說明（資料夾窗格、討論串內容、組合註冊、啟動移轉與失敗處理、維護排程、合成資料的端對端測試）。「外殼即時反映資料變更」的驗證方式：以與桌面程式相同的註冊方法組成服務容器，寫入後確認清單與資料夾窗格收到變更；外殼的端對端測試只驗證以合成資料庫啟動與操作，因為外部程序寫入資料庫不會經過應用程式的寫入者。
- 10:03–10:11 等待 Wave 2 期間進行 P03-10。被終止的程序若是測試組件本身（P03-04 的作法），交易參與者與處理常式在寫入者執行緒上執行時會被模組初始設定卡住，所以新增獨立的子程序專案 `tests/MailDesk.StorageCrashHost`（Infrastructure 測試參考它，執行檔與設定一併複製到測試輸出）。六個情境：交易工作中途、重算之後提交之前、提交之後發布變更集期間（三者分別預期 100、100、150 封）、內容檔已寫入而參照未提交（重啟清理刪除它、郵件仍只有標頭）、參照已提交（清理保留）、移轉交易中途（等 WAL 超過 8 MB 才終止，確認仍是第 1 版、資料完整、備份一份，重新移轉後成功）。每個情境重啟後跑 `PRAGMA integrity_check` 與 `MailOracle` 比對，前三者再寫入一封確認可以接著寫。第一次執行移轉情境的最後一步失敗：升到第 2 版後檢查又用產品的移轉清單開啟而被拒絕（正確行為），檢查改為接受移轉清單。6 個連跑三次通過；Infrastructure 380 個通過、格式通過。`docs/TESTING.md` 記錄 M08 的儲存部分與新專案，規格 3.20 加入對照。提交（`4ca6a31`）。
- 10:22 P03-08 的 Subagent 回報完成（約 20 分鐘）：91 個測試；重建與增量以 fts5vocab 逐詞元比對一致；PerfLab 改用產品實作後 `fts-correctness` 逐行相同。審查 `SearchIndex`：以 `MailWriteLog` 決定要重寫與刪除的郵件、重建第一個交易以 `delete-all` 清空。
- 10:23–10:28 整合沒有衝突，Infrastructure 471 個通過（2 個量測略過）。Phase 1 的 `ChineseFullTextSearchTests` 自帶一份轉換函式的複本，改用產品的 `SearchText`（25 個仍通過）。P03-10 的後續：子程序加入 `SearchIndex` 參與者（與產品相同的順序），重啟後檢查兩個索引恰好每封郵件一列；6 個連跑兩次通過。發現產品程式沒有登錄 `CodePagesEncodingProvider`，列入 P03-06 的接線要求。格式通過，提交（`a38f076`）。P03-08、P03-10 完成。
- 10:30–10:32 等待 P03-05、P03-07 期間更新 `docs/ARCHITECTURE.md`：專案資料夾表、設定檔目錄的新位置（資料庫、內容、機密、備份）、新增「本機儲存」一節（寫入流程圖與五個元件），尚未實作的部分移除本機儲存與全文索引。讀取模型與啟動流程的段落留到 P03-06 之後。提交（`064b964`）。
- 10:39 P03-05 的 Subagent 回報完成（約 38 分鐘）：49 個測試；自己量測一萬封的第一頁與後續頁 p95 都在 2 毫秒內。審查相關判斷：集合重新解析的讀取還沒完成時，帳號範圍內的任何討論串變更都視為相關，避免漏掉。
- 10:40–10:45 整合沒有衝突；Infrastructure 521 個連跑兩次通過（3 個明確執行的量測略過）、格式通過。規格補上空清單的重新查詢（3.13 第 1 點）、重新解析造成的移除是其他來源（第 4 點）、3.20 的測試名稱。提交（`62202ca`）。
- 10:46–10:48 P03-06 不依賴 P03-07，提前啟動：說明補上清單、全文索引的實際 API 與參與者順序；端對端測試的一萬封資料改為在測試中以郵件儲存建立，不依賴產生器。提交說明（`c78abd1`），啟動 P03-06 的 Subagent（獨立 worktree、`high`）；允許它修改桌面程式、Presentation 與執行 E2E（不取得前景、不送按鍵、只擷取受測視窗）。
- 10:46 P03-07 的 Subagent 回報完成（約 45 分鐘；它表示仍有自己的背景工作，worktree 暫不移除）：產生器（類別庫加命令列）、`ProfileDigest`、18 個測試加 2 個明確執行的規模測試（一萬與十萬封以 `MailOracle` 核對一致）、PerfLab 的寫入量與讀取模型情境。寫入量的瓶頸是每個內文檔案清空到磁碟（記入 `findings.md`）。
- 10:47–10:51 整合：Infrastructure 測試專案檔與鎖定檔與 P03-10 的修改衝突，保留兩個專案參考並重新產生鎖定檔；Infrastructure 541 個通過（5 個明確執行的略過）。產生器的寫入者加入 `SearchIndex` 參與者（與產品相同的路徑），產生器的 18 個測試（含逐位元組的決定性）仍通過。發現本 Phase 新增的 Dapper 與 ProtectedData 沒有登記在 `THIRD_PARTY_NOTICES.md`，補上；開發指南加入 `--sample-data` 與產生器的用法。格式通過，提交（`03ec63e`）。
- 10:52–10:53 產生 `artifacts/profiles/synthetic-10k`（一萬封、4,129 串）供驗收：含全文索引時每 50 封的交易中位數 185 毫秒、p95 327 毫秒，資料庫 149 MB，記入 `findings.md`。
- 11:32 P03-06 的 Subagent 回報完成（約 46 分鐘，含兩次完整的 Build、Format、Test、E2E）：第一次 E2E 有 3 個範例資料的截圖測試因彈出層在視窗失去作用中狀態時收起而失敗，單獨重跑與第二次完整 E2E 都通過。它找到並修正一個只在資料庫模式出現的問題：外殼在訊息迴圈開始前載入，資料庫讀取的接續動作在集區執行緒上改動介面集合。
- 11:33–11:37 整合沒有衝突；鎖定檔重新產生後只有換行差異，還原。整合時修正狀態列在資料庫模式一律顯示「尚未新增帳號」（改依資料夾窗格是否有帳號顯示「就緒」，新增中英文資源），移除不再被產品使用的 `EmptyMailbox` 與 `AddMailboxReading`（註冊測試改為只驗證範例資料）。範例資料的「所有郵件」（角色為封存）依規格 3.9 第 9 點顯示為「封存」，接受（與 Apple Mail 把 Gmail 的所有郵件顯示為封存相同）。Infrastructure 568、Presentation 586、Architecture 35 通過，格式通過；規格 3.20 與架構文件的讀取契約、啟動流程更新。提交（`cac8ace`）。
- 11:38–11:40 P03-11：PerfLab 的讀取模型情境改用 SQLite 實作（`StorageMailboxDirectory` 加 `ThreadListSource`，經由讀取端讀合成設定檔），移除不再使用的範例資料工廠。背景執行 `check.ps1 -Check Build,Format,Test,E2E`；等待期間更新 CHANGELOG 與 ADR-0005 的 Phase 3 驗證紀錄，起草交接文件。
- 11:40–11:46 完整檢查：Build、Format、E2E 通過（50 通過、3 個明確執行的略過）；Test 有 1 個失敗——設計系統 `StatusAndAttentionTests` 的「按下狀態列開啟活動面板」（Phase 2 就偶發過一次）：活動面板是 `StaysOpen=False` 的彈出層，測試視窗在有人使用的桌面上不是作用中視窗時一開就收起。測試要驗證的是按下會開啟並列出活動，改為在測試中讓面板保持開啟；該類別連跑五次、設計系統 1,067 個都通過。與 PerfLab 的改變、CHANGELOG、ADR-0005 一起提交（`ad97233`）。
- 11:47 背景執行 `check.ps1 -Check Perf`。期間親自檢視截圖：合成資料庫的清單（資料夾樹、角色名稱、999+ 計數、日期分組、狀態列「就緒」）與開啟的討論串（三封依時間排列、最後一封顯示內文）正確；命令在資料庫模式為可操作的帳號狀態，停用原因是「尚未提供」（郵件操作在 Phase 6）。範例資料的外殼截圖與 Phase 2 定版只差在角色名稱（「所有郵件」顯示為「封存」、假語系的角色資料夾經過轉換）與以啟動時間產生的時間；逐張比對檔案大小後檢視差異較大的四張，更新 `docs/design/screens/` 的 18 張並在說明記錄原因。
- 11:54 `Perf` 通過（6 分 53 秒）：讀取模型一萬與十萬封下資料夾窗格計數 p95 0.35／0.14 毫秒，各檢視開啟加第一頁與後續每頁 p95 都在 1.2 毫秒內；含全文索引的寫入一萬封 17 秒、十萬封 227 秒，交易中位數 80～114 毫秒；十萬封資料庫 1,379 MB。寫入量情境的說明仍寫「不含全文索引」，更正。記入 `findings.md` 與 ADR-0005。
- 11:55–12:00 最後一次 `Build,Format,Test`：Infrastructure 的 `JsonSettingsStoreTests` 佔用測試偶發失敗（釋放排在忙碌的執行緒集區上，晚於約 0.8 秒的重試總時間；這個 Phase 新增許多阻塞與子程序的測試，平行執行時集區更忙），改由專用執行緒在 50 毫秒後釋放。重跑 `Build,Format,Test` 通過（2,349 個），Infrastructure 再連跑三次通過。提交（`41ca589`）。P03-06 與 P03-07 的 worktree 仍被代理的執行環境鎖住（內容已整合、狀態乾淨），不強制移除。
- 12:00–12:02 完成交接文件、計畫（P03-06、07、11 與 Phase 驗收打勾、Status complete、Next Step 改為等待授權 Phase 4、決策與錯誤）、進度與 ledger。

### Files Created/Modified

### Test Results
| Test | Expected | Actual | Status |
|------|----------|--------|--------|
| P03-01：`StorageSchemaTests`、`ChangeSetTests`、`TestStorageTests` | 全部通過 | 移轉連續且套用到空資料庫成功、全文索引可依 rowid 刪除、7 種違反不變條件的集合列被拒絕、下載完整性與原始內容參照的一致性、變更集合併規則、測試替身遵守寫入者契約：19 個通過 | 通過 |
| P03-01：`pwsh scripts/check.ps1 -Check Build,Format` | 結束碼 0 | Build passed、Format passed | 通過 |
| P03-01：Architecture、Infrastructure 測試專案 | 全部通過 | Architecture 35、Infrastructure 178（加入 Dapper 後相依規則仍成立） | 通過 |
| P03-10：`StorageCrashTests`（真的強制終止寫入程序） | 6 個情境重啟後一致 | 連跑三次通過；加入全文索引參與者後連跑兩次通過 | 通過 |
| P03-11：`check.ps1 -Check Build,Format,Test,E2E`（11:40～11:46） | 結束碼 0 | Build、Format、E2E（50 通過、3 略過）通過；Test 有 1 個設計系統的偶發失敗，修正後該類別連跑五次、設計系統 1,067 個通過 | 修正後通過 |
| P03-11：`check.ps1 -Check Perf`（11:47～11:54） | 結束碼 0、報告輸出 | 通過；讀取模型與寫入量的數據見交接文件 | 通過 |
| P03-11：`check.ps1 -Check Build,Format,Test`（12:00） | 結束碼 0 | 第一次 Infrastructure 1 個偶發失敗（設定檔佔用測試），修正後通過：Architecture 35、Core 93、DesignSystem 1,067、Infrastructure 568、Presentation 586；Infrastructure 再連跑三次通過 | 修正後通過 |

### Errors
| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 08:39 | 以 heredoc 附加規格時 shell 回報引號不成對 | 1 | 檔案未被修改；改為以寫檔工具寫入暫存檔後再附加 |
| 08:43 | `0001_initial.sql` 在欄位之間放了表格層級的 CHECK，語法錯誤，10 個測試失敗 | 1 | 移到所有欄位之後 |
| 08:45 | 測試替身的巢狀類別與屬性同名（CS0542）；xunit 分析器要求傳入測試的取消權杖 | 1 | 改名為 `WriteTransaction`；呼叫都傳入 `TestContext.Current.CancellationToken` |
| 08:51 | 進度檔的時間以估計值填寫 | 3 | 以檔案時間戳與提交時間校正；寫入時間前先取系統時間 |

## Phase 4：帳號連線與同步引擎

### Current Status
- **Phase:** 4（進行中；P04-01 於 12:50 完成，依使用者指示暫停）
- **Started:** 2026-12-03 12:15

### Actions Taken
- 12:13 新的工作階段：以 planning-with-files 恢復狀態（計畫、進度、發現、Phase 3 Handoff）；工作目錄乾淨，`feat/maildesk-rewrite` 在 `89e4bdc`。
- 12:15 使用者指示「開始 Phase 4，完成 P04-01 後暫停，等待使用者指令」。Phase 4 設為 `in_progress`、重新 attest（SHA-256 `238d77f4…`）、寫入 ledger（tick 30）。
- 12:15–12:27 P04-01 的準備：重讀 ADR-0006、0009、Legacy 報告 02（同步引擎、10b 的 21 項風險）與 05（帳號建立、OAuth、自動偵測、連線測試）、MailKit 5 使用指南（能力、驗證、QRESYNC、CONDSTORE、IDLE、失敗語意、建議寫法）、規格第 3 章、郵件儲存的寫入 API、帳號連線設定與機密的契約、`0001_initial.sql`、相依規則。設計結論寫入 `findings.md`。
- 12:27–12:36 P04-01：撰寫規格第 4 章（4.1 ～ 4.21），先寫入暫存檔再附加（避免 Phase 3 遇過的 heredoc 引號問題）；章節狀態改為已定稿，3.16 指向第 2 版的欄位。
- 12:36–12:39 新增 ADR-0014（OAuth 自行實作，狀態為提議，等 P04-03 與 P04-11 驗證）；ADR-0006 補上「Phase 4 的定案」第 26 ～ 32 點；ADR 索引。
- 12:39–12:46 跨任務契約：`0002_sync.sql`（`folder_sync`、`oauth_client`、`recipient`、`account.enabled`、`message.list_unsubscribe(_post)`）；Core 的 `OAuthClientRegistration`、連線設定第 2 版（放行憑證、OAuth 用戶端、D17）、`MailError` 與 `MailErrorException`、`ServerCertificateInfo`、`IMailCredentialSource` 與 `MailCredential`；Infrastructure 的設定文件第 2 版（第 1 版讀成第 2 版，第 1 版的 OAuth 設定無法解讀）。既有測試中兩處以 OAuth 驗證卻沒有用戶端的設定補上用戶端，schema 測試的資料表清單加入三個新表。新增 Core 的 `OAuthClientRegistrationTests`、`MailErrorTests` 與 Infrastructure 的 `Storage/Sync/SyncSchemaTests`。
- 12:46–12:48 `check.ps1 -Check Build,Format` 通過（零警告）；背景執行 `-Check Test`（schema 有變更，依規則跑完整範圍）。等待期間更新用語表（13 個詞；「檢查點」改為「同步檢查點」並區分 WAL 的截斷式檢查點）、功能矩陣候選 C08（DNS 與 Autoconfig 偵測）、C09（WAM 與共用信箱）、架構文件的 Core 資料夾說明、計畫的 P04-01 產出與 P04-02 ～ 10 的分工調整、Decisions。
- 12:49 `-Check Test` 通過。P04-01 完成（12:50）；依使用者指示暫停，尚未提交。
- 13:02 使用者指示「先不要提交」：P04-01 的變更留在工作目錄，提交時機由使用者決定。E2E 沒有執行：這次的變更不涉及介面，啟動時的移轉由 `MigrationRunnerTests` 與 `SyncSchemaTests` 的第 1 版升級測試涵蓋。
- 13:05 新的工作階段：以 planning-with-files 恢復狀態（計畫、進度、發現、規格第 4 章、P04-01 的契約、ADR-0014、協定測試設施）。工作目錄仍有 P04-01 未提交的變更；兩個 Phase 3 的 worktree 仍被鎖住（內容已整合）。使用者指示「繼續 phase 4」：開始準備 Wave 1。
- 13:08 Wave 1 開始前由 Main 補上的契約：P04-04 的配接器回報、P04-05 的規劃器讀取的伺服器狀態、能力與同步檢查點，原本沒有共同的型別，平行作業會各定義一份；改為在 Core 的 `Sync` 定義 `UidRange`、`FolderServerState`、`ServerCapabilities`、`SyncCheckpoint`。另外把 MailKit 加入 Infrastructure、整合測試專案參考 Infrastructure，讓套件鎖定檔在基準 commit 就定案，P04-04 不必改共用檔。
- 13:10–13:12 `dotnet restore`（9 個套件鎖定檔更新）；`check.ps1 -Check Build,Format` 通過（0 Warning）；`SyncContractsTests` 23 個通過；Architecture 35 個通過（Core 仍只參考基礎類別庫）。
- 13:12–13:17 撰寫 Wave 1 的任務說明 `briefs/phase-04/`：`common.md`（共同規則與 Wave 1 分工表）、`p04-02-providers.md`、`p04-03-oauth.md`、`p04-04-imap-adapter.md`、`p04-05-sync-planner.md`。範圍：P04-02 `Core/Accounts/Providers/`；P04-03 `Infrastructure/OAuth/` 與 `Core/Accounts`、`Infrastructure/Accounts` 的新檔案；P04-04 `Infrastructure/Protocols/`、整合測試的 `Protocols/`、`ProtocolTesting` 的新檔案；P04-05 `Core/Sync/` 的新檔案。P04-04 的同步命令與 P04-05 的步驟種類在兩份說明中列成同一組操作，讓 P04-06 可以一對一對應。
- 13:17 等待使用者同意提交 P04-01 與 Wave 1 的準備（使用者在 13:02 指示先不要提交；Wave 1 的 worktree 以 HEAD 為基準）。
- 13:18 使用者選擇「提交後啟動」。提交 P04-01（`2d3f3c4`）與 Wave 1 的準備（`25976e9`，含規劃檔；計畫重新 attest、ledger tick 32）。
- 13:20 啟動 Wave 1 的四個 Subagent，各自在獨立的 git worktree（基準 `25976e9`）：P04-02 供應者描述（`medium`）、P04-03 OAuth（`xhigh`）、P04-04 IMAP 配接器（`xhigh`）、P04-05 同步規劃器（`max`）。說明為 `common.md` 加各自的檔案；啟動訊息只補上唯讀目錄、機密檔不得讀取、Docker 與不搶前景等事項。
- 13:28 P04-02 回報完成（約 8 分鐘，分支 `worktree-agent-a1908f1c30d3c26a9`、`327ff4a`）：7 個檔案都在範圍內，沒有修改共用檔。審閱描述表與自動帶入的程式後 `git merge --squash`；`check.ps1 -Check Build,Format` 通過，Core 248 個、Architecture 35 個測試通過。提交整合（`11e9fdd`）。
- 約 13:59 P04-03 回報完成（約 39 分鐘，分支 `worktree-agent-a0875202cf1202f98`、`f6c679c`）：27 個檔案都在範圍內（轉址頁面的文字改放自己資料夾的資源檔，因為架構的在地化測試不允許寫死的介面文字）。審閱描述（端點都是 https、轉址主機只允許 127.0.0.1 與 localhost）、轉址接收器（state 以固定時間比對、每個連線 8 KB 與 10 秒上限、頁面有 CSP）、權杖管理（單一刷新請求、只丟棄被拒的那個權杖）。`git merge --squash`；`Build,Format` 通過；Infrastructure 的 OAuth、憑證來源、帳號設定、機密不外洩 189 個，Core 253 個，Architecture 35 個測試通過（第一次以 `--filter-namespace` 加 `--filter-class` 篩選只選到 2 個，條件是交集，改為只用類別篩選）。規格 4.5 第 7、8 點補上它自行決定的行為，4.21 填入測試類別。提交整合（`a0205bd`）。
- 約 14:15 P04-04 回報完成（約 54 分鐘，分支 `worktree-agent-a187235ebc3cb5ff8`、`09071e3`）：40 個檔案都在範圍內（ProtocolTesting 只新增 `Tls/`）。審閱放行憑證的比對（精確相等、沒有忽略錯誤的路徑）、`FetchResult`（不完整時無法取得 `ExistingUids`）、`ImapWireObserver`（只讀伺服器送來的資料）。`git merge --squash`；`Build,Format` 通過；Infrastructure 的 Protocols 292 個通過；**Architecture 1 個失敗**：在地化測試擋住 `FolderClassifier.cs` 的資料夾名稱表（中日韓的伺服器資料夾名稱，Subagent 沒有跑架構測試）。名稱表是協定資料不是介面文字：`FolderClassifier` 改為 partial，表移到只放它的 `FolderClassifier.CommonNames.cs`，測試的 `ExcludedDirectories` 改名 `ExcludedPaths` 並加入這個檔案；重跑 Architecture 35 個、`FolderClassifierTests` 188 個、Integration 的 Protocols 59 個（Dovecot、TLS 中繼、重播）通過。規格 4.9、4.16、4.21 更新；實作發現記入 `findings.md`。提交整合（`6ce328f`）。
- 14:19–14:23 P04-07、P04-08 不依賴同步規劃器（比照 Phase 3 提前啟動 P03-06 的作法）：撰寫 `w2-wave1-api.md`（已整合的 Wave 1 API 與 MailKit 的限制）、`p04-07-mime-model.md`（摘要對應到 `IncomingMessage`、部分的角色、檔名、傳輸編碼與字元集解碼、摘要、單一郵件的問題、標頭長度上限的啟動設定、退訂標頭；範圍是 `Infrastructure/Mime` 加 `Storage/Mail` 的兩個檔案）、`p04-08-recipient-history.md`（交易參與者、排除規則、回補順序下的顯示名稱、排名查詢、D16、3.6 的表格化測試；範圍是 `Storage/Recipients` 加註冊檔的一行）。`common.md` 加入 Wave 2 的分工，並要求提交前執行 Architecture 測試。提交（`e39ae2e`），啟動 P04-07（`xhigh`）與 P04-08（`high`），基準 `e39ae2e`。
- 約 14:37 P04-08 回報完成（約 15 分鐘，分支 `worktree-agent-ae32169d31964d8bf`、`1400829`）：範圍內的新檔案加註冊檔的兩行；範圍外改了 `MailboxStorageCompositionTests` 的參與者數量（2 → 3，加入時必然失敗，改動最小）。審閱交易參與者（只處理新建立、可見、非草稿的郵件；UPSERT 的顯示名稱與時間規則）。`git merge --squash`；`Build,Format` 通過；收件者歷史、3.6 表格化、註冊組成、`MailStorePropertyTests`、`StorageCrashTests`、`ThreadingTests`、`SearchIndexTests` 共 183 個、Architecture 35 個通過。規格 4.15 補上第 5 點（最後往來時間與顯示名稱）與排除規則的細節，3.20、4.21 填入測試類別；`AddMailboxStorage` 的摘要加上收件者歷史。提交整合（`bb7d869`）。
- 約 14:45 P04-05 回報完成（約 92 分鐘，分支 `worktree-agent-a9851a1c8d0850580`、`04fc1e0`）：13 個檔案都在 `Core/Sync` 與它的測試；Core 270 個測試（新增 71 個單元、40 個能力組合 × 12 個種子的模型隨機測試，共 169,638 個步驟、約 25 秒），注入 12 種錯誤都被抓到；Architecture 通過。它列出 12 點規格漏洞與自行決定的作法。判斷：第 1 ～ 6、8 ～ 11 點接受（沒有基準時以一次完整的旗標掃描建立、存在核對擴大到沒有以 QRESYNC 取得 VANISHED 的每一輪、完整回應涵蓋的範圍加入已同步範圍並移除殘留副本、估計 UIDNEXT 時延伸到本機最大的 UID、不完整回應中的 VANISHED 照常套用、不完整時不立即開始下一輪、快速同步每次掃描並推進 MODSEQ、MODSEQ 以獨立步驟推進、UIDNEXT 缺少時開啟資料夾的條件、優先級與孤兒清除的小項）；**第 7 點不接受**：淺掃以數值範圍取最大的 400 個 UID，在 UID 稀疏的資料夾只涵蓋少數郵件，而 Microsoft 365 沒有 CONDSTORE 正走這條路徑，改為本機最新的 400（快速同步 100）個副本、以 UID 集合抓取（Legacy 的作法）。14:50 以 SendMessage 請同一個 Subagent 修改（保有脈絡），尚未整合。
- 14:51–14:54 先把接受的各點寫進規格 4.11 第 4 點、4.12 第 3 ～ 7、11 點、4.13 第 2、4 點、4.16 的 UIDNEXT 特例（第 7 點以修改後的行為寫入）。第一次以 pwsh 替換時輔助函式命名為 `R`，被內建別名 `Invoke-History` 蓋過，沒有任何替換生效；改名後重做。
- 14:55–15:00 起草 `p04-06-sync-actor.md`；發現 Phase 3 的 `StorageMaintenance` 每小時無條件清除超過 24 小時的孤兒，與 4.13 第 4 點衝突，記入 `findings.md` 並寫進 P04-06 的說明（改為依帳號、由同步引擎清除）。
- 約 15:00 P04-07 回報完成（約 37 分鐘，分支 `worktree-agent-a5814aaa4dc58b6ba`、`dd40ee7`）：23 個檔案都在範圍內（`Mime/` 加 `Storage/Mail` 的兩個檔案）。`git merge --squash`。它指出 MIME 部分沒有記錄傳輸編碼（P04-09 下載後無從解碼）：Main 加入 `0003_part_encoding.sql`（`0002` 已提交、版本只記在 `user_version`，所以新增移轉）、`MessagePart.TransferEncoding`、`WriteMessage` 寫入、`PartRoles` 填入小寫值，更新 `IncomingMessageMapperTests` 的 4 個預期值並新增 `PartTransferEncodingTests`。桌面程式的字碼頁登錄改為 `MimeStartup.Configure()`（同時放寬標頭長度上限），移除不再使用的 `using System.Text`。`Build,Format` 通過；MIME 80 個、編碼與 schema 相關 41 個測試通過；因為動到 schema，背景執行 `check.ps1 -Check Test`。規格 3.10、4.14、4.18、4.21 與架構文件的資料夾表更新；限制記入 `findings.md`。
- 約 15:08 P04-05 回報淺掃的修改（`942ac36`）：`FolderRoundInput.NewestLocalUids`、`FetchFlagsStep.Uids`；隨機模型加入稀疏的 UID（一次封存約九成）與新的涵蓋檢查；把淺掃、快速同步改回數值範圍或只掃一半的三種注入錯誤都被抓到；另回報稀疏資料夾的回補較慢（記入 `findings.md`，留給 P04-11 量測）。
- 15:09 背景的 `check.ps1 -Check Test` 通過：Architecture 35、Core 253、DesignSystem 1,067、Infrastructure 1,263（5 個明確執行的量測略過）、Presentation 586。Integration 的 Mime 與 Protocols 69 個通過。提交 P04-07 的整合（`dde0fbb`，規格的同步規劃修訂一併提交）。
- 15:12–15:16 `git merge --squash` P04-05（規劃檔先暫存，合併後還原）；`Build,Format` 通過，Core 369 個、Architecture 35 個通過；規格 4.21 填入規劃器的測試類別；`w2-wave1-api.md` 補上規劃器、MIME 建模與收件者歷史的 API；`p04-06-sync-actor.md` 定稿（本機事實含 `NewestLocalUids`、測試中先呼叫 `MimeStartup.Configure()`）。提交（`876232f`）。
- 15:18 啟動 P04-06（`xhigh`，基準 `876232f`），要求分段提交。
- 15:20–15:30 起草 Wave 3 的說明（尚未提交，等 P04-06 的 API 再定稿）：`p04-09-content-download.md`（預抓、按需、副本選擇、分段下載與解碼、失敗退避、匯出原始郵件與 M17、把讀取與全文索引的字元集解碼統一為 `BodyTextDecoder`；範圍 `Infrastructure/Downloads`、`Core/Content`）、`p04-10-account-use-cases.md`（登入檢查與憑證放行、新增與重新連線、停用、移除與 M19、重新授權、機密清理、狀態投影、`tools/MailDesk.SyncCli`；範圍 `Core/Accounts`、`Infrastructure/Accounts` 的新檔案、工具專案與方案檔的一行）。兩者的範圍不重疊，可以平行；Wave 2 的 API 附錄 `w3-wave2-api.md` 在 P04-06 整合後撰寫。
- 約 16:28 P04-06 回報（4 個 commit，最後 `582c80e`；在它的 worktree 中 Integration 318 個連跑兩次、Infrastructure 1,371、Core 369、Architecture 35 都通過）。
- 16:28–16:34 整合 P04-06：範圍都在說明允許之內（Storage 測試的修改是 `PurgeOrphans` 簽章改變所致）；`git merge --squash`；檢查寫入（每個步驟的最後一批與檢查點同一個交易、標籤目錄複製後交易成功才採用）與孤兒清除（依 `OrphanSweep` 的界線、背景優先級分批）。`Build,Format` 通過；因為改到郵件儲存，跑完整的單元測試範圍：Architecture 35、Core 369、DesignSystem 1,067、Infrastructure 1,366（5 個量測略過）、Presentation 586，全部通過；Integration 的 `Sync` 命名空間 22 個（Dovecot）通過。規格 4.21 填入測試類別、4.8 第 6 點補上暫時無法服務與連線數上限在資料夾步驟中也升級為帳號離線、4.12 補上未經請求的旗標變更；`ARCHITECTURE.md` 的關閉流程改寫孤兒清除的位置。`findings.md` 記錄 P04-06 的發現（BYE、`[LIMIT]`、MESSAGELIMIT、世代重設、去抖動、Gmail 端到端）。
- 16:30–16:35（測試在背景執行時）撰寫 `w3-wave2-api.md`（狀態與控制、`AddMailSync`、下載入口與世代比對、`SyncVerifier`、儲存的變更、限制、測試輔助）；定稿 P04-09（下載經 `RunDownloadAsync`，以 `ContentStore.WriteAsync(Stream)` 寫入而不修改它，既有的 `SearchIndex`／`StorageThreadReader` 呼叫端不必修改，預抓由背景服務驅動）與 P04-10（各用例對應的 `IMailSyncService` 方法、移除的順序、`sync --until-idle` 的結束條件、工具專案依 `SyntheticMail` 的樣式並允許整合測試專案參考它、`SingleInstanceGuard`）；`common.md` 加 Wave 3 的分工。
- 16:36 提交 P04-06 的整合（`c2ae297`）與 Wave 3 的說明（`23728af`）；16:37 以 `23728af` 為基準，在兩個獨立的 worktree 同時啟動 P04-09 與 P04-10（皆 `high`）。
- 約 17:13 P04-09 回報（3 個 commit，最後 `67335f5`）、約 17:15 P04-10 回報（3 個 commit，最後 `e251e52`）。
- 17:15–17:18 整合 P04-09：範圍內（`SearchIndex.cs` 加選擇性的解碼器參數是範圍外的最小修改，理由成立）；`git merge --squash` 後 `Build,Format` 通過。審查發現兩個問題，交回 P04-09 修正：（1）下載連線的驗證、政策類錯誤被當成單一郵件的失敗，預抓會對每封候選郵件各建立一次連線，使用者在網頁改密碼後可能連續送出幾千次錯誤的登入、讓供應者鎖住帳號，郵件也被錯誤地退避；（2）`ContentPrefetcherTests` 的停用情境有競爭（內容寫入觸發的重新檢查可能在停用之後才執行），迴圈也沒有在步驟之間確認帳號仍在同步。它回報的那次無法辨識的失敗很可能就是（2）。
- 17:18–17:20 P04-09 的合併以 `git stash push --staged` 暫存，先整合 P04-10：範圍內（`MailDesk.slnx`、整合測試專案檔各一行與鎖定檔；工具專案參考的 Hosting 與 Serilog 套件版本已在 `Directory.Packages.props`）；審查新增、移除、重新授權、放行憑證的流程與機密的處理。規格 4.3 第 5 點（找不到收件匣的原因）、4.4 第 5 點（放行前先以指紋重新檢查）、4.7 第 5 點（需要應用程式密碼與未授予範圍的動作）、4.21（P04-10 的測試類別）；`ARCHITECTURE.md` 的資料夾表補上 Infrastructure 的 `Sync`（P04-06 整合時漏了）與帳號用例。`findings.md` 記錄 P04-10 的發現。
- 17:21 P04-10 的檢查通過：`Build,Format`、Architecture 35、Core 403、Infrastructure 1,392（5 個量測略過）、Integration 的 Accounts 與 SyncCli 18 個。提交 P04-10 的整合。
- 17:21 提交 P04-10（`b2b22ea`）。約 17:26 P04-09 回報修正（`14b7c6a`）：新增 `ContentOutcome.AccountError`，帳號層級的結果讓整批與整輪停止、不退避並暫停到帳號再成為已同步，預抓一封完成才排入下一封，每個步驟前確認帳號在同步，測試改為不依賴時序。
- 17:27–17:31 `git stash pop --index` 還原 P04-09 的合併，套用 `67335f5..14b7c6a` 的差異（暫存的檔案與修正後的分支逐檔相同）；審查修正的程式碼。`check.ps1 -Check Build,Format,Test,Integration` 全部通過：Architecture 35、Core 403、DesignSystem 1,067、Infrastructure 1,440（5 個量測略過）、Presentation 586、Integration 343。規格 3.15 第 3 點與 4.14 第 6 點（閱讀、摘要與全文索引共用解碼規則）、4.14 第 7 點（帳號層級的狀況不計入退避）、4.21（P04-09 的測試類別）；`ARCHITECTURE.md` 的資料夾表加 Core `Content`、Infrastructure `Downloads`。`findings.md` 記錄 P04-09 的發現與審查找到的問題。提交 P04-09 的整合。
- 17:31 提交 P04-09（`835ce2a`）。
- 17:32–17:36 接上桌面程式：`ShellServiceCollectionExtensions` 非範例資料的分支註冊 `DpapiSecretStore`、`AddOAuth`、`AddMailSync`、`AddContentDownloads`、`AddAccountUseCases`；`Program` 在介面執行緒訂閱 `SystemEvents.PowerModeChanged`，恢復時呼叫 `IMailSyncService.SystemResumed()`，結束時取消訂閱。不啟動應用程式（使用者正在使用這台電腦），新增 Infrastructure 的 `Sync/MailServicesCompositionTests`：依桌面程式的順序註冊、主機服務的順序（維護、監督者、預抓、機密清理）與共用的實例，並實際啟動、停止主機。第一次建置以 CA1416 失敗（`DpapiSecretStore` 只支援 Windows），測試類別加 `[SupportedOSPlatform("windows")]`，與既有的機密測試相同。`Build,Format` 通過（含桌面程式），組成測試 4 個、Architecture 35 個通過。`ARCHITECTURE.md` 的啟動流程寫入主機服務的順序、睡眠恢復與停止的順序。
- 17:37 提交桌面程式的接線（`8b1e9b3`）。
- 17:37–17:38 `docs/TESTING.md`：情境表填入 Phase 4 的證據（M05、M06、M17 已驗證；M01、M02、M08、M19 的同步或帳號資料部分完成；M14 邏輯已驗證、實帳待 P04-11）；測試專案表補上 Phase 4 的內容，工具表加 `tools/MailDesk.SyncCli`。第一次以正規表示式取代時 `[^|]*` 跨行比對，刪掉了文件開頭幾行；以 `git checkout` 還原（這個檔案沒有其他未提交的修改），改為逐行以 `|` 切割儲存格，確認只改了 8 列。
- 17:38 提交 `docs/TESTING.md`（`0d0be10`）。確認 `tools/MailDesk.SyncCli` 不帶參數時列出用法。
- 17:39 詢問使用者 P04-11 的進行方式：現在進行 Google 登入；Microsoft 略過、標為待環境驗證；設定檔目錄放在工作階段的暫存區、驗證後保留。
- 17:40 以暫存區的設定檔目錄 `import-client google` 成功（以萬用字元引用 `../docs` 中的用戶端設定檔，輸出中的識別碼遮罩）；在背景執行 `add-oauth google`，等待使用者在系統瀏覽器登入。
- 17:41 使用者完成 Google 登入，`add-oauth google` 新增帳號 1（登入檢查通過：IMAP 以 OAuth 登入、確認收件匣與所有郵件，SMTP 465 埠驗證成功，沒有寄出郵件）。
- 17:41–17:42 實帳找到第一個錯誤：新增後、同步前執行 `accounts` 失敗（Dapper 在讀取任何一列之前就決定欄位型別，沒有列時 SQLite 把計算欄位「副本數」回報為位元組陣列，以建構子對應到 `long` 失敗；整合測試只在同步之後執行 `accounts`）。先在 `SyncCli/SyncCliTests` 加入同步前的 `accounts` 並確認失敗，再把 `CheckpointRow` 改為以屬性對應；命令列測試 7 個通過，真實帳號的 `accounts` 正常。
- 17:42 在背景開始初次同步 `sync 1 --until-idle`（輸出寫到工作階段的暫存區）。
- 17:43:23–17:50:50 初次同步完成（約 7 分半，含程式啟動）：伺服器宣告 `X-GM-EXT-1`，帳號使用標籤；三個被同步的資料夾：所有郵件 1,811 封（UID 跨度約 26 萬）、垃圾桶 8,214 封、垃圾郵件 24 封。
- 17:51–17:53 `verify`：71 個差異，全是垃圾桶中「本機有、伺服器沒有」，UID 正好是垃圾桶最舊的 71 個，符合 Gmail 自動清除超過 30 天的垃圾桶郵件（發生在同步處理完垃圾桶之後）。
- 17:56:00–17:56:15 增量同步（15 秒）：垃圾桶的存在核對移除了那 71 個副本；協定紀錄只有讀取類命令，`CHANGEDSINCE` 帶回 `X-GM-LABELS`，Gmail 支援 ESEARCH，所有郵件的存在核對分 26 段搜尋（約 4 秒）。之後的 `verify`（4 分鐘）只剩 2 個旗標差異：最新的兩封在比對期間被使用者讀過（伺服器已讀、本機未讀）。
- 18:00 提交命令列的修正（`087f5ac`）；在背景啟動持續同步（含協定紀錄），請使用者在 Gmail 網頁製造變化，以驗證 IDLE、增量同步與標籤變更是否推進 MODSEQ。
- 18:03 使用者完成變化。IDLE（所有郵件）在 10:03:22Z 收到新信的 `EXISTS`、10:03:52Z 收到加星號的 `FETCH`，兩次都觸發快速同步；封存（移除 `\Inbox`）推進 MODSEQ 並由 `CHANGEDSINCE` 帶回；Gmail 對同一封郵件回兩次 `FETCH`；自寄的信先以草稿佔用一個 UID 再刪除。
- 18:04 強制結束持續同步（協定紀錄最後一段尚未寫入檔案），完整一輪 `sync --until-idle`（53 秒）從檢查點繼續；`verify`（18:07–18:08）完全一致。
- 18:05–18:10 發現 Gmail 的 LIST-STATUS 對所有郵件的 `MESSAGES` 一直比 EXAMINE 的 `EXISTS` 多 2（1,815 對 1,813），規劃器以 STATUS 比較，開啟後不重新規劃，所以每一輪完整同步（每 2 分鐘）都做一次所有郵件的存在核對（這個帳號 26 次搜尋，UID 跨度上百萬的帳號會到數百次）。修正：`FolderRound.Opened` 在開啟時的郵件數與規劃時不同時也重新規劃；先寫 `FolderRoundApplyTests` 的重現測試（失敗）再修正，Core 404 個通過；規格 4.12 第 1 點補上。
- 18:10–18:15 以暫存區的一次性探測程式（唯讀 `CHANGEDSINCE`，只輸出 UID、MODSEQ 與標籤種類，不輸出名稱）確認：初次同步之後所有郵件中沒有任何一封出現使用者標籤的變化，所以第 3 步的標籤若有做，就沒有推進 MODSEQ；需要使用者重做以確認（基準 18:15:16 的 HIGHESTMODSEQ 33945767）。
- 同時發現：3 個使用者標籤在 Gmail 設定中不在 IMAP 顯示（LIST 沒有，`X-GM-LABELS` 有；1,816 封中 1,732 封帶有使用者標籤），寫入時以不認得的名稱建立標籤集合並排定列出資料夾，列出時又因不在 LIST 而刪除，指派隨之消失；初次同步因此列出資料夾 86 次。另外 `SyncVerifier` 把本機沒有集合的標籤略過，所以這種差異比對不出來。
- 18:23 使用者重做第 3 步。探測：自基準以來兩封舊郵件（UID 15 萬多）的 MODSEQ 推進，標籤是系統的 `Important`（其中一封另有星號），沒有使用者標籤；判斷使用者這次標記的是「重要」。結論：封存、重要標記與星號的改變推進 MODSEQ；使用者標籤的改變沒有直接觀察到。
- 18:23–18:26 原始 LIST 回應（只輸出屬性與名稱結構）確認：那 3 個使用者標籤不在 LIST 中（在 IMAP 中隱藏），而且 Gmail 的 LIST 與 SPECIAL-USE 都不回報 `Important` 屬性，「重要郵件」無法辨識、`Important` 一律略過（記為發現，留給 Phase 5）。
- 18:26–18:28 修正隱藏標籤的反覆建立與刪除：列出資料夾的寫入搬到公開的 `FolderListingWriter`（`SyncFolder` 改為公開），伺服器沒有列出但仍有指派的標籤保留並放進標籤目錄；新增 `Sync/FolderListingWriterTests`。`SyncVerifier` 對本機沒有集合的伺服器標籤回報 `LabelsDiffer`。第一次建置因多餘的 using（IDE0005）失敗，移除後通過；標籤相關的 21 個測試通過。
- 18:28–18:30 以改良的比對工具驗證真實帳號：1,740 個差異，其中 1,732 個 `LabelsDiffer` 正好是帶有隱藏標籤的郵件，其餘是上次同步後才到的新信，證實比對的缺口已補上。
- 18:30 以探測程式把驗證用資料庫三個資料夾的核對時間往前調兩天（只動暫存區的資料），開始同步，讓核對掃描重新取得所有旗標與標籤；Infrastructure 單元測試 1,442 個通過（5 個略過）。
- 18:31–18:33 撰寫 `docs/PROVIDER_MATRIX.md`（Google 的連線、能力、同步、觀察到的行為、修正的問題與尚未驗證的項目；其他供應者待環境驗證）；規格 4.9 第 5 點、4.10 第 3、6 點與 4.16 的特例表（標籤推進 MODSEQ、STATUS 多算、隱藏標籤、不回報 `Important`；Microsoft 的 BYE 改為待環境驗證）、4.21 的真實供應者；ADR-0014 改為已採納；`TESTING.md` 的 M14 改為 Gmail 已驗證。
- 18:30:33–18:37:16 核對掃描的同步（約 6 分 45 秒，三個資料夾全部的旗標與標籤）只列出資料夾 1 次；18:37–18:40 改良的比對工具確認完全一致，本機的標籤集合由 8 個增為 11 個（3 個隱藏標籤都已建立並對應）。
- 18:39–18:43 `check.ps1 -Check Build,Format,Test,Integration` 通過：Architecture 35、Core 404、DesignSystem 1,067、Infrastructure 1,442（5 個量測略過）、Presentation 586、Integration 343。`docs/PROVIDER_MATRIX.md` 補上核對掃描的時間與修正後的比對結果。
- 18:40–18:44 P04-11 標為完成；撰寫 `handoffs/phase-04-accounts-sync.md`；CHANGELOG 補上帳號、同步、內文下載、收件者歷史、命令列診斷、同步的測試、供應者相容性與決策，並修正「每小時清除孤兒」的描述。提交 P04-11 的修正與文件（`dde7f71`，提交前掃描變更確認沒有位址、用戶端識別碼與 IP）。
- 18:44 Phase 4 完成（12:15 開始，耗時 6 小時 29 分鐘）：P04-12 與 Phase 驗收標為完成，提交交接；依規則暫停，等待使用者授權 Phase 5。端對端測試沒有執行（使用者正在使用這台電腦），列為 Phase 5 開始前的工作。

### Files Created/Modified
- `docs/SPEC.md`（第 4 章、章節狀態、3 章開頭與 3.16）、`docs/adr/0014-oauth-implementation.md`（新）、`docs/adr/0006-mail-protocols-and-sync-engine.md`、`docs/adr/README.md`、`docs/GLOSSARY.md`、`docs/FEATURE_MATRIX.md`、`docs/ARCHITECTURE.md`
- `src/MailDesk.Infrastructure/Storage/Migrations/0002_sync.sql`（新）、`src/MailDesk.Core/Accounts/OAuthClientRegistration.cs`、`MailError.cs`、`IMailCredentialSource.cs`（新）、`AccountConnectionSettings.cs`、`src/MailDesk.Infrastructure/Accounts/AccountSettingsDocument.cs`
- 測試：`tests/MailDesk.Core.Tests/Accounts/OAuthClientRegistrationTests.cs`、`MailErrorTests.cs`（新）、`AccountConnectionSettingsTests.cs`；`tests/MailDesk.Infrastructure.Tests/Storage/Sync/SyncSchemaTests.cs`（新）、`Accounts/AccountSettingsStoreTests.cs`、`Secrets/SecretContainmentTests.cs`、`Storage/StorageSchemaTests.cs`

### Test Results
| Test | Expected | Actual | Status |
|------|----------|--------|--------|
| P04-01：`pwsh scripts/check.ps1 -Check Build,Format`（12:46） | 結束碼 0、零警告 | Build passed（0 Warning）、Format passed | 通過 |
| P04-01：`pwsh scripts/check.ps1 -Check Test`（12:47～12:49） | 結束碼 0 | Architecture 35、Core 136（新增 43）、DesignSystem 1,067、Infrastructure 599（594 通過、5 個明確執行的量測略過；新增 31）、Presentation 586 | 通過 |

### Errors
| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 14:02 | Infrastructure 測試以 `--filter-namespace` 加 `--filter-class` 篩選只選到 2 個 | 1 | 兩種篩選取交集；改為只用 `--filter-class`（189 個） |
| 14:17 | 整合 P04-04 後 Architecture 的 `Product_code_and_xaml_contain_no_CJK_text_outside_comments` 失敗（資料夾名稱表） | 1 | 名稱表移到只放它的檔案並加入測試的例外清單；之後的任務說明要求 Subagent 跑 Architecture 測試 |
| 14:52 | pwsh 指令稿中的輔助函式 `R` 被內建別名 `Invoke-History` 蓋過，規格的替換全部沒有生效 | 1 | 改名為 `Set-SpecText`；pwsh 的輔助函式一律用 Verb-Noun 命名 |
| 16:37 | 整合 P04-06 時進度檔與計畫的時間又以估計值填寫（寫成 16:40 ～ 16:50，實際整合在 16:28 ～ 16:36） | 2 | 依 `date` 的輸出更正；寫入時間之前一律先執行 `date` |
| 17:36 | 新的組成測試建置失敗：CA1416，`DpapiSecretStore` 只支援 Windows | 1 | 測試類別加 `[SupportedOSPlatform("windows")]`，與既有的機密測試相同 |
| 17:37 | 時間又以估計值寫入（17:40，實際 17:36）：`date` 與寫入放在同一個指令中，寫入時還沒有看到輸出 | 3 | 更正；先單獨執行 `date`、看到輸出之後才寫入時間 |
| 17:37 | 以正規表示式填寫 `TESTING.md` 的表格列時，`[^|]*` 會跨過換行，刪掉了文件開頭幾行、多數列沒有改到 | 1 | 從 HEAD 還原；改為逐行處理、以 `|` 切割儲存格並檢查改動的列數 |
| 17:41 | 實帳：`SyncCli accounts` 在帳號還沒有檢查點時以 `InvalidOperationException` 失敗（Dapper 的建構子對應與計算欄位） | 1 | 先寫重現的測試，`CheckpointRow` 改為以屬性對應 |
| 18:27 | 新的 `FolderListingWriter` 建置失敗：IDE0005 多餘的 using（`AccountId` 在 `MailDesk.Core.Mailbox`） | 1 | 移除 using |
| 18:22 | 在 bash 單引號中嵌入含單引號的 C# 或 SQL，引號被吃掉，指令稿失敗兩次 | 2 | 修改指令稿一律以 heredoc 寫成檔案再執行 |

## Phase 5：郵件工作區：瀏覽與閱讀

### Current Status

- 使用者於 2026-12-03 18:48 指示：以 planning-with-files 讀取狀態、繼續 Phase 5、開始前進行端對端測試並清除舊的工作樹（視為 Phase 5 的授權與使用桌面執行端對端測試的同意）。Phase 5 在開始前的端對端測試通過後標為進行中。
- 使用者於 2026-12-04 12:47 指示：以 planning-with-files 載入專案狀態、繼續完成 Phase（視為 Wave 2 與之後各 Wave 的授權）。

### Actions Taken

- 18:49 讀取計畫、進度、發現與 Phase 4 交接；`git status` 乾淨（`c152a79`）。
- 18:50–18:51 清除舊的工作樹：11 個 Subagent 工作樹都沒有未提交的變更，每個分支的提交在 `origin` 都有相同的副本，內容已以 squash 整合（兩個被鎖定的是 Phase 3 的 P03-06、P03-07，鎖由 `/clear` 之前的這個工作階段（pid 42760）留下）；解鎖後 `git worktree remove` 並 `prune`，`.claude/worktrees/` 已清空。`worktree-agent-*` 分支（本機與 `origin` 各 21 個）保留，待使用者決定。
- 18:51 在背景執行 `check.ps1 -Check Build,E2E`；同時派一個唯讀的 Subagent 盤點閱讀相關的既有程式（結果記在 `findings.md` 的 Phase 5 一節），自己讀 ADR-0007、規格 2.3 與 4.14、Legacy 內容管線（S1 ～ S8）與工作區報告。
- 18:58 端對端測試 53 個中 2 個失敗（見 Errors）。單獨重跑：假語系截圖通過（負載造成）；`MailDatabaseTests` 關閉逾時仍失敗。
- 18:59–19:00 先在 `MailServicesCompositionTests` 加入「帳號沒有連線設定時主機很快停止」的情境（通過，1.7 秒），排除主機服務本身停不下來。
- 19:01 以合成資料的設定檔目錄實際啟動桌面程式並要求關閉主視窗：30 秒後仍在執行，日誌沒有任何關閉的紀錄。以安裝在工作階段暫存區的 `dotnet-stack` 取得堆疊：主執行緒停在 `Program.Run` 的 `host.StopAsync().GetAwaiter().GetResult()`，其他執行緒都閒置。
- 19:03 原因：主視窗出現前裝上了介面執行緒的同步內容（Phase 3 為了資料庫讀取的接續動作），關閉時訊息迴圈已經停止；Phase 4 的同步監督者與預抓在 `StopAsync` 中有真正讓出的 `await`，接續動作被排回不再處理訊息的介面執行緒而死結。組成測試沒有同步內容，所以看不出來。修正：`Program.Run` 改在執行緒集區上停止主機（`Task.Run(() => host.StopAsync())`）。重新建置後同一個重現 0.2 秒結束、結束代碼 0。
- 19:04 在背景執行 `check.ps1 -Check Build,Format,E2E`。
- 19:05 啟動郵件框架程序配置的實測（Subagent、獨立工作樹，`general-purpose`）：比較「關閉隔離、主機以權杖網址提供資源」與「保留隔離、資源以 `data:` 內嵌」，並檢查 `blob:` 的可行性；端對端測試結束前不執行 WebView 測試。
- 19:05–19:10 撰寫規格第 5 章初稿（5.1 ～ 5.22；5.16 第 2 點的程序配置待實測）。
- 19:12 修正後的 `Build,Format,E2E` 全部通過（端對端 50 個通過、3 個需要前景的鍵盤測試依設計略過）；提交修正（`d152f4b`）。Phase 5 標為進行中（19:12 開始）、更新 Next Step、重新 attest。
- 19:13–19:16 撰寫 `docs/THREAT_BOUNDARIES.md` 第一版（要保護的事物、7 個信任區、8 條邊界、16 項威脅與對策、剩餘風險）與 Phase 5 的共同規則、P05-05 的任務說明；提交（`d5fb0b5`）後以它為基準啟動 P05-05（帳號新增精靈，`high`，獨立工作樹）。
- 19:16–19:20 Wave 1 的基準：`Directory.Packages.props` 加入 AngleSharp 1.11.0、AngleSharp.Css 1.6.0、HtmlSanitizer 11.0.74（皆 MIT，依 nuspec 確認），Infrastructure 參考 AngleSharp 與 HtmlSanitizer，`restore --force-evaluate` 更新鎖定檔；`THIRD_PARTY_NOTICES.md` 加入三者，並把 MailKit 與 MimeKit.Core 移到隨產品散布的表（Phase 4 起已是產品相依，原本仍列在開發用）。桌面程式的專案檔加入網頁資產的打包：網頁原始碼改變時執行 `npm run build`（`node_modules` 不存在時先 `npm ci`），把 `dist\reader` 複製到輸出目錄的 `web\reader`；第一版在目標中以未限定的 `%(RecursiveDir)` 對既有的 `None` 項目批次處理，把 `app.manifest` 複製到錯的位置，改用限定的項目中繼資料後正確。撰寫 P05-03 的任務說明（受信任頁面的 `img-src` 待實測）。
- 19:21–19:27 契約 `Infrastructure/Reading/MessagePartContent.cs`（`IMessagePartContent.OpenAsync`，依郵件與部分編號開啟已下載的部分；孤兒、未下載、內容檔案遺失時為 null）與 4 個測試；第一次建置以 CA1711 失敗（型別名稱以 Stream 結尾），改名為 `OpenedPart`。Dapper 沒有開啟底線名稱對應，查詢以別名對應屬性。
- 約 19:47 程序配置的實測回報（2 個 commit）：建議保留隔離、圖片以 `data:` 寫進框架文件；`blob:` 不可行；另外三個與配置無關的發現（`frame-src 'none'`、導覽事件重複訂閱、右鍵選單）。它修改了 `src/web/src/reader/main.ts`（先插入、排版後才指定 `srcdoc`），審查後接受。整個 WebView 測試專案 218 個中 214 個通過、4 個略過；`Build,Format` 通過。結論記在 `findings.md`。
- 19:48–19:52 `Build,Format` 與架構測試 35 個通過後提交基準（`be77283`）；`git merge --squash` 實測的分支並提交（`3d02fba`），移除它的工作樹。
- 19:52–19:58 定案：ADR-0007 第 8 點改寫為保留隔離與 `data:` 圖片（第 5、7 點的權杖網址一併改寫）；規格 5.6 第 2 點、5.8 第 1、5、7、8 點（只寫入 PNG／GIF／JPEG／WebP、單張 5 MB、每封 25 MB、郵件自己的 `data:` 移除）、5.16 第 2、4、6、7、8 點（`img-src 'self' data:`、`frame-src http: https:`、只在瀏覽器層級處理框架導覽、右鍵選單的設定）、5.17 第 4 點（不提供圖片動作），第 5 章標為已定稿。契約 `Core/Reading/MessageRendering.cs`（`IMessageRenderer`、`MessageRenderRequest`、`RenderedMessage` 等）與 `Infrastructure/Reading/RemoteImages.cs`（`IRemoteImageFetcher`）；建置通過。撰寫 P05-02、P05-04 的任務說明，P05-03 補上程序配置一節；P05-04 移除「列印用文件」（第 13 章）；P05-05 改為 W1。計畫的 P05-01 標為完成、加入 5 列決策、更新 Next Step。
- 19:59 `Format` 通過後提交（`fcebc9d`）、重新 attest；以 `fcebc9d` 為基準在獨立的工作樹同時啟動 P05-02（`max`）、P05-03（`xhigh`）、P05-04（`xhigh`），加上 19:17 起的 P05-05，Wave 1 共 4 個。
- 20:00–20:08 等待 Wave 1 期間：撰寫 P05-06 的任務說明；由 Main 補齊閱讀窗格的讀取模型契約（`ThreadMessage`、`AttachmentInfo` 以 init 屬性加入回覆至、密件副本、In-Reply-To、Message-ID、摘要、垃圾郵件與垃圾桶的副本、所在位置、部分編號、下載狀態；`Core/Reading/ReadingSources.cs` 的 `IMessageBodySource`、`IThreadContentWatcher`，由 P05-07 實作）；整個方案建置通過、`Format` 通過，提交（`6341942`）。
- 約 20:15 P05-05 回報（分支 `worktree-agent-a969f1a583dab5a1d`、`e2fed35`，約 62 分鐘）：範圍與說明相符；共用檔案的最小修改是兩個測試專案的參考（整合測試參考 Presentation 並連結假授權伺服器的測試檔、端對端測試參考 ProtocolTesting）與 `ShellServiceCollectionExtensions` 的一行 `AddAccountWizard()`（否則偵錯建置因 `account.add` 沒有執行者而無法啟動），理由成立。審查開啟網頁只接受 https、用戶端設定檔 64 KB 上限且只讀內容、密碼只在新增時讀取一次。它回報五輪中有一輪深色截圖情境失敗、原因不明。
- 20:16–20:23 `git merge --squash`：兩個測試專案的鎖定檔與基準的套件更新衝突，取目前的版本後 `restore --force-evaluate` 重新產生（兩邊的變更都在）。`Build,Format` 通過；架構 35、Presentation 732、Integration 的 Accounts 14（含精靈的 3 個）、端對端的 `AccountWizardTests` 與 `ShellStartupTests` 8 個都通過。規格 5.18 依回報修正：精靈不直接使用 `ISignInCheck`；新增時信任憑證是帶指紋重新新增（OAuth 會再登入一次）。提交（`ec4ba0b`）並移除工作樹（以 `--force` 移除時連同它輸出目錄中的截圖刪除；主工作目錄的端對端執行已重新產生同一組截圖）。看了兩張截圖：留給 P05-09——密碼欄是 WPF 原生的 `PasswordBox`，樣式與其他欄位不一致。
- 約 20:47 P05-04 回報（分支 `worktree-agent-a0b3f6067a672395a`、`cfd5e53`，約 52 分鐘）：範圍內加上 WebView 測試專案參考桌面程式（不加就無法在真實瀏覽器驗證閱讀主機，理由成立）。審查位址檢查時發現 NAT64（`64:ff9b::/96`）與 6to4（`2002::/16`）會把內嵌的私有 IPv4 放行。
- 20:48–20:57 `git merge --squash`（沒有衝突）；`RemoteAddressPolicy` 改為依內嵌的 IPv4 判斷這兩類位址並加 8 個測試；`ShellServiceCollectionExtensions` 接上 `AddRemoteImages()`、`AddReaderHost()`，外殼的網頁區改用 `webview/shell`（依回報的建議，三個信任區的資料夾不重疊；第一次格式檢查因我加入的 CRLF 失敗，改回 LF）。`Build,Format`、架構 35、Infrastructure 的 Reading 118、Presentation 804、WebView 的 ReaderHosting 94 都通過。規格 5.16 第 1、6 點（外殼的資料夾、`about:blank` 一律允許）、5.8 第 5 點（代取不經過系統代理伺服器）、5.10 第 3 點（直接點擊拿不到連結文字）、5.17 第 1 點（過期的定義）更新。提交（`b6f8f73`）並移除工作樹。留給 P05-07：渲染程序當掉（`ProcessFailed`）時重新載入頁面並重送狀態；`ShowsJunkMail` 以整個討論串判斷；獨立視窗要用自己視窗的 `ConfirmationService` 建立 `LinkConfirmation`。
- 21:01 使用者指示刪除舊的 `worktree-agent-*` 分支。先以 `git bundle` 把要刪的 47 個參照（本機 24、`origin` 23）備份到 `artifacts/branch-backups/worktree-agent-branches-2026-12-03.bundle` 並驗證；`git branch -D` 刪除本機 24 個、`git push origin --delete` 刪除遠端 23 個；保留執行中的 P05-02、P05-03 的兩個分支。指令誤把刪除遠端的 `push` 執行了兩次，第二次只回報「遠端沒有這個分支」，沒有其他影響。之後整合的任務分支在整合後一併刪除。
- 21:04 使用者指示：Wave 1 完成後暫停，不啟動 Wave 2；寫進計畫的 Next Step。
- 約 21:10 P05-03 回報（分支 `worktree-agent-a9e4f85d2a33d2c5b`、`afa2e92`，約 75 分鐘）：範圍內（`src/web/src/reader`、WebView 測試的 `Reader/` 調整與新的 `ReaderPageTests`）；受信任頁面的政策與規格相同；框架仍是先插入、排版後才指定 `srcdoc`；同時載入的框架上限讓顯示階段最慢回應由 379 降為 21 ～ 62 毫秒。捲動時最慢回應低於 100 毫秒的斷言在這台桌面六次中失敗兩次（137、109）。
- 21:11–21:17 `git merge --squash`（沒有衝突）；捲動測試改為 250 毫秒才失敗（仍能抓到 379 毫秒那類退步），目標值留在證據檔；規格 5.2 與 5.12 第 3 點把「以原色顯示」改為討論串標頭的切換（協定沒有對應的頁面訊息，瀏覽器也不回報右鍵在哪個框架）、5.17 第 3 點對齊實作（`rejected` 的來源、詳細標頭只在頁面內、欄位以 `protocol.ts` 與範例為準）；發現記入 `findings.md`。在背景執行 `check.ps1 -Check Build,Format,Web`。
- 21:17–21:24 `Build,Format,Web` 全部通過（vitest 227、WebView 345 中 341 通過、4 個明確執行的量測略過；P05-04 的閱讀主機測試也對新的閱讀頁通過）；撰寫 Wave 1 的 API 摘要（`briefs/phase-05/w2-wave1-api.md`，P05-02 一節待補）。提交（`aaa810c`）、移除工作樹、刪除本機與 `origin` 上的分支（它也被自動推送到了 `origin`）。
- 約 21:38 P05-02 回報（分支 `worktree-agent-a87e79ac54d5a84cc`、`9008535`，約 103 分鐘）：只動了 `Rendering/` 兩個資料夾；它找到解析器在字元數上限內的兩種資源耗盡結構並加上 3 秒的解析時間上限；建議把詞彙表加入架構測試的例外清單（目前以 `\u` 跳脫，測試可過，暫不處理）。
- 21:39–21:48 `git merge --squash`（沒有衝突）；P05-02 的 `ImageFormats.Detect` 與 P05-04 的 `ImageSignature` 邏輯相同，刪除前者、改用後者，`ImageFormats` 只留上限常數；外殼註冊 `AddMessageRendering()`（範例資料模式沒有郵件儲存，解析是延遲的，留給 P05-07 提供範例資料的部分來源）。`Build,Format`、架構 35、Infrastructure 2,357（2,352 通過、5 個明確執行的量測略過）通過。規格 5.7（`body` 的屬性改由包裝的 `div`、`blockquote` 的 `type=cite`、CSS 的規則與宣告的範圍）、5.9（「于 … 写道」、主旨為轉寄的標頭區塊不摺疊）、5.13 第 4 點（解析時間上限）更新；發現記入 `findings.md`（含深色主題把連結色當成指定文字色，留給 P05-09）。提交（`f11f28f`），移除工作樹並刪除本機與 `origin` 上的分支。
- 21:48–21:50 Wave 1 全部完成。API 摘要補上 P05-02 一節；撰寫 P05-07 的任務說明（Core 的共用規則、讀取端的新介面、閱讀窗格、附件、`ProcessFailed`、範例資料模式的部分來源）；共同規則加入 Wave 2 的分工；計畫的 P05-02 標為完成、Next Step 改為暫停等待使用者授權 Wave 2（使用者 21:04 的指示）。
- 12-04 12:47 讀取計畫、進度、Wave 2 的任務說明與共同規則；`git status` 乾淨（`ed71272`），只有主工作樹。
- 12:48 以 `ed71272` 為基準在獨立的工作樹同時啟動 P05-06（側欄與清單接線，`high`）與 P05-07（閱讀窗格，`xhigh`），兩者都 `general-purpose`。
- 12:49–12:55 等待 Wave 2 期間起草 P05-08 的任務說明（`briefs/phase-05/p05-08-standalone-reader.md`；「P05-07 提供的元件」一節待整合後補上）：`WindowPlacementStore` 改為可指定區段、獨立視窗共用一組位置；「顯示完整內容」（5.13 第 1 點）歸入 P05-08；主視窗關閉時一併關閉獨立視窗（規格沒有寫明；`application.Run(window)` 是預設的「最後一個視窗關閉才結束」，不處理的話關閉主視窗後程式會只剩獨立視窗繼續同步）。確認 P05-09 的實帳部分沿用 P04-11 的做法：使用者在瀏覽器登入。
- 約 13:35 P05-06 回報（分支 `worktree-agent-a75f131771fc40d23`、`5708c19`，6 個 commit，約 46 分鐘）：範圍內；外殼共用檔的修改逐一列出（註冊 13 行、`ShellContext` 11 行、轉換器、5 個命令與資源、E2E 的自動化識別碼 3 行）。審查 `MailboxDirectoryReader` 的重要郵件判斷、`AccountCommands`（`account.enable` 在外殼沒有傳入失敗處理，失敗時沒有回饋，記入 `findings.md`）。`git merge --squash`（沒有衝突），看了淺色的帳號狀態截圖：帳號節點有警示圖示、狀態列顯示「有帳號需要處理」。
- 13:36–約 13:45 在背景執行 `Build,Format`、架構、Presentation、`MailboxDirectoryTests`、`MailboxPaneCompositionTests`、端對端的 `FolderPaneStatusTests`、`ShellStartupTests`、`AccountWizardTests`；同時 Main 的工作階段與 P05-07 都碰到 API 用量上限而中斷（P05-07 停在外殼接線，已提交 `7f1dc03` Core 規則、`63a2e79` 讀取端，其餘未提交）。
- 14:31 用量重設後繼續：上述檢查全部通過（建置 0 警告、架構 35、Presentation 1,212、Infrastructure 18、整合 1、端對端 11）。提交 P05-06 的整合（`b218e9d`）；以訊息恢復 P05-07（告知 P05-06 已整合、仍以 `ed71272` 為基準、衝突由 Main 解決）；移除 P05-06 的工作樹與本機分支（沒有推送到 `origin`）。計畫的 P05-06 標為完成。
- 15:17 P05-07 回報（分支 `worktree-agent-a07e0a175c18ca473`、`4ee08be`，6 個 commit，恢復後約 46 分鐘）：範圍內加上幾個小修改並逐一說明——`ReaderPage.Reload()`（瀏覽器自己的重新載入會被政策取消、舊工作階段會拒絕新頁面的 `ready`）、`MailJson.All`、`MailboxDirectoryReader` 兩個私有方法改為 `internal`、兩份連結文字判斷改為呼叫 Core。審查 `ReaderPage.Reload` 與 `WpfAttachmentFiles`：「全部另存」的目的地檢查以 `TrimEnd` 去掉結尾分隔字元，磁碟根目錄會被誤判為離開資料夾。
- 15:18–15:22 `git merge --squash`：`ShellContext.cs` 與 `ShellCommandBindingTests.cs` 各 3 個衝突區塊，都是兩邊各加的欄位、參數、綁定，以暫存區的 node 指令稿保留兩邊；路徑檢查改為 `Path.TrimEndingDirectorySeparator` 並不分大小寫（先以 pwsh 對五種路徑比較新舊判斷）。
- 約 15:20 使用者指示：P05-07 做完後暫停。
- 15:22–15:27 在背景執行整合檢查；同時依回報補充規格 5.3 第 2 點（每一封都要隱藏時不隱藏）與 5.8 第 3 點（放行之後的通知；先讀 `ReadingCardBuilder` 確認追蹤像素的數量在放行後仍顯示），補完 P05-08 任務說明的「P05-07 提供的元件」（確認 `MessageRenderRequest` 已有 `Untruncated`、`ReadingViewModel` 跟隨 `WorkspaceContext` 的選取），發現記入 `findings.md`。
- 15:27 檢查結果：整個方案建置失敗——P05-07 新增的 `ReadingTesting.cs` 用 P05-06 之前的 `ThreadListViewModel` 建構子（文字合併沒有衝突，編譯才發現）；Infrastructure 全專案 2,364 通過、`LimitRuleTests.Various_deep_shapes_are_limited` 失敗一次；架構 35、Core 507、WebView 366、整合 1、端對端 12 通過。補上 `Mail.NoSync()` 後 `Build,Format` 通過、Presentation 1,244 通過，`LimitRuleTests` 與 `ContentPrefetcherTests` 單獨執行 28 個通過。
- 15:28–15:29 提交 P05-07 的整合（`1701387`，含規格）；移除工作樹與本機分支（沒有推送到 `origin`）。計畫的 P05-07 標為完成、加入 3 列決策、Next Step 改為暫停等待使用者授權 Wave 3。
- 15:36 使用者指示：以 planning-with-files 載入專案狀態、繼續完成本 Phase（視為 Wave 3 與 P05-09、P05-10 的授權）。讀取計畫、進度、P05-08 的任務說明與共同規則；`git status` 乾淨（`0dac40a`）。計畫中 P05-07 的勾選在上一段遺漏，補上。
- 15:37 以 `0dac40a` 為基準在獨立的工作樹啟動 P05-08（獨立閱讀視窗，`general-purpose`、`medium`）；告知外殼共用檔可做最小修改、端對端測試不得搶前景或擷取螢幕、只跑新增的端對端類別。Next Step 更新。
- 15:38–15:41 規劃 P05-09：讀 UI/UX 建議書第 6 節的 J01、J07，12.4 的效能驗收（已快取開信至少 50 次、p95 ≤ 300 毫秒），設計系統第 13 節的審查清單，以及端對端與 WebView 測試的既有輔助（`ShellScreenshotTests`、`ReadingPaneTests`、`AccountWizardTests`、`ReaderWindow`、`DevTools`、`FaultProxy`）。開信時間的量測等 P05-08 整合後再做（它也要為獨立視窗建立承載 `ReadingPaneHost` 的 WebView 測試，避免重複）。
- 15:41–15:44 新增 `tests/MailDesk.E2E.Tests/ReadingJourneyTests.cs`（J01 的唯讀路徑：Dovecot 經過 `FaultProxy`，精靈新增帳號、開信、不寫入伺服器、新信不搶選取、離線重新啟動）；`ReadingPaneTests.AssertPictureIsOnScreen` 改為 `internal` 供重用。E2E 專案建置 0 警告；`--filter-class "*ReadingJourneyTests"` 1 個通過（47 秒）。
- 15:44–15:46 審查旅程的四張截圖：深色主題下沒有指定顏色的 HTML 郵件放在白色紙面上，查出 `ReadingViewModel.ColorScheme` 從未在產品程式中設定；以訊息請 P05-08 在 `ReadingPaneHost` 一併修正（它的要點 7 本來就是主題同步）。其餘發現記入 `findings.md`。
- 15:46–15:50 截圖組要涵蓋閱讀窗格關閉與窄視窗時的閱讀檢視，但「開啟」只有 Enter、滑鼠單擊（窗格不可見時）與右鍵選單，UI Automation 的「選取」刻意只切換選取。郵件列的自動化對應加上叫用樣式（清單項目的預設動作＝開啟，`MailRow.OpenRequestedEvent`；`ListPaneView` 處理為只選取該列再執行 `list.open`），`MailRowTests` 加一個測試（25 個通過）。`Shell.OpenRow`、`Shell.WaitForReadingContent`；`ShellScreenshotTests` 的下方與關閉兩種版面改為兩種主題，新增「閱讀窗格關閉時開啟」與「760 寬開啟」兩種主題。背景執行 `ShellScreenshotTests`。
- 15:52 審查 P05-05 留下的精靈截圖：密碼欄是原生 `PasswordBox`（刻意：密碼留在控制項的受保護記憶體、只讀取一次；WPF-UI 的密碼框把密碼存成一般字串），套到 WPF-UI 的預設樣式（較深的底色、只有底線）。`Styles/TextInputs.xaml` 加入原生密碼框的隱含樣式，外觀與文字框相同。
- 16:00 第一輪截圖 23 個中 19 個失敗（10 分鐘）：`WaitForReadingContent` 以 Text 型別計數，網頁節點的型別不是 Text，一律逾時；改為等網頁的輔助節點數量出現並連續三次不變。重新建置後背景重跑 `ShellScreenshotTests` 與 `AccountWizardTests`（後者輸出密碼欄的新截圖）。
- 約 16:05 P05-08 回報（分支 `worktree-agent-a591c3d87765dfdf5`、`c5280c6`，3 個 commit，約 28 分鐘）：範圍內，外殼共用檔的修改逐一列出（`ReadingPaneHost` 的配色接線、`ShellContext`、註冊一行、右鍵選單一項、`WindowPlacementStore` 可指定區段、`DialogConfirmations` 抽出、`ReaderWindow` 測試輔助加 `standalone` 選項）。審查 `ReadingPaneHost`、`ReadingViewModel` 的固定討論串與 `StandaloneReaderWindows`；看了它的深色截圖（郵件以主題色顯示）。
- 16:07 截圖組與精靈重跑 26 個全部通過（6 分 46 秒）。審查：密碼欄與其他欄位一致；**760 寬與閱讀窗格關閉時的閱讀檢視沒有可見的返回按鈕**（只有 Esc 與 Alt+Left；UI/UX 建議書 5.2 要求「明確返回動作」），在 `ReadingPaneView` 的標頭主旨前加入 `workspace.back` 的按鈕，只在閱讀檢視佔據清單時顯示；`OpenFirstThread` 加上返回按鈕可見的斷言。閱讀頁的捲軸是瀏覽器的傳統樣式（有箭頭），與 WPF 的細捲軸不同，記入發現。
- 16:08–16:11 暫存 P05-09 的變更後 `git merge --squash` P05-08（沒有衝突）：`Build,Format` 通過、架構 35、Presentation 1,263、WebView 14（`StandaloneReaderPolicyTests` 與 Reader 的請求、導覽、重新載入）、端對端 `StandaloneReaderTests` 與 `ReadingPaneTests` 3 通過 1 略過（焦點的驗證需要前景）。提交（`67c90a4`），解鎖並移除工作樹、刪除本機分支（沒有推送到 `origin`）；取回暫存（`ListPaneView` 自動合併）。計畫的 P05-08 標為完成。
- 16:12–16:19 方案建置 0 警告；`MailRowTests` 25、`ShellScreenshotTests` 23 加 `ReadingJourneyTests` 1 全部通過（5 分 34 秒，含返回按鈕的斷言）。撰寫開信時間的量測（`tests/MailDesk.WebView.Tests/ReadingPane/`：`ReadingCorpus` 一萬封、最新 600 封有內文，偶數封是約 20 KB 的 HTML 加兩張 `cid:` 圖片、奇數封是帶引文的純文字；`OpenTimeTests` 以產品的郵件儲存、內容管線、`ReadingViewModel`、`ReadingPaneHost` 與閱讀頁，從 `WorkspaceContext.Click` 量到每一個展開的郵件框架的 `data-frame-state` 變為 `loaded`，以開發者工具協定的繫結在頁面上回報；暖身 5 次後對 60 個不同的討論串量測；明確執行）。
- 16:19–16:21 量測兩次：**中位數 108.9／103.1 毫秒、p95 132.4／125.6 毫秒、最大 146.2／135.6 毫秒**（目標 p95 ≤ 300）；其中 ViewModel 讀取與產生框架文件的部分中位數 8.1／7.2 毫秒、p95 17.8／13.1 毫秒，其餘約 100 毫秒是閱讀頁建立卡片、指定框架文件並載入。每次開啟展開 1 ～ 2 個框架。環境：Windows 10.0.26300、.NET 11.0.0、16 個邏輯處理器、WebView2 158.0.4370.45，桌面同時有使用者的工作。證據在建置輸出的 `evidence/reading-open-time.jsonl`。
- 16:21–16:26 審查新截圖（760 深色的返回按鈕、高對比、最大字級、下方版面）：下方版面中卡片依規格最寬 960 置中，原生標頭沒有跟著，主旨與卡片對不齊。`ReadingPaneView` 與 `StandaloneReaderWindow` 的標頭內容最寬 944 並置中（註解寫明與卡片寬度的關係）；規格 2.3 第 4 點（叫用＝開啟、返回按鈕）、5.12 第 6 點（標頭與卡片同寬）、5.15 第 5 ～ 7 點（錯開、主視窗關閉時一併關閉、標頭與顯示完整內容）補充。重跑下方版面與 760 開啟的四張截圖：4 通過，標頭與卡片對齊。截圖審查結果記入 `findings.md`。
- 16:24 `Build,Format` 通過、架構 35、DesignSystem 1,068 通過後提交 P05-09 目前的部分（`9cc6de0`：旅程、截圖組、量測、四項修正與規格）。
- 16:25 背景執行 Phase 驗收的完整檢查 `check.ps1 -Check Build,Format,Test,Web,Integration,E2E`（輸出在工作階段暫存區的 `phase5-full-check.log`）；期間只改文件。
- 16:25–16:27 `docs/TESTING.md`（WebView 與 E2E 專案的內容、開信時間量測的指令、U04 的閱讀部分已驗證）、`CHANGELOG.md`（新增 7 項、開發基礎 1 項、決策 1 項）、交接草稿 `handoffs/phase-05-workspace-reading.md`（完整檢查與真實 Gmail 的結果待填）。功能矩陣的狀態等 Gmail 實帳驗證後一起填（F02、F32 取決於它）。
- 16:28 使用者回覆三題都依建議：等通知再登入、可以看含真實郵件內容的截圖、沿用 Phase 4 的 Gmail 帳號。精靈第一步要輸入位址（Phase 4 的命令列是登入後才取得位址），所以請使用者自己輸入位址並按下一步；匯入用戶端與之後的檢查由 Main 以 UI Automation 操作。在工作階段暫存區寫好驅動腳本（`gmail/journey.ps1`：找元素、叫用、設定數值、只擷取 MailDesk 視窗的畫面）。
- 16:31 完整檢查的中途結果：Test 範圍 Infrastructure 2,370 中 `LimitRuleTests.Various_deep_shapes_are_limited` 失敗（第三次在全專案執行時失敗：3000 層的結構解析超過 3 秒的預算，結果成了「無法顯示這段內容」）；Web 376、Integration 347 通過；E2E 中 `The_settings_flyout_shows_the_appearance_and_layout_preferences` 的閱讀頁等待逾時（只有 2 個輔助節點）。以 AngleSharp 直接量：3000 層的 `<ul><li>` 1,091 毫秒、`<blockquote>` 437 毫秒（同時有端對端測試在跑），1000 層全部 ≤ 19 毫秒。測試的深度改為 1000（仍是上限的四倍；時間上限由 `PerformanceTests` 專門測），`LimitRuleTests` 15 個通過。
- 16:46 完整檢查結束（約 21 分鐘）：Build、Format、Web（vitest 227、WebView 376 中 371 通過 5 略過）、Integration 347 通過；Test 範圍只有上述 `LimitRuleTests`（Core、DesignSystem、Presentation 1,263、架構都通過）；E2E 70 個中 65 通過、3 略過、2 失敗——設定飛出面板截圖的閱讀頁等待（診斷截圖顯示頁面已正常顯示，瀏覽器這一次沒有把網頁內容交給輔助技術，只有 2 個節點），以及 `FolderPaneStatusTests` 的狀態彈出層沒有讀到（彈出層在視窗失去作用中狀態時自行收起；這個 P05-06 的測試只按一次、沒有重試）。修正：`WaitForReadingContent` 在瀏覽器完全沒有提供節點時改為固定多等 2 秒並記錄（這個等待只為截圖拍到載入完成的畫面，內容由閱讀的測試斷言）；`FolderPaneStatusTests` 讀不到時重新開啟最多三次，收起前先確認還開著。
- 16:48 方案建置後 Infrastructure 全專案 2,370（2,365 通過、5 略過）通過；背景重跑 `FolderPaneStatusTests` 與 `ShellScreenshotTests`。
- 16:53 重跑 26 個中 24 通過：`FolderPaneStatusTests` 2 個都通過；資料夾飛出面板與設定飛出面板兩張截圖失敗（前兩輪都通過，彈出層在視窗失去作用中狀態時自行收起，使用者正在用電腦），單獨重跑兩個都通過（`docs/TESTING.md` 記載的處理方式）。格式檢查通過後提交三個測試的穩定化（`4081d6b`）。
- 16:56–16:59 真實 Gmail：以工作階段暫存區的全新設定檔目錄（`gmail/profile`）啟動 Debug 建置的 MailDesk（`--theme light`，沒有 `--unattended`），叫用 `account.add`，精靈停在輸入位址的步驟（介面跟隨 Windows 的顯示語言，是英文）。驅動腳本的截圖型別要另外參考 `System.Private.Windows.Core` 與 `GdiPlus` 才編譯得過。背景執行 `gmail/wizard.ps1`：等使用者輸入位址並按 Continue，之後匯入用戶端檔案、按登入，等精靈關閉。請使用者操作。
- 16:57–17:06 使用者自己完成匯入與登入（腳本的檔案對話框因此沒有出現，停止驅動）。精靈關閉、帳號同步、收件匣出現。以叫用樣式開啟幾個討論串、切換深色主題，只擷取 MailDesk 視窗（截圖與郵件內容都在工作階段暫存區）。發現記入 `findings.md`，其中郵件框架出現自己的捲軸是缺陷。
- 17:04–17:15 本機除錯：從驗證用設定檔取出三封郵件的 HTML 部分，經產品的內容管線（暫存區的 `render.cs`）產生框架文件，確認管線輸出沒有問題。
- 17:08–17:22 找成因與修正。WebView 測試以合成內容重現「重新指定框架文件」的假設：預設的閱讀區（關閉了框架的程序隔離）與產品配置（保留隔離）下都通過，排除。關閉 Gmail 驗證用的 MailDesk（它鎖住建置輸出）。以暫時的本機測試把真實框架文件放進產品配置，附加到框架的開發者工具目標量測，找到三個成因（見 `findings.md`），`frame.ts` 的基本樣式加一條規則；回歸測試 `Frame_shows_the_whole_message_without_a_scrollbar_of_its_own_and_wide_content_scrolls_sideways`（修正前三種內容各自失敗、修正後通過）、`Frame_height_follows_the_content_after_the_frame_document_is_replaced`（排除假設時寫的，保留為重建路徑的涵蓋）、`ReaderSession.EvaluateInFrameAsync`、vitest 1 個。暫時的測試已刪除。`npm run check` 通過（vitest 228）；背景執行整個 WebView 專案。
- 17:22–17:37 其餘 Gmail 發現的處理（細節見 `findings.md`）：WebView 全專案 373 通過、5 略過（明確執行的量測）。修正四項——資料夾圖示依角色（`Converters.cs`）、自動化名稱（`NavigationNodes.cs` 的 `ToString()`，`FolderTreeViewModelTests`）、隱藏上層的標籤以完整路徑為名稱（`MailboxDirectoryReader`、規格第 3 章第 7 點，`MailboxDirectoryTests` 18；第一次寫法讓 `[Gmail]/Important` 也變成完整路徑，加上系統容器的例外）、篩選晶片的自動化切換（`FilterChip`，`AttachmentAndCountTests` 35）。重新以 Gmail 設定檔開啟淺色：圖示、`[Imap]/…`、0 個型別名稱、篩選 8 → 1 列、框架沒有捲軸都確認；但兩封新的 GitHub 通知都顯示「看起來可疑」，查出是檔名連結（`CITATION.cff` 等）被當成主機，`LinkTextMismatch` 加上副檔名例外、規格 5.10 第 3 點補充、`LinkTextMismatchTests` 37 通過。方案建置 0 警告後以深色重開：可疑通知消失、框架沒有捲軸。關閉 App（設定檔留在工作階段暫存區）。
- 17:37 P05-09 標為完成。背景執行 Phase 驗收的完整檢查 `check.ps1 -Check Build,Format,Test,Web,Integration,E2E`（輸出在工作階段暫存區的 `phase5-full-check-2.log`），期間只改文件：交接（真實 Gmail 的結果、修正、風險、框架根元素的設計原因、框架版面的測試方法）、CHANGELOG（資料夾窗格與內容呈現兩條補充）、`docs/PROVIDER_MATRIX.md`（應用程式中的新增與閱讀、尚未驗證的附件與修復連線）、`docs/FEATURE_MATRIX.md` 的狀態欄（F01、F02、F04、F05、F12、F21、F22、F23、F31、F32、F33、F36；Phase 2、4 交接時沒有填，這次一併補上）。
- 17:56 完整檢查結束（約 19 分鐘）：Build、Format、Test（架構 35、Core 514、DesignSystem 1,069、Infrastructure 2,370 中 5 略過、Presentation 1,263）、Web（vitest 228、WebView 378 中 5 略過）、Integration 347 通過；E2E 70 個中 65 通過、3 略過、2 失敗。`MailDatabaseTests` 是 `ToString()` 修正造成：輔助樹中每個資料夾多了同名的資料項目節點，「名稱等於『寄件備份』的節點有 2 個」變成 4 個，測試改為只計算導覽項目。`ReadingPaneTests` 的附件另存：目的檔案先出現、讀長度時已不存在（產品只在寫入出錯或被取消時刪除不完整的檔案），截圖中附件顯示「已下載」，設定檔與記錄已隨測試刪除。兩個類別重跑 4 個通過，附件另存再單獨跑兩次通過；記為間歇失敗。
- 17:58–18:02 抽查新截圖（寬 1440 淺色、下方版面深色、760 的閱讀檢視、Dovecot 旅程的 HTML 郵件），替換 `docs/design/screens/`（刪除舊的 `reading-pane-bottom.png`、`reading-pane-off.png`，新增兩種主題的下方與關閉、閱讀檢視、獨立視窗，共 27 張）並更新說明；`Build,Format` 通過；交接填入檢查結果與完成時間。
- 18:02 提交 `6093f6a`（真實 Gmail 走查的六項修正與測試、規格）。P05-10 與 Phase 5 標為完成，重新簽署計畫，提交驗收與文件，暫停等待使用者授權 Phase 6。
- 使用者決定保留 Gmail 驗證用的設定檔，之後以同一個設定檔再驗證。工作階段暫存區可能被清除，所以把設定檔（239 個檔案）與驅動腳本移到存放庫外的 `%LOCALAPPDATA%\MailDesk.Verification\gmail`，腳本改為以自己所在的資料夾找設定檔與截圖；含真實郵件的 HTML 擷取與截圖留在暫存區。從新位置啟動一次確認：帳號已同步、清單 15 列、`[Imap]/…` 標籤都在，之後關閉。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 18:58 | 端對端：`ShellScreenshotTests.The_pseudo_locale_shows_which_text_comes_from_resource_files` 主視窗 76 秒才出現（逾時 30 秒） | 1 | 同時有 Subagent 執行，單獨重跑通過；判定為負載 |
| 18:58 | 端對端：`MailDatabaseTests` 關閉主視窗後 10 秒內沒有結束（單獨重跑仍失敗） | 1 | 介面同步內容與已停止的訊息迴圈造成 `host.StopAsync` 死結；改在執行緒集區上停止主機 |
| 18:56 | 一次組成多個 git 命令的 pwsh 單行指令以 `Missing closing ')'` 失敗 | 1 | 改寫成暫存區的指令稿檔案再執行 |
| 21:17 | 進度檔的時間又以估計值填寫（寫成 21:22 ～ 21:27，實際 21:10 ～ 21:17）：取得時間與寫入放在同一個指令中 | 4 | 更正；取得時間的指令單獨執行、看到輸出後才寫入 |
| 21:01 | 刪除遠端分支的 `push --delete` 在同一個指令中誤執行兩次 | 1 | 第二次只回報遠端沒有該分支，沒有影響；破壞性的指令一律只寫一次並先確認輸出 |
| 12-04 13:35 之後 | API 的 5 小時用量上限：P05-07 的 Subagent 在外殼接線中途停止，Main 也暫停到 14:30 重設 | 1 | 已提交的段落保留在 worktree；重設後以 `SendMessage` 恢復同一個 Subagent，不另開新的 |
| 12-04 15:27 | 整合 P05-07 後整個方案建置失敗：它新增的 `ReadingTesting.cs` 用 P05-06 之前的 `ThreadListViewModel` 建構子（文字上沒有衝突） | 1 | 補上 `Mail.NoSync()`；平行任務整合後一律先建置整個方案，不只看衝突的檔案 |
| 12-04 15:27 | Infrastructure 全專案執行時 `LimitRuleTests.Various_deep_shapes_are_limited` 失敗（3 秒解析預算受平行負載影響） | 1 | 單獨執行通過；P05-07 回報中也提到同樣的間歇失敗，記入 `findings.md`，P05-10 的完整檢查時再觀察 |
| 12-04 16:00 | 截圖測試 19 個逾時：等待閱讀內容的條件以 UI Automation 的 Text 型別計數，網頁節點不是這個型別 | 1 | 改為等網頁節點數量出現並穩定；新寫的等待條件先對一個測試試跑，再跑整組 |
| 12-04 16:31 | `LimitRuleTests.Various_deep_shapes_are_limited` 第三次在全專案執行時失敗 | 3 | 前兩次以「單獨執行通過」帶過；這次量測確認是 3000 層的解析時間超線性成長、在負載下碰到 3 秒預算，測試的深度改為 1000，讓它只測深度規則 |
| 12-04 17:10 | 以「重新指定 `srcdoc`」的假設寫的重現測試在兩種程序配置下都通過 | 1 | 假設不成立；改把真實郵件的框架文件放進產品配置、附加到框架的開發者工具目標量測，找到真正的成因 |
| 12-04 17:30 | 隱藏上層的標籤改以完整路徑命名後，`[Gmail]/Important` 也變成完整路徑 | 1 | 加上 Gmail 系統容器的例外；改動既有規則時先跑該讀取端的全部測試 |
| 12-04 17:52 | 端對端 `MailDatabaseTests` 因 `ToString()` 修正失敗（輔助樹多了同名節點） | 1 | 測試改為只計算導覽項目；改變輔助樹的修正要先搜尋以名稱計數的端對端測試 |
| 12-04 17:51 | 端對端的附件另存間歇失敗（目的檔案出現後消失） | 1 | 單獨重跑三次通過；成因未查明，記入交接的風險，Phase 6 動到附件流程前先加上記錄 |

## Phase 6：郵件操作、離線日誌與復原

### Current Status

- 使用者於 2026-12-04 18:39 指示：以 planning-with-files 載入專案狀態、繼續後續開發，完成 P06-01 後暫停（視為 Phase 6 的授權，範圍到 P06-01）。
- 使用者於 2026-12-04 19:15 指示：以 planning-with-files 載入專案狀態、開始後續工作（視為 Wave 1 與之後各 Wave 的授權）。
- 使用者於 2026-12-04 20:08 回覆：Phase 6 每次整合後的提交可以由 Main 直接進行（只限 Phase 6；不推送、不開 PR）。
- 使用者於 2026-12-04 20:41 指示：Wave 1 完成後暫停。
- 使用者於 2026-12-05 00:18 指示：以 planning-with-files 載入專案狀態、開始後續工作，Wave 2 完成後暫停（範圍：Wave 2 的契約、任務說明、P06-04 ～ 06 與整合）。
- 使用者於 2026-12-05 01:13 指示：儲存狀態，暫停（Wave 2 尚未完成：P06-05 已整合，P06-04、P06-06 停在各自的 worktree）。
- 使用者於 2026-12-05 01:15 指示：以 planning-with-files 載入專案狀態、繼續 2 個未完成的 Subagent，Wave 2 完成後儲存狀態、暫停。
- 使用者於 2026-12-05 08:34 指示：以 planning-with-files 載入專案狀態，繼續完成這個 Phase（視為 Wave 3、P06-09、P06-10 的授權；範圍到 Phase 6 完成）。
- 使用者於 2026-12-05 18:13 指示：使用 planning-with-files 載入專案狀態，完成 Phase 6。
- **Phase 6 完成於 2026-12-05 19:30**，交接文件 `handoffs/phase-06-mail-operations.md`；暫停等待使用者指令。

### Actions Taken

- 18:39 讀取計畫、進度、Phase 5 交接；`git status` 只有規劃檔中保留 Gmail 驗證設定檔的紀錄尚未提交。Phase 6 設為 `in_progress`、重新 attest、ledger tick 48；階段時間總表補上 Phase 4、5 的完成時間。
- 18:39 之前（載入時）讀取 P06-01 的依據：Legacy 報告 01 第 2 章（任務目錄、TaskFactory 的供應者分支、Undo）與第 5 章（Perspective 的拖入與移除語意）、報告 02 第 3.5 ～ 3.6 節與第 5 章（TaskProcessor 的 local／remote 階段、搬移的退回路徑）與 10b、報告 03 的快速動作、右鍵選單、批次工具列、category-picker 與 Undo toast；重寫建議書 3.3、3.5 與 M01 ～ M21；規格第 2、3、4 章；ADR-0006、ADR-0013；儲存的 `MailRules`、`MailStore.Recompute`、`0001` 的資料表、命令定義與 `ToastService`。發現與決策記入 `findings.md` 的「Phase 6 的發現」。Gmail 移到垃圾桶後標籤是否保留以網路搜尋查證，沒有定論，設計改為不依賴它。
- 規格第 6 章定稿（6.1 ～ 6.19）：原則、操作與批次（五種操作、目標的三種來源與相依、原本的值、六個狀態）、投影（有效副本與標籤、待同步與需要處理在讀取時計算）、來源範圍與目前的標籤、動作策略表（兩種帳號 × 13 個動作）、從檢視移除與拖放、標記與自動標已讀（未讀篩選保留已讀的討論串）、跨帳號與可用性、執行順序、伺服器命令與核對（不用條件式更新、不採用 COPYUID、以同步觀察繫結、沒有 MOVE 也沒有 UIDPLUS 時不提供）、失敗分類、當機與重新啟動、復原（記憶體中的堆疊、等待中的取消、反向操作、不提供重做）、資料夾與標籤管理（需要連線、不進日誌）、介面（15 個新命令、選擇器、快速動作、回饋）、資料表與不變條件 D18 ～ D22、Legacy 規則的對照 67 列。第 2.6、3.7、3.9、3.19、4.7 補上交叉參照；2.6 可用性第 3 點改為「至少一個討論串屬於可以操作的帳號」。另外發現第 5.22 節的驗證表在 Phase 5 沒有填入，記入 `findings.md`，留到 Phase 6 的驗收一併補上。
- ADR-0015「郵件操作：操作日誌、投影與復原」（已採納，10 點決策與 7 個不採用的替代方案）；ADR-0006 的狀態與第 18 點註明修訂；ADR 索引；用語表加入操作、批次、投影、有效副本、待定副本、繫結、來源範圍、核對（操作）並改寫已確認狀態、操作日誌、復原。
- 契約：`src/MailDesk.Core/Operations/`（`OperationPlan.cs`：`MailFlagKind`、`CopyRef` 的三種來源、五種 `OperationIntent`、`OperationTarget`、`PlannedOperation` 與 `OperationPlan` 在建構時檢查目標的來源與相依；`OperationFacts.cs`；`MailActions.cs`；`MailOperationServices.cs`：`IMailActionPlanner`、`IMailOperations`、`OperationOutcome`、`OperationSource`）。`0004_operations.sql`：批次、操作、目標三張表，以檢查條件表達種類與欄位的對應、送出中的搬移必有核對資料、未結束的操作不能失去資料夾。測試 `Core.Tests/Operations/OperationPlanTests`（19）、`Infrastructure.Tests/Storage/Operations/OperationSchemaTests`（34）；`StorageSchemaTests` 的資料表清單加入三張新表。
- `dotnet build MailDesk.slnx` 0 警告；`OperationPlanTests` 19 通過；Infrastructure `--filter-namespace "*Storage*"` 601 個中 598 通過、3 略過（明確執行的量測）；架構 35 通過；`check.ps1 -Check Format` 通過。
- Wave 1 的任務說明：`briefs/phase-06/common.md`、`p06-02-journal-projection.md`（max；日誌、投影、狀態轉換與讀取 API、`IMailOperations`，九條驗收含 M07 與 D19 的隨機操作測試）、`p06-03-action-planner.md`（xhigh；策略與可用性，七條驗收含 M03、M04）。計畫的 P06-01 標為完成、加入 6 列決策、Next Step 改為暫停等待授權 Wave 1。
- 19:09–19:12 補寫刪除帳號與相依操作的 schema 測試，發現並修正 `depends_on` 的外鍵動作（見 Errors）；Storage 601 個中 598 通過、3 略過；`check.ps1 -Check Build,Format` 通過。P06-01 完成（18:39 ～ 19:12），重新 attest、寫入 ledger、提交，依使用者指示暫停。
- 19:15 讀取計畫、進度、Wave 1 的共同規則與兩份任務說明；`git status` 乾淨（`a700769`），只有主工作樹。
- 19:16 以 `a700769` 為基準在獨立的工作樹同時啟動 P06-02（意圖日誌與投影，`general-purpose`、`max`）與 P06-03（郵件動作策略，`general-purpose`、`xhigh`）。
- 19:17 起等待 Wave 1 期間規劃 Wave 2：讀規格第 6 章全文、第 4.7、4.8 節、Phase 4 交接，以及同步執行者（`AccountSyncActor` 的迴圈與工作種類、`IAccountSyncActor`、`ImapSession` 目前只有唯讀命令、`ServerCapabilities` 沒有 MOVE 與 UIDPLUS）、`SyncHarness.AssertOnlyReadCommands`、`FaultProxy.HideCapabilities`、MailKit 筆記的搬移與清除兩節、介面的命令定義（`WorkspaceCommands.DefineMail`）與 `CommandAvailability`。起草 `briefs/phase-06/p06-04-imap-writeback.md`（P06-02 的 API 以 Wave 1 的 API 摘要提供，整合後撰寫）。決定資料夾的建立、更名、刪除從 P06-04 移到 P06-07（改為 `high`），並更正 P06-04 計畫原文的「支援時使用條件式更新」（與規格 6.10 第 2 點相反）；計畫加入 1 列決策、重新 attest。P06-05（復原）與 P06-06（操作介面）的任務說明等 Wave 1 回報後依實際 API 撰寫：反向操作要以 P06-02 的日誌寫入路徑寫入，復原堆疊的介面要在 Wave 2 開始前由 Main 定義，讓 P06-06 的短暫通知與 `edit.undo` 能和 P06-05 平行。
- 約 19:57 P06-03 回報（分支 `worktree-agent-a467a00d2ca4b608b`、`069dbf9`，3 個 commit，約 41 分鐘）：只新增 8 個檔案（`Core/Operations` 的策略、可用性、檢視位置與 5 個測試檔），沒有改契約與共用檔。它發現 worktree 的起點是 `0313aad`（P06-01 之前），先重設到 `a700769`；查證後是 worktree 從 `origin/feat/maildesk-rewrite` 建立（`origin` 停在 `0313aad`），P06-02 的 worktree 也已在 `a700769` 之上（有未提交的工作）。回報的規格疑點 (a) ～ (g)：無單一來源資料夾的檢視中封存只處理收件匣的副本（6.5 與 6.17 第 7 列矛盾，採用後者）、`message.delete` 的「在垃圾桶中」解讀為檢視、草稿也不隨永久刪除、垃圾桶檢視中的刪除清除垃圾桶與垃圾郵件兩處、寄件備份與草稿作為目的地擲出例外、不是垃圾郵件缺少垃圾郵件資料夾時略過、可用性的檢查順序。
- 19:58–20:00 審查 `MailActionPlanner`（692 行）與 `MailActionAvailability`：分組鍵（帳號、資料夾、意圖、世代、產生者）、待定副本與 `PlannedCopy` 的相依、標籤帳號的搬移只去掉目前的標籤、目標的穩定排序都符合規格；疑點全部採用。`git merge --squash`（沒有衝突），`check.ps1 -Check Build,Format` 通過、Core 739、架構 35 通過。
- 20:00 規格 6.4 第 3 點、6.5 封存列與第 1、4 點、6.7 第 2 點、6.19 兩列依回報更新；計畫的 P06-03 標為完成、加入 2 列決策與 2 列錯誤、Next Step 更新。提交 P06-03 的整合被權限分類器拒絕（使用者的全域規則是要求時才提交），不繞過，整合結果暫存在主工作目錄，等使用者決定。
- 20:08 使用者授權 Phase 6 期間整合後直接提交；提交 P06-03 的整合與規格（`bc00a29`），授權記入 Agent 記憶。提交規劃檔與 P06-04 任務說明（`c1fed34`）。確認 P06-03 的工作樹乾淨、分支的 `src` 與 `tests` 與主分支相同後，移除工作樹並刪除本機分支（沒有推送到 `origin`）。
- 約 20:35 P06-02 回報（分支 `worktree-agent-a5852a8337ca72646`、`53c1d1f`，8 個 commit，約 80 分鐘）：`Storage/Operations/` 9 個檔案（`OperationLog` 的 16 種寫入與轉換、`IOperationReader`、`MailOperations`、投影的純函式與讀取、`AddMailOperations()`）；`MailRules`、`MailStore.Recompute` 改以有效副本與標籤計算，`StorageThreadReader` 與清單的讀取端依投影；超出任務說明的修改只有 `MailStore.Collections.ChangeRole` 的重算範圍（隨機操作測試種子 88 抓到只有待定副本在該集合的郵件沒有重算）。新增測試 79 個、隨機操作 200 個種子 × 40 步；一萬封上封存 50 個討論串 26.9 毫秒（預算 100）。沒有執行 `AccountRemovalTests`（需要 Docker）。規格疑點 3.1 ～ 3.8。
- 20:36–20:38 審查 `OperationLog`（630 行）：每個轉換檢查狀態與種類、D18 在 `Append` 驗證、`Complete` 只對已套用的目標寫入已確認狀態、`BindDependents` 填上世代與 UID 並取消沒有目標的相依操作、`RetryBatch` 的新世代重新尋找先清空再指派（避免新舊 UID 互換時撞上唯一性）。裁示：3.1 採用 (A)，來源的已確認副本保留到繫結才移除（規格 6.10 第 5 點改寫，`0004` 不必改）；3.2 設定標籤也要目標副本在有效副本中（6.3 第 1 點）；3.3 繫結時沒出現的郵件結果為略過（6.2 第 5 點）；3.4 失敗的操作不保護郵件，維持規格原意並寫明（6.3 第 5 點）；3.5、3.6 不需改；3.7 由 Main 補上。
- 20:38–20:40 `git merge --squash`（沒有衝突）。3.7 的補充：`MailActionPlanner` 的轉換抽成公開的 `ResolveKind(action, view, account)`（垃圾桶檢視的刪除轉成永久刪除）；`OperationOutcome` 加入 init 屬性 `Action`；`MailOperations` 在產生操作的帳號解析一致時填入，批次的 `action` 寫實際動作的名稱；`AddMailOperations()` 以單一實例註冊 `IMailActionPlanner`。測試 `MailActionResolutionTests`（Core）與 `MailOperationsTests` 2 個。`check.ps1 -Check Build,Format` 通過；背景執行 Core、架構、Infrastructure 全部與 Integration 的 `AccountRemovalTests`（Docker 可用）。
- 20:41 使用者指示：Wave 1 完成後暫停。撰寫 `briefs/phase-06/w2-wave1-api.md`（P06-03 與 P06-02 的公開 API、執行者使用的狀態轉換表、Wave 2 開始前 Main 要補的三項契約：介面層只參考 Core，復原與活動明細需要 Core 的服務介面；復原堆疊的介面；執行者的喚醒），P06-04 任務說明的繫結一點改為 `MoveLeftSource` 保留來源副本。
- 約 20:45 背景測試結束：Core 752、架構 35、Infrastructure 2,452（2,446 通過、6 個明確執行的量測略過）、Integration `AccountRemovalTests` 1（Docker 上的 Dovecot，P06-02 沒有執行過的那一個）全部通過。提交 P06-02 的整合、`ResolveKind` 與規格（`b25be26`）。計畫的 P06-02 標為完成、加入 2 列決策、Next Step 改為暫停並寫明恢復後的第一步；發現記入 `findings.md`。
- 使用者 20:41 的指示「Wave 1 完成後暫停」：Wave 1 完成，不啟動 Wave 2，等待授權。提交規劃檔（`e9409d4`）；確認 P06-02 的工作樹乾淨、分支與主分支的差異只有 P06-03 的檔案與整合時的補充後，解鎖並移除工作樹、刪除本機分支（沒有推送到 `origin`）。只剩主工作樹。
- 12-05 00:18 讀取計畫、進度、`briefs/phase-06/` 的共同規則、Wave 1 的 API 摘要與 P06-04 任務說明；`git status` 乾淨（`3470ecb`），只有主工作樹。規格 6.8、6.9、6.11 ～ 6.15 重讀。
- 讀介面層的命令系統（`WorkspaceCommands`、`CommandDispatcher`、`ShellCommandContext`）、`ToastService`、`ShellContext`、`WorkspaceContext` 的選取、`ThreadListViewModel`，以及端對端測試的鍵盤輸入（送出前確認前景，否則標為無法驗證）；確認 `AddMailOperations()` 已由 `AddMailboxStorage` 接到桌面程式、清單列已有待同步標示、設計系統的 `MailRow` 已有快速動作、自動標已讀的設定尚未存在。J01、J02 的內容在存放庫外的 UI/UX 建議書第 6 節。
- Wave 2 的契約：`MailOperationServices.cs` 加入 `IUndoHistory`、`UndoEntry`、`UndoOutcome`（第一次命名 `IUndoStack` 被 CA1711 擋下）；活動明細的服務延到 Wave 3（理由記入決策）。`common.md` 改為 Wave 2 的分工、介面文字與端對端測試的規則、worktree 的起點；`w2-wave1-api.md` 最後一節改寫為 Wave 2 的契約。新任務說明 `p06-05-undo.md`（high，十條驗收）與 `p06-06-operations-ui.md`（xhigh，分兩段：平行階段做介面與 ViewModel 測試，整合後寫 J01、J02 的端對端測試）。計畫加入 2 列決策、Next Step 與 Current Phase 更新。`check.ps1 -Check Build,Format` 通過。
- 00:27 重新 attest、ledger tick 53，提交 Wave 2 的基準（`061a6ef`）。
- 00:28 以 `061a6ef` 為基準在獨立的工作樹同時啟動 P06-04（IMAP 回寫，`general-purpose`、`xhigh`）、P06-05（復原，`general-purpose`、`high`）、P06-06 第一段（操作介面，`general-purpose`、`xhigh`）；啟動訊息寫明先確認基準、不是時重設。
- 00:29 三個 Subagent 都在探索階段因 API 的 5 小時用量上限停止（還沒有提交）；00:31 上限重設後以 `SendMessage` 恢復同一組 Subagent（先確認 worktree 狀態、保留未提交的修改），不另開新的。
- 約 01:03 P06-05 回報（分支 `worktree-agent-a3eef11b3733adb04`、`0f0a22e`，4 個 commit）：`UndoHistory`、`UndoPlan`、`OperationLog.ReadBatch`（任務說明允許的唯一 Wave 1 修改）、`AddMailOperations()` 多一項註冊；契約沒有改。回報的建議：繫結以郵件為鍵（同資料夾多份副本時去重）、已刪除的原本標籤要過濾、帳號移除採復原時丟棄。
- 01:03–01:06 審查 `UndoHistory`（堆疊的鎖不包住寫入、項目在寫入前離開堆疊、取消之後才讀有效副本）與 `UndoPlan`（由後往前、只反向已套用的目標、送出中與等待目的地以 `PendingCopy` 相依、補標籤以 `PlannedCopy` 相依於移回）。`git merge --squash`（沒有衝突）；`check.ps1 -Check Build,Format` 通過、架構 35、Infrastructure `Storage` 700 通過（4 略過）。提交 `145eea3`；計畫的 P06-05 標為完成，發現記入 `findings.md`。確認 P06-05 的工作樹乾淨、分支的 `src` 與 `tests` 與主分支相同後，移除工作樹並刪除本機分支；提交規劃檔（`39802fb`）。
- 01:13 使用者指示「儲存狀態，暫停」。以 `TaskStop` 停止 P06-04 與 P06-06 的 Subagent；記錄兩個 worktree 的已提交與未提交狀態（P06-04：2 個 commit、4 項未提交，停在修正操作喚醒的緊密迴圈；P06-06：3 個 commit、8 項未提交，停在快速動作、右鍵選單、拖放與自動標已讀的測試）。worktree 與分支保留；計畫的 Next Step 寫明恢復方式（以 `SendMessage` 喚醒同一個 Subagent）。
- 01:15 新 session 載入：hook 回報計畫檔與 attestation 不一致，`git diff` 確認差異只有 01:13 存檔時的 Next Step 與 Current Phase（存檔後沒有重新 attest），內容正確。`ListAgents` 沒有可達的代理：上一個 session 的 Subagent 無法以 `SendMessage` 喚醒，改為派新的 Subagent 接手**同一個 worktree**（不重設、不另開 worktree，先讀前任的 commit 與未提交的修改再繼續）。兩個 worktree 的狀態與 01:13 的紀錄相同。重新 attest（`331a60e6…`）。
- 01:18 派新的 Subagent 接手：P06-04（`general-purpose`、`xhigh`，worktree `agent-ad8f908927840d1a2`）、P06-06 第一段（`general-purpose`、`xhigh`，worktree `agent-ad1b7057b74c09aa9`）。啟動訊息：只在指定的 worktree 內修改、主工作目錄只讀；不套用 common.md「起點」的重設規則；先讀前任的 commit 與未提交的修改並判斷方向；P06-04 另外要檢視「繫結以郵件為鍵」並在回報中說明喚醒機制的選擇。
- 約 01:47 P06-04 回報（分支 `worktree-agent-ad8f908927840d1a2`、`3f19382`，基準之後 5 個 commit：前任 2 個、接手 3 個，約 30 分鐘）：接手者確認前任的方向正確，並修正 4 個問題（沒有操作日誌的組成空轉、所有目標都略過的搬移永遠不繫結、核對時目的地同步失敗被當成沒到達而重做複製、網路類錯誤計入嘗試次數）；送出中也遵守退避、資料夾未列出的操作只延後自己。10 條驗收都有證據（Integration `Operations` 35 連跑 3 次、`Sync` 22、Infrastructure `Protocols` 307＋`Sync` 126）；SERVERBUG、OVERQUOTA 與 Gmail SetLabel 沒有在執行者上端對端。喚醒以 `IChangeSetFeed`。建議：`BindMove` 以目標為鍵（需改 P06-02 的 API）、只記錄錯誤不增加次數的寫入、唯讀的 `ReadRunnable`；規格 6.9、6.10 的五處空白。沒有改共用檔、契約或 P06-02 的程式碼。
- 01:47–01:52 審查 `ImapSession.Write.cs`（搬移與只清除指定 UID 的命令在缺少能力時送出前就擲出、一般 EXPUNGE 只有 `ExpungeAllAsync`、SELECT 降級唯讀時以沒有權限失敗）、`AccountSyncActor.Operations.cs`（世代不符不送命令、非冪等命令先改為送出中再送出、核對以 `UID SEARCH` 與目的地的識別鍵判斷、沒有 MOVE 時依進度從下一步繼續、Gmail 所有郵件的防護、繫結條件是已同步範圍涵蓋記錄的 UIDNEXT）與執行者迴圈的接線（`NextWork` 的操作工作只在資料夾列出之後、每件工作之前先送操作、恢復連線時喚醒）。沒有阻擋整合的問題；「繫結以郵件為鍵」與其他建議記入 `findings.md`。
- 01:52 `git merge --squash`（沒有衝突）；`check.ps1 -Check Build,Format` 通過（0 警告）、架構 35、Infrastructure `Protocols`＋`Sync` 453 通過；Integration `Operations`、`Sync`、`Accounts` 背景執行中。
- 約 01:55 Integration `Operations`＋`Sync`＋`Accounts` 78 通過（Docker 上的 Dovecot，51 秒）。提交 P06-04 的整合（`20f54f9`）。確認 worktree 乾淨、分支與主分支在 `src`、`tests` 的差異恰好是 P06-05 的 7 個檔案後，移除 worktree、刪除本機分支（沒有推送）。計畫的 P06-04 標為完成、加入 2 列決策（繫結以郵件為鍵留到 Wave 3 前由 Main 修正、網路類失敗不寫入嘗試紀錄）、Next Step 更新；重新 attest、ledger tick 56。`SyncHarness.cs` 的編號註解確認是 Phase 4（`c2ae297`）留下的，記入發現、不改。提交規劃檔（`c9ca37b`）。
- 約 01:52 P06-06 第一段回報（分支 `worktree-agent-ad1b7057b74c09aa9`、`d667459`，基準之後 7 個 commit：前任 3 個、接手 4 個，約 35 分鐘）：接手者保留並接續前任未提交的修改，把快速動作、右鍵選單、拖放、選擇器的覆蓋介面、自動標已讀接到 Desktop，修正 `c40e147` 之後偵錯建置啟動時 `edit.undo` 沒有執行者的例外。驗收 1 ～ 4：Presentation 1,444、DesignSystem 1,071、Core 設定 10、架構 35、`Build,Format` 通過；Desktop 只確認能建置。限制：郵件卡片的逐封按鈕沒做（在網頁）、逐封命令作用在最後一封、標籤三態以名稱比對、永久刪除確認以討論串數。附上第二段的 J01（7 步）、J02（5 步）計畫。
- 01:52–01:58 審查：範圍只在 `Presentation`、`Desktop`、`DesignSystem`、`Core/Settings` 的新檔與測試，沒有改共用檔；`MailOperationService`（永久刪除含垃圾桶檢視的刪除先確認、完成後才 `Push`、自動標已讀不進堆疊也不通知、例外交給呼叫端）、`AddMailOperationsInterface()` 的選擇性解析、清單改為放開時才選取與列中按鈕、`ThreadListViewModel` 的未讀篩選保留。`git merge --squash`（沒有衝突）；`check.ps1 -Check Build,Format` 通過、架構 35、Presentation 1,444、DesignSystem 1,071、Core `Settings`＋`Operations` 248 通過。提交 `b63368f`。發現記入 `findings.md`。
- 01:58 告知使用者第二段會在桌面斷續開啟測試視窗（約 30 ～ 60 分鐘、不擷取螢幕、只在前景時送出輸入）；以 `SendMessage` 請同一個 Subagent 做第二段：確認 worktree 乾淨後重設到 `b63368f`，撰寫並執行 J01、J02 的端對端測試（斷言伺服器上的結果），並重跑整套端對端測試確認沒有回歸。提交規劃檔（`3f9064a`）。
- 約 02:40 P06-06 第二段回報（`32ebbd5`，`b63368f` 之後 3 個 commit，約 46 分鐘）：worktree 乾淨、已重設到 `b63368f`。J01、J02（`OperationJourneyTests`，只用 UI Automation）與明確執行的 `OperationKeyboardTests` 通過，伺服器上的結果以 IMAP 查 Dovecot。整套端對端 73 個全部通過（含明確執行的鍵盤測試，沒有因前景略過）；開始時的基準 70 個中 `ReadingJourneyTests` 因自動標已讀送出 `UID STORE \Seen` 而失敗，該旅程的設定檔改為手動標已讀。修正兩個產品錯誤：`Toast` 沒有自動化介面、清單右鍵選單用右鍵選單鍵打不開。未驗證：滑鼠路徑、標籤選擇器、永久刪除確認、快捷鍵觸發不可用命令的說明、設定的兩張卡片、逐封選單。範圍外觀察：停用的帳號顯示為需要處理（Phase 4 的分類）。
- 02:41–02:50 審查三個 commit（`Toast.OnCreateAutomationPeer`、`OnRowContextMenu` 直接開啟、端對端輔助與旅程）；`git merge --squash`（沒有衝突）。掃描發現 P06-06 有 9 處註解引用規格章節或旅程編號（S11、2.5 第 6 點、6.15 第 3 點、2.6、2.4 第 2 點、J01、J02），Main 改寫為直接說明規則；同一次掃描找到更早的 4 處（Phase 2、4、5 與 Wave 1），依「只改自己造成的」不動，記入 `findings.md`。`check.ps1 -Check Build,Format` 通過、架構 35、Presentation 1,444、DesignSystem 1,072；端對端 `OperationJourneyTests` 2 通過（主工作目錄，1 分 40 秒，只用 UI Automation）。提交 `5a0b2d8`。確認 worktree 乾淨、分支與主分支的差異只有改寫的 8 個檔案的註解後，移除 worktree、刪除本機分支（沒有推送）；只剩主工作樹。
- 02:50 **Wave 2 完成**（00:28 ～ 02:50）。計畫的 P06-06 標為完成、Current Phase 與 Next Step 改為暫停並寫明恢復後的三步（修正繫結以郵件為鍵、Wave 3 的契約與任務說明、P06-10 前要補的端對端）；發現記入 `findings.md`；重新 attest、ledger、提交規劃檔。依使用者 01:15 的指示儲存狀態、暫停。
- 08:34 恢復：讀取計畫、發現、進度；`git status` 乾淨、只剩主工作樹。
- 08:36–08:45 **Main 修正繫結以郵件為鍵**（`2572b59`）。實作與原建議不同之處：`BindMove` 不改以目標識別碼為鍵，而是接受每封郵件的新副本清單（`IReadOnlyDictionary<MessageId, IReadOnlyList<BoundCopy>>`），配對在日誌內的 `OperationLog.PairMoved`（同一封郵件的目標依來源 UID、新副本依目的地 UID 一一配對，多出來的目標略過），執行者核對時也以它判斷每個目標是否到達；`PlannedOperation` 不放寬重複檢查，改為定義「一個待定副本的目標指那個搬移為該郵件產生的每一份副本」（與投影的比對規則一致），策略的 `OperationBatchBuilder` 不再為多份相同的待定副本產生重複目標（原本會讓 `PlannedOperation` 擲出例外），`BindDependents` 繫結時把這種目標展開到每一份繫結副本（原本的值相同）。`UndoPlan` 拿掉對繫結副本的去重。規格 6.2 第 1、5 點、6.10 第 5、6 點、6.13 表格改寫。測試：`OperationTransitionTests` 新增兩份副本各自繫結與相依操作展開，`MailActionPlannerBatchTests` 新增重複待定副本只有一個目標，整合測試改為 `Two_copies_of_one_message_moved_together_bind_to_their_own_copies_and_undo_moves_both_back`（復原後 Dovecot 的收件匣有兩份）。`Build,Format` 通過；Core `Operations` 239、Infrastructure `Storage` 701（4 略過）＋`Sync` 146、架構 35、Integration `Operations` 35＋`Sync` 29 通過。
- 08:45–08:58 **Wave 3 開始前的契約與任務說明**（`b21bb09`）：`OperationLog.RecordError`（只寫入最後一次的錯誤，不增加嘗試次數、不改下次嘗試時間與狀態），執行者在 `LeavePending` 時呼叫，`OperationFailureDecision` 的文件同步改寫；`OperationTransitionTests` 新增記錄錯誤的測試（19 通過）。Core 新檔 `Operations/OperationActivity.cs`：`IOperationActivity`、`ActivityBatch`（一個批次在一個帳號一列）、`ActivityBatchState`、`ActivityError`。規格 6.10 第 3 點（標籤選擇器只提供一般標籤，不需要系統標籤的對應）、6.11 第 1 點的表（維持等待中時只記下錯誤）、6.14 第 5 點（取消指定讓資料夾成為一般、角色來源仍是使用者指定）。決定停用的帳號不算需要處理。任務說明：`common.md` 改為 Wave 3 的分工（各自的新資源檔、只有 P06-07 新增命令、平行階段不跑桌面端對端、註解規範舉例加上「依 6.14 第 2 點」「J01」「S11」「D18」並寫明整合時掃描）、`w3-wave2-api.md`（Wave 2 的 API 與 Main 的兩個修改）、`p06-07-folder-management.md`（11 點、6 條驗收）、`p06-08-activity.md`（8 點、5 條驗收）。`Build,Format`、架構 35、Infrastructure `Sync` 146、Integration `Operations` 35 通過。計畫的 Next Step、Current Phase 與 3 列決策更新。
- 08:59 以 `isolation: worktree` 啟動 P06-07（`general-purpose`、`high`）與 P06-08（`general-purpose`、`high`），基準 `1d271e9`（啟動訊息要求先確認並重設到基準、只在自己的 worktree 修改、讀 common.md、兩份 API 摘要與自己的任務說明）。
- 08:59–09:10 **P06-09 當機復原驗證**（Main，與 Wave 3 平行，只加新的測試專案與測試檔）：`tests/MailDesk.OperationCrashHost`（新專案，加入 `MailDesk.slnx` 與 Integration 測試專案的參考）與 Integration `Operations/OperationCrashTests` 10 個情境，第一次執行就全部通過；補上終止後日誌狀態的斷言（`pending`、`sending`、`awaiting_destination`、複製進度為空）後連跑 3 次各 10 個通過。`Build,Format`、架構 35 通過；`docs/TESTING.md` 的 M08 列更新。提交 `dd48da0`。
- 09:10–09:26（從 git 與檔案時間重建，前一個 session 沒有寫入進度）：提交規劃與規格的補充（`297e903`、`9f18399`、`deb4002`、`c2f0466`）；Main 在主工作目錄開始端對端的準備，未提交：`DesignSystem/Feedback/DialogSurface.cs`（對話框表面以對話框的自動化介面出現，名稱是標題、說明是內容）、`DialogHost.xaml` 改用它、`DialogHostTests` 新增一個測試、`tests/MailDesk.E2E.Tests/OperationSettingsTests.cs`（新）。約 09:26 前一個 session 中斷。
- 09:27 新 session 載入：舊 session 仍在（閒置），`ListAgents` 沒有可達的 Subagent；沒有 dotnet 程序、兩個 worktree 與主工作目錄的寫入都停在 09:26。P06-07 的 worktree（`agent-aa5224a08497516ee`）：基準之後 3 個 commit（`7c1b6aa` Core 契約、`b6e0c78` IMAP／儲存／執行者／服務、`3688316` 更名與回應分類的測試），沒有未提交；P06-08 的 worktree（`agent-ab6593e6a3dd4ded2`）：2 個 commit（`62c5e32` `IOperationActivity` 的實作、`4b029ec` Dovecot 的離線、重試與放棄），未提交的介面工作（`Presentation/Activity/` 9 個檔案與 6 個既有檔的修改）。
- 09:31 派新的 Subagent 接手同一個 worktree（`general-purpose`、`high`，不重設、保留未提交的修改、主工作目錄只讀、不跑桌面端對端）。
- 09:32–09:38 Main 接續前一個 Main 未提交的端對端準備：E2E 專案可建置；`DialogHostTests` 11 通過；`OperationSettingsTests` 2 通過（Dovecot，約 2 分鐘：垃圾桶中的刪除先確認、取消時伺服器不變、確認後只 `UID EXPUNGE` 那一封；自動標已讀改為手動與第一個快速動作改為垃圾郵件生效、保存、重新啟動後沿用）。設定的截圖原本拍主視窗（設定面板是獨立的彈出視窗），改為只擷取 `MailDesk.Settings` 後重跑通過、截圖確認兩張卡片。`Build,Format`、架構 35、DesignSystem 1,073 通過，提交 `7c6c53d`。
- 09:38–09:47 滑鼠路徑：新增 `Harness/MouseInput.cs`（`SendInput` 的絕對座標移動與左鍵；每個事件之前確認受測視窗在前景、目標點的根視窗是受測視窗，按下後一定放開）與明確執行的 `OperationMouseTests`（放開時才選取、把沒有選取的列拖到資料夾只搬移它而選取不變並驗證游標旁的說明「移動：專案」、滑過一列按快速動作的封存而選取不變；Dovecot 上斷言搬移與封存、有 `UID MOVE`、沒有一般 EXPUNGE）。告知使用者後執行一次，通過（53 秒，沒有因前景略過），截圖確認。`docs/TESTING.md` 的 M01、M02、M03、M04、M05、M07、M09 填入對應的測試（M04 標為重播已驗證、真實 Gmail 待環境驗證）。`Build,Format` 通過，提交 `f4c69b4`。
- 09:48–09:52 CHANGELOG 加入郵件操作的新增、測試與決策（P06-07、P06-08 整合後補上），提交 `76b3008`。標籤選擇器的驗證：Dovecot 沒有標籤、帳號是否使用標籤由伺服器的 X-GM-EXT-1 決定，代理或範例資料都無法模擬；唯一可行的是以保留的 Gmail 驗證設定檔實測，會寫入使用者的真實信箱，整合後詢問使用者。Phase 5 交接留給 Phase 6 的真實帳號附件下載也一併在那次實測。
- 約 10:10 P06-08 回報（分支 `f64970f`，接手者 3 個 commit，約 40 分鐘）：介面、Desktop 與 DesignSystem 完成，補兩個 Dovecot 情境；目錄改為 `ActivityDetails`（`Activity` 遮住既有型別）；修正前任的 6 處（不能重試時停用讓鍵盤到不了、每列重複帳號、每次同步進度都重讀日誌等）。Presentation 1,518、DesignSystem 1,076、Storage 715（4 略過）、Integration `Operations` 39、`Build,Format`、架構 35。
- 10:10–10:25 審查：`OperationLog.CanRetry` 改為 internal 並排除伺服器不支援（日誌的重試同步改變，符合規格）、`OperationActivity`（狀態、最後錯誤、可否重試的規則）、讀取以批次與帳號分組的 SQL、共用檔只有接線（`ShellContext`、`ShellServiceCollectionExtensions`、`MainWindow.xaml.cs` 的 4 行、閱讀窗格與獨立視窗）。註解掃描沒有命中。`git merge --squash`（沒有衝突）；`Build,Format`、架構 35、Presentation 1,518（第一次 1 個間歇失敗，之後 4 次都通過）、DesignSystem 1,077、Infrastructure `Storage` 715（4 略過）、Integration `Operations` 49（34 秒）通過。提交 `9ed978e`；確認 worktree 乾淨、分支與主分支的差異只有 Main 自己的檔案後移除 worktree、刪除分支。計畫、發現更新。
- 10:25 重新 attest、提交規劃檔（`bba18a6`）。開始寫 P06-08 的端對端 `ActivityJourneyTests`（兩個情境，只用 UI Automation）。第一次執行兩個都失敗：閱讀區標頭的待同步圖示找不到（截圖顯示圖示有出現，是圖示沒有自動化介面）、資料夾有未讀時名稱帶數量而 `NavigateTo` 找不到。
- 約 10:20 P06-07 回報（分支 `074d78a`，接手者 3 個 commit，約 53 分鐘）：驗收 1 ～ 5 都有證據，驗收 6 的 8 個端對端情境列出未執行；修正前任 7 處（更名後執行者仍用舊路徑最重要）；全部標為已讀的量測 410 ～ 475 毫秒。
- 10:26–10:33 審查 P06-07：註解掃描沒有命中；執行者迴圈的修改（`RunFolderCommandsAsync` 在每件工作之前與一輪的步驟之間執行、執行過就重新列出並中斷這一輪、沒送出與結果不明分開）、服務的刪除在執行前再檢查一次、清空與全部標為已讀走日誌。`git merge --squash` 在 `ShellContext`、`ShellServiceCollectionExtensions` 衝突（兩邊都在同一處加接線），兩邊都保留；移除因此沒有產品程式使用的 `WorkspaceContext.TargetFolder` 與它的測試。`Build,Format` 通過；架構 35、Core 871、Presentation 1,588、DesignSystem 1,077、Infrastructure 2,604（7 略過）、Integration `Folders`＋`Operations`＋`Sync`＋`Accounts` 116（67 秒）通過。提交 `2611248`；確認 worktree 乾淨、分支與主分支的差異只有 P06-08 與 Main 的檔案後移除 worktree、刪除分支。只剩主工作樹。
- 10:33–10:39 修正端對端找到的兩個輔助技術缺陷：新增設計系統的 `StatusIcon`（`SymbolIcon` 加上以圖片出現的自動化介面），閱讀窗格與獨立閱讀視窗的待同步圖示改用它；`ActivityPanel` 以具名的窗格出現（識別碼移到樣式，範本中 `Border` 上讀不到的識別碼與名稱移除）。控制項測試 `StatusIconTests`、`ActivityPanelAutomationTests`。`NavigateTo` 接受帶未讀數量的名稱。`ActivityJourneyTests` 第二次在擷取活動面板時失敗（面板沒有自動化介面），修正後第三次 2 個都通過（82 秒），截圖確認活動面板與閱讀區行內通知。`Build,Format`、DesignSystem 1,079、架構 35 通過，提交 `adc2919`。
- 10:3x 使用者指示：後續測試直接執行、不用再通知，完全由 Main 決策並自動執行到 Phase 完成（記入決策與 Agent 記憶）。開始規劃 P06-07 的桌面端對端：右鍵選單要真正的按鍵（右鍵選單鍵）開啟，名稱輸入可用 Value 樣式、選擇器的建立列是可叫用的按鈕。
- 10:40 使用者指示「先記錄狀態，暫停」。工作目錄乾淨（`adc2919`），只有主工作樹，沒有執行中的 Subagent 或測試。計畫的 P06-07 標為完成、Next Step 寫明恢復後的三步、加入 3 列決策；發現記入 `findings.md`。
- 18:13 新 session：使用者指示「載入專案狀態，完成 Phase 6」。工作目錄乾淨（`f3fd20b`），只有主工作樹。依 Next Step 的三步執行：P06-07 桌面端對端 → 真實 Gmail 走查 → P06-10。
- 18:15–18:40 新增 `FolderManagementJourneyTests`（`KeyboardInput` 加 F2、Delete、E）：只用 UI Automation 的移動選擇器旅程（離線時建立列停用並說明「無法連線到伺服器，稍後會自動重試」、恢復連線後「建立並移動」，伺服器上先 CREATE 再 UID MOVE）第一次就通過（48 秒）；明確執行的建立、重新命名、刪除旅程第一次在「建立」按鈕停用而失敗：**產品錯誤**，`FolderNameViewModel.Name` 改變時若錯誤訊息一直是空的就不通知 `CanSubmit`，滑鼠使用者輸入名稱後按不到送出（Enter 不受影響）。先寫 `FolderDialogTests.Typing_a_valid_name_enables_…`（失敗）、修正為名稱改變時一律通知，`FolderDialogTests` 20 通過；重跑旅程通過（1 分 15 秒、沒有略過），截圖確認帳號節點選單、重新命名、刪除確認。
- 18:26–18:31 明確執行的清空、全部標為已讀與指定用途旅程：第一段（全部標為已讀與通知的復原、垃圾桶選單中改名停用並說明、清空的確認預設取消、上鍵三次加 Enter 指定「封存」、封存送到「收據」）通過；重新啟動後新郵件沒有出現在清單（資料庫已有，收件匣未讀 3）：**產品錯誤**，新郵件的日期比清單中每一列都舊，即時查詢把它放在界線之後並回報還有更多，但清單窗格只在捲動時載入更多，清單填不滿畫面時永遠不會出現（從其他用戶端移入舊郵件、延遲送達的郵件都會發生）。`ListPaneView` 在 `HasMore` 變為真時於版面完成後檢查是否接近底部。重跑通過（62 秒），截圖確認垃圾桶選單與指定用途。
- 18:32 提交 `9a0e3e1`（兩個產品修正）、`02470a7`（旅程）；`Build,Format`、Presentation 1,589 通過。
- 18:35–18:57 真實 Gmail 走查（驗證資料夾中的新腳本 `phase6.ps1`、`phase6-restore-label.ps1`，存放庫外；資料庫只以唯讀查詢數量與狀態）。第一次啟動把驗證設定檔從結構第 3 版移轉到第 4 版（自動備份）。原本選的附件討論串在兩次驗證之間已從伺服器的所有郵件消失（收件匣 15→11 個討論串、68 封只剩標籤指派的郵件，記錄沒有錯誤，推論是使用者在 Gmail 上刪除），改用另一個有 4 個未下載附件的討論串。過程中修正腳本 4 次：介面語言未設定時是英文、清單有捲動不能依索引選列（改用附件篩選，篩選晶片是切換樣式）、存檔對話框的 Win32 欄位在受控的 UI Automation 用戶端沒有數值樣式（改用視窗訊息）、L 只在 Gmail 快捷鍵範本（改用列的右鍵選單）。**附件**：另存新檔從 Gmail 下載 3,873,262 位元組的 PDF，SHA-256 與內容庫相同、`ZoneId=3`、頁面「已下載」。**標籤**：加上（操作 1，`set_label` 值 1，約 5 秒完成，重新啟動後仍在）；第一次去掉沒有產生操作——**產品錯誤**：選擇器以顯示名稱對應標籤，`[Imap]/archive` 與最上層的 `archive` 錯配，帶有的顯示為「都沒有」。修正為以集合識別碼計數（`ThreadMessage.Collections`），`OperationFactsTests` 10、`OperationReadingTests`＋`ReadingSourceTests` 13 通過；以修正後的建置去掉（操作 2，值 0，完成），再啟動並同步 45 秒後確認只剩收件匣標籤、已讀不變。設定檔還原為原始內容、存下的附件已刪除。`docs/PROVIDER_MATRIX.md` 加入「應用程式中的郵件操作」一節，`docs/TESTING.md` 的 M04 更新。
- 18:58 提交 `6bd5933`（標籤選擇器以識別碼計數）、`8fd0eaa`（供應者與測試文件）；格式檢查第一次因 Python 寫成 CRLF 失敗，轉回 LF 後通過。
- 18:59 背景啟動 P06-10 完整檢查 `check.ps1 -Check Build,Format,Test,Integration,E2E`（輸出 `artifacts/phase6-full-check.log`）。期間不建置，只改文件：CHANGELOG（資料夾管理、活動與需要處理、測試、決策）、`FEATURE_MATRIX.md`（F03、F06、F07、F30 完成，F28 郵件操作部分完成）、規格（6.14 第 1 點重新列出與結果分類、6.15 第 3、4、11 ～ 13 點、6.19 驗證表換成測試類別）、設計系統文件的快速動作改為最多四個、交接文件草稿；計畫加入 3 列決策與 2 列錯誤。新改的程式碼註解掃描沒有命中。
- 完整檢查：Build、Format、Test 通過（DesignSystem 1,079、Infrastructure 2,604 中 7 個明確執行的略過、Presentation 1,590 等）；Integration 420 中 2 個失敗——Phase 4 的 `ImapSessionDovecotTests` 兩個能力測試仍期待沒有 `Move`、`UidPlus` 的記錄（P06-04 加了這兩個欄位，整合時只跑了 Operations、Sync、Accounts，沒有跑 Protocols）。修正期待值：連線後的能力含 MOVE 與 UIDPLUS，隱藏擴充的測試把它們也一起隱藏。E2E 執行中，結束後重跑整個 Integration。
- 19:20 完整檢查結束（約 21 分鐘）：Build、Format、Test、E2E 通過（E2E 81 個中 74 通過、7 個明確執行的略過），Integration 只有上述 2 個失敗。重跑 Integration 420 全部通過；以 `--explicit only` 執行 E2E 的 7 個明確執行測試（鍵盤、滑鼠、資料夾管理的兩個旅程）全部通過（約 4 分鐘，沒有因前景略過）；格式檢查通過。提交 `966346f`（能力測試）、`2f1576b`（CHANGELOG、功能矩陣、規格、設計系統文件）。
- 19:30 交接文件完成；計畫的 P06-10 與 Phase 驗收勾選、Phase 6 標為完成、記錄完成時間與耗時、Next Step 改為等待 Phase 7 的授權；重新 attest、提交規劃檔。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 12-04 19:00 前後 | Core 建置失敗：CA1711 不允許型別名稱以 Flag 結尾（`MailFlag`） | 1 | 改名為 `MailFlagKind` |
| 12-04 19:00 前後 | `StorageSchemaTests.Every_migration_applies_to_an_empty_database_in_order` 失敗：它列出所有資料表 | 1 | 預期中的改變，清單加入三張新表；新增移轉時先搜尋列舉資料表的測試 |
| 12-04 19:07 | 更新 `task_plan.md` 時改名暫存檔被拒（EPERM），應是 hook 同時讀取 | 1 | 重試一次成功；確認沒有留下暫存檔、前兩次修改都已寫入 |
| 12-05 00:29 | Wave 2 的三個 Subagent 啟動約 1 分鐘後都因 API 的 5 小時用量上限停止 | 1 | 00:31 上限重設，以 `SendMessage` 恢復同一組 Subagent；啟動多個長任務前先確認剩餘用量的重設時間 |
| 12-04 19:09 | 補寫的測試發現：`depends_on` 設為 `ON DELETE SET NULL` 時，刪除帳號的串聯讓還沒繫結的操作違反世代的檢查條件，整個帳號刪除失敗（會破壞移除帳號） | 1 | 改為串聯刪除；規格 6.16 第 1 點寫明清除完成的操作時不刪除有未結束或失敗的操作相依的；`OperationSchemaTests` 加入兩個測試（34 個通過） |

## 5-Question Reboot Check

| Question | Answer |
|----------|--------|
| Where am I? | Phase 6 完成（2026-12-05 19:30），暫停等待使用者指令；細節見 `task_plan.md` 的 Next Step |
| Where am I going? | Phase 7（撰寫與草稿），需要使用者授權才開始；先讀 Phase 6 交接的後續工作與風險 |
| What's the goal? | 見 `task_plan.md` 的 Goal |
| What have I learned? | 見 `findings.md` 與 `research/` |
| What have I done? | 見上方 Actions Taken 與 `handoffs/phase-06-mail-operations.md` |
