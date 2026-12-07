# P11-11a 備份與還原（Effort：max）

先讀 `common.md`。規格：14.1、14.7、14.8（全部）、2.9 第 6 點、3.14（內容檔案區）、1.2 與 1.3（設定檔目錄、執行個體）。決策：ADR-0021。

另一個任務（P11-11b）同時實作「還原後的暫停」：資料表、閘門與各元件的檢查、還原核對頁。你們之間的介面由 Main 寫好：

- `src/MailDesk.Core/Restore/RestoreHold.cs`（`BackupScope`、`RestoreOrigin`、`IRestoreHold`）——只使用、不修改。
- `src/MailDesk.Infrastructure/Restore/RestoredDatabasePreparation.cs` 的 `Apply(connection, origin, restoredAt)`——目前是空的，由 P11-11b 實作；你在還原管線中**呼叫**它，不修改它。你的測試不依賴它的行為。
- `src/MailDesk.Presentation/Startup/IApplicationRestart.cs`——由 P11-04 同時實作；你的測試使用假的實作。

## 目標

1. **備份**（14.7）：兩種範圍（`BackupScope`）。
   - 資料庫以 SQLite 的線上備份取得快照（應用程式照常寫入）；在快照的副本上清空衍生內容與 AI 結果快取的資料表（找出實際的表名），之後 `VACUUM`。
   - 要包含的內容檔案：`UserData` 是所有 `IContentReferenceSource.IsEvictable == false` 的來源參照的雜湊（在快照副本上讀取，與快照一致）；`FullSnapshot` 是快照副本中所有來源參照的雜湊（不含被清空的衍生內容與 AI 快取參照的檔案）。複製時驗證雜湊；缺少或不符的記入清單而不中止。
   - 不包含：機密儲存的檔案、日誌、`temp`、還原暫存區、`before-restore-*`。找出設定檔目錄中每個檔案的歸屬，未知的檔案預設不包含並在回報中列出。
   - 檔案格式：ZIP，`manifest.json`（格式版本 1、建立時間、MailDesk 版本、schema 版本、範圍、每個項目的路徑、大小與 SHA-256、各類資料的數量、缺少的內容檔案）、`settings.json`、`mail.db`、`content/<雜湊>`。先寫到目的地旁的暫存檔，完成後重新讀取整個檔案驗證每個項目，通過才改為正式檔名；失敗或取消時刪除暫存檔。進度（位元組）與取消。
   - 建立前的估計：各範圍的大小與各類資料的數量（給頁面顯示）。
2. **檢查與盤點**（14.8 第 3、4 點）：讀取備份檔、驗證格式版本（較新的拒絕）、每個項目的雜湊、schema 版本（較新的拒絕）；產生盤點（帳號的名稱與位址、郵件數、草稿、待寄依狀態、本機排程、規則、範本、聯絡人、本機封存郵件、缺少的內容檔案數）。驗證失敗不寫入任何東西。
3. **還原到新的空資料夾**（14.8 第 1 點）：目標必須不存在或是空的資料夾；解出檔案、以既有的 `MigrationRunner` 把資料庫移轉到目前的版本、呼叫 `RestoredDatabasePreparation.Apply`、寫入內容檔案區與設定檔；任何一步失敗就刪除整個目標資料夾並說明。完成後提供「開啟還原的設定檔」：以 `--profile` 啟動另一個執行個體（不同的設定檔可以同時執行）。
4. **還原到目前的設定檔**（14.8 第 1、2 點）：只在目前的設定檔沒有任何帳號、草稿、待寄與本機封存郵件時提供。還原結果先完整寫到設定檔中的暫存區（例如 `restore-staging/`，完成時寫入完成標記）並驗證，然後呼叫 `IApplicationRestart.Restart()`。`Program` 在開啟資料庫與執行移轉**之前**檢查暫存區：有完成標記時把原有的資料（資料庫與它的 WAL、內容檔案區、設定檔）移到 `before-restore-<yyyyMMdd-HHmm>/`，再把暫存區換入；途中失敗時恢復原有的檔案、刪除暫存區並記錄（啟動照常以原有的資料進行）。沒有完成標記的暫存區刪除。**允許**在 `Program.cs` 加入這個最小的掛點（與 P11-04 會同時修改 `Program.cs`，請把你的程式放在獨立的類別，`Program` 只多一行呼叫）。
5. **設定中心的頁面**（分類「資料與維護」）：`backup`（順序 100）：範圍的選擇與估計、14.7 第 2 點的說明（範圍、不是伺服器信箱的備份、未加密、還原後要重新登入）、選擇儲存位置、進度與取消、結果。`restore`（順序 200）：選擇備份檔、驗證與盤點、目標的選擇（新的資料夾；符合條件時的目前設定檔）、進度、完成後的「開啟還原的設定檔」或重新啟動的說明。檔案與資料夾的選擇對話框放在 Desktop，經介面交給 ViewModel。

## 你擁有的範圍

- `src/MailDesk.Core/Backup/`（新增：給介面層的服務介面與結果型別）
- `src/MailDesk.Infrastructure/Backup/`（新增）
- `src/MailDesk.Presentation/Backup/`、`src/MailDesk.Desktop/Backup/`（新增：頁面與檢視、對話框、`Add…()` 註冊）
- `src/MailDesk.Desktop/Program.cs`：只限第 4 點的一行呼叫
- 測試：`tests/MailDesk.Infrastructure.Tests/Backup`、`tests/MailDesk.Presentation.Tests/Backup`、`tests/MailDesk.Integration.Tests/Backup`（需要時）

## 驗收條件

1. 往返：建立含帳號、郵件、草稿（含附件）、待寄、規則、範本、聯絡人、本機排程與不可回收內容的設定檔，以兩種範圍備份後還原到新資料夾：資料庫的使用者資料逐表相同（衍生內容與 AI 快取為空）、不可回收的內容檔案雜湊全部存在、`FullSnapshot` 另含可回收的內容；資料庫 `PRAGMA integrity_check` 為 ok。
2. 一致性：備份期間另一個執行緒持續寫入，備份出的資料庫通過完整性檢查，內容檔案清單與快照一致。
3. 機密：在測試的機密儲存中放入已知的機密字串，備份檔中每個項目（含 ZIP 內的每個檔案的解壓內容）都找不到它；機密儲存的檔案不在備份中。
4. 完整性：竄改備份檔的任一個項目（改一個位元組）、刪除一個項目、較新的格式版本、較新的 schema 版本，各自讓驗證失敗且目標資料夾沒有被建立或被完整移除。
5. 取消與失敗：取消備份後沒有留下暫存檔；還原途中失敗時目標資料夾被移除。
6. 還原到目前的設定檔：條件不成立時不提供；暫存區的換入（以測試資料夾模擬啟動前的掛點）成功時原有的檔案在 `before-restore-*`，途中失敗時原有的檔案恢復。
7. 頁面的 ViewModel 測試：說明文字、估計、進度、取消、錯誤的就地說明、條件不成立時不提供「目前的設定檔」。
8. Build、Format、架構測試與相關測試全部通過。
