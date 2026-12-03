# P03-05 討論串清單的即時查詢（Effort：xhigh）

## 目標

以 SQLite 實作讀取契約 `IThreadListSource`（`src/MailDesk.Core/Mailbox/ThreadList.cs`）：把檢視描述解析為集合、以鍵集分頁讀取成員關係與討論串、訂閱變更集並在相關變更後重新查詢已載入的範圍、以識別碼比對差異回報新增／更新／移除／順序。外殼的 `ThreadListViewModel`（Phase 2）已經會套用 `ThreadListChange`，不需要另做可觀察集合的配接。

## 你獨佔的範圍

- `src/MailDesk.Infrastructure/Storage/Lists/`（命名空間 `MailDesk.Infrastructure.Storage.Lists`）
- `tests/MailDesk.Infrastructure.Tests/Storage/Lists/`

## 規格

`docs/SPEC.md` 2.1、2.4（清單變動的語意，特別是移除的原因）、3.8、3.9 第 1 ～ 5 點、3.12、3.13、3.20 的對應列。讀取契約的 XML 註解（世代、載入範圍以排序鍵為界、變動依發生順序送達、釋放後不再引發）。

## 設計要求

1. **檢視解析**（3.9 的表）：統一收件匣、草稿、寄件備份依帳號範圍內各帳號同角色的集合；星號、所有郵件依檢視集合；資料夾與標籤是它自己；有搜尋文字時沒有結果。
2. **分頁**：排序鍵是（成員關係的最後時間由新到舊、討論串識別碼由大到小）。每個集合各自以 `thread_folder_by_order` 索引做鍵集查詢（列值比較 `(last_message_at, thread_id) < (?, ?)`）再在程式中合併，避免多個集合的 `IN` 讓 SQLite 放棄索引順序而整體排序。篩選套用在成員關係列上。顯示用的欄位依 3.9 第 2 點：最後時間與未讀來自成員關係，其餘來自討論串（寄件者、收件者是 JSON）。待同步與需要處理一律為否。
3. **即時更新**（3.13）：訂閱 `IChangeSetFeed`；相關的判斷依討論串變更的前後集合、集合的結構變更與帳號變更；去抖動 50 毫秒、最遲 200 毫秒（以注入的 `TimeProvider` 計時，測試可以控制時間）；同一個查詢的載入更多與重新查詢依序執行；重新查詢界線以內（含界線）的範圍；以識別碼比對前後結果，內容相同的不算更新；移除原因依 3.13 第 4 點；沒有差異時不引發。變更集的處理常式在寫入者的執行緒上被呼叫，只能記錄與排程，不得在其中查詢資料庫。
4. **世代**：每次 `Open` 取得新的、較大的世代編號；結果與變動都帶這個編號；查詢釋放後丟棄進行中的結果、取消訂閱。
5. 讀取一律經由 `IStorageReader`。

## 驗收條件

- 差異測試：新增（在已載入範圍內與範圍外）、更新（內容改變與內容相同）、移除（本機操作與其他來源、混合來源的合併）、重新排序、界線上的項目被移除時界線不變、`HasMore` 的變化、跨帳號檢視在角色改變後重新解析。
- 過期結果被丟棄：查詢釋放後才完成的重新查詢不引發事件；載入更多與重新查詢交錯時順序正確。
- 檢視解析與篩選：每一種檢視種類與篩選至少一個測試；多個帳號的統一收件匣依排序鍵正確合併。
- 鍵集分頁的查詢計畫使用 `thread_folder_by_order`（以 `EXPLAIN QUERY PLAN` 斷言，不得出現整體排序的暫存 B 樹）。
- 一萬封資料下清單分頁的 p95：由 P03-07 的基準情境在整合時量測；你在回報中附上自己在一萬封資料下量到的第一頁與後續頁的時間（方法寫清楚）。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過，你的測試全部通過，連跑三次都通過（不依賴睡眠的時間湊巧；用可控制的時間）。

## 禁止

- 不修改契約檔、schema、其他任務的資料夾、`ThreadListViewModel` 與其他 Presentation 的程式。
- 不實作資料夾窗格（`IMailboxDirectory`）、討論串內容（`IThreadReader`）與相依注入的接線（P03-06）。

## 可用的 API 與測試資料

讀 `briefs/phase-03/w2-storage-core-api.md`（與本檔同一資料夾）。差異與檢視解析的單元測試可以用 `MailFixture`（`TestStorage`）以郵件儲存的 API 建立資料；去抖動、並行與世代的測試用真正的寫入者：`new StorageScratch().WithDatabase(StorageSchema.Migrations)`，`Writer(time, participants: mailStore)`、`Reader()`，時間用 `ManualTimeProvider`。一萬封資料的量測自行以郵件儲存的 API 建立（50 封一個交易），方法寫在回報中。
