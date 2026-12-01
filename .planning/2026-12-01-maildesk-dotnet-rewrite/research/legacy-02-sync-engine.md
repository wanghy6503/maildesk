# Legacy 研究 02：Mailspring-Sync 同步引擎的實際行為與啟發式規則

> 分析對象：`https://github.com/Foundry376/Mailspring-Sync`，commit **`beea1dba87d8a8cf82e1d34e06e4f19a75df0b50`**（2026-11-12，"Harness: populate Dovecot and Cyrus with one MULTIAPPEND…"），也就是 Legacy 子模組釘選的版本。只用 sparse checkout 取了 `MailSync/` 與根目錄檔案，`Vendor/`（mailcore2、libetpan）**沒有**取得。
> 引用格式：`路徑:行號`，路徑相對於 Mailspring-Sync 根目錄。
> 標記：**[確認]** 表示程式碼已確認；**[推論]** 表示依程式碼推得、沒有直接證據；**[未確認]** 表示要看 Vendor 或執行期行為才能判定。
> 上游根目錄的 `CLAUDE.md` 對 placement 模型有詳細的不變量說明，是很好的補充文件。本報告的事實一律以 `.cpp/.hpp` 為準。

---

## 1. 程序模型

**結論：一個帳號跑一個 `mailsync` 程序。程序內有 5～7 條長駐執行緒，透過 stdin（JSON 指令）／stdout（JSON delta）和 Electron 溝通，遇到不可重試的錯誤就直接用 `abort()` 結束，由用戶端判斷是否重新啟動。**

### 1.1 執行模式（`--mode`）

| 模式 | 行為 | 結束碼 | 證據 |
|---|---|---|---|
| `migrate` | 開 `MailStore`、執行 `migrate()`，stdout 印 `{"error":null}` 或錯誤 | 0／1 | `MailSync/main.cpp:1233-1238`, `:647-658` |
| `install-check` | 依序檢查：連到 identity server `/ping`（HTTP）、imap.gmail.com:993（TLS）、smtp.gmail.com:465（SASL 機制，用假帳密）、imap.shaw.ca（舊式 TLS 降級階梯）、libtidy（僅 Linux）、tzdata（墨西哥城 2022 規則） | 0／1 | `MailSync/main.cpp:660-943` |
| `reset` | `resetForAccount`：逐表刪除該帳號資料，最後執行 `VACUUM` | 0／1 | `MailSync/main.cpp:1271-1276`, `MailSync/MailStore.cpp:667-679` |
| `test` | 驗證帳號：IMAP 連線＋LIST，確認 Gmail 有 `all` role、其他帳號有 `inbox` role；接著驗證 SMTP（`smtp_verification=="login"` 時只登入，否則用 `checkAccount` **真的寄一封測試信**）；`graph_send` 帳號改為讀 Graph Sent Items。輸出 `{error, error_service, log, account, certificates?, error_advice?}` | 0／1 | `MailSync/main.cpp:433-645` |
| `sync` | 正式同步，見 1.2 | 正常不會結束 | `MailSync/main.cpp:1359-1399` |
| `calendar` | **出現在 usage 說明中，但沒有任何實作**；程式會直接走到 `return 0` | 0 | `MailSync/main.cpp:159` 對照 `:1230-1401` **[確認]** |

其他參數與環境變數：

- `--identity`／`--account`：JSON 字串。沒有給就從 stdin 讀一行（`main.cpp:1246-1286`）。`identity` 可以是字串 `"null"`，代表未登入 Mailspring ID，此時 metadata 功能全部停用（`main.cpp:1288-1290`）。
- `--orphan`：不讀 stdin，log 改印到 stdout（`main.cpp:1306`, `:1394-1398`）。
- `--verbose`：記錄所有 IMAP／SMTP 流量（AUTH 除外），每段連續送出的資料只保留前 4 KB（`MailSync/MailUtils.cpp:855-923`）。
- 必要的環境變數：`CONFIG_DIR_PATH`、`IDENTITY_SERVER`（`main.cpp:1217-1223`）。資料庫路徑是 `CONFIG_DIR_PATH/edgehill.db`（`MailSync/MailStore.cpp:94`）。
- 選用的環境變數：`MS_GRAPH_URL`、`MS_OAUTH_TOKEN_URL`、`GMAIL_CLIENT_ID/SECRET`、`ORPHAN_SWEEP_MAX_WAIT`、`WORKER_STATE_EVENTS=1`（測試用，見 1.4）、`CALENDAR_SYNC_NOW`。
- 防止被 fork 濫用：執行檔路徑必須包含 `mailspring` 字樣，否則回傳 **2**（`main.cpp:1187-1195`）。.NET 版不需要保留。
- Log：`mailsync-<accountId>.log`，達 5 MB 輪替，保留 3 份（`main.cpp:1316-1320`）。critical 等級另外送到 stderr，用戶端會收集起來做當機回報（`main.cpp:1338-1342`）。

### 1.2 執行緒配置（`--mode sync`）

| 執行緒 | 建立位置 | 職責 | 睡眠／節奏 |
|---|---|---|---|
| `main` | `main.cpp:1395` | stdin 指令迴圈；執行任務的 **performLocal** | 阻塞在 `getline` |
| `background`（bgWorker） | `main.cpp:1364-1368` | 依 `帳號 id 首字元` 延遲 0～4 秒啟動（`MailSync/Models/Account.cpp:33-40`）。第一次執行 `releaseUnattemptedBodyFetches` 和 `syncFoldersAndLabels`，然後才建立 foreground 執行緒；之後 `while(syncNow())` 跑完所有資料夾（`main.cpp:250-322`） | 一輪跑完睡 **120 秒**，或被 wake 喚醒（`main.cpp:320`） |
| `foreground`（fgWorker） | `main.cpp:281-287` | `idleCycleIteration`：處理 `need-bodies` → 連線／登入 → 執行所有 `status="remote"` 任務的 **performRemote** → 同步 inbox（沒有 inbox 時改用 `all`）→ IDLE（`MailSync/SyncWorker.cpp:123-352`） | IDLE 被中斷或結束後立即重跑；出錯時睡 120 秒（`main.cpp:239-242`） |
| `calContacts` | `main.cpp:1369-1382` | 依序：Google People（gmail）、Microsoft Graph 聯絡人、CardDAV、Graph 日曆或 CalDAV | 先等 15 秒加 startDelay；日曆每 **15 分鐘**、聯絡人每 **75 分鐘**一輪（`main.cpp:346-357`）；**不理會** wake |
| `metadata` | `main.cpp:1383-1387` | identity server 的 metadata 長連線串流 | 退避序列見第 7 章 |
| `metadataExpiration` | `main.cpp:1388-1392` | 掃 `ModelPluginMetadata.expiration` 並送出 `metadata-expiration` delta | 動態計算，見第 7 章 |
| `search`（隨需建立） | `main.cpp:1088-1097` | `search-remote` 使用**獨立的 IMAP 連線** | 閒置 300 秒後斷線（`MailSync/SearchWorker.cpp:24`） |
| `calendar`（隨需建立） | `main.cpp:1059-1086` | `sync-calendar` 觸發的單次日曆同步；同時送來的多個請求會合併處理 | — |
| `DeltaStreamFlush`（暫時性） | `MailSync/DeltaStream.cpp:166-171` | 定時清空 delta 緩衝區 | — |

- 每條 worker 執行緒各自持有一個 `MailStore`，也就是一條 SQLite 連線，並用 `assertCorrectThread()` 強制單執行緒使用（`MailSync/MailStore.cpp:647-665`）。
- 每個帳號**至少 2 條 IMAP 連線**（bg 和 fg），搜尋時再多 1 條 **[確認]**。

### 1.3 stdin 指令全集（每行一個 JSON）

| `type` | 酬載 | 行為 | 證據 |
|---|---|---|---|
| `queue-task` | `{task:{…}}` | 把 `task.v` 設為 0，在 main 執行緒跑 `performLocal`；300 ms 防抖後中斷 fg 的 IDLE，讓它去跑 performRemote | `main.cpp:1004-1025` |
| `cancel-task` | `{taskId}` | 設定 `should_cancel=true`。只在 performRemote **開始前**，或長任務自行檢查時才有效 | `main.cpp:1027-1031`, `MailSync/TaskProcessor.cpp:1030-1038` |
| `wake-workers` | — | `bgWorkerShouldMarkAll=true`、喚醒所有睡眠中的 worker（包含 metadata 到期檢查）、中斷 IDLE | `main.cpp:1033-1047`, `MailSync/MailUtils.cpp:1152-1163` |
| `need-bodies` | `{ids:[…]}` | 排入 fg 佇列後中斷 IDLE。**fgWorker 還沒建立時會被直接忽略** | `main.cpp:1049-1057` |
| `sync-calendar` | — | 開一條執行緒只同步日曆（不含聯絡人） | `main.cpp:1059-1086` |
| `search-remote` | 搜尋條件 | 交給 SearchWorker；新請求會取代正在進行的請求 | `main.cpp:1088-1097` |
| `search-remote-cancel` | `{searchId}` | 取消搜尋 | `main.cpp:1099-1101` |
| `test-crash`／`test-segfault` | — | 測試用，故意讓程序當掉 | `main.cpp:1103-1108` |

- stdin 中斷超過 **30 秒**時，視為父程序已經消失，以 **exit(141)** 結束（`main.cpp:983-998`）。
- 指令迴圈中只要出現任何未捕捉的例外就 `abort()`（`main.cpp:1112-1115`）。

### 1.4 stdout delta 格式與批次化

- 一行一個 JSON：`{"type":"persist"|"unpersist"|"metadata-expiration","modelClass":"Message",…,"modelJSONs":[…]}`（`MailSync/DeltaStream.cpp:101-108`、`MailSync/DeltaStream.hpp:32-34`）。
- 特殊的 modelClass：`ProcessAccountSecretsUpdated`（refresh token 更新時，回傳整個 account JSON）、`ProcessIdentityRefreshNeeded`、`ProcessSearchResult`、`ProcessState`（`connectionError`）（`DeltaStream.cpp:210-238`）。
- **合併規則**：緩衝區型別是 `map<modelClass, vector<DeltaStreamItem>>`。同 class、同 type 的 delta 會併到同一個 item；同 id 的物件以**合併 key** 的方式覆寫，所以先前帶過的 `body`、`rulesReady` 不會被後面的 delta 蓋掉（`DeltaStream.cpp:69-99`, `:187-196`）。
- **送出時機**：`flushWithin(ms)` 取所有請求中最早的截止時間（`DeltaStream.cpp:153-185`）。main 執行緒的 store 延遲是 **5 ms**（`main.cpp:963`），SyncWorker 是 **500 ms**（`SyncWorker.cpp:80`），其他 store 預設也是 500 ms（`MailStore.cpp:100`）。
- **交易**：交易期間產生的 delta 會先累積，commit 後才送出；rollback 時直接丟棄（`MailStore.cpp:826-877`, `:1549-1555`）。`unsafeEraseTransactionDeltas()` 用在只改引擎內部欄位的情況（`MailStore.cpp:855-857`）。
- Message delta 額外帶的欄位：`body`（剛抓到或 rulesReady 時）、`fullSyncComplete`（已棄用）、`rulesReady`、`headersSyncComplete`（v==1 時）（`MailSync/Models/Message.cpp:604-624`）。
- **[推論] 跨 class 的順序不保證**：flush 時依 `std::map` 的 key（class 名稱的字母順序）輸出，例如 Message 一定排在 Thread 前面，不管實際寫入順序為何（`DeltaStream.cpp:142-151`）。
- 測試模式（`WORKER_STATE_EVENTS=1`）會額外輸出 `{"type":"worker-state",…}`（`DeltaStream.cpp:247-263`）。
- 雜訊：Gmail 標籤找不到時，`cout << "IMPORTANT --- Label not found"` 會把**非 JSON 文字**直接寫進 stdout（`MailSync/MailUtils.cpp:580`）。

### 1.5 錯誤分類、重試與結束碼

| 情況 | 處理 | 證據 |
|---|---|---|
| mailcore `ErrorConnection` | 可重試，並標記 offline → `ProcessState.connectionError=true` | `MailSync/SyncException.cpp:51-54`, `main.cpp:236-238` |
| `ErrorParse`、`ErrorFetch` | 可重試（作者假設是連線被突然切斷） | `SyncException.cpp:55-62` |
| 其他 mailcore 錯誤（Authentication、Certificate、NonExistantFolder…） | **不可重試 → `abort()`**，帳號進入錯誤狀態 | `SyncException.cpp:45-63`, `main.cpp:233-235`, `:307-309` |
| `ErrorAuthentication`（登入被拒） | 同一段事件內（間隔 ≤10 分鐘）依序等 **30 秒、120 秒**重試，OAuth 帳號會先作廢快取的 token；第三次才 abort。wake 至少要等 30 秒後才能提前結束等待 | `main.cpp:165-216` |
| curl 傳輸錯誤（無法解析、連線、逾時、SSL…） | 可重試＋offline | `SyncException.cpp:21-43` |
| HTTP 非 2xx | 可重試，除了 401／403，或回應含 `invalid_grant` | `MailSync/NetworkRequestUtils.cpp:357-366` |
| 可重試錯誤 | bg／fg 都睡 120 秒（或等到 wake） | `main.cpp:239-242`, `:319-320` |

結束碼整理：0＝正常；1＝參數或設定錯誤、test／install-check 失敗；2＝執行檔名稱檢查失敗；141＝stdin 遺失；SIGABRT＝不可重試的錯誤或未捕捉的例外（用戶端依此重新啟動或顯示錯誤）。

---

## 2. SQLite schema

**結論：所有模型都採用「`data` JSON 胖欄位＋少數可查詢欄位」的雙寫模式。schema 版本記在 `PRAGMA user_version`，目前是 17。V10 引入 `MessageFolder`（placement），讓同一封信可以有多份實體副本。連線設定為 WAL、`synchronous=NORMAL`，所有帳號程序與 Electron 用戶端共用同一個 `edgehill.db`。**

### 2.1 連線設定與版本機制

- 連線 pragma：`journal_mode=WAL`、`page_size=4096`、`cache_size=10000`、`synchronous=NORMAL`、`journal_size_limit=64MB`、`busy_timeout=60s`（`MailSync/MailStore.cpp:107-124`）。
- 交易一律使用 `BEGIN IMMEDIATE`（`MailStore.cpp:95`），寫入鎖等待超過 1 秒或持有超過 100 ms 會記 `[BUSY]`／`[SLOW]` log（`MailSync/MailStoreTransaction.cpp:42-59`）。
- 版本：`CURRENT_VERSION = 17`（`MailStore.cpp:127`），`migrate()` 依版本逐段執行（`MailStore.cpp:222-292`）。各版內容：V1 建表；V3 `MessageBody.fetchedAt`；V4 清除已完成的任務並建 `TaskByStatus`；V6 重建 Event；V7 `icsuid`；V8 聯絡人與群組；V9 `recurrenceId`；V10 placement（單一交易，事先檢查磁碟空間要有 DB 的 1.5 倍，`MailStore.cpp:340-396`）；V11 重算 thread 計數；V13 修正聯絡人姓名；V14 重建 ThreadReference 成 WITHOUT ROWID 並重新鍵入搜尋表；V16 重算聯絡人 refs；V17 重算 Event 起訖時間。
- 只升級、不降版（`MailStore.cpp:288-292`）。每 **30 天**執行一次 FTS `optimize` 加 `VACUUM`（`MailStore.cpp:128-129`, `:294-323`）。
- 用戶端會監看 stdout 的 `"\nRunning Migration"` 字串來顯示進度視窗（`MailStore.cpp:360-362` 等處）。

### 2.2 資料表一覽（最終形狀）

| 資料表 | 欄位（DDL） | 用途／備註 | 證據 |
|---|---|---|---|
| `_State` | id PK, value | KV 儲存：`VACUUM_TIME`、`cursor-<aid>`（metadata 游標）、`gsynctoken-*`、`graph-contacts-delta-*` | `MailSync/constants.h:104`, `MailStore.cpp:758-775` |
| `Account` | id, data, accountId, email_address | **引擎不寫入**（`Account::columnsForQuery` 是 `assert(false)`） | `constants.h:184`, `MailSync/Models/Account.cpp:208-221` |
| `Folder`／`Label` | id, accountId, version, data, path, role, createdAt, updatedAt | Label 繼承 Folder（`MailSync/Models/Label.hpp:24`）；engine 寫入 id, data, accountId, version, path, role | `constants.h:113-131`, `MailSync/Models/Folder.cpp:61-68` |
| `Thread` | id, accountId, version, data, gThrId, subject, snippet, unread, starred, firstMessageTimestamp, lastMessageTimestamp, lastMessageReceivedTimestamp, lastMessageSentTimestamp, inAllMail, isSearchIndexed, participants, hasAttachments | 引擎**不寫** `snippet`、`participants`、`isSearchIndexed` 這三個欄位（`hasAttachments` 存的是附件數） | `constants.h:133-150`, `MailSync/Models/Thread.cpp:341-357` |
| `ThreadReference` | (accountId, headerMessageId, threadId) PK, WITHOUT ROWID | Message-ID → thread 的反查表 | `constants.h:161-165`, `:378-387` |
| `ThreadCategory` | (id, value) PK, inAllMail, unread, lastMessageReceivedTimestamp, lastMessageSentTimestamp | thread 與 folder／label 的關聯；用戶端的列表查詢走這張表 | `constants.h:167-178`, `Thread.cpp:359-389` |
| `ThreadCounts` | categoryId PK, unread, total | 各資料夾的徽章計數；Folder 第一次儲存時 `INSERT OR IGNORE`，之後以差量 `UPDATE` 維護 | `constants.h:180`, `Folder.cpp:70-79`, `Thread.cpp:391-418` |
| `ThreadSearch` | FTS5(`porter unicode61`): content_id UNINDEXED, subject, to_, from_, categories, body | thread 全文索引，見第 9 章 | `constants.h:182` |
| `Message` | id, accountId, version, data, headerMessageId, gMsgId, gThrId, subject, date, draft, unread, starred, replyToHeaderMessageId, threadId | 引擎**不寫** `gThrId`、`replyToHeaderMessageId`（欄位存在，但不在 `columnsForQuery` 中，所以一律是 NULL） | `constants.h:186-200`, `MailSync/Models/Message.cpp:498-512` |
| `MessageFolder`（V10） | rowid PK, accountId, messageId, folderId, remoteUID, unread, starred, draft, remoteXGMLabels(JSON), pendingFolderId | **placement 的正本來源**。`(accountId, folderId, remoteUID)` 在 `remoteUID>0` 時唯一 | `constants.h:271-287`, `:358-365` |
| `MessageOrphan`（V10） | messageId PK, accountId, since | 沒有任何 placement 的信件，等待清除 | 同上 |
| `MessageBody` | id PK, value, fetchedAt | 內文（HTML 或純文字）。`value IS NULL` 表示「已預約或抓取失敗」的佔位列 | `constants.h:213`, `:227` |
| `File` | id, version, data, accountId, filename | 附件的中繼資料；實體檔案放在 `files/<id[0:2]>/<id[2:4]>/<id>/<name>` | `constants.h:106`, `MailSync/MailUtils.cpp:532-558` |
| `Contact` | id, data, accountId, email, version, refs, hidden, source, bookId, etag | source 可為 `mail`／carddav／gmail／graph | `constants.h:215`, `:247-257` |
| `ContactSearch` | FTS5: content_id, content | rowid 由 id 雜湊得到（`searchRowIdForId`） | `constants.h:219`, `MailUtils.cpp:702-711` |
| `ContactGroup`／`ContactContactGroup`／`ContactBook` | 見 V8 | — | `constants.h:254-256` |
| `Calendar` | id, data, accountId | — | `constants.h:221` |
| `Event` | id, data, accountId, etag, calendarId, recurrenceStart, recurrenceEnd, icsuid, recurrenceId | 一列代表一個 VEVENT | `constants.h:238-262`, `MailSync/Models/Event.cpp:216-219` |
| `EventSearch` | FTS5: title, description, location, participants | — | `constants.h:111` |
| `ModelPluginMetadata` | (value=pluginId, id) PK, accountId, objectType, value, expiration | metadata 的索引表，正本在模型的 `data.metadata[]` 中 | `constants.h:207-209`, `MailSync/Models/MailModel.cpp:151-211` |
| `DetatchedPluginMetadata`（原文拼字如此） | (objectId, accountId, pluginId) PK, value, version | 模型還不存在時先寄放，模型第一次儲存時才掛上去 | `constants.h:211`, `MailModel.cpp:139-149` |
| `Task` | id, version, data, accountId, status | 狀態值：local／remote／complete／cancelled | `constants.h:223`, `:233` |

主要索引：`ThreadUnreadIndex`／`ThreadStarredIndex`（部分索引，條件 `inAllMail=1`）、`ThreadGmailLookup`、`MessageListThreadIndex(threadId,date)`、`MessageListHeaderMsgIdIndex`、`MessageListDraftIndex`、`MessageListDateIndex(accountId,date DESC)`、`MessageFolderUIDIndex`（唯一、部分）、`MessageFolderMessageIndex`、`MessageOrphanSinceIndex`（`constants.h:152-205`, `:358-365`）。

### 2.3 `data` JSON 與獨立欄位並存的模式

- `MailStore::save()` 會先遞增 `v`，`v>1` 用 UPDATE、否則 INSERT；接著把**整份 JSON** 和該模型宣告的欄位一起綁定（`MailStore.cpp:879-940`, `MailModel.cpp:127-137`）。因此 JSON 才是正本，欄位只是為了查詢而複製出來的值。
- Message `data` 的常用 key：`id, aid, v, __cls, hMsgId, subject, date, from/to/cc/bcc/replyTo, folders{folderId:bits}, labels[], unread, starred, draft, threadId, gMsgId, rthMsgId, fwdMsgId, files[], snippet, plaintext, extraHeaders{}, hListUnsub, hListUnsubPost, hImportance, metadata[], _sa（syncedAt）, _suc（未同步變更數）, rr（rules 狀態）, _asc（已附加的 Sent 副本）`（`Message.cpp:60-131`, `MailSync/MailProcessor.cpp:525-566`, `MailSync/TaskProcessor.cpp:2930`）。
- Thread `data`：`subject, lmt, fmt, lmst, lmrt, lmrt_is_fallback, gThrId, unread, starred, inAllMail, attachmentCount, searchRowId, folders[{…folder JSON, _refs, _u}], labels[{…,_refs,_u}], participants[]`（`Thread.cpp:23-49`）。
- placement 的 bit 定義：1＝未讀、2＝星號、4＝草稿（`MailSync/Placement.hpp:24-26`）。

---

## 3. IMAP 同步演算法

**結論：bg worker 依固定的 role 順序逐一處理資料夾，用 STATUS 判斷變化。初次同步從 UIDNEXT 往 UID 1 分塊回掃。之後在 CONDSTORE+QRESYNC 伺服器上走 `CHANGEDSINCE/VANISHED`，否則用「新信（UIDNEXT 增加）、淺掃（頂部 400 個 UID，2 分鐘）、深掃（整個資料夾，10 分鐘）」三層輪詢。刪除偵測靠比對範圍或 VANISHED，並以 placement 加孤兒清除的方式延遲刪信。fg worker 只負責 inbox：做快速同步後進入 IDLE。**

### 3.1 資料夾列舉與 role 判定（`syncFoldersAndLabels`，`MailSync/SyncWorker.cpp:860-1164`）

1. 執行 `LIST "" "*"`。若回 NO（`ErrorNonExistantFolder`），改成以 `ErrorConnection` 拋出，視為可重試；O365 在暫時性故障時會這樣回應（`SyncWorker.cpp:883-896`）。
2. 若 `create_helper_folders` 為 true（預設），確保 `Mailspring/Snoozed` 存在，必要時先建立容器資料夾 `Mailspring`（可用 `containerFolder` 自訂）（`SyncWorker.cpp:907-949`）。
3. 移除帶 `\NoSelect` 的資料夾（`:971-977`）。伺服器重複列出的資料夾（雜湊到同一個 id）只保留第一個，並合併兩者的 flags（`:841-858`）。
4. **Gmail**（以 `X-GM-EXT-1` capability 判斷，而不是看 provider）：只有 `\All`、`\Spam`（含 Junk）、`\Trash` 被當成 **Folder** 來同步，其餘一律是 **Label**（`:995-998`）。role 只依 `GMAIL_SYSTEM_MAILBOXES` 的 LIST 屬性決定（`constants.h:474-489`），`INBOX` 依名稱判斷；`snoozed` 給第一個 Mailspring Snoozed 標籤；**每一輪都重設** role，所以使用者手動改的 role 不會保留（`MailSync/MailUtils.cpp:487-521`, `SyncWorker.cpp:1027-1032`）。
5. **非 Gmail**：依 `roles()` 的順序 `all, sent, drafts, spam, important, starred, archive, inbox, trash, snoozed`（`MailUtils.cpp:371-373`）逐一指派，但**已經有人擁有的 role 就跳過**，所以使用者的選擇會被保留（`SyncWorker.cpp:1036-1100`）。先依 RFC 6154 flags 比對（`MailUtils.cpp:394-428`），再依路徑比對：
   - Mailspring 容器資料夾的子資料夾，名稱直接當作 role（`[Mailspring]/X`、`Mailspring/X`、自訂容器）（`MailUtils.cpp:469-485`）。
   - 去掉 namespace 前綴後做 mUTF-7 解碼、轉小寫，再查 `COMMON_FOLDER_NAMES`（多語系對照，例如 `deleted items`、`gelöscht`、`垃圾邮件`→spam、`보낸편지함`→sent、`junk e-mail`…）（`MailUtils.cpp:444-466`, `constants.h:396-463`）。
6. 伺服器上已經不存在的資料夾：先分批 detach 其中的 placement（只剩這份副本的信件立即刪除），再刪除資料夾本身（`SyncWorker.cpp:1102-1160`）。
7. **重複的 `\All`**：非 Gmail 的 `\All`（例如 ProtonMail Bridge 的 All Mail）只建立資料夾、**不做同步**（`MailUtils.cpp:381-384`, `SyncWorker.cpp:514-522`）。
8. 資料夾 ID 的算法：`base58(SHA256(accountId + ":" + path)[0..30])`，**path 是伺服器回傳的原始字串（mUTF-7）**（`MailUtils.cpp:639-644`）**[推論：mailcore 的 `path()` 未解碼，因為比對名稱時才另外做 mUTF-7 解碼]**。

### 3.2 每輪 `syncNow` 的資料夾處理順序（`SyncWorker.cpp:384-805`）

- 排序：`inbox, sent, drafts, all, archive, trash, spam`，其餘資料夾排在最後（`:452-457`）。
- 一輪開始前，如果連線上已經有選取中的資料夾，先送一次 NOOP，避免 Dovecot 回傳過時的 STATUS（`:445-447`, `:1397-1404`）。
- 對每個資料夾：
  1. `STATUS`。失敗就把該資料夾標記為非 busy 並跳過，同時記為「這一輪沒有完整覆蓋」（`:462-471`）。
  2. UIDNEXT 為 0 的伺服器（Coremail、hMailServer、home.pl）：只要 messages／unseen／recent 任一計數有變化，就強制深掃（`:484-493`）。
  3. 第一次看到這個資料夾：記下 `highestmodseq`、`uidvalidity`、`uidnext`，並令 `syncedMinUID = uidnext`（`:496-508`）。
  4. **UIDVALIDITY 改變**：把該資料夾所有 placement 的 UID 設為 0（不發 delta）→ 對 `1:*` 重建（屬性加完整標頭，每輪上限 1024 封）→ 如果沒有被截斷，刪除仍停在 UID 0 且非草稿的列；截斷時把 `syncedMinUID` 留在剩餘部分的上方，交給初次同步的回掃補完。`uidvalidityResetCount` 加 1（`:524-569`, `MailSync/MailStore.cpp:1443-1462`）。
  5. **初次同步回掃**：`syncedMinUID > 1` 時抓 `[syncedMinUID-chunk, syncedMinUID)`，chunk 首次為 **750**、之後為 **1024**。資料夾內少於 **5000** 封時一次抓完 `1..syncedMinUID`；只記錄實際收進來的範圍。到達 UID 1 時把 `lastDeep` 設為現在，並清除 UID 0 的殘留列（`:572-613`）。
  6. **增量同步**：
     - **CONDSTORE 且有 QRESYNC**：走 `syncFolderChangesViaCondstore(mustSyncAll=true)`。另外每 **24 小時**做一次「缺漏掃描」（整個資料夾只抓屬性），用來補救初次同步時漏收的信；失敗不影響其他資料夾（`:624-657`）。
     - **其他情況（包含只有 CONDSTORE、沒有 QRESYNC）**：
       - 新信（remote UIDNEXT 大於 local）：抓 `[localUidnext, remoteUidnext)` 的完整標頭，沒有截斷才推進 `uidnext`。inbox 或 all 資料夾會依 UID 由新到舊**立即抓內文**，只抓在 inbox 中、尚無內文的信，最多約 32 封（`:673-709`）。
       - 淺掃（距上次超過 **2 分鐘**，且不需要深掃時）：本地第 400 新的 UID 到 remoteUidnext 這段（`:711-725`）。
       - 深掃（距上次超過 **10 分鐘**、計數有變化，且不是啟動後的第一輪）：`syncedMinUID..*`（`:727-744`）。
  7. 每個資料夾每輪最多抓 **30 封**內文（`syncMessageBodies`）（`:755`）。只要還有內文要抓、回掃還沒結束，或深掃被截斷，就立刻再跑一輪（`moreToDo`）（`:751-781`）。
  8. 每 **1 小時**清一次快取（需要資料夾已完成初次同步），見 3.8（`:768-776`）。
- 所有資料夾跑完後：對 Sent 資料夾執行 `removeLateSentCopies`（`:789-793`），接著做**孤兒清除**（`:795-799`）。

### 3.3 `syncFolderUIDRange`（範圍比對，`SyncWorker.cpp:1195-1389`）

1. 範圍起點為 0 時改成 1。範圍長度超過 1024 時強制只抓屬性（light）（`:1199-1208`）。
2. 沒有 QRESYNC 時，若目標就是目前選取中的資料夾，先送 NOOP（`:1232-1237`）。
3. **先讀本地**的 placement 屬性（作者刻意這樣做，讓「舊的本地」和「舊的遠端」比較，避免把剛新增的信誤判為已刪除），再對遠端送 `UID FETCH`（`:1245-1253`）。
4. 請求的欄位（`MailUtils.cpp:1112-1126`）：
   - heavy：`HEADERS | INTERNALDATE | FLAGS`；Gmail 另加 `X-GM-LABELS | X-GM-THRID | X-GM-MSGID`。
   - light：`FLAGS`；Gmail 另加 `X-GM-LABELS`。
5. **MESSAGELIMIT（RFC 9738，Yahoo）**：伺服器只回最高的 N 個 UID 時，標記為截斷，低於最小回傳 UID 的部分不視為刪除（`:1255-1267`, `:1376-1385`）。
6. 每 250 ms 讓出 50 ms，避免長時間佔住資料庫（`:1273-1279`）。
7. 比對 `(uid, unread, starred, draft, labels)`。heavy 模式下還會核對雜湊後的 message id，用來修正錯配的 COPYUID（`:1284-1297`）。
8. light 模式下，需要完整標頭的 UID 先蒐集起來排序，只取**最新的 1024 個**（或 MESSAGELIMIT 允許的數量），並回報 `syncedMinUID` 和 `needed`（`:1324-1371`）。
9. 本地有、遠端沒回的 UID 視為已刪除，每 200 個一批呼叫 `deleteVanishedPlacements`（`:1373-1386`）。
10. 防止無限重試：截斷後的待補數量如果沒有下降，就退回正常的時間間隔（`shouldRetryTruncatedScan`，`:1173-1193`）。原因是被 `_sa` 鎖住的信永遠無法收進來。

### 3.4 CONDSTORE／QRESYNC／IDLE

- `syncFolderChangesViaCondstore`（`SyncWorker.cpp:1406-1495`）：
  - 先套用這條連線上累積的 VANISHED（`takeVanishedMessages`）。modseq 和 uidnext 都沒變就直接返回。
  - UID 集合的上限是 `UIDNEXT-1`，不使用 `*`，以閃避 Cyrus #6071（`:1437-1443`）。
  - **fg 呼叫時**（`mustSyncAll=false`）：若 modseq 差距大於 **4000**，只查最近 **12000** 個 UID，而且**不推進** highestmodseq，其餘交給 bg（`:1445-1456`, `:1489-1494`）。
  - `UID FETCH … (CHANGEDSINCE modseq [VANISHED])`：逐封呼叫 `insertFallbackToUpdateMessage`，然後套用 VANISHED，再收一次連線上的 VANISHED（libetpan 只交出第一行 VANISHED）（`:1462-1486`）。
- **iCloud**：連線時停用 QRESYNC（`MailUtils.cpp:1062-1069`），`syncNow` 也把它當作沒有 QRESYNC（`SyncWorker.cpp:431-438`），原因是 VANISHED 格式錯誤會導致誤刪。
- **fg worker 的 inbox**（`SyncWorker.cpp:260-309`）：
  - 上一次 IDLE 出錯的話，重新 SELECT，讓 CHANGEDSINCE 補報 VANISHED (EARLIER)。
  - 先套用這條連線上的 VANISHED，再送 STATUS。
  - 有 CONDSTORE 就走 condstore（mustSyncAll=false）；否則抓第 100 新的 UID 到 uidnext 這段。
  - 最後抓內文，並儲存資料夾狀態。
- **IDLE**（`SyncWorker.cpp:313-351`）：對 inbox 下 IDLE，沒有 inbox 時改用 `all`（Gmail 的 Inbox 是 Label，所以實際上是 **All Mail**）。使用 `session.idle(&path, 0, &err)`；伺服器不支援 IDLE 時改等 condition variable。IDLE 出錯**不拋例外**（Yandex 會無預警切斷連線），下一輪重連失敗時才進入重試流程。**[未確認]** IDLE 的逾時與自動重送（RFC 2177 的 29 分鐘）由 libetpan 處理。
- **中斷 IDLE 的來源**：`queue-task`、`need-bodies`、`wake-workers`（`main.cpp:948-957`, `SyncWorker.cpp:102-113`）。

### 3.5 刪除偵測與 placement 模型

- 偵測來源：範圍比對（3.3 第 9 步）、QRESYNC VANISHED、連線上的 untagged VANISHED、搬移時佔用了同一個 UID（displaced）。
- 偵測到的處理：**只刪 placement 列，不刪 Message**，再刷新快照並發出 `persist`（`folders` 少了一項）（`MailSync/MailProcessor.cpp:585-607`, `MailStore.cpp:1399-1438`）。
- 信件沒有任何 placement 時寫入 `MessageOrphan(since=now)`，`INSERT OR IGNORE` 保留最早的時間（`MailStore.cpp:1127-1137`）。之後任何副本重新出現都會清除這筆紀錄（`:1140-1143`）。
- **孤兒清除**（`MailProcessor.cpp:724-743`, `SyncWorker.cpp:389-423`）：在一輪結束時，刪除 `since < sweepBefore` 的孤兒。`sweepBefore` 原則上是本輪開始時間，但遇到本輪沒有完整覆蓋的資料夾，會降到該資料夾上次完整覆蓋的時間。下限是 `now - 24h`（`ORPHAN_SWEEP_MAX_WAIT`）；初次回掃仍在往下推進的資料夾不受這個下限限制。
- 效果：IMAP 上的「搬移」會被看成「來源副本消失、目的地副本出現」，Message id 不變，**metadata 也不會遺失**；用戶端看到的是兩次 `persist`，不會出現 `unpersist`。
- **Gmail 只保留一份 placement**：placement 寫入 All Mail、Spam 或 Trash 任一者時，會刪除另外兩者的 placement（`MailProcessor.cpp:320-325`, `MailStore.cpp:1237-1246`）。

### 3.6 Flags 同步

- 只同步 `\Seen`（未讀）、`\Flagged`（星號）、`\Draft`、`X-GM-LABELS`（`MailStore.cpp:53-84`）。**`\Answered`、`$Forwarded` 和自訂 keyword 都不同步** **[確認]**。
- Gmail 的 `\Trash`、`\Spam` 標籤會被忽略（Gmail 把它們視為資料夾）。帶 `\Draft` 標籤或 `\Draft` flag 的信算草稿，但如果同時在 Trash 或 Spam 就不算（`MailStore.cpp:64-81`）。Drafts role 資料夾裡的副本一律算草稿（`MailStore.cpp:1120-1123`）。
- 訊息層級的 unread、starred、draft 是對所有 placement 取 OR（`MailStore.cpp:1103-1149`）。各資料夾的 thread 未讀數則看該副本自己的 bit（`MailSync/Models/Thread.cpp:263-301`）。
- **`_sa`／`_suc` 鎖**：任務的 local 階段把 `_sa` 設為 now+24h，並讓 `_suc` 加 1。鎖期間，掃描**不覆寫已知的 placement**（但新出現的副本仍會記錄）。remote 階段結束時 `_suc` 減 1，歸零後 `_sa=now`（`TaskProcessor.cpp:1141-1144`, `:1266-1270`, `MailProcessor.cpp:292-297`）。

### 3.7 內文抓取政策

| 觸發點 | 範圍 | 證據 |
|---|---|---|
| bg 每輪每個資料夾 | 最近 **90 天**（`3×30` 天）的信，以及任何年份的草稿，由新到舊，每次 **30 封**；**跳過 spam、trash** | `SyncWorker.cpp:1565-1575`, `:1626-1726` |
| 非 CONDSTORE 伺服器的新信 | inbox 或 all 中、真正在 inbox 的新信，最多約 32 封 | `SyncWorker.cpp:686-708` |
| fg 每個 IDLE 週期 | inbox 同上（每次 30 封） | `SyncWorker.cpp:306` |
| `need-bodies` | 用戶端指定的 id，**不受上述限制**，優先使用 inbox 的副本 | `SyncWorker.cpp:131-167` |
| 搜尋候選 | 每批 20 封或 20 MB，單封上限 25 MB | `MailSync/SearchWorker.cpp:27-29` |

- **預約機制**：在交易中寫入 `MessageBody(value=NULL)` 佔位，避免兩個 worker 搶同一封；嘗試時設定 `fetchedAt`；如果中途出錯，沒嘗試到的預約會釋放；程序重啟時會釋放 `fetchedAt IS NULL` 的佔位（`SyncWorker.cpp:1656-1740`）。**抓取失敗的佔位會一直留著**，該封信不會自動重試（用戶端可以用 need-bodies 補抓）。
- **抓法**：`fetchMessageByUID` 抓**整封 RFC 822**（`SyncWorker.cpp:1764`），依 `fetchableCopiesOfMessage` 的排序嘗試各副本：偏好的資料夾 > 一般資料夾 > spam/trash；遇到 `ErrorFetch` 就換下一份（`MailStore.cpp:1062-1088`）。
- **附件**：解析內文時，**所有附件**（包含 inline 附件）都會**立即寫入磁碟**（`MailProcessor.cpp:441-482`, `:575-583`）。沒有「點了才下載」這回事，除非該信的內文本來就不在預抓範圍內 **[確認]**。
- **內文處理**：mailcore 的 `htmlRenderingAndAttachments`，**不經過 Tidy**（`MailProcessor.cpp:46-51`）。結果以 `PLAINTEXT:` 開頭的就是純文字。snippet 取扁平化並去除空白後的文字前 **400** 個 UTF-16 單位（`MailProcessor.cpp:424-438`, `:525`）。
- **補抓的標頭**：`List-Unsubscribe`、`List-Unsubscribe-Post`，以及重要度。重要度的優先順序是 `Importance > X-Priority > X-MSMail-Priority`，有 `Importance` 但值無法辨識時停止往下判斷（`MailProcessor.cpp:533-566`）。

### 3.8 快取清除（`cleanMessageCache`，`SyncWorker.cpp:1521-1561`）

每小時執行一次，對象是「內文抓取已超過 **14 天**、信件早於 90 天、不是草稿、在這個資料夾有副本」的信：刪除它們的 `MessageBody` 和附件目錄。ThreadSearch 中已經索引的文字會保留。

### 3.9 重試與退避（同步層）

- 可重試錯誤：整條 worker 睡 120 秒。缺漏掃描失敗只記 log，`lastDeep` 照樣更新（`SyncWorker.cpp:651-656`）。
- bg 的 `while(moreToSync)` 中間**沒有 sleep**，靠 `shouldRetryTruncatedScan` 避免空轉（`main.cpp:294-297`）。
- **[推論]** 資料夾在 STATUS 之後、FETCH 之前被刪除時，mailcore 可能回 `ErrorNonExistantFolder`。這個錯誤不可重試，會導致整個程序 abort。

---

## 4. 識別與郵件串

**結論：Message id 是由標頭雜湊得到的確定值，跟資料夾無關，所以搬移後 id 不變、metadata 能跨裝置對應。討論串只用 Gmail X-GM-THRID 或 References／In-Reply-To／Message-ID 歸併，完全不看主旨，建立之後也不會合併。**

### 4.1 ID 產生規則

| 物件 | 算法 | 證據 |
|---|---|---|
| Message | `base58(SHA256(src)[0..30])`。src 依序串接：`accountId + "-"`、日期（scheme 1 用 Unix 秒；Date 是 -1 時改用 INTERNALDATE；兩者都 ≤0 時改用 `folderPath:uid`。scheme 0 用 `localtime` 格式化的 `%Y-%m-%d %H:%M:%S`）、`subject`（解碼後）、`"-"`、To+Cc+Bcc 的 **mailbox 排序後直接串接（沒有分隔符號）**、`"-"`、`Message-ID`（mailcore 自動產生的則為空字串） | `MailSync/MailUtils.cpp:753-827` |
| scheme 選擇 | 信件日期晚於 2018-02-15（1518652800），或 identity 建立時間晚於這一天，用 scheme 1；否則用 0 | `MailUtils.cpp:713-724`, `:767-770`, `main.cpp:1346-1347` |
| 本地草稿 | `base58(SHA256(accountId + ":" + headerMessageId)[0..30])` | `MailUtils.cpp:687-693`, `TaskProcessor.cpp:1065` |
| 已刪除草稿的佔位 | `"deleted-" + 40 碼隨機字串` | `MailSync/Models/Message.cpp:37-58` |
| Thread | `"t:" + 第一封信的 message id` | `MailSync/Models/Thread.cpp:23-24` |
| Folder／Label | `base58(SHA256(accountId + ":" + path)[0..30])` | `MailUtils.cpp:639-644` |
| File | `base58(SHA256(messageId:accountId[:partID][:uniqueID]，兩者都沒有時改用 description))` | `MailUtils.cpp:646-668` |
| Event | `base58(SHA256(accountId-calendarId-icsUID[-recurrenceId]))` | `MailUtils.cpp:726-742` |
| 從郵件擷取的 Contact | **id ＝ 小寫 email**（`contactKeyForEmail`），**沒有加上帳號範圍** | `MailProcessor.cpp:935` |
| 其他 Contact／Group | 40 碼隨機字串（`random_device` 種子） | `MailUtils.cpp:670-685` |

注意：mailbox 排序用的是 mailcore 的 `String::compare` **[未確認：是否區分大小寫、是否為 Unicode 比較]**。

### 4.2 討論串歸併（`MailProcessor::insertMessage`，`MailSync/MailProcessor.cpp:179-258`）

1. **有 X-GM-THRID**：`SELECT Thread WHERE gThrId = ?`，找不到就新建（`:194-196`）。
2. **否則，若 Message-ID 不是自動產生的**：在 `ThreadReference` 中查「自己的 Message-ID 或 References 的**前 50 個**」，有命中就用該 thread（`:198-218`）。原始碼註解自己也承認，應該改為「第 1 個加最後 49 個」。
3. 都找不到就新建 thread，subject 取這封信的主旨（`:220-223`）。
4. **寫入 ThreadReference**：自己的 Message-ID、References 的第 1 個，以及最後 99 個（上限 100）（`:806-841`）。查詢只看前 50 個，寫入卻是首 1 加末 99，**兩者不一致** **[確認]**。
5. **In-Reply-To 不參與歸併**，只存成 `rthMsgId`，取 In-Reply-To 的最後一個值（`Message.cpp:80-85`）。
6. **不會合併已存在的兩個 thread**，也**完全不比對主旨** **[確認：全專案沒有 thread merge 的程式碼]**。
7. thread 的計數、資料夾、標籤、時間戳記，全部由「訊息前後快照的差異」增量維護（`Thread.cpp:178-258`）：
   - `lmrt`（最後收信時間）：只計算 inbox 中或不是自己寄出的信；第一封信不符合時，先用它的時間暫代，並標記 `lmrt_is_fallback`。
   - `lmst`：自己寄出、而且不是提醒信的信。
   - 草稿和刪除佔位不影響任何時間戳記。
   - `inAllMail`：只要有任何一個副本不在 spam/trash，就是 true。

### 4.3 同一封信在多個資料夾／標籤

- 一筆 `Message` 對應 N 筆 `MessageFolder`。同一個資料夾裡有兩份副本，就是兩筆 placement（Exchange 的重複 Sent、自寄信、iCloud、NetEase 都會出現這種情況）。
- `Message.data.folders` 是快照 `{folderId: bits}`。進行中的搬移會依 `pendingFolderId` 顯示在**目的地**（`MailStore.cpp:1110-1117`）。
- Gmail 只有一份 placement（All Mail、Spam 或 Trash），標籤放在 `labels[]`。Thread 的 `labels[]` 有 `_refs`／`_u` 參照計數，而且只有在 All Mail 中的未讀信才會計入標籤的未讀數（`Thread.cpp:186-192`, `:303-335`）。

### 4.4 聯絡人擷取與排名（`MailProcessor.cpp:843-940`, `MailSync/Models/Contact.cpp:145-155`）

- 在新信插入後（不在主交易內、也不發 delta）計算。**草稿**和**只在 spam/trash 的信**不計。From、To、Cc 合計**超過 25 個地址**時整封不計。
- 不是自己寄的信：跳過「名稱含 ` via `」以及「`+` 後面接 8 碼以上、含數字的回覆 token」（`MailUtils.cpp:251-267`）。
- `contactKeyForEmail` 會排除：長度超過 40、以 `noreply`／`support`／`info`／`news`／`list`／`bounce`… 等 28 種前綴開頭、含 `@noreply`／`@notifications`／`noreply@` 的地址（`MailUtils.cpp:36-65`, `:269-297`）。
- 計分：自己寄出 **+10**；收到 **+1**，但個位數最多只到 9（保證「寄過信的人」永遠排在「只收過信的人」前面）；上限 **100000**。通訊錄來源的聯絡人直接給 100000（`MailSync/Models/Contact.hpp:33-39`）。
- 擷取的姓名會清理：去引號、名稱等於 email 時清空、沒有任何字母或數字時清空（`MailUtils.cpp:305-324`）。
- **[確認]** 查詢既有聯絡人時**沒有以 accountId 過濾**（`MailProcessor.cpp:906`），加上 id 就是 email 本身，所以郵件來源的聯絡人實際上是**跨帳號共用一筆**。

---

## 5. 任務處理（TaskProcessor）

**結論：任務分兩階段。`performLocal` 在 main 執行緒樂觀地改本地資料；`performRemote` 由 fg worker 依 rowid 順序在 IDLE 之間執行。SendDraft 用 `_performRemoteRan` 旗標保證最多執行一次。草稿不會同步到伺服器。**

### 5.1 狀態機

```
queue-task → [local]（先存 DB）→ performLocal 成功 → [remote] → performRemote → [complete]（成功或失敗都是 complete，失敗會帶 error）
                                    ↘ 失敗（SyncException 或其他例外）→ [complete] + error
                                                     should_cancel → [cancelled]
```

- 先存 `status=local`，跑完 local 階段改為 `remote`（`MailSync/TaskProcessor.cpp:777-900`）。SQLite 例外不改狀態，直接往上拋（交給 main 執行緒 abort），作者認為這類錯誤通常是暫時性的（`:877-884`）。
- performRemote 的所有失敗一律標記為 `complete` 並帶上 `error`，**不會自動重試**（`:1002-1027`）。
- **重啟後**：
  - `status=local` 的任務**直接刪除**，作者假設是 local 階段讓程式當掉（`:731-741`）。
  - `status=remote` 的任務會在下一個 fg 週期重新執行（`MailSync/SyncWorker.cpp:207-229`）。
  - 已完成或已取消的任務只保留最近 100 筆，超過 110 筆才清理（`:743-773`）。
- **取消**：只設定旗標。performRemote 開始前檢查一次，長任務可在執行中自行檢查（`:913-915`, `:994-996`）。**已經開始的 IMAP 或 SMTP 操作無法中止。**

### 5.2 各任務行為

| Task | performLocal | performRemote | 證據 |
|---|---|---|---|
| `ChangeUnreadTask` | 對**所有 placement** 設定 unread；`_sa=now+24h`、`_suc++` | 依資料夾分組 `UID STORE ±FLAGS (\Seen)`。失敗時把該資料夾的 `lastDeep` 歸零，讓下一輪深掃修正本地 flags | `:409-425`, `:117-127`, `:1124-1179`, `:1196-1293` |
| `ChangeStarredTask` | 同上，對象是 `\Flagged` | 同上 | `:427-443` |
| `ChangeFolderTask` | 決定要搬哪些副本：目的地是 trash/spam 時搬全部；有給 `sourceFolderIds` 時只搬那些；都沒有時搬 sent/drafts 以外的全部。對這些副本設定 `pendingFolderId`，並把 `undoPlacements` 寫回任務 | 每個來源資料夾、每個目的地各做一次：有 `MOVE` 就 `UID MOVE`；否則 `COPY` → `+FLAGS \Deleted` → 有 UIDPLUS 時 `UID EXPUNGE`，失敗才退回**一般 EXPUNGE** → 再對新 UID 補設 flags。新 UID 用「抓目的地標頭、重算 message id」對應；只有單封時才相信 COPYUID（Yahoo 的 COPYUID 會錯配）。commit 或 abandon placement 後，`_suc--` | `:455-629`, `:140-308` |
| undo（`restorePlacements`） | 依 bits 優先、再依順序配對副本，把副本送回原資料夾 | 同上 | `:459-522` |
| `ChangeLabelsTask`（Gmail） | 改寫 `remoteXGMLabels`（排序後存）。inbox 對應 `\Inbox`，important 對應 `\Important`，其他用 path | `UID STORE +/-X-GM-LABELS` | `:631-698` |
| `SyncbackDraftTask` | 合併用戶端送來的 JSON 和本地資料，丟棄用戶端的 `folders`，`date=now`。沒有 placement 時在 Drafts 建一筆 **UID 0** 的 placement；`REPLACE MessageBody` | **什麼都不做**（「right now we don't syncback drafts」） | `:1326-1375`, `:928-930`, `:1049-1090` |
| `DestroyDraftTask` | 刪除草稿；建立 `deleted-*` 佔位接手草稿的 placement，並標成要搬到 Trash | `_removeMessagesResilient`：`+FLAGS \Deleted` → 有 MOVE 而且有 trash 時搬到 Trash 並再標一次 `\Deleted` → `UID EXPUNGE`，失敗才用一般 EXPUNGE。最後刪除佔位 | `:1385-1450`, `:314-404` |
| `SyncbackCategoryTask` | — | 把 `/` 換成伺服器的分隔符號，必要時補上 namespace 前綴，然後 `CREATE` 或 `RENAME`；Gmail 存成 Label | `:2016-2070` |
| `DestroyCategoryTask` | — | `DELETE` 資料夾 | `:2122-2135` |
| `ChangeRoleMappingTask` | 先清掉原本擁有這個 role 的資料夾，再指派給新資料夾 | — | `:2987-3019` |
| `ExpungeAllInFolderTask` | — | `UID STORE 1:* +FLAGS \Deleted` 加**一般 EXPUNGE**（清空資料夾）；之後每 100 封 detach 一批，中間停 300 ms | `:3021-3044` |
| `SyncbackMetadataTask` | 在模型的 metadata 中 upsert 並遞增版本 | `POST {IDENTITY_SERVER}/metadata/<aid>/<id>/<pluginId>` | `:2073-2120` |
| `SendFeatureUsageEventTask` | — | 送到 identity server | `:2972-2985` |
| `GetMessageRFC2822Task`／`GetManyRFC2822Task` | — | 抓整封 RFC 822 存成 .eml | `:3046-3350` |
| `EventRSVPTask` | — | 寄出 iTIP REPLY（Graph 帳號走 Graph） | `:3472-` |
| 聯絡人／群組／事件類任務 | 視情況處理 | CardDAV、CalDAV（`If-Match` etag）、Google People、Graph | `:1453-2010`, `MailSync/DAVWorker.cpp:2249`, `:2283` |

### 5.3 SendDraft 完整流程（`TaskProcessor.cpp:2556-2970`）

1. **防重複**：`_performRemoteRan` 已經存在就直接 return（任務會被標記為 complete、沒有 error）；否則先設定這個旗標**並存檔**，然後才開始寄送（`:2560-2566`）。
2. 用 `inflateClientDraftJSON` 合併本地草稿（`:2576-2580`）。
3. **決定 Sent 資料夾**：Folder role=sent → Label role=sent → Gmail 再退到 All Mail（並標記 `sentIsGmailAllMail`）→ 都找不到就丟 `no-sent-folder`（`:2584-2599`）。
4. **組裝 MIME**（mailcore `MessageBuilder`）：
   - 主旨、`Message-ID`＝草稿的 `hMsgId`、`User-Agent: Mailspring`、`Date=now`。
   - **References 和 In-Reply-To 都只放 `rthMsgId` 這一個值**；如果有 `fwdMsgId`，References 會被**覆寫**成它（`:2627-2635`）。
   - To、Cc、**Bcc**、Reply-To、From 取 `from[0]`。重要度 high/low 會同時加上三種標頭（`:2664-2677`）。
   - 附件從 `files/…` 讀取，**檔案不存在時寄送失敗**，以免寄出 0 byte 的附件；有 contentId 的當成 related 或 inline（`:2679-2705`）。
   - `messageDataForSent` 是 `self` 版本的內文，**包含 Bcc 標頭**（`:2708`）。
5. **寄送**：
   - **SMTP 單封**：`sendMessage(messageDataForSent)` **[未確認：mailcore 是否在 DATA 中移除 Bcc]**（`:2513-2514`）。
   - **SMTP multisend**（`perRecipientBodies` 為物件時）：對每個不是 `self` 的 key **各送一封**，內文換成該收件者專屬的版本（追蹤像素、改寫過的連結），收件者**只有那一位**。任何一封失敗就停止，丟 `send-partially-failed`，訊息中附上已成功的收件者清單（`:2489-2534`）。
   - `5.7.139` 時丟 `smtp-auth-disabled`（`:2528-2531`）。所有失敗都**不可重試**。
   - **Graph**（`graph_send`）：把 MIME（不含 Bcc）轉成 base64，`POST /me/messages` 建立草稿 → PATCH 設定 bcc、from、PidTagDeleteAfterSubmit → 加入大附件（3 MB 以上用 upload session，chunk 為 3.2 MB）→ `/send`，只在 429 時重試；遇到 5xx 或斷線時，等 1、2、4 秒確認草稿是否已送出，無法確認就回報「可能已寄出」（`:2387-2475`, `MailSync/constants.h:62-76`）。
6. 刪除伺服器上的草稿副本（`:2736`）。
7. **Sent 副本策略**（非 Graph）：
   - 用 `findUIDsOfRecentHeaderMessageID` 輪詢 Sent。等待序列依該資料夾是否曾出現過伺服器自存的副本而不同：有出現過用 `0,1,1,2,2,3,3` 秒，沒有則用 `0,1,1,2` 秒（`LS_SERVER_SAVES_SENT`）（`:2750-2760`, `:2540-2554`）。**[未確認]** 該方法是否用 `UID SEARCH HEADER Message-ID`，實作在 Vendor 裡。
   - multisend：刪除伺服器自存的**所有**副本（因為它們帶有追蹤內容），Gmail 還要再從 All Mail 刪一次（`:2762-2778`）。
   - 單封而且找到副本：採用那份副本（`:2780-2782`）。
   - 都沒有的話：`APPEND` `self` 版本，帶 `\Seen`。Gmail 會再補上 `\Sent`（只限 All Mail 當作 Sent 的情況），以及原 thread 的使用者標籤（略過 inbox、sent、drafts）（`:2794-2834`）。
8. **收進本地**：Gmail 先在 All Mail 找這封信，找到就把 placement 放在 All Mail，否則暫時放在 Sent 標籤。重新 SELECT（Courier 需要），抓標頭和 flags，`insertFallbackToUpdateMessage`，用剛才送出的 MIME 當內文（`retrievedMessageBody`），刪除本地草稿（`:2858-2922`）。
9. 自己 APPEND 的副本會記成 `_asc={f,u,x=now+30min}`。之後每輪 `removeLateSentCopies` 會刪掉 **30 分鐘內**伺服器晚到的副本，例如 Exchange 約 3 分鐘後才出現的副本（`:2926-2935`, `:2152-2212`）。
10. 草稿上的 metadata 轉成 `SyncbackMetadataTask`，掛到新信上。`thread:` 前綴的掛到 thread（`:2939-2969`）。

### 5.4 重複寄送與遺失風險

| 風險 | 說明 | 證據 |
|---|---|---|
| **寄送中當機後狀態不明** | `_performRemoteRan` 在寄送**之前**就已經存檔。如果在 SMTP 過程中當機，重啟後任務會直接 return 並標記為 `complete`、**沒有 error**，用戶端無從得知是否寄出 | `:2564-2566` 加 `:994-999` |
| **SMTP 非冪等** | DATA 已被接受但 250 回應遺失時，會丟 `send-failed`，使用者手動重送就會重複寄出 **[推論]** | `:2517-2534` |
| **multisend 部分失敗** | 前面幾位已經收到。使用者重送時，引擎**沒有**機制只寄給剩下的人 | `:2526-2527` |
| Graph 5xx | 已經實作「確認是否送出」，無法確認時會提示「可能已寄出」 | `:2457-2468` |
| Sent 找不到也 APPEND 失敗 | 草稿會被刪除，metadata（追蹤、提醒）不會掛上 | `:2836-2841` |

---

## 6. 驗證與 Token

**結論：OAuth 帳號只帶 refresh token，存取 token 在記憶體中依「帳號×audience」快取，到期前 60 秒才刷新；憑證驗證永遠開啟，只能用使用者確認過的 SHA-256 指紋放行；「Allow insecure SSL」只是降低 OpenSSL 的安全等級。**

- **刷新端點**（`MailSync/NetworkRequestUtils.cpp:197-253`）：
  - Gmail：`https://www.googleapis.com/oauth2/v4/token`。只有當 client_id 等於 `GMAIL_CLIENT_ID` 時才附上內嵌的 `client_secret`。
  - Microsoft：`https://login.microsoftonline.com/common/oauth2/v2.0/token`。依 audience 帶不同的 scope：IMAP+SMTP（`IMAP.AccessAsUser.All SMTP.Send`）、Graph Mail（`Mail.ReadWrite Mail.Send`）、Graph Calendars、Graph Contacts。
  - 其他 provider 的 URL 是空字串，**引擎無法刷新**。
- **快取**（`MailSync/XOAuth2TokenManager.cpp:104-160`）：
  - 用全域 mutex 序列化；在到期前 60 秒內仍可直接使用。沒有 `expires_in` 或它是字串時，假設為 3600 秒。
  - 回應中有新的 refresh token 時，透過 `ProcessAccountSecretsUpdated` 回報給用戶端，由用戶端存入 keychain。
  - 沒有 `refresh_client_id` 時直接丟出不可重試的錯誤（不再支援伺服器端刷新）。
  - 回應中有 OAuth `error` 物件時不可重試；其他格式異常（例如 captive portal）則可重試並標記 offline。
  - `invalidateTokenForAccount` 只作廢 Mail audience 的快取（`:163-166`）。
- **密碼驗證**：IMAP 用 `imap_username/imap_password`；SMTP 用 `smtp_username/smtp_password`。OAuth 帳號的 SMTP 使用者名稱優先取 `smtp_username`，這是為了 O365 共用信箱（`MailSync/MailUtils.cpp:1019-1028`, `:1076-1089`）。
- **TLS**（`MailUtils.cpp:1041-1060`, `:1092-1105`）：
  - `imap_security`／`smtp_security` 的值為 `"SSL / TLS"`、`"STARTTLS"`，或其他（明文）。
  - 憑證一律用作業系統的信任庫驗證，並比對主機名稱。驗證失敗時，只有 leaf 憑證的 SHA-256 等於 `imap_certificate_sha256`／`smtp_certificate_sha256` 才放行（test 模式會回傳被拒的憑證鏈給用戶端顯示，`main.cpp:420-431`）。
  - `*_allow_insecure_ssl=true` 只把 OpenSSL 的 security level 降到 0（為了小 DH group 與舊協定），**不會**關閉驗證。
- **Coremail**：送出 RFC 2971 `ID`（`Mailspring/1.0/Foundry 376`），否則 SELECT 會被拒（`MailUtils.cpp:1032-1039`）。
- **帳號設定欄位**（`MailSync/Models/Account.cpp:42-202`）：
  - 頂層：`id, provider, emailAddress`；`containerFolder` 為選填，定義在 `Account.hpp`，**[未確認]** 實際的 JSON key 名稱。
  - `settings` 內：`refresh_token, refresh_client_id, imap_host, imap_port, imap_username, imap_password, imap_security, imap_allow_insecure_ssl（必填）, imap_certificate_sha256, smtp_host, smtp_port, smtp_username, smtp_password, smtp_security, smtp_allow_insecure_ssl（必填）, smtp_certificate_sha256, smtp_verification, create_helper_folders, graph_send`。
  - 衍生判斷：`isICloud` 看 host 是否含 `imap.mail.me.com`；`isMicrosoft` 看 provider 是否為 office365 或 outlook；Graph 日曆與聯絡人只用於「`smtp_username` 為空或等於 email」的帳號，也就是排除共用信箱。
- **CalDAV／CardDAV**：OAuth 帳號用 `Bearer`；其他帳號用 **IMAP 帳密做 Basic 驗證**（`MailSync/DAVWorker.cpp:2168-2177`）。

---

## 7. Metadata 與雲端

**結論：plugin metadata（snooze、send later、提醒、開信與連結追蹤等）存在每個模型 JSON 的 `metadata[]` 裡，以每個 plugin 的版本號判斷新舊，透過 identity server 的分頁 REST 加上長連線串流同步。到期時間由引擎本地計時，到期後通知用戶端，由用戶端執行實際動作。**

- 驗證方式：`Authorization: Basic base64(identityToken + ":")`（`MailSync/NetworkRequestUtils.cpp:680-693`）。
- **端點**（`MailSync/MetadataWorker.cpp:89-153`）：
  - `GET /deltas/<aid>/head`：取得游標。
  - `GET /metadata/<aid>?limit=500&offset=…`：首次同步時分頁抓取全部 metadata。
  - `GET /deltas/<aid>/streaming?p=<win32|darwin|linux>&ih=<imapHost>&cursor=…`：長連線，強制 HTTP/1.1。伺服器每 10 秒送 16 個 `\n` 當心跳，30 秒內少於 1 byte/s 就斷線重連。
  - `POST /metadata/<aid>/<objectId>/<pluginId>`：上傳，body 為 `{objectType, version, value, headerMessageId?}`（`MailSync/TaskProcessor.cpp:2098-2120`）。
  - 另外還有 `/api/resolve-dav-hosts`（DAV 主機探索，見第 8 章）與 `/ping`。
- **串流事件**：`object=metadata` 時套用並更新游標；`backend-event: identity-refresh-needed` 時發出 `ProcessIdentityRefreshNeeded`（`MetadataWorker.cpp:187-201`）。
- **套用規則**：模型存在，而且新版本大於本地版本時才寫入；模型不存在時先放進 `DetatchedPluginMetadata`，等模型第一次儲存時才掛上（`MetadataWorker.cpp:203-231`, `MailSync/Models/MailModel.cpp:76-102`, `:139-149`）。value 為空時，`ModelPluginMetadata` 中不會有對應的列，相當於刪除，但版本號會繼續累加（`MailModel.cpp:180-187`）。
- **退避**：3, 3, 5, 10, 20, 30, 60, 120, 300, 300 秒（`MetadataWorker.cpp:25`, `:72-80`）。**不可重試的錯誤（例如 identity server 回 401 或 403）會 `abort()` 整個程序，連帶郵件同步也停掉**（`:73-76`）**[確認]**。
- **到期時間**（`MailSync/MetadataExpirationWorker.cpp:55-139`）：
  - 啟動後先等 15 秒。
  - 找出 `expiration <= now` 的模型，每 100 筆一批（批與批之間隔 1 秒）發出 `metadata-expiration` delta。
  - 下次醒來的時間：下一個到期時間，沒有的話就是 2 小時後。至少間隔 15 秒（有送出事件時）或 5 秒（沒有事件時；5 秒是 undo send 的最短時間）。
  - 寫入更早的到期時間時會提前喚醒（`MailModel.cpp:202-209`）。wake-workers 也會喚醒它。
- **依賴 metadata 的功能**：snooze（`Mailspring/Snoozed` 資料夾加 metadata 到期）、send later 與 undo send（到期事件）、提醒（`isHiddenReminder` 會辨識「Ben via Mailspring」這類寄件者，`MailSync/Models/Message.cpp:186-`）、開信與連結追蹤（multisend 的每位收件者專屬內文，加上 Sent 副本的 metadata）。引擎本身只負責儲存與通知；功能的語意都在用戶端 **[推論]**。
- Message id 是由標頭雜湊得到的確定值，所以**同一封信在不同裝置上的 id 相同**，metadata 才能對得上 **[確認：`MailSync/MailUtils.cpp:755-766` 的註解]**。

---

## 8. 日曆／聯絡人同步（引擎行為概要）

**結論：日曆每 15 分鐘一輪、聯絡人每 75 分鐘一輪，固定節奏，不理會 wake。CalDAV／CardDAV 先試 sync-token，失敗再退回 ctag／etag 比對；Gmail 聯絡人走 People API，Microsoft 帳號走 Graph。日曆同步範圍是過去 12 個月到未來 18 個月。**

| 項目 | 行為 | 證據 |
|---|---|---|
| 節奏 | 日曆 15 分鐘、聯絡人 75 分鐘；聯絡人失敗也算已經跑過一輪 | `MailSync/main.cpp:355-371` |
| 錯誤 | `dailyLimitExceeded` → 停 4 小時；401／403／`invalid_grant` → **停止這條執行緒**，直到程序重啟；其他不可重試錯誤 → 停 90 分鐘；未知例外 → 停止這條執行緒。**日曆或聯絡人的錯誤不會讓帳號進入錯誤狀態** | `main.cpp:384-414` |
| 同步範圍 | 過去 **12** 個月到未來 **18** 個月（每月以 30 天計） | `MailSync/Models/Event.cpp:46-64` |
| Gmail 日曆 | CalDAV `https://apidata.googleusercontent.com/caldav/v2/<email>`，使用 Bearer token | `MailSync/DAVWorker.cpp:404-410` |
| 其他 CalDAV／CardDAV 探索 | 把 `{domain, imapHost}` 送到 identity server `/api/resolve-dav-hosts` 做 DNS SRV 查詢 → `/.well-known/caldav`（https 失敗時**退回 http**）→ PROPFIND 鏈。探索結果快取在記憶體中，直到程序重啟；404／405／406 視為伺服器不支援 | `DAVWorker.cpp:574-713`, `:1433-1467` |
| 增量 | RFC 6578 sync-collection（最多 100 頁）；token 失效（403／409／410、`valid-sync-token`）時改用舊式 etag 比對。Robur、GMX、Zimbra、Posteo、Synology、DAViCal、SOGo 各有特例處理 | `DAVWorker.cpp:977-1256`, `:1853-` |
| 頻率限制 | 遵循 429 與 Retry-After；退避 100 ms～60 s | `DAVWorker.cpp:331-415` |
| 寫回 | PUT 時帶 `If-Match` etag；412 視為衝突，寫完後重新讀回 | `DAVWorker.cpp:2249`, `:2283`, `:2491` |
| Google 聯絡人 | People API `people/me/connections?pageSize=400` 加上 syncToken；**每個請求前固定等 2 秒**；token 過期時清空 token 重新完整同步；忽略系統群組 | `MailSync/GoogleContactsWorker.cpp:41-199` |
| Microsoft | Graph 日曆與聯絡人（delta link、`$batch` 每批 20、changeKey 比對），不做 CardDAV 探索 | `MailSync/MicrosoftCalendarWorker.cpp`, `MailSync/MicrosoftContactsWorker.cpp`（細節見上游 `CLAUDE.md`）|
| Event 列 | 一個 VEVENT 一列（主事件和例外事件分開），`recurrenceStart`／`recurrenceEnd` 存 Unix 秒；EventSearch 會一併更新 | `Event.cpp:216-260` |

---

## 9. 搜尋索引

**結論：`ThreadSearch` 是以 thread 為單位的 FTS5 表（tokenizer 為 `porter unicode61`）。主旨在 thread 建立時寫入一次，收件者在每封新信插入時累加，body 只在**抓到內文時**附加，每封信最多 15000 個 UTF-16 單位；categories 在資料夾或標籤異動時更新。對中文的效果有限。**

- **欄位**：`content_id`（thread id，UNINDEXED）、`subject`、`to_`（To、Cc、Bcc 的 email 與名稱）、`from_`、`categories`（role 或 path，以空白分隔）、`body`（`MailSync/constants.h:182`, `MailSync/MailProcessor.cpp:745-804`）。
- **更新時機**：
  - thread 新建時 INSERT 一列，rowid 記在 `thread.searchRowId`（`MailProcessor.cpp:243`, `:793-803`）。
  - 每封新信插入時累加 to 和 from，已存在的字串會跳過（`:762-779`）。**update 路徑不會更新** **[確認]**。
  - 抓到內文時附加 body（`:518-522`）。這個操作是冪等的：同樣的文字已經在索引裡就略過，舊的 5000 字版本會被原地擴充為 15000 字（`:126-139`, `constants.h:56-60`）。
  - thread 的分類改變時更新 categories（`MailSync/Models/Thread.cpp:419-425`）；thread 刪除時刪除對應列（`Thread.cpp:437-442`）。
  - **主旨永遠不會更新** **[確認]**。
- **body 納入索引的條件**：只有內文被抓下來的信才會被索引，也就是 90 天內、不在 spam/trash 的信，用戶端用 need-bodies 開啟過的信，以及搜尋候選信。快取清除時刪的是內文，**索引中的文字會保留**（`MailSync/SyncWorker.cpp:1514-1520`）。
- `Thread.isSearchIndexed` 欄位，以及 `ThreadIsSearchIndexed*` 索引，**引擎都沒有使用** **[確認：grep 結果為零]**；**[推論]** 是給用戶端使用的。
- ContactSearch 的內容是「email（`@` 換成空白）加上名稱」，rowid 由 id 雜湊得到（`MailSync/Models/Contact.cpp:127-195`）。
- **對中文的影響** **[推論，依 SQLite FTS5 的文件行為判斷]**：`unicode61` 只依 Unicode 類別切詞，連續的 CJK 字元會被當成同一個 token，所以「搜尋詞是句中的一部分」時，除非使用前綴查詢，否則找不到；`porter` stemming 也只對英文有效。
- **遠端搜尋**：Gmail 用 `X-GM-RAW`，其他伺服器用 IMAP SEARCH（支援時加 FUZZY）。每批 500 個 UID，預設上限 1000 筆，候選信會抓內文寫進本地，讓 FTS 也能找到（`MailSync/SearchWorker.cpp:23-29`, `:303-326`, `:411-460`）。

---

## 10. 結論清單

### 10a. 值得在 .NET 版保留的行為與常數

| 類別 | 行為／常數 | 數值 | 證據 |
|---|---|---|---|
| 識別 | 由標頭雜湊產生的確定性 Message id（不含資料夾） | SHA-256 → 取前 30 bytes 做 base58 | `MailUtils.cpp:753-827` |
| 資料模型 | Message 和 placement 分離（`MessageFolder` 為正本），加上孤兒延遲清除 | 清除下限 24h | `SyncWorker.cpp:49`, `MailStore.cpp:1103-1149` |
| 樂觀更新 | `_sa` 鎖期間（24h）忽略伺服器對已知副本的變更；`pendingFolderId` 讓搬移立即反映在 UI | 24h | `TaskProcessor.cpp:1141-1144` |
| 輪詢 | 淺掃 2 分鐘、深掃 10 分鐘、QRESYNC 缺漏掃描 24 小時、快取清除 1 小時 | `120/600/86400/3600 s` | `SyncWorker.cpp:30-36` |
| 批量 | 完整標頭單次上限 1024；初次 chunk 750；少於 5000 封一次掃完；modseq 差距超過 4000 時 fg 只查最近 12000 個 UID | — | `SyncWorker.cpp:51-59` |
| 批量（DB） | `IN (...)` 每批 900；thread 每批 500；UID 每批 200；刪除每交易 100；長迴圈每 250 ms 讓出 50 ms | — | `MailStore.hpp:233`, `MailProcessor.cpp:638`, `SyncWorker.cpp:1276-1279` |
| 內文 | 90 天內加上所有草稿，每資料夾每輪 30 封；跳過 spam、trash；佔位預約避免重複抓取；超過 14 天未讀取就清除 | 90d／30／14d | `SyncWorker.cpp:1565-1726` |
| snippet | 扁平化文字的前 400 個 UTF-16 單位 | 400 | `MailProcessor.cpp:525` |
| 搜尋 | 每封信 body 索引上限 | 15000 | `constants.h:59` |
| 討論串 | 參照索引：第 1 個加最後 99 個；查詢建議也改用相同規則（修正舊版只查前 50 個） | 100 | `MailProcessor.cpp:817` |
| 聯絡人 | 寄出 +10、收到 +1（個位數最多 9）；上限 100000；超過 25 個地址的信不計；排除名單 | — | `Contact.hpp:38-39`, `MailUtils.cpp:36-65` |
| role 判定 | 先看 RFC 6154 flags，再看多語系名稱表；Gmail 只用系統屬性；非 Gmail 保留使用者指定的 role | 名稱表 | `constants.h:396-489` |
| 伺服器特例 | iCloud 停用 QRESYNC；Cyrus 的 UID 上限用 UIDNEXT-1；Dovecot 送 NOOP；Yahoo 的 COPYUID 不可信、MESSAGELIMIT；UIDNEXT=0 的伺服器改看計數；O365 的 LIST NO 視為可重試；Coremail 送 ID；ProtonMail 的 `\All` 跳過 | — | 3.1～3.4 節 |
| 搬移 | 優先 MOVE；退回方案用 UID EXPUNGE（UIDPLUS）只刪自己的副本；新 UID 以雜湊重新對應 | — | `TaskProcessor.cpp:140-308` |
| 寄送 | Sent 輪詢序列 `0,1,1,2,(2,3,3)` 秒；APPEND 帶 `\Seen`；30 分鐘內刪除伺服器晚到的副本；附件缺檔時拒寄；Graph 送出結果不明時先確認 | 30 min | `TaskProcessor.cpp:2750-2760`, `constants.h:54` |
| 驗證 | 登入被拒時依序等 30 秒、120 秒重試（10 分鐘內算同一段事件）；token 在到期前 60 秒才刷新；憑證指紋放行 | — | `main.cpp:169-178`, `XOAuth2TokenManager.cpp:116` |
| Metadata | 每個 plugin 有自己的版本號、模型不存在時先寄放、到期排程的最小間隔 5 秒／15 秒、預設 2 小時 | — | 第 7 章 |
| 日曆 | 過去 12 個月到未來 18 個月；日曆 15 分鐘、聯絡人 75 分鐘；Google API 每個請求等 2 秒 | — | 第 8 章 |
| SQLite | WAL、`synchronous=NORMAL`、`busy_timeout` 60s、`journal_size_limit` 64MB、30 天做一次 FTS optimize 加 VACUUM | — | `MailStore.cpp:107-129` |

### 10b. 已知的資料正確性風險與技術債

| # | 問題 | 影響 | 證據 |
|---|---|---|---|
| 1 | SendDraft 在寄送**之前**就存下 `_performRemoteRan`，寄送中當機後任務會被標記為 complete、而且沒有 error | 寄送狀態不明，使用者以為已寄出 | `TaskProcessor.cpp:2564-2566` |
| 2 | SMTP 失敗一律不可重試，也沒有冪等機制；multisend 部分失敗後重送會重複寄給已收到的人 | 重複寄送 | `TaskProcessor.cpp:2481-2536` |
| 3 | 回信的 `References` 只放直接上一封，轉寄時會**覆寫** References | 其他用戶端的討論串會斷掉 | `TaskProcessor.cpp:2627-2635` |
| 4 | 沒有 UIDPLUS 或 UID EXPUNGE 失敗時改用**一般 EXPUNGE**；`ExpungeAllInFolder` 本來就是清空整個資料夾 | 會一併清掉其他用戶端只標了 `\Deleted` 的信 | `TaskProcessor.cpp:248-252`, `:363-375`, `:3027-3036` |
| 5 | 討論串只依參照建立、不會合併；查詢只看前 50 個 References，和寫入的「首 1 加末 99」不一致 | 長討論串會分裂 | `MailProcessor.cpp:202` 對照 `:817` |
| 6 | 郵件聯絡人的 id 就是 email，查詢也不分帳號 | 多帳號共用一筆，計分和 accountId 都不正確 | `MailProcessor.cpp:906`, `:935` |
| 7 | 用 `abort()` 當作錯誤回報機制；identity server 的 401 會 abort 整個程序，導致郵件同步也停止 | 可用性問題 | `main.cpp:233-235`, `MetadataWorker.cpp:73-76` |
| 8 | 草稿**不會上傳**到伺服器的 Drafts（SyncbackDraft 的 remote 階段是空的） | 其他裝置看不到草稿 | `TaskProcessor.cpp:928-930` |
| 9 | 啟動時刪除 `status=local` 的任務，但這些任務的 local 變更可能已經 commit，信件仍被鎖 24 小時、遠端卻從未執行 | 本地和伺服器狀態不一致，最長 24 小時 | `TaskProcessor.cpp:731-738` |
| 10 | 抓的是整封 RFC 822，附件全部寫入磁碟（90 天內的信） | 頻寬和磁碟用量 | `SyncWorker.cpp:1764`, `MailProcessor.cpp:476-480` |
| 11 | 抓取失敗的內文佔位（value=NULL）會永久保留，引擎不再重試 | 部分信件沒有 snippet 或內文 | `SyncWorker.cpp:1677-1683` |
| 12 | 沒有 Date 的信，id 會包含 `folder:uid`，搬移後 id 會改變 | metadata 遺失、出現重複信件 | `MailUtils.cpp:803-812` |
| 13 | ID scheme 0 用 `localtime` 格式化日期，結果依時區而定 | 換時區後舊信的 id 可能改變 **[推論]** | `MailUtils.cpp:813-815`, `:330-347` |
| 14 | Schema 中有引擎從不寫入的欄位：`Message.gThrId`、`Message.replyToHeaderMessageId`、`Thread.snippet/participants/isSearchIndexed` | 混淆 | 2.2 節 |
| 15 | ThreadSearch 的主旨不更新、update 路徑不更新收件者；`unicode61` 對 CJK 支援差 | 中文搜尋品質 | 第 9 章 |
| 16 | 每個帳號一個程序共用同一個 DB，靠 `busy_timeout` 60s、讓出時間和各種「交易內重新讀取」的技巧避免競爭；bg 和 fg 兩條連線會同時處理同一個變更 | 複雜度高 | `MailProcessor.cpp:260-274` |
| 17 | delta 的順序依 class 名稱排序；stdout 會混入非 JSON 文字 | 用戶端必須容錯 | `DeltaStream.cpp:142-151`, `MailUtils.cpp:580` |
| 18 | `--mode calendar` 有寫在說明裡但沒有實作 | 死碼 | `main.cpp:159` |
| 19 | DAV 用 IMAP 密碼做 Basic 驗證，`.well-known` 探索會退回 http；寄件網域會送到 identity server | 安全性與隱私 **[推論：redirect 到 http 的實際風險未確認]** | `DAVWorker.cpp:586-610`, `:2174-2176` |
| 20 | `performLocalChangeOnMessages` 中標註為 TEMPORARY 的 thread 重算（每次都重算整串） | 效能 | `TaskProcessor.cpp:1131-1176` |
| 21 | `test` 模式預設會用 `checkAccount` **真的寄一封測試信** | 副作用 | `main.cpp:547-555` |

### 10c. 以 MailKit/MimeKit 重寫時要特別處理的差異

1. **ID 相容性（最關鍵）**：要讓既有使用者的 metadata 在 identity server 上繼續對得上（snooze、提醒、追蹤），.NET 版算出的 message id **每個 byte 都必須和舊版一致**。需要比對的部分：
   - 主旨的 RFC 2047 解碼結果（mailcore 和 MimeKit 對格式錯誤的編碼處理可能不同）。
   - `Address.mailbox()` 的排序方式（`String::compare` **[未確認]**）。
   - Date 是 -1 時退回 INTERNALDATE 的規則。
   - scheme 0 的 localtime 格式。
   - Message-ID 是否算作「自動產生」（MimeKit 的 `MessageId == null` 對應空字串；mailcore 的判斷邏輯 **[未確認]**）。
   - Message-ID 是否帶角括號（mailcore 的 `messageID()` 不含 `<>` **[未確認]**）。
   - 建議用 Legacy 的 DB 建立黃金測試集，逐筆驗證。
2. **資料夾 path 與 id**：舊版的 id 是用**原始 mUTF-7** 的 path 雜湊出來的。MailKit 的 `FullName` 是解碼後的 Unicode，需要自行重新編碼成 mUTF-7（`ImapEncoding` 是 internal，要自己實作）才能得到相同的 id，或者放棄與舊 id 相容。
3. **QRESYNC／CONDSTORE**：MailKit 要先呼叫 `EnableQuickResyncAsync()`，再用 `OpenAsync(access, uidValidity, highestModSeq, knownUids)`，並透過 `MessagesVanished` 事件收集 VANISHED。舊版會「收集連線上所有 VANISHED」（`takeVanishedMessages`），用 MailKit 時要自己訂閱事件並暫存。iCloud 要強制停用 QRESYNC。對 Cyrus 時，UID 集合的上限要用 `UIDNEXT-1`。
4. **IDLE**：MailKit 的 `IdleAsync(doneToken)` 需要自行每 **≤29 分鐘**重送 IDLE，並分辨「被中斷」與「出錯」。舊版不把 IDLE 錯誤當成例外，下一輪才重連。IDLE 要使用獨立的 `ImapClient`。
5. **MOVE 的退回方案**：MailKit 的 `MoveToAsync` 在伺服器不支援 MOVE 時的退回行為 **[未確認]**。建議自行控制流程：`COPY` → `+\Deleted` → 只在支援 UIDPLUS 時 `UID EXPUNGE`，避免舊版的一般 EXPUNGE 問題。`UniqueIdMap` 只在單封時直接採用，多封時要用標頭雜湊重新對應（Yahoo 的 COPYUID 會錯配）。
6. **Gmail 擴充**：`MessageSummaryItems.GMailLabels | GMailThreadId | GMailMessageId`、`AddLabelsAsync`／`RemoveLabelsAsync`、`SearchQuery.GMailRawSearch`。要遵守「只保留一份 placement」的規則。系統標籤的名稱以 X-GM-LABELS 為準（例如 `\Draft`，而 LIST 屬性是 `\Drafts`）。
7. **MESSAGELIMIT（RFC 9738）**：MailKit 是否支援 **[未確認]**。可能要用自訂指令或回應碼解析，至少要能偵測「只回部分結果」，不能把沒回的 UID 當成刪除。
8. **內文轉譯**：mailcore 的 `htmlRenderingAndAttachments` 會把多個 part 合併成一份 HTML（純文字信加 `PLAINTEXT:` 前綴、`cid:` 修正、沒有 Content-Disposition 但被 HTML 參照的圖片視為 inline）。MimeKit 需要自己寫 visitor 達到同樣效果，並且**改為隨需下載附件**（用 `BODYSTRUCTURE` 只抓 text part），解決 10b#10。
9. **SMTP**：MailKit 的 `SmtpClient.SendAsync(MimeMessage)` 會從標頭推算收件者，並且**不會送出 Bcc 標頭** **[推論，依 MailKit 文件]**。multisend 要用 `SendAsync(message, sender, recipients)` 逐一寄送。建議為每次寄送建立冪等紀錄（task id、Message-ID、已成功的收件者），修正 10b#1、#2。References 應使用完整鏈（父信的 References 加上父信的 Message-ID）。
10. **TLS**：.NET 在 Windows 上用 SChannel，**無法**重現舊版「把 OpenSSL security level 降到 0」的作法，`allow_insecure_ssl` 的語意要重新定義。憑證指紋放行改在 `ServerCertificateValidationCallback` 中比對 leaf 憑證 DER 的 SHA-256。
11. **XOAUTH2**：使用 `SaslMechanismOAuth2`。Microsoft 的各個 audience 要分別換 token（IMAP+SMTP、Graph Mail、Calendars、Contacts）。refresh token 輪替後要持久化，舊版是回報給用戶端存入 keychain，.NET 版改由自己處理。
12. **程序模型**：.NET 單一程序可以只用一條寫入連線加上寫入佇列，取代「多程序共用 DB 加 `busy_timeout`」的作法，但要保留「交易內重新讀取」和「以快照差異維護計數」這兩個語意。錯誤處理改用每個帳號自己的狀態機，不要用 `abort()`。
13. **FTS5**：`Microsoft.Data.Sqlite` 搭配 `SQLitePCLRaw.bundle_e_sqlite3` 已內建 FTS5。中文建議使用 `trigram` tokenizer（SQLite ≥3.34），或預先斷詞後再寫入索引。
14. **MimeKit 與 mailcore 的欄位對應**：`header()->date()` 對應 `Envelope.Date` 或 `Date` 標頭（轉成 Unix 秒）；`receivedDate()` 對應 `InternalDate`；`extraHeaders` 需要 `MessageSummaryItems.Headers` 或 `HeaderFields`。

---

### 附：本次未能確認的事項

- `findUIDsOfRecentHeaderMessageID`、IDLE 逾時、`sendMessage(Data*)` 是否移除 Bcc、`String::compare` 的語意、`isMessageIDAutoGenerated` 的判斷、mailcore `path()` 是否保留 mUTF-7：這些都在 Vendor（mailcore2/libetpan），本次沒有取得原始碼。
- `containerFolder` 在 account JSON 中的實際 key 名稱。
- 資料夾在 STATUS 之後被刪除時，是否真的會導致 abort（推論）。
- `.well-known` 若 redirect 到 http，是否會把 Basic 帳密以明文送出（推論）。
- Microsoft Graph 日曆與聯絡人、RSVP、GetManyRFC2822 的細部流程，本報告只引用到檔案層級，詳細內容請參考上游 `CLAUDE.md` 的 Microsoft Graph 章節。
