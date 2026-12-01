# Legacy 分析 01：資料模型、任務與同步橋接（App 端）

- 分析對象：Legacy Mailspring，master commit `7a8ab27`（app 2.0.0）
- 範圍：`app/src/flux/models`、`app/src/flux/attributes`、`app/src/flux/tasks`、同步橋接（`mailsync-bridge.ts`、`mailsync-process.ts`）、相關 stores、`mailbox-perspective.ts`、憑證與雲端相依、`docs/undo-redo-task-pattern.md` 與 `app/spec/`
- 路徑一律相對於 Legacy 根目錄 `E:/public/project/mailspring/mailspring`
- 標記慣例：**[確認]** = 程式碼已確認；**[推論]** = 由程式碼間接推得；**[未確認]** = App 端無法驗證（多半屬 C++ 引擎行為）
- C++ 引擎（`mailsync/`）本機為空目錄，本文只從 App 端還原「App ↔ 引擎契約」

---

## 0. 架構總覽（一段話）

App 是**唯讀資料庫的讀取端**：同步引擎 `mailsync`（每個帳號一個子程序）是 SQLite `edgehill.db` 的唯一寫入者；App 透過 stdin 送出 JSON 指令（主要是 `queue-task`），引擎把每次寫入以 JSON delta 從 stdout 串流回來，App 以 delta 觸發 `DatabaseStore` 事件，讓 `QuerySubscription` 重新評估或重抓。所有「使用者操作」都被包成 `Task` 模型交給引擎執行（本地階段 + 遠端階段），App 端不寫資料庫。

```
UI ──Actions.queueTask──► MailsyncBridge ──stdin {"type":"queue-task"}──► mailsync(帳號N)
 ▲                                                                          │ 寫入 edgehill.db
 └─ QuerySubscription ◄─ DatabaseStore.trigger ◄─ stdout delta {type,modelClass,modelJSONs}
```

- `DatabaseStore.inTransaction()` 直接丟例外：「client-side database connection no longer permits writes」 [確認] `app/src/flux/stores/database-store.ts:588-590`
- 資料庫以 `readonly: true` 開啟、WAL、`mmap_size≈2GB` [確認] `app/src/flux/stores/database-store.ts:56-87`；路徑 `<configDir>/edgehill.db` [確認] `app/src/flux/stores/database-store.ts:89-95`

---

## 1. 實體目錄

**結論：所有模型都是「`data` JSON 欄 + 少數 queryable 欄位 + join table」的 ActiveRecord 風格，ID 幾乎全由引擎產生；Gmail 與 IMAP 的差異只靠 `Folder`/`Label` 兩個子類別與 `Thread.folders/labels` 兩個集合表達。**

### 1.1 屬性系統與儲存格式

| 屬性型別 | JSON 轉換 | 備註 | 來源 |
|---|---|---|---|
| `AttributeString` | `null` 序列化時**省略**該鍵 | 因引擎 nlohmann `count()` 遇 `null` 會 type_error | `app/src/flux/attributes/attribute-string.ts:13-27` |
| `AttributeNumber` | 原值 | | `app/src/flux/attributes/attribute-number.ts` |
| `AttributeBoolean` | 讀取時 `>=1` 視為 true | 引擎端部分布林是「參照計數整數」（如 Thread.unread） | `app/src/flux/attributes/attribute-boolean.ts:15-19` |
| `AttributeDateTime` | **Unix 秒（浮點）** ↔ `Date` | | `app/src/flux/attributes/attribute-datetime.ts:15-31` |
| `AttributeObject` | 原物件 / `itemClass` 實例化 | | `app/src/flux/attributes/attribute-object.ts:21-29` |
| `AttributeCollection` | 陣列；`queryable` 時有 join table，名稱預設 `${主類別}${itemClass}`，`joinQueryableBy` 把排序/過濾欄位反正規化進 join table | | `app/src/flux/attributes/attribute-collection.ts:33-108` |
| `AttributeJoinedData` | 存在獨立表（如 `MessageBody`），需 `.include()` 才載入，`LEFT OUTER JOIN` | | `app/src/flux/attributes/attribute-joined-data.ts:36-75` |

- 每個 `Model` 共通欄位：`id`（queryable）、`accountId`（JSON key `aid`，queryable）、`version`（JSON key `v`）[確認] `app/src/flux/models/model.ts:41-58`
- 序列化時加上 `__cls`（類別名稱），反序列化以 `DatabaseObjectRegistry` 依 `__cls` 建立實例 [確認] `app/src/flux/models/model.ts:106-126`、`app/src/flux/models/utils.ts:68-79`
- SELECT 一律讀 `` `<Table>`.`data` ``（JSON），只有 `loadFromColumn` 的欄位另外讀實體欄 [確認] `app/src/flux/models/query.ts:356-402`
- `Task` 所有子類別共用一張 `Task` 表（`SubclassesUseModelTable = Task`）[確認] `app/src/flux/tasks/task.ts:16`、`app/src/flux/models/query.ts:63`
- 由 App 端 SQL 可見的資料表（**[推論]** 由引擎建立）：`Thread`、`Message`、`MessageBody`、`Folder`、`Label`、`Contact`、`ContactGroup`、`ContactBook`、`Event`、`Calendar`、`Task`、`ThreadCategory`、`ModelPluginMetadata`、`ContactContactGroup`、`ThreadCounts(categoryId, unread, total)`、FTS `ThreadSearch`/`ContactSearch`（`<Class>Search`）。來源：`app/src/flux/stores/thread-counts-store.ts:31`、`app/src/services/mail-access/counts.ts:29-31`、`app/src/flux/attributes/matcher.ts:364-366`、`app/src/flux/stores/database-store.ts:331`
- 已註冊的模型與任務（delta 可出現的 `__cls`）[確認] `app/src/global/mailspring-exports.js:78-124`

### 1.2 模型欄位

**Account**（不在 DB，存在 `config.json` 的 `accounts` 鍵）[確認] `app/src/flux/stores/account-store.ts:14-15,82-100,147-163`

| 欄位 | 型別 | 說明 | 來源 |
|---|---|---|---|
| name / provider / label / color | String | provider 值：`gmail`/`office365`/`outlook`/`imap`/`yahoo`/`yandex`/`eas` 等 | `app/src/flux/models/account.ts:42-89,213-230` |
| emailAddress | String，queryable | | `account.ts:50-53` |
| settings | Obj | `imap_*`、`smtp_*`、`*_security`、`*_allow_insecure_ssl`、`imap/smtp_certificate_sha256`、`refresh_token`、`graph_send`、`container_folder` | `account.ts:96-118` |
| autoaddress / aliases / defaultAlias | Obj | 自動 CC/BCC、別名 | `account.ts:63-73` |
| syncState | String | `ok` / `invalid`（認證失敗）/ `sync_error` | `account.ts:33-37,75-77` |
| syncError | Obj | `MailsyncProcessExit {code,error,signal}` | `account.ts:79-81` |
| authedAt | DateTime | | `account.ts:83-85` |
| pluginMetadata | 繼承 ModelWithMetadata | | |

- 行為：`usesLabels()` = provider 為 gmail；`usesOAuth()` = gmail/office365/outlook；`sendsViaGraph()` = `settings.graph_send` [確認] `account.ts:197-209`
- `preferredRemovalDestination()`：`core.reading.backspaceDelete` 為真或沒有封存分類 → 垃圾桶，否則封存分類 [確認] `account.ts:242-249`
- `hasCertificateSyncError()` 以字串搜尋 `ErrorCertificate` [確認] `account.ts:252-254`

**Thread**（`ModelWithMetadata`）[確認] `app/src/flux/models/thread.ts:39-130`

| 欄位 | JSON key | queryable | 說明 |
|---|---|---|---|
| snippet | snippet | 否 | |
| subject | subject | 是 | |
| unread / starred | — | 是 | 引擎端為計數（見 AttributeBoolean） |
| version | v | 是 | |
| categories | categories | 是（join `ThreadCategory`，`joinQueryableBy`: inAllMail、lmrt、lmst、unread） | getter = `folders ∪ labels`（`thread.ts:164-166`） |
| folders | folders | 否 | `Folder[]` |
| labels | labels | 否 | `Label[]`（Gmail） |
| participants | participants | 否 | `Contact[]`（無 ID） |
| attachmentCount | — | 否 | 只計非 inline 或 >12KB 的 inline（`thread.ts:102-106`） |
| firstMessageTimestamp | fmt | 是 | |
| lastMessageReceivedTimestamp | lmrt | 是 | 自然排序 DESC（`thread.ts:132-138`） |
| lastMessageSentTimestamp | lmst | 是 | 寄件備份排序用 |
| inAllMail | inAllMail | 是 | 不在 spam/trash 的標記 |

**Message**（`ModelWithMetadata`）[確認] `app/src/flux/models/message.ts:83-205`

| 欄位 | JSON key | queryable | 說明 |
|---|---|---|---|
| to/cc/bcc/from/replyTo | 同名 | 否 | `Contact[]` |
| date | date | 是 | 自然排序 ASC（`message.ts:238-240`） |
| body | — | JoinedData `MessageBody` | 需 `.include` |
| files | files | 否 | `File[]`（內嵌於 JSON） |
| events | events | 否 | `Event[]` |
| unread / starred / draft | — | 是 | 由各副本旗標推導 |
| snippet / subject | — | 否 | |
| threadId | threadId | 是 | |
| headerMessageId | hMsgId | 是 | |
| pristine / plaintext | — | 否 | |
| version | v | 是 | 草稿每次修改遞增 |
| replyToHeaderMessageId | rthMsgId | 否 | |
| forwardedHeaderMessageId | fwdMsgId | 否 | |
| folders | folders | 否 | `{folderId: PlacementFlags}`，每個實體副本一筆；旗標 1=unread、2=starred、4=draft（`message.ts:16-20,191-194,225-230`） |
| listUnsubscribe / listUnsubscribePost | hListUnsub / hListUnsubPost | 否 | |

- `toJSON()` 額外加 `file_ids`、草稿加 `object:'draft'`、有事件加 `event_id` [確認] `message.ts:279-291`
- App 建立的草稿 `folders` 保持 undefined，避免覆寫引擎的副本紀錄 [確認] `message.ts:225-230`
- `isHidden()`：「via Mailspring」提醒信或 id 以 `deleted-` 開頭（刪除中的草稿）[確認] `message.ts:452-461`
- `isInSpamOrTrashOnly()`：所有副本都在 spam/trash [確認] `message.ts:274-277`

**Category / Folder / Label**（`Model`，**無** metadata）[確認] `app/src/flux/models/category.ts:99-146`、`folder.ts`、`label.ts`

| 欄位 | queryable | 說明 |
|---|---|---|
| role | 是 | 見 1.4 |
| path | 是 | IMAP 路徑（modified UTF-7）；`displayName` 會解碼並去掉 `INBOX`/`[Gmail]`/`[Mailspring]`/`Mailspring/` 前綴（`category.ts:77-92`） |
| localStatus | 否 | 引擎填寫：`syncedMinUID`、`bodiesPresent`、`bodiesWanted`、`uidnext`、`busy`（`category.ts:140-146`） |

**File** [確認] `app/src/flux/models/file.ts:30-53`：`filename`（queryable）、`size`、`contentType`、`messageId`、`contentId`（inline 對應 `cid:`）、`localFilename`（App 寫入的實體檔名，引擎寫的沒有）。`safeDisplayName()` 會移除控制字元、bidi 字元、Windows 保留名稱與結尾點空白 [確認] `file.ts:88-105`。

**Contact** [確認] `app/src/flux/models/contact.ts:405-446`

| 欄位 | JSON key | queryable | 說明 |
|---|---|---|---|
| name | name | 否 | |
| hidden | h | 是 | 舊資料預設 false（`contact.ts:532-545`） |
| source | s | 是 | 舊資料預設 `mail`；另有 `carddav`/`gpeople`/`graph`（**[推論]** 對照 ContactBook.source） |
| email | email | 是 | |
| contactGroups | gis | 是（join `ContactContactGroup`） | 群組 ID 陣列 |
| refs | refs | 是 | 往來次數，自動完成排序依據 |
| info | info | 否 | vCard（`{vcf,href}`）/ Google People / MS Graph 原始資料（`contact.ts:10-149`） |

- FTS 可搜尋（`searchFields: ['content']`）[確認] `contact.ts:448-450`
- `isMe()` 依 AccountStore 帳號與別名比對 [確認] `contact.ts:562-564`

**ContactBook**：`readonly`（**宣告為 boolean 卻用 `Attributes.String`**）、`source: carddav|gpeople|graph` [確認] `app/src/flux/models/contact-book.ts:9-19`
**ContactGroup**：`name` [確認] `app/src/flux/models/contact-group.ts:9`
**Calendar**：`name`、`description`、`readOnly`(`read_only`)、`ownership`(`owner`: mine/other/'')、`path`、`color`、`order` [確認] `app/src/flux/models/calendar.ts:21-45`
**Event**：`calendarId`(`cid`,q)、`ics`、`icsuid`(q)、`recurrenceId`(`rid`,q；例外實例的原始時間)、`status`(q；TENTATIVE/CONFIRMED/CANCELLED)、`recurrenceStart`(`rs`,q)、`recurrenceEnd`(`re`,q)；事件細節全在 ICS 字串中 [確認] `app/src/flux/models/event.ts:14-63`
**ProviderSyncbackRequest**：`type`(q)、`error`、`props`、`responseJSON`(`response_json`)、`status` [確認] `app/src/flux/models/provider-syncback-request.ts:8-30`；**App 端無任何使用處**（僅註冊）[確認] grep 結果

### 1.3 ID 形成

| 對象 | 形成方式 | 來源 |
|---|---|---|
| Account.id | `sha256(email + JSON{imap_username,imap_host,smtp_username,smtp_host}).hex[0:8]`（改連線埠/安全性不換 ID） | [確認] `app/internal_packages/onboarding/lib/onboarding-helpers.ts:38-51` |
| Task.id、App 新增的 File.id | `local-xxxxxxxx-xxxx`（`generateTempId`）；`isTempId` 以 `local-` 判斷 | [確認] `app/src/flux/models/utils.ts:217-238`、`app/src/flux/tasks/task.ts:57` |
| 本機 Contact | `local-${accountId}-${email}`；`Account.me()` 為 `local-${id}-me` | [確認] `contact.ts:492-498`、`account.ts:156-166` |
| 草稿 headerMessageId | `${UUID大寫}@getmailspring.com` | [確認] `app/src/flux/stores/draft-factory.ts:66` |
| Thread/Message/Folder/Label/Contact/Event/Calendar（同步而來） | 引擎產生，App 視為不透明字串 | [未確認] 公式 |
| PluginMetadata 的 id | 以 getter 轉向 `pluginId` | [確認] `model-with-metadata.ts:36-45` |

### 1.4 `role` 取值與用途

| role | Standard | Hidden | Locked | 主要用途 |
|---|---|---|---|---|
| inbox | ✔ | | | 預設 perspective、Badge 計數、Gmail 封存＝移除此 Label |
| important | ✔（`core.workspace.showImportant`，預設 true 才算 standard） | ✔ | | Gmail 重要標記；排序時置頂（`thread.ts:195-216`） |
| snoozed | ✔ | ✔ | | 延後（snooze）資料夾 |
| sent | ✔ | ✔ | ✔ | 依 `lmst` 排序；引擎預設移動時**不**帶走 sent 副本 |
| drafts | ✔ | ✔ | ✔ | Locked：不可拖入 |
| all | ✔ | ✔ | | Gmail All Mail；`isArchive()` |
| spam | ✔ | | | 移入時所有副本都移；Message 預設隱藏 |
| archive | ✔ | ✔ | | 一般 IMAP 封存資料夾 |
| trash | ✔ | | | 同 spam |
| starred | | ✔ | | 只出現在 HiddenRoleMap |
| `[Mailspring]`（以 path 比對） | | ✔ | | Mailspring 自建容器資料夾 |

來源 [確認]：`app/src/flux/models/category.ts:17-57,169-194`；使用者可在偏好設定改對應（`ChangeRoleMappingTask`）`app/internal_packages/category-mapper/lib/preferences-category-mapper.tsx:80`。
注意：`CategoryStore.getCategoryByRole()` 只在 standard 清單找，`important` 在 `showImportant=false` 時會回 null [確認] `app/src/flux/stores/category-store.ts:85-96,188`。

### 1.5 Gmail 標籤 vs 一般 IMAP 資料夾

| 面向 | Gmail | 一般 IMAP | 來源 |
|---|---|---|---|
| Inbox | `Label` | `Folder` | [確認] `app/spec/tasks/task-factory-spec.ts:13-28` |
| All Mail / Spam / Trash | `Folder`（role all/spam/trash） | 一般 Folder（archive/spam/trash） | 同上 |
| Thread 分類 | `folders` + `labels` 兩者並存 | 只有 `folders` | `thread.ts:80-95` |
| Message 副本 | `folders` map 只記 Folder | 同 | `message.ts:191-194` |
| 標籤變更 | `ChangeLabelsTask`（只能對 thread，不能對 message） | 不適用 | `change-labels-task.ts:102-105` |
| 判斷方式 | `account.usesLabels()` / `inbox instanceof Label` | | `account.ts:197-199`、`task-factory.ts`（見第 2 章） |

**[推論]** Gmail 的 sent/drafts/important 是否為 Label 由引擎決定，App 端未寫死。

### 1.6 Plugin metadata

- `PluginMetadata { pluginId, version(JSON v), value(Obj) }`；`ModelWithMetadata.pluginMetadata` 為 queryable collection，join table `ModelPluginMetadata`，`joinOnField: pluginId`，JSON key `metadata` [確認] `app/src/flux/models/model-with-metadata.ts:8-68`
- 讀取：`value.expiration` 以 **Unix 秒**儲存，讀取時轉 `Date`；空物件視為 null [確認] `model-with-metadata.ts:83-99`
- 草稿直接附加：`directlyAttachMetadata` 將 `version += 1`、expiration 轉秒，隨 `SyncbackDraftTask` 一併提交（註解明言「必須與 C++ 相符」）[確認] `model-with-metadata.ts:101-122`
- 一般寫入走 `SyncbackMetadataTask`（見 2.2）。已見 pluginId：`send-later`（`app/src/flux/stores/draft-store.ts:706`）、`event-rsvp`（`app/src/flux/tasks/event-rsvp-task.ts:158-163`）、send-reminders（`app/internal_packages/send-reminders/lib/send-reminders-constants.ts:3,11`）、open/link tracking 按鈕（`app/internal_packages/open-tracking/lib/open-tracking-button.tsx:34`）
- 註解稱 metadata 為「Cloud-persisted data」[確認] `model-with-metadata.ts:4-7`；雲端同步實作在引擎 [未確認]

---

## 2. 任務目錄

**結論：任務是可序列化的「意圖 + 參數」模型，App 只做驗證、組裝與錯誤提示，真正的 local/remote 執行全在引擎；mail 類任務大量依賴 toggle 與 provider 分支，`ChangeFolderTask` 的「引擎回寫 undo 資料」是唯一值得原樣保留的精巧設計。**

### 2.1 Task 基底與生命週期

- `status`：`local`（**尚未**跑本地階段）→ `remote` → `complete` / `cancelled`；`source`、`error` 欄位 [確認] `app/src/flux/tasks/task.ts:7-31,60-65`
- 鉤子：`willBeQueued()`（驗證，拋例外即不送出）、`createUndoTask()/createUndoTasks()`、`createIdenticalTask()`（去掉 status/version/id）、`label()`（進行中提示）、`description()`（Undo 提示文字）、`numberOfImpactedItems()`、`onError(err)`、`onSuccess()` [確認] `task.ts:67-124`
- `canBeUndone`（預設 falsy）、`engineWritesUndoData`（預設 false）[確認] `task.ts:37-45`
- 送出流程：檢查已註冊、有 id、有 accountId → `willBeQueued()` → `status='local'` → stdin `queue-task` [確認] `app/src/flux/mailsync-bridge.ts:432-457`
- 完成回呼：收到 `Task` persist delta 且 `status==='complete'` 時，`error != null` 呼叫 `onError(error)`，否則 `onSuccess()`（只在主視窗）[確認] `mailsync-bridge.ts:544-563`
- `error` 結構：`{ key, debuginfo }`（由各任務 onError 解構可知）[確認] `app/src/flux/tasks/destroy-category-task.ts:29`

### 2.2 任務一覽

| 任務 | 用途 | payload（序列化欄位） | 驗證 / 錯誤處理 | Undo | 來源 |
|---|---|---|---|---|---|
| ChangeMailTask（抽象） | 修改 thread/message 集合 | `threadIds[]`、`messageIds[]`、`taskDescription`、`canBeUndone`（預設 **true**）、`isUndo` | — | `createUndoTask` = identical + `isUndo=true`；undo 的 undo 會拋例外 | `change-mail-task.ts:17-75` |
| ChangeFolderTask | 移動到資料夾 | `folder`(Folder)、`sourceFolderIds[]`、`undoPlacements`（引擎寫）、`restorePlacements`（undo 時給引擎） | 必須有 folder；thread 與 message 二擇一；`sourceFolderIds` 不得含目的地（建構時自動剔除） | 見 2.4；`engineWritesUndoData=true` | `change-folder-task.ts:20-45,47-63,90-92,145-162,187-227` |
| ChangeLabelsTask | Gmail 加/移標籤 | `labelsToAdd[]`、`labelsToRemove[]`(Label) | 不可含 messageIds；兩陣列必填；元素必須是 Label | 交換 add/remove | `change-labels-task.ts:21-128` |
| ChangeUnreadTask | 已讀/未讀 | `unread`(bool) | 無額外驗證（可用 messages） | `unread = !unread` | `change-unread-task.ts:34-52`（行號依原檔） |
| ChangeStarredTask | 星號 | `starred`(bool) | 必須有 threadIds | `starred = !starred` | `change-starred-task.ts:34-60` |
| ChangeRoleMappingTask | 改資料夾角色對應 | `path`、`role` | 無 | 不可 | `change-role-mapping-task.ts:10-13` |
| ExpungeAllInFolderTask | 清空資料夾（垃圾桶/垃圾郵件） | `folder` | 無 | 不可 | `expunge-all-in-folder-task.ts:11`；UI `app/internal_packages/thread-list/lib/thread-list-empty-folder-bar.tsx:29` |
| SyncbackCategoryTask | 新增/更名資料夾或標籤 | `path`（UTF-7 編碼）、`existingPath`（更名時）、`created`（引擎回寫新分類） | 呼叫端以 `waitForPerformRemote` 讀 `created`，沒有就顯示「Could not create folder」 | 不可 | `syncback-category-task.ts:11-47`；`app/internal_packages/category-picker/lib/move-picker-popover.tsx:151-164` |
| DestroyCategoryTask | 刪除資料夾/標籤 | `path` | onError：`folder-has-role-children`、`ErrorDelete`（debuginfo 含 ` - child ` 表示部分子資料夾已刪）、其他查 `LocalizedErrorStrings` | 不可 | `destroy-category-task.ts:12-53` |
| SyncbackDraftTask | 儲存草稿 | `draft`(Message)、`headerMessageId`；accountId 取自 draft | onError `no-drafts-folder` 顯示對話框 | 不可 | `syncback-draft-task.ts:11-39` |
| DestroyDraftTask | 刪除草稿 | `messageIds[]`；引擎回寫 `stubIds`（docs 提及） | 無 | 不可 | `destroy-draft-task.ts:10`；`docs/undo-redo-task-pattern.md:59-61` |
| SendDraftTask | 寄送 | `draft`、`headerMessageId`(getter)、`perRecipientBodies`（`self` + 每位收件者）、`silent`；accountId getter 取自 draft | 必須有 from、from 必須屬於已設定帳號且 accountId 一致；onError：`no-sent-folder`、`no-trash-folder`、`send-partially-failed`（debuginfo `smtpError:::emails`）、`smtp-auth-disabled`（依共用信箱/Microsoft 帳號給不同建議）、`send-failed` | 不可（Undo Send 另行實作，見 2.5） | `send-draft-task.ts:51-261` |
| SyncbackMetadataTask | 寫 plugin metadata | `pluginId`、`modelId`、`modelClassName`（小寫類別名）、`modelHeaderMessageId`、`value`、`undoValue`；expiration 轉秒 | pluginId、model 必填 | `canBeUndone = !!undoValue`；undo 交換 value/undoValue；description 固定「Changes saved」 | `syncback-metadata-task.ts:7-94` |
| GetMessageRFC2822Task | 取單封原始 MIME 寫檔 | `messageId`、`filepath` | 可能 complete 但沒寫檔，呼叫端需檢查 | 不可 | `get-message-rfc2822-task.ts:9-12`；`app/src/services/eml-utils.ts:81-84` |
| GetManyRFC2822Task | 匯出資料夾為 .eml / mbox | `folderId`、`folderPath`、`outputDir`、`format`(eml/mbox，只給 App 用)、`mboxPath`、`progress`、`result{total,exported,failed,outputDir,cancelled,errors[]}` | 取消後 status 仍可能是 complete，需看 `result.cancelled` | 不可 | `get-many-rfc2822-task.ts:6-46`；mbox 由 App 端逐批組裝 `app/src/services/mbox-utils.ts:4-24` |
| SendFeatureUsageEventTask | 回報付費功能使用（POST id.getmailspring.com） | `feature`；無 accountId 時取第一個帳號 | — | 不可 | `send-feature-usage-event-task.ts:10-25` |
| SyncbackContactTask | 新增/更新聯絡人 | `contact` | — | 不可 | `syncback-contact-task.ts:10-30` |
| DestroyContactTask | 刪除聯絡人 | `contacts[]` | — | 有 description 但 `canBeUndone` 未設 → **不可** | `destroy-contact-task.ts:11-32` |
| SyncbackContactGroupTask | 新增/更名群組 | `group`、`previousName` | — | 有 createUndoTask（改回舊名）但 `canBeUndone` 未設 | `syncback-contactgroup-task.ts:10-45` |
| DestroyContactGroupTask | 刪除群組 | `group` | — | createUndoTask = 重新建立同名群組（成員不還原）；`canBeUndone` 未設 | `destroy-contactgroup-task.ts:11-32` |
| ChangeContactGroupMembershipTask | 群組成員增減 | `group`、`contacts[]`、`direction`(add/remove) | 所有聯絡人與群組須同帳號 | createUndoTask 反向；`canBeUndone` 未設 | `change-contactgroup-membership-task.ts:12-69` |
| SyncbackEventTask | 建立/更新行事曆事件 | `event`、`calendarId`、`undoData`/`newData`（ICS 快照）、`taskDescription`、`rsvp`、`createdAnswer` | onError 處理衝突並重新同步行事曆 | `canBeUndone = !!undoData`；建立不可 undo | `syncback-event-task.ts:43-150,165,238` |
| DestroyEventTask | 刪除事件 | `events[]` | onSuccess 觸發 `sync-calendar` | 不可 | `destroy-event-task.ts:11-40` |
| EventRSVPTask | 寄送 iTIP REPLY/COUNTER | `ics`、`icsRSVPStatus`、`to`、`subject`、`messageId`、`method`、`comment` | REPLY 只保留自己的 ATTENDEE；Gmail 由行事曆寫入代回覆 | 不可 | `event-rsvp-task.ts:28-182` |
| DestroyModelTask | 舊時代通用刪除 | 非 attribute 欄位 | — | — | `destroy-model-task.ts`；**App 端無使用處**（冗餘） |

### 2.3 TaskFactory 的 provider 分支規則（完整）

[確認] `app/src/flux/tasks/task-factory.ts`（行號以原檔計）

| 意圖 | 函式 | 一般 IMAP（Inbox 為 Folder） | Gmail（Inbox 為 Label） | 無目的分類 |
|---|---|---|---|---|
| 依帳號分組 | `tasksForThreadsByAccountId` | 所有工廠都先依 accountId 分組，每帳號一個（或多個）任務 | 同左 | — `task-factory.ts:12-38` |
| 標為垃圾郵件 | `tasksForMarkingAsSpam` | `ChangeFolderTask(folder=spam)`，不限定來源 | 同左（spam 是 Folder） | 無 spam → 略過 `:40-46` |
| 非垃圾郵件 | `tasksForMarkingNotSpam` | `ChangeFolderTask(folder=inbox, sourceFolderIds=[spam])` | `ChangeFolderTask(folder=All Mail, sourceFolderIds=[spam])` | 目的地不是 Folder → 略過 `:48-60` |
| 封存 | `tasksForArchiving` | `ChangeFolderTask(folder=archive‖all, sourceFolderIds=perspective.sourceFolderIdsForAccount())`；無 perspective（MCP、通知、寄送並封存）→ `[]` 交由引擎預設 | `ChangeLabelsTask(remove=[inbox], add=[])`，**永不限定來源** | 無封存分類 → 略過 `:62-96` |
| 丟垃圾桶 | `tasksForMovingToTrash` | `ChangeFolderTask(folder=trash)`，不限定來源 | 同左 | 無 trash → 略過 `:98-104` |
| 已讀切換 | `taskForInvertingUnread` | 全部已讀 → 設未讀，否則設已讀（**toggle**） | 同左 | `:106-117` |
| 設已讀/未讀 | `taskForSettingUnread` | 明確值 | 同左 | `:119-131` |
| 星號切換 | `taskForInvertingStarred` | 全部無星 → 加星，否則移除（**toggle**） | 同左 | `:133-136` |

引擎端對 `ChangeFolderTask` 的副本選擇規則（App 註解所述契約）：目的地為 trash/spam → 每個副本都移；否則若有 `sourceFolderIds` 只移那些副本，沒有則移所有「role 不是 sent/drafts」的副本 [確認-註解] `change-folder-task.ts:20-45`。行為由 `app/spec/tasks/task-factory-spec.ts:43-110` 佐證。

其他 UI 端的 provider 分支：
- 「移動到」選單：選 Folder → `ChangeFolderTask`（來源限定為目前資料夾）；選 Gmail Label → `ChangeLabelsTask(remove=該 thread 的**所有** labels, add=[新標籤])` [確認] `app/internal_packages/category-picker/lib/move-picker-popover.tsx:167-200`
- 標籤選單：所有選取的 thread 都有該標籤 → 移除，否則加上（toggle by usage）[確認] `app/internal_packages/category-picker/lib/label-picker-popover.tsx:142-160`
- 側欄「全部標為已讀」：查出分類中 unread（非 spam/trash 再加 `inAllMail`）的 thread，`taskForSettingUnread(false, canBeUndone:true)` [確認] `app/internal_packages/account-sidebar/lib/sidebar-item.ts:173-198`

### 2.4 Undo/Redo 機制與提示文字

- `UndoRedoStore` 監聽 `queueTask/queueTasks`；**一批任務全部** `canBeUndone` 才建立 undo block [確認] `app/src/flux/stores/undo-redo-store.ts:44-90`
- 提示文字：各任務 `description()` 以「, 」串接，皆空則「Changes saved」[確認] `undo-redo-store.ts:94-97`；toast 顯示 3000ms（Undo Send 則顯示到期限）[確認] `app/internal_packages/undo-redo/lib/undo-redo-toast.tsx:59`
- undo：對 `engineWritesUndoData` 任務先等引擎回傳本地階段後的版本（上限 10 秒；2 秒內引擎沒回傳任何版本就改用 App 版本）再呼叫 `createUndoTasks()`；redo：重新排入 `createIdenticalTask()` [確認] `undo-redo-store.ts:13-14,122-138`
- 引擎回報 `undoPlacements: {}`（未移動任何副本）時，自動撤下該 undo block [確認] `undo-redo-store.ts:101-120`
- `ChangeFolderTask` 精確 undo：引擎在本地階段寫入 `undoPlacements = {messageId: [{folderId, bits}]}`；undo 任務 `folder=第一個仍存在的來源資料夾`（僅供描述）、`sourceFolderIds=[原目的地]`、`restorePlacements=undoPlacements`，引擎依旗標相符的副本送回各自原資料夾 [確認] `change-folder-task.ts:20-45,187-207`
- 近似 undo（引擎未回報）：依建立時記錄的 `_foldersAtCreation`（優先 scoped 來源、其次非 sent/drafts、最後任一）分組，每個來源資料夾一個 undo 任務 [確認] `change-folder-task.ts:208-238`；spec `app/spec/tasks/change-mail-tasks-spec.ts:232-365`
- 被動已讀（MessageStore 自動標已讀）以 `canBeUndone:false` 避免跳出 undo [確認] `app/src/flux/stores/message-store.ts:212-239`
- 已知缺陷：`ChangeStarredTask.description()` 多筆分支**沒有 return**，多筆時永遠顯示單數文字 [確認] `app/src/flux/tasks/change-starred-task.ts:41-46`

### 2.5 Undo Send / Send Later（跨任務的隱性契約）

- 送出時若 `core.sending.undoSend`（預設 5000ms，選項 5/15/30/60 秒或 0）> 0：不立即送，而是在草稿上附加 `send-later` metadata `{expiration, isUndoSend:true, actionKey}`，並以 `Actions.queueUndoOnlyTask(SyncbackMetadataTask…)` 只登記 undo、不送引擎 [確認] `app/src/flux/stores/draft-store.ts:566-590,700-716`；`app/src/config-schema.ts:334-342`
- 到期後**引擎**送出 `type: 'metadata-expiration'` 的 delta，App 的 send-later 外掛收到後清除 metadata 並呼叫 `Actions.sendDraft(..., {delay:0})` 真正排入 `SendDraftTask` [確認] `app/internal_packages/send-later/lib/main.ts:26-63`
- snooze、send-reminders 也靠同一個 `metadata-expiration` 機制 [確認] `app/internal_packages/thread-snooze/lib/snooze-store.ts:23-26`、`app/internal_packages/send-reminders/lib/send-reminders-store.ts:71-85`

---

## 3. Mailsync IPC 契約

**結論：每帳號一個 `mailsync --mode sync` 子程序，以「換行分隔 JSON」雙向溝通；憑證走 stdin 不走參數；崩潰後立即重啟直到觸發門檻，沒有指數退避；連線狀態、進度、錯誤分散在三個不同管道回報。**

### 3.1 程序啟動

| 項目 | 內容 | 來源 |
|---|---|---|
| 執行檔 | `<resourcePath>/mailsync`（`app.asar` → `app.asar.unpacked`） | [確認] `app/src/mailsync-process.ts:156` |
| 參數 | `--mode <sync|test|migrate|reset>`、`--verbose`（選用）、`--info <emailAddress>`（有帳號時） | [確認] `mailsync-process.ts:223-230` |
| 環境變數 | 繼承 `process.env`（null-prototype 物件防原型污染）+ `CONFIG_DIR_PATH`、`GMAIL_CLIENT_ID`、`GMAIL_CLIENT_SECRET`、`IDENTITY_SERVER`（renderer 中為 identity 根 URL，否則 `unknown`） | [確認] `mailsync-process.ts:207-221` |
| 憑證傳遞 | 子程序**第一次輸出 stdout 後**，App 寫入兩行：`JSON(account 含明文密碼/refresh_token)\n` 與 `JSON(identity 含 token)\n` | [確認] `mailsync-process.ts:243-250` |
| stdin 緩衝 | `highWaterMark = 1MB`（大型草稿 HTML） | [確認] `mailsync-process.ts:232-239` |
| verbose | `core.sync.verboseUntil` 時間戳（30 分鐘），啟用後重新啟動 App | [確認] `app/src/flux/mailsync-bridge.ts:25,179-201,366-374` |
| 日誌 | `<configDir>/mailsync-<accountId>.log` | [確認] `mailsync-bridge.ts:247-263` |

### 3.2 執行模式

| 模式 | 呼叫者 | 行為 | 來源 |
|---|---|---|---|
| `sync` | `MailsyncBridge._launchClient` | 長駐；stdout 串流 delta | `mailsync-process.ts:406-515` |
| `test` | 新增帳號驗證 | 一次性；回傳單一 JSON 結果，失敗含 `error`、`error_service`、`error_advice`、`certificates`、`error_offline`、`log` | `mailsync-process.ts:287-385,558-560`；`app/internal_packages/onboarding/lib/onboarding-helpers.ts:575-579` |
| `migrate` | 主程序啟動時 | 輸出含 `running migration` / `running vacuum` 時顯示狀態視窗；失敗提供「Rebuild」 | `mailsync-process.ts:536-552`；`app/src/browser/application.ts:122-140` |
| `reset` | 重設帳號快取 / 移除帳號 | 一次性；期間替換該帳號 client，結束後 `ensureClients` | `mailsync-process.ts:554-556`；`mailsync-bridge.ts:302-362` |

一次性模式的結果解析：從 stdout **由後往前**找第一行可 parse 的 JSON（引擎可能輸出進度文字或 Linux 診斷）[確認] `mailsync-process.ts:93-115`。錯誤訊息會以鍵名與值兩種方式遮蔽 `refresh_token/access_token/imap_password/smtp_password` [確認] `mailsync-process.ts:253-285`。

### 3.3 stdin 指令全集（App → 引擎）

| type | payload | 送出者 | 來源 |
|---|---|---|---|
| `queue-task` | `task`（Task.toJSON，含 `__cls`、`id`、`aid`、`status:'local'`） | `Actions.queueTask(s)` | [確認] `mailsync-bridge.ts:432-466` |
| `cancel-task` | `taskId` | `Actions.cancelTask` | [確認] `mailsync-bridge.ts:468-478` |
| `wake-workers` | — | 「立即同步」、上線/喚醒偵測、離線通知按鈕 | [確認] `mailsync-bridge.ts:265-270`；`app/src/window-event-handler.ts:87-89`；`app/internal_packages/notifications/lib/items/offline-notification.tsx:42` |
| `need-bodies` | `ids: string[]`（依帳號分組的 message id） | `Actions.fetchBodies`（MessageStore 發現 body 為 null） | [確認] `mailsync-bridge.ts:581-590`；`message-store.ts:318-323` |
| `sync-calendar` | —（可針對單一帳號） | RSVP/事件變更成功後、`application:sync-calendar` | [確認] `mailsync-bridge.ts:272-287` |
| `search-remote` | `searchId`、`fetchLimit`、`criteria?`（IMAP）/ `gmailRaw?`（Gmail X-GM-RAW）、`folderIds?` | 搜尋 perspective | [確認] `app/internal_packages/thread-search/lib/search-query-subscription.ts:81-114`；`app/src/services/search/search-query-backend-remote.ts:20-24,285-313` |
| `search-remote-cancel` | `searchId` | 搜尋結果訂閱解除 | [確認] `search-query-subscription.ts:195-210` |
| （開頭兩行） | account JSON、identity JSON | 程序啟動 | [確認] `mailsync-process.ts:243-250` |

注意：`_onQueueTask` 設定的 `task.origin`（stack trace）不是 attribute，`toJSON()` 不會帶出，等於死碼 [確認] `mailsync-bridge.ts:454` 對照 `model.ts:106-126`。`sendMessageToAccount` 在沒有 client 時跳出「無法同步」對話框（UX 不佳）[確認] `mailsync-bridge.ts:289-300`。

### 3.4 stdout delta 格式（引擎 → App）

- 每行一個 JSON：`{ "type": string, "modelClass": string, "modelJSONs": object[] }`；缺任一鍵即忽略；非 `{` 開頭的行（如 `Waiting for…`）略過；`dbg::` 前綴在結束時略過 [確認] `mailsync-bridge.ts:480-542`、`mailsync-process.ts:411-426,478-496`
- `type` 取值：`persist`、`unpersist` [確認] `app/src/flux/models/query-subscription.ts:126-134`；`metadata-expiration` [確認] `app/internal_packages/send-later/lib/main.ts:27`
- `modelClass` 取值：
  - 資料模型：`Thread`、`Message`、`Folder`、`Label`、`Contact`、`ContactBook`、`ContactGroup`、`Event`、`Calendar`、`File`（**[推論]** 依註冊清單）
  - `Task`：**[推論]** 為表名 `Task` 而非子類別名（bridge 註解「cannot use record.objectClass because of subclass names」，且 TaskQueue 訂閱 `findAll(Task)` 的 objectClass 為 `Task`）`mailsync-bridge.ts:548-550`、`app/src/flux/stores/task-queue.ts:65`
  - 控制訊息（不入 DatabaseStore）：

| modelClass | modelJSONs[0] | App 處理 | 來源 |
|---|---|---|---|
| `ProcessState` | `{ accountId, connectionError: bool }` | `OnlineStatusStore` 標記帳號離線/上線 | [確認] `mailsync-bridge.ts:508-511`；`app/src/flux/stores/online-status-store.ts:50-67` |
| `ProcessAccountSecretsUpdated` | 完整 Account JSON（含新 token） | `KeyManager.extractAndStoreAccountSecrets` 寫回金鑰庫 | [確認] `mailsync-bridge.ts:512-515` |
| `ProcessIdentityRefreshNeeded` | — | `IdentityStore.fetchIdentitySoon()`（5 秒 debounce） | [確認] `mailsync-bridge.ts:517-520` |
| `ProcessSearchResult` | 每筆 `{ id: searchId, done: bool }` | `Actions.remoteSearchResultReceived` | [確認] `mailsync-bridge.ts:521-524`；`search-query-subscription.ts:121-125` |

- 資料 delta 先以 IPC `mailsync-bridge-rebroadcast-to-all` 轉發給其他視窗，再於主視窗 inflate；單筆 inflate 失敗只略過該筆（每類別只回報一次 Sentry）[確認] `mailsync-bridge.ts:27-54,526-541,565-579`

### 3.5 當機、重啟與退避

- `close` 事件：任何結束（含 stdin EPIPE → code -2、spawn error → code -1）都發出 `Actions.mailsyncProcessExited(client)`；若是被替換的舊 client 則忽略；`SIGTERM`（App 主動 kill）不計 [確認] `mailsync-bridge.ts:397-421`、`mailsync-process.ts:451-515,517-534`
- `CrashTracker`：key = `{id, settings, authedAt}`（改設定即重置）；5 分鐘內結束 ≥5 次，或 30 分鐘內認證失敗 ≥2 次 → `tooManyFailures`，不再重啟並 `updateAccount(syncState=invalid|sync_error, syncError)` [確認] `mailsync-bridge.ts:68-137,409-418`
- 認證失敗判斷是**字串比對** stderr：`Response Code: 401/403`、`invalid_grant`、`ErrorAuthentication`、`ErrorCertificate` [確認] `mailsync-bridge.ts:56-66`；stderr 只保留最後一個 `*** Mailspring Sync` 例外，上限 100KB [確認] `mailsync-process.ts:117-130,428-441`
- 未達門檻：立即 `ensureClients()`（throttle 100ms）重啟 → **沒有指數退避** [確認] `mailsync-bridge.ts:207-227,419`。`BackoffScheduler` 只用在 DatabaseStore 的鎖定重試 [確認] `app/src/backoff-schedulers.ts:1-67`、`database-store.ts:283-361`
- 引擎內部有 120 秒重試等待（App 註解）[確認-註解] `app/src/browser/application.ts:741-742`
- 啟動 client 時若帳號 `syncState != ok`，先樂觀改回 `ok` [確認] `mailsync-bridge.ts:423-429`
- 使用者「Try Again」/重新連線 → `forceRelaunchClient` / `restartAccountSync`（清除 crash 紀錄）[確認] `mailsync-bridge.ts:232-245`；`app/internal_packages/notifications/lib/items/account-error-notif.tsx:68`
- 關閉主視窗：其他視窗開著時延遲 400ms 讓草稿存檔，之後 kill 所有 client [確認] `mailsync-bridge.ts:592-614`

### 3.6 睡眠 / 上線 / 離線

| 觸發 | 處理 | 來源 |
|---|---|---|
| 系統 `resume`、`unlock-screen` | 主程序送 `system-resumed` 給主視窗 → `onMayBeOnline` | [確認] `app/src/browser/application.ts:741-750`；`online-status-store.ts:34` |
| 瀏覽器 `online` 事件 | `onMayBeOnline` | [確認] `online-status-store.ts:33` |
| 5 分鐘 interval 晚到 >1 分鐘（推測剛睡醒） | `onMayBeOnline` | [確認] `online-status-store.ts:5-6,22-29` |
| `ProcessState.connectionError=false`（由離線轉上線） | `onMayBeOnline` + trigger | [確認] `online-status-store.ts:61-66` |
| 程序結束 | 清除該帳號離線狀態 | [確認] `online-status-store.ts:72-77` |

`onMayBeOnline` = throttle 3 秒送 `wake-workers` 給所有 client [確認] `online-status-store.ts:79-81`。

### 3.7 同步進度與錯誤如何到 UI

| 資訊 | 管道 | 消費者 | 來源 |
|---|---|---|---|
| 資料夾掃描/內文進度 | `Folder.localStatus`（Folder persist delta） | `FolderSyncProgressStore`：`scanProgress = 1-(syncedMinUID-1)/uidnext`、`bodyProgress = bodiesPresent/bodiesWanted`；摘要文字「Scanning messages / Caching recent mail / Checking for mail」；權重以 uidnext 估計 | [確認] `app/src/flux/stores/folder-sync-progress-store.ts:51-139` |
| 分類清單是否同步完成 | 任一資料夾 `scanProgress>0` | 新帳號聚焦 inbox | [確認] `folder-sync-progress-store.ts:149-169`；`account-store.ts:52-66` |
| 帳號離線 | `ProcessState` | OnlineStatusStore → 離線通知 | 見 3.6 |
| 帳號錯誤 | App 自行判定後寫 `Account.syncState/syncError` 到 config | 帳號錯誤通知、偏好設定 | [確認] `mailsync-bridge.ts:411-418`；`account-error-notif.tsx:97-99` |
| 任務錯誤 | `Task.error {key,debuginfo}` | 各任務 `onError` 對話框 | 見 2.1 |
| 分類未讀/總數 | 引擎維護 `ThreadCounts` 表，App 在 Thread delta 後（throttle 1 秒）`SELECT * FROM ThreadCounts` | ThreadCountsStore / BadgeStore | [確認] `app/src/flux/stores/thread-counts-store.ts:18-42` |

---

## 4. 反應式資料讀取

**結論：「唯讀 SQL + 變更 delta 失效 + 視窗化結果集」的骨架值得保留，但 JS 端以 Matcher 重新模擬 SQL 語意、OFFSET 分頁、每封 thread 一個子訂閱等作法是主要技術債。**

### 4.1 讀取路徑

1. `DatabaseStore.findAll/find/findBy/count/modelify` 建立 `Query`（ModelQuery）[確認] `database-store.ts:460-566`
2. `run()` → `query.sql()` → `_query()`；資料庫未開啟前的查詢先排隊 [確認] `database-store.ts:230-235,578-586`
3. 前景：better-sqlite3 同步執行（prepared statement LRU 500），遇 `database is locked` / `schema has changed` 以指數退避重試（50→500ms，最多 6 次）；`malformed` → 要求重設資料庫 [確認] `database-store.ts:148,283-361,42-54`
4. 背景（`query.background()`）：fork `database-agent.js` 子程序（閒置 5 秒自動結束；Windows 被防毒擋 fork 時退回本程序）[確認] `database-store.ts:367-439`、`app/src/flux/stores/database-agent.js:1-42`
5. `inflateResult` 由 `data` JSON 建模型 → `formatResult`

SQL 最佳化：只有一個 join matcher 且其他條件/排序欄位都在 `joinQueryableBy` 時，整個 WHERE/ORDER/LIMIT 改在 join table 子查詢執行（thread list 的關鍵最佳化）[確認] `app/src/flux/models/query.ts:394-450`。

### 4.2 QuerySubscription

| 機制 | 說明 | 來源 |
|---|---|---|
| 建立 | 不可訂閱 count 查詢；有 `initialModels` 時直接用 | `query-subscription.ts:23-55` |
| 變更套用 | `objectClass` 相同才處理；`unpersist` 移除；`persist` 以 `item.matches(query.matchers())` 在 JS 判斷是否該在結果集中 | `query-subscription.ts:93-176` |
| 影響分類 | 已知影響（在集合內且排序值未變）→ 直接重建結果；未知影響（加入/移除/排序改變，或 offset>0 時有未匹配物件）→ `update({mustRefetchEntireRange})` | 同上 |
| 重抓策略 | 先只抓 ID（`idsOnly`），再補抓缺少的完整模型；捲動時只抓缺漏區段 | `query-subscription.ts:193-326` |
| 版本號 | `_queryVersion` 防止過期結果覆蓋 | `query-subscription.ts:107-110,254-284` |
| 失敗 | 保留上次結果、只回報第一次 | `query-subscription.ts:291-318` |
| 結果 | `emitResultSet` 時輸出不可變 `QueryResultSet`（ids + modelsHash + offset），否則輸出模型陣列 | `query-subscription.ts:328-368`；`query-result-set.ts:1-60` |
| Pool | key = **SQL 字串**；所有訂閱都收到每一筆 change record | `query-subscription-pool.ts:21-38,105-119`（行號依原檔） |

`QueryRange`：`{offset, limit}`、infinite（皆 null）、`rangesBySubtracting`、`isContiguousWith` [確認] `app/src/flux/models/query-range.ts:1-101`。`MutableQuerySubscription.replaceRange({start,end})` 以 `query.page(start,end)`（以 50 筆為單位、前後各墊 100 筆）換查詢；只改範圍時保留既有集合 [確認] `mutable-query-subscription.ts:6-36`、`query.ts:252-257`。

### 4.3 ObservableListDataSource（虛擬化清單與選取）

- 清單元件呼叫 `setRetainedRange({start,end})` → 第一次呼叫才訂閱 Observable → 轉呼叫 `subscription.replaceRange` [確認] `app/src/flux/stores/observable-list-data-source.ts:19-59`
- `count()` 是估計值：結果集 end 等於期望 end 時取最大值（表示還有更多），否則用實際 end [確認] `observable-list-data-source.ts:30-36`
- 每次新結果集：`selection.removeItemsNotMatching(query.matchers())`，讓「離開清單」的項目自動從選取中移除 [確認] `observable-list-data-source.ts:41-47`
- Thread list：每個 thread 再建立一個 `QuerySubscription<Message>`（`message-${id}`）並以 `combineLatest` 合併成 `thread.__messages` [確認] `app/internal_packages/thread-list/lib/thread-list-data-source.ts:11-101`
- Unread perspective：被讀過的 thread 加入白名單直到離開該 view（不重抓，只換 query 讓 delta 比對）[確認] `app/src/flux/models/unread-query-subscription.ts:15-60`
- 搜尋：本機 FTS 查詢 + 遠端搜尋讓引擎下載符合信件的內文入索引，結果仍只來自本機查詢；`StructuredSearchMatcher.evaluate` 一律為 true 以強制重抓 [確認] `search-query-subscription.ts:77-80`、`matcher.ts:300-326`

### 4.4 值得保留 vs 技術債

| 值得保留 | 技術債 |
|---|---|
| 單一寫入者（引擎）+ App 唯讀，消除雙寫衝突 | JS `Matcher.evaluate` 重複實作 SQL 語意，複雜查詢只能「一律重抓」 |
| delta 驅動失效，而非輪詢 | 每筆 change record 廣播給**所有**訂閱（O(訂閱數×物件數)），thread list 又為每個 thread 開子訂閱 |
| 先抓 ID 再補模型、只抓缺漏區段 | OFFSET 分頁 + 前後各墊 100 筆；`count()` 只是估計，捲軸不精確 |
| join table 反正規化排序欄位（ThreadCategory） | `data` JSON blob + `json_extract`（地址查詢 `app/src/services/message-address-sql.ts:27-34`） |
| 選取隨查詢結果自動修剪 | 以 SQL 字串當訂閱 key；跨視窗以 IPC 重播 delta |
| 背景查詢避免卡 UI | 背景查詢靠 fork Node 子程序；多處 `setTimeout`/throttle 魔術數字 |

---

## 5. MailboxPerspective

**結論：Perspective 是「查詢定義 + 拖放/移除語意」的類別叢集；「移除」的意義依 view（封存檢視→垃圾桶、spam/trash→無動作、Label→移除標籤、Folder→偏好目的地）而變，且全部寫在子類別裡。**

### 5.1 類型與查詢

| 類型 | 建立 | 查詢條件 | 排序 | 未讀數 | 來源 |
|---|---|---|---|---|---|
| Empty | `forNothing()` | `lastMessageReceivedTimestamp = -1`（必為空） | 自然 | 0 | `mailbox-perspective.ts:333-355` |
| Drafts | `forDrafts(accountIds)` | `threads()` 回 null；改用 DraftList sheet | — | `OutboxStore.itemsForAccount` 數量（**見 7.3 缺陷，實際恆為 0**） | `mailbox-perspective.ts:258-285` |
| Starred | `forStarred(accountIds)` | `starred=1 AND inAllMail=1`；非全部帳號才加 `accountId IN` | lmrt DESC | 0 | `mailbox-perspective.ts:287-331` |
| Category（含統一收件匣） | `forCategory/forCategories/forStandardCategories/forInbox` | `categories containsAny(ids)`；非 spam/trash 加 `inAllMail=1`；同帳號多分類加 `DISTINCT` | 寄件備份用 lmst DESC，其餘 lmrt DESC | 各分類 `ThreadCounts.unread` 加總 | `mailbox-perspective.ts:357-427` |
| Unread | `forUnread(inboxCategories)` | `categories containsAny AND ((unread AND inAllMail) OR id IN 最近讀過)` | lmrt DESC | 0 | `mailbox-perspective.ts:592-603`；`unread-query-subscription.ts:15-28` |
| Search | `new SearchMailboxPerspective(source, query)` | 本機 FTS/結構化搜尋，未指定 trash/spam 時自動加 `NOT (in:trash OR in:spam)`，上限 1000 | lmrt DESC | — | `app/internal_packages/thread-search/lib/search-mailbox-perspective.tsx:64-74`；`search-query-subscription.ts:60-75` |
| Snoozed（外掛） | `forStandardCategories(ids,'snoozed')` | 同 Category | | | `app/internal_packages/thread-snooze/lib/snooze-account-sidebar-extension.ts:10` |

- 統一收件匣：多帳號時側欄對 `inbox/important/sent/(archive|all)/spam/trash` 各建一個多分類 Category perspective，子項為各帳號 [確認] `app/internal_packages/account-sidebar/lib/sidebar-section.ts:85-137`
- 單帳號側欄順序：Inbox、Unread、Starred、其餘 standard（排除 drafts/snoozed）、Drafts [確認] `sidebar-section.ts:44-81`
- 預設 perspective：所有帳號的 Inbox；分類未載入前回 Empty [確認] `app/src/flux/stores/focused-perspective-store.ts:174-184`
- 持久化：`AppEnv.savedState.perspective = toJSON()`（Category 類存 `serializedCategories`）、`sidebarAccountIds` [確認] `focused-perspective-store.ts:101-128,190-221`；`mailbox-perspective.ts:70-91,378-382`

### 5.2 `canReceiveThreadsFromAccountIds`（可否拖入）

| 類型 | 規則 | 來源 |
|---|---|---|
| 基底 | 傳入帳號非空，且全部屬於此 perspective 的帳號 | `mailbox-perspective.ts:205-211` |
| Category | 基底 **且** 沒有任何 Locked 分類（sent/drafts） | `mailbox-perspective.ts:448-453` |
| Starred | 同基底 | `mailbox-perspective.ts:309-311` |
| Drafts / Empty / Search | 永遠 false | `mailbox-perspective.ts:275-277,352-354`；`search-mailbox-perspective.tsx:76-78` |

### 5.3 `actionsForReceivingThreads`（拖入後產生的任務）

Starred：`ChangeStarredTask(starred:true)` [確認] `mailbox-perspective.ts:313-322`。
Category（`current` = 目前聚焦的 perspective）[確認] `mailbox-perspective.ts:455-535`：

| 條件（依序判斷） | 任務 |
|---|---|
| 目前 view 是 Locked（sent/drafts） | 無 |
| 目標分類 = 目前分類 | 無 |
| 目標為 All Mail 且目前是 Label | `ChangeLabelsTask(remove=[目前 Label])`（等同封存） |
| 目標為 Folder | `ChangeFolderTask(folder=目標, sourceFolderIds=目前 view 的資料夾)` |
| 目標為 Label 且目前是 Folder（如從 trash/spam 拖到標籤） | `ChangeFolderTask(folder=All Mail)` + `ChangeLabelsTask(add=[目標])` |
| 其他（Label → Label） | `ChangeLabelsTask(add=[目標], remove=[目前 Label]或[])` |

Unread：在 Category 規則後再加 `ChangeUnreadTask(unread:true)` [確認] `mailbox-perspective.ts:605-617`。

### 5.4 `tasksForRemovingItems`（「移除」= 退格/滑動/工具列移除）

| 類型 / 情境 | 結果 | 來源 |
|---|---|---|
| 基底 / Drafts / Empty | `[]` | `mailbox-perspective.ts:250-255` |
| Starred | `taskForInvertingStarred`（toggle，實務上 = 移除星號） | `mailbox-perspective.ts:324-330` |
| Category：檢視的是封存（全部分類為 all/archive） | `tasksForMovingToTrash` | `mailbox-perspective.ts:559-561` |
| Category：檢視 spam 或 trash | `[]`（不動作） | `mailbox-perspective.ts:563-566` |
| Category：帳號無偏好目的地 | 略過該帳號 | `mailbox-perspective.ts:569-571` |
| Category：目前分類是 Label 且偏好目的地非 trash | `ChangeLabelsTask(remove=[目前 Label, Inbox Label])` | `mailbox-perspective.ts:572-581` |
| Category：其他 | `ChangeFolderTask(folder=偏好目的地, sourceFolderIds=目前資料夾)` | `mailbox-perspective.ts:582-587` |
| Unread | Category 結果 + `ChangeUnreadTask(unread:false)` | `mailbox-perspective.ts:619-628` |
| Search | 偏好目的地為 trash → `tasksForMovingToTrash`；否則 `tasksForArchiving`（不限定來源，Gmail 走移除 Inbox 標籤） | `search-mailbox-perspective.tsx:80-95` |

「偏好目的地」= `Account.preferredRemovalDestination()`（`core.reading.backspaceDelete` 或無封存分類 → trash，否則 archive/all）[確認] `account.ts:242-249`；`app/src/config-schema.ts:176-180`。
其他判斷：`canArchiveThreads`（非封存檢視且所有帳號有封存分類）、`canMoveThreadsTo(role)`（目前不是該 role 且所有帳號都有）[確認] `mailbox-perspective.ts:229-248`；`sourceFolderIdsForAccount` 只對 Folder 回傳 ID，Label 與無分類 perspective 回 `[]` [確認] `mailbox-perspective.ts:169-176`、`app/spec/mailbox-perspective-spec.ts:124-146`。

---

## 6. 已讀邏輯與焦點

**結論：「焦點（focused）= 開啟並觸發載入與自動已讀；鍵盤游標（keyboardCursor）= 只在清單模式下移動的選擇指標」；自動已讀只發生一次、可設定延遲、且不進 undo。**

### 6.1 自動標已讀

| 規則 | 內容 | 來源 |
|---|---|---|
| 設定鍵 | `core.reading.markAsReadDelay`，預設 500ms，選項 0 / 500 / 2000 / -1（手動） | [確認] `app/src/config-schema.ts:144-155` |
| 觸發點 | `_fetchFromCache` 完成後呼叫 `_markAsRead()` | [確認] `message-store.ts:290-315` |
| 只做一次 | 以 `_lastMarkedAsReadThreadId` 防止同一 thread 重複；焦點清空時重置 | [確認] `message-store.ts:186-190,219-221` |
| 延遲後再確認 | 仍是同一 thread 且仍 unread 才送出 | [確認] `message-store.ts:228-237` |
| 任務 | `taskForInvertingUnread(..., canBeUndone:false)`，`source:'Thread Selected'` | [確認] `message-store.ts:230-236` |
| 焦點切換去彈跳 | 前緣 + 後緣 100ms，快速瀏覽不會大量查詢 | [確認] `message-store.ts:162-184` |

### 6.2 訊息展開/摺疊與隱藏

- 預設展開：所有 unread、最後一封草稿、最後一封訊息（標記 `'default'`）；使用者切換為 `'explicit'` [確認] `message-store.ts:271-278,332-349`
- 「全部展開/摺疊」：有摺疊就全展開，否則摺疊除最後一封外全部 [確認] `message-store.ts:241-249`
- 隱藏規則：非 spam/trash 檢視時，隱藏**所有副本**都在 spam/trash 的訊息；在 spam/trash 檢視時，任一副本在其中或為草稿才顯示；可切換顯示隱藏項 [確認] `message-store.ts:35-50,251-256`
- 回覆草稿排在被回覆訊息之後，找不到則放最後 [確認] `message-store.ts:351-382`
- 展開時自動 `Actions.fetchFile`（只解析路徑，見 7.1）；body 為 null 時送 `need-bodies` [確認] `message-store.ts:318-330`
- 有單封草稿 persist/unpersist 時就地增刪，否則重新查詢整串 [確認] `message-store.ts:122-160`

### 6.3 Focused content vs 鍵盤焦點

| 概念 | 內容 | 來源 |
|---|---|---|
| `focused(collection)` | 目前開啟的模型（`thread`、`file`…）；`setFocus` 設定；設定時也同步鍵盤游標 | [確認] `app/src/flux/stores/focused-content-store.ts:138-170` |
| `keyboardCursor(collection)` | 鍵盤游標；`setCursorPosition` 設定 | [確認] `focused-content-store.ts:119-136` |
| `keyboardCursorEnabled` | 只有 `layoutMode === 'list'`（單欄清單模式）為 true | [確認] `focused-content-store.ts:82,300` |
| 版面切換 | list → split：游標轉為焦點（非郵件區段時 thread 除外，避免誤標已讀）；split → list：焦點轉為游標並清空焦點 | [確認] `focused-content-store.ts:172-194` |
| 資料變更 | 焦點模型被更新則替換為新版；被刪除則透過 action 取消焦點 | [確認] `focused-content-store.ts:196-229` |
| 帳號移除 | 清掉屬於已移除帳號的焦點/游標 | [確認] `focused-content-store.ts:89-112`（約略） |
| FocusedContactsStore | MessageStore 載入完成後才計算參與者；`focusContact` 以 `(accountId,email)` 查 Contact 並以目前郵件中的名稱覆蓋 | [確認] `app/src/flux/stores/focused-contacts-store.ts:44-58,87-110` |

---

## 7. 附件、寄件匣、連線狀態

**結論：附件下載完全由引擎負責，App 只依固定路徑規則讀檔；寄件匣只是「排隊中的寄送/存草稿任務」清單（且有缺陷）；連線狀態由引擎回報，App 只做喚醒。**

### 7.1 附件

| 流程 | 內容 | 來源 |
|---|---|---|
| 快取路徑 | `<configDir>/files/<id小寫[0:2]>/<id[2:4]>/<id>/<localFilename 或 safeDisplayName>`；路徑逃逸檢查 | [確認] `app/src/flux/stores/attachment-store.ts:34,67-83` |
| 「下載」 | `Actions.fetchFile` 只解析路徑（找不到時取資料夾內唯一檔案）並產生預覽；**沒有**任何要求引擎下載附件的指令；`getDownloadDataForFile` 固定回 null（「if we ever support downloads again」） | [確認] `attachment-store.ts:85-88,117-134,167-174`；**[推論]** 引擎在抓內文時一併下載附件 |
| 開啟 | `shell.openPath` | [確認] `attachment-store.ts:176-183` |
| 另存 | 存檔對話框，預設上次下載目錄或 `~/Downloads`（不存在用 temp）；`core.attachments.openFolderAfterDownload` | [確認] `attachment-store.ts:194-231,303-323`；`config-schema.ts:129-133` |
| 全部另存 | 選資料夾、檔名衝突自動加序號 | [確認] `attachment-store.ts:233-301` |
| 縮圖預覽 | `core.attachments.displayFilePreview`；產生 `<file>.png` | [確認] `attachment-store.ts:136-161` |
| 快速預覽 | 獨立視窗；pdfjs、mammoth(docx)、snarkdown(md)、xlsx 系列；macOS 用 qlmanage | [確認] `app/src/quickpreview/index.ts:47-68,215-222,291` |
| 新增附件 | 以草稿為單位序列化；單檔與總量上限 **25MB**；建立 `File(id=local-…, contentId=inline 時產生)`，複製到內部路徑 | [確認] `attachment-store.ts:470-520,567,587` |
| 清理 | 草稿刪除或寄送成功時刪除草稿自有（temp id）的檔案 | [確認] `attachment-store.ts:53-58,429-440` |
| inline 圖片 | 讀信時把 `<img src="cid:X">` 以 regex 換成 `file://<path>`；其餘 `cid:` 換成透明像素；附件列只顯示非 inline 或 body 未引用的檔案 | [確認] `app/internal_packages/message-list/lib/message-item-body.tsx:134-166`；`app/internal_packages/message-list/lib/message-item.tsx:131-135` |

### 7.2 寄送相關
- `SendDraftTask` 驗證與錯誤見 2.2；成功時發 `draftDeliverySucceeded`、播放音效（`core.sending.sounds`）、呼叫 composer 外掛 `onSendSuccess` [確認] `send-draft-task.ts:142-161`
- 每位收件者不同內文（追蹤用）：有外掛 `needsPerRecipientBodies` 且非 Graph 寄送時產生 `perRecipientBodies`，`self` 為寄件備份版本 [確認] `send-draft-task.ts:57-86`

### 7.3 OutboxStore
- 內容 = TaskQueue 中未完成的 `SendDraftTask` 與 `SyncbackDraftTask` [確認] `app/src/flux/stores/outbox-store.ts:15-24`（行號依原檔）
- **缺陷**：`itemsForAccount` 過濾 `task.draftAccountId`，但任務沒有這個屬性（全庫只此一處），結果恆為空陣列 → Drafts perspective 的計數恆為 0 [確認] `outbox-store.ts:26-28` 與 grep `draftAccountId`

### 7.4 OnlineStatusStore
- 偵測方式：完全依引擎 `ProcessState.connectionError`；`isOnline()` = 沒有任何離線帳號；另有 `isAccountOnline`、`offlineAccountIds` [確認] `online-status-store.ts:38-67`
- 退避：App 不做連線退避；只有喚醒（見 3.6）。引擎內部 120 秒重試 [確認-註解] `application.ts:741-742`

### 7.5 TaskQueue
- 訂閱 `findAll(Task)` 整張表，throttle 150ms 拆成 `queue()`（未完成）與 `completed()` [確認] `task-queue.ts:63-95`
- `waitForPerformLocal`（status ≠ local）與 `waitForPerformRemote`（complete）以 Promise 等待引擎回寫 [確認] `task-queue.ts:130-156`
- 文件仍宣稱「TaskQueue 會在離線時暫停、持久化到磁碟」——實際上排隊/重試完全在引擎 [確認] `task-queue.ts:18-53`（註解過時）

---

## 8. 憑證與雲端相依

**結論：所有機密集中成一個 JSON，以 Electron `safeStorage` 加密後塞在 `config.json`；Mailspring ID 驅動付費配額與多個雲端功能，但核心收發信不依賴它。**

### 8.1 KeyManager

| 項目 | 內容 | 來源 |
|---|---|---|
| 儲存方式 | 全部機密組成單一 `{key: value}` JSON → `safeStorage.encryptStringAsync`（Windows 為 DPAPI **[推論]**）→ 存 `config.json` 的 `credentials` 鍵 | [確認] `app/src/key-manager.ts:13-26,130-210` |
| 帳號機密 | `${email}-imap`、`${email}-smtp`、`${email}-refresh-token` | [確認] `key-manager.ts:47-83` |
| Mailspring ID token | `Mailspring Account` | [確認] `app/src/flux/stores/identity-store.ts:14,104-132` |
| Views 外掛憑證 | `view-credential:${viewId}:${credentialId}` | [確認] `app/internal_packages/views/lib/credentials/store.ts:44-86` |
| 帳號存檔 | `extractAndStoreAccountSecrets` 先剝除密碼再存 config；啟動引擎前 `insertAccountSecrets` 放回 | [確認] `key-manager.ts:59-83`；`account-store.ts:147-163,241-270` |
| 失敗策略 | 讀得到但解不開時**不**回傳空集合（避免覆寫抹掉所有密碼），改顯示致命對話框並結束 App；Linux `v10` 假金鑰視為不可用 | [確認] `key-manager.ts:28-33,141-161,195-244` |
| 移除帳號 | 先 Google 撤銷授權（只 Gmail，5 秒逾時，失敗吞掉），再重設快取、刪機密；最後一個帳號則重設整個資料庫 | [確認] `account-store.ts:185-223`；`app/src/oauth-revocation.ts:5-56` |

### 8.2 IdentityStore 與雲端端點

- 根 URL：production `https://id.getmailspring.com`、staging、development `http://localhost:5101`（依 `config.env`）[確認] `app/src/flux/mailspring-api-request.ts:35-50`
- 驗證：`Authorization: Basic base64(token:)`、`credentials: include`；沒有 identity 直接丟例外 [確認] `mailspring-api-request.ts:87-148`
- Identity 結構：`id, token, firstName, lastName, emailAddress, stripePlan, stripePlanEffective, featureUsage{feature:{featureLimitName, usedInPeriod, quota, period}}`；可 `{skipped:true}` 略過登入 [確認] `identity-store.ts:16-34`
- 輪詢：主視窗啟動 1 秒後、之後每 10 分鐘 `GET /api/me`；`hasProFeatures()` = `stripePlanEffective !== 'Basic'` [確認] `identity-store.ts:86-102,235-267`

| 端點 | 用途 | 來源 |
|---|---|---|
| `GET /api/me` | 更新 identity / 配額 | `identity-store.ts:242-246` |
| `POST /api/login-link` | 帳務網站 SSO 連結 | `identity-store.ts:211-218` |
| `POST /api/save-public-asset` | 上傳公開檔（簽名照片） | `mailspring-api-request.ts:52-73`；`app/internal_packages/composer-signature/lib/signature-photo-picker.tsx` |
| `POST /api/share-static-page` | 分享 thread 靜態頁 | `mailspring-api-request.ts:75-85`；`app/internal_packages/thread-sharing/lib/main.tsx` |
| `/api/grammar/check` | 文法檢查 | `app/internal_packages/composer-grammar-check/lib/grammar-check-service.ts:121-124` |
| `/api/translate` | 翻譯 | `app/internal_packages/translation/lib/service.ts:242-245` |
| `/api/info-for-email-v2/:email` | 聯絡人側欄個人資料 | `app/internal_packages/participant-profile/lib/participant-profile-data-source.ts:34-37` |
| `/onboarding` | 新手登入頁 | `app/internal_packages/onboarding/lib/page-authenticate.tsx:11` |
| 電子報訂閱、Views agent/sharing | 其他 | `app/internal_packages/onboarding/lib/newsletter-signup.tsx:58-91`；`app/internal_packages/views/lib/agent/client.ts:159`；`app/internal_packages/views/lib/sharing/client.ts:129` |
| 引擎端 | `IDENTITY_SERVER` 環境變數、`SendFeatureUsageEventTask`、`ProcessIdentityRefreshNeeded`、`ErrorIdentityMissingFields` | `mailsync-process.ts:80-83,212-221`；`send-feature-usage-event-task.ts:20-25` |

### 8.3 FeatureUsageStore（付費牆）

- 配額來自 identity 的 `featureUsage`；`isUsable` = 無配額（`quota` 0/未定義）→ **可用**，否則 `usedInPeriod < quota`；沒有 identity 時回 `EMPTY_FEATURE_USAGE`（quota 0）→ 也算可用 [確認] `app/src/flux/stores/feature-usage-store.tsx:127-133,167-183`
- `markUsedOrUpgrade`：不可用時顯示升級視窗（拒絕則 reject `NoProAccessError`），可用則本地 +1 並排 `SendFeatureUsageEventTask`（`contact-profiles`、`translation` 由伺服器端記錄）[確認] `feature-usage-store.tsx:12,135-155`
- 受管制功能：`snooze`、`send-later`、send-reminders、`thread-sharing`、`contact-profiles`、`translation`、`grammar-check`、composer metadata 切換鈕（open/link tracking 依 pluginId）[確認] `app/internal_packages/thread-snooze/lib/snooze-store.ts:38`、`send-later/lib/send-later-button.tsx:83`、`send-reminders/lib/send-reminders-utils.ts:30`、`thread-sharing/lib/thread-sharing-popover.tsx:56`、`participant-profile/lib/sidebar-participant-profile.tsx:245`、`translation/lib/composer-button.tsx:22`、`composer-grammar-check/lib/grammar-check-store.ts:5,106`、`app/src/components/metadata-composer-toggle-button.tsx:41-49,109`

### 8.4 沒有 Mailspring 雲端時

| 功能 | 狀態 | 依據 |
|---|---|---|
| IMAP/SMTP/Gmail/Microsoft 收發、搜尋、資料夾/標籤操作 | 可運作 | 全在本機引擎 **[推論]** |
| 翻譯、文法檢查、聯絡人個人資料、thread 分享、簽名照片上傳、Views 分享/agent | 失效（`makeRequest` 無 identity 即丟例外） | [確認] `mailspring-api-request.ts:105-109` |
| 付費配額 | 不受限（無 identity 視為可用） | [確認] 8.3 |
| Snooze / Send later / Undo Send / Send reminders | App 端靠引擎 `metadata-expiration`，**[未確認]** 引擎在無 identity 時是否仍保存並觸發 metadata 到期 |  |
| Open / Link tracking | 需雲端追蹤伺服器 **[推論]**（App 端未見端點） | |
| Plugin metadata 跨裝置同步 | 失效 **[推論]**（註解稱 cloud-persisted） | `model-with-metadata.ts:4-7` |
| Gmail OAuth | 需 Google client id/secret（寫死於 onboarding constants，經環境變數傳給引擎） | [確認] `mailsync-process.ts:16-19,212-216` |

---

## 9. 結論清單

**結論：保留「引擎單一寫入 + 任務意圖 + delta 驅動」的核心契約與各項郵件語意不變條件，丟掉 toggle、字串比對、隱性跨模組契約與 Electron 特有的權宜作法。**

### 9.1（a）必須保留的行為與不變條件

1. **單一寫入者**：只有同步引擎寫郵件資料庫；UI 端唯讀，所有變更以任務提交（`database-store.ts:588-590`）。
2. **任務生命週期**：`local → remote → complete/cancelled`；`waitForPerformLocal/Remote` 語意；完成時依 `error {key,debuginfo}` 分派成功/失敗（`task.ts:7-12`、`mailsync-bridge.ts:544-563`）。
3. **副本感知的移動**：一封信可在多個資料夾有副本；移到 trash/spam 帶走所有副本；其他移動預設不動 sent/drafts 副本，可用 `sourceFolderIds` 限定為目前檢視的資料夾；目的地不得出現在來源中（`change-folder-task.ts:20-45,90-92`）。
4. **精確 Undo**：引擎回寫每個副本的來源資料夾與旗標，undo 依旗標送回；引擎沒回應時退回近似 undo；未移動任何副本則不提供 undo（`undo-redo-store.ts:101-138`）。
5. **Gmail 規則**：封存＝移除 Inbox 標籤（不限定來源）；非垃圾郵件＝把 Spam 副本移到 All Mail；從 Folder 拖到 Label＝移到 All Mail + 加標籤；Label 檢視中移除＝移除該標籤與 Inbox（第 2.3、5.3、5.4 節）。
6. **移除語意**：封存檢視→垃圾桶；spam/trash 檢視→無動作；其他→帳號偏好目的地（`backspaceDelete`）（`mailbox-perspective.ts:551-589`）。
7. **自動已讀**：延遲可設定（含手動）、每次開啟只標一次、延遲後再確認仍在該 thread、不進 undo（6.1）。
8. **訊息隱藏與展開規則**（6.2）、回覆草稿排序。
9. **未讀/總數來自引擎維護的計數表**，不在 UI 端掃描計算（`thread-counts-store.ts:31`）。
10. **機密不落地明文**、讀取失敗不得以空集合覆寫（`key-manager.ts:141-161`）；移除 Gmail 帳號時撤銷授權。
11. **崩潰保護**：重複失敗後停止重啟並把帳號標為錯誤，使用者手動重試；改設定即重置計數（`mailsync-bridge.ts:85-137`）。
12. **AttributeString 省略 null** 的序列化約定（若沿用現有引擎）（`attribute-string.ts:13-23`）。
13. 附件安全檔名處理（bidi、保留名稱、結尾點）與 25MB 上限（`file.ts:88-105`、`attachment-store.ts:567,587`）。

### 9.2（b）不應複製的技術債與陷阱

| # | 技術債 | 證據 |
|---|---|---|
| 1 | Toggle 型任務工廠（已讀/星號依「是否全部」反轉），自動已讀也走 toggle | `task-factory.ts:106-117,133-136`；`message-store.ts:230-236` |
| 2 | 認證失敗、憑證錯誤以 stderr/JSON 字串比對判定 | `mailsync-bridge.ts:56-66`；`account.ts:252-254` |
| 3 | 引擎崩潰立即重啟、無指數退避；唯一的 BackoffScheduler 只用於 DB 鎖 | `mailsync-bridge.ts:419`；`database-store.ts:285` |
| 4 | 憑證以 stdin 首兩行傳遞且依賴「先看到 stdout 輸出」的時序；identity token 也一併給引擎 | `mailsync-process.ts:243-250` |
| 5 | Undo Send 借用 send-later metadata + 引擎 `metadata-expiration` delta + 外掛監聽，三方隱性耦合 | 2.5 |
| 6 | JS Matcher 重新模擬 SQL、全訂閱廣播、每 thread 子訂閱、OFFSET 分頁、SQL 字串當 key | 4.4 |
| 7 | 帳號與機密存在 `config.json`（與 UI 設定混雜），`syncState` 由 App 猜測後寫入設定檔 | `account-store.ts:147-177`；`key-manager.ts:209` |
| 8 | 死碼／半成品：`DestroyModelTask`、`ProviderSyncbackRequest` 無使用；`task.origin` 不會被序列化；`getDownloadDataForFile` 固定 null | 1.2、2.2、3.3、7.1 |
| 9 | 實際缺陷：`OutboxStore.draftAccountId`（Drafts 計數恆 0）；`ChangeStarredTask.description` 缺 return；`ContactBook.readonly` 型別錯；聯絡人/群組任務有 `createUndoTask` 卻未設 `canBeUndone` | 7.3、2.4、1.2、2.2 |
| 10 | 過時註解誤導（TaskQueue 宣稱自行持久化與離線暫停） | `task-queue.ts:18-35` |
| 11 | 類別叢集 + 延遲 `require` 解循環相依（perspective、category store） | `mailbox-perspective.ts:24-29`；`account.ts:7-8,232-249` |
| 12 | delta `objectClass` 對 Task 用表名、對其他用類別名的不一致 **[推論]** | `mailsync-bridge.ts:548-550` |
| 13 | 多視窗以 IPC 重播 delta、ActionBridge 以 JSON 轉送 action（Electron 多 renderer 的產物） | `mailsync-bridge.ts:527,565-579`；`app/src/flux/action-bridge.ts:24-117` |
| 14 | 「移動到 Gmail 標籤」會移除 thread 上所有標籤（含 Inbox/Important），語意過激 | `move-picker-popover.tsx:188-199` |
| 15 | `Contact.isMe()`、`Category.isStandardCategory()` 等模型方法直接讀全域 store/config | `contact.ts:562-564`；`category.ts:169-178` |

### 9.3（c）對 .NET 新設計的具體建議

1. **明確意圖取代 toggle**：定義 `SetReadState(threadIds, isRead)`、`SetStarred(threadIds, isStarred)`；UI 的「切換」在 ViewModel 先算出目標值再送出意圖，任務本身不含「反轉」語意。
2. **郵件動作策略集中化**：以 `IMailActionPolicy`（依帳號能力：`UsesLabels`、可用 role）把 Archive / Trash / MarkSpam / NotSpam / MoveTo(folder, sourceScope) / ApplyLabels(add, remove) / RemoveFromView(viewContext) 轉成低階指令；取代 TaskFactory + perspective 子類別內散落的分支，並以表格驅動的單元測試鎖定 2.3、5.3、5.4 的每一列。
3. **型別化、具版本的 IPC 契約**：若沿用 C++ 引擎，為 stdin 指令與 stdout delta 建立 C# record + JSON schema（含 `type`、`modelClass`、控制訊息），在邊界做驗證與未知欄位容錯；把「控制訊息」（ProcessState、搜尋結果、憑證更新）與「資料變更」分成不同訊息種類。若改寫引擎，則改為同程序服務或具名管道/gRPC，並保留相同語意。
4. **結構化錯誤碼**：要求引擎回傳 `{errorCode, service, isAuthFailure, isNetwork, advice}`，取代字串比對；UI 依錯誤碼對應本地化文字（沿用 `LocalizedErrorStrings` 清單作為代碼表 `mailsync-process.ts:29-84`）。
5. **引擎監督者**：每帳號一個 Supervisor，具指數退避 + 抖動、崩潰窗口計數、認證失敗立即停止並要求重新授權；系統喚醒/網路恢復（`SystemEvents.PowerModeChanged`、`NetworkChange`）時重置退避並喚醒。
6. **憑證**：每個機密獨立存於 Windows Credential Manager（或 DPAPI 逐項加密），以帳號 ID 為鍵；帳號設定與 UI 設定分離存放；傳給引擎時用一次性管道或啟動後握手，不與 identity token 混傳。
7. **反應式讀取**：保留「引擎寫 → 發變更事件 → 讀取端失效」；讀取端改用 keyset 分頁（`lastMessageReceivedTimestamp, id`）與明確總數查詢；變更事件帶上受影響的分類/帳號，讓清單只在相關時重查，而不是在 UI 端評估 Matcher；thread 清單一次查詢帶回摘要所需欄位，避免每 thread 子訂閱。虛擬化清單（WinUI/WPF `ItemsRepeater`/虛擬化 `ListView`）以 ID 為選取鍵，結果更新時修剪選取（保留 4.3 的行為）。
8. **Undo 模型**：保留「意圖 + 反向意圖」與 `engineWritesUndoData` 等價機制（引擎回傳實際變更的副本清單）；Undo Send 改為明確的「延遲寄送佇列」實體（本地計時 + 可取消），不要借用 plugin metadata。
9. **Perspective 改為資料描述**：`MailView { Kind, AccountIds, CategoryIds, SearchQuery }` + 純函式產生查詢與移除策略，可序列化、可測試，避免類別叢集與延遲 require。
10. **雲端相依先行決策**：Mailspring ID 相關功能（翻譯、文法、個人資料、分享、追蹤、配額）在取捨矩陣中逐項標註「移除 / 以 AI 自建替代 / 保留」；收發信核心路徑不得依賴雲端。
11. **修正已知缺陷而非移植**：草稿/寄件匣計數、星號 undo 文字、聯絡人類 undo 的一致性。

---

## 附錄：未能確認事項

1. 同步而來的 Thread/Message/Folder/Label/Contact/Event/File ID 的產生公式（引擎端）。
2. Task delta 的 `modelClass` 是否固定為 `Task`（強烈推論，未見引擎原始碼）。
3. 附件是否由引擎在抓內文時自動下載、大小上限與時機（App 端無下載指令）。
4. 引擎在無 Mailspring ID 時是否仍保存 plugin metadata 並送出 `metadata-expiration`（影響 Snooze / Send later / Undo Send / Reminders）。
5. Plugin metadata 與雲端的同步協定、open/link tracking 的伺服器端點。
6. Gmail 的 sent/drafts/important/snoozed 在模型上是 Label 還是 Folder（App 端未寫死）。
7. `Task` 表中已完成任務由誰、何時清除。
8. Microsoft OAuth 的 client id 與 token 更新流程（App 只見 Gmail 常數；refresh_token 經 `ProcessAccountSecretsUpdated` 回寫）。
9. `safeStorage` 在 Windows 上的實際後端（推論為 DPAPI）。
10. `search-remote` 的 IMAP `criteria` 陣列確切格式（僅確認型別為 `unknown[]`）。
