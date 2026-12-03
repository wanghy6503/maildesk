# P03-06 讀取模型與接線（Effort：high）

## 目標

讓外殼在沒有 `--sample-data` 時改由資料庫供應資料：以 SQLite 實作資料夾窗格（`IMailboxDirectory`，即時）與討論串內容（`IThreadReader`），把儲存核心、郵件儲存、全文索引、內容檔案區、清單即時查詢組成一個註冊方法接進桌面程式；啟動時執行移轉，啟動後在背景清理內容檔案、每小時執行孤兒清除與快取回收。

## 你獨佔的範圍

- `src/MailDesk.Infrastructure/Storage/Reading/`（命名空間 `MailDesk.Infrastructure.Storage.Reading`）與 `src/MailDesk.Infrastructure/Storage/Maintenance/`
- `src/MailDesk.Infrastructure/Storage/MailboxStorageServiceCollectionExtensions.cs`（新檔：組合全部儲存元件的註冊方法）
- 桌面程式的接線：`src/MailDesk.Desktop/Program.cs` 中啟動與結束的儲存相關步驟、`src/MailDesk.Desktop/Shell/ShellServiceCollectionExtensions.cs` 中讀取介面的註冊
- Presentation：`src/MailDesk.Presentation/Mailbox/` 中資料夾樹顯示角色名稱的部分與對應的資源檔
- 對應的測試：`tests/MailDesk.Infrastructure.Tests/Storage/Reading/`、`Storage/Maintenance/`，`tests/MailDesk.Presentation.Tests/Mailbox/` 的相關測試，`tests/MailDesk.E2E.Tests/` 中新增的合成資料測試類別

## 規格

`docs/SPEC.md` 1.6 第 4 點（主視窗出現前的失敗）、2.1、3.1、3.7 第 4 點（孤兒清除）、3.9 第 6 ～ 10 點、3.10、3.11 第 10 ～ 13 點、3.13 第 6、7 點、3.14 第 4 ～ 6 點、3.20。

## 設計要求

1. **資料夾窗格**：帳號依排列順序；每個帳號的資料夾與標籤依 3.9 第 7、8 點組成樹（路徑與分隔字元推算上下層、名稱是最後一段、角色排序、一般項目依目前語系排列）；檢視集合不出現；計數取自集合的計數欄位；跨帳號計數是同角色集合的總和；角色 `all` 以 `FolderRole.Archive` 呈現。訂閱變更集，帳號或集合（含計數）有變更時引發 `Changed`，以 50／200 毫秒去抖動（注入的 `TimeProvider`）。
2. **角色名稱**：有角色的資料夾在資料夾窗格以在地化的角色名稱顯示，不使用伺服器上的名稱（3.9 第 9 點）。這是 Presentation 的責任；名稱進資源檔（台灣繁體中文與英文），範例資料的顯示不得因此改變（範例資料的名稱本來就與角色名稱相同，確認截圖沒有差異）。
3. **討論串內容**：只列存在的郵件（至少一份副本），依收信時間由舊到新；`IsUnread`、`IsDraft` 取郵件的旗標；附件是角色為附件的 MIME 部分；`Body` 依下載完整性。`GetBodyAsync`：取內文角色的部分（有 HTML 時用 HTML，否則純文字），以部分的字元集解碼；尚未下載、郵件不存在或內容檔案不存在時回傳 `null`（內容檔案不存在時另以維護請求修正參照，規格 3.14 第 5 點）。
4. **組合**：一個註冊方法加入儲存核心（`AddStorageCore`）、`MailStore`（同一個實例同時是服務與交易參與者）、全文索引的交易參與者（登錄在 `MailStore` 之後）、`ContentStore`（單一實例）、內容參照來源、清單即時查詢（P03-05）、資料夾窗格、討論串內容、維護服務。`--sample-data` 時維持範例資料，不開啟資料庫。
5. **啟動與結束**：程式啟動時、使用任何文字解碼之前登錄 `CodePagesEncodingProvider`（目前產品程式沒有登錄，Big5、GB18030 的內文會退回 UTF-8 解碼）。主視窗出現前執行 `MigrationRunner.Migrate()`；失敗（版本較新、備份失敗、移轉失敗、檔案毀損）時記錄、以既有的啟動失敗訊息視窗告知（文字進資源檔），結束代碼 1，資料庫不被修改。結束時釋放寫入者不得在介面執行緒上阻塞過久。
6. **維護**：啟動後在背景執行一次內容清理（`startedAt` 用系統時鐘，在服務建立時取得）；每小時以背景優先級執行孤兒清除（24 小時）與快取回收（收信 90 天、抓取 14 天，批次上限），提交後刪除不再被參照的內容檔案。失敗只記錄，不影響應用程式。

## 驗收條件

- 資料夾窗格：樹狀結構、排序、計數與跨帳號計數的測試；資料變更（新郵件、旗標、集合新增與改名、帳號新增）後 `Changed` 引發且新快照正確。
- 討論串內容：郵件順序、孤兒不出現、附件、內文解碼（UTF-8、Big5）、未下載與檔案遺失回傳 `null`。
- 組合後即時反映：以與桌面程式相同的註冊方法建立服務容器（暫存的設定檔目錄），經由寫入者與郵件儲存寫入，清單查詢與資料夾窗格都收到變更並讀到新資料。
- 外殼以合成資料庫啟動：端對端測試以郵件儲存建立一萬封的設定檔目錄（見下方「可用的 API」），以 `--profile` 啟動外殼，確認清單顯示討論串、可捲動到後面的頁、開啟討論串顯示郵件；輸出截圖（只擷取受測視窗）。不得取得前景、不得送出按鍵（需要按鍵的驗證標為明確執行）。
- 啟動時移轉失敗的端對端測試（版本較新的資料庫）：結束代碼 1、資料庫檔案不變。
- `pwsh scripts/check.ps1 -Check Build,Format,Test,E2E` 通過；E2E 中原有的測試照常通過。

## 禁止

- 不修改 P03-05、P03-07、P03-08 與 Wave 1 的元件；需要它們改變時在回報中提出。
- 不修改讀取契約（`src/MailDesk.Core/Mailbox`）的介面；必要時在回報中提出。

## 可用的 API

讀 `briefs/phase-03/w2-storage-core-api.md`（與本檔同一資料夾），另外：

- 清單即時查詢（`Storage/Lists`）：`ThreadListSource(IStorageReader, IChangeSetFeed, TimeProvider, ILogger<ThreadListSource>)` 實作 `IThreadListSource`，註冊為單一實例（世代以實例計算）。去抖動、相關判斷的作法可以參考它，資料夾窗格的即時通知用同樣的方式（處理常式在寫入者的執行緒上只記錄與排程，不讀資料庫）。
- 全文索引（`Storage/Search`）：`SearchIndex(ContentStore)` 是交易參與者，登錄在 `MailStore` 之後。
- 當機一致性的子程序（`tests/MailDesk.StorageCrashHost/Program.cs` 的 `Open`）示範了產品的參與者順序：`[mailStore, new SearchIndex(content)]`。
- 合成資料產生器（P03-07）仍在開發，**不要依賴它**。端對端測試需要的一萬封資料，在測試中以郵件儲存與寫入者直接建立（約 3 秒）；E2E 測試專案目前只以 `ReferenceOutputAssembly="false"` 參考桌面程式，需要時加入對 `MailDesk.Infrastructure` 的參考（回報中註明）。產生器整合後由 Main 決定是否改用它。

## 同時進行的工作

P03-07（`tools/MailDesk.SyntheticMail`、PerfLab 的情境）在另一個 worktree 執行；不要碰它的範圍。
