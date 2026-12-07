# 設定盤點與 Legacy 設定鍵對照（Phase 11 設定中心的設計輸入）

**摘要：** `settings.json` 目前有 19 個區段（Core 5、Infrastructure 4、Presentation 10），其中 `language`、`compose`、`sending` 與 `shortcuts.CustomBindings` 完全沒有介面，`links`、`remoteContent` 只能加入不能移除。Legacy 設定鍵與持久狀態共 94 項（schema 44、schema 以外 35、`config.json` 以外 15）：保留 2、改名 28、Phase 11 新增 6、之後的 Phase 9、捨棄 49；另外對照第 2 章的偏好設定介面功能 52 項（保留 5、改名 16、Phase 11 新增 17、之後的 Phase 1、捨棄 13）與第 9 章另外提出的 7 項（保留 2、Phase 11 新增 1、捨棄 4）。

- 基準：2026-12-07 的工作目錄（HEAD `cd5d469`）。`docs/SPEC.md` 第 13、14 章與 ADR-0020、ADR-0021 在工作目錄中是撰寫中的草稿（尚未提交）；本文件的決定已對齊草稿，與草稿不一致或草稿未涵蓋的地方列在第三部分。
- 路徑一律相對於存放庫根目錄。屬性名稱用 C# 的名稱；設定檔中以 camelCase 保存（`src/MailDesk.Infrastructure/Settings/JsonSettingsStore.cs`）。
- 「捨棄」指不沿用該設定鍵；有些行為以固定方式保留，在說明欄註明。

---

## 第一部分：MailDesk 目前的設定與偏好

### 1.1 設定檔 `settings.json`

- 位置：設定檔目錄的 `settings.json`（預設 `%LOCALAPPDATA%\MailDesk\settings.json`；`src/MailDesk.Infrastructure/Profiles/ProfileLayout.cs`）。
- 格式：`{ "version": N, "sections": { "<區段>": {...} } }`；讀到較舊版本時依序升級並寫回，無法解析或較新的版本改名為 `settings.backup-<時間>.json` 後以預設值啟動（SPEC 2.9 第 6 點）。
- 介面：`src/MailDesk.Core/Settings/ISettingsStore.cs` 只有 `Read<T>(section, default)` 與 `Write<T>(section, value)`，**沒有變更通知**；每個區段由自己的擁有者讀寫。
- 草稿 SPEC 規劃的新區段：`notifications`、`tray`、`windows`（13.13）、`diagnostics`（14.9）。

#### 區段總表

| 區段 | C# 型別與檔案 | 擁有者（讀寫） | 目前的介面 |
|------|---------------|----------------|------------|
| `ai` | `AiSettings`：`src/MailDesk.Core/Ai/AiSettings.cs`（自訂動作的型別在 `src/MailDesk.Core/Ai/AiCustomAction.cs`） | `src/MailDesk.Infrastructure/Ai/Settings/AiSettingsService.cs`（記憶體快照） | AI 管理視窗 |
| `displayConversion` | `DisplayConversionSettings`：`src/MailDesk.Core/Conversion/DisplayConversionSettings.cs` | `src/MailDesk.Infrastructure/Conversion/DisplayConversionService.cs` | 設定飛出視窗的中文顯示區塊；第一次的選擇通知 |
| `quickActions` | `QuickActionPreferences`：`src/MailDesk.Core/Settings/QuickActionPreferences.cs` | `src/MailDesk.Presentation/Operations/QuickActionsViewModel.cs` | 設定飛出視窗 |
| `reading` | `ReadingPreferences`：`src/MailDesk.Core/Settings/ReadingPreferences.cs` | `src/MailDesk.Presentation/Operations/AutoMarkRead.cs`（快取） | 設定飛出視窗 |
| `snooze` | `SnoozePreferences`：`src/MailDesk.Core/Snooze/SnoozeTimes.cs` | `src/MailDesk.Infrastructure/Snooze/SnoozeReplyRecorder.cs`（快取） | 設定飛出視窗 |
| `aiAccess` | `MailboxAccessSettings`：`src/MailDesk.Infrastructure/Ai/Access/MailboxAccessSettings.cs` | `src/MailDesk.Infrastructure/Ai/Access/MailboxAccessPolicy.cs`（每次讀取） | AI 管理視窗、詢問信箱的授權對話框 |
| `aiTriage` | `TriageSettingsSection`：`src/MailDesk.Infrastructure/Ai/Triage/SmartTriageSettingsService.cs` | 同檔的 `SmartTriageSettingsService`（快照＋`Changed`） | AI 管理視窗 |
| `mcpServer` | `McpServerSection`：`src/MailDesk.Infrastructure/Mcp/McpServerSection.cs` | `src/MailDesk.Infrastructure/Mcp/McpServerControl.cs` | AI 管理視窗 |
| `remoteContent` | `RemoteContentSettings`：`src/MailDesk.Infrastructure/Storage/Reading/SettingsRemoteContentAllowList.cs` | 同檔（每次讀取；只有 `Allows`、`Allow`） | 只能從閱讀區的通知加入 |
| `compose` | `ComposePreferences`：`src/MailDesk.Presentation/Compose/ComposePreferences.cs` | `src/MailDesk.Presentation/Compose/ComposeLauncher.cs`、`src/MailDesk.Desktop/Ai/Proposals/AiProposalsShell.cs`、`src/MailDesk.Desktop/Ai/Reading/AiReadingShell.cs` 每次讀取；**沒有寫入者** | 無 |
| `folderPane` | `FolderPanePreferences`：`src/MailDesk.Presentation/Mailbox/FolderPanePreferences.cs` | `src/MailDesk.Presentation/Mailbox/FolderTreeViewModel.cs` | 帳號節點的展開與收合 |
| `links` | `LinkSettings`：`src/MailDesk.Presentation/Reading/Links/TrustedLinkDomains.cs` | 同檔的 `TrustedLinkDomains`（每次讀取；只有 `Contains`、`Add`） | 只能從連結確認加入 |
| `readerWindow` | `WindowPlacement`：`src/MailDesk.Presentation/Shell/WindowPlacement.cs`（區段常數 `PlacementSectionName` 在 `src/MailDesk.Presentation/Reading/StandaloneReaderWindows.cs`） | `StandaloneReaderWindows` | 自動保存 |
| `sending` | `SendingPreferences`：`src/MailDesk.Presentation/Sending/SendingPreferences.cs` | `src/MailDesk.Presentation/Sending/SendCoordinator.cs` 每次讀取；`WriteUndoSeconds` **沒有呼叫者** | 無 |
| `appearance` | `AppearancePreferences`：`src/MailDesk.Presentation/Settings/AppearancePreferences.cs` | `src/MailDesk.Presentation/Shell/AppearanceController.cs`；啟動時 `src/MailDesk.Desktop/Program.cs` 也讀取 | 設定飛出視窗、檢視選項選單、命令 |
| `language` | `LanguagePreferences`：`src/MailDesk.Presentation/Settings/LanguagePreferences.cs` | 只在啟動時讀取（`src/MailDesk.Desktop/Program.cs`）；**沒有寫入者** | 無 |
| `layout` | `LayoutPreferences`：`src/MailDesk.Presentation/Shell/LayoutPreferences.cs` | `src/MailDesk.Presentation/Shell/ShellViewModel.cs` | 設定飛出視窗、檢視選項選單、命令、拖曳分隔線 |
| `shortcuts` | `ShortcutSettings`：`src/MailDesk.Presentation/Commands/ShortcutSettings.cs`（區段常數在 `src/MailDesk.Presentation/Shell/SettingsShortcutStore.cs`） | `src/MailDesk.Presentation/Commands/ShortcutService.cs` | 設定飛出視窗（範本、單鍵）；自訂綁定無介面 |
| `window` | `WindowPlacement`：`src/MailDesk.Presentation/Shell/WindowPlacement.cs` | `src/MailDesk.Desktop/Shell/WindowPlacementStore.cs`（主視窗載入與關閉時） | 自動保存 |

#### 屬性

| 區段 | 屬性 | 型別 | 預設值 | 說明 | 目前在哪裡修改 |
|------|------|------|--------|------|----------------|
| `ai` | `Providers` | `IReadOnlyList<AiProviderSettings>` | 空 | 供應者：`Id`、`Kind`、`Name`、`BaseAddress`、`ApiKey`（機密參照）、`KeyOrigin`、`Consent`（`Origin`、`ApiKey`、`GrantedAt`）、`ConfirmEachSend`（預設 false） | AI 管理視窗「供應者與模型」；同意由外傳同意對話框寫入，在「資料外傳」撤回 |
| `ai` | `Models` | `IReadOnlyList<AiModelProfile>` | 空 | 模型設定檔：`ModelId`、`DisplayName`、`ContextWindow`、`MaxOutputTokens`、`Capabilities`、`TokenLimitField`（預設 `MaxTokens`）、`SupportsEffort`、`RefusalFallback`、輸入與輸出單價、`Version`（從 1） | 「供應者與模型」 |
| `ai` | `DefaultModel` | `AiModelProfileId?` | null | 沒有指定模型的動作使用；null 表示 AI 尚未設定 | 兩處：「供應者與模型」的「設為預設」（新增第一個模型時自動設定）與「功能與預算」的「預設模型」 |
| `ai` | `BulkModel` | `AiModelProfileId?` | null | 智慧整理的「大量與背景」模型 | 「功能與預算」 |
| `ai` | `Actions` | `IReadOnlyList<AiActionSettings>`（`Action`、`Model`、`Effort`） | 空 | 每種動作的模型與推理強度；沒有列出的動作用預設模型與預設強度 | 「功能與預算」 |
| `ai` | `Budget` | `AiBudgetSettings` | 四個上限都是 null | 每日與每月的費用（美元）與 token 上限 | 「功能與預算」 |
| `ai` | `Features.ReadingCard` | bool | true | 閱讀區頂端的精簡卡片（只顯示已快取的摘要） | 「功能與預算」 |
| `ai` | `Features.TranslationPrompt` | bool | true | 郵件語言與介面語言不同時提示翻譯 | 「功能與預算」 |
| `ai` | `Features.SuppressedTranslationLanguages` | 字串清單 | 空 | 「不再提示」翻譯的語言代碼 | 兩處：閱讀區翻譯提示的「不再提示」加入；「功能與預算」移除 |
| `ai` | `CustomActions` | `IReadOnlyList<AiCustomAction>` | 空 | 自訂動作（名稱、指示、範圍、輸出、模型、版本），清單順序就是顯示順序 | 「自訂動作」 |
| `displayConversion` | `Mode` | `ChineseConversionMode`（`Off`、`TaiwanCharacters`、`TaiwanPhrases`） | `Off` | 全域的台灣繁體顯示模式；帳號覆寫在資料庫 | 設定飛出視窗的中文顯示區塊；第一次的選擇通知 |
| `displayConversion` | `FirstChoiceAsked` | bool | false | 第一次的選擇已詢問過 | 只由通知寫入（內部狀態） |
| `displayConversion` | `ProtectedTerms` | 字串清單 | 空 | 保護詞（不轉換） | 設定飛出視窗的中文顯示區塊（新增、搜尋、移除） |
| `displayConversion` | `ProtectedTermsVersion` | int | 0 | 保護詞清單的版本，是衍生內容快取鍵的一部分 | 無（內部狀態） |
| `quickActions` | `Actions` | `IReadOnlyList<QuickAction>`（`Archive`、`Delete`、`MarkJunk`、`ToggleRead`、`ToggleStar`、`RemoveFromView`、`Move`、`Snooze`） | `Archive`、`Delete`、`ToggleRead`、`ToggleStar` | 清單列的快速動作，去重後最多 4 個 | 設定飛出視窗的四個下拉選單（範例資料時隱藏） |
| `reading` | `AutoMarkRead` | `AutoMarkReadDelay`（`HalfSecond`、`Immediate`、`TwoSeconds`、`Manual`） | `HalfSecond` | 自動標為已讀的延遲 | 設定飛出視窗（範例資料時隱藏） |
| `snooze` | `WakeOnReply` | bool | true | 稍後處理期間收到別人的新郵件時提早喚回 | 設定飛出視窗（範例資料時隱藏） |
| `aiAccess` | `Assistant` | `ClientGrantSettings?`（`Level`：`readOnly`、`organize`、`draft`、`send`；`Accounts`：帳號與 `ExcludedFolders`） | null（不開放任何帳號） | 「詢問信箱」助手的信箱存取授權；任何值不合法時視為不開放 | 兩處：AI 管理視窗「助手的信箱存取」；詢問信箱的「設定存取範圍」對話框 |
| `aiAccess` | `Mcp` | 同上 | null | 外部 MCP 用戶端的信箱存取授權 | AI 管理視窗「MCP」的「外部代理的信箱存取」 |
| `aiTriage` | `Accounts` | 清單：`Account`、`Enabled`、`DailyMessageLimit`、`DailyCostLimit` | 空（未列出的帳號為停用、每日 200 封、無費用上限） | 逐帳號的智慧整理開關與每日上限 | AI 管理視窗「智慧整理」 |
| `mcpServer` | `Enabled` | bool | false | MCP 伺服器是否啟動 | AI 管理視窗「MCP」 |
| `mcpServer` | `Port` | int | 2588 | 連接埠；不合法時用預設值 | 「MCP」的連接埠與「套用」 |
| `mcpServer` | `TokenSecret` | string?（機密參照） | null | bearer 權杖的參照 | 「MCP」的「重新產生權杖」（另可顯示、複製） |
| `remoteContent` | `AllowedSenders` | 字串清單（小寫位址） | 空 | 「一律顯示來自這個寄件者的遠端內容」 | 只能從閱讀區的遠端內容通知加入；**沒有檢視或移除** |
| `compose` | `ReplyInNewWindow` | bool | false | 回覆與轉寄開在獨立視窗而不是內嵌 | **無** |
| `compose` | `Format` | `DraftFormat`（`Html`、`Plain`） | `Html` | 新草稿的格式；AI 提案與閱讀助手建立草稿時也讀取 | **無** |
| `compose` | `DefaultIdentity` | long? | null | 跨帳號的檢視且有多個帳號時新信的寄件身分；null 時寄送前必須選擇 | **無** |
| `folderPane` | `CollapsedAccounts` | long 清單 | 空 | 收合的帳號；不存在的帳號在下一次保存時消失 | 按帳號節點 |
| `links` | `TrustedDomains` | 字串清單（punycode、小寫） | 空 | 「這個網域不再詢問」的網域，只比對完全相同的主機 | 只能從連結確認對話框加入；**沒有檢視或移除** |
| `readerWindow` | `Left`、`Top`、`Width`、`Height`、`IsMaximized` | double?、bool | null、false | 獨立閱讀視窗最後的位置與大小 | 關閉視窗時自動保存 |
| `sending` | `UndoSeconds` | int（0、5、10、20、30） | 5 | 送出前倒數；不在可選值時用 5 | **無** |
| `appearance` | `Theme` | `ThemePreference`（`System`、`Light`、`Dark`） | `System` | 主題；`--theme` 參數只影響本次執行 | 設定飛出視窗、檢視選項選單、`view.theme.*` |
| `appearance` | `AccentColor` | `AccentColorSource`（`MailDeskBlue`、`System`） | `MailDeskBlue` | 強調色來源 | 設定飛出視窗 |
| `appearance` | `Density` | `Density`（`Standard`、`Compact`） | `Standard` | 密度 | 設定飛出視窗、檢視選項選單、`view.density.*` |
| `appearance` | `TextSize` | `TextSize`（`Small`、`Standard`、`Large`、`ExtraLarge`、`Largest`） | `Standard` | 介面字級；郵件內文以同一倍率縮放 | 設定飛出視窗、`view.fontScale.increase`／`decrease`／`reset` |
| `language` | `Language` | `InterfaceLanguage`（`System`、`TraditionalChinese`、`English`） | `System` | 介面語言；啟動時決定，**變更在下次啟動生效** | **無** |
| `layout` | `ReadingPane` | `ReadingPanePosition`（`Right`、`Bottom`、`Off`） | `Right` | 閱讀窗格的位置 | 設定飛出視窗、檢視選項選單、`view.readingPane.*` |
| `layout` | `IsFolderPaneExpanded` | bool | true | 資料夾窗格展開；依寬度的自動收合不改寫 | 檢視選項選單、`view.toggleFolderPane` |
| `layout` | `FolderPaneWidth`、`ListPaneWidth`、`ReadingPaneHeight` | double? | null（設計系統的預設尺寸） | 窗格尺寸 | 拖曳分隔線 |
| `shortcuts` | `Template` | `ShortcutTemplate`（`Outlook`、`Gmail`） | `Outlook` | 快捷鍵範本 | 設定飛出視窗 |
| `shortcuts` | `SingleKeyShortcuts` | bool? | null（依範本：Gmail 開、Outlook 關） | 單鍵快捷鍵 | 設定飛出視窗 |
| `shortcuts` | `CustomBindings` | 命令識別碼 → 按鍵文字清單 | 空 | 自訂綁定，取代範本中該命令的全部綁定 | **無**（`ShortcutService.SetCustomBindings`、`RestoreDefault` 已有，沒有介面呼叫） |
| `window` | `Left`、`Top`、`Width`、`Height`、`IsMaximized` | double?、bool | null、false | 主視窗的位置與大小 | 主視窗關閉時自動保存 |

### 1.2 郵件資料庫與其他位置的使用者資料

| 資料 | 位置 | 使用者可以修改的內容 | 目前的介面 |
|------|------|----------------------|------------|
| 帳號 | `account`（`src/MailDesk.Infrastructure/Storage/Migrations/0001_initial.sql` 起） | `display_name`、`identity_color`（1 ～ 8，新帳號自動指派）、`sort_order`、`enabled`、`settings`（連線設定 JSON：收信與寄信的主機、連接埠、安全性、使用者名稱、驗證方式、機密參照、放行憑證的指紋、OAuth 用戶端） | 只有帳號新增精靈（名稱、連線設定、憑證放行）。名稱、顏色、順序、停用、移除、重新設定都**沒有介面**；帳號狀態的「啟用」可以重新啟用（`src/MailDesk.Presentation/Status/AccountCommands.cs`）。`IAccountUseCases.RemoveAccountAsync` 已有但沒有呼叫者 |
| 帳號的中文顯示覆寫 | `account.display_conversion`（`0011_display_conversion.sql`） | null（沿用全域）或三種模式 | 資料夾窗格帳號右鍵的「中文顯示」子選單 |
| 寄件暫停 | `account.sending_paused`（`0005_compose.sql`） | 旗標 | **無**；待寄匣只顯示「寄件已暫停」的說明 |
| 寄件身分 | `identity`（`0005_compose.sql`） | 位址（帳號身分不能改）、顯示名稱、回覆地址、預設簽名、順序 | 管理視窗「寄件身分」：新增別名、儲存、刪除 |
| 簽名 | `signature`、`compose_asset` | 名稱、內容（含內嵌圖片） | 管理視窗「簽名」 |
| 範本 | `template`、`compose_asset` | 名稱、主旨、內容（含範本變數） | 管理視窗「範本」；撰寫檢視的「從草稿建立範本」 |
| 規則 | `mail_rule`（`0012_rules.sql`） | 每帳號一份有序清單 | 規則管理視窗 |
| 資料夾用途 | `folder.role`、`folder.role_source = 'user'`（`0001_initial.sql`） | 不使用標籤的帳號指定寄件備份、草稿、封存、垃圾郵件、垃圾桶 | 資料夾右鍵「指定用途」（`folder.assignRole`，`src/MailDesk.Desktop/Folders/FolderRoleView.xaml`） |
| 已儲存的搜尋 | `saved_search`（`0010_saved_search.sql`） | 名稱、順序、刪除 | `search.save` 建立；資料夾窗格右鍵改名、上移、下移、刪除 |
| 最近的搜尋 | `recent_search` | 自動保留 10 筆 | 無（自動） |
| 本機聯絡人 | `contact`、`contact_hidden`（`0014_contacts.sql`） | 手動聯絡人、隱藏的往來位址 | 聯絡人工作區（導覽軌、`nav.goToContacts`），vCard 匯入匯出 |
| OAuth 用戶端 | `oauth_client`（`0002_sync.sql`） | 每個供應者一個用戶端識別碼、密鑰參照、租用戶 | 帳號新增精靈的「匯入 OAuth 用戶端」步驟 |
| AI 稽核紀錄 | `ai_access_audit`（`0018_ai_access_audit.sql`） | 只能清除 | AI 管理視窗「稽核」 |
| AI 結果快取 | `ai_result`、`ai_result_source`（`0017_ai_tasks.sql`） | 只能清除 | AI 管理視窗「功能與預算」的「清除 AI 快取」 |
| 稍後處理、提醒 | `snooze`、`reminder` | 逐討論串的狀態 | 命令與選擇器（不屬於設定） |

### 1.3 機密（`ISecretStore`，DPAPI）

機密存在設定檔目錄的 `secrets/<識別碼>.bin`（`src/MailDesk.Core/Accounts/ISecretStore.cs`）；設定檔與資料庫只保存參照。本次沒有讀取任何機密的值。

| 機密 | 參照的位置 | 無主機密清理的來源 |
|------|------------|--------------------|
| 帳號的密碼或 OAuth refresh token（收信與寄信各一個參照，可以相同） | `account.settings` | `src/MailDesk.Infrastructure/Accounts/SecretReferenceSources.cs`（`AccountSettingsSecretSource`） |
| OAuth 用戶端密鑰（Google；Microsoft 是公開用戶端，沒有密鑰） | `oauth_client.client_secret`；帳號的連線設定另有一份複製的參照 | 同檔（`OAuthClientSecretSource`） |
| AI 供應者的 API 金鑰 | `ai.Providers[].ApiKey`（同意紀錄 `Consent.ApiKey` 也記同一個參照） | `src/MailDesk.Infrastructure/Ai/Settings/AiSettingsSecretSource.cs` |
| MCP 伺服器的 bearer 權杖 | `mcpServer.TokenSecret` | `src/MailDesk.Infrastructure/Mcp/McpServerSection.cs`（`McpServerSecretSource`） |

### 1.4 設定類的視窗、飛出視窗、對話框與分頁

| 介面 | 檔案 | 包含的設定 | 開啟方式 |
|------|------|------------|----------|
| 設定飛出視窗 | `src/MailDesk.Desktop/Views/SettingsFlyoutView.xaml`（＋`.xaml.cs`），掛在 `src/MailDesk.Desktop/MainWindow.xaml` 的 `SettingsFlyout` | 主題、強調色、密度、字級、閱讀窗格的位置、自動標為已讀、快速動作（四個位置）、收到新回覆時提早喚回、快捷鍵範本、單鍵快捷鍵、閱讀與中文顯示（嵌入下一列）、規則與 AI 的入口按鈕。以範例資料啟動時隱藏自動標已讀、快速動作、提早喚回、規則、AI | 導覽軌的「設定」按鈕（`MailDesk.NavRail.Settings`）；**沒有命令識別碼與快捷鍵** |
| 閱讀與中文顯示區塊 | `src/MailDesk.Desktop/Conversion/ChineseDisplaySettingsView.xaml`；`src/MailDesk.Presentation/Conversion/ChineseDisplaySettingsViewModel.cs` | 全域模式、保護詞（新增、搜尋、清單）、轉換引擎的狀態、重試與診斷訊息 | 嵌在設定飛出視窗 |
| 帳號右鍵選單 | `src/MailDesk.Desktop/Views/FolderPaneView.xaml.cs` | 「中文顯示」子選單（沿用全域與三種模式）；「管理寄件身分、簽名與範本」 | 資料夾窗格的帳號節點右鍵 |
| 寄件身分、簽名與範本管理視窗（920×680） | `src/MailDesk.Desktop/Compose/Management/ComposeManagementWindow.xaml`、`ComposeContentEditorView.xaml`、`ComposeManagementShell.cs`；`src/MailDesk.Presentation/Compose/Management/ComposeManagementViewModel.cs` | 三頁：寄件身分（位址、顯示名稱、回覆地址、預設簽名；新增別名、刪除）、簽名、範本（名稱、主旨、內容） | 帳號右鍵（寄件身分頁）、撰寫檢視的選單（簽名頁；「從草稿建立範本」到範本頁）；**沒有命令識別碼** |
| 規則管理視窗（1080×760） | `src/MailDesk.Desktop/Rules/RulesWindow.xaml`、`RulesShell.cs`；`src/MailDesk.Presentation/Rules/RulesViewModel.cs` | 帳號選擇、規則清單與排序、編輯器、模擬執行、對資料夾重跑 | `rules.manage`：設定飛出視窗「規則」、命令面板、停用通知的「開啟規則」 |
| AI 管理視窗（1080×760） | `src/MailDesk.Desktop/Ai/AiSettingsWindow.xaml`、`src/MailDesk.Desktop/Ai/AiShell.cs`（分頁以 `AddAiSettingsPage` 註冊） | 八個分頁，依序：供應者與模型（`src/MailDesk.Desktop/Ai/AiProvidersPageView.xaml`）、功能與預算（`AiFeaturesPageView.xaml`）、資料外傳（`AiDataSharingPageView.xaml`）、智慧整理（`src/MailDesk.Desktop/Ai/Triage/SmartTriagePageView.xaml`）、助手的信箱存取（`src/MailDesk.Desktop/Ai/Access/AssistantAccessPageView.xaml`＋`MailboxGrantEditor.xaml`）、MCP（`McpSettingsPageView.xaml`）、稽核（`AiAuditPageView.xaml`）、自訂動作（`src/MailDesk.Desktop/Ai/Custom/AiCustomActionsPageView.xaml`） | `ai.settings.open`：設定飛出視窗「AI」、命令面板、AI 不可用時的「設定 AI」 |
| 信箱存取授權對話框 | `src/MailDesk.Desktop/Ai/Access/MailboxGrantWindow.xaml` | 助手的存取等級、帳號與排除的資料夾 | 詢問信箱的「設定存取範圍」（`src/MailDesk.Desktop/Ai/Ask/AskMailboxInterfaceServiceCollectionExtensions.cs`） |
| 帳號新增精靈（主視窗的覆蓋層） | `src/MailDesk.Desktop/Accounts/AccountWizardView.xaml`；`src/MailDesk.Presentation/Accounts/AccountWizardViewModel.cs` | 位址與顯示名稱、匯入 OAuth 用戶端、瀏覽器登入、應用程式專用密碼、手動設定收信與寄信伺服器、檢查結果與憑證放行 | `account.add`：資料夾窗格「新增帳號」、清單的空狀態、命令面板 |
| 帳號狀態的動作 | `src/MailDesk.Presentation/Status/AccountCommands.cs` | `account.enable` 有作用；`account.reconfigure`、`account.signInAgain`、`account.viewCertificate`、`account.showHelp` **只顯示「還不能在這裡完成」** | 帳號節點的狀態圖示 |
| 資料夾用途 | `src/MailDesk.Desktop/Folders/FolderRoleView.xaml`（覆蓋層） | 資料夾的用途 | 資料夾右鍵（`folder.assignRole`） |
| 檢視選項選單 | `src/MailDesk.Desktop/Shell/CommandBarBuilder.cs` | 閱讀窗格的位置、資料夾窗格、密度、主題 | 命令列的「檢視選項」 |
| 快捷鍵速查（唯讀） | `src/MailDesk.Desktop/ShortcutHelp/ShortcutHelpView.xaml` | 無（只列出目前的綁定） | `app.showShortcuts`（Outlook `Ctrl+/`、Gmail `Shift+/`）、「更多」選單 |
| 只能加入的放行入口 | `src/MailDesk.Presentation/Reading/Links/LinkConfirmation.cs`；閱讀區的遠端內容通知 | 「這個網域不再詢問」、「一律顯示來自 <寄件者> 的遠端內容」 | 閱讀區 |
| 翻譯提示 | `src/MailDesk.Presentation/Ai/Reading/AiTranslationPromptViewModel.cs` | 「不再提示」這個語言 | 閱讀區 |
| 中文顯示的第一次選擇 | `src/MailDesk.Presentation/Conversion/ConversionFirstChoicePrompt.cs` | 全域模式、`FirstChoiceAsked` | 第一次遇到需要轉換的內容時的通知 |

---

## 第二部分：Legacy 設定鍵的對照

依據 `.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-05-shell-settings-onboarding.md` 第 1、2、9 章。

- 1.2 的標題寫「共 45 個葉節點」，但表格只有 44 列（一般 17、閱讀 9、撰寫 4、寄送 4、附件與聯絡人 3、通知 7）；本表依表格列出 44 項。草稿 SPEC 14.3 也寫 45，定稿時需要更正其中之一。
- 一列含多個鍵者（例如 `core.mcp.*`、`lightThemeName`／`darkThemeName`）拆成每鍵一列，因為決定不同。

### 2.1 Schema 鍵（44 項）

| Legacy 鍵 | 決定 | MailDesk 的對應 | 設定中心的分類 | 說明 |
|-----------|------|-----------------|----------------|------|
| `core.intl.language` | 改名 | `language.Language` | 一般 | Legacy 是任意語言代碼（`''` 為自動）；MailDesk 只有跟隨系統、台灣繁體中文、英文。兩者都要重新啟動；MailDesk 目前沒有介面，草稿 14.2 第 5 點規劃「立即重新啟動」 |
| `core.updates.checkAutomatically` | 之後的 Phase | 無 | 關於 | Phase 12 的安裝與更新（P12-04）；草稿 14.10 明列不在本章 |
| `core.workspace.mode` | 改名 | `layout.ReadingPane` | 外觀與版面 | `split`→`Right`、`splitVertical`→`Bottom`、`list`→`Off`；預設由 `list` 改為 `Right`；即時套用，不需要 Apply |
| `core.workspace.systemTray` | Phase 11 新增 | `tray` 區段：系統匣圖示、關閉主視窗的行為（草稿 13.13） | 一般 | 草稿 13.6：圖示預設顯示；關閉主視窗時縮到系統匣（預設）或結束 |
| `core.workspace.trayIconStyle` | 捨棄 | 無 | — | 草稿 13.6 第 6 點：圖示固定兩種狀態（一般、有未讀），不提供藍、紅、不指示的樣式；是否顯示數字由徽章的計數定義控制 |
| `core.workspace.traySystemTheme` | 捨棄 | 無 | — | 介面只在 Linux；MailDesk 依工作列的淺色或深色自動選擇圖示 |
| `core.workspace.showImportant` | 之後的 Phase | 無 | — | MailDesk 不顯示 Gmail 的重要郵件；SPEC 5.19 第 3 點列為候選，尚未排入任何 Phase |
| `core.workspace.showUnreadForAllCategories` | 捨棄 | 無 | — | 導覽項目一律顯示未讀數（`src/MailDesk.Presentation/Mailbox/NavigationNodes.cs` 的 `BadgeCount`；稍後處理與提醒顯示總數）。推論：行為等同 Legacy 開啟，不需要設定 |
| `core.workspace.use24HourClock` | 之後的 Phase | 無 | 一般 | 目前時間依介面文化的短時間格式（`src/MailDesk.Presentation/Mailbox/ThreadRowText.cs`）；Phase 12 的 P12-03 處理日期時間格式時決定跟隨 Windows 地區設定或提供選項 |
| `core.workspace.menubarStyle` | 捨棄 | 無 | — | 僅 Linux |
| `core.workspace.interfaceZoom` | 改名 | `appearance.TextSize` | 外觀與版面 | 0.8 ～ 1.4 的連續縮放改為五個字級；郵件內文以同一倍率縮放（SPEC 5.12 第 5 點） |
| `core.disabledPackages` | 捨棄 | 無 | — | 執行期外掛 |
| `core.themes` | 捨棄 | 無 | — | Legacy 已無程式讀取的死鍵 |
| `core.keymapTemplate` | 改名 | `shortcuts.Template` | 快捷鍵 | 只有 Outlook、Gmail（不提供 Apple Mail、Inbox by Gmail）；預設由 Gmail 改為 Outlook |
| `core.keymapSingleKeys` | 改名 | `shortcuts.SingleKeyShortcuts` | 快捷鍵 | 改為三態：null 依範本（Gmail 開、Outlook 關）；Legacy 預設一律開 |
| `core.appearance.useSystemAccent` | 改名 | `appearance.AccentColor` | 外觀與版面 | 布林改為來源列舉（MailDesk 藍、系統）；預設由「使用系統強調色」改為 MailDesk 藍 |
| `core.sync.verboseUntil` | Phase 11 新增 | `diagnostics` 區段的詳細記錄結束時間（草稿 14.9） | 資料與維護 | 草稿 14.5 第 4 點：開啟後 30 分鐘的偵錯層級記錄，重新啟動後在時限內仍有效 |
| `core.reading.markAsReadDelay` | 保留 | `reading.AutoMarkRead` | 閱讀與中文顯示 | 同樣是立即、0.5 秒（預設）、2 秒、手動；值改以名稱保存 |
| `core.reading.autoloadImages` | 改名 | `remoteContent.AllowedSenders` | 閱讀與中文顯示 | 全域開關改為逐寄件者放行，預設由載入改為阻擋（SPEC 5.8、5.20 S3）；「這封郵件」只在本次執行有效。放行清單目前沒有管理介面 |
| `core.reading.detailedHeaders` | 捨棄 | 無 | — | 標頭固定為摘要，按收件者摘要展開詳細標頭（SPEC 5.4 第 3 點） |
| `core.reading.detailedNames` | 捨棄 | 無 | — | 收件者摘要最多列 3 位加人數，詳細標頭列出全部（SPEC 5.4 第 3 點） |
| `core.reading.restrictMaxWidth` | 捨棄 | 無 | — | 卡片固定最大寬度 960 DIP（SPEC 5.12 第 6 點） |
| `core.reading.backspaceDelete` | 改名 | `shortcuts.CustomBindings` | 快捷鍵 | Outlook 範本的 Backspace 是封存；要改為刪除就以自訂綁定 `mail.delete` 達成（目前沒有介面）。沒有滑動手勢 |
| `core.reading.swipeDisabled` | 捨棄 | 無 | — | 清單沒有滑動手勢，以快速動作按鈕取代 |
| `core.reading.descendingOrderMessageList` | 捨棄 | 無 | — | 討論串中的郵件固定由舊到新（SPEC 5.3 第 1 點） |
| `core.reading.emailRenderMode` | 捨棄 | 無 | — | 郵件框架依主題自動處理色彩；討論串標頭的「以原色顯示」（`reading.originalColors`）只在本次執行有效（SPEC 5.12 第 2、3 點） |
| `core.composing.html` | 改名 | `compose.Format` | 撰寫與寄送 | 布林改為 `Html`／`Plain`；Legacy 按住 Alt 單次改純文字的操作不提供。目前沒有介面 |
| `core.composing.spellcheck` | Phase 11 新增 | 無（編輯器已有 `ComposeEditorOptions.Spellcheck`，固定為 true） | 撰寫與寄送 | 只缺持久的設定與介面；草稿 SPEC 第 13、14 章未列入，若不做請改為捨棄（固定開啟） |
| `core.composing.grammarCheck` | 捨棄 | 無 | — | Legacy 走 Mailspring 雲端的 LanguageTool 代理；可以用 AI 改寫或自訂動作取代 |
| `core.composing.spellcheckDefaultLanguage` | 捨棄 | 無 | — | 推論：拼字由編輯器的瀏覽器元件依系統與編輯器的語言提供；需要指定語言時再評估 |
| `core.sending.sounds` | 捨棄 | 無 | — | 草稿 13.8 第 6 點只有新郵件通知的音效（系統通知的預設音效）；若要保留寄出音效需要補進 13.8 |
| `core.sending.defaultSendType` | 捨棄 | 無 | — | 寄送按鈕的選單有「寄送並封存」（只限回覆與轉寄）；比照 SPEC 7.13 R3 不提供預設動作的設定 |
| `core.sending.defaultReplyType` | 捨棄 | 無 | — | SPEC 7.13 R3 明確捨棄（回覆與全部回覆各有快捷鍵） |
| `core.sending.undoSend` | 改名 | `sending.UndoSeconds` | 撰寫與寄送 | 5／15／30／60／0 秒（以毫秒保存）改為 0／5／10／20／30 秒，預設都是 5 秒（SPEC 8.7、7.13 R15）。目前沒有介面 |
| `core.attachments.openFolderAfterDownload` | 捨棄 | 無 | — | 另存時由使用者選擇位置（SPEC 5.14）；Legacy 9.1 列為必須保留，定稿時要明確記錄 |
| `core.attachments.displayFilePreview` | 捨棄 | 無 | — | 不提供附件縮圖；改為按需開啟的預覽視窗（草稿 13.11），不需要開關 |
| `core.contacts.findInMailDisabled` | 捨棄 | 無（相關：`contact_hidden`） | — | 往來擷取就是各帳號的收件者歷史；以逐位址隱藏取代逐帳號停用（SPEC 10.6 第 1 點） |
| `core.notifications.enabled` | Phase 11 新增 | `notifications` 區段的全域開關；另有逐帳號開關（草稿 13.8 第 7 點） | 通知與提醒 | 草稿 13.8 |
| `core.notifications.enabledForCalendarAlerts` | 之後的 Phase | 無 | 通知與提醒 | 行事曆屬於 Phase 13 ～ 14 |
| `core.notifications.enabledForRepeatedTrackingEvents` | 捨棄 | 無 | — | 開信與點擊追蹤（Mailspring 付費功能） |
| `core.notifications.sounds` | Phase 11 新增 | `notifications` 區段的音效 | 通知與提醒 | 草稿 13.8 第 6 點，預設開 |
| `core.notifications.unsnoozeToTop` | 捨棄 | 無 | — | 設定不沿用；喚回的討論串固定以喚回時間排序（SPEC 10.4 第 2 點），等同 Legacy 的預設 |
| `core.notifications.countBadge` | Phase 11 新增 | `tray` 區段的徽章計數定義 | 通知與提醒 | 草稿 13.7 第 1 點：「所有帳號收件匣的未讀郵件」（預設）或「不顯示」；Legacy 的 `total` 不提供 |
| `core.notifications.countBadgeAllAccounts` | 捨棄 | 無 | — | 計數固定為所有帳號（草稿 13.7 第 1 點）；Legacy「只算目前的檢視」不提供 |

### 2.2 不在 schema 但實際被讀寫的鍵（35 項）

| Legacy 鍵 | 決定 | MailDesk 的對應 | 設定中心的分類 | 說明 |
|-----------|------|-----------------|----------------|------|
| `core.theme` | 改名 | `appearance.Theme` | 外觀與版面 | 主題套件名稱改為跟隨系統、淺色、深色；Legacy 新使用者預設 `ui-automatic`，與 MailDesk 的預設「跟隨系統」相同 |
| `core.appearance.lightThemeName` | 捨棄 | 無 | — | 只有一套淺色與一套深色 |
| `core.appearance.darkThemeName` | 捨棄 | 無 | — | 同上 |
| `core.sending.defaultAccountIdForSend` | 改名 | `compose.DefaultIdentity` | 撰寫與寄送 | 帳號改為寄件身分；`selected-mailbox` 改為規則：檢視只屬於一個帳號時用該帳號的身分、只有一個帳號時用它，否則用預設身分，都沒有時寄送前必須選（SPEC 7.4 第 9 點）。目前沒有介面 |
| `core.composing.grammarCheckLanguage` | 捨棄 | 無 | — | 隨文法檢查捨棄 |
| `core.composing.grammarCheckDisabledRules` | 捨棄 | 無 | — | 同上 |
| `core.tutorial.seen` | 捨棄 | 無 | — | 沒有教學提示；一次性的詢問各自保存（例如 `displayConversion.FirstChoiceAsked`） |
| `core.workspace.hiddenLocations` | 改名 | `layout.IsFolderPaneExpanded` | 外觀與版面 | 只保留資料夾窗格的展開與收合；閱讀窗格以 `layout.ReadingPane = Off` 關閉 |
| `core.messageListSidebar.panel` | 捨棄 | 無 | — | Legacy 郵件側欄（聯絡人資料面板依賴 Mailspring 雲端）；MailDesk 沒有可切換的側欄面板設定 |
| `core.translation.disabled` | 改名 | `ai.Features.SuppressedTranslationLanguages` | AI | 翻譯改由使用者設定的 AI 供應者執行；「不再提示」的語言清單 |
| `core.translation.automatic` | 捨棄 | 無 | — | AI 不自動執行（成本與外傳同意），翻譯一律由使用者觸發 |
| `core.mcp.enabled` | 保留 | `mcpServer.Enabled` | AI | 預設都關閉 |
| `core.mcp.port` | 改名 | `mcpServer.Port` | AI | 預設由 2587 改為 2588 |
| `core.mcp.accessLevel` | 改名 | `aiAccess.Mcp.Level` | AI | 三級（`read-only`、`read-write`、`read-write-send`）改為四級（`readOnly`、`organize`、`draft`、`send`） |
| `core.mcp.token` | 改名 | 機密儲存＋`mcpServer.TokenSecret`（參照） | AI | 權杖本身不在設定檔；備份不含，還原後要重新產生（草稿 14.8 第 9 點） |
| `core.mcp.enabledAccounts` | 改名 | `aiAccess.Mcp.Accounts` | AI | 帳號清單加上逐帳號排除的資料夾與標籤 |
| `core.views.*` | 捨棄 | 無 | — | Views 沙箱與本機模型管理；本機模型以供應者設定回送位址的端點 |
| `accounts` | 改名 | `account` 資料表（連線設定在 `account.settings`） | 帳號與寄件身分 | 由設定檔改為郵件資料庫；同樣不含機密 |
| `accountsVersion` | 捨棄 | 無 | — | 單一程序，不需要跨視窗重新載入的版本號 |
| `containerFolderDefault` | 捨棄 | 無 | — | 建立資料夾時直接選擇上層（SPEC 6.14 第 2 點） |
| `credentials` | 改名 | 機密儲存（`secrets/<識別碼>.bin`，DPAPI） | — | 每個機密一個檔案，設定與資料庫只保存參照（SPEC 3.16 第 4 點） |
| `identity` | 捨棄 | 無 | — | Mailspring ID 與付費方案 |
| `signatures` | 改名 | `signature` 資料表（內嵌圖片在 `compose_asset`） | 撰寫與寄送 | 管理視窗「簽名」 |
| `defaultSignatures` | 改名 | `identity.signature_id` | 帳號與寄件身分 | 由逐帳號改為逐寄件身分 |
| `mailspring.disabledCalendars` | 之後的 Phase | 無 | — | 行事曆（Phase 13 ～ 14） |
| `mailspring.calendarView` | 之後的 Phase | 無 | — | 同上；檢視狀態，不屬於設定中心 |
| `mailspring.calendarAgendaOpen` | 之後的 Phase | 無 | — | 同上 |
| `calendar.colors.<calendarId>` | 之後的 Phase | 無 | — | 同上 |
| `calendar.firedAlerts` | 之後的 Phase | 無 | — | 同上；內部狀態 |
| `plugins.<pluginId>.defaultOn` | 捨棄 | 無 | — | 撰寫器外掛的切換鈕（開信、連結追蹤等付費功能） |
| `mailto.prompted-about-default` | 捨棄 | 無 | — | 不主動詢問；設定中心顯示預設郵件程式的現況，使用者按下才註冊（草稿 13.1 第 2 點、13.4） |
| `env` | 捨棄 | 無 | — | Mailspring 伺服器的環境 |
| `askedAboutAppMove` | 捨棄 | 無 | — | 僅 macOS |
| `addedToDock` | 捨棄 | 無 | — | 僅 macOS |
| `unread-notifications.enabled` | 捨棄 | 無 | — | Legacy 死鍵；通知開關見 `core.notifications.enabled` |

### 2.3 不在 `config.json` 的持久狀態（15 項）

| Legacy 鍵 | 決定 | MailDesk 的對應 | 設定中心的分類 | 說明 |
|-----------|------|-----------------|----------------|------|
| `localStorage` 的 `window-state-<windowType>` | 改名 | `window`（主視窗）、`readerWindow`（獨立閱讀視窗）、`layout.FolderPaneWidth`／`ListPaneWidth`／`ReadingPaneHeight` | — | 撰寫視窗目前不保存位置（固定 760×680）；草稿 13.13 規劃 `windows` 區段收納各類視窗（主視窗沿用 `window`）。全螢幕狀態不保存 |
| `MailRules-V2` | 改名 | `mail_rule` 資料表 | 規則 | 由 localStorage 改為郵件資料庫，有版本與評估紀錄（SPEC 10.10） |
| `MailRules-Auto-Since` | 捨棄 | 無（由 `rule_evaluation` 的待評估紀錄取代） | — | 不用時間基準，改由同步的步驟判斷「新到達」（SPEC 10.3 第 1 點、10.10） |
| `recipientWarningBlacklist` | 捨棄 | 無 | — | SPEC 7.13 R13 捨棄對收件者永久忽略；警告每次都詢問 |
| `fixStaleWin32LaunchOnSystemStart` | 捨棄 | 無 | — | Legacy 開機捷徑的一次性遷移 |
| `translated-*` | 改名 | `ai_result` 資料表（AI 結果快取） | 資料與維護 | 草稿 14.6 第 2 點的「清除 AI 結果快取」；目前在 AI「功能與預算」 |
| `pp-cache-v3-*` | 捨棄 | 無 | — | Mailspring 雲端的聯絡人個人資料快取 |
| `mailspring-view-state:*` | 捨棄 | 無 | — | Views |
| `keymap.json` | 改名 | `shortcuts.CustomBindings` | 快捷鍵 | 獨立檔案改為設定檔的區段；目前沒有介面 |
| `templates/` | 改名 | `template` 資料表 | 撰寫與寄送 | 每檔一個 HTML 改為資料庫（編輯器的文件模型） |
| `packages/`、`dev/packages/` | 捨棄 | 無 | — | 執行期外掛與主題 |
| `edgehill.db` | 改名 | `mail.db`（設定檔目錄） | 資料與維護 | 用量、清除與重建在資料與維護（草稿 14.6） |
| `disable-hardware-acceleration` | 捨棄 | 無 | — | 不沿用標記檔；Legacy 9.4 第 11 點建議的「停用硬體加速」進階選項未列入草稿 SPEC，需要時另行決定 |
| `software-rendering-cache-cleared` | 捨棄 | 無 | — | 同上 |
| `compile-cache/less`、`less-rtl` | 捨棄 | 無 | — | LESS 主題機制 |

### 2.4 偏好設定介面的功能（第 2 章，52 項）

只列出第 2 章中不是單一設定鍵的功能；設定鍵本身見 2.1 ～ 2.3。

| Legacy 功能 | 決定 | MailDesk 的對應 | 設定中心的分類 | 說明 |
|-------------|------|-----------------|----------------|------|
| 主視窗內的偏好設定頁、左欄分頁依 `order` 排序（2.1） | Phase 11 新增 | 設定中心：單一獨立視窗、11 個固定分類加搜尋（草稿 14.2） | — | 設定中心本身 |
| `core:show-keybindings` 直接開快捷鍵頁（2.1） | Phase 11 新增 | 設定中心可以指定頁面（草稿 14.2 第 1 點）；目前 `app.showShortcuts` 只開唯讀速查 | 快捷鍵 | |
| 設定鈕的右鍵選單：偏好設定（Ctrl+,）、變更主題、新增帳號、管理帳號（2.1） | Phase 11 新增 | 「設定」命令（Ctrl+,）；飛出視窗改為「快速設定」加「所有設定」（草稿 14.2 第 1、6 點） | — | 使用者名稱與 Email（Mailspring ID）不沿用 |
| 由 schema 自動產生表單（`ConfigSchemaItem`，2.1） | 捨棄 | 頁面以註冊加入，各功能提供自己的頁面（草稿 14.2 第 4 點） | — | |
| 訂閱分頁（2.2） | 捨棄 | 無 | — | Mailspring ID 與付費方案 |
| MCP 分頁（2.2） | 改名 | AI 管理視窗「MCP」分頁 | AI | 連接埠、權杖、外部代理的存取等級、設定範例 |
| 資料夾分頁：預設容器資料夾（2.2） | 捨棄 | 無 | — | 同 `containerFolderDefault` |
| 資料夾分頁：特殊資料夾的角色對應（2.2） | 改名 | 資料夾右鍵「指定用途」（`folder.assignRole`），只有不使用標籤的帳號 | 帳號與寄件身分 | 建議在帳號的詳細設定列出目前的用途並可開啟 |
| 簽名分頁：清單、名稱、編輯（2.2） | 改名 | 管理視窗「簽名」頁（`signature` 資料表） | 撰寫與寄送 | |
| 簽名分頁：範本樣式、資訊欄位、照片（Gravatar、公司標誌、自訂圖）、原始 HTML 編輯（2.2） | 捨棄 | 無 | — | 以富文字編輯器與內嵌圖片取代；Gravatar 與標誌查詢是外部服務；編輯器的文件模型是唯一可編輯的內容（SPEC 7.1 第 2 點），不提供原始 HTML |
| 簽名分頁：預設用於哪些帳號（2.2） | 改名 | `identity.signature_id` | 帳號與寄件身分 | 逐寄件身分指定 |
| 範本分頁：名稱、主旨、內容（2.2） | 改名 | 管理視窗「範本」頁（`template` 資料表） | 撰寫與寄送 | |
| 範本分頁：開啟範本資料夾（2.2） | 捨棄 | 無 | — | 範本在資料庫 |
| 一般：設為預設郵件程式（2.3） | Phase 11 新增 | 草稿 13.4 | 一般 | 顯示現況，按下才註冊並開啟系統設定 |
| 一般：開機時啟動（2.3） | Phase 11 新增 | 草稿 13.5 | 一般 | 預設關閉；Windows 中被停用時說明 |
| 一般：介面語言與「Relaunch」（2.3） | Phase 11 新增 | `language.Language` 的介面與「立即重新啟動」（草稿 14.2 第 5 點） | 一般 | 設定值已存在，缺介面 |
| 一般：Reset Emails that Ignore Warnings（2.3） | 捨棄 | 無 | — | 沒有忽略清單 |
| 一般：Reset Cache（刪除資料庫後重啟，2.3） | Phase 11 新增 | 清除快取與重建全文索引（草稿 14.6 第 2、3 點） | 資料與維護 | 不提供刪除整個資料庫 |
| 一般：Reset Accounts and Settings（2.3） | 捨棄 | 無 | — | 一鍵刪除整個設定檔目錄的風險過高；以移除帳號（14.6 第 4 點）、設定檔損毀時的自動備份（SPEC 2.9 第 6 點）與還原到新設定檔（14.8）取代 |
| 帳號：清單與拖曳排序（2.4） | Phase 11 新增 | `account.sort_order`（目前無介面） | 帳號與寄件身分 | 草稿 14.2 第 7 點沒有列出排序，需要決定 |
| 帳號：刪除（2.4） | Phase 11 新增 | `IAccountUseCases.RemoveAccountAsync`（已有，無介面） | 帳號與寄件身分 | 草稿 14.6 第 4 點：先列出受影響的草稿、待寄等 |
| 帳號：新增（2.4） | 保留 | `account.add` 精靈 | 帳號與寄件身分 | |
| 帳號：狀態標示（2.4） | 保留 | 資料夾窗格帳號節點的狀態圖示與說明（SPEC 5.19 第 1 點） | — | |
| 帳號：Reconnect、Update Connection Settings、Re-authenticate（2.4） | Phase 11 新增 | `account.reconfigure`、`account.signInAgain`、`account.viewCertificate`（目前只顯示「還不能在這裡完成」） | 帳號與寄件身分 | 建議沿用精靈的手動設定、OAuth 與憑證檢視步驟 |
| 帳號：Error Details（2.4） | Phase 11 新增 | 診斷與需要處理中心（草稿 14.4、14.5） | 資料與維護 | |
| 帳號：Try now（2.4） | 保留 | 帳號狀態的「重試」「立即同步」 | — | |
| 帳號：Account Label（2.4） | Phase 11 新增 | `account.display_name`（只在新增時輸入） | 帳號與寄件身分 | 草稿 14.2 第 7 點 |
| 帳號：Sender Name（2.4） | 改名 | `identity.display_name` | 帳號與寄件身分 | 逐寄件身分 |
| 帳號：Automatic CC／BCC（2.4） | 捨棄 | 無 | — | SPEC 7.13 R1 |
| 帳號：Aliases（2.4） | 改名 | `identity` 中 `is_account = 0` 的寄件身分 | 帳號與寄件身分 | 另有回覆地址與預設簽名 |
| 帳號：新郵件的預設別名（逐帳號，2.4） | 改名 | `compose.DefaultIdentity`（全域一個） | 撰寫與寄送 | 只屬於一個帳號的檢視用該帳號的帳號身分（SPEC 7.4 第 9 點），不提供逐帳號的預設別名 |
| 帳號：Account Color（2.4） | Phase 11 新增 | `account.identity_color`（1 ～ 8，自動指派） | 帳號與寄件身分 | 草稿 14.2 第 7 點 |
| 帳號：Manage Contacts（2.4） | 改名 | 聯絡人工作區（`nav.goToContacts`） | — | 聯絡人不分帳號 |
| 帳號：Add Shared Mailbox（Office 365，2.4） | 之後的 Phase | 無 | — | Microsoft 共用信箱列在候選區（task_plan.md；SPEC 4.20） |
| 帳號：Rebuild Cache（單一帳號，2.4） | Phase 11 新增 | 資料與維護的清除與重建（草稿 14.6） | 資料與維護 | 不提供單一帳號的重建 |
| 外觀：版面三張圖與 Apply Layout（2.5） | 改名 | `layout.ReadingPane` | 外觀與版面 | 即時套用 |
| 外觀：Change Theme 主題挑選器（2.5） | 捨棄 | 無 | — | 主題只有三種，以分段控制項直接選 |
| 外觀：Window Controls and Menus（2.5） | 捨棄 | 無 | — | 僅 Linux |
| 外觀：Scaling 滑桿（2.5） | 改名 | `appearance.TextSize`；`view.fontScale.*` | 外觀與版面 | |
| 外觀：Tray icon for new messages（2.5） | 捨棄 | 無 | — | 同 `trayIconStyle` |
| 外觀：Tray icon theme（2.5） | 捨棄 | 無 | — | 僅 Linux |
| 快捷鍵：範本下拉（2.6） | 改名 | `shortcuts.Template` | 快捷鍵 | |
| 快捷鍵：Clear All、Restore Defaults、各組 Clear（2.6） | Phase 11 新增 | `ShortcutService.RestoreDefault`（逐命令，已有）；全部恢復預設的介面待做 | 快捷鍵 | |
| 快捷鍵：單鍵快捷鍵開關（2.6） | 保留 | `shortcuts.SingleKeyShortcuts` | 快捷鍵 | |
| 快捷鍵：搜尋指令或按鍵、Find by key、衝突計數（2.6） | Phase 11 新增 | 設定中心的快捷鍵頁（P11-08：搜尋、依作用域分類、衝突檢查） | 快捷鍵 | `ShortcutService.FindConflicts` 已有 |
| 快捷鍵：每列錄製新增、移除、標記已自訂（2.6） | Phase 11 新增 | `shortcuts.CustomBindings`（`SetCustomBindings` 已有） | 快捷鍵 | |
| 快捷鍵：Edit custom shortcuts（在檔案總管顯示 `keymap.json`，2.6） | 捨棄 | 無 | — | 自訂綁定由介面編輯 |
| 快捷鍵：base → 平台 → 範本 → 使用者的分層（2.6） | 改名 | 範本（`src/MailDesk.Presentation/Commands/ShortcutTemplates.cs`）→ 自訂綁定兩層 | 快捷鍵 | |
| 規則：依帳號切換、新增、改名、排序、刪除、停用原因與啟用（2.7） | 保留 | 規則管理視窗 | 規則 | |
| 規則：條件與動作（含 Forward to，2.7） | 改名 | SPEC 10.2 的條件與動作 | 規則 | 規則沒有轉寄（SPEC 10.10） |
| 規則：Process entire inbox（2.7） | 改名 | 對任何資料夾重跑，另有模擬執行 | 規則 | |
| 規則：只套用於上次啟動後到達的新信（2.7） | 改名 | 初次同步完成後新到達的郵件（SPEC 10.3 第 1 點） | 規則 | |

### 2.5 第 9 章另外提出的項目（7 項）

| Legacy 項目 | 決定 | MailDesk 的對應 | 設定中心的分類 | 說明 |
|-------------|------|-----------------|----------------|------|
| 設定匯出與匯入（不含機密，9.4 第 1 點） | 捨棄 | 無 | — | 草稿 14.10：以備份取代 |
| 設定檔的版本、遷移、原子寫入、損毀時保留備份（9.4 第 1 點） | 保留 | `src/MailDesk.Infrastructure/Settings/JsonSettingsStore.cs`（SPEC 2.9 第 6 點） | — | 已實作；啟動時改用預設值的情況列入需要處理中心（草稿 14.4 第 2 點） |
| 字型大小選項（9.4 第 10 點） | 保留 | `appearance.TextSize` | 外觀與版面 | |
| 開機啟動做成精靈最後一頁的勾選項（9.4 第 4 點） | 捨棄 | 無 | — | 草稿 13.5 第 1 點：精靈與第一次啟動都不開啟，只在設定中心勾選 |
| 「停用硬體加速」的進階選項（9.4 第 11 點） | 捨棄 | 無 | — | 未列入草稿 SPEC；需要時另行決定 |
| 「診斷」區：開啟記錄、詳細記錄 30 分鐘（9.3） | Phase 11 新增 | 診斷頁與詳細記錄（草稿 14.5）；「關於」可開啟設定檔目錄（14.2 第 8 點） | 資料與維護 | |
| 第一個帳號依供應者預設版面與快捷鍵（9.1 第 6 點） | 捨棄 | 無 | — | MailDesk 不依供應者改變版面或範本（預設閱讀窗格在右、Outlook 範本）；Legacy 9.1 列為必須保留，定稿時要明確記錄 |

### 2.6 統計

| 範圍 | 項數 | 保留 | 改名 | Phase 11 新增 | 之後的 Phase | 捨棄 |
|------|------|------|------|---------------|--------------|------|
| 1.2 schema 鍵 | 44 | 1 | 10 | 6 | 4 | 23 |
| 1.3 schema 以外的鍵 | 35 | 1 | 12 | 0 | 5 | 17 |
| 1.4 `config.json` 以外的狀態 | 15 | 0 | 6 | 0 | 0 | 9 |
| **設定鍵合計** | **94** | **2** | **28** | **6** | **9** | **49** |
| 第 2 章的介面功能 | 52 | 5 | 16 | 17 | 1 | 13 |
| 第 9 章另外的項目 | 7 | 2 | 0 | 1 | 0 | 4 |

---

## 第三部分：建議

### 3.1 現有設定放進 11 類

| 分類 | 現有的設定與資料（Phase 11 新增的另列） | 現在的位置 |
|------|----------------------------------------|------------|
| 一般 | `language.Language`；新增：系統匣、關閉主視窗的行為、開機啟動、預設郵件程式 | 語言無介面 |
| 帳號與寄件身分 | 帳號的名稱、顏色、順序、停用、移除、重新設定、重新登入、憑證（`account`）；中文顯示的帳號覆寫（`account.display_conversion`）；智慧整理的逐帳號設定（`aiTriage`）；寄件暫停（`account.sending_paused`）；資料夾用途；寄件身分（開啟管理視窗）；新增：逐帳號的通知開關 | 帳號右鍵、AI 管理視窗、資料夾右鍵、管理視窗；多數無介面 |
| 外觀與版面 | `appearance.Theme`、`AccentColor`、`Density`、`TextSize`；`layout.ReadingPane`、`IsFolderPaneExpanded`；`quickActions.Actions` | 設定飛出視窗、檢視選項選單 |
| 閱讀與中文顯示 | `reading.AutoMarkRead`；`displayConversion.Mode`、`ProtectedTerms`、轉換引擎的狀態；`remoteContent.AllowedSenders` 與 `links.TrustedDomains` 的清單與移除 | 設定飛出視窗；放行清單無介面 |
| 撰寫與寄送 | `compose.ReplyInNewWindow`、`Format`、`DefaultIdentity`；`sending.UndoSeconds`；簽名與範本（開啟管理視窗）；新增：拼字檢查 | 無介面；管理視窗 |
| 通知與提醒 | `snooze.WakeOnReply`；新增：通知全域開關、隱私選項、音效、徽章的計數定義 | 設定飛出視窗 |
| 快捷鍵 | `shortcuts.Template`、`SingleKeyShortcuts`、`CustomBindings` | 設定飛出視窗；自訂綁定無介面 |
| 規則 | 規則管理視窗的入口；建議顯示每帳號的規則數與被停用的規則 | 設定飛出視窗、命令面板 |
| AI | `ai.*`、`aiAccess.*`、`mcpServer.*`、稽核紀錄 | AI 管理視窗 |
| 資料與維護 | 清除 AI 結果快取（現在在 AI「功能與預算」）；新增：用量、清除衍生內容與已下載內容、重建索引、診斷、詳細記錄、備份與還原、還原核對 | — |
| 關於 | 新增：版本、授權、第三方聲明、設定檔目錄 | — |
| 不放進設定中心 | `window`、`readerWindow`、`layout` 的窗格尺寸、`folderPane.CollapsedAccounts`、`displayConversion.FirstChoiceAsked`、`ProtectedTermsVersion`；已儲存的搜尋、聯絡人 | 自動保存或工作區 |

`aiTriage` 與 `account.display_conversion` 同時屬於帳號與功能：建議資料只有一份，在「帳號與寄件身分」的帳號詳細設定與功能頁（AI、閱讀與中文顯示）各放一個入口，兩處都經由同一個擁有者服務讀寫。

### 3.2 現有視窗的去留

| 現有介面 | 建議 | 理由 |
|----------|------|------|
| 設定飛出視窗 | 縮為「快速設定」：主題、密度、字級、閱讀窗格的位置，最下方「所有設定」；其餘卡片移到設定中心 | 最常切換的外觀項目保留一鍵可達（草稿 14.2 第 6 點）；自動標已讀、快速動作、快捷鍵、中文顯示等不常改，而且飛出視窗的高度上限 560 放不下保護詞清單 |
| 閱讀與中文顯示區塊 | 成為設定中心「閱讀與中文顯示」的頁面內容 | 已是獨立的檢視與檢視模型，直接承載；全域與帳號覆寫可以在同一頁看到 |
| 帳號右鍵的中文顯示子選單 | 保留為捷徑，帳號詳細設定也提供 | 情境內調整常用；兩處經同一個服務，變更互相反映 |
| 寄件身分、簽名與範本管理視窗 | 維持獨立視窗，從「帳號與寄件身分」「撰寫與寄送」開啟並指定頁面 | 簽名與範本使用瀏覽器元件的編輯器，需要 920×680 的空間；草稿 14.1 第 2 點也如此決定。程式註解預期設定中心直接承載三頁，定稿後要更新（見 3.3 第 8 點） |
| 規則管理視窗 | 維持獨立視窗；設定中心「規則」頁顯示摘要與開啟按鈕 | 兩欄編輯器、模擬執行、可長時間執行的重跑與關閉確認 |
| AI 管理視窗 | 維持獨立視窗；設定中心「AI」頁顯示狀態摘要（是否已設定、預設模型、今日與本月用量）與各分頁的深連結，不重複放控制項 | 八個分頁、金鑰輸入、模型清單與連線測試、稽核紀錄；分頁已以註冊加入，可以指定開啟哪一頁 |
| 信箱存取授權對話框 | 維持，從詢問信箱開啟 | 情境內的授權；與 AI「助手的信箱存取」共用編輯控制項 |
| 帳號新增精靈 | 維持主視窗的覆蓋層；設定中心的「新增帳號」、重新設定與重新登入都開啟它 | 已有手動設定、OAuth 等待與憑證檢視的步驟；但設定中心是獨立視窗，主視窗隱藏在系統匣時要先顯示主視窗，或把精靈改為可以掛在設定中心上 |
| 帳號狀態的動作 | 深連結到設定中心的帳號詳細設定 | 目前四個命令只顯示「還不能在這裡完成」 |
| 資料夾用途覆蓋層 | 維持在資料夾右鍵；帳號詳細設定列出目前的用途並可開啟 | 對應 Legacy 的資料夾分頁 |
| 檢視選項選單 | 維持 | 快速切換；與設定中心經同一個服務 |
| 快捷鍵速查 | 維持唯讀，加上「自訂快捷鍵」連到設定中心 | |
| 連結確認與遠端內容通知的放行 | 維持加入的入口；設定中心提供清單與移除 | SPEC 5.8 第 4 點承諾「可在設定中移除」 |
| 聯絡人工作區、已儲存的搜尋 | 不進設定中心 | 是使用者資料與工作區，不是偏好 |

### 3.3 發現的問題

1. **沒有介面的設定**：`language.Language`、`compose.ReplyInNewWindow`、`compose.Format`、`compose.DefaultIdentity`、`sending.UndoSeconds`、`shortcuts.CustomBindings` 只能手改 `settings.json`；`links.TrustedDomains` 與 `remoteContent.AllowedSenders` 只能加入，不能檢視或移除。資料庫中帳號的名稱、顏色、順序、停用、移除與寄件暫停沒有介面；`account.reconfigure`、`account.signInAgain`、`account.viewCertificate`、`account.showHelp` 只顯示「還不能在這裡完成」。
2. **設定中心不能直接寫 `ISettingsStore`**：它沒有變更通知，而多數區段由擁有者快取（`AutoMarkRead`、`QuickActionsViewModel`、`SnoozeReplyRecorder`、`SmartTriageSettingsService`、`AiSettingsService`、`DisplayConversionService`、`AppearanceController`、`ShortcutService`），直接寫檔不會生效。沒有擁有者的區段（`compose`、`sending`、`language`）每次讀取，但沒有寫入的 API；`TrustedLinkDomains` 只有 `Contains`、`Add`，`IRemoteContentAllowList` 只有 `Allows`、`Allow`，需要補上列舉與移除。
3. **同一個設定在多處修改**：主題、密度、閱讀窗格的位置（飛出視窗、檢視選項選單、命令）；字級（飛出視窗、`view.fontScale.*`）；`ai.DefaultModel`（「供應者與模型」與「功能與預算」）；`aiAccess.Assistant`（AI 分頁與詢問信箱的對話框，各有自己的編輯中狀態，同時開著時可能互相覆寫）；`ai.Features.SuppressedTranslationLanguages`（閱讀區與「功能與預算」）；中文顯示的全域（飛出視窗）與帳號覆寫（帳號右鍵）分在兩處。草稿 14.2 第 6 點要求兩處的變更立即互相反映，要逐項確認擁有者有變更事件。
4. **區段命名與位置不一致**：區段常數分散在 Core（5）、Infrastructure（4）、Presentation（10）；型別名稱混用 `*Preferences`、`*Settings`、`*Section`；`readerWindow` 的常數叫 `PlacementSectionName`，其餘都叫 `SectionName`；`SnoozePreferences` 定義在 `SnoozeTimes.cs`；`links` 的型別是 `LinkSettings`、常數在 `TrustedLinkDomains`，而同屬閱讀放行清單的 `remoteContent` 在 Infrastructure；`aiAccess`、`aiTriage` 有 `ai` 前綴而 `mcpServer` 沒有。
5. **視窗位置的區段會重複**：現有 `window` 與 `readerWindow`，草稿 13.13 再規劃 `windows`（主視窗沿用 `window`）。若 `windows` 收編獨立閱讀視窗，需要設定檔的版本升級步驟把 `readerWindow` 搬過去，否則兩個區段並存。
6. **逐帳號設定的存放位置不一致**：草稿 13.13 寫「帳號設定｜逐帳號的通知開關」（SPEC 3.16 的「帳號設定」是資料庫中的 `account.settings` 連線 JSON），草稿 14.6 第 4 點卻把通知列為「以帳號識別碼保存在設定檔中的設定」。現況也已分散：`aiTriage`、`aiAccess`、`folderPane` 在設定檔，`display_conversion`、`sending_paused` 在資料庫；14.6 第 5 點的啟動清理只涵蓋設定檔。另外 `compose.DefaultIdentity` 指向寄件身分，刪除身分時不會清除。
7. **需要重新啟動的設定沒有說明**：`language` 只在啟動時讀取（`src/MailDesk.Desktop/Program.cs`），目前連介面都沒有；草稿 14.2 第 5 點已規劃。其餘設定都即時生效。另外以 `--theme` 啟動時主題偏好不生效，設定中心應說明「本次以參數指定」。
8. **程式註解與草稿 SPEC 不一致**：`src/MailDesk.Desktop/Compose/Management/ComposeManagementWindow.xaml`、`src/MailDesk.Desktop/Views/FolderPaneView.xaml.cs`、`src/MailDesk.Presentation/Compose/Management/ComposeManagementViewModel.cs`、`IComposeManagementLauncher.cs` 寫「設定中心之前」並預期設定中心直接承載三頁；草稿 14.1 第 2 點決定維持獨立視窗。飛出視窗 AI 卡片的說明（`src/MailDesk.Presentation/Ai/AiStrings.resx` 的 `Settings.Description`）只寫三個分頁，實際有八個。
9. **整段覆寫的寫法**：`SnoozeReplyRecorder` 以 `SnoozePreferences.Default with { WakeOnReply = value }` 寫入，區段日後加欄位時其他欄位會被重設為預設值（目前只有一個欄位，屬潛在問題）。
10. **機密參照在還原後懸空**：`ai.Providers[].ApiKey`、`Consent.ApiKey`、`mcpServer.TokenSecret`、`account.settings`、`oauth_client.client_secret` 都是參照；備份不含機密（草稿 14.7），還原後要讓供應者顯示「需要重新輸入金鑰」、同意失效、MCP 保持關閉，而啟動時的無主機密清理不能誤判。
11. **範例資料模式**：飛出視窗在 `--sample-data` 時隱藏自動標已讀、快速動作、提早喚回、規則與 AI；設定中心的搜尋要決定是隱藏這些項目，還是顯示「範例資料中不可用」。
12. **Legacy 9.1 列為必須保留、但已被捨棄的項目需要明確記錄**：`detailedHeaders`、`detailedNames`、`restrictMaxWidth`、`descendingOrderMessageList`、`emailRenderMode`、`defaultSendType`、`defaultReplyType`、`openFolderAfterDownload`、`displayFilePreview`、`sending.sounds`、`countBadge` 的 `total` 與 `countBadgeAllAccounts`、`trayIconStyle`、自動副本、忽略收件者警告清單、第一個帳號依供應者預設版面與快捷鍵。P11-01 的 AC 要求「Legacy 系統整合報告列為必須保留的行為逐項有對應」，這些要在對照表中寫明捨棄的理由。
13. **項數不一致**：Legacy 報告 1.2 的標題與草稿 SPEC 14.3 都寫 45 個 schema 鍵，表格實際 44 列。
14. **預設值與 Legacy 不同**（沒有從 Legacy 匯入設定，草稿 14.10，所以只影響習慣）：快捷鍵範本 Gmail→Outlook、單鍵快捷鍵一律開→依範本、系統強調色開→MailDesk 藍、版面 `list`→閱讀窗格在右、遠端圖片載入→阻擋、MCP 連接埠 2587→2588。
