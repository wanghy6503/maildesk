# Progress Log

依時間記錄工作、錯誤、決策的來由與每個 Phase 最後一次完整檢查的結果；項目的結果寫在各 Phase 的 Handoff。時間為 Asia/Taipei（UTC+8）。Phase 1 ～ 6 的完整紀錄在 `archive/progress-phases-01-06.md`。

## 階段時間總表

| 階段 | 開始 | 完成 | 耗時 | 狀態 |
|------|------|------|------|------|
| 規劃（Phase 開始前） | 2026-12-01 08:57 | 2026-12-01 09:51 | 54 分鐘 | 完成 |
| Phase 1 基礎建設與技術風險驗證 | 2026-12-01 09:58 | 2026-12-01 15:31 | 5 小時 33 分鐘（含約 2 小時 34 分鐘閒置） | 完成 |
| Phase 2 設計系統與應用程式外殼 | 2026-12-01 16:25 | 2026-12-03 08:15 | 約 40 小時（含中斷與閒置） | 完成 |
| Phase 3 領域模型與本機儲存 | 2026-12-03 08:21 | 2026-12-03 12:02 | 3 小時 41 分鐘 | 完成 |
| Phase 4 帳號連線與同步引擎 | 2026-12-03 12:15 | 2026-12-03 18:44 | 6 小時 29 分鐘 | 完成 |
| Phase 5 郵件工作區：瀏覽與閱讀 | 2026-12-03 19:12 | 2026-12-04 18:02 | 約 22 小時 50 分鐘（含夜間閒置與等待） | 完成 |
| Phase 6 郵件操作、離線日誌與復原 | 2026-12-04 18:39 | 2026-12-05 19:30 | 約 24 小時 50 分鐘（含夜間暫停與依使用者指示的暫停） | 完成 |
| Phase 7 撰寫、草稿與寄送（M1） | 2026-12-05 22:49 | 2026-12-06 11:51 | 約 13 小時（12-06 07:00 之後與 Phase 8 並行） | 完成 |
| Phase 8 搜尋與台灣繁體顯示 | 2026-12-06 07:00 | 2026-12-06 18:59 | 約 12 小時（與 Phase 7 收尾、Phase 9 並行） | 完成 |
| Phase 9 規則、稍後處理、提醒與聯絡人 | 2026-12-06 11:59 | 2026-12-06 18:59 | 約 7 小時（與 Phase 8 並行） | 完成 |
| Phase 10 AI：核心、助手、智慧信箱與 MCP | 2026-12-06 23:30 | 2026-12-07 09:45 | 約 10 小時（含一次用量上限的暫停） | 完成 |
| Phase 11 Windows 整合、設定中心與備份還原 | 2026-12-07 11:18 | — | — | 進行中 |

Phase 1 ～ 6 的編號與原計畫相同；Phase 7 之後在 2026-12-05 重新編排，見 `task_plan.md` 的「里程碑與 Phase 總覽」。

## Session: 2026-12-05 規劃調整

### Actions Taken

- 19:30 之後：使用者要求分析已完成 Phase 的耗時原因並提出加速建議（只讀、不修改檔案）。依 `progress.md` 的時間戳重建：Phase 1 ～ 6 的牆鐘時間約 103 小時、實際作業約 38 小時；主要原因是授權粒度與 Wave 中途暫停、API 用量上限、在使用者的桌面上跑端對端、完整檢查的次數、Main 的序列化瓶頸與文件重複。
- 19:50 使用者同意依建議修改，同時執行的 Subagent 改為最多 3 個：
  - `task_plan.md`：剩下的 13 個 Phase 合併為 8 個並重新編號（原 7＋8 → 7、9＋13 → 8、10 → 9、11＋12 → 10、14＋15 → 11、16 → 12、17＋18 → 13、19 → 14）；授權範圍（到 M1 完成）、依相依關係排程、驗證分層、規劃檔的維護規則寫入執行規範；Subagent 項目的 Effort 依新規則調整。
  - 封存（只搬移、不改寫）：`archive/task_plan-phases-01-06.md`、`archive/progress-phases-01-06.md`、`archive/findings-phases-01-06.md`；新舊編號對照 `archive/phase-renumbering-2026-12-05.md`。
  - `findings.md` 加入「未結項目索引」。
  - `docs/` 中提到 Phase 7 之後的編號改為新編號（SPEC、FEATURE_MATRIX、TESTING、PROVIDER_MATRIX、THREAT_BOUNDARIES 與 ADR-0002、0006、0008、0009、0011、0013、0014）。
  - Agent 記憶：Phase 6 限定的兩則授權改為一則到 M1 完成的授權。
- 19:57 以腳本搬移與重新編號，逐行核對舊的計畫、進度與發現都在新檔或 `archive/` 中（只有改寫的規範與標頭不同）；`check-complete.ps1 -Validate` 回報 14 個 Phase 格式有效，重新 attest（`02c6ec9d…`）。沒有修改程式碼，未執行測試；尚未提交。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|

## Session: 2026-12-06 Phase 8（與 Phase 7 收尾並行）

Phase 7 與 Phase 8 前段（P08-01 ～ 03、06、07 的設計與整合、P08-04、05、08 的啟動）的紀錄在 `archive/progress-phase-07.md`。

### Actions Taken

- 12-06 11:51 Phase 7 完成；M1 達成，Phase 7 的計畫細節與進度紀錄搬到 `archive/`。
- 11:5x ～ 11:59 P09-01 設計定稿（Phase 8 的 Subagent 執行期間先做）：規格第 10 章（規則、稍後處理、提醒、本機聯絡人、會議邀請、退訂與安全提示）、ADR-0018（本機狀態、規則只套用於新到達的郵件、稍後處理是本機覆蓋、邀請以 Ical.Net 5.2.4 解析）；P08-09、P08-10 任務說明（`43294e1`）；十萬封的搜尋量測在背景執行。
- Phase 9 的共同規則與全部任務說明（`8a5442c`、`37708a9`）。
- 十萬封的搜尋量測：暖中位數 290 ～ 986 ms、p95 最高 2.3 秒，沒有符合的查詢也要約 290 ms（量測時有 3 個 Subagent 負載），不符合 p95 500 ms 的目標；新增 P08-13 本機搜尋的效能（`69853b9`、`f4e8f3e`）。findings 的未結項目重新整理，Phase 7 前的項目搬到 archive。
- 13:xx ～ 13:06 整合 Phase 8 第三批：P08-08（約 66 分鐘；偏離——轉換放在引文偵測之後、衍生內容存段落對照、卡片以行內通知呈現——接受並寫入規格第 12 章；Infrastructure 的 CrashConsistency 偶發一次，單獨重跑通過；Format、Web、端對端 9 通過，`3827bc3`）、P08-05（0010 佔位檔與 schema 測試的衝突取 P08-05；Presentation 2,138、DesignSystem 1,113、Storage 1,068、端對端 33 通過，`ed331a1`）、P08-04（LocalSearch 註冊的衝突合併；Search／Sync／Protocols／Lists 997、Integration 48、端對端 7 通過，`a9e81f4`）。`13:06` 啟動 P08-09（基準 `3827bc3`）、P08-13 與 P09-02（基準 `a9e81f4`）。
- Ical.Net 5.2.4（MIT）與 NodaTime 3.3.7（Apache-2.0）釘選（`21cc447`）。
- ~13:42 P08-09 回報（約 42 分鐘）並整合：接上 `AddSearchTextNormalization`；s2tw 模式下信內尋找的已知限制與變體版本的格式寫入規格；Core 1,493、Infrastructure 3,541（第一輪 1 個負載偶發、第二輪全過）、Presentation 2,139、架構 35、WebView 尋找 7、端對端 7 通過，`985af86`。啟動 P08-10（基準 `985af86`）。
- 14:xx O07 的轉換部分：內文依字元集解碼之後才轉換的測試（gb18030、big5、標錯為 big5 的 utf-8），TESTING.md 的 O01 ～ O07 對應到測試（`7986116`）。
- ~14:20 P09-02 回報並整合：外殼註冊 `AddRules` 與停用的通知（`ShellContext` 持有並釋放）；規格第 10 章依實作更新（收件者欄位合併、正規表示式不做 NFKC、到達的定義、每個動作一批並記錄規則名稱、重跑略過已在目前版本評估過的郵件）；Core 1,606、Infrastructure 3,587（第一輪 1 個負載偶發，重跑通過）、Presentation 2,147、架構 35、Integration 83、端對端 8 通過，`1dcc1a0`。啟動 P09-04、P09-06（基準 `1dcc1a0`）。
- ~14:50 P08-10 回報（約 35 分鐘）並整合：接受 `StatusBarService.Notice` 與兩個動作的第一次詢問（關閉就是不轉換），規格第 12 章更新；端對端測試的 `ProfileSettings.InChinese()` 把第一次的詢問視為已回答；Presentation 2,193、DesignSystem 1,119、Conversion 79、架構 35、端對端煙霧 18 通過，`1a5cb48`。
- ~15:30 P08-11 的一部分：J03 端對端（`SearchJourneyTests`，`24cf4b3`）；第一次以「收件匣」比對到帳號的收件匣（另一個檢視）而失敗，改為「統一收件匣」並比對清單標題後通過。截圖審查：搜尋結果與設定飛出視窗正常。
- 使用者指示「subagent 執行完後，儲存狀態，暫停」：不再派新的 Subagent，等 P08-13、P09-04、P09-06 結束後保存回報並停止。
- P08-13 回報（約 103 分鐘）：十萬封暖 p95 最高 57 ms（目標 500 ms），涵蓋範圍改為結果之後送達；分支 `worktree-agent-ad3894a0388540d69`（`1d0720f`），未整合；回報存在 `handoffs/pause-2026-12-06.md`。
- P09-06 回報（約 58 分鐘）：本機聯絡人與 vCard；分支 `worktree-agent-a2286a5e1930e8927`（`39f0106`），未整合；`0013` 是佔位檔；Presentation 有 1 個既有的競態測試（下載進度）在它的樹上穩定失敗，整合時要修；回報存在暫停交接檔。
- 使用者指示「5 小時用量限制要到了，把未完成 subagent 的執行狀態儲存後暫停」：P09-04 停止（worktree 乾淨，已提交 `3d8ae2b`、`8fa9ea7`、`4e986a5`，剩驗收與回報），接手方式寫在暫停交接檔。暫停。
- 使用者「繼續」（新的 session，上一個 session 的 Subagent 無法喚醒）：派新的 Subagent 接手 P09-04 的同一個 worktree（補上命令列的「稍後處理」並驗收，`239fd12`）；派 P09-08（基準 `c4d27ca`）。
- 整合 P08-13（`962d712`；規格 9.1、9.7 補涵蓋範圍的送達時機；Infrastructure 587、Core 220、Presentation 147、架構 35、端對端 5）。
- 整合 P09-06（`db987ff`；`ShellServiceCollectionExtensions` 的 using 衝突；聯絡人近期往來改用新的 `LocalSearch` 介面（不需要涵蓋範圍，給它一個不訂閱變更的快取）；修正下載進度測試的競態（等 Progress 的回呼）；兩個當機一致性測試負載偶發、單獨重跑通過；端對端 12）。派 P09-03、P09-07（基準 `db987ff`）。
- 整合 P09-04（`52f7ac2`；`ShellContext` 兩邊都保留、0013 取正式版、schema 測試的資料表清單合併；Core 1,647、Presentation 2,245、DesignSystem 1,119、Infrastructure 1,291、架構 35、端對端 32 含截圖與 J01、J02）。P08-11 依 P08-13 的量測完成；Phase 8 與 9 的完整檢查合併為一次（決定記在計畫）。
- Phase 8 的 Handoff（`handoffs/phase-08-search-opencc.md`）先寫好；完整檢查的列標為待合併的完整檢查。
- Phase 8 的變更紀錄與功能矩陣（`058fad5`、`2e35a63`）。
- P09-08 回報（約 54 分鐘）並整合：接上 `AddOneClickUnsubscribe`、`AddUnsubscribeInterface`；一鍵退訂沒有位址檢查（回報中的風險）→ 改用遠端圖片的處理常式（只連公開位址、不經代理），測試改以公開測試位址導向本機伺服器並新增拒絕私有位址的測試；Web 第一次負載偶發、重跑通過；`78babe4`。派 P09-05（基準 `2e35a63`）。
- P09-03 回報（約 55 分鐘）並整合（無衝突；`d058913`）。
- 規則的端對端旅程（`RuleJourneyTests`，`edf04fd`）：下拉選單在視窗不是作用中時立即收起 → 改用預設動作；UI Automation 的視窗關閉對規則視窗無效、標題列關閉按鈕沒有輔助名稱 → 以識別碼按下；飛出視窗開著時程式不結束 → 測試先收起飛出視窗並記入 findings；管理視窗的關閉改為先讓關閉事件結束（同步完成時不重入）。
- Phase 9 已整合部分的變更紀錄與功能矩陣（`9fda6d3`）。
- P09-05 回報（約 64 分鐘）並整合：外殼註冊與 `ComposeViewModel` 的 using 衝突；0015 佔位；規格 10.5 與資料表；`e03a729`。
- P09-07 回報（約 100 分鐘）並整合：閱讀頁協定（C# 與 TypeScript）與 P09-08 的警示、退訂欄位衝突，兩邊都保留；0015 取正式版；接上 `AddInvites`、獨立閱讀視窗的邀請服務、`Reading.OpenThread`；第三方聲明；規格 8.4、10.7；`148afe0`。
- 合併的完整檢查開始（Build、Format、Test、Web、Integration、E2E、Perf）。
- 完整檢查執行期間：提醒與會議邀請的變更紀錄與功能矩陣（`da9f63e`）、M16 對照到稍後處理、提醒與規則重啟的測試（`711aed6`）、Phase 9 的 Handoff 草稿（完整檢查的列待結果）。
- 18:58 合併的完整檢查結束：只有 Infrastructure 的 2 個負載偶發（`RemoteSearchCompositionTests`、`ContentPrefetcherTests`），兩個類別單獨重跑全過；其餘全部通過（E2E 97、Integration 498、Web 434、Perf）。
- 18:59 Phase 8 與 Phase 9 完成：計畫中兩個 Phase 收合，完整內容搬到 `archive/task_plan-phase-08.md`、`archive/task_plan-phase-09.md`；兩份 Handoff 的完整檢查列更新。授權範圍（Phase 7 ～ 9）完成，停止並向使用者提出彙整的問題。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
## Session: 2026-12-06 Phase 10

### Actions Taken

- 23:30 使用者核准 Phase 10（完成後停止），並回覆彙整的問題：需要螢幕與前景的實測在 Phase 10 完成後提示、使用者在場時進行；同意以 Gmail 驗證設定檔做一次草稿同步、寄一封給該帳號自己、確認寄件備份不重複；Phase 10 中授權真實帳號寫入與對外送出；提供本機 OpenAI 相容測試模型。計畫：授權範圍、Phase 10 設為進行中、新增 P10-18（延後的 Gmail 寫入驗證）；端點資訊存在存放庫外；Agent 記憶更新；重新 attest。

- 23:3x ～ 23:50 P10-01 設計定稿：讀 ADR-0008、Legacy 研究報告 06（AI、MCP、結論）、`claude-api` 技能的 C# 文件與既有的 Core 介面；規格第 11 章（20 節）、ADR-0019（Core 自有的模型用戶端契約、Ollama 以 OpenAI 相容的範本、單一閘道、唯一的權限核心、寫入一律是提案並以架構測試防止旁路；修訂 ADR-0008 第 1、2 點）、Core 的 AI 契約（`Ai/AiModelClient.cs`、`Ai/Access/MailboxAccess.cs`、`Ai/Proposals/AiProposals.cs`；Core 建置、格式與架構測試 35 通過）、Phase 10 的共同規則與 P10-02、P10-04、P10-10 的任務說明（`a2c72fa`）。
- 23:5x 派 W1：P10-02（閘道，移轉 0017）、P10-10（存取政策與工具，移轉 0018）、P10-04（OpenAI 相容配接器），基準 `a2c72fa`。
- 23:54 P10-18 第一次執行：新郵件的收件者輸入沒有暴露給 UI Automation（`RecipientInput` 是 `ItemsControlItem`，內部的文字方塊不在自動化樹中）→ 停止；改為回覆寄件備份中最新的一封寄給自己的郵件（收件者由回覆推導為帳號自己），寄出前檢查草稿的收件者恰好是帳號自己、沒有副本與密件副本，否則不寄出。收件者輸入的無障礙缺口記入 findings。
- 寫 P10-03、P10-11 的任務說明。
- 12-07 00:01 ～ 00:03 **P10-18 通過**（以 `a2c72fa` 的建置；這時還沒有 Phase 10 的移轉，驗證設定檔維持在已發行的結構）：開啟帳號的寄件備份中最新一封寄給自己的郵件 → 回覆 → 顯示並改寫主旨為標記 → 收件者檢查（只有帳號自己、沒有副本與密件副本）→ 40 秒後伺服器上出現同一個 Message-ID 的草稿副本（撰寫區狀態「Synced to the server」）→ 寄出 → 9 秒後提交被接受，寄件副本的政策是伺服器自動保存、狀態「不需要」→ 同步回來只有一封該 Message-ID 的郵件（不是草稿、所有郵件中一份、標籤收件匣與寄件備份），伺服器上的草稿副本已移除 → 正常結束。過程中修正驅動腳本兩次（主控台編碼讓主旨比對失敗；內嵌回覆的主旨預設隱藏）。驅動腳本與結果在存放庫外的驗證資料夾（`p10b.ps1`、`p10-after-draft.json`、`p10-final.json`）。
- 寫 P10-05、P10-06、P10-07、P10-12、P10-13 的任務說明草稿（W1 整合後依實際的介面名稱補齊）。
- 00:1x 收件者輸入的無障礙缺口修正（`b6ae53d`：標記清單改用以視覺樹子元素為子項目的對等項；新增測試；DesignSystem 1,137 通過）。
- 00:4x P10-04 回報（約 44 分鐘）並整合（`f53d880`）：OpenAI 相容配接器、SSE 解析器、假伺服器；Infrastructure.Tests 以連結編入 ProtocolTesting/Ai（接受）。Build、Format、AI 146、架構 35 通過；Infrastructure 中負載敏感的 4 個在平行建置下失敗，單獨重跑全過。採納回報的建議：`AiUsage.InputTokens` 定義為含快取的全部輸入（`0fdbb70`）；404 可能是端點路徑錯誤的說明留給 P10-06。派 P10-03（基準 `0fdbb70`）。
- ~01:3x P10-10 回報（約 80 分鐘）並整合（`52c35c0`）：存取政策、19 個工具與閘門、稽核（0018；0017 佔位）、沒有旁路的架構規則（掃描方法本體的成員參考，含 6 個反例）。Build、Format、Infrastructure AI 323、結構 13、Core AI 66、架構 52 通過（回報中 Infrastructure 全套的 2 個偶發是當機一致性與遠端搜尋，單獨重跑通過）。採納的規格補充（`29384cb`）：固定說明用英文、更寬的圍欄清洗、未同步的位置也看排除、一個帳號一個提案、寄送要求至少一位收件者、計數上限。執行者必須在 AI 與 MCP 命名空間之外（Presentation），與 P10-11 的任務說明一致。派 P10-11（基準 `29384cb`）。
- P10-02 回報（約 94 分鐘）並整合（`d615c04`）：0017 取代佔位檔、結構測試的資料表清單合併；修正 OpenAI 假伺服器在兩次接受之間停止的競態（AI 測試三輪中出現一次）；桌面程式註冊閘道與 OpenAI 相容配接器。Build、Format、Infrastructure AI 482、Storage 1,106、Core AI 195、架構 54、MailDatabaseTests 3 通過；AppLaunchTests 的截圖斷言因螢幕關閉（WPF 不繪製）無法驗證。
- P10-03 回報（約 48 分鐘）並整合（`ac070b6`）：Anthropic 13.17.0（Apache-2.0，帶入 Microsoft.Extensions.AI.Abstractions 10.5.1，MIT），第三方聲明更新；桌面程式註冊。抓到並修正：沒有金鑰時 SDK 會讀環境變數的 Bearer 權杖。Build、Format、AI 628、架構 54、MailDatabaseTests 2 通過。規格依閘道的回報補充（`d7d7602`）。派 P10-05、P10-06（基準 `d7d7602`）。
- ~02:2x P10-11 回報（約 68 分鐘）並整合（`126b3e8`）：提案的儲存（0019）、介面層唯一的執行者、卡片與清單視窗、記住、外部代理的通知；它修改了 `ShellContext`（綁定新命令，偵錯建置會檢查每個命令都有執行者）與撰寫的開啟選項（`FocusSend`、`SaveWhenLoaded`）。結構測試的清單合併；桌面程式註冊 `AddAiProposals`、`AddMailboxAccess`、`AddAiProposalsInterface`；格式檢查一次失敗（using 的順序），以 dotnet format 修正。Build、Format、AI 640、結構與移轉 21、Presentation 2,423、Core 1,936、架構 56、MailDatabaseTests 2 通過。派 P10-12（基準 `126b3e8`；授權編輯先放在助手的工作區、可用性先在自己的範圍判斷、回答先以純文字）。
- ~02:5x P10-06 回報（約 63 分鐘）：AI 管理視窗（供應者與模型、功能與預算、資料外傳）、同意對話框、共用的可用性規則 `IAiAvailability` 與 `AddAiCommandRequirement`、新增分頁的 `AddAiSettingsPage<TPage,TView>`；它修改了 `ShellContext`、`ShellCommandContext`、外殼的註冊。整合時與 P10-11 在八個檔案衝突（命令、資源、外殼、測試），兩邊都保留。
- ~03:0x P10-05 回報（約 68 分鐘）：閱讀助手的服務（準備、預覽、執行、解析）、共用的提示詞框架與後處理、語言偵測；偏離規格 7 處（翻譯不送引文、建議回覆只送最近的郵件、擷取待辦由程式合併、提問的無效引用保留並列出、只有整串監看新郵件等），整合時一併寫入規格。
- ~03:3x 整合 P10-06（`1e2d62f`；Presentation 2,486、架構 56、WebView AI 設定 2、MailDatabaseTests 2）與 P10-05（`645543e`；註冊閱讀助手的服務；已知模型的預設輸出上限 64,000 → 16,000；Infrastructure AI 869、Core AI 242、Presentation AI 114、架構 56）；規格補充（`8528f3a`）；決定閱讀助手的「稍後處理到期限」改為開啟既有的時間選擇器，不經 AI 提案（提案的執行會以助手的信箱授權再檢查）。派 P10-07、P10-13（基準 `8528f3a`）。
- ~04:0x A01、A02、A03、A05、A06、A07 對應到已整合的測試（`021257c`）。P10-12 回報（約 59 分鐘）並整合（`506c5d3`）：代理迴圈、助手的工作區、授權編輯元件；外殼三個檔案衝突兩邊保留；「設定 AI」接到 AI 管理視窗。Presentation 2,521、Infrastructure AI 895、Core AI 251、架構 57、MailDatabaseTests 2 通過。規格：每次確認改為每個問題一次（閘道的工作階段一個問題一個）。派 P10-15（基準 `506c5d3`；另加入 AI 管理視窗的「助手的信箱存取」分頁）。
- ~04:3x P10-16 的一部分：探測使用者提供的本機模型（只送固定文字）：模型清單、串流、json_schema、工具呼叫、用量都可用；新增明確執行的煙霧測試 `LocalModelSmokeTests`（端點資訊在存放庫外、沒有時略過），對真實模型兩個都通過：連線測試與模型清單；詢問信箱以合成郵件找到並引用正確的討論串，夾帶指令的郵件沒有任何副作用（`bb75b30`）。
- ~05:0x P10-13 回報（約 63 分鐘）並整合（`3eab994`，無衝突）：註冊轉換服務。Presentation 2,539、DesignSystem 搜尋 44、Infrastructure AI 935、架構 57、MailDatabaseTests 2 通過。規格 11.13 補充（自動修正也算錯誤、`in:` 不驗證資料夾、說明列）；閘道的文件註解修正。派 P10-08（基準 `3eab994`）。
- ~05:4x P10-07 回報（約 83 分鐘）並整合（`298791f`）：閱讀助手的面板、受限 Markdown 元件（自寫的最小解析器，不加套件）、精簡卡片、翻譯提示、放進回覆草稿、稍後處理開啟既有的選擇器；主視窗、外殼與命令綁定測試與詢問信箱衝突，兩邊保留。Presentation 2,583、DesignSystem 1,155、WebView 13、架構 57、MailDatabaseTests 2 通過。派 P10-14（基準 `298791f`）。
- 詢問信箱的回答改以閱讀助手的受限 Markdown 元件呈現，`t:`／`m:` 引用成為標籤（`bf07474`；Presentation 詢問信箱 35、架構 57）；畫面的實際呈現留給 P10-16 的端對端旅程。
- ~06:4x P10-15 回報（約 82 分鐘）並整合（`6563e4e`）：MCP 伺服器、`--mcp-stdio`、三個 AI 管理視窗分頁；外殼註冊衝突兩邊保留；第三方聲明。影響：Infrastructure 參考 ASP.NET Core 共用框架（接受，記入 ADR-0019 的影響，發行版自足式部署）。Infrastructure MCP 64、AI 935、Presentation 2,620、架構 58、WebView 6、E2E（含官方 SDK 用戶端經標準輸入輸出模式啟動真正的執行檔）19 通過。規格 11.15 補充。派 P10-09（基準 `6563e4e`）。
- P10-16 的一部分：MCP 的紅隊情境測試 `McpRedTeamTests`（官方 SDK 用戶端經 HTTP 重播被誘導的呼叫：刪除沒有工具、排除的資料夾與其他帳號與不存在相同、移到排除的垃圾桶被擋、寄給攻擊者只是提案、沒有任何操作、9 次呼叫都在稽核中且不含郵件內容），通過。
- ~07:3x P10-14 回報（約 78 分鐘）並整合（`9f88d38`，無衝突）：註冊智慧整理與介面。Infrastructure AI 975、結構與移轉 21、Presentation 2,645、DesignSystem 1,160、架構 60、Integration 2、MailDatabaseTests 2 通過。規格 11.14 補充（模型的選擇、背景不詢問同意、預算停止後不補、失敗不重試）。
- ~08:0x 用量上限：停止 P10-08（`ebc5f39`，未提交 4）與 P10-09（`470a625`，未提交 3），狀態記在計畫的 Next Step；恢復時派新的 Subagent 接手同一個 worktree。
- 12-07 新的 session（使用者「完成 phase 10」）：派新的 Subagent 接手 P10-08（worktree `agent-a8a6426fd1b5be3d0`，`ebc5f39` 加未提交的撰寫面板）與 P10-09（worktree `agent-a2634aae257c0332b`，`470a625` 加未提交的測試）；草稿範圍的自訂動作接到撰寫助手留到兩邊整合之後。Main 同時進行 P10-16 不衝突的部分。
- P10-16（Main）：閱讀助手的五種請求與智慧整理的背景請求在郵件夾帶「洩漏金鑰、寄信、刪除」的指令時都沒有工具定義、指令只在圍欄中、沒有任何操作（新增兩個測試，Infrastructure 18 通過）；J06 端對端旅程 `AiAssistantJourneyTests`（本機假端點、檢視將送出的內容、摘要、切換討論串、關閉），過程中發現並修正：預覽的端點只有主機 → 改為來源加路徑（四個畫面，Presentation 71 通過）；`PreviewContent` 與 `Result` 的識別碼不在 UI Automation 樹中、`Select()` 在已有選取時形成多選（記入 findings）。Build、Format、架構 60 通過，`1ba87b2`。
- P10-09 接手的 Subagent 回報（約 26 分鐘）並整合（`6ad941e`）：AI 管理視窗分頁順序的衝突（智慧整理與自訂動作都用 250 → 自訂動作 230）；桌面程式註冊 `AddAiCustomActions`、`AddAiCustomActionsInterface`；它修正了刪除選取的自訂動作時誤報「已不存在」。Build、Format、架構 65、Core AI 282、Presentation AI 272、Infrastructure AI 1,005（2 個明確執行的略過）、WebView 閱讀助手 3、E2E（J06 與資料庫）3 通過。規格 11.10 補充長度上限與快取鍵。
- P10-08 接手的 Subagent 回報（約 36 分鐘）並整合（`a008b36`）：外殼註冊的衝突（撰寫助手、自訂動作、智慧整理並存）；撰寫助手預覽的端點也改為來源加路徑。Build、Format、Web（vitest 與 WebView）、架構 71、Presentation（AI、撰寫、命令、外殼）855、Core 595、Infrastructure 1,050 通過。派新的 Subagent（獨立 worktree，基準 `a008b36`）把草稿範圍的自訂動作接到撰寫助手。
- P10-16（Main）：撰寫助手的端對端旅程（內嵌回覆、AI 選單依指示起草、檢視、產生、採用、保存；`6d6b3ed`），撰寫工具列的「AI」按鈕補上自動化識別碼與名稱；第一次執行時回覆在閱讀區載入中按下而沒有開啟撰寫區（記入 findings），之後兩個旅程都通過。A01、A08 對應到測試，紅隊驗證紀錄補上撰寫助手，Phase 10 Handoff 草稿（`da51967`）。派文件同步的 Subagent（`medium`，獨立 worktree，基準 `da51967`）。真實的本機模型重跑 `LocalModelSmokeTests` 2 個通過。
- 文件同步的 Subagent 回報（約 3 分鐘）並整合（`1366287`）：變更紀錄 10 條、功能矩陣 F27、F38 ～ F41、測試文件的假端點與本機模型命令；供應者矩陣只有郵件供應者，不改。Main 補上變更紀錄的開發基礎、F37 更正為 Phase 8 完成（`5aa2cac`）。
- 草稿範圍自訂動作的接線 Subagent 回報（約 21 分鐘）並整合（`c9dbc86`，無衝突）：`RunCustomAsync`、`AiComposeMode.Custom`、建議回覆的選擇、AI 選單的「自訂動作」子選單。Build、Format、架構 72、Presentation（AI、撰寫）595、E2E（J06 兩個旅程）2 通過。
- 08:54 完整檢查開始（`-Check Build,Format,Test,Web,Integration,E2E`，沒有 Subagent）。
- 09:32 完整檢查結束：架構 72、Core 2,043、DesignSystem 1,160、Infrastructure 4,871（13 略過）、Presentation 2,712、Integration 499、E2E 92（11 略過）通過；Web 的 WebView 有 2 個時序相依的失敗（撰寫主機卸載前頁面已回覆；閱讀頁主機自己的圖示請求），單獨執行通過，分析後修正測試（`7e9d715`），重跑 `-Check Build,Format,Web` 通過（vitest 584、WebView 447）。
- 09:45 **Phase 10 完成**：Handoff 填入驗收與完成時間；計畫中的 Phase 10 收合，完整內容搬到 `archive/task_plan-phase-10.md`；P10-18 的結果回填 Phase 7 的 Handoff、`docs/TESTING.md` 的 M12 與功能矩陣 F11。授權範圍（到 Phase 10）結束，停止並向使用者提出需要前景的實測與彙整的事項。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 12-06 23:55 | P10-18 的驅動腳本對收件者輸入呼叫 ValuePattern：Unsupported Pattern | 1 | 收件者輸入沒有暴露給 UI Automation；改走回覆寄給自己的郵件並加上收件者的安全檢查 |

## Session: 2026-12-07 使用者在場的實測

### Actions Taken

- 午前（使用者在場）：載入專案狀態；在背景建置。審查 Phase 7 ～ 10 的 18 張截圖，使用者決定修正三項（預覽左右對齊、摘要卡片的「先前的結果」、矮視窗中撰寫助手面板太矮），細節在 findings 的「使用者在場的實測」。
- 10:01 ～ 10:10 明確執行的前景測試（使用者讓出前景、輸入法切到英文）：WebView 按鍵 1 通過；E2E 11 個中 7 通過、3 失敗（資料夾管理與 C03 是 Phase 7 ～ 10 加入項目後的過時預期；J01 是測試在 F6 之後太快送出按鍵）、J03 鍵盤搜尋因無法取得前景而未驗證。
- 修正三項截圖問題與兩個過時預期（`a1e80c9`）：WPF-UI 的文字框依 HorizontalContentAlignment=Stretch 左右對齊，入口字典以 `DefaultTextBoxStyle` 為基礎明確靠左（量測字元位置的測試，沒有修正時失敗）；摘要卡片在面板剛完成時只稱「AI 摘要」；內嵌撰寫區在撰寫助手開啟時放大、關閉時恢復。Build、Format、DesignSystem 1,161、Presentation 閱讀助手 38、E2E（AI 旅程 2、啟動、資料庫）通過，重拍的截圖確認。
- 手動實測（合成資料 2,000 封的隔離設定檔 `artifacts/profiles/manual-1207`）：注音、倉頡、Excel 貼上、回覆的競態、J01 鍵盤路徑都正常；頂端搜尋欄無法用滑鼠點選。
- 搜尋欄：以 `WM_NCHITTEST` 確認滑鼠在搜尋欄上回答 HTCAPTION；WPF 的訊息攔截不論何時加入都收不到（WPF-UI 在視窗程序層級回答），改以第一次繪製之後的 `SetWindowSubclass`（`7f924f2`）。新增 `TitleBarHitTestTests`（不需要前景，修正前失敗）。Build、Format、E2E（啟動、主機、資料庫、外殼啟動、搜尋旅程、點擊測試）24 通過；使用者以滑鼠與注音、倉頡確認。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 12-07 10:3x | 靠左的樣式放在 `TextInputs.xaml` 並以 `{x:Type TextBox}` 為基礎，文字框失去 WPF-UI 的內距 | 1 | 改放在入口字典，以 WPF-UI 的具名樣式 `DefaultTextBoxStyle` 為基礎；測試加上內距的檢查 |
| 12-07 10:4x | 以 `HwndSource.AddHook` 讓搜尋欄回答一般區域沒有作用（委派被回收、加入的時機都試過） | 3 | 沙盒重現後確認 WPF-UI 在視窗程序層級回答；改用 `SetWindowSubclass` |

## Session: 2026-12-07 Phase 11

### Actions Taken

- 11:18 使用者「開始 phase 11」：授權範圍改為 Phase 11（完成後停止），執行條件沿用 Phase 10；真實帳號寫入未授權；不改使用者電腦的系統設定（預設郵件程式、開機啟動、`mailto:` 註冊），實機走查在 Phase 11 完成後、使用者在場時進行。計畫：Phase 11 設為進行中、記錄開始時間；重新 attest。
- 11:2x ～ 11:40 P11-01 設計定稿的第一部分：讀 Legacy 研究報告 05（設定全集、視窗模型、系統整合、結論）、規格第 1 章與 2.9、既有的啟動、單一執行個體、設定儲存、AI 管理視窗的分頁註冊；派背景的研究 Subagent 盤點現有設定並起草 Legacy 設定鍵的對照表（只寫 `research/settings-inventory.md`）。規格第 13、14 章、ADR-0020（Windows 整合、多視窗與本機封存：WinRT 通知只在執行中處理、結束時清除；H.NotifyIcon.Wpf；註冊只在使用者操作時；本機封存是獨立的帳號種類）、ADR-0021（設定中心、診斷、備份、還原到分離的設定檔與持久的還原後暫停、`--restart-after`）；共用契約（設定中心的頁面、`IRestoreHold`、`IApplicationRestart`、`IMessageFileViewer`、`RestoredDatabasePreparation.Apply` 的空本體）；Build、Format、架構 72 通過，`855e3d7`。
- 決定：P11-11 拆成 P11-11a（備份檔與還原管線）與 P11-11b（還原後的暫停：資料表、閘門、各元件的檢查、核對頁），兩者以 Main 的契約平行進行，都是 `max`。理由：單一 Subagent 的範圍過大（預估超過 2.5 小時），而且兩者的介面只有「還原管線呼叫準備步驟」一處。
- 11:40 派 P11-11a、P11-11b（基準 `855e3d7`）；研究的 Subagent 仍在執行，P11-04 等它結束再派（同時最多 3 個）。
- 11:47 研究回報（約 22 分鐘）：19 個區段、Legacy 94 個設定鍵與 52 項介面功能逐項對照；指出規格的兩處不一致（逐帳號通知的存放、視窗位置的區段）、44／45 個鍵的數字、許多設定沒有介面、設定中心必須經由各區段的擁有者服務讀寫（多數區段有快取，直接寫檔不會生效）。處理：對照表整理為 `docs/notes/legacy-settings-mapping.md`（必須保留而捨棄的項目寫明理由，拼字檢查改為 Phase 11 新增），規格修正；釘選 H.NotifyIcon.Wpf 2.4.1 並加入桌面程式、第三方聲明；P11-07（`max`）、P11-10 的任務說明；`a405cc3`。P11-01 完成。
- 11:48 派 P11-04（基準 `a405cc3`）。計畫：勾選 P11-01、記錄拆分與 Effort 的決定，重新 attest。
- 11:5x P11-05、P11-06、P11-08a、P11-08b、P11-09、P11-12 的任務說明（`be4e85b`、`44a4873`）；草稿卡片 J01 的鍵盤測試在切到閱讀區之後等焦點落在第一張卡片（前景重跑待使用者在場）。
- 11:55 使用者「授權真實帳號寫入」：新增 P11-15（Main，Gmail 驗證設定檔）；範圍比照 P10-18：只寄給帳號自己、只操作驗證中建立的測試郵件，不動既有的真實郵件；OAuth 重新登入在使用者在場時。Subagent 仍只用測試伺服器。
- 12:4x P11-04 回報（約 51 分鐘）並整合（無衝突）：啟動參數與路由、`mailto:` 新信載入後立即保存（對照組證明不保存時內文是空的）、預設郵件程式（測試根位置的登錄）、`--unregister`、`--restart-after`、應用程式識別、非預設設定檔的視窗標題。接受的偏離：`--unregister` 可以與 `--unattended` 並用、路徑更新只在註冊屬於目前的設定檔時（規格 13.2、13.4 更新）；範圍外的最小修改（主視窗標題列繫結視窗標題、`AppLaunchTests` 的標題斷言）接受。Main 補上閱讀區的 `mailto:` 連結也載入後立即保存（`c0b437b`）。Build、Format、架構 72、Presentation 2,797、登錄 16（1 個明確執行的略過）、E2E（啟動、資料庫、L01、L02、`--unregister`）7 通過。派 P11-07（基準 `c0b437b`）；P11-02、P11-03 的任務說明依 P11-04 的實際介面撰寫。
- 13:24 使用者指示「subagent 執行完成後，儲存狀態，暫停」：不再派新的 Subagent；建立 `handoffs/pause-2026-12-07.md`，P11-11a、P11-11b、P11-07 完成時把回報保存在那裡、分支不整合。
- 13:35 P11-11a 回報（約 113 分鐘，`c42530d`）：保存在暫停交接檔，未整合。
- 13:39 P11-11b 回報（約 116 分鐘，`5239197`）：保存在暫停交接檔，未整合；它也處理了 P11-11a 指出的 MCP 權杖問題。
- 15:1x 使用者指示「暫停目前工作，狀態存檔，下次由全新的 session 繼續未完成的 worktree」：通知 P11-07 停下並回報狀態（約 153 分鐘）。它停在 Desktop 的郵件檔視窗之前：HEAD `e66ef9a`（6 個 commit：移轉、匯入、操作分流、匯出、上傳），EML 檢視、原始郵件、命令與選單已完成但未提交（未跑 format 與架構測試）；未做 Desktop 視窗與 `AddLocalArchiveInterface()`、WebView 零請求測試、驗收 2 的整合測試、E2E 類別。狀態與接手步驟寫進暫停交接檔；三個分支都未整合，暫停。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|

## Session: 2026-12-07 Phase 11 繼續（新的 session）

### Actions Taken

- 載入專案狀態：暫停交接檔與 worktree 的狀態一致（P11-07 HEAD `e66ef9a` 加未提交的修改；P11-11a `c42530d`、P11-11b `5239197` 乾淨）。
- 派新的 Subagent（`max`）接手 P11-07 的 worktree（不重設、不還原未提交的修改；Desktop 視窗、WebView 零請求、驗收 2 的整合測試、E2E 類別、最終驗證）。
- 整合 P11-11a（`86ce938`，`Program.cs` 與 P11-04 的文字衝突：保留 P11-04 的 `Run` 簽章，在其前呼叫換入）、P11-11b（`a961a98`，無衝突）；新增註解掃描沒有文件或編號引用。`AddShell` 接上 `AddBackup()`、`AddRestoreReviewInterface(options)`、`AddBackupInterface(options)`；SyncCli 的 `--until-idle` 遇到 `RestoreHeld` 視為失敗。
- M18 的整合測試 `RestoreTwiceDovecotTests`：原來的設定檔留有待執行的旗標與搬移、待上傳的草稿、待送出與排程中的寄送、規則與啟用 MCP 的設定，以產品的 `BackupService` 備份、`RestoreService` 還原到兩個新資料夾；兩個還原的設定檔同時啟動同步、寄送與規則，兩輪同步的時間加各自重新啟動一次之後，IMAP 沒有任何命令、伺服器沒有變化、SMTP 0 封；寄送都是需要處理（還原）、操作仍在等待；設定檔逐位元組相同、機密不在還原的資料夾。對照組（準備步驟換成什麼都不做）失敗於「Synced 而不是 RestoreHeld」。為此 `SyncHarness` 加上開啟既有設定檔的 `OpenAsync`、`RestoreHarness` 加上 `OpenRestoredAsync`。
- 規格依兩份回報更新：14.7 第 3 點（`manifest.sha256`、清單中的盤點資料）、14.8 第 1、2、5、6、7 點（目標位置、空資料夾失敗時只移除寫入的項目、`secrets/` 也移走、換入前再確認、換入結果的通知列、提交中可能已寄出、刪除等待評估的規則紀錄、暫停期間「沒有在同步」、開啟是返回草稿、全部捨棄含暫停期間的操作、智慧整理不過濾）。決定記在計畫的 Decisions。
- 驗證：Build、Format 通過；架構 72、Core（Sending、Accounts、Restore、Backup）245、Presentation 2,910、Infrastructure（Backup、Restore、Mcp）160 中 159（`McpHttpHostTests` 的過大本文測試收到連線重設，`McpHttpHost` 這次沒有改動，單獨重跑 36 個全部通過：伺服器拒絕後關閉連線與客戶端仍在送出的競態）、移轉與 schema 75、Integration（Restore）3、SyncCli 11、E2E（`AppLaunchTests`、`MailDatabaseTests`）4（第一次 1 個失敗：等不存在的視窗 3 秒時診斷要求真正的主視窗已出現，P11-07 的接手者同時建置與測試；單獨重跑與再一次的完整執行都通過）。

- 派 P11-02、P11-03（基準 `b03307a`，各自的 worktree）；與 P11-07 的接手者合計 3 個。
- 待寄匣對還原的項目按「立即寄送」先確認可能重複寄送（比照還原核對頁；排程中的立即寄送不確認）。Presentation 待寄匣 88、架構 72 通過。
- MCP：還原的設定檔缺少權杖時的失敗原因改為獨立的 `McpServerFailure.TokenNotRestored`，設定頁說明「由備份還原，權杖是機密不在備份中」（原本與「可能由另一位 Windows 使用者建立」共用）；重新產生後同樣重新啟動。Infrastructure（Mcp、Restore）105、Presentation（Ai.Access）35、架構 72 通過。
- 使用者指示「5 小時用量快到了，P11-03、P11-02 儲存狀態後先暫停，P11-07 繼續」：通知 P11-02、P11-03 能建置的段落以 `wip` 提交、其餘保持未提交，回報狀態後結束；回報保存在 `handoffs/pause-2026-12-07.md`。P11-07 照常進行，回報後整合。暫停期間不派新的 Subagent。
- P11-02 停下（約 19 分鐘，沒有提交：建置差 4 個錯誤，新檔未追蹤）、P11-03 停下（約 22 分鐘，`6550736` 的 wip、工作樹乾淨；`IApplicationShutdown` 尚未註冊，啟動會失敗）。兩個 worktree 都 `git worktree lock`；狀態與接手步驟寫進暫停交接檔。P11-07 繼續。
- P11-07 的接手者在最後驗證時遇到用量上限（Infrastructure 2,743 已通過，正要跑 Integration 的相關命名空間）。使用者指示「繼續，避免太快消耗用量，三個未完成的工作自行判斷順序依序執行」：順序 P11-07（以 SendMessage 喚醒原 Subagent，沿用它的上下文）→ 整合 → P11-03（共用的結束流程與 `Program`、`MainWindow` 是 P11-02 移除通知的基礎）→ 整合 → P11-02 → 整合；一次只跑一個 Subagent。
- P11-07 喚醒後完成（`e492172`，共 10 個 commit；Build、Format、架構 72、Core 2,087、Presentation 2,841、Infrastructure 相關 2,743、Integration 相關 88、`MessageFilePolicyTests` 1 通過）。整合 `a6fbcca`：`0021` 以 P11-07 的正式指令稿取代佔位檔；`MailSyncSupervisor` 的衝突合併（解除暫停時啟動帳號的查詢也只取有伺服器的帳號）；`StorageSchemaTests` 的資料表清單合併；`AddShell` 接上 `AddLocalArchive()`、`AddLocalArchiveInterface()`；`ShellContext.Start` 啟動本機封存的命令並接到命令可用性；`ShellCommandContext` 串上它的不可用原因；`LocalArchiveMessageCounter` 實作並登錄 `ILocalArchiveMessageCounter`（新測試）。上傳是寄出類工作，執行者在暫停中整批略過寄出類工作，閘門已涵蓋（只補註解）。掃描新增的註解沒有文件或編號引用，也沒有可疑的網路、行程或登錄呼叫。驗證：架構 72、Core 2,091、Presentation 2,958、Infrastructure（Backup、Restore、LocalArchive、Export、Sync、Operations、Mcp）592、移轉 21、Integration（Restore、LocalArchive）9、E2E（啟動、資料庫）4。規格 13.12 補上上傳不進操作日誌而不可復原、永久刪除的檔案下次啟動才清除、沒有「檔案」選單。
- P11-07 的已知限制（待 P11-13 或之後）：郵件檔視窗的「匯入」「另存」結果以主視窗的短暫通知呈現，主視窗在後面時看不到；範例資料模式下開啟 EML 檔、匯入 EML、匯出資料夾不做任何事也不說明；`0021` 以 `writable_schema` 文字取代放寬 NOT NULL，取代目標不符時會靜默失效（由 `LocalArchiveSchemaTests` 涵蓋）；卡片與資料夾右鍵選單多了項目，斷言選單內容的端對端可能要更新。
- 把主分支（`a4e0787`）併入 P11-03 的工作分支（`b509ad7`，無衝突），派新的 Subagent（`high`）在該 worktree 接手 P11-03；Main 決定 `ApplicationHostTests` 的損毀設定檔測試改為斷言關閉主視窗後程序仍在執行。
- P11-03 的接手者完成（約 30 分鐘，`cb60ea8`、`a2eb5e1`、`4da85dc`）：先補上 `IApplicationShutdown` 的註冊；`AddTrayAndStartup()`、`TrayShell`（主視窗關閉交給系統匣）、`TrayIconHost`、設定頁的檢視、`UnreadBadge`、`JumpListSetup`；`MainWindow` 縮到系統匣、`Program` 的 `OnExplicitShutdown`、`--background`、`application.Run()`；`LaunchRouting` 改由容器建立；`ApplicationRestart` 改為 public 並可注入啟動新程序；端對端的設定檔預設「關閉主視窗時結束」。它回報 Build、Format、架構 72、Presentation Tray 26、WebView 登錄與重新啟動 28 通過。整合 `32a3d49`（無衝突；註解沒有文件引用；登錄的寫入都經過可指定根位置的介面）。驗證：架構 72、Presentation 2,984、WebView 28、E2E（啟動、資料庫、主機）17、系統匣的端對端 2（縮到系統匣仍執行、`--background` 不顯示主視窗）通過；第二次啟動帶回主視窗的端對端會搶前景，留到使用者在場。規格 13.6、13.7 補上關閉圖示時叫回主視窗與徽章說明文字的位置。睡眠喚醒經判讀沒有缺口（`SystemEvents` 與視窗可見性無關），未實機驗證。
- P11-02 的 worktree 快轉到 `c1f0c79`（前任的新檔仍未追蹤），派新的 Subagent（`high`）接手；這次由它自己接上外殼（`AddShell`、notifier 的啟動與結束時移除、`INotificationNavigation`），並排除本機封存與還原後暫停期間的通知。
- P11-02 的接手者完成（約 32 分鐘，`b6ea6aa`、`9e79bd6`；它自己接上 `AddShell` 與 `Program`）。整合（無衝突；註解沒有文件引用）。Main 的兩個修正：（1）`Program` 中 notifier 的 `using` 要到方法結束（主機停止與釋放儲存之後）才釋放，改為訊息迴圈結束就 `Dispose()`；（2）**啟動失敗**：`StorageNewMailWatch` 同時是寫入者的交易參與者，建構時又取得 `IChangeSetFeed`（就是寫入者），形成循環相依，應用程式啟動即以結束代碼 1 離開（E2E 17 個中 11 個失敗）；改為傳入取得變更集的委派，第一次訂閱 `Changed` 時才訂閱。驗證：架構 72、Core 2,091、Presentation 3,039、Infrastructure（Notifications、Operations、LocalArchive）229、WebView 登錄 31、E2E（啟動、資料庫、主機）17 通過。三個設計決定記在計畫的 Decisions。
- 使用者指示「P11-02 完成整合後，暫停」：沒有執行中的 Subagent，Phase 11 暫停；繼續時的步驟寫在計畫的 Next Step。
- 使用者指示「加入圖示檔」：新增 `scripts/New-AppIcon.ps1`（WPF 向量繪製、10 個尺寸、PNG 存入 ICO，輸出確定）與產生的 `src/MailDesk.Desktop/Assets/MailDesk.ico`；桌面程式設定 `ApplicationIcon`，並把同一個檔案複製到執行檔旁（通知中心的應用程式識別註冊會寫入 `IconUri`）。確認：執行檔取出的圖示正確、16 與 256 像素的預覽清楚、`.ico` 在 `.gitattributes` 中是二進位檔；建置、架構 72、WebView 登錄 31、E2E（啟動、主機）15 通過。
### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 12-07 21:0x | P11-02 整合後應用程式啟動即結束：`StorageWriter` 的循環相依（交易參與者在建構時取得變更集） | 1 | 變更集改為第一次訂閱時才以委派取得 |

## Session: 2026-12-07 22:18 Phase 11 繼續（使用者「完成 phase 11 後暫停」）

### Actions Taken

- 載入專案狀態：沒有執行中的 Subagent；工作樹只有 `.gate_last_progress` 與使用者未追蹤的 `CLAUDE.md`。剩下 P11-10、P11-06、P11-05、P11-09、P11-12、P11-08a、P11-08b（一次一個 Subagent），Main 的 P11-15、P11-13、P11-14。
- 共同規則改為「一次只有一個 Subagent、只跑受影響的測試」；P11-10 的說明補上本機封存帳號、`RestoreHeld`、Phase 10 與 11 新增的設定區段、最近結果的 Core 介面。
- 派 P11-10（`medium`）。
- 使用者指示「修改為一次最多跑三個 subagent」：共同規則恢復為最多三個；P11-06、P11-12 與執行中的 P11-10 目錄不重疊，平行派出；P11-05 等 P11-06、P11-09 等 P11-10 與 P11-12、P11-08a／b 最後。
- P11-15 第 1 步的準備：驗證設定檔備份到驗證資料夾的 `profile-before-p11-15-20261207-2227`；建置桌面程式與 SyncCli（HEAD `37f3263`）。
- **P11-15 第 1 步完成（22:36 ～ 22:51，真實 Gmail）**：測試 EML 以啟動參數開啟、匯入本機封存、上傳到全部郵件：伺服器恰好一封（APPEND，UID 262019）；把上傳列改回附加中再啟動，以 Message-ID 核對找到既有副本、沒有再附加（記錄 `appended: false`）；每一步都以 `SyncCli sync` 加 `verify`（唯讀逐資料夾比對伺服器）確認一致；最後把測試郵件移到垃圾桶，本機封存副本保留。`0021` 在真實設定檔上的 NOT NULL 放寬生效、`quick_check` ok。細節與狀態檔在驗證資料夾的 `p11-15`。改為上傳到全部郵件而不是新建的測試標籤：建立標籤要用右鍵選單（鍵盤或滑鼠），使用者不在場；全部郵件不套用任何既有標籤。
- 走查發現並修正：上傳目的地清單的項目在 UI Automation 的名稱是資料物件的型別文字（螢幕助讀會念出 `UploadDestination { … }`）→ `ItemContainerStyle` 設定「資料夾, 帳號」的名稱，實際開啟確認。命令選擇區的清單項目有同樣的問題（留給 Phase 12 的無障礙驗收）。上傳命令只在命令選擇區與卡片的右鍵選單，命令選擇區只能以 Enter 或按兩下執行：Enter 以 PostMessage 送到在前景的 MailDesk 主視窗（使用者已閒置 8 分鐘）。
- 執行期間有新郵件觸發了一則真實的系統通知（測試根位置下出現通知的應用程式識別；真正的登錄位置沒有寫入）。之後的實帳執行先在設定檔關閉通知。
- **整合 P11-10**（約 51 分鐘，`0e44d55`；4 個 commit，無衝突）：`AddShell` 接上 `AddDiagnosticsInterface(options)`（含 `AddDiagnostics()`）；`Program` 的日誌改以 `LoggingLevelSwitch` 建立（詳細記錄的層級開關）。掃描新增的註解沒有文件或編號引用，沒有新的網路、行程或登錄呼叫。規格 1.5 第 3 點補上詳細記錄的例外。它假設的頁面識別碼：`accounts`（P11-08b）、`storage` 與項目 `rebuildIndex`（P11-12）、既有的 `restoreReview`、`restore`（項目 `file`）。最近結果的介面 `IHealthCheckResults`（`Latest`、`Changed`），項目文字以 `DiagnosticsText`、動作以 `HealthActionTargets.For` 取得；範例資料時不登錄。協定層級的詳細記錄沒有做（同步與寄送沒有逐命令記錄）；瀏覽器元件的最低版本自訂為 158.0.4370.0。驗證：Build、Format、架構 72、Infrastructure Diagnostics 39、日誌 26、Presentation Diagnostics 21、Integration `VerboseLoggingHostTests` 1；E2E（啟動、資料庫、主機）17：第一次 1 個失敗（另外兩個 Subagent 同時建置與測試；沒有留下失敗的名稱），第二、三次全部通過，判斷是負載下的偶發，在完整檢查時觀察。
- **整合 P11-12**（約 75 分鐘，`0aa3754`；無衝突）：`AddShell` 的非範例資料分支接上 `AddMaintenance()`（在 `AddBackup()` 之後），外觀層接上 `AddMaintenanceInterface(options)`。接受它的範圍外修改：`AccountUseCases` 在還原後暫停期間移除帳號不撤銷 OAuth 授權（撤銷要連線）。命令識別碼是 `folder.removeAccount`（帳號節點選單）。給 P11-09 的「索引需要重建」：`ISearchIndexRebuild`（`Status.State == NeedsRebuild`、`Changed`）；給 P11-08b：`AccountRemovalFlow.RunAsync(account, confirmations, ct)`。規格 14.6 依實作更新：AI 結果快取與全文索引在資料庫內、重建時先清空索引所以期間的結果只含已重寫的郵件、稍後處理的排程由移除流程刪除、暫停期間不撤銷授權。驗證：Build、Format、架構 72、Core 2,091、Presentation 3,078、Infrastructure（Maintenance 28、Accounts 73、Ai.Triage 與 Ai.Access 218）、Integration（Accounts 14、`ClearDownloadedContentDovecotTests` 1）、E2E（啟動、資料庫、主機）17 通過。### Errors
- **合併 P11-06**（約 104 分鐘，`34b693a`，無衝突；它自己接上 `AddReadingPrinting`、`AddAttachmentText`、`AddAttachmentPreview`）：列印文件以閱讀區當下的框架內容產生、每封郵件在自己的宣告式影子根中；列印主機與 PDF 預覽共用沙箱政策；Ctrl+P（兩個範本原本都沒有綁定）；預覽暫存在 `temp/preview`（啟動時只清它）。限制：系統列印對話框不回報列印或取消，取消無法通知；引文的暫時展開狀態主機收不到，列印依預設摺疊；郵件檔附件的字元集只能偵測（`AttachmentInfo` 沒有字元集）。檢查：Build、Format、架構 72、Core 2,091、Presentation 3,138、WebView Printing 5（1 個明確執行的列印對話框略過）、Preview 13、`ReaderPageTests` 29、E2E 煙霧 17 通過；`-Check Web` 失敗（npm 與 WebView 全專案；它回報 11 個像素測試在基準上就失敗），與 P11-09 一起重跑辨認。
- **合併 P11-09**（約 56 分鐘，`43e652b`，無衝突）：Main 接上三個接點——`AddShell` 的 `AddAttentionCenter()`；`Program` 在外殼接上之後 `GetService<AttentionShell>()?.Start()`、訊息迴圈結束時與通知一樣先 `Dispose()`；新增轉接器 `SearchIndexRebuildSignal`（P11-12 的 `ISearchIndexRebuild` → `ISearchIndexRebuildSignal`，非範例資料時登錄）與它的測試。決定：設定檔改用預設值時啟動的通知列與中心的項目兩者都保留（通知列是當下的回饋，中心的項目持續到使用者處理或略過）；錯過的稍後處理沒有來源（`ISnoozeService` 沒有延遲喚回的介面），留給之後；規格的命令表補 `attention.open` 與連線錯誤 30 分鐘的起算點留到文件同步。
- **P11-06／P11-09 整合的檢查與修正**：架構 72、Presentation 3,207、WebView 全專案 507 中 12 個失敗——11 個是 WebRegion 的像素測試（擷取全黑；P11-06 回報在基準上同樣失敗，深夜螢幕狀態造成，留到完整檢查與使用者在場時）、1 個 `StandaloneReaderPolicyTests`（郵件框架零請求的檢查收到閱讀頁自己網域的 `favicon.ico`，已被拒絕 403、遠端請求與連線為 0；單獨重跑 5 個全部通過，判斷是瀏覽器要求 favicon 的時序造成的偶發）。**E2E 3 個失敗是產品錯誤**：程式以未處理的例外結束——P11-12 以主機服務在 `host.Start()` 時綁定「移除帳號」命令，連帶在介面同步內容裝上之前建立了單一實例的 `ToastService`（建構時擷取同步內容），之後短暫通知到期時在執行緒集區上改動介面。修正：移除那個主機服務，改在 `Program` 接上外殼、裝上介面同步內容之後才 `Bind`。修正後 E2E（需要處理中心 N01、活動明細 2、啟動、資料庫、主機）20 個全部通過。教訓：會在建構時擷取同步內容的介面服務不能被主機服務提前建立；整合時要跑會出現短暫通知的旅程，啟動煙霧抓不到。| Timestamp | Error | Attempt | Resolution |
- **整合 P11-05**（約 50 分鐘，`51be30a`，無衝突；它自己在 `AddShell` 加了 `AddSecondaryWindows()`、刪除 `AuxiliaryWindow`、各獨立視窗改用 `SecondaryWindows.Attach(window, kind, opener)`）：郵件檔視窗歸閱讀類（同一個 `StandaloneReaderWindow`）；對話框以擁有者置中、不記憶位置；主視窗維持原本的 `window` 區段。接受它的兩個額外條件：只有關閉的視窗當時是作用中的視窗才搬動焦點、最小化的視窗不啟用。規格 5.15 第 5 點的錯開改為依 13.9（原本「錯開 8 次後回到原位」與 13.9 衝突）。檢查：Build、Format、架構 72、Presentation 3,241、WebView（`SingleCoordinatorTests` 4、ReaderHosting 110）、E2E 21 中 W01 失敗於最後檢查設定檔的寫法（區段在 `sections` 之下，測試在根層找）——行為本身（重新開啟回到原位）已通過；修正測試後 W01、W02 通過。未驗證：混合 DPI 的兩台螢幕（這台電腦只有一台）。|-----------|-------|---------|------------|
- **整合 P11-08b**（約 63 分鐘，`9ace45d`，無衝突）：`AddShell` 接上 `AddAccountsSettings(options)`（在移除帳號的流程之後；它沒有新增主機服務）。帳號項目識別碼 `account-<識別碼>`（`AccountsSettingsPage.ItemFor`）；設定中心的頁面契約不把項目識別碼交給頁面，所以 `Open` 只捲動到那一列，要選取並展開用 `AccountSettingsLink.Show(account, focus)`。需要處理中心的帳號項目經 `SyncStatusViewModel.Execute` → 新的 `AccountStatusActions`，四個帳號命令都導向實際流程；Main 讓健康檢查頁的帳號動作捲動到那個帳號（測試已更新）。接受的偏離：帳號頁開啟智慧整理轉到 AI 管理視窗（那裡有外傳同意），只能直接關閉；本機封存的識別色沒有入口可以改（記入後續）。新增 `ReplacesAccount`：重新設定時直接取代那個帳號的連線設定，不再因為主機改變而多一個帳號。驗證：Build、Format、架構 72、Core 2,091、Presentation 3,285、Infrastructure Accounts 83、Integration Accounts 14、WebView `AccountsSettingsViewTests` 3、E2E（啟動、資料庫、主機、活動明細、帳號精靈與狀態）22 通過。## 5-Question Reboot Check
- **整合 P11-08a**（約 98 分鐘，無衝突；它自己接上 `AddSettingsCenter(options)` 與「設定」命令 `app.settings`）：11 個分類、搜尋（標題、說明、關鍵字，全半形與大小寫）、深連結切頁並標示、離開前詢問；10 個內建頁面（語言、外觀、閱讀、中文顯示、撰寫、稍後處理、快捷鍵、規則、AI、關於）加上其他任務登錄的頁面；擁有者服務的最小擴充（`ComposePreferences.Spellcheck`、`LanguageSettings`、`TrustedLinkDomains.Remove`、`IRemoteContentAllowListEntries`、`ShortcutService.RestoreAllDefaults`）；快速設定縮為四項加「所有設定」。第一次真正載入各頁時抓到備份、還原、儲存空間三頁的進度列把自動化名稱繫結到 null（它以 `TargetNullValue=''` 修正）。Main：`MailDesk.Desktop.csproj` 把 `LICENSE`、`THIRD_PARTY_NOTICES.md` 複製到執行檔旁（「關於」以預設程式開啟它們）；Ctrl+, 的衝突決定保留 Outlook 範本在閱讀作用域的「上一個討論串」，其他位置開啟設定中心，寫入規格 14.2 第 1 點。驗證：Build、Format、架構 76（含設定涵蓋的測試）、Core 2,091、Presentation 3,351、`SettingsRemoteContentAllowListTests` 3、WebView（`SettingsCenterViewTests` 6：逐頁建立所有已登錄頁面的檢視、無繫結錯誤；ComposeHosting 25；AccountsSettings 3）、E2E 23 中 22 通過、1 個明確執行（需要前景的 Ctrl+, 路徑）略過。它回報 DesignSystem 的 `DialogHostTests` 焦點返回測試在完整執行中失敗、單獨執行通過（依賴前景，DesignSystem 沒有修改），留到完整檢查觀察。
- 收尾準備（顧問建議）：交接文件寫入七份 Subagent 回報的差異、決定與限制，以及情境對照與功能矩陣狀態；F01 ～ F03 的明確執行理由（介面未接到外殼）已不成立，改為例行執行並通過 3 個；DesignSystem 單獨執行 1,161 個全部通過（`DialogHostTests` 的失敗只在與其他測試同時執行時出現）；J08 是「備份與還原」旅程（ADR-0013），以 P11-15 第 3 步在真實設定檔上走查。
- **P11-15 第 3 步（不需在場的部分）與 J08 走查**（12-08 03:06 ～ 03:17，真實 Gmail 驗證設定檔，通知已關閉、登錄導到測試位置）：經設定中心建立備份（系統存檔對話框以 WM_SETTEXT 與 BM_CLICK 操作）；備份檔 7 個項目，沒有機密、日誌與瀏覽器資料；以系統開啟對話框選擇備份、還原到兩個新資料夾；兩個還原的設定檔啟動後日誌記錄維持暫停、沒有任何連線，寄送維持「已接受」不重新寄出；原設定檔 sync 加 verify 一致；診斷頁的完整健康檢查 7 項正常、儲存空間頁的用量正確。走查發現健康檢查結果、用量、備份與還原數量三種清單的自動化名稱是資料物件的型別文字 → `ItemContainerStyle` 設定可讀的名稱，實際程式確認，`SettingsCenterViewTests` 6 通過。細節在驗證資料夾的 `p11-15\summary.txt`。待使用者在場：重新登入其中一個還原的設定檔並核對。
- **設定對照表逐項核對**（唯讀的 Subagent，約 8 分鐘）：153 項中 134 項一致、19 項不一致；沒有「保留的設定在設定中心找不到」的高嚴重度問題；捨棄與延後的項目沒有殘留的設定鍵。1 項中度：「不翻譯的語言」在 AI 管理視窗，設定中心的 AI 頁搜尋「翻譯」找不到 → 待完整檢查結束後在 `Ai.Management.Keywords`（兩個語言）加上「翻譯」。18 項是對照表文字過時（介面已在 Phase 11 做好、視窗位置的區段、徽章計數在「一般」的系統匣頁等）→ 對照表已更新；第 6、9 行重複的說明刪掉一行。
- **文件同步**（`medium` 的 Subagent，約 12 分鐘，`3b6bad4`）：變更紀錄、功能矩陣、測試、供應者矩陣依交接文件更新；Main 審查後補正它指出的過時列（F14、F21、F22、O01 的系統通知、供應者矩陣仍寫寄信與草稿同步未以實帳驗證）（`1124818`）。規格：列印的命令與取消不通知、需要處理中心的連線錯誤起算與 `attention.open`、移除帳號的命令（`54ce7bd`）。
- **Phase 結束層的完整檢查**（12-08 03:19 ～ 04:11，`check.ps1 -Check Build,Format,Test,Web,Integration,E2E`）：Build、Format、架構 76、Core 2,091、DesignSystem 1,161、Infrastructure 5,138（13 略過）、Presentation 3,351、Integration 510、vitest 584 通過；WebView 502 通過、12 失敗（11 個 WebRegion 像素測試，深夜螢幕狀態；`SingleCoordinatorTests` 的清理）；E2E 105 通過、2 失敗（`TrayAndStartupTests` 第二次啟動、`ShellStartupTests` 設定檔無法讀取：結尾以關閉主視窗等待結束，但縮到系統匣是它們的設定或預設）。修正三個測試（清理前清連線集區；兩個結尾改為斷言仍在系統匣中執行），並在 AI 頁的關鍵字加上「翻譯」「預算」；單獨重跑：`SingleCoordinatorTests` 4、兩個 E2E 類別 8、Presentation 設定 74 通過。
- **Phase 11 完成（04:17）**：勾選 P11-13、P11-14、P11-15 與 Phase 驗收（分開寫已驗與未驗）；交接文件定稿；授權範圍用完，依使用者指示暫停。| Question | Answer |
- **完成後的補強（顧問建議）**：`SingleCoordinatorTests` 的第一個修正在整個 WebView 專案執行時仍失敗 → 改為清掉集區後短暫重試（約 5 秒後仍被佔用才失敗），整個專案重跑（第三輪）503 通過、只剩 11 個像素測試；像素測試的失敗訊息顯示 WPF 自己的色塊也擷取成黑色，整個視窗沒有繪製（環境）；「關於」的兩個檔案確認在執行檔旁；計畫中 P11-10、P11-11、P11-12 的過時註記改為實際沒在真實視窗操作的部分；交接加上「沒有在真實視窗操作過的功能」與第三件要使用者決定的事（驗證資料夾中含權杖與郵件的副本）；交接的驗收一節改以單引號寫入，恢復被 PowerShell 吃掉的反引號。
|----------|--------|
| Where am I? | Phase 11 完成，暫停中（等待使用者在場與 Phase 12 的授權） |
| Where am I going? | 使用者在場時依交接文件的在場清單實測；Phase 12 等使用者授權 |
| What's the goal? | 見 `task_plan.md` 的 Goal |
| What have I learned? | 見 `findings.md`、`research/` 與 `archive/` |
| What have I done? | 見各 Phase 的 Handoff 與 `archive/progress-phases-01-06.md` |

## Session: 2026-12-08 Phase 12（使用者「繼續下一個 phase」）

### Actions Taken

- 08:1x 使用者指示：以 planning-with-files 載入狀態、繼續下一個 phase；刪除舊的 Subagent worktree；提交 `CLAUDE.md`；還原的兩個設定檔之後還要用先保留；使用者在場才能做的事等 Phase 12 完成並提交後再提示。
- 08:1x 移除 14 個 Subagent worktree 與其分支（逐一確認沒有未提交的變更、分支都已併入 `feat/maildesk-rewrite`；另刪一個未登記的空資料夾，約 21 GB）；提交 `CLAUDE.md`（`8ab344b`）。驗證資料夾不動。
- 08:2x 設計定稿：ADR-0022（Velopack 每使用者安裝、套件識別碼 `MailDesk.App` 與設定檔目錄分開、自足式發行、前置檢查、更新檢查不帶識別、不簽章）；`briefs/phase-12/` 的共同規則與 P12-04、P12-02、P12-01；計畫的 Phase 13、14 驗收第一條恢復為未勾選（Phase 11 收尾時被誤改）。這台電腦沒有 Windows 沙箱（啟用屬於系統設定），P12-07 的乾淨環境待使用者決定。
- 08:3x 派 Wave 1：P12-04、P12-02、P12-01（基準 `420f9d1`）；後續任務的說明 P12-05、P12-03、P12-06（`4ee970b`）。
- 08:5x 三個 Subagent 都因 5 小時用量上限中斷（P12-01 停在 `47508ba` 之後、P12-04 停在 `819bcc3` 之後、P12-02 尚未提交）；09:01 用量重設後以 SendMessage 讓三者從停下的地方繼續。
- 09:02 使用者「subagent 執行完後，儲存狀態，暫停」：不再派新的 Subagent；建立 `handoffs/pause-2026-12-08.md`，三個 Subagent 完成時把回報保存在那裡、分支不整合、worktree 鎖定；計畫的 Next Step 加上暫停說明。
- 09:1x 使用者「5 小時用量快用完了，請儲存 subagent 狀態後，暫停執行，下次由新的 session 接手繼續執行」：請三個 Subagent 以 `wip` 提交可建置的部分並回報後結束。P12-04 已完成（`26bcc27`，8 個 commit）；P12-02 停在 `01a4ac7`（稽核零違規、五個缺口處理完、高對比注入；其餘畫面的稽核與 J01 ～ J08 純鍵盤測試未做）；P12-01 停在 `56b0613`（停頓監測與量測工具；冷啟動在負載下 4.0 秒未達標、開信與搜尋未量、長時間執行未寫）。三個 worktree 都乾淨並鎖定、沒有殘留的 MailDesk 程序；回報與接手步驟寫在 `handoffs/pause-2026-12-08.md`；計畫的 Next Step 改為由新的 session 接手。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|

## Session: 2026-12-08 10:01 Phase 12 恢復（使用者「使用 planning-with-files 載入專案狀態，完成 phase 12 後暫停」）

### Actions Taken

- 載入狀態：三個 worktree 鎖定且乾淨（P12-04 `26bcc27` 完成、P12-02 `01a4ac7`、P12-01 `56b0613`）；主分支 `a9e119f`。依暫停交接檔的步驟繼續；顧問建議先派兩個接手者、Main 同時整合 P12-04，整合後再派 P12-05 並請接手者合併。
- 10:0x 解鎖並派新的 Subagent 接手 P12-02（`01a4ac7`）與 P12-01（`56b0613`）的 worktree（`high`；不重設、每段提交；P12-01 的停頓監測決定為「啟動時決定是否開啟」）。
- **整合 P12-04**（`f4d9b26`、`15f606f`；無衝突）：審查差異；`0023` 的驗證用移轉不在分支中；開發建置沒有更新來源的中繼資料時不建立 `UpdateManager`、不連線；鎖定檔在建置後沒有變動；新增註解沒有文件或編號引用（修掉驗證指令稿產生的移轉註解中的指令稿路徑）。決定：接受以需要處理中心的項目告知新版本，ADR-0022 第 6 點依實作更新；`Test-PortableUpdate.ps1` 在一開始擋下中斷後殘留的驗證用移轉（P12-07 改在獨立的 worktree 執行，不在主工作目錄）。檢查：Build、Format、架構 79、Core Updates 9、Presentation（Updates、Attention、Settings、Startup）260、WebView（前置檢查、解除安裝清除、更新請求、掛鉤參數、設定中心檢視）41、E2E（啟動、資料庫、主機、外殼啟動、需要處理中心 N01、啟動路由與取消註冊）26 中 N01 失敗一次（2 分 18 秒，兩個 Subagent 同時建置），單獨重跑通過（第 2 輪），判斷是負載下的偶發，完整檢查時觀察。
- 觀察：封裝框架的程式庫每次啟動（含開發建置與端對端的隔離設定檔）都寫入 `%LOCALAPPDATA%\velopack\velopack.log`（只有初始化訊息），不受 `--profile` 隔離；交給 P12-05 評估。
- 10:28 通知兩個接手者合併 `15f606f`；派 P12-05（基準 `15f606f`，含更新程式碼的檢視）；移除 P12-04 的 worktree 與分支（已併入）。
- **P12-07（不改變系統的部分）**（10:3x ～ 10:37，獨立的驗證 worktree `.claude/worktrees/p12-07-verify`，`15f606f`）：`Test-PortableUpdate.ps1` 通過——0.1.0 建立資料（資料庫 v22）→ `Update.exe apply` → 0.1.1 開啟後 v23、資料保留、移轉前備份 `mail-v22-*.db`、降級（`user_version=999`）結束代碼 1 且資料庫雜湊不變、解除安裝登錄（31 項）與開始功能表（667 個檔案）沒有變化、Velopack 日誌寫明可攜版不建立解除安裝項目；`Test-NativeDependencies.ps1`（0.1.1 發行物）：每個原生匯入都是 Windows 11 系統 DLL、API set 或隨產品附帶；以 27 個最小環境變數（PATH 只有 Windows 目錄、沒有 DOTNET_、NUGET_、MSBUILD 變數）啟動 0.1.0 自足式發行物：持續執行、建立資料庫、載入 219 個模組全部在發行目錄或 Windows 目錄內、日誌沒有錯誤。安裝程式的安裝、升級與解除安裝（`Test-SetupInstall.ps1 -Confirm`）與乾淨環境待使用者在場或乾淨環境。
- 11:0x P12-05 完成（約 59 分鐘，`75cf61c`）；空出的位置派 P12-03（基準 `3e6b7ae`，`medium`）。
- **整合 P12-05**（`e8e1779`；無衝突）：沒有高風險的發現；修正 F1（`mailto:` 網址之後的參數一律拒絕，擋下未跳脫引號夾帶的 `--profile \\遠端\分享`）、F2（發行指令稿只接受 https 或絕對路徑的更新來源）、F3（轉送管道忽略含 null 的訊息）、F4（匯出檔名移除雙向格式字元）；F5 以測試固定安裝過的應用程式帶的 `id`、`localVersion`；F6 Velopack 記錄檔、F7 MCP 標準輸入輸出模式的連接埠被其他 Windows 使用者佔用、F8 惡意備份預設 AI 端點與規則、F9 未簽章：不修並寫入信任邊界的剩餘風險；NuGet 23 個專案與 npm 21 個正式相依都沒有已知弱點；信任邊界補 B9 ～ B16、T17 ～ T33；報告 `docs/notes/security-review-r1.md`。Main 的修改：雙向格式字元的判斷改用 `\u` 跳脫（原始碼中有不可見字元本身就是風險）；採納建議 1、2（`UpdateFeed.Accept` 執行時也只接受 https 或絕對路徑，附 `UpdateFeedSourceTests` 11 列；更新後端的說明更正）。建議 3、4（OPERATIONS 說明 velopack.log、規格 13.2 第 1 點與 13.12 第 2 點、T24 待補規格）交給 P12-06；建議 5（還原核對列出備份帶來的 AI 端點與同意）列入後續；6（OpenCC 上游公告）、7（簽章）列入發行清單。檢查：Build、Format、架構 79、Core LocalArchive 49、Infrastructure（SingleInstance、Security）24、Presentation（Startup、Security）108、WebView UpdateFeed 16、E2E（啟動路由、取消註冊、啟動、郵件檔）8 中 L02（`--compose` 首次啟動）與 F01、F02 失敗；重跑 F01、F02 通過、L02 再失敗、單獨跑 L02 通過（3 輪）。失敗截圖是主視窗、沒有撰寫視窗；`--compose` 的路徑沒有改動、P12-04 整合時通過，兩次失敗都在 P12-01 啟動 MailDesk 量測時（桌面自動化列舉在負載下要數秒）→ 判斷是負載下的偶發，完整檢查時觀察。
- 12:0x P12-02 的接手者完成（約 132 分鐘，`ca13b39`；已合併 `15f606f`）；空出的位置派 P12-06（基準 `b9b1e47`，`medium`，OPERATIONS 以既有的為起點、規格補 P12-05 的兩條規則、TESTING 不動高風險情境對照表）。P12-02 的結果：稽核涵蓋主視窗（單選、多選）、快速設定、快捷鍵速查、設定中心每一頁與視窗本身（含「關於」的更新區塊四種狀態）、規則、寄件身分、AI 管理、需要處理中心、帳號精靈兩步、上傳目的地、撰寫、獨立閱讀、還原確認、選擇寄送時間、稍後處理與提醒選擇器，零違規（WebView Accessibility 22）；本次新找到的違規約 100 筆（快捷鍵速查 62、AI 功能頁 13 等）全部修正；新增 `DatePicker`（四處改用）、`SettingsCard` 有自己的對等項（以標題命名的群組）；**產品缺陷修正**：短暫通知（含送出前的倒數）原本不在 F6 的區域循環中、只能用滑鼠取消或立即寄出；J01 ～ J08 的純鍵盤端對端 `Accessibility/KeyboardJourneyTests`（7 個新測試，明確執行、只建置）加上既有的 J03 鍵盤測試；`KeyboardReachabilityTests` 3、`FocusRingTests` 3、`HighContrastTests` 3。**它回報稽核視窗在修正前曾數次取得使用者的前景**（載入時焦點放進第一個欄位）→ 已改為在作業系統層級停用稽核視窗；既有的 `SettingsCenterViewTests` 顯示視窗的測試有同樣的風險 → Main 把停用抽成 `AuditHost.KeepInactive` 並套用到它。未納入稽核的畫面（移動與標籤選擇器、小對話框、聯絡人、詢問信箱、待寄匣、信內尋找、每日簡報、AI 提案、信箱存取、附件預覽、原始郵件、精靈的 OAuth 步驟）記為後續。整合（無衝突，79 個檔案；註解沒有文件或編號引用、沒有不可見字元、沒有改共用檔案）：Build、Format、架構 79、DesignSystem 1,172、Presentation 3,386 通過。
- P12-02 整合的 WebView 全專案（12:2x ～ 12:4x，P12-01、P12-03、P12-06 同時執行）：592 個中 582 通過、8 略過、2 失敗——`ReaderPageTests.Thread_of_100_messages_…`（受信任頁面最慢回應 520 毫秒，門檻 250；中位數 7.1）與攻擊樣本 `download-link`（927 毫秒）。單獨重跑類別：`download-link` 通過、`Thread_of_100` 再失敗（520 毫秒，最慢點在框架載入期間）。`download-link` 失敗那次的證據：點擊沒有落到連結（沒有導覽、沒有請求被拒），聆聽者的請求與連線都是 0、沒有腳本執行 → 防護沒有被突破，是負載下的點擊時序；閱讀頁與它的網頁資產 P12-02 沒有改動 → 兩者都判斷為負載下的偶發，完整檢查（沒有 Subagent）時觀察。WebRegion 的 11 個像素測試這次通過（螢幕開著）。
- 13:0x P12-06 完成（約 49 分鐘，`83a6f99`，只改文件）：OPERATIONS 擴充為完整手冊（含 velopack.log）、規格新增第 15 章「封裝、安裝與更新」、13.2 第 1 點與 13.12 第 2 點、各章驗證表填寫、過時條文與重複的不變條件編號（第 10 章改為 D42 ～ D45）、PROVIDER_MATRIX 的 Gmail 寄送與草稿同步改為已驗證、ARCHITECTURE、README（R1）、TESTING 專案表、DEVELOPMENT、GLOSSARY、T24 改引用 13.2 第 1 點。它回報的疑似程式錯誤與 Main 的決定：（1）自動檢查更新的開關只在啟動時讀取（規格 14.1 第 1 點要求立即生效）→ 修正；（2）解除安裝只清除預設設定檔的註冊，以 `--profile` 用過的其他設定檔留下開機啟動與通知識別 → 註冊若以固定前綴可辨識就全部清除，否則寫明限制；（3）更新後重新啟動不帶參數，`--profile` 的使用者回到預設設定檔 → 修正為帶回原本的設定檔；（4）降級的訊息建議「以備份還原到另一個設定檔」，但新版的備份舊版不接受 → 訊息改為可行的作法；（5）`ServerQuirks.UnreliableCopyUid` 沒有被讀取 → 不刪（既有的冗餘，記在交接）。修正交給一個 Subagent，基準是整合 P12-06 之後的 commit，規格 15.3 第 4 點、15.4 第 4 點與第 7 點一起改；ADR-0022 第 5、6 點與「影響」由 Main 依實作更新。
- P12-02 合併後的 E2E（14 個類別，13:0x ～ 13:4x，P12-01 同時以 MailDesk 量測）：54 個中 41 通過、3 略過、10 失敗——清理時檔案被占用（`lockfile`、`declarative_performance_observer.db`）3 個、主視窗 48 秒才出現 1 個、彈出層與飛出面板找不到（設定飛出面板 ×2、撰寫的管理選單、活動明細的批次）4 個、短暫通知讀不到或沒有復原按鈕 2 個。自動化識別碼都還在、P12-02 對短暫通知只改了 F6 的焦點；P12-01 的量測程式啟動時要求前景、彈出層在視窗失去作用中狀態時收起（Phase 11 已知的類型）→ 判斷是同時執行的干擾，P12-01 結束後在沒有負載時重跑這 10 個（第 2 輪）。先提交 P12-02（`9995ae2`）。
- 13:4x P12-03 完成（約 138 分鐘，`696f74f`）。整合 P12-06（`7c7b216`，無衝突）與 P12-03（`d9ce12c`；`ControlStrings` 衝突：保留 P12-02 的標題列按鈕名稱、取用改為 P12-03 的 `InterfaceText.Get`）。P12-03 的結果：日期、時間與數字原本跟著 Windows 的地區格式（只設了 `CurrentUICulture`、WPF 的 `Language` 是 en-US）→ `InterfaceCulture.UseForFormatting` 在 `App` 建構時設定；設計系統五個資源入口支援假語系；架構測試守住 XAML 承載文字的屬性與繫結格式的寫死文字（架構 96）；`TruncationTests` 三種語言、`InterfaceFormattingTests` 8；截圖在 `artifacts/e2e/screenshots/LocalizationScreenshotTests/`。檢查：Build、Format、架構 96、DesignSystem 1,172、Presentation 3,394、WebView（Localization、Accessibility、SettingsCenterHosting、AiReading）46 中 `TruncationTests`（假語系）失敗一次、重跑通過（負載下的排版時序，完整檢查時觀察）。Main 對 P12-03 建議的決定：按鍵名稱、分隔符號、寫到標準錯誤的英文訊息不翻譯；vCard 備援編碼改用系統的 ANSI 字碼頁（併入 P12-08a 第 5 項）；格式文化移到 `Program.UseInterfaceCulture`（`Program.cs` 屬於 P12-01，整合 P12-01 後由 Main 評估）；Infrastructure 的資源入口不支援假語系、日期選擇器的語言實測列入後續與在場清單。
- 13:58 派 P12-08a（基準 `d9ce12c`，`high`：自動檢查開關立即生效、更新後回到同一個設定檔、解除安裝清除所有設定檔的註冊、降級訊息、vCard 備援編碼）。移除 P12-02、P12-03、P12-06 的 worktree 與分支。
- **R1 的真實帳號走查（唯讀）**（13:5x ～ 14:04，Gmail 驗證設定檔，`SyncCli sync 1 --until-idle` 加 `verify 1`）：第一次核對 1 筆差異（全部郵件中同步完成之後才到的新郵件 `MissingLocally`）；再同步一次後核對一致（`The database matches the server`）。沒有任何寫入伺服器的動作。
- 14:3x P12-08a 完成（約 46 分鐘，`55b2c8a`，5 個 commit）。**整合**（`bafbe63`，無衝突）：`UpdatePreferences`（「關於」頁與自動檢查共用、變更通知）讓開關立即生效；`VelopackUpdateBackend` 的重新啟動參數取自 `AppIdentity.ProfileArguments`；解除安裝另外移除符合 `MailDesk (<8 碼>)` 與 `MailDesk.Desktop.P<16 碼>` 格式的其他設定檔項目（`IUserRegistry.GetSubKeyNames`）；降級訊息兩種語言改寫；vCard 備援改用 `CodePagesEncodingProvider.Instance.GetEncoding(0)`（系統字碼頁，UTF-8 時退回 1252）；規格 15.3、15.4、15.5、15.8 與 vCard 條文、OPERATIONS 依實作；Main 更新 ADR-0022 第 3、5、6 點與「影響」。檢查：Build、Format、架構 96、Presentation（Updates、Startup、Settings、Attention）266、Infrastructure Contacts 46、WebView（Integration、Accessibility）109（2 略過）、E2E（啟動、資料庫、外殼啟動、需要處理中心）10 通過。待在場：以含空白的 `--profile` 目錄在安裝過的建置執行「下載並重新啟動」。移除 P12-08a 的 worktree 與分支。
- 15:0x P12-01 的接手者完成（約 5 小時 7 分鐘，`be1eb05`；留下一個等待已停止測試輸出的輪詢迴圈，Main 結束它）。結果：**郵件清單一直沒有虛擬化**（共用的清單樣式在分組時關掉 `CanContentScroll`）→ `ListPaneView` 以本機值保持開啟，搜尋 p95 從 17 ～ 22 秒降到 157 ～ 234 毫秒；冷啟動可操作中位數 3.39／p95 4.37 秒（負載 35%，未達標，主要成本是主視窗第一次的版面配置與繪製；`Program.cs` 沒有改）；開信應用程式側 p95 107 毫秒、瀏覽器層 p95 552 毫秒（負載下）；介面停頓未達標（閱讀視窗 234、撰寫視窗 338、初次同步一萬封 533 ～ 2,444、切換檢視 100 ～ 230 毫秒，AI 串流 0）；長時間執行 7 分鐘 13 輪訂閱、視窗、GDI 持平，私有位元組與控制代碼略增待 30 分鐘判讀；`-Check Perf` 接上 8 個量測類別；`ReadyToRun` 傾向開啟（可操作早 0.14 ～ 0.55 秒、多 74 MB）待無負載重跑。**整合**（`a9ce9c3`；`ListPaneView` 衝突保留兩邊）：Build、Format、架構 96、DesignSystem 1,172、Infrastructure Storage.Core 39、E2E（啟動、資料庫、外殼啟動、捲動、獨立閱讀、清單虛擬化）13 通過。
- 發行指令稿以 `-r win-x64` 發行會改寫四個函式庫的鎖定檔（驗證 worktree 證實）→ 不在命令列指定執行階段識別碼（桌面專案已設定），重新發行後鎖定檔不變、仍是自足式、原生相依與最小環境啟動通過（`7260e47`）。移除 P12-01 與驗證用的 worktree。所有 Subagent 都已完成。
- 15:1x 計畫的 Next Step 改為收尾步驟、重新 attest；版本號 `1.0.0-rc.1`（`860c89b`）。
- **Phase 結束層的完整檢查**（15:23 ～ 16:15，`check.ps1 -Check Build,Format,Test,Web,Integration,E2E`，沒有其他負載）：Build、Format、架構 96、Core 2,105、Presentation 3,400、vitest 584、Integration 510 通過；DesignSystem 1,172 中 1 失敗、Infrastructure 5,159 中 1 失敗（13 略過）、WebView 611 中 1 失敗（8 略過）、E2E 142 中 113 通過、28 明確執行略過、1 失敗。**先前在負載下失敗的 10 個 E2E（含 L02）與 `Thread_of_100` 這次都通過**——證實是同時執行的干擾。4 個失敗的原因與修正：（1）`HighContrastTests` 預期 2 次變更、實際 3 次：其他測試套用過高對比主題時，換上假的來源那一下本身就是一次變更 → 只數假來源之後的變更；（2）`RemoteSearchCompositionTests` 清理時 `mail.db` 被佔用：背景的搜尋監督者還短暫持有連線 → `StorageScratch` 清掉集區後重試約 5 秒；（3）`TruncationTests`（假語系）的「Clear selection」不是假語系文字：設計系統範本中的 `x:Static` 在範本第一次載入時決定、所有執行個體共用，同一個測試程序先以其他文化建立過就留下那個文化（產品在啟動時就決定文化，不受影響）→ 測試以目前的文化重新載入設計系統的入口字典、結束後換回；（4）`LocalizationScreenshotTests` 把閱讀窗格標頭的郵件主旨當成介面文字 → 列為內容。另外掃描原始碼中不可見的字元：`AttachmentFileNames`、`LinkTarget` 的雙向格式字元（既有）改為 `\u` 跳脫；測試資料中的全形空白與 ZWJ 保留。重跑：Build、Format、DesignSystem 1,172、Core Reading 190、Presentation（Links、Reading）289 通過。
- Infrastructure 整個專案重跑（16:3x）：`RemoteSearchCompositionTests` 通過，但 `AiGatewayTaskTests.A_task_moves_from_queued_to_running_…` 失敗一次（完整檢查中通過、單獨重跑通過）：測試在 `StartTaskAsync` 之後才訂閱 `Changed`，完成的通知也可能晚於 `Completion`（Phase 10 的寫法）→ 改為等到最後一則通知是完成（或沒有收到通知）再檢查順序。重跑：Build、Format、Infrastructure `*.Ai*` 1,022 通過。
- WebView 整個專案重跑（16:4x）：**24 個失敗**——我對 `TruncationTests` 的第一版修正（替換應用程式層級的設計系統入口字典、結束後換回）破壞了主題服務持有的字典參照，連帶 WebRegion、色彩管理、撰寫編輯器的主題測試失敗 → 撤回；改為在受測視窗自己的資源合併一份以目前文化載入的設計系統字典（每個文化一份），應用程式的資源不動，並以 `AuditHost.KeepInactive` 停用截字測試的視窗（避免搶前景）。E2E `LocalizationScreenshotTests` 3 通過。
- 16:5x ～ 17:49 **最終效能量測**（`-Check Perf`，無負載）：開發建置冷啟動可以操作中位數 3.29／p95 3.90 秒（斷言未過）、開信 p95 140、搜尋 p95 49 ～ 216、介面停頓未達標（撰寫視窗最長 326、初次同步最長 478、切換檢視 100 ～ 190 毫秒；斷言未過）、閒置 0.08%、30 分鐘長時間執行受管理資源持平（控制代碼 +47、私有記憶體 +30 MB）。`PublishStartMeasurements`：預先編譯 2.53／3.25 秒對不預先編譯 3.16／4.32 秒（321.6 對 247.8 MB）→ 發行預設預先編譯（`2161484`，`-NoReadyToRun` 關閉；規格 15.6、ADR-0022 第 2 點、OPERATIONS 一起更新）；量完還原鎖定檔。
- 17:5x ～ 18:00 在最終 commit `2161484` 的獨立 worktree 重跑：可攜版更新（v22 → v23、資料保留、移轉前備份、降級拒絕、系統沒有變化；寫入本機目錄的更新來源，更新的接線實際執行）、原生相依、最小環境啟動（218 個模組）全部通過；發行後鎖定檔沒有被改寫。
- 截圖審查（完整檢查產生的截圖：批次面板、下方閱讀窗格深色、高對比、英文設定中心、撰寫視窗等）沒有問題；U01 的 12 組場景對應寫進 TESTING。
- **Phase 12 完成（18:0x）**：驗證報告定稿、交接 `handoffs/phase-12-r1-release.md`、變更紀錄 `[1.0.0-rc.1]`、效能報告加入最終量測；計畫勾選 P12-01 ～ P12-09 與 Phase 驗收（第 1 條註明 Perf 兩項未達標、第 3 條註明乾淨環境待環境），Phase 11、12 的細節搬到 `archive/task_plan-phases-11-12.md`；授權範圍用完，依使用者指示暫停。
- 18:0x ～ 18:13 完成前的補強（顧問建議）：Infrastructure 整個專案在最終狀態下重跑通過（5,146、13 個明確執行；第 3 輪）；驗證報告第 3 節補上第五個失敗（`AiGatewayTaskTests`）；交接寫入三個待使用者決定的問題（安裝程式的驗證環境、`1.0.0` 與更新來源、驗證資料夾中含權杖的副本）；以預設的 `1.0.0-rc.1` 實際執行 `publish.ps1` 並封裝到暫存目錄（不安裝）：安裝程式 138 MB、可攜版 131 MB、vpk 接受預發行版本號、鎖定檔沒有被改寫，產物已刪除。清點 `%TEMP%\MailDesk.E2E`：24 個暫存設定檔資料夾、約 262 MB（12-03 ～ 12-08，含 P12-01 中止的量測），沒有刪除；`%LOCALAPPDATA%\velopack\velopack.log` 存在（每次啟動寫入）。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 12-08 16:4x | 截字測試的第一版修正替換了應用程式層級的設計系統字典，WebView 24 個測試失敗 | 1 | 撤回，改在受測視窗自己的資源合併字典 |

## Session: 2026-12-08 19:17 Phase 13（使用者「開始 phase 13 實作，phase 13 完成後暫停」）

### Actions Taken

- 19:17 使用者指示：以 planning-with-files 載入狀態、開始 Phase 13、完成後暫停；在場清單延到 Phase 13 完成後提示；驗證資料夾中含權杖與真實郵件的副本不刪、全部 Phase 完成後再提示。授權範圍寫入計畫（真實帳號寫入與額外授權範圍的 OAuth 同意不在範圍內），Phase 13 設為 in_progress、重新 attest。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|- 19:2x ～ 19:4x 設計調查與小型驗證（顧問建議先實測再定 ADR）：Ical.Net 5.2.4（往返保留未知屬性；自訂時區擲出例外；`THISANDFUTURE` 當單次；高頻規則卡住）與 Radicale 3.9.3（`sync-collection`、條件寫入、多集合都可用），結果在 findings。決定不引入新套件（Google 與 Microsoft 以 `HttpClient`；vCard 擴充自己的讀寫器）。
- 19:4x ADR-0023（聯絡人、通訊錄來源與同步）、ADR-0024（行事曆的資料模型、時區、重複事件與同步）。- 19:4x 規格第 16 章（聯絡人與通訊錄同步）與第 17 章（行事曆）；第 10 章的「只存在這台電腦」、10.7 第 6 點、10.12 與 D45 改為指向新章節。顧問的建議：儲存與共用契約要有負責的項目、行事曆的寫入要有歸屬、先實測再定 ADR → 新增 P13-03a（通訊錄儲存與同步協調），行事曆的儲存與兩種寫入歸 P13-08，Radicale 測試伺服器歸 P13-03；P13-04、P13-05 改到 W3。提交 `ac6c637`。
- 19:50 派 W1：P13-02（vCard 引擎）、P13-03（WebDAV 核心與 CardDAV）、P13-06（iCalendar 與時區層），基準 `ac6c637`，worktree `.claude/worktrees/p13-0N`。- 19:5x ～ 20:03 Main：`Test-PortableUpdate.ps1` 的驗證移轉改為接在最後一個移轉之後（`c4122ab`）；供應者描述加入 CardDAV 與 CalDAV 的探索起點（iCloud、Fastmail、Yahoo 只有 CalDAV、Google 的 CalDAV；查證官方說明；`5eba15e`，Build、Format、`MailProvidersTests` 44 通過）；W2、W3 的任務說明（P13-03a、P13-04、P13-05、P13-07、P13-08、P13-09、P13-10）先寫好，契約的檔名在派工時補上。待辦：P13-06 整合後、派 P13-07 與 P13-08 之前，Main 寫 `Infrastructure/Calendar/CalendarContracts.cs`（發生查詢、資源來源、系列跨度的介面）。- 20:54 P13-02 完成（約 64 分鐘，`e85e054`，6 個 commit）。**整合**（`7d0f73f`，無衝突；註解沒有文件或編號引用、沒有不可見字元、沒有改共用檔案）：Build、Core Contacts 69、Infrastructure Contacts 185、架構 96 通過。它的規格建議全部採納（`48fd746`：中文姓名在非中日韓文字時以空白分隔、`FN` 必填時以推導的名稱填入、vCard 2.1 唯讀、無法解讀時以寬鬆的讀取取得名稱）；留給 P13-03a 的事項寫進它的任務說明（含先對 Radicale 確認三種卡片被接受）。移除 P13-02 的 worktree 與分支。- 21:10 P13-03 完成（約 80 分鐘，`5b69374`，3 個 commit）。**整合**（`91b39f6`，無衝突；沒有改共用檔案，只在 `SideEffectRules` 加入 DAV 與 CardDAV 的寫入）：Build、Format、Infrastructure Dav／CardDav 81、Integration Dav（Radicale）13、架構 96 通過。規格依它的建議更新：權杖失效後一律列出比對、權杖與 ctag 以結果取代、沒有 `supported-report-set` 時先試 `sync-collection`、409 歸為被拒絕；Main 決定：起點來自 SRV 而可註冊網域與郵件網域不同時，送出帳密前要使用者確認主機（DNS 沒有驗證，可能被竄改；16.6 第 3 點，交給 P13-03a）。待在場：`WindowsDnsServiceLookup` 對真實 SRV／TXT 紀錄的查詢（對外 DNS）。待文件同步：TESTING 補 Radicale 的需求；`DOCKER_HOST` 的繞過在 `DovecotServer` 與 `RadicaleServer` 各一份，之後抽成共用。移除 P13-03 的 worktree 與分支。- 21:2x 派 P13-03a（通訊錄的儲存與同步協調，基準 `3ae37c0`）；P13-06 仍在執行（已有提交）。
- 21:24 P13-06 完成（約 94 分鐘，`5f282b3`，4 個 commit）。**整合**（`8d71d47`，無衝突；註解與不可見字元的掃描通過）：Build、Format、Infrastructure Calendar 與 Invites 183、Core Calendar 5、架構 96、Presentation `ReadingInviteTests` 25、Integration Invites 1、WebView `InviteExportFileTests` 1 通過。它在範圍外做的最小修改：命名空間衝突（`Calendar` 解析成命名空間）讓邀請的檔案與測試加上別名。重要的發現：Ical.Net 序列化會丟掉不是 `mailto:` 的與會者與主辦人、改寫網址、丟掉讀不懂的值 → Main 決定改為逐行修改原文（規格 17.8 第 4 點、ADR-0024 第 7 點更新），新增 P13-06a；規格 17.3 第 2 點（浮動的例外識別）、17.8 第 3、4 點（只留代表的 `UID`、整個系列的回覆改每個例外、不更新 `DTSTAMP`）。Main 寫行事曆的共用契約（Core 與 Infrastructure 各一個 `CalendarContracts.cs`；建置與格式通過），P13-07、P13-08 的任務說明補上契約與 P13-06 的注意事項。- 21:3x 派 P13-07（展開引擎，`max`）與 P13-08（行事曆的儲存、同步與寫入），基準 `67e6a01`；同時執行 3 個（P13-03a、P13-07、P13-08）。P13-06a 等空出的位置。
- 23:2x ～ 23:57 P13-08 完成（約 112 分鐘，`deedddb`，11 個 commit）、P13-03a 完成（約 136 分鐘，`3ec361e`，10 個 commit）。**整合**：先 P13-03a（`e926f8cc`，無衝突）再 P13-08（`6ae29968`；`SideEffectRules` 與 `StorageSchemaTests` 的衝突合併兩邊；刪除 P13-08 合併前保留的 `0023_reserved.sql`）；掃描註解與不可見字元通過。Build、Format、架構 96、Infrastructure（Calendar、Contacts、Backup、Restore、Storage、Dav、Accounts、Recipients、Invites）1875 通過 8 略過、Integration（Contacts、Calendar、Dav，Radicale）26、Presentation Backup 與 Contacts 75 通過。`Rendering.PerformanceTests` 4 個計時失敗：兩次合併都沒有改渲染，量測時 CPU 100%（P13-07 執行中），P13-11 空閒時重跑確認。兩者都把帳號的同步設定放在獨立的欄位（`account.contacts_settings`、`account.calendar_sync`），因為連線設定在重新授權時整份重寫 → 採納，P13-11 時規格補一句。留給後續：P13-08 的 Google 權杖被拒時 30 秒後才重試（交給 P13-04 改為立即刷新一次）；行事曆開啟同步沒有「需要確認主機」的分支（Main 補）；ADR-0024 第 7 點多了「行事曆使用者位址包含帳號身分」的擁有者條件，共用進來的行事曆也會符合，以規格 17.2 第 2 點為準（Main 修 ADR）；桌面程式的登錄（`AddContactSync()` 取代 `AddContacts()`、`AddCalendarSync()`、`ICalendarSeriesSpans` 等 P13-07）、睡眠恢復與重新授權後的觸發、需要處理中心的通訊錄與行事曆來源（P13-05 與 P13-09／P13-10 或 Main）。待在場：iCloud、Fastmail 的 CardDAV 與 iCloud、Yahoo、Google 的 CalDAV 真實帳號。P13-06a 的任務說明（`briefs/phase-13/p13-06a-line-level-editor.md`）與 P13-04 的基準契約寫好；派 P13-06a 與 P13-04，基準 `6ae29968`。
- 00:0x ～ 00:3x 派 P13-06a 與 P13-04（基準 `ee8f093c`）；移除 P13-03a、P13-08 的 worktree 與分支。Main：`ICalendarSync.EnableAsync` 加入 `confirmedHost`、`CalendarEnableOutcome.HostConfirmationRequired` 與 `CalendarEnableResult.Host`（DNS 服務紀錄指向其他網域時先停下，確認後再開啟；之後的同步從保存的網址開始，不保存主機）；ADR-0024 第 7 點的擁有者條件改為與規格 17.2 第 2 點相同（`976d80ea`；Build、Format、Infrastructure `Calendar.Sync` 27、新的 2 個、架構 96 通過）；通知 P13-04 簽章改變。P13-05、P13-10 的任務說明補上 P13-03a、P13-08 的實際介面、主機確認與需要處理中心的分工（P13-05：通訊錄與行事曆的同步狀態；P13-10：行事曆的寫入）（`806c96ce`）。
- 00:4x ～ 01:2x P13-07 完成（約 170 分鐘，`4c6a27f3`，4 個 commit）。先派 P13-05（基準 `70b80647`）。**整合** P13-07（無衝突，全部在 `Calendar/Expansion/`；掃描通過）。它沒有用 P13-06 的工作複本：Ical.Net 以帶時區的值評估時每小時的規則在日光節約時間結束那天卡住、`BYHOUR` 在開始那天差一小時 → 規則以牆上時間評估。Main 的善後（`70422750`）：移除不再使用的 `IcalWorkingCopy`、`CalendarTimeZoneRegistry` 與它的測試（也去掉了對 Ical.Net 全域時區解析的改寫）；`CalendarWindow.Overlaps` 讓長度為零的事件在視窗開始的那一刻也算（與展開相同；儲存的跨度篩選本來就含）＋ `CalendarWindowTests`；規格 17.6（以牆上時間評估、解讀、額外的上限）與 ADR-0024 第 4 點；findings 補 Ical.Net 的行為。Build、Format、Core Calendar 14、Infrastructure Calendar 與 Invites 416、架構 96 通過。它發現解析器（資源與邀請，R1 的邀請也是）對同一行很多個 `EXDATE`／`RDATE` 是平方時間（接近 1 MB 時數分鐘）→ 追加給 P13-06a（ICalendar 層載入前拆行）。P13-09、P13-10 的任務說明補上 P13-07、P13-08 的實際介面（P13-10 以 `CalendarResourceExpander.Upcoming` 取邀請的下一次）。
- 01:2x ～ 01:5x Main：桌面程式登錄 `AddContactSync()`（取代 `AddContacts()`）、`AddCalendarSync()`、`AddCalendarExpansion()`；睡眠恢復時通知 `IContactSync.SystemResumed()` 與 `ICalendarSync.ConnectivityRestored()`；新增 `CalendarRegistrationTests`（同步與展開一起登錄可以互相取用、唯一的主機服務）（`52b27e2c`；Build、Format、兩個登錄測試通過）。通知 P13-05 不要重做這些登錄。留到 P13-04 整合之後：重新授權成功後呼叫 `IContactSync.SyncNow(account)` 與 `ICalendarSync.SyncNow(account)`（密碼就地取代不會產生帳號變更的通知；P13-04 可能同時改帳號的授權流程，所以先不動 `AccountUseCases`）。
- 01:5x ～ 03:1x P13-04 完成（約 112 分鐘，`2287ec2a`，4 個 commit）→ 先派 P13-09（基準 `6cf18aa0`）；**整合** P13-04（`aa06e03a`，無衝突；掃描通過；OAuth 的同意流程與 REST 用戶端的來源限制看過）：Build、Format、架構 96、Infrastructure OAuth／Accounts／Calendar／Contacts 891、Integration `AccountWizardIntegrationTests` 3 與 Radicale 13 通過。它改了共用檔案 `MailDesk.Infrastructure.Tests.csproj`（連結 `ProtocolTesting/Contacts` 的假服務，比照既有寫法）→ 接受。P13-06a 完成（約 123 分鐘，`e927028e`，3 個 commit；含追加的拆行）。**整合**（`42938255`，無衝突）＋ Main 把 `InviteReplyCalendar` 也改為拆行後載入：Build、架構 96、Infrastructure Calendar 與 Invites 447 中 445 通過——`LongDateListLoadingTests` 2 個 1 秒的計時在整批同時執行時失敗（4.5 秒），單獨執行 7 個全過；P13-11 空閒時的完整檢查再確認，必要時改為只在效能檢查中執行。Integration Calendar 與 Invites 8 通過。派 P13-10（基準 `42938255`）。Main（`d447aa04`）：`IAccountCredentialsListener`（Core）由通訊錄與行事曆的同步實作，重新授權成功後通知它們立即重試；桌面程式登錄 `AddGoogleContacts()`、`AddMicrosoftContacts()`；Infrastructure Accounts／Contacts／Calendar.Sync 406、登錄測試、架構 96、Format 通過。規格 16.5（漸進同意明確列出全部範圍）、4.5 第 6 點（郵件的重新授權不含其他範圍，之後請使用者再同意）。通知 P13-05 實際的 `IOAuthScopeConsent` 介面。待在場：Google 與 Microsoft 通訊錄的同意、同步、修改與刪除（P13-04 回報的 6 個步驟）；Graph 的 `contacts/delta`、`If-Match`、欄位上限；Google CalDAV 的範圍。
- 03:1x ～ 03:4x P13-05 完成（約 182 分鐘，`26525fc2`，5 個 commit）。**整合**（`a3500b16`，無衝突；掃描通過）＋ Main 把暫時的授權介面改接 Core 的 `IOAuthScopeConsent`（`OAuthSyncAuthorization`；沒有登錄同意服務的組合仍用不支援的實作）：Build、架構 96、Presentation 3420、DesignSystem Mail 1172、WebView 的 `ContactsAuditTests`／`TruncationTests`／`MainWindowAuditTests`／`SingleCoordinatorTests`／`SettingsCenterViewTests` 31 通過。它在共用的外殼只加不改：`MainWindow`（聯絡人的兩個子窗格加入 F6 的區域，聯絡人模式時 F6 與 Alt+1 略過資料夾窗格與導覽軌）、`ShellCommandContext`、13 個 `contacts.*` 命令。待在場：明確執行的 `ContactsJourneyTests.F6_moves_through_the_address_books_the_list_and_the_detail`（需要前景）；帳號設定的同步區段接上真的服務後看一次。P13-11 的文件先做：TESTING（Radicale、假的 REST 服務）、PROVIDER_MATRIX（通訊錄與行事曆的同步）。
- 03:4x ～ 04:2x P13-10 完成（約 119 分鐘，`89e89552`，3 個 commit）。**整合**（`971b1b0c`；`AttentionShell.cs` 與 P13-05 的衝突保留兩段；掃描通過）。它修了 P13-08 的 `CalendarStore`：沒有結果的重疊查詢擲出例外（Dapper 以建構函式對應計算欄位）→ 接受。`CalendarMailArrivals`（Main）：訂閱 `INewMailWatch.Arrived`，含行事曆部分的新郵件所屬的帳號呼叫 `CalendarMailArrived`（P13-10 回報沒有呼叫者）；`CalendarMailArrivalsTests`、登錄測試更新。Build、架構 96、Infrastructure Invites 與 Calendar 467、Presentation Reading 與 Attention 383、`npm run check` 通過；WebView 閱讀頁 131 中 2 個回應計時失敗（`Thread_of_100_messages_scrolls_to_the_end...` 與 `Trusted_page_stays_responsive_while_a_very_large...`），當時 CPU 81%、55 個 WebView 行程（P13-09 的介面測試）→ P13-11 空閒時重跑，仍失敗時與合併前比對。P13-10 執行 `-Check Web` 時意外跑到整個 WebView 專案（`ColorManagementTests` 截圖全黑、`CompositionTests` 輸入法）已中止，與它的改動無關，P13-11 一併確認。通知 P13-09 提供「顯示這一次發生」的公開入口。待在場：卡片的衝突清單、核取方塊與選單在三種主題下的截圖審查；接上導覽後實測「在行事曆中檢視」。
- 04:3x ～ 05:1x P13-09 完成（約 193 分鐘，`4eadb91e`，5 個 commit；它曾以相對路徑誤寫主存放庫的 `WorkspaceContext.cs` 並自行還原，Main 確認主存放庫乾淨）。**整合**（`78d6130e`；`CommandIds`、`WorkspaceCommands`、`WorkspaceCommandsTests` 的衝突保留兩邊，預期清單的順序調整；`MainWindow` 自動合併後檢查聯絡人與行事曆的焦點區域與版面並存）。`ScreenAuditTests` 找到帳號設定頁沒有選取帳號時同步區段的樣板以空資料建立、14 個控制項沒有名稱（P13-05 接上真的服務之後才出現）→ 同步區段的容器在沒有內容時不套用樣板。`ICalendarOccurrenceNavigator` 由 `AddCalendarInterface()` 後登錄而取代不做事的實作（`ReadingViewModel` 由容器建立）。Build、架構 96、Presentation 3,559、WebView 35（修正後 `ScreenAuditTests` 等 20 通過）、E2E `CalendarJourneyTests` 與 `ContactsJourneyTests` 3 通過 2 略過（明確執行）。截圖審查（行程內繪製）：週、月、議程、詳情的淺色與深色正常；一小時事件的第三行被裁切。
- 05:1x ～ 06:4x P13-11：文件同步（`06c3b7e5`：規格 16.19、17.15 的測試對照、17.10 依實作、功能矩陣加入狀態欄、操作手冊的通訊錄與行事曆同步、架構、詞彙、變更紀錄）。完整檢查 `check.ps1 -Check Build,Format,Test,Web,Integration,E2E`（05:2x ～ 06:4x）：Build、Format、Integration 541 通過；Test 失敗 4（`Rendering.PerformanceTests` 3、`ContentPrefetcherTests` 1）、Web 628 中失敗 13（像素比對、截圖、回應時間）、E2E 147 中失敗 11。執行時工作階段鎖定（`LogonUI`），背景程序降速、擷取全黑；Phase 13 沒有改渲染與下載。解鎖後重跑：Infrastructure 46、WebView 55 全部通過；E2E 失敗的 8 個類別重跑中。交接草稿 `handoffs/phase-13-contacts-calendar.md`。
- 06:4x ～ 07:0x E2E 失敗的 8 個類別在解鎖後重跑：38 個中 37 通過、1 個明確執行，沒有失敗。結論：第一輪的失敗（Infrastructure 4、WebView 13、E2E 11）全部來自鎖定的工作階段，沒有 Phase 13 的回歸。交接定稿（`handoffs/phase-13-contacts-calendar.md`）；計畫勾選 P13-11 與 Phase 驗收，Phase 13 改為完成；依使用者指示暫停，提示在場清單。
- 07:0x ～ 07:3x 顧問審查後的修正：`CalendarMailArrivals` 在提交前就查詢（`StorageNewMailWatch` 在 `BeforeCommit` 引發）→ 改為記下郵件、等提交之後的變更集再查詢，測試改為驗證提交前不通知、提交後通知（登錄測試一併通過，架構 96）；信任邊界加入 B17（CardDAV、CalDAV）、B18（People、Graph）與 T34 ～ T37；規格 17.9（衝突的文字、只在加入成功後記住行事曆、全天與長度為零的邀請不檢查）；功能矩陣加入 C10 Microsoft 行事曆；截圖審查看完 8 張；交接補上 R1 候選 `109c79e6` 與 HEAD 的差別、以 HEAD 開啟 Gmail 驗證設定檔會移轉、`favicon.ico` 的偶發、Subagent 回報的限制。

## Session: 2026-12-10 20:55 Phase 14 與專案收尾（使用者「使用 planning-with-files 載入專案狀態，完成 phase 14 後，確認整個專案是否開發完整，所有需要使用者協助或處理事項，移至整個專案開發完成後提出」）

### Actions Taken

- 20:55 載入狀態（計畫、發現、進度、Phase 13 交接；主分支 `b9051271`、工作目錄乾淨、沒有其他 worktree）。授權範圍寫入計畫：Phase 14 → 整個專案的完整性稽核，需要使用者的事全部留到專案開發完成後一次提出；執行條件沿用 Phase 13。Phase 13 交接的兩個待決定問題依預設（停頓列為 P14-01a；真實帳號驗證等使用者安排）。修正 Phase 14 驗收第一條被誤改成已勾選的 Phase 13 文字（第二次發生，原因同 12-08 的決定：取代套用到相同的文字）。Phase 14 設為 in_progress。
- 21:0x ～ 21:2x P14-01 設計定稿：讀 Phase 13 的寫入路徑（`CalendarWriteService`、`CalendarChangeSender`、`CalendarIntentEdits`、`CalendarResourceEditor`、`CalendarStore.Changes`／`Resources`、移轉 `0024`）、邀請回覆的寄送路徑（草稿 → 凍結 → 提交）、郵件的復原堆疊與通知的呈現介面。顧問審查草案後修正：衝突的判斷放進純函式（三種結果），因為同步會在意圖等待時取代原文與 ETag；意圖的內容依種類區分並明確分派；分割是一筆帶步驟的意圖；邀請以確認時同一個交易中的記錄保證恰好一次；W1 的檔案範圍不重疊（P14-02 只新增檔案）。產出：ADR-0025、規格第 18 章（與 17.1、17.8、17.9、17.14 的指向）、Core `CalendarEditingContracts.cs`（`CalendarWriteKind` 與 `CalendarWriteProblemReason` 新增值；Core 的結果型別改名 `CalendarEventEditResult` 以免與 Infrastructure 的原文編輯結果同名）、`briefs/phase-14/` 的共同規則與 P14-01a、P14-02、P14-03。Build、Format、架構 96 通過。
- 21:2x 派 W1（基準 `d5a75983`，各自的 worktree）：P14-03 事件編輯的引擎（`max`）、P14-02 事件編輯器（`high`，只新增檔案）、P14-01a 行事曆檢視的繪製效能（`high`）。等待期間寫好第二、三批的任務說明（P14-04、P14-05、P14-06、P14-07；`b905fccf`、`2b88e324`）。P14-03 整合後派 P14-05、P14-06；P14-01a 與 P14-02 整合、Main 把編輯器接進檢視之後派 P14-04；P14-05 整合後派 P14-07。
- 22:3x P14-02 完成（約 63 分鐘，`15804df7`，4 個 commit，只新增檔案）。**整合**（`4c617c86`）：註解沒有引用文件或編號；Build、Format 通過；架構 96、`CalendarTimeZoneCatalogTests` 29、Presentation `Calendar.Editing` 92 通過（WebView 的 9 個由 Subagent 在未鎖定的工作階段跑過，Main 接線時連同檢視一起重跑）。入口：`AddCalendarTimeZones()`、`AddCalendarEditorInterface(proposeNewTime?)`、`CalendarEventEditorFactory.OpenAsync/CreateAsync`、`TryCloseAsync()`、`HandleEscape()`、`FocusFirstField()`。Subagent 的建議（轉給後續）：例外的 `Recurrence` 為 `null` 時重複選擇器停用（P14-05 確認載入的值）、新事件的提醒上限由 `GetWritableCalendarsAsync` 帶出（P14-05）、`CalendarEventFieldsComparison` 移到 Core 與編輯服務共用（P14-05）、`SideEffectRules` 列入 `ICalendarEditing`（P14-05）、範圍沒有選項時的說明寫進規格（P14-08）、來賓欄位的轉接與 `RecipientFieldsView` 重複（列入交接的後續）。已知限制：時區的在地化名稱取自 Windows，這台電腦的介面語言是英文，所以只有「Taipei」「+8」找得到 `Asia/Taipei`；時間文字框失去焦點才生效；自訂重複不跟著開始日期走。
- 22:4x 等待 P14-03、P14-01a 期間，為完工稽核先整理需要使用者的事：草稿 `handoffs/project-completion-user-items.md`（可單獨閱讀；合併 Phase 11 ～ 13 的待決定問題、在場清單與待環境；Phase 13 的兩個待決定已依預設處理，不再列入）。Phase 11 的另兩個待決（舊的 worktree、根目錄的 `CLAUDE.md`）已不存在：舊 worktree 已移除、`CLAUDE.md` 已提交。各 Phase 交接的「後續工作」已讀過，稽核時逐項分類（授權範圍內補齊／提議）。
- 22:5x P14-01a 回報（約 89 分鐘，`b5d9fdf4`，5 個 commit）：重用事件的元素與檢視模型、只通知改變的屬性、只顯示完整的行、月檢視的開始時刻。最長停頓：週切換 461 → 108 ms、月切換 357 → 136 ms、檢視互換 245 → 138 ms；捲動符合。**AC 未全部達到**（切換 ≤ 100 ms）。**整合**（`a8edbd24`）：註解沒有引用文件或編號；Build、Format、架構 96、Presentation 行事曆 214、WebView `CalendarViewTests` 與編輯器 20 通過（工作階段未鎖定）。依「授權範圍內的 AC 缺口要補齊」，以 SendMessage 請同一個 Subagent 在原 worktree 繼續：減少事件元素的繫結、週切到日的第一次文字排版、議程清單不重建、很短的事件第一行被裁一半；不動右側窗格與工具列。偏差（列入規格與交接）：跨午夜的計時事件在月檢視不加開始時刻。
- 23:0x ～ 23:2x Main 把編輯器接進行事曆（`66c45471`）：`CalendarServices.Editor`（`CalendarEventEditorFactory?`）；`CalendarViewModel` 的 `Editor`、`IsEditorOpen`、`IsSidePaneOpen`、`CanEditEvents`、`NewEventAsync(start, end)`、`EditAsync(item?)`、`TryCloseEditorAsync()`、`HandleEscape()`、`CurrentEditorChange`；按下其他事件時先離開編輯器（有修改時確認）；不能編輯時以短暫通知說明（`Notice.NotEditable`）。檢視：右側 `SidePane` 內是詳情或編輯器（寬 380），開啟時焦點到第一個欄位、關閉時焦點在其中的話回到選取的事件；主視窗的 Esc 先交給編輯器、閱讀區域包含編輯器。登錄：`AddCalendarTimeZones()`（有郵件資料庫時）、`AddCalendarEditorInterface()`（沒有 `ICalendarEditing` 時解析為 null，P14-05 加入實作後自動啟用）。測試：Presentation `CalendarEditorPaneTests` 9 個、行事曆共 223 通過；WebView `CalendarEditorPaneViewTests`（取代詳情、寬度、稽核零違規、Esc 關閉）與既有的共 21 通過；架構 96；E2E `CalendarJourneyTests` 第一次 1 個失敗（另有兩個 Subagent 在建置與量測，輸出沒有留下）、第二次 2 通過 1 明確執行，Phase 驗收時再確認。工具列「新增事件」、詳情的「編輯」「刪除」、F2 等命令由 P14-04 接上這些方法。
- 23:3x P14-03 完成（約 132 分鐘，`801249ec`，7 個 commit，只新增 `Calendar/Editing/` 與它的測試）。**整合**（`c961fc8b`）：註解沒有引用文件或編號；Build、Format、架構 96、Infrastructure 行事曆 614（引擎 213、既有的 ICalendar／展開／時區）通過。與任務說明不同的形狀（都是新增）：`CalendarEventUpdate.SeriesStart`（以「所有的發生」移動某一次時必須帶入，否則分不出系列是否已移動）、`ApplyCancellation`（來賓副本刪除某一次，給 P14-07）、`CalendarSplitResult.ChangedFields`。偏差（列入規格與交接，P14-08 決定是否寫回）：目標不存在回 `NotFound`（規格寫已分歧；P14-05 送出時比照已分歧處理）、從例外以「所有的發生」編輯時例外本身也寫入改變的欄位、另外兩種不能整體移動的規則、在第一次分割回 `ScopeNotAvailable`、浮動時間帶不認得的 TZID 時回報原名稱。Ical.Net 的發現：`VTimeZone.FromDateTimeZone` 對規則改過的時區產生錯誤的觀測（Sao Paulo、Tehran、Taipei），改以 NodaTime 的轉換點自己產生。時限測試對負載敏感（高負載時曾 1,035 ms），P14-08 在空閒時重跑 `CalendarEventLimitTests`。
- 23:3x 派 P14-05（`max`，基準 `c961fc8b`；啟動訊息附引擎的介面摘要、`SeriesStart` 的要求、`NotFound` 比照已分歧、登錄的擴充方法由 Main 接到桌面程式、`ICalendarUndo` 與 `ICalendarInvitationPlanner` 的簽章要寫進回報）與 P14-06（`high`；提醒直接讀 `VALARM`，引擎的內部讀取需要公開時最小修改並標示；登錄由 Main 接）。同時進行的是 P14-01a 的續做，共 3 個。
- 23:5x ～ 00:0x P14-01a 續做完成（約 158 分鐘，`320b2171`，2 個 commit）：事件元素 `CalendarEventChip` 在程式碼中直接設定值（不用繫結）、`CalendarTextLine` 只排版一次（文字區塊在量測、排列、繪製各排版一次，中日韓加省略號特別慢）、沿用的事件保留 8 個畫面、議程只換不同的列、很短的事件用精簡的一行。最長停頓（毫秒，兩次量測）：週切換 51／39、檢視互換 58／68、月切換 69／86，捲動維持；**AC 達到**。它更正了上一輪「不是負載造成」的判斷（週期比值不能看出負載，分項量測的校準值才能）。**整合**（`aa94b1c3`）：`CalendarView.xaml.cs` 的常數衝突保留兩邊；註解沒有引用文件或編號；Build、Format、架構 96、Presentation 行事曆 223、WebView 行事曆與編輯器 22、E2E `CalendarJourneyTests` 2 通過 1 明確執行。已知：格線與議程事件的文字不再是自動化樹中的文字項目（按鈕的名稱已含全部內容）；月檢視一行事件選取時外框加粗裁掉約 2 px（未改，列入交接）。P14-01a 勾選。
- 00:1x 派 P14-04（`high`，基準 `aa94b1c3`；啟動訊息寫明編輯器的開啟方法、`CalendarServices` 要加 `Editing`、`TimeZones`、`Undo` 並在 `AddCalendarInterface` 以 `GetService` 取得、沿用元素的點擊判斷要篩選 `IsVisible`、拖曳中的 Esc 先在檢視攔下、完成後重量停頓）。同時進行 P14-05、P14-06，共 3 個。
- 00:1x 等待期間 Main 把前半的偏差寫回規格（`44ab26b6`）：17.10 第 4 點（月檢視當天之內的計時事件以開始時刻開頭、跨午夜的不加）與第 8 點（Phase 14 的停頓結果）；18.4 第 3 點（每年的規則沒有月份時以開始的月份寫出）；18.5 第 1 點（提醒不超過 4 週）；18.7 第 3 點（目標已不存在：能證明已寫入時是早已套用，否則比照已分歧但不提供覆寫；按下儲存時不存在則不新增意圖）；18.8 第 1 點（第一次的「這一次及之後」以所有的發生處理、沒有範圍可用時不能儲存）、第 3 點（另外兩種不能整體移動的規則、目標是例外時例外寫入所有改變的欄位）、第 5 點（刪除已不存在、多事件的資源）；18.11 第 2 點（復原比較另外忽略 `PRODID` 與順序）。P14-05 的啟動訊息已依這些處理。
- 00:3x ～ 01:0x P14-06 完成（約 54 分鐘，`a81739de`，3 個 commit）。**整合**（`82d0894c`）：註解沒有引用文件或編號；它暫放 `0025_placeholder.sql` 讓版本連續（P14-05 合併時刪除）。Main 接線與補齊（`a402f7a7`）：`AddCalendarReminderNotifications(options)`（沒有範例資料時）；`Program` 在介面執行緒的同步內容裝上之後取得 `CalendarReminderNotifier` 並 `Start()`、訊息迴圈結束後釋放；睡眠恢復與 `TimeChanged` 時 `ICalendarReminders.Reevaluate()`（時間改變先 `TimeZoneInfo.ClearCachedData()`）。**規格 18.13 第 5 點的稍後提醒選項沒有做 → Main 補上**：通知的選擇欄位（5、10、15 分鐘後；還沒開始時另有「開始時」；預設 5 分鐘），Windows 的呈現讀取使用者的輸入，通知器依選項計算；「整天」統一為「全天」。規格 18.13 依實作改寫（觸發的範圍、準時與錯過的界線、只錯過一個時照一般的提醒、關閉期間不補通知、隱私的對應、一般的通知不穿過勿擾）。測試：Presentation 提醒與通知 83（新增選項的 7 個）、Infrastructure 行事曆與儲存 1,753 通過 8 略過、架構 96、WebView 設定中心 8、E2E `CalendarJourneyTests` 與 `SettingsCenterJourneyTests` 第一次 1 個失敗（清理暫存目錄時 WebView2 的 `DIPS` 檔仍被占用，範例資料的那一個，與提醒無關），單獨重跑通過；端對端的清理重試由 2 秒延長到 5 秒。其他偏差列入交接：每次重新計算讀兩次原文、`THISANDFUTURE` 的例外只套用到自己、`ACKNOWLEDGED` 不處理。
- 01:1x ～ 01:3x P14-04 完成（約 76 分鐘，`96c9084e`，4 個 commit）。**整合**（`6c136c02`，無衝突）：審查範圍外的修改——`ShellCommandContext` 先問 `CalendarCommands.TryFindUnavailableReason`（行事曆的編輯命令、重做與行事曆顯示中時的復原）、`ShellContext` 在郵件操作之後 `CalendarCommands.BindUndo`、新作用域 `CommandScope.CalendarEvents`（外層是行事曆；事件的 Alt 加方向鍵、F2、Delete 只在中間的事件中解析，右側的編輯器與詳情不被攔走；與規格 18.12 第 4 點「作用域是行事曆」不同，P14-08 寫回規格）。接受四個內層遮蔽外層的快捷鍵（行事曆的 Ctrl+N、Gmail 的 C、事件上的 Delete、Alt+Left）。`CalendarServices` 加入 `Editing`、`TimeZones`、`Undo`、`Confirmations`、`ShowToast`，`AddCalendarInterface` 以 `GetService` 取得（P14-05 的實作進容器後自動接上）。Build、Format、架構 96、Presentation 全部 3,756、WebView 行事曆 31 通過 2 明確執行、主視窗與設定中心稽核 10、E2E 行事曆 2 通過 4 明確執行。偏差與限制列入交接：詳情沒有來賓的「提議新時間」（交給 P14-07）、編輯器開著時拖曳仍可用、輸入前置處理攔 Esc 的路徑只有明確執行的端對端；停頓在 73～94% 的負載下週 92 ms、月 101 ms，P14-08 在空閒時重量。
- 01:3x ～ 01:4x P14-05 完成（約 116 分鐘，`d740ea31`，5 個 commit）。**整合**（`871fad2a`）：`SideEffectRules` 與 `StorageSchemaTests` 的衝突保留兩邊（清單合併 `calendar_alarm`、`calendar_invitation`）；刪除 `0025_placeholder.sql`；`calendar_alarm` 由 `calendar` 的清除串聯刪除，備份清單不必另加。Main：`AttentionShell` 傳入 `ICalendarEditing`（已分歧時才有「以我的修改覆寫」）。範圍外的修改（接受）：Core 的 `CalendarEditableField` 與 `CalendarWriteProblem.DivergedFields`、備份清除 `calendar_invitation`、設定中心對照排除 `calendarEditing`。`AddCalendarEditing()` 已併入 `AddCalendarSync()`，編輯器與拖曳因此在真正的組裝中啟用。
- 01:4x 顧問審查 P14-05 回報的兩個缺口，判定都在驗收條件之內、要修：（1）**邀請恰好一次的漏洞**——寫入成功而確認前當機或讀不回來時，下一輪是早已套用而不寄，邀請寄了零次；改為送出寫入之前在同一個交易中以要寫入的內容規劃邀請並記為「等待寫入」、標示意圖已送出，確認時（含已送出而之後早已套用）改為待寄，412 重新套用時取代，已分歧、被拒、放棄時刪除；最壞是同一個序號寄兩次。（2）**分割的復原與重做**是兩筆互不相依的意圖，破壞性的一筆可能在建設性的一筆被拒之後仍送出，之後的發生從伺服器消失；改為破壞性的步驟在建設性的確認之前不送出。另外 `ApplyCancellation` 沒有呼叫者，來賓移除被取消的那一次沒有寫入路徑 → Main 定下 Core 契約 `ICalendarCancellations.RemoveCancelledAsync`（新檔），由 P14-05 續做實作。規格 18.7 第 3 點、18.10 第 4 點、18.11、18.14 第 4 點依此改寫；P14-07 的任務說明的驗收條件改為「從未送出寫入的早已套用不寄、已送出的照常寄」，並交給它兩件沒有歸屬的事（詳情中來賓的「提議新時間」、`AddCalendarEditorInterface(proposeNewTime)`）。移轉執行者只看 `user_version`、不核對檢查碼，沒有真實設定檔用過 `0025`，所以續做可以直接修改 `0025`。
- 01:5x 派 P14-05 續做（SendMessage，同一個 worktree，先合併主分支 `33c965c7`）：邀請的寫入前日誌、分割的復原次序、`ICalendarCancellations` 的實作；派 P14-07（`high`，基準 `33c965c7`；啟動訊息附規劃者的介面、「寄送服務只處理待寄」、`ICalendarCancellations`、詳情中來賓的「提議新時間」與 `AddCalendarEditorInterface(proposeNewTime)` 交給它；不得修改 P14-05 的寫入路徑與 `0025`）。
- 01:5x ～ 02:0x Main 補上接縫測試（`36145511`，Integration `CalendarEditingSeamTests` 5 個）：真正的 `CalendarViewModel` 與編輯器接上真正的 `CalendarEditingService`、儲存、`CalendarOccurrenceQuery` 與 Radicale，在單一執行緒的同步內容中執行。涵蓋編輯器建立並儲存（立即顯示、到達伺服器）、例外以「只有這一次」與「所有的發生」編輯、鍵盤移動的三種範圍（不重複、系列第一次的所有的發生、第三次的這一次及之後分割、剩下的部分的只有這一次）、全天與計時互換的拖曳、從檢視刪除後復原與重做；每一步都是排入、送出後沒有待送出也沒有需要處理。第一次執行全部通過。
- 02:5x ～ 03:2x P14-05 續做完成（約 60 分鐘，`d90103c0`）。**整合**（`5411bcad`，無衝突）：寫入之前 `PrepareWriteAsync` 在同一個交易中標示 `written`、以要寫入的內容規劃邀請並記為 `awaiting_write`，確認時（含已送出寫入之後早已套用）改為 `pending`，帳密被拒等確定沒到達的失敗恢復 `written`，已分歧、被拒、放棄等刪除；分割的復原與重做改為帶步驟的一筆 `restore`（重新建立 → 修改 → 刪除，第一步確認後才送第二步）；`ICalendarCancellations` 以新種類 `cancel` 實作（`ApplyCancellation`，不改序號、不寄邀請）。`0025` 直接修改（`calendar_change.written`、`calendar_invitation.step` 與 `awaiting_write`、`cancel` 種類），以 `871fad2a` 之後、`5411bcad` 之前的建置開啟過的設定檔要重建（只有測試的暫存設定檔，Gmail 驗證設定檔沒有開啟過）。Subagent 的驗證是在鎖定的工作階段中跑的；Main 合併後重跑：架構 96、Infrastructure 行事曆／邀請／儲存／備份／還原 2,038 通過 8 略過、Presentation 3,892、Integration 行事曆與邀請 25（含接縫測試 5）全部通過（工作階段仍鎖定，但這些不是介面或計時的測試）。規格 18.10、18.11、18.14 依實作改寫。已把狀態值與「寫入之前呼叫規劃者」轉告 P14-07。P14-05 勾選。
- 03:3x 等待 P14-07 期間起草 `handoffs/phase-14-calendar-editing.md`（完成內容、設計原因、與原計畫不同之處、風險、後續；結論、驗收與在場清單在 P14-07 與完整檢查之後定稿）；移除已合併的 P14-04、P14-05 的 worktree 與分支。
- 03:3x ～ 04:0x P14-07 完成（約 113 分鐘，`124ef286`，已合併主分支的 P14-05 續做）。**整合**（`cd8b3eff`，無衝突；沒有碰 P14-05 的寫入路徑、儲存、移轉與引擎）：`CalendarInvitationPlanner`（伺服器不代寄、我是主辦人、有其他來賓時才寄；來賓的副本傳回空清單；逐行組成、加 `METHOD`、去 `VALARM`）、`CalendarInvitationSender`（只處理 `pending` 與 `drafted`；啟動、`InvitationsRecorded`、`WriteConfirmed`、暫停解除時處理；失敗列入需要處理，`ICalendarInvitations` 再試一次或不寄了）、`InviteCalendarActionService`（`ICalendarProposals`、`IInviteCalendarActions`：提議、接受、拒絕、移除被取消的事件）、`COUNTER`／`DECLINECOUNTER` 的解析與組成、卡片的提議與取消的移除（閱讀頁協定加入卡片的 `commands`）、提議新時間的對話框、詳情中來賓的「提議新時間」；它已接好 `AddCalendarInvitations()`、`AddCalendarProposalInterface()`、`AddCalendarEditorInterface(ProposeNewTime)` 與需要處理中心。規格 10.7 第 6 點（支援 `COUNTER`）與 18.14 依實作改寫。限制：獨立閱讀視窗的卡片沒有行事曆的按鈕；卡片的行事曆原文一律以 UTF-8 解碼；「從行事曆移除」的整合測試用替身（真正的 `ICalendarCancellations` 由 P14-05 的 Radicale 測試涵蓋）。Subagent 的 WebView 全套在鎖定中跑，654 中 11 個失敗都在 `WebRegion` 的像素與截圖類別，解鎖後重跑。
- 04:0x P14-08：文件同步（`512a2f26`：變更紀錄、功能矩陣 X03、操作手冊「行事曆的編輯」、供應者的邀請能力、架構、詞彙、測試的明確執行指令、信任邊界 B19 與 T38 ～ T41、規格 10.7、18.14、18.20 的測試對照）。合併 P14-07 後 `check.ps1 -Check Build,Format,Web`：Build、Format 通過；Web 失敗（工作階段鎖定中，P14-07 回報鎖定時 `WebRegion` 的像素與截圖類別 11 個失敗；輸出被截掉，解鎖後重跑並看類別）。背景執行 `-Check Test,Integration`（輸出存檔）。
- 04:1x 完工稽核的盤點（唯讀 Subagent）：各 Phase 交接的後續工作與風險、驗證報告的未達標與未驗證、效能報告的後續計畫、功能矩陣的註記；逐項判斷是否已修好、分類為規格缺口、缺陷、改善、需要使用者或環境、候選功能，附規格條次與證據，寫到 `audit/completeness-inventory.md`。Main 依此決定授權內的補齊與要提出的提議。
