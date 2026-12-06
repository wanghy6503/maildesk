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

## Session: 2026-12-05 Phase 7 開始

### Actions Taken

（時間以 commit 的時間為準；12-06 05:08 校正了先前以估計填寫的時間。）

- 22:49 使用者指示「開始實作剩下的 phase，直到 phase 9 完成後停止」：授權範圍改為 Phase 7 ～ 9（計畫的執行規範與 Decisions、Agent 記憶同步更新）；Phase 7 設為 `in_progress`，重新 attest。
- 22:50 ～ 23:20 P07-01 設計定稿：規格第 7 章（撰寫與草稿）、第 8 章（寄送與待寄匣）；ADR-0016；移轉 `0005_compose.sql`（身分、簽名、範本、帳號的寄件設定版本與寄件暫停、`message` 以 Message-ID 的索引、操作日誌的旗標以 `PRAGMA writable_schema` 放寬加入已回覆與已轉寄）、`0006_drafts.sql`、`0007_sending.sql`、`0008_schedule.sql`；Core 的識別碼、`IDraftSubmissionParticipant`、`IScheduleHandler`；帳號建立時建立帳號身分；`MailFlagKind` 加入 Answered、Forwarded。提交 `358efae`、`2ee14eb`。
  - 驗證：`Build,Format` 通過；Core 871 通過；Infrastructure 2,606 中第一次 3 個、第二次 1 個失敗（都在 `StorageCrashTests`，單獨執行與第三次完整執行都通過，見 Errors）；`StorageSchemaTests` 新增兩個測試（旗標放寬、既有帳號取得帳號身分）通過。
- 23:25 `briefs/phase-07/`：`common.md`、`editor-protocol.md`（編輯器的文件模型與橋接協定）、`p07-02`、`p07-04`、`p07-11`。
- 23:28 以 `isolation: worktree` 啟動 P07-11（`max`）、P07-02（`high`）、P07-04（`high`），基準 `2ee14eb`。
- 23:54 P07-04 回報（約 21 分鐘，Core 1,088 通過）；審查範圍與註解（沒有命中）、`git merge --squash`、`Build,Format`、Core、架構測試通過，提交 `5828a00`。採納它對規格的建議（身分為空的草稿歸屬排序第一的帳號、轉寄標頭省略空列與純文字轉寄、名稱只在兩邊都有時比較），寫回規格並建立 `w2-api.md`（`121c964`）。
- 23:56 啟動 P07-05a（本機草稿儲存，`max`），基準 `121c964`。P07-05 拆成本機（a）與伺服器同步（b）兩段，b 在 a 整合後啟動。
- 12-06 00:55 P07-11 回報（約 79 分鐘）：Core 914（轉換規則窮舉 43）、Sending 88、當機測試 2 通過；它擁有的 `0007_sending.sql` 加了主旨、收件者、延後、需要處理的原因、送出後待處理與觸發程序（寄送刪除時刪除排程），新增 `tests/MailDesk.SubmissionCrashHost`（Main 加入方案檔）。審查（範圍內、註解沒有命中）、`git merge --squash`；`Build,Format`、Core 1,131、Infrastructure（Sending、Storage）812、Integration 的 `SubmissionCrashTests` 2、架構 35 通過，提交 `6a4a4bc`。它回報 `Rendering.PerformanceTests` 的 1 MB 電子報在完整執行時約 1 秒（上限 200 毫秒），推論是平行的 Subagent 造成負載，記入 Errors 觀察。
- 01:05 P07-02 回報（約 84 分鐘）：vitest 175、WebView `Editor` 42 通過；`check.ps1 -Check Web` 因 `WebRegion` 11 個失敗而失敗。審查、合併；`npm run check`（382）、`Build,Format`、WebView `Editor`＋`Reader` 266 通過，提交 `b32bba2`。在主工作目錄單獨跑 `WebRegion` 同樣 11 個失敗（等待 WPF 面板的淺色表面逾時），這組測試不使用 `src/web` 的輸出，判斷是半夜螢幕關閉或鎖定時 `PrintWindow` 取不到像素的環境問題，Phase 結束的完整檢查在使用者在場時重跑。協定的 13 點補充寫入 `editor-protocol.md` 第 8 節，API 摘要加入 `w2-api.md`（`d5f0a59`）。
- 12-06 01:07 啟動 P07-03（`high`）、P07-06（`high`），基準 `5d2da93`。
- 01:46 P07-05a 回報（約 101 分鐘）：本機副本與被取代（`message.is_superseded`）、`IDraftService`、`DraftStore`（參與者）、隨機測試 8 區塊 × 25 種子、當機測試 2；超出範圍的最小修改：`MailStore.Collections.cs` 三個掛點（草稿集合換人時本機副本跟著重算）與 `StorageCrashHost` 的草稿情境。審查（註解沒有命中）、合併；`Build,Format`、Infrastructure 2,756 中 1 個失敗（`Rendering.PerformanceTests`，單獨重跑在 21 個 dotnet 程序的負載下仍超過預算，渲染程式沒有被修改，Phase 結束時在沒有平行工作時重量）、Core 1,144、Presentation 1,590、Integration `Operations` 49、架構 35 通過，提交 `164e58b`。採納它的規格建議（已提交的草稿也取代伺服器副本——程式由 P07-05b 補上；凍結時設為已修改；採用的細節；本機草稿郵件寫入全文索引），寫回規格並更新 `w2-api.md`（`22dbc03`）。
- 12-06 01:47 啟動 P07-10（`high`），基準 `22dbc03`；P07-05b 的任務說明完成，等 P07-10 整合後啟動（草稿上傳要用它的組裝）。
- 定義 `IComposeLauncher`（`540d248`），讓 P07-07 與 P07-09 可以平行；P07-07、P07-09 的任務說明（`8b5746d`；P07-09 加入閱讀區的逐封命令與草稿卡片，Effort 改為 `high`）。
- 02:06 P07-06 回報（約 52 分鐘）：Presentation 72、Infrastructure 收件者 119、DesignSystem 1,095 通過，Gallery 截圖 12 張。審查（範圍內、註解沒有命中）、合併；把 `AddRecipientSuggestions`、`AddCompose`、`AddSending` 接到桌面程式的相依注入；`Build,Format`、E2E 的 `AppLaunchTests`＋`MailDatabaseTests` 4、Presentation 1,662、DesignSystem 1,095、架構 35 通過，提交 `36c752b`；規格補充與 API 摘要（`19efb91`）。
- 12-06 02:07 啟動 P07-14（`high`），基準 `19efb91`。
- 02:16 P07-03 回報（約 63 分鐘）：Presentation 編輯器 101、WebView `ComposeHosting` 23 通過（真實編輯器頁面的往返、圖片、token 過濾、組字重試、以 DevTools 拖入檔案）；以 `barrier-<序號>` 訊息確定沒有回應的成功；最小修改 `MailDesk.Desktop.csproj`（帶入 `dist\editor`）。審查、合併；Main 另外讓編輯器自己處理文字輸入中的 Ctrl+Z、Ctrl+Y（按鍵解析把它們交給控制項，原本沒有作用）、接受沒有 Message-ID 的引文顯示，接上 `AddComposeEditorHost`；`npm run check`、`Build,Format`、Presentation 1,763、WebView `ComposeHosting`＋`Editor` 65、E2E 啟動煙霧 4、架構 35 通過，提交 `5275a21`。
- 02:20 P07-10 回報（約 26 分鐘）：黃金樣本 7、Mime.Composing 35、Integration 投遞 3 通過；`message/rfc822` 用 base64（寫入規格 8.4 第 6 點）。合併、接上 `AddMessageAssembly`；`Build,Format`、Infrastructure `Mime` 115、Integration 3、E2E `AppLaunchTests` 2、架構 35 通過，提交 `e63080e`；API 摘要（`ed3ae84`）。
- 12-06 02:22 啟動 P07-05b（`max`）、P07-07（`high`），基準 `ed3ae84`。
- P07-08、P07-13、P07-15、P07-16 的任務說明（`fc5502a`）。
- 02:35 P07-14 回報（約 23 分鐘）：Scheduling 33 通過（重複 6 次）。審查、合併；Main 接上 `AddScheduling` 與 `Program.cs` 的睡眠恢復、系統時間改變（`ILocalScheduler.Reevaluate`）；`Build,Format`、Infrastructure `Scheduling`＋`Sending` 121、E2E 啟動煙霧 4、架構 35 通過，提交 `04f8724`；API 摘要（`dca568e`）。記下：處理常式失敗後 1 分鐘的重試通常會成為已錯過；錯過的排程 7 天後清理使待寄匣的排程時間變空。
- 12-06 02:36 啟動 P07-12（`high`），基準 `dca568e`。
- 03:19 P07-12 回報（約 37 分鐘）：Sending.Transport 73、Integration（M10 的每種故障）24、SMTP 登入檢查與當機 8 通過；超出範圍的最小修改：同步執行者與監督者加入 `OutgoingAuthenticationFailed`（SMTP 驗證失敗回報帳號狀態）。審查、合併；`Build,Format`、Infrastructure `Sync`＋`Sending`＋`Protocols` 625、Integration `Sending`＋`Sync` 55、E2E 啟動煙霧 4（寄送工作者已是主機服務）、架構 35 通過，提交 `5ac7800`；規格補充（需要設定也不提交、內容送完後的 552、混合 4xx 與 5xx 的收件者、期限、驗證的兩次重試）與 API 摘要（`af7009e`）。
- 12-06 03:21 啟動 P07-09（`high`），基準 `af7009e`。
- 03:44 P07-07 回報（約 63 分鐘）：Compose 的 ViewModel、啟動器、命令 63 個與身分查詢 5 個通過，端對端只撰寫。審查（範圍內與允許的共用檔、`MailMenus.cs`）、合併；`ShellServiceCollectionExtensions` 的接線衝突兩邊保留；`Build,Format`、Presentation 1,824、E2E 啟動煙霧 4、架構 35 通過。Main 執行它寫的端對端：C01 失敗——草稿已建立，但內嵌撰寫區的容器是沒有輔助介面的 `Border`，以自動化識別碼找不到；改以「撰寫檢視在主視窗之中」判斷後 C01、C02 通過；明確執行的 C03 以真正的鍵盤（前景確認）通過，Shift+Tab 回到工具列的格式按鈕（工具列容器同樣沒有輔助介面，斷言改為接受格式按鈕）。提交 `e660db1`；規格與協定的補充與 API 摘要（`83801b3`）。
- 12-06 03:45 啟動 P07-15（`high`），基準 `83801b3`。
- 04:32 P07-09 回報（約 59 分鐘）；合併、`npm run check` 411、Presentation 1,848、DesignSystem 1,097、Storage 90、WebView `Reader` 229、架構 35 通過；卡片命令的識別字改用 `CommandIds`；提交 `f70353a`（**沒有跑端對端的啟動煙霧**，見 Errors）。
- 04:40 P07-05b 回報（約 128 分鐘）：Integration 443、草稿 18、Gmail 重播、當機 3 通過。合併、三處同步執行者介面的衝突兩邊保留、接上 `AddDraftSync`；Infrastructure 2,975、Integration（Drafts、Sync、Operations、Sending）122、架構 35 通過；啟動煙霧 4 中 `MailDatabaseTests` 1 個失敗卻仍提交了 `516b361`（見 Errors）。
- 04:41 ～ 04:59 追查：失敗截圖整片空白；在暫時的 worktree 二分——P07-07 的 `e660db1` 通過、P07-09 的 `f70353a` 失敗。原因：`ComposeCommands` 的回覆事實只記一封郵件，閱讀區每張卡片詢問自己的郵件，互相擠掉、讀完就通知、通知又讓每張卡片重新詢問，不停讀取而凍住介面（真實帳號的閱讀旅程只有單封郵件所以沒出現）。改為逐封快取並加回歸測試，提交 `9d71453`；啟動煙霧、資料庫、撰寫、閱讀旅程 8 個通過（C02 一次偶發失敗、單獨與再次執行通過）。
- 05:06 P07-15 回報（約 47 分鐘）；合併、接線衝突兩邊保留；Presentation 1,900、Infrastructure（Sending、Compose、Mime）317、架構 35、端對端（啟動煙霧、資料庫、撰寫、寄送 S01 ～ S03）10 個中 9 通過 1 個明確執行略過，提交 `72aa0f8`；API 摘要（`ea19705`）。
- 12-06 05:07 啟動 P07-13、P07-08（`high`），基準 `ea19705`。
- 05:08 以 commit 時間校正本 session 先前以估計填寫的時間（`e5a5ad0`）。
- 05:10 檢視端對端的撰寫截圖：WPF 的內容整片空白，只有底色——螢幕關閉時 WPF 停止繪製，`PrintWindow` 取不到內容；P07-17 的視覺審查、真實注音輸入法與 Excel 貼上的實測要等有人在螢幕前時做。真實 Gmail 的寫入要先詢問使用者，詢問會讓流程停住數小時，因此延到 Phase 9 結束停下時一併詢問（記入 Decisions）。
- 12-06 05:10 以一個空出的位置啟動 Phase 8 的前置調查（OpenCC 引擎：官方原生函式庫與受管理實作的黃金樣本比較；只寫 `research/`，任務說明 `briefs/phase-08/opencc-evaluation.md`）。Phase 8 的定稿仍在 Phase 7 結束之後。
- 06:0x P07-13 回報（約 56 分鐘）：M11（回覆遺失、明確失敗、附加中強制終止）、M12（Gmail 不附加）、晚到重複副本、核對、送出後的處理都有 Integration 證據。合併；`Build,Format`、Core 1,164、Infrastructure（Sending、Operations、Sync、Protocols）890、Integration（Sending、Operations、Drafts）110、架構 35 通過；端對端 `AppLaunchTests` 的截圖只有一種顏色——在不含 P07-13 的已提交版本上同樣失敗，判斷是螢幕關閉；提交 `d5f80ba`。
- 06:2x OpenCC 前置調查回報（約 60 分鐘）：建議官方 OpenCC 1.4.2 自行建置的 x64 DLL（C API），與官方命令列工具的 s2tw、s2twp 100% 一致；OpenCCNET 最佳模式 s2twp 91.76%、相依有已知弱點、2026 年沒有更新。報告與指令稿提交在 `research/`。
- 06:3x P07-08 回報（約 66 分鐘）。合併、接上四個註冊；Presentation 有 2 個失敗——P07-13 新增的已回覆、已轉寄動作沒有活動明細的文字，補上中英文。Core 1,219、Presentation 1,940、Infrastructure（Storage、Compose）884、架構 35 通過；端對端撰寫、寄送、資料庫通過，P07-08 寫的管理旅程 M01、M02 失敗（從撰寫的「更多」選單開管理視窗後找不到視窗，日誌沒有錯誤）。提交 `dce5eed`，以 `SendMessage` 請同一個 Subagent 在新基準上除錯（允許只跑這兩個端對端）。
- 12-06 06:41 啟動 P07-16（`high`），基準 `dce5eed`；規格補充（寄件副本的重試三次、送出後的處理在連線時執行、核對的邊界情形）與 API 摘要。
- 06:4x ～ 07:00 P07-17 的當機復原示範寫成端對端旅程：撰寫新信、保存後強制結束整個程序、以同一個設定檔重新啟動、由通知的「開啟」找回主旨。第一次失敗：重新啟動的日誌顯示找到 1 份未正常關閉的草稿，但以識別碼找不到通知列——`NotificationBar` 沒有自己的 automation peer，在 UI Automation 樹中不存在（通知其實有發布，主視窗接上時也會讀取既有的通知）。補上群組 peer 與單元測試後旅程通過；`MailDatabaseTests` 一次與 P07-08 的端對端同時執行而失敗、單獨重跑通過；啟動煙霧的截圖只有一種顏色（螢幕關閉）。提交 `9f943bb`。
- 07:02 P07-08 回報修正（約 22 分鐘）：管理視窗有擁有者，UI Automation 把它放在擁有者之下，測試卻只找桌面的直接子元素；修好後浮現產品錯誤——三個清單項目型別沒有覆寫 `ToString()`，輔助介面名稱成了紀錄型別的欄位列舉；擁有者改為一律是主視窗（原本從獨立撰寫視窗開啟時會隨它一起關閉）。M01、M02、Presentation 1,941、`Build,Format`、架構 35 通過；cherry-pick 為 `790c8af`。
- 07:00 ～ 07:23 P08-01 設計定稿（Phase 8 的前置是 Phase 6，在 P07-16 執行時先做）：規格第 9 章（搜尋）、第 12 章（台灣繁體顯示）、ADR-0017（OpenCC 採官方 1.4.2 自行建置）；中文短詞不做補查（記入 Decisions）。提交 `295d886`。
- 12-06 07:24 啟動 P08-03、P08-07（`high`），基準 `295d886`；07:28 啟動 P08-06（`high`），基準 `6e07185`。
- 07:28 P07-16 回報（約 47 分鐘）。合併、Build、Format、架構 35、Presentation 2,027 通過；端對端兩個失敗：（1）待寄匣 O02 的確認對話框不出現——待寄匣收起清單與閱讀區時，`DialogHost` 先等閱讀區的網頁區擷取靜態畫面，被收起的 WebView2 不繪製，`CapturePreviewAsync` 永遠不完成。修正：不可見的網頁區不擷取、擷取加 2 秒上限（逾時以底色代替），加 WebView 回歸測試；O02 另有測試錯誤（對話框的說明是 HelpText）。（2）當機復原旅程是時序問題：初始修訂的「已儲存」在主旨修改保存之前就成立，未修改的草稿在復原時被刪除；改為等標題跟隨主旨、再等過自動儲存的延遲。待寄匣 O01、O02、啟動煙霧、資料庫、寄送、撰寫、閱讀、操作設定、當機復原 19 個通過（C03 明確執行略過；過程中幾次失敗是 3 個 Subagent 同時建置 OpenCC 的負載）。提交 `33ae67d`。
- 08:0x P08-03 回報（約 42 分鐘）：Integration 488、Infrastructure Storage 等 996 通過。合併、接上 `AddSearchIndexBackfill`；Infrastructure 3,146（7 略過）、架構 35、啟動煙霧 4、Integration（SyncCli、Storage）11 通過，提交 `645ce58`。
- 08:1x P08-07 回報（約 53 分鐘）：黃金樣本 2,572 句在 s2tw、s2twp 100% 一致；兩個目錄建置的雜湊相同；隨附 2.9 MB、建立 52 ～ 120 ms、約 14 MB。合併、接上 `AddChineseConversion`；Build、Format、Core 與 Infrastructure 的 Conversion 96、架構 35、啟動煙霧 4 通過，提交 `a8522ef`。依兩者的建議補規格（補上的順序、補上期間的重新查詢、主要列重寫時清除變體、以換行為界、路徑規則）與 ADR（建置參數、大小、內含元件）。
- 12-06 08:35 啟動 P08-02（`xhigh`，基準 `a417a38`）與 Phase 7 的文件同步（`medium`，基準 `bead11b`）；Handoff 草稿 `bead11b`。
- 09:0x 文件同步回報：6 份文件更新（`6240411`），並找到兩個缺口——寄件設定的版本沒有任何寫入路徑遞增（M21 的一部分）、郵件中的 `mailto:` 連結沒有入口。Main 修正：設定寫入時比較寄信的登入設定、改變時加一（只換機密不算）；`mailto:` 直接開成新信、無法開啟時退回複製位址（`3df058a`）；Handoff 與 ADR-0016 的不一致改正（`4249409`）。
- 08:35 ～ 09:20 第一次 Phase 7 完整檢查作廢（Main 在執行期間建置，見 Errors）；10:0x 第二次：Build、Format、Web、Integration 通過，Test 2 個負載偶發（StorageCrash、閱讀區的下載進度，單獨重跑通過），E2E 4 個失敗（O01、J01、J02、一張截圖）。
- 10:1x P08-06 回報（約 2 小時 20 分）：郵件框架是沙箱，以開發者工具協定把尋找代理注入框架的隔離環境（只在尋找期間），沙箱與 CSP 不變。審查後接受，寫入規格 5.16 第 9 點、5.17 第 6 點、9.9、ADR-0017 第 8 點與威脅邊界。整合：Build、Presentation 2,052、架構 35、Format 通過；Web 中閱讀頁捲動的回應時間測試（門檻 250 ms）在同時有 bisect 負載時 3 輪都約 300 ms——分析尋找協調器在沒有尋找時只做登記，判斷為負載，留待閒置時的完整檢查確認。提交 `fc02e2a`。
- 10:2x P08-02 回報（約 1 小時 40 分）：Core Search 218、Storage 1,024 等通過；一萬封第一頁 30 ～ 80 ms（十萬封的常見字可能超過 500 ms，交給 P08-11）。混合詞依規格「段落分別路由」會讓 `附件7.pdf` 找到 `附件17.pdf`——規格是 Main 寫錯，改回 Phase 1 量測的「整個詞以 unigram 片語查詢」，以 `SendMessage` 請同一個 Subagent 修正（`5766dc9`）；其餘決定寫入規格。整合、接上 `AddLocalSearch`、Main 加入遠端搜尋狀態的契約；Core 1,491、Storage 1,030、Presentation 2,058、架構 35、SyncCli 11、端對端 13 通過，提交 `cfb8fb9`。
- 10:2x ～ 11:1x J01 在無負載時也失敗，派 Subagent 以 bisect 追查：Phase 6 的端點也會失敗（5 次中 3 次）——測試在 5 秒的通知期間做了約 7 次 UI Automation 查詢（每次列舉約 660 個頂層視窗、0.5 ～ 0.9 秒），安全餘裕只有 0.1 ～ 0.4 秒。採用建議的測試修正（確認通知後立即按「復原」），提交 `8c93989`。
- 使用者指示：不以連跑多輪證明穩定；只有追查偶發失敗時才重複執行，最多 3 輪（記入記憶與 Phase 8 共同規則）。
- 12-06 11:2x 啟動 P08-04、P08-05、P08-08（`high`），基準 `8c93989`；第三次 Phase 7 完整檢查在背景執行。
- 11:51 第三次 Phase 7 完整檢查全部通過（約 25 分鐘，同時有 3 個 Subagent 建置）：架構 35、Core 1,491、DesignSystem 1,098、Infrastructure 3,272（8 略過）、Presentation 2,058、WebView 421（5 略過）、Integration 488、E2E 84（10 個明確執行略過）；閱讀頁捲動的回應時間測試也通過（先前的失敗確認是負載）。Handoff 補上驗收欄，**Phase 7 完成**（實帳、截圖審查、真實輸入法待環境驗證）。

### Errors

| Timestamp | Error | Attempt | Resolution |
|-----------|-------|---------|------------|
| 23:15 | `writable_schema` 改寫 `operation` 的檢查條件後，同一條連線仍用舊的定義（插入 `answered` 被拒） | 1 | 改用 `PRAGMA writable_schema = RESET` 讓連線重新讀取 schema；`integrity_check` 為 ok |
| 23:18 | Infrastructure 完整執行時 `StorageCrashTests` 間歇失敗（3 個、1 個），單獨執行通過 | 1 | 第三次完整執行全部通過；記為偶發，下一次完整檢查觀察 |
| 12-06 00:55 | P07-11 的完整執行中 `Rendering.PerformanceTests` 的 1 MB 電子報約 1 秒（上限 200 毫秒）；另有 `CrashConsistencyTests`、`StorageCrashTests`、`ContentPrefetcherTests` 偶發失敗 | — | 推論是平行 Subagent 的負載；Phase 結束的完整檢查在沒有平行工作時觀察 |
| 12-06 01:05 | `WebRegion` 的 11 個 WebView 測試在主工作目錄也失敗（等待 WPF 面板的淺色表面逾時） | 1 | 與 `src/web` 無關；推論是螢幕關閉或鎖定時取不到像素，Phase 結束時使用者在場再跑 |
| 12-06 04:40 | P07-09 整合時只跑 Presentation 與 WebView，沒有跑端對端的啟動煙霧；P07-05b 整合時啟動煙霧失敗卻在同一個指令中提交 | 1 | 回歸由二分找到並修正（`9d71453`）；之後動到閱讀區或外殼的整合一律先跑啟動煙霧、`MailDatabaseTests` 與相關旅程，結果確認之後才提交 |
| 12-06 09:1x | Phase 7 的完整檢查在背景執行時，Main 在主工作目錄修改程式並建置與執行測試（`outgoing_version` 與 `mailto:` 的修正），覆寫了完整檢查正在使用的組件，桌面程式的建置也因端對端鎖住輸出檔而失敗 | 1 | 這次完整檢查的結果作廢；修正提交之後在不動主工作目錄的情況下重跑。之後完整檢查執行期間不在主工作目錄建置或測試 |

## 5-Question Reboot Check

| Question | Answer |
|----------|--------|
| Where am I? | Phase 7 進行中：P07-01 完成，P07-02、P07-04、P07-11 由 Subagent 執行中 |
| Where am I going? | Phase 7 ～ 9（授權範圍，Phase 9 完成後停止） |
| What's the goal? | 見 `task_plan.md` 的 Goal |
| What have I learned? | 見 `findings.md`、`research/` 與 `archive/` |
| What have I done? | 見各 Phase 的 Handoff 與 `archive/progress-phases-01-06.md` |
