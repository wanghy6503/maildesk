# P13-05 聯絡人管理介面與帳號設定的同步開關（Effort：high）

先讀 `briefs/phase-13/common.md`。

## 目標

把 R1 的聯絡人檢視改為多通訊錄的三欄介面（通訊錄與群組、清單、詳情與編輯），依能力描述限制入口；在帳號設定加入「通訊錄」與「行事曆」的同步開關與狀態；讓收件者欄位可以選擇並展開群組。

## 規格

第 16.2 第 4 點、16.3（欄位與顯示名稱）、16.5（開啟與關閉，含 OAuth 帳號的同意說明）、16.11、16.12、16.13 第 2 點（群組的候選與展開）、16.14（全部）、17.7 第 1 點（行事曆的開關，與通訊錄相同的做法）、2.5 ～ 2.7（焦點、命令、Esc）、10.9 第 4 點。

## 契約（整合後的基準中已有，啟動訊息會寫明檔案）

- P13-03a 的聯絡人服務（清單、詳情、寫入、群組、合併、匯入匯出、同步狀態、開啟與關閉）、群組的候選與展開。
- P13-08 的行事曆開啟與關閉、同步狀態。
- P13-04 的漸進同意服務（若尚未整合，啟動訊息會說明以介面先接上、按下時回報「需要更新的版本」的暫時做法）。

## 基準中已有的契約（P13-03a、P13-08 已合併；Main 補了行事曆的主機確認）

- **聯絡人**（`src/MailDesk.Core/Contacts/AddressBooks.cs`）：`IAddressBookContacts`（列出通訊錄、群組與聯絡人並依通訊錄、群組、搜尋篩選；取得一位聯絡人與往來；聯絡人與群組的新增、修改、刪除；加入與移出群組；找出並合併重複；匯入、匯出；複製到「這台電腦」；唯讀時擲出 `ContactWriteException` 並帶原因）、`IContactGroupDirectory`（`FindGroupsAsync(query, limit)`、`ExpandGroupAsync(group)`，給收件者欄位）。R1 的 `IContactBook` 沒有改，仍只涵蓋「這台電腦」與往來擷取；新的檢視改用 `IAddressBookContacts`。
- **通訊錄同步**（`src/MailDesk.Core/Contacts/ContactSync.cs`）：`IContactSync`：`EnableAsync(account, ContactSyncEnableRequest { Url, ConfirmedHost })` 的結果 `ContactSyncEnableOutcome`（含 `HostConfirmationRequired` 與 `Host`）、`GetDisableImpactAsync`、`DisableAsync`；狀態 `Statuses`、`StatusOf`、`Subscribe`（最近完成、錯誤原因、是否需要處理、下一次重試、待送出的數量、消失的通訊錄 `RemovedAddressBooks` 與 `AcknowledgeRemovedAddressBooks`）；觸發 `SyncNow`、`ContactsViewOpened`、`SystemResumed`；需要處理的變更 `GetProblemsAsync`、`RetryAsync`、`DiscardAsync`、`RecreateOnThisComputerAsync`、`ProblemsChanged`。
- **行事曆同步**（`src/MailDesk.Core/Calendar/CalendarSyncContracts.cs`）：`ICalendarSync.EnableAsync(account, userUrl, confirmedHost)` 的結果 `CalendarEnableOutcome`（含 `HostConfirmationRequired` 與 `CalendarEnableResult.Host`、`NotSupported` 是 Microsoft 帳號）、`GetDisableImpactAsync`、`DisableAsync`、`IsEnabledAsync`、`GetStatuses()` 與 `StatusChanged`、`SyncNow`。
- **主機確認**（兩個區段都要）：結果是「需要確認主機」時，顯示主機名稱與說明（這台主機與電子郵件不屬於同一個網域；確認後才會送出帳密），使用者確認後帶著那個主機再開啟一次；取消時維持關閉。
- **漸進同意**：P13-04 與你同時進行，基準中還沒有它的服務。OAuth 帳號開啟同步時結果會是 `AuthorizationRequired`（行事曆）或對應的失敗（通訊錄）：先顯示「需要授權」的說明與一個按鈕，按鈕接到一個你在 Presentation 定義的小介面（例如「為帳號取得通訊錄或行事曆的授權」），Desktop 先以回報「尚未提供」的實作接上；整合時 Main 換成 P13-04 的服務。在回報中寫出這個介面的簽章。
- **需要處理中心**：比照 `src/MailDesk.Presentation/Attention/` 的既有來源（例如 `AccountAttentionSource`）與 `src/MailDesk.Desktop/Attention/AttentionShell.cs` 的接法，新增 `ContactSyncAttentionSource`（同步狀態的需要處理、需要處理的變更與它們的再試、捨棄、在這台電腦重建，消失的通訊錄）與 `CalendarSyncAttentionSource`（行事曆同步狀態的需要處理；行事曆**寫入**的需要處理由 P13-10 負責，不在你的範圍）。

## 獨佔的範圍

- `src/MailDesk.Presentation/Contacts/`、`src/MailDesk.Desktop/Contacts/`（改寫 R1 的聯絡人檢視）。
- 帳號設定頁中「通訊錄」「行事曆」的區段：請找出帳號設定頁的 ViewModel 與 View（`Presentation/Accounts/Settings`、`Desktop/Accounts` 或設定中心的帳號頁），只加入這兩個區段。
- 收件者欄位的群組候選：`src/MailDesk.DesignSystem/Mail/RecipientInput.cs` 與撰寫的收件者 ViewModel 中最小的改動（群組列的外觀與「整組以一個動作加入、一次復原」）。
- 需要處理中心：`src/MailDesk.Presentation/Attention/` 中你新增的兩個來源與它們的字串，`src/MailDesk.Desktop/Attention/AttentionShell.cs` 中加入它們的一小段（放在最後，P13-10 之後也會在這裡加一段）。
- 資源檔：`ContactsStrings`、帳號設定的字串檔（新增鍵）。
- 測試：`tests/MailDesk.Presentation.Tests/Contacts/`、帳號設定與收件者的對應測試、`tests/MailDesk.WebView.Tests/Accessibility/` 中加入新畫面的稽核、`tests/MailDesk.E2E.Tests/` 中聯絡人的旅程（只建置並單獨執行你新增或改寫的類別，不跑整個專案）。
- 不改 Infrastructure 與 Core（需要時在回報中提出）。

## 要做的事

1. **三欄的聯絡人檢視**（16.14 第 1 ～ 3 點）：通訊錄與群組窗格（「所有聯絡人」、「往來擷取」、每本通訊錄與它的群組，同步狀態與錯誤）、清單（排序、搜尋、通訊錄的區分、多選）、詳情（16.3 的欄位、來源、尚未同步的標示、近期往來沿用 R1）。
2. **編輯表單**：依能力描述的欄位與數量上限；有未儲存的變更時離開先詢問（沿用 R1）；唯讀與無法解讀的說明（16.11）；顯示名稱的推導（16.3 第 2 點）。
3. **命令**（16.14 第 4 點）：都在命令列、右鍵選單與命令面板，可用性依能力描述；刪除、群組刪除、關閉同步、合併都先確認。合併重複：列出可能重複的組、選擇保留哪一位、確認。匯入選擇目的地通訊錄。
4. **帳號設定**：「通訊錄」與「行事曆」區段——開關、OAuth 帳號開啟時的同意說明（「會在瀏覽器中要求存取通訊錄的權限」）、探索失敗的原因、其他 IMAP 帳號找不到服務時輸入 https 網址、同步狀態與「立即同步」、關閉的確認文字（16.5 第 3 點）；Microsoft 行事曆顯示不支援。
5. **收件者欄位的群組**（16.13 第 2 點）。
6. **無障礙**：新畫面加入既有的自動化稽核（比照 Phase 12 的 `Accessibility` 測試）；所有控制項有自動化名稱；純鍵盤可以完成新增、編輯、刪除、群組的操作；F6 的區域循環包含三個窗格。截圖（只擷取受測視窗）放在測試的輸出中供 Main 審查。

## 驗收條件

- Presentation：唯讀的通訊錄沒有編輯入口而且有說明、能力上限限制表單、離開時詢問、合併重複的流程、匯入選擇目的地、命令的可用性、帳號設定的開關（開啟、同意被取消、探索失敗、關閉的確認）、收件者欄位展開群組並可以一次復原。
- WebView 的無障礙稽核涵蓋新畫面、零違規；在地化（英文）沒有截斷（比照 `TruncationTests`）。
- E2E：聯絡人旅程（以假的通訊錄資料：瀏覽、搜尋、新增、編輯、群組、刪除）單獨執行通過；需要前景的鍵盤測試寫成明確執行並列在回報中。
- 既有的 Presentation `Contacts`、`Compose` 收件者、帳號設定的測試通過；架構測試（含在地化守門）、`check.ps1 -Check Build,Format`。
