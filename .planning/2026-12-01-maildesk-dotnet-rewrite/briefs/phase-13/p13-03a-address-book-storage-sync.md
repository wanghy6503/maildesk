# P13-03a 通訊錄的儲存與同步協調（Effort：high）

先讀 `briefs/phase-13/common.md`。

## 目標

把 R1 的「本機聯絡人」改為多通訊錄：建立資料表與移轉、聯絡人的儲存與讀取、通訊錄供應者的抽象與 CardDAV 的供應者、同步協調（排程、退避、依意圖送出、衝突時重新套用）、自動完成的合併，以及與帳號移除、備份、還原後的暫停的接線。下一批的 Google 與 Microsoft 供應者（P13-04）實作你定義的供應者抽象；聯絡人介面（P13-05）只透過你的服務讀寫。

## 規格

第 16 章的 16.1、16.2、16.4 第 4、5 點、16.5（開啟與關閉的服務，介面不在你的範圍）、16.7、16.9、16.10（「這台電腦」與 CardDAV 的群組）、16.11、16.12、16.13、16.15、16.16（資料表與 D45 ～ D50）；10.6（R1 的規則，「這台電腦」仍然適用）；4.6 第 4 點、14.7、14.8 第 5 點。

## 契約（整合後的基準中已有，啟動訊息會寫明檔案）

- P13-02 的欄位模型（`ContactCard` 等、變更的欄位與套用）與 vCard 引擎（逐行模型、讀取、保留式寫回、新卡片、群組卡片）。
- P13-03 的 WebDAV 核心與 CardDAV 用戶端（探索、列出通訊錄、增量同步、multiget、條件寫入、結果分類）與 Radicale 測試伺服器。
- `MailProviderDescriptor.ContactsServer`（iCloud、Fastmail 的 CardDAV 探索起點）。

### P13-02 留給你的事項（它的回報摘要）

- 欄位模型在 `src/MailDesk.Core/Contacts/ContactCard.cs`：衝突時的重新套用是 `server.With(local, before.ChangedFields(local))`（以欄位為單位：本機改過電子郵件時，伺服器新加的位址會被本機的清單取代，這是規格的行為）。
- 引擎在 `src/MailDesk.Infrastructure/Contacts/VCard/`：`VCardDocument.Parse`／`ParseAll`（不擲出例外，失敗帶 `VCardParseError`）、`VCardContacts.Read`／`Apply`／`Create`、`VCardGroups`（兩種形式）。`SupportsWriteBack` 為否的原文（vCard 2.1）`Apply` 會擲出 `NotSupportedException`：這種聯絡人唯讀（規格 16.4 第 1 點、16.11 第 3 點）。
- 寫入前顯示名稱是空的要先以 `ResolveDisplayName` 填入（`FN` 是必要屬性，16.4 第 2 點）。
- 無法解讀的聯絡人的名稱：以較寬鬆的 R1 `VCardReader` 嘗試取得，取不到時用網址的最後一段（16.4 第 4 點）。
- 「這台電腦」的匯入繼續使用 R1 的 `VCardReader` 規則（`ToFields()` 不重現 R1 的匯入規則）。
- **一開始就對 Radicale `PUT` 三種卡片確認伺服器接受**：空白 `FN` 經填入後的卡片、3.0 沒有年份的 `BDAY`（`X-APPLE-OMIT-YEAR`）、`KIND` 形式的群組卡片；結果寫在回報中。
- 引擎沒有副作用，你的寫入服務要加入 `SideEffectRules`。

### P13-03 留給你的事項（它的回報摘要）

- 註冊：`services.AddCardDav()`（含 `AddDav()`）；`DavConnector.DiscoverAsync(DavDiscoveryRequest(kind, url?, domain?) { CollectionProperties }, DavAuthentication, trustedCertificates?, ct)` → `DavDiscovery`（起點、主體、首頁、集合）；`DavConnector.Open(kind, origin, auth, trusted?)` → `DavClient`（用完釋放；`origin` 傳 `discovery.Start`）。
- `DavClient.GetChangesAsync(DavCollectionState, knownETags, ct)` → `DavChanges`（變更的網址與 ETag、消失的網址、新權杖或 ctag、「權杖被拒」與「不支援同步報告」）；`FetchAsync(collection, hrefs, batchSize, ct)` 分批取內容（取得、太大、不存在）；`GetAsync`、`CreateAsync(collection, resourceName, content)`、`UpdateAsync(href, etag, content)`、`DeleteAsync(href, etag)` → `DavResourceResult`（成功、版本衝突、不存在、被拒絕（含 409，條件在 `Condition`）、暫時錯誤（`RetryAfter`，上限 1 小時由你套用）、帳密被拒；`NeedsReadBack`）。失敗以 `DavException`（`Failure`、`Error` 是 `MailError`、`StatusCode`、`RetryAfter`）。
- CardDAV：`CardDavService.DiscoverAsync(...)` → 探索結果加通訊錄清單；`CardDavClient`（`ListAddressBooksAsync`、`GetChangesAsync`、`FetchAsync` 每批 100、`GetAsync`、`CreateAsync`、`UpdateAsync`、`DeleteAsync`、`NewResourceName()`）；`CardDavAddressBook`（網址、名稱、說明、CTag、SyncToken、vCard 版本、唯讀、是否支援同步報告）。
- 驗證：`DavAuthentication.Basic(user, password)`、`DavAuthentication.Bearer(ct => token)`（每個請求重新取標頭，401 後換權杖可重送）。帳號放行的憑證指紋以 `trustedCertificates` 傳入。
- 同步分兩步（先取變更清單、再分批讀內容），讓你一批一個交易寫入；保存時權杖與 ctag 都以結果的值取代（`null` 也一樣），權杖失效後一律列出比對（規格 16.7 第 2 點已依此更新）。
- 測試伺服器：`tests/MailDesk.ProtocolTesting/Dav/RadicaleServer`（`CreateAccount`、`CreateAddressBookAsync`、`CreateCalendarAsync`、`PutAsync`、`DeleteAsync`、`BaseUri`、`CertificateSha256`）；測試類別加 `[Collection(RadicaleCollectionDefinition.Name)]` 共用容器。Radicale 會重新排列存入的屬性，讀回的內容以讀回的為準。
- **新增的規格要求（16.6 第 3 點）**：起點來自 SRV、而且可註冊網域與電子郵件網域不同時，在送出任何帳密之前停下並要求使用者確認那台主機。請在探索中加入這個停下的點（`Dav/` 的最小修改；回報中說明），開啟同步的服務以「需要確認的主機」回報給介面，確認後帶著確認的主機重新探索。

## 獨佔的範圍

- `src/MailDesk.Infrastructure/Storage/Migrations/0023_address_books.sql`（新）與它的結構測試。
- `src/MailDesk.Infrastructure/Contacts/`（既有的 `StorageContactBook` 與服務登錄可以改寫；`VCard/`、`CardDav/` 屬於 P13-02、P13-03，需要改動時在回報中提出）；新的子資料夾 `Contacts/Storage/`、`Contacts/Sync/`。
- `src/MailDesk.Core/Contacts/`：通訊錄、群組、待送出的變更與服務介面的型別；**既有的 `IContactBook` 可以擴充或以新的介面取代**，但要讓既有的呼叫者（`ContactsViewModel`、自動完成的 `IRecipientContactSource`、架構測試的副作用樣本）繼續編譯與通過——介面的大改留給 P13-05，你只做最小的相容修改。
- 帳號設定中通訊錄的區段（型別與儲存，最小、向後相容）；帳號移除（`DeleteAccount`）、備份（14.7 的內容清單）與還原後的暫停的接線，比照既有的資料表。
- 測試：`tests/MailDesk.Core.Tests/Contacts/`、`tests/MailDesk.Infrastructure.Tests/Contacts/`（`VCard/`、`CardDav/` 除外）、`tests/MailDesk.Integration.Tests/Contacts/`（新）。
- 不做介面；不做 Google 與 Microsoft 的供應者（但你的抽象必須讓它們可以實作：欄位以 JSON 原文、修改以欄位而不是整份內容）。

## 要做的事

1. **移轉 `0023`**（16.16）：`address_book`（「這台電腦」識別碼 1，D46）、`contact` 的改變（通訊錄、伺服器識別、ETag、原文與格式、解析狀態、欄位 JSON、顯示名稱與正規化的位址清單；R1 的資料移到識別碼 1，欄位轉成新的 JSON 形式）、`contact_group`、`contact_group_member`、`contact_change`；外鍵與 `ON DELETE CASCADE`。移轉測試以 R1 形式的資料驗證轉換無損。
2. **供應者抽象**：列出通訊錄（含能力描述，16.2 第 3 點）、取得變更（自上次的同步狀態）、讀取單一項目、套用一個意圖（新增、修改：最後確認的原文加上變更前與變更後的欄位、刪除、群組的意圖）並傳回分類的結果（成功與新的原文與版本、版本衝突、不存在、被拒絕、暫時錯誤、憑證被拒）。CardDAV 的供應者以 P13-03 的用戶端與 P13-02 的引擎實作（修改＝在原文上保留式寫回後 `PUT` 帶 `If-Match`）。
3. **儲存與讀取**：清單（所有通訊錄、一本、往來擷取；搜尋 16.14 第 2 點）、詳情、新增、修改、刪除、群組的操作（16.10）、合併重複（16.12 第 1 點）、匯入與匯出（16.12 第 2、3 點與 16.4 第 5 點）、複製到「這台電腦」（16.11 第 1 點）。同步的通訊錄的寫入是「更新本機的顯示＋新增一筆意圖」在同一個交易中（16.9 第 1、2 點，含合併規則）；顯示的欄位＝原文的欄位＋待送出變更的投影（D47）。唯讀的通訊錄拒絕寫入（16.9 第 8 點）。
4. **同步協調**（16.5 第 2 ～ 4 點的服務、16.7、16.9 第 3 ～ 7 點）：每個開啟通訊錄同步的帳號一個依序的迴圈；探索與開啟、關閉時刪除（D49）；時機（30 分鐘、開啟檢視時超過 5 分鐘、立即同步、網路恢復、有待送出的變更）、退避與 `Retry-After`；先送出待送出的變更再取變更（或依你的判斷，在回報中說明順序與理由）；衝突時讀回並重新套用意圖、連續 5 輪衝突與 404、403 的處理；需要處理中心的項目（請找出既有的登記方式）；同步狀態（最近完成的時間、錯誤）供介面顯示。D48。
5. **自動完成**（16.13）：`IRecipientContactSource` 與 `HistoryRecipientSuggestions` 改為合併所有通訊錄；群組的候選與展開（提供給收件者欄位的服務；收件者欄位的介面由 P13-05 接上）。
6. **接線**：帳號移除（同一個交易）、備份只含「這台電腦」與它的群組（盤點文字的資源由你更新）、還原後的暫停（不同步、不送出）、副作用規則（寫入的服務加入 `SideEffectRules`）、服務登錄的 `Add…()`。

## 驗收條件

- 對 Radicale（Integration）：開啟（探索）→ 初次同步兩本通訊錄 → 本機新增、修改、刪除後送出，伺服器的內容正確而且未知屬性保留 → 伺服器端修改後增量同步 → 其他用戶端先修改時衝突並重新套用（使用者變更的欄位以本機為準、其他取伺服器的）→ 伺服器刪除後本機修改的處理 → 群組（兩種形式的讀取、加入與移出成員）→ 關閉同步刪除資料。這是 Phase 驗收「對測試伺服器完成通訊錄雙向同步」的證據。
- Infrastructure.Tests：移轉（R1 資料無損）、D45 ～ D49、意圖的合併規則、投影、唯讀拒絕、合併重複、匯入到同步的通訊錄、匯出原文、自動完成的合併與群組展開、帳號移除、還原後的暫停、需要處理的項目、退避與 `Retry-After`（以假的供應者）。
- 既有的聯絡人、自動完成、備份還原、帳號移除的測試通過（`--filter-namespace "*Contacts*"`、`"*Recipients*"`、`"*Backup*"`、`"*Restore*"`、`"*Accounts*"`）；Presentation 的 `Contacts` 測試仍通過；架構測試（含副作用規則）、`check.ps1 -Check Build,Format`。
