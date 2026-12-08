# P13-04 Google 與 Microsoft 通訊錄、OAuth 的漸進同意（Effort：high）

先讀 `briefs/phase-13/common.md`。

## 目標

讓 Google 與 Microsoft 帳號可以同步通訊錄（Google People API、Microsoft Graph），並讓 OAuth 帳號以漸進同意取得通訊錄與行事曆的授權範圍、依授權範圍分別取得 access token。Google 行事曆（CalDAV，P13-08 已完成以注入的委派取得權杖）在你完成後改用你的權杖來源。

## 規格

第 16.5 第 1 點（OAuth 帳號的開啟）、16.7 第 3、4 點、16.8（全部）、16.10 第 3、4 點、16.2 第 3 點（能力描述，Microsoft 的欄位上限）、4.5（OAuth 的流程，你要在它之上加入額外的範圍）、4.8（錯誤），17.7 第 1 點（Google 行事曆的授權範圍）。

## 契約（整合後的基準中已有，啟動訊息會寫明檔案）

- P13-03a 的通訊錄供應者抽象、同步協調與儲存（你實作兩個供應者並登錄）。
- P13-08 的 Google CalDAV 權杖委派（你提供實作）。
- OAuth：`src/MailDesk.Infrastructure/OAuth/`（`OAuthProviderDescriptor` 有 `scopes` 與 `mailScopes`、`OAuthTokenManager`、`OAuthAuthorizer`）。

## 基準中已有的契約（P13-03a、P13-08 已合併）

- **通訊錄供應者**：`src/MailDesk.Infrastructure/Contacts/Sync/AddressBookProviders.cs`（`IAddressBookProvider`：`Supports`、`Source`、`DiscoverAsync`、`OpenAsync`、`Parse`；一輪的連線 `IAddressBookSession`：`ListAddressBooksAsync`、`GetChangesAsync`、`FetchAsync`、`GetAsync`、`ApplyAsync`；意圖 `CreateContactIntent`、`UpdateContactIntent(Target, Before, After)`（只送 `Before` 與 `After` 不同的欄位）、群組的意圖（成員以 `UID` 表示；Google 的群組以群組上的成員清單表達）；`RemoteOutcome` 分類）。參考實作是同一個資料夾的 `CardDavAddressBookProvider.cs`。登錄方式見 `ContactsServiceCollectionExtensions.cs`：以 `TryAddEnumerable` 加入 `IAddressBookProvider`，列舉的順序就是選擇的順序；你新增 `AddGoogleContacts()`、`AddMicrosoftContacts()`（或一個合併的方法）。
- **已授予的範圍**：`ContactSyncCoordinator.SetGrantedScopesAsync(account, scopes)`。通訊錄的帳號設定存在 `account.contacts_settings` 欄位、行事曆的存在 `account.calendar_sync` 欄位（各自帶版本的 JSON），都不在連線設定的 JSON 中：連線設定在重新授權時整份重寫。你保存已授予的範圍時沿用這個原則（不要放進 `AccountConnectionSettings`）。
- **Google 行事曆的權杖**：`src/MailDesk.Infrastructure/Calendar/Sync/CalendarAccountAccess.cs` 的 `ICalendarAccessTokens`（`GetAsync(account)` 沒有授予範圍時傳回 `null`；`Reject(account, token)` 丟棄快取）。你提供實作並在你的登錄方法中加入容器。
- **權杖被拒時立即刷新一次**（P13-08 的落差）：目前行事曆同步遇到 Bearer 權杖被拒時呼叫 `Reject` 後等 30 秒才重試。改為：被拒時 `Reject`、立即以新的權杖重送同一個請求一次，再被拒才依原本的流程（30 秒、120 秒後需要重新登入）。這個改動允許你修改 `src/MailDesk.Infrastructure/Calendar/Sync/` 中處理驗證失敗的那一段（Main 同時在同一個檔案改「開啟同步時確認主機」，保持你的改動集中在驗證失敗的分支），並在 `tests/MailDesk.Infrastructure.Tests/Calendar/Sync/CalendarAccountAccessTests.cs` 或同一個資料夾新增測試。通訊錄的兩個供應者也遵守同樣的規則。

## 獨佔的範圍

- `src/MailDesk.Infrastructure/Contacts/Google/`、`src/MailDesk.Infrastructure/Contacts/Microsoft/`（新）。
- `src/MailDesk.Infrastructure/OAuth/`：加入授權範圍的種類（郵件、通訊錄、行事曆）、漸進同意（以 `include_granted_scopes`（Google）或對應的參數，在既有授權範圍之上加入新的；登入的位址必須與帳號相同）、依授權範圍的權杖快取與更新；refresh token 被拒或範圍未授予時的分類（4.8 的「未授予範圍」）。不改變郵件的既有行為（既有的 OAuth 測試全數通過）。
- 帳號設定中「已授予的範圍」的保存（P13-03a、P13-08 已加入的區段中，向後相容）。
- 測試：`tests/MailDesk.Infrastructure.Tests/Contacts/Google|Microsoft/`、`tests/MailDesk.Infrastructure.Tests/OAuth/`（新增的類別）；假服務放在 `tests/MailDesk.ProtocolTesting/Contacts/`（新，行程內的 HTTP 伺服器，比照 `ProtocolTesting/Ai` 的假伺服器寫法）。
- 不做介面（開啟同步的按鈕與同意的說明由 P13-05 接上你提供的服務）。

## 要做的事

1. **授權範圍**：Google 通訊錄 `https://www.googleapis.com/auth/contacts`、Google 行事曆 `https://www.googleapis.com/auth/calendar`；Microsoft 通訊錄 `Contacts.ReadWrite`（Graph 的資源）。**以 Google 與 Microsoft 的官方文件查證**範圍的字串、漸進同意的參數、Graph 的權杖如何以同一個 refresh token 取得（不同資源的權杖），在回報中附上你查證的文件網址。
2. **Google People API**：`people/me/connections`（`personFields`、`requestSyncToken`、`syncToken`、分頁）、`createContact`、`updateContact`（`updatePersonFields`、`etag`）、`deleteContact`、`contactGroups`（列出、建立、改名、刪除、`members:modify`）。權杖過期的完整同步；版本不符的錯誤對應「版本衝突」；`429` 與 `Retry-After`。欄位對應 16.3（雙向）；原文是 Person 的 JSON，修改只送變更的欄位。
3. **Microsoft Graph**：`me/contactFolders`（含子資料夾）→ 通訊錄；`contacts/delta`（`deltaLink`、分頁）；建立、`PATCH`（只送變更的欄位，`If-Match`）、刪除；能力描述的欄位上限（電子郵件 3、公司電話 2、住家電話 2、行動電話 1、地址各種類 1、網址 1——以官方文件查證）；沒有群組。
4. **權杖**：通訊錄與行事曆的請求取得對應範圍的 access token；沒有授予時回報「未授予範圍」（介面據此提示開啟同步需要同意）；權杖被拒時丟棄快取並刷新一次（4.8 第 4 點）。
5. **漸進同意的服務**：給介面呼叫的「為這個帳號取得通訊錄（或行事曆）的授權」：開啟系統瀏覽器（既有的流程）、核對位址、保存已授予的範圍；取消或拒絕時不改變任何東西。

## 驗收條件

- 假服務（行程內 HTTP 伺服器）：Google 的初次同步、增量同步、同步權杖過期的完整同步、新增、修改（只送變更的欄位與 `updatePersonFields`）、刪除、版本衝突、群組（建立、改名、加入與移出成員、刪除；系統群組不顯示）；Microsoft 的多個資料夾、`delta` 增量、`deltaLink` 失效、`PATCH` 只送變更的欄位與 `If-Match`、欄位上限、沒有群組。
- OAuth：漸進同意的授權請求帶既有與新的範圍、位址不同時拒絕、依範圍分別快取與刷新、未授予範圍的分類；既有的 OAuth 與帳號測試通過（`--filter-namespace "*OAuth*"`、`"*Accounts*"`）。
- 與 P13-03a 的協調整合：以假服務的 Google 與 Microsoft 帳號完成一次開啟 → 同步 → 修改 → 送出（Infrastructure.Tests）。
- 真實帳號：不連線；在回報中寫出使用者在場時的驗證步驟（開啟同步、同意畫面、同步、修改一位測試聯絡人並在供應者的網頁確認、刪除）。
- 架構測試、`check.ps1 -Check Build,Format`。
