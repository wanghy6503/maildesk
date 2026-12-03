# Wave 2 共同附錄：已整合的 Wave 1 API

Wave 1 已整合到 `feat/maildesk-rewrite`。下列型別是你可以直接使用的；細節以原始碼為準。

## 儲存核心（`src/MailDesk.Infrastructure/Storage/Core/`，命名空間 `MailDesk.Infrastructure.Storage`）

- `StorageConnectionFactory(string databasePath)`：`OpenWriteConnection()`、`OpenReadConnection()`（資料庫必須已存在且為 WAL）。
- `MigrationRunner(StorageConnectionFactory, string backupsDirectory, IReadOnlyList<Migration>, TimeProvider, ILogger<MigrationRunner>)`：`Migrate()`。產品的移轉清單是 `StorageSchema.Migrations`。
- `StorageWriter(StorageConnectionFactory, IEnumerable<ITransactionParticipant>, TimeProvider, ILogger<StorageWriter>)`：實作 `IStorageWriter` 與 `IChangeSetFeed`；專用執行緒；`Dispose()` 會等佇列清空。交易參與者依傳入的順序呼叫。
- `StorageReader(StorageConnectionFactory)`：實作 `IStorageReader`，唯讀連線池，在執行緒集區上執行。
- `AddStorageCore(this IServiceCollection)`：從容器中的 `ProfileLayout` 註冊以上全部；啟動流程要先 `Migrate()`。
- 測試輔助（`tests/MailDesk.Infrastructure.Tests/Storage/Core/`，`internal`）：`StorageScratch`（暫存目錄、`Runner(...)`、`WithDatabase(migrations)`、`Writer(...)`、`Reader()`）、`ManualTimeProvider`（手動推進的時間）、`Gate`、`RecordingLogger`。要用真正的資料庫時以 `new StorageScratch().WithDatabase(StorageSchema.Migrations)` 建立，再以 `Writer(participants: ...)` 帶入郵件儲存的交易參與者。
- 測試替身 `TestStorage` 仍然可用（記憶體資料庫、同步執行），適合不需要並行與真實時間的單元測試。

## 內容檔案區（`src/MailDesk.Infrastructure/Storage/Content/`）

- `ContentHash`（64 個小寫十六進位字元，`Parse`、`TryParse`、`Value`）。
- `ContentStore(string contentDirectory, ILogger<ContentStore>)`：`WriteAsync(Stream | ReadOnlyMemory<byte>)` 回傳 `StoredContent(Hash, Length)`；`TryOpenRead(hash, out Stream)`，檔案不存在時回傳 false；`CleanUpAsync(sources, reader, startedAt)`；`DeleteUnreferencedAsync(candidates, sources, reader)`。一個內容目錄只能有一個實例。

## 機密與帳號設定

- Core：`SecretId`、`ISecretStore`、`SecretReadResult`、`AccountConnectionSettings`、`IAccountSettingsStore`（`src/MailDesk.Core/Accounts/`）。
- Infrastructure：`DpapiSecretStore`、`AccountSettingsStore`。Wave 2 的任務不需要用到它們。

## 郵件儲存（`src/MailDesk.Infrastructure/Storage/Mail/`，命名空間 `MailDesk.Infrastructure.Storage.Mail`）

- `MailStore(TimeProvider)`：同時是 `ITransactionParticipant`（提交前重算郵件旗標、討論串、成員關係與計數，並記錄變更集）。**一定要把同一個實例當成交易參與者交給寫入者**，否則不會重算。所有寫入方法的第一個參數都是 `IWriteTransaction`：
  - 帳號：`AddAccount(t, NewAccount(address, displayName, AccountProvider))` → `AccountId`（同時建立星號與所有郵件兩個檢視集合）；`SetUsesLabels(t, account, bool)`（只能在帳號還沒有集合時）；`DeleteAccount(t, account)` → 不再被參照的雜湊。
  - 集合：`UpsertCollection(t, account, CollectionKind.Folder|Label, path, delimiter, CollectionRole detected)` → `FolderId`；`AssignRole(t, folder, role)`；`DeleteCollection(t, folder)`。
  - 郵件：`WriteMessage(t, account, IncomingMessage)` → `StoredMessage(Id, Thread, Created)`。`IncomingMessage` 有 `ProviderMessageId`、`ProviderThreadId`、`MessageIdHeader`、`InReplyTo`、`References`、`Subject`、`Addresses`（`MessageAddresses` 的 `From/To/Cc/Bcc/ReplyTo`，每項是 Core 的 `EmailAddress`）、`Date`、`ReceivedAt`、`Size`、`Parts`（`MessagePart(section, contentType, PartRole)`，另有檔名、字元集等選填屬性）。
  - 副本：`UpsertPlacement(t, message, folder, uidValidity, uid, PlacementFlagSet)`、`SetPlacementFlags(...)`、`RemovePlacement(t, folder, uidValidity, uid)`、`RemovePlacementsOutsideEpoch(t, folder, uidValidity)`。`PlacementFlagSet` 有 `Seen`、`Flagged`、`Draft`、`Answered`、`Forwarded`。
  - 標籤：`SetLabels(t, message, folders)`。
  - 內容：`WritePartContent(t, message, section, contentHash, size)`、`WriteRawContent(t, message, contentHash)`、`SetSnippet(t, message, text)`。
  - 清除與回收：`PurgeOrphans(t, minimumAge, limit)`、`EvictContent(t, receivedBefore, fetchedBefore, limit)`、`RemoveContentReferences(t, contentHash)`，前兩者回傳 `ContentRelease(MessageCount, UnreferencedHashes)`。
- `MailWriteLog`：以 `t.State<MailWriteLog>()` 取得，列出這個交易中 `Created`、`BodyWritten`、`Deleted` 的郵件識別碼（寫入方法執行時就已記錄，與參與者的順序無關）。郵件寫入後標頭欄位不會再改變。
- 內容參照來源：`MessagePartContentSource`、`RawMessageContentSource`（都可回收）。
- 測試輔助（`tests/MailDesk.Infrastructure.Tests/Storage/Mail/`，`internal`）：`MailFixture`（`TestStorage` 加 `MailStore` 與手動時間 `ManualTime`；`AddAccountAsync`、`CollectionAsync`、`DeliverAsync(account, folder, message, uid, flags)`、`WriteAsync(work, origin)`、`AssertConsistent()` 以從頭計算核對）、`TestMail.Message(...)` 與 `TestMail.Hash(seed)`、`FileMailDatabase`（WAL 檔案資料庫）、`MailOracle`（從頭計算）。量測 `MailStoreBenchmark` 只在明確要求時執行：寫入一萬封（50 封一個交易、不含全文索引）在 WAL 檔案資料庫約 2.3 秒。
