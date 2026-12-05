# Phase 6 Handoff：郵件操作、離線日誌與復原

- 分支：`feat/maildesk-rewrite`（未推送、未開 PR）
- 開始：2026-12-04 18:39
- 完成：2026-12-05 19:30（耗時約 24 小時 50 分鐘；含 12-05 02:50 ～ 08:59 的夜間暫停、10:40 ～ 18:13 依使用者指示的暫停，以及 12-05 00:29 約 2 分鐘的 API 用量上限）

## 結論

MailDesk 現在可以整理郵件：已讀、星號、封存、刪除、垃圾郵件、移動、標籤、永久刪除與從檢視移除，從命令列、右鍵選單、快速動作、拖放、命令面板與快捷鍵都能使用，命令不可用時說明原因；跨帳號的批次說明處理與略過的數量與原因。每個動作先寫入本機的操作日誌、立即反映在清單、計數與閱讀區（樂觀投影），再由各帳號的同步執行者依序送到伺服器；離線時排入佇列，恢復連線後自動送出，結果不明時先核對再決定，不會複製第二份、不會清除別人的郵件。可復原的操作有多層復原（通知的「復原」、Ctrl+Z）。資料夾與標籤可以新增、更名、刪除、指定用途、清空與全部標為已讀；等待中與失敗的變更有狀態列、活動明細、需要處理與閱讀區的行內通知。

規則在 [規格第 6 章](../../../docs/SPEC.md#6-郵件操作操作日誌與復原)，日誌的決策在 [ADR-0015](../../../docs/adr/0015-mail-operations-journal.md)，高風險情境的對照在 [`docs/TESTING.md`](../../../docs/TESTING.md)，真實 Gmail 的結果在 [`docs/PROVIDER_MATRIX.md`](../../../docs/PROVIDER_MATRIX.md)。

## 完成內容

| 項目 | 產出 | 執行者 | 提交 |
|------|------|--------|------|
| P06-01 操作模型定稿 | 規格第 6 章（策略表、Legacy 規則 67 列的對照）、ADR-0015、`0004_operations.sql`、Core 的 `Operations` 契約、Wave 1 任務說明 | Main | `d2df01e`、`a700769` |
| P06-02 意圖日誌與投影 | `Infrastructure/Storage/Operations`（`OperationLog`、投影、`MailOperations`）；清單、計數、閱讀區依投影 | Subagent | `b25be26` |
| P06-03 郵件動作策略 | `Core/Operations/MailActionPlanner`、`MailActionAvailability`、`MailViewPlacement` | Subagent | `bc00a29` |
| P06-04 IMAP 回寫執行 | `ImapSession.Write.cs`、`AccountSyncActor.Operations.cs`、`OperationFailurePolicy`；Wave 3 前 Main 把繫結改以目標為鍵 | Subagent、Main | `20f54f9`、`2572b59` |
| P06-05 復原與重做 | `UndoHistory`、`UndoPlan` | Subagent | `145eea3` |
| P06-06 操作介面 | 命令、選擇器、快速動作、右鍵選單、拖放、自動標已讀；J01、J02 端對端與鍵盤路徑；Main 補上確認對話框、設定與滑鼠路徑的端對端 | Subagent、Main | `b63368f`、`5a0b2d8`、`7c6c53d`、`f4c69b4` |
| P06-07 資料夾與標籤管理 | Core 的 `FolderManagement`、執行者的立即命令、`Folders/` 服務與介面、`folder.*` 命令；Main 的桌面端對端 `FolderManagementJourneyTests` | Subagent、Main | `2611248`、`02470a7` |
| P06-08 活動與需要處理 | `OperationActivity`、`Presentation/ActivityDetails`、狀態列與行內通知；Main 的 `ActivityJourneyTests` | Subagent、Main | `b21bb09`、`9ed978e`、`adc2919` |
| P06-09 當機復原驗證 | `tests/MailDesk.OperationCrashHost`、Integration 的 `OperationCrashTests`（10 個位置） | Main | `dd48da0` |
| P06-10 驗收與交接 | 真實 Gmail 走查、端對端找到的三個產品修正、完整檢查、本文件、CHANGELOG、規格與功能矩陣 | Main | `9a0e3e1`、`6bd5933`、`8fd0eaa`、`966346f`、`2f1576b` 與規劃檔的提交 |

## 驗收

| 條件 | 證據 | 結果 |
|------|------|------|
| `check.ps1 -Check Build,Format,Test,Integration,E2E` 通過 | 12-05 18:59 起的完整檢查（約 21 分鐘）：Build、Format、Test（架構 35、Core 871、DesignSystem 1,079、Infrastructure 2,604 中 7 個明確執行的略過、Presentation 1,590）、E2E 81 個中 74 通過、7 個明確執行的略過；Integration 420 中 2 個失敗——Phase 4 的能力測試期待值沒有隨 P06-04 新增的 MOVE、UIDPLUS 欄位更新，修正後重跑 Integration 420 全部通過（`966346f`）。另以 `--explicit only` 執行 E2E 的 7 個明確執行測試（鍵盤、滑鼠、資料夾管理的兩個旅程），全部通過、沒有因前景略過；最後的修改後格式檢查通過 | 通過（Integration 修正測試的期待值後重跑） |
| M01、M02、M03、M04、M07、M08、M09 已驗證並對應到測試 | `docs/TESTING.md` 的對照表逐列寫出測試類別；規格 6.19 的驗證表。M01、M02、M07、M09：Integration 的 `MailOperationDovecotTests`、`OperationVerificationTests`、`OperationConflictTests`（每個測試斷言沒有一般 EXPUNGE）；M03、M04：Core 的策略表測試與 Integration 的 Gmail 重播，真實 Gmail 以標籤選擇器加上再去掉一個標籤；M08：`OperationCrashTests` 在 10 個位置強制終止子程序 | 通過（M04 的封存與垃圾桶沒有對真實信箱執行） |
| J01 與 J02 可完整操作；復原可還原可逆操作，永久刪除有獨立確認 | E2E 的 `OperationJourneyTests`（J01 每日整理、J02 跨帳號批次，每一步以 IMAP 查 Dovecot）、`OperationKeyboardTests`（全程鍵盤與 Ctrl+Z）、`OperationMouseTests`、`OperationSettingsTests`（永久刪除先確認、取消時伺服器不變、確認後只清除那一封） | 通過 |

## 設計原因

### 意圖、投影與送出分開

同步只寫伺服器已確認的狀態，介面看到的是已確認狀態加上還沒結束的操作（投影）。因此同步帶回的舊結果不會蓋掉還沒送出的變更（M07），也不需要 Legacy 的「鎖定 24 小時」。意圖與它在本機的效果在同一個交易中提交，送出由執行者在之後進行；結果不明時一律先核對。

### 新 UID 以同步觀察，不採用 COPYUID

搬移之後以目的資料夾的新郵件步驟依識別鍵配對新副本，繫結以目標為鍵（同一封郵件的多份副本各自繫結）。Yahoo 的 COPYUID 會錯配；以同步觀察的代價是繫結前有短暫的待定副本，介面可以接受。

### 沒有 MOVE 也沒有 UIDPLUS 時不提供搬移與永久刪除

只能以一般 EXPUNGE 完成，會清除其他用戶端標記刪除的郵件；在標記刪除後停止又會讓同步把來源的副本補回。這類伺服器少見，寧可以原因失敗。

### 資料夾的新增、更名、刪除立即執行、不進日誌

它們改變其他意圖依賴的結構，合法的名稱只有伺服器知道，失敗要立即讓使用者看到；執行過就重新列出資料夾並中斷這一輪同步，避免以舊路徑開啟資料夾。清空與全部標為已讀仍是日誌中的操作（可以離線排入）。

### 已讀與星號是明確的目標值

Legacy 的切換與復原會把多選中狀態不同的郵件全部反轉；改為送出明確的值、記錄每份副本原本的值，復原時設回原值。

## 與原計畫不同之處

| 原計畫 | 實際 | 原因 |
|--------|------|------|
| P06-04 包含資料夾的建立、更名、刪除 | 移到 P06-07（改為 `high`） | 它們不進日誌、由執行者立即執行，與日誌的回寫是兩條獨立的路徑；P06-04 已有五個高風險情境 |
| 旗標以條件式更新（`UNCHANGEDSINCE`）送出 | 只加減單一旗標、不用條件式更新 | 條件式更新會讓其他用戶端的變更擋住本機的意圖，與「保留本機意圖」相反 |
| 只有 Subagent 寫端對端 | 平行階段不跑桌面端對端，整合後由 Main 依序執行 | 兩個任務同時開視窗會互相搶焦點；平行階段以 Integration 測試驗證對伺服器的行為 |
| P06-10 只驗收 | 端對端與真實 Gmail 找到三個產品錯誤並修正 | 見下方「驗收中找到並修正的問題」 |

### 驗收中找到並修正的問題

| 問題 | 怎麼找到 | 修正 |
|------|----------|------|
| 名稱輸入的「建立」「重新命名」按鈕一直停用（Enter 可用） | 資料夾管理的端對端以 UI Automation 填入名稱後按鈕不能叫用 | 名稱改變時一律通知可否送出；ViewModel 測試改為斷言變更通知 |
| 清單已全部載入、填不滿畫面時，日期較舊的新討論串不出現 | 重新啟動後收到一封比清單中每一列都舊的郵件 | 清單有更多可以載入時，版面完成後檢查是否接近底部 |
| 標籤選擇器把帶有的標籤顯示為「都沒有」，無法去掉它 | 真實 Gmail：上層被隱藏的 `[Imap]/…` 標籤與同葉名的最上層標籤錯配 | 閱讀內容帶有依投影所在集合的識別碼，三態以識別碼判斷 |

## 風險與未驗證項目

| 項目 | 狀態 | 處理 |
|------|------|------|
| 真實 Gmail 的封存、垃圾桶、移動、永久刪除 | 只以重播的逐字命令與 Dovecot 驗證；不對使用者的真實信箱執行會改變信件的動作 | 有測試用的 Gmail 帳號時補上 |
| Gmail 標籤的建立、更名、刪除 | 只以重播測試涵蓋 | 同上 |
| SERVERBUG 退避 3 次後失敗、OVERQUOTA | Dovecot 無法產生，只有單元與重播測試 | 維持 |
| 逐封命令的作用對象 | 閱讀區沒有回報哪一封有焦點，逐封命令一律作用在最後一封顯示的郵件；卡片上沒有逐封按鈕（要網頁與主程式之間的訊息） | Phase 7 動到閱讀頁時一起處理 |
| 活動明細的錯誤說明 | 錯誤只記錄資料夾不存在，說不出是來源、目的地還是標籤；失敗後到下一次列出資料夾之前仍提供重試 | 設定中心或之後碰到活動明細的 Phase |
| 「顯示郵件」 | 只在垃圾桶或垃圾郵件中的郵件、第一批之後才載入的郵件不會被選取 | 同上 |
| 全部標為已讀與未讀篩選 | 之後的討論串不像單次標為已讀那樣留在清單 | 依使用回饋決定 |
| 刪除資料夾進行中 | 只有朗讀、沒有畫面上的進度 | 同上 |
| 特殊用途屬性與名稱推測 | Dovecot 上同時有帶 `\Sent` 的「Sent」與名稱「Sent Items」時，「Sent」被設成一般（推論是名稱推測先佔走角色），未查證 | 之後碰到資料夾分類時確認特殊用途屬性優先 |
| 伺服器上消失的郵件 | 真實 Gmail 上 68 封郵件只剩標籤指派、沒有副本，不在任何清單；推論是使用者在 Gmail 上刪除 | 孤兒清除會處理；之後觀察清除的時機 |
| 資料夾窗格的 Shift+F10 與滑鼠右鍵 | 與右鍵選單鍵走同一個事件，端對端只驗證右鍵選單鍵 | 維持 |
| 附件另存的間歇失敗（Phase 5 交接） | Phase 6 沒有動到附件流程，沒有加上記錄 | 沿用到碰到附件流程的 Phase（撰寫的附件，Phase 7） |
| 既有的註解違規 | `ReadingViewModel`（5.3 第 1 ～ 3 點）、`OperationLog`（D18）、`SyncHarness`（D14、D15）、`MailRow`（「依規格」）的註解引用章節或編號 | 下一次修改這些檔案時改寫 |
| 間歇失敗的測試 | Presentation 在一次完整執行中有 1 個失敗、之後連跑都通過；`ReadingViewModelTests.Download_progress_is_reported_on_the_attachment_while_it_runs`（Phase 5）失敗過一次 | 持續觀察 |

## 給後續 Phase 的操作須知

- **改變郵件狀態**：一律經由 `IMailOperations.PerformAsync`（介面經 `MailOperationService`），不要直接寫郵件儲存或送 IMAP 命令；新的動作先在 `MailActionPlanner` 的策略表加列並寫表格化測試。規則、AI 與 MCP 的整理提案確認後也走這裡（規格 6.18）。
- **讀郵件的狀態**：清單、計數與閱讀區已依投影；要判斷郵件是否在某個集合中，用 `ThreadMessage.Collections`（識別碼），不要用顯示名稱 `Locations`。
- **資料夾結構的變更**：經由 `IFolderManagement`；執行者執行過任何資料夾命令就重新列出資料夾。新增依集合找出要重算郵件的寫入路徑時，要考慮以該集合為目的地或標籤的未結束操作（待定副本）。
- **端對端**：郵件操作的旅程以 `ServerMailbox` 直接以 IMAP 查 Dovecot、以 `FaultProxy` 的規則在指定命令之前切斷連線；需要鍵盤與前景的測試標為明確執行，以 `KeyboardInput`／`MouseInput` 送出（每個事件前確認前景）。資料夾窗格項目以 UI Automation 的 `Focus()` 成為命令的作用對象。
- **真實 Gmail**：驗證設定檔與驅動腳本在存放庫外（`%LOCALAPPDATA%\MailDesk.Verification\gmail`）；腳本的注意事項記在 `findings.md` 的「Phase 6 真實 Gmail 走查的發現」。

## 後續工作

Phase 7（撰寫與草稿）開始前要知道的事：

1. 草稿的捨棄經過本章的操作日誌（規格 6.18）；草稿資料夾在使用標籤的帳號是標籤。
2. 閱讀區的逐封命令與卡片按鈕、附件另存的間歇失敗記錄，適合在 Phase 7 動到閱讀頁與附件時一起處理。
3. 預設快捷鍵範本是 Outlook；單鍵快捷鍵（L、V 等）只在 Gmail 範本。
