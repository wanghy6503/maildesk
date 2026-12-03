# P03-02 儲存核心（Effort：xhigh）

## 目標

實作郵件資料庫的儲存核心：連線工廠與連線設定、移轉執行器（升級前備份）、分優先級的單一寫入者（實作 `IStorageWriter` 與 `IChangeSetFeed`）、唯讀連線的讀取（實作 `IStorageReader`）、截斷式檢查點。它取代測試替身 `TestStorage`，成為產品中唯一的寫入路徑。

## 你獨佔的範圍

- `src/MailDesk.Infrastructure/Storage/Core/`（新資料夾，命名空間仍為 `MailDesk.Infrastructure.Storage`）
- `tests/MailDesk.Infrastructure.Tests/Storage/Core/`
- 可以新增 `src/MailDesk.Infrastructure/Storage/Core/StorageServiceCollectionExtensions.cs`，提供註冊儲存核心的擴充方法；不要修改桌面程式的註冊（Main 在之後的任務接線）。

## 規格

- `docs/SPEC.md` 3.1、3.11（全部）、3.12、3.20 的對應列；ADR-0005 決策第 4 ～ 8 點。
- `docs/notes/sqlite-fts-verification.md` 中 WAL 與單一寫入者的量測：持續有讀取時 WAL 會長到數百 MB、被動檢查點不會縮小檔案；內附建置預設 `synchronous=FULL`，必須在每條連線明確設定。

## 設計要求

1. **寫入者執行緒**：一條專用的執行緒（不是執行緒集區）持有唯一的寫入連線。佇列依優先級（`Interactive` > `Sync` > `Background`）、同優先級依提交順序。`ExecuteAsync` 回傳的工作要以 `TaskCreationOptions.RunContinuationsAsynchronously` 完成，呼叫端的接續動作不得在寫入者執行緒上執行。
2. **交易**：`BEGIN IMMEDIATE`；執行工作 → 依登錄順序呼叫 `ITransactionParticipant.BeforeCommit` → 提交 → 若 `Changes` 不是空的，以遞增的序號建立變更集並依序呼叫處理常式 → 完成請求。工作或參與者擲出例外時回復、不發布、例外交給呼叫端；回復本身失敗時要重新開啟寫入連線，寫入者不能因此停擺。請求在開始前取消則以取消完成、不執行。
3. **變更集處理常式**：在寫入者執行緒上呼叫；處理常式擲出的例外記錄後忽略；取消訂閱在處理常式執行中也安全。
4. **檢查點**：佇列清空、距上次嘗試至少 5 秒時執行 `PRAGMA wal_checkpoint(TRUNCATE)`；忙碌（有讀取交易）時不等待，下次再試。要有測試證明持續讀寫後、讀取結束且寫入閒置時 WAL 會被截斷。
5. **讀取**：唯讀連線（可以集區化），每次讀取在一個讀取交易中完成，不在呼叫端的執行緒上執行。要有測試證明：寫入交易進行中的讀取看到提交前的資料；收到序號 N 的變更集之後開始的讀取看得到第 N 次提交。
6. **連線設定**：每條連線明確設定 WAL、`synchronous=NORMAL`、外鍵開啟、`busy_timeout` 5 秒、`journal_size_limit` 64 MiB；有測試讀回實際值。
7. **移轉**：以 `StorageSchema.Migrations` 為輸入（測試可以注入自訂的移轉清單）。每個移轉與 `user_version` 的更新在同一個交易；已有資料（版本大於 0）時先以 `VACUUM INTO` 備份到 `backups/mail-v<原版本>-<UTC yyyyMMddHHmmss>.db`，只保留最近三份；備份失敗不移轉；版本比支援的新、或移轉失敗時擲出明確的例外型別（啟動流程據此以結束代碼 1 結束，資料庫不被修改）；已是最新版本時不做任何事。
8. **關閉**：釋放時把已排入的請求執行完畢再關閉連線；之後的新請求以 `ObjectDisposedException` 失敗。
9. **日誌**：使用 `Microsoft.Extensions.Logging` 的 `ILogger` 與 `[LoggerMessage]`（參考 `src/MailDesk.Infrastructure/Settings/JsonSettingsStore.cs`）。記錄移轉、備份、檢查點失敗、處理常式的例外；不記錄任何資料內容。

## 驗收條件

- 測試涵蓋：寫入順序與優先級（高優先級的請求在排隊中的低優先級請求之前執行）、交易中途失敗回復、參與者擲出例外回復、開始前取消、變更集的序號與順序、空交易不發布、處理常式例外隔離、移轉可重複執行（第二次不做任何事）、升級前備份與保留三份、版本較新時拒絕且檔案不變、移轉中途失敗維持原版本、寫入期間並行讀取、檢查點截斷 WAL、連線設定的實際值。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過；你新增的測試全部通過，連跑三次都通過（寫入與讀取的並行測試不得依賴睡眠的時間湊巧）。
- 用 `TestStorage` 的三個契約測試（`TestStorageTests`）的同樣情境，對你的寫入者也寫一份，證明兩者行為一致。

## 禁止

- 不修改 `TestStorage.cs`、契約檔、`0001_initial.sql`。
- 不實作郵件、內容檔案、機密的任何邏輯（各有其他任務負責）。
