# Legacy 設定的對照

Legacy Mailspring（`7a8ab27`）的設定 schema 鍵、schema 以外實際被讀寫的鍵、不在設定檔中的持久狀態，以及偏好設定介面的功能，在 MailDesk 的逐項決定與對應。規則在 [規格第 14 章](../SPEC.md#14-設定診斷與備份還原)，Legacy 的行為見研究報告 05（`.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-05-shell-settings-onboarding.md`）第 1、2、9 章。

- 決定：`保留`（語意相同）、`改名`（概念相同，名稱或值域不同）、`Phase 11 新增`、`之後的 Phase`、`捨棄`（附理由）。
- 研究報告 1.2 的標題寫 45 個 schema 鍵，表格實際列出 44 個；本表依表格。一列含多個鍵者拆成每鍵一列。
- 研究報告 9.1 列為「必須保留」而 MailDesk 捨棄或改變的項目，理由寫在「說明」欄（例如預設展開詳細標頭、討論串由新到舊、寄出音效、預設的寄送與回覆動作、下載後開啟資料夾）。


## 1. Schema 鍵（44 項）

| Legacy 鍵 | 決定 | MailDesk 的對應 | 設定中心的分類 | 說明 |
|-----------|------|-----------------|----------------|------|
| `core.intl.language` | 改名 | `language.Language` | 一般 | Legacy 是任意語言代碼（`''` 為自動）；MailDesk 只有跟隨系統、台灣繁體中文、英文。兩者都要重新啟動；設定中心「一般」的語言頁有「立即重新啟動」 |
| `core.updates.checkAutomatically` | 之後的 Phase | 無 | 關於 | Phase 12 的安裝與更新（P12-04）；規格 14.10 明列不在本章 |
| `core.workspace.mode` | 改名 | `layout.ReadingPane` | 外觀與版面 | `split`→`Right`、`splitVertical`→`Bottom`、`list`→`Off`；預設由 `list` 改為 `Right`；即時套用，不需要 Apply |
| `core.workspace.systemTray` | Phase 11 新增 | `tray` 區段：系統匣圖示、關閉主視窗的行為（規格 13.13） | 一般 | 規格 13.6：圖示預設顯示；關閉主視窗時縮到系統匣（預設）或結束 |
| `core.workspace.trayIconStyle` | 捨棄 | 無 | — | 規格 13.6 第 6 點：圖示固定兩種狀態（一般、有未讀），不提供藍、紅、不指示的樣式；是否顯示數字由徽章的計數定義控制 |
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
| `core.sync.verboseUntil` | Phase 11 新增 | `diagnostics` 區段的詳細記錄結束時間（規格 14.9） | 資料與維護 | 規格 14.5 第 4 點：開啟後 30 分鐘的偵錯層級記錄，重新啟動後在時限內仍有效 |
| `core.reading.markAsReadDelay` | 保留 | `reading.AutoMarkRead` | 閱讀與中文顯示 | 同樣是立即、0.5 秒（預設）、2 秒、手動；值改以名稱保存 |
| `core.reading.autoloadImages` | 改名 | `remoteContent.AllowedSenders` | 閱讀與中文顯示 | 全域開關改為逐寄件者放行，預設由載入改為阻擋（SPEC 5.8、5.20 S3）；「這封郵件」只在本次執行有效。放行清單在設定中心「閱讀與中文顯示」檢視與移除 |
| `core.reading.detailedHeaders` | 捨棄 | 無 | — | 標頭固定為摘要，按收件者摘要展開詳細標頭（SPEC 5.4 第 3 點） |
| `core.reading.detailedNames` | 捨棄 | 無 | — | 收件者摘要最多列 3 位加人數，詳細標頭列出全部（SPEC 5.4 第 3 點） |
| `core.reading.restrictMaxWidth` | 捨棄 | 無 | — | 卡片固定最大寬度 960 DIP（SPEC 5.12 第 6 點） |
| `core.reading.backspaceDelete` | 改名 | `shortcuts.CustomBindings` | 快捷鍵 | Outlook 範本的 Backspace 是封存；要改為刪除就以自訂綁定 `mail.delete` 達成（設定中心「快捷鍵」）。沒有滑動手勢 |
| `core.reading.swipeDisabled` | 捨棄 | 無 | — | 清單沒有滑動手勢，以快速動作按鈕取代 |
| `core.reading.descendingOrderMessageList` | 捨棄 | 無 | — | 討論串中的郵件固定由舊到新（SPEC 5.3 第 1 點） |
| `core.reading.emailRenderMode` | 捨棄 | 無 | — | 郵件框架依主題自動處理色彩；討論串標頭的「以原色顯示」（`reading.originalColors`）只在本次執行有效（SPEC 5.12 第 2、3 點） |
| `core.composing.html` | 改名 | `compose.Format` | 撰寫與寄送 | 布林改為 `Html`／`Plain`；Legacy 按住 Alt 單次改純文字的操作不提供。在設定中心「撰寫與寄送」 |
| `core.composing.spellcheck` | Phase 11 新增 | `compose.Spellcheck` | 撰寫與寄送 | 持久的開關（預設開），編輯器讀取它 |
| `core.composing.grammarCheck` | 捨棄 | 無 | — | Legacy 走 Mailspring 雲端的 LanguageTool 代理；可以用 AI 改寫或自訂動作取代 |
| `core.composing.spellcheckDefaultLanguage` | 捨棄 | 無 | — | 推論：拼字由編輯器的瀏覽器元件依系統與編輯器的語言提供；需要指定語言時再評估 |
| `core.sending.sounds` | 捨棄 | 無 | — | 只保留新郵件通知的音效（規格 13.8 第 6 點，系統通知的預設音效）；寄出已有倒數與狀態列的回饋，不另加音效 |
| `core.sending.defaultSendType` | 捨棄 | 無 | — | 寄送按鈕的選單有「寄送並封存」（只限回覆與轉寄）；比照 SPEC 7.13 R3 不提供預設動作的設定 |
| `core.sending.defaultReplyType` | 捨棄 | 無 | — | SPEC 7.13 R3 明確捨棄（回覆與全部回覆各有快捷鍵） |
| `core.sending.undoSend` | 改名 | `sending.UndoSeconds` | 撰寫與寄送 | 5／15／30／60／0 秒（以毫秒保存）改為 0／5／10／20／30 秒，預設都是 5 秒（SPEC 8.7、7.13 R15）。在設定中心「撰寫與寄送」 |
| `core.attachments.openFolderAfterDownload` | 捨棄 | 無 | — | 另存時由使用者選擇位置（SPEC 5.14）；Legacy 9.1 列為必須保留，MailDesk 決定不沿用 |
| `core.attachments.displayFilePreview` | 捨棄 | 無 | — | 不提供附件縮圖；改為按需開啟的預覽視窗（規格 13.11），不需要開關 |
| `core.contacts.findInMailDisabled` | 捨棄 | 無（相關：`contact_hidden`） | — | 往來擷取就是各帳號的收件者歷史；以逐位址隱藏取代逐帳號停用（SPEC 10.6 第 1 點） |
| `core.notifications.enabled` | Phase 11 新增 | `notifications` 區段的全域開關；另有逐帳號開關（規格 13.8 第 7 點） | 通知與提醒 | 規格 13.8 |
| `core.notifications.enabledForCalendarAlerts` | 之後的 Phase | 無 | 通知與提醒 | 行事曆屬於 Phase 13 ～ 14 |
| `core.notifications.enabledForRepeatedTrackingEvents` | 捨棄 | 無 | — | 開信與點擊追蹤（Mailspring 付費功能） |
| `core.notifications.sounds` | Phase 11 新增 | `notifications` 區段的音效 | 通知與提醒 | 規格 13.8 第 6 點，預設開 |
| `core.notifications.unsnoozeToTop` | 捨棄 | 無 | — | 設定不沿用；喚回的討論串固定以喚回時間排序（SPEC 10.4 第 2 點），等同 Legacy 的預設 |
| `core.notifications.countBadge` | Phase 11 新增 | `tray` 區段的徽章計數定義 | 一般（系統匣與啟動） | 規格 13.7 第 1 點：「所有帳號收件匣的未讀郵件」（預設）或「不顯示」；Legacy 的 `total` 不提供 |
| `core.notifications.countBadgeAllAccounts` | 捨棄 | 無 | — | 計數固定為所有帳號（規格 13.7 第 1 點）；Legacy「只算目前的檢視」不提供 |

## 2. 不在 schema 但實際被讀寫的鍵（35 項）

| Legacy 鍵 | 決定 | MailDesk 的對應 | 設定中心的分類 | 說明 |
|-----------|------|-----------------|----------------|------|
| `core.theme` | 改名 | `appearance.Theme` | 外觀與版面 | 主題套件名稱改為跟隨系統、淺色、深色；Legacy 新使用者預設 `ui-automatic`，與 MailDesk 的預設「跟隨系統」相同 |
| `core.appearance.lightThemeName` | 捨棄 | 無 | — | 只有一套淺色與一套深色 |
| `core.appearance.darkThemeName` | 捨棄 | 無 | — | 同上 |
| `core.sending.defaultAccountIdForSend` | 改名 | `compose.DefaultIdentity` | 撰寫與寄送 | 帳號改為寄件身分；`selected-mailbox` 改為規則：檢視只屬於一個帳號時用該帳號的身分、只有一個帳號時用它，否則用預設身分，都沒有時寄送前必須選（SPEC 7.4 第 9 點）。在設定中心「撰寫與寄送」 |
| `core.composing.grammarCheckLanguage` | 捨棄 | 無 | — | 隨文法檢查捨棄 |
| `core.composing.grammarCheckDisabledRules` | 捨棄 | 無 | — | 同上 |
| `core.tutorial.seen` | 捨棄 | 無 | — | 沒有教學提示；一次性的詢問各自保存（例如 `displayConversion.FirstChoiceAsked`） |
| `core.workspace.hiddenLocations` | 改名 | `layout.IsFolderPaneExpanded` | 外觀與版面 | 只保留資料夾窗格的展開與收合；閱讀窗格以 `layout.ReadingPane = Off` 關閉 |
| `core.messageListSidebar.panel` | 捨棄 | 無 | — | Legacy 郵件側欄（聯絡人資料面板依賴 Mailspring 雲端）；MailDesk 沒有可切換的側欄面板設定 |
| `core.translation.disabled` | 改名 | `ai.Features.SuppressedTranslationLanguages` | AI | 翻譯改由使用者設定的 AI 供應者執行；「不再提示」的語言清單，在 AI 管理視窗的「功能與預算」（設定中心的 AI 頁以「翻譯」搜尋得到） |
| `core.translation.automatic` | 捨棄 | 無 | — | AI 不自動執行（成本與外傳同意），翻譯一律由使用者觸發 |
| `core.mcp.enabled` | 保留 | `mcpServer.Enabled` | AI | 預設都關閉 |
| `core.mcp.port` | 改名 | `mcpServer.Port` | AI | 預設由 2587 改為 2588 |
| `core.mcp.accessLevel` | 改名 | `aiAccess.Mcp.Level` | AI | 三級（`read-only`、`read-write`、`read-write-send`）改為四級（`readOnly`、`organize`、`draft`、`send`） |
| `core.mcp.token` | 改名 | 機密儲存＋`mcpServer.TokenSecret`（參照） | AI | 權杖本身不在設定檔；備份不含，還原後要重新產生（規格 14.8 第 9 點） |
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
| `mailto.prompted-about-default` | 捨棄 | 無 | — | 不主動詢問；設定中心顯示預設郵件程式的現況，使用者按下才註冊（規格 13.1 第 2 點、13.4） |
| `env` | 捨棄 | 無 | — | Mailspring 伺服器的環境 |
| `askedAboutAppMove` | 捨棄 | 無 | — | 僅 macOS |
| `addedToDock` | 捨棄 | 無 | — | 僅 macOS |
| `unread-notifications.enabled` | 捨棄 | 無 | — | Legacy 死鍵；通知開關見 `core.notifications.enabled` |

## 3. 不在 `config.json` 的持久狀態（15 項）

| Legacy 鍵 | 決定 | MailDesk 的對應 | 設定中心的分類 | 說明 |
|-----------|------|-----------------|----------------|------|
| `localStorage` 的 `window-state-<windowType>` | 改名 | `window`（主視窗）、各類獨立視窗的 `<類型>Window`（`readerWindow`、`composeWindow`、`settingsWindow` 等）、`layout.FolderPaneWidth`／`ListPaneWidth`／`ReadingPaneHeight` | — | 每一類視窗各自記住大小與位置（規格 13.9）。全螢幕狀態不保存 |
| `MailRules-V2` | 改名 | `mail_rule` 資料表 | 規則 | 由 localStorage 改為郵件資料庫，有版本與評估紀錄（SPEC 10.10） |
| `MailRules-Auto-Since` | 捨棄 | 無（由 `rule_evaluation` 的待評估紀錄取代） | — | 不用時間基準，改由同步的步驟判斷「新到達」（SPEC 10.3 第 1 點、10.10） |
| `recipientWarningBlacklist` | 捨棄 | 無 | — | SPEC 7.13 R13 捨棄對收件者永久忽略；警告每次都詢問 |
| `fixStaleWin32LaunchOnSystemStart` | 捨棄 | 無 | — | Legacy 開機捷徑的一次性遷移 |
| `translated-*` | 改名 | `ai_result` 資料表（AI 結果快取） | 資料與維護 | 規格 14.6 第 2 點的「清除 AI 結果快取」；在設定中心「資料與維護」的儲存空間頁與 AI「功能與預算」 |
| `pp-cache-v3-*` | 捨棄 | 無 | — | Mailspring 雲端的聯絡人個人資料快取 |
| `mailspring-view-state:*` | 捨棄 | 無 | — | Views |
| `keymap.json` | 改名 | `shortcuts.CustomBindings` | 快捷鍵 | 獨立檔案改為設定檔的區段；在設定中心「快捷鍵」編輯 |
| `templates/` | 改名 | `template` 資料表 | 撰寫與寄送 | 每檔一個 HTML 改為資料庫（編輯器的文件模型） |
| `packages/`、`dev/packages/` | 捨棄 | 無 | — | 執行期外掛與主題 |
| `edgehill.db` | 改名 | `mail.db`（設定檔目錄） | 資料與維護 | 用量、清除與重建在資料與維護（規格 14.6） |
| `disable-hardware-acceleration` | 捨棄 | 無 | — | 不沿用標記檔；WPF 與 WebView2 各自處理繪製失敗（WebView2 的 GPU 程序當機會自動重啟），不提供停用硬體加速的選項 |
| `software-rendering-cache-cleared` | 捨棄 | 無 | — | 同上 |
| `compile-cache/less`、`less-rtl` | 捨棄 | 無 | — | LESS 主題機制 |

## 4. 偏好設定介面的功能（第 2 章，52 項）

只列出第 2 章中不是單一設定鍵的功能；設定鍵本身見 2.1 ～ 2.3。

| Legacy 功能 | 決定 | MailDesk 的對應 | 設定中心的分類 | 說明 |
|-------------|------|-----------------|----------------|------|
| 主視窗內的偏好設定頁、左欄分頁依 `order` 排序（2.1） | Phase 11 新增 | 設定中心：單一獨立視窗、11 個固定分類加搜尋（規格 14.2） | — | 設定中心本身 |
| `core:show-keybindings` 直接開快捷鍵頁（2.1） | Phase 11 新增 | 設定中心可以指定頁面（規格 14.2 第 1 點）；目前 `app.showShortcuts` 只開唯讀速查 | 快捷鍵 | |
| 設定鈕的右鍵選單：偏好設定（Ctrl+,）、變更主題、新增帳號、管理帳號（2.1） | Phase 11 新增 | 「設定」命令（Ctrl+,）；飛出視窗改為「快速設定」加「所有設定」（規格 14.2 第 1、6 點） | — | 使用者名稱與 Email（Mailspring ID）不沿用 |
| 由 schema 自動產生表單（`ConfigSchemaItem`，2.1） | 捨棄 | 頁面以註冊加入，各功能提供自己的頁面（規格 14.2 第 4 點） | — | |
| 訂閱分頁（2.2） | 捨棄 | 無 | — | Mailspring ID 與付費方案 |
| MCP 分頁（2.2） | 改名 | AI 管理視窗「MCP」分頁 | AI | 連接埠、權杖、外部代理的存取等級、設定範例 |
| 資料夾分頁：預設容器資料夾（2.2） | 捨棄 | 無 | — | 同 `containerFolderDefault` |
| 資料夾分頁：特殊資料夾的角色對應（2.2） | 改名 | 資料夾右鍵「指定用途」（`folder.assignRole`），只有不使用標籤的帳號 | 帳號與寄件身分 | 帳號頁的詳細設定列出資料夾並開啟「指定用途」 |
| 簽名分頁：清單、名稱、編輯（2.2） | 改名 | 管理視窗「簽名」頁（`signature` 資料表） | 撰寫與寄送 | |
| 簽名分頁：範本樣式、資訊欄位、照片（Gravatar、公司標誌、自訂圖）、原始 HTML 編輯（2.2） | 捨棄 | 無 | — | 以富文字編輯器與內嵌圖片取代；Gravatar 與標誌查詢是外部服務；編輯器的文件模型是唯一可編輯的內容（SPEC 7.1 第 2 點），不提供原始 HTML |
| 簽名分頁：預設用於哪些帳號（2.2） | 改名 | `identity.signature_id` | 帳號與寄件身分 | 逐寄件身分指定 |
| 範本分頁：名稱、主旨、內容（2.2） | 改名 | 管理視窗「範本」頁（`template` 資料表） | 撰寫與寄送 | |
| 範本分頁：開啟範本資料夾（2.2） | 捨棄 | 無 | — | 範本在資料庫 |
| 一般：設為預設郵件程式（2.3） | Phase 11 新增 | 規格 13.4 | 一般 | 顯示現況，按下才註冊並開啟系統設定 |
| 一般：開機時啟動（2.3） | Phase 11 新增 | 規格 13.5 | 一般 | 預設關閉；Windows 中被停用時說明 |
| 一般：介面語言與「Relaunch」（2.3） | Phase 11 新增 | `language.Language` 的介面與「立即重新啟動」（規格 14.2 第 5 點） | 一般 | 設定中心的語言頁 |
| 一般：Reset Emails that Ignore Warnings（2.3） | 捨棄 | 無 | — | 沒有忽略清單 |
| 一般：Reset Cache（刪除資料庫後重啟，2.3） | Phase 11 新增 | 清除快取與重建全文索引（規格 14.6 第 2、3 點） | 資料與維護 | 不提供刪除整個資料庫 |
| 一般：Reset Accounts and Settings（2.3） | 捨棄 | 無 | — | 一鍵刪除整個設定檔目錄的風險過高；以移除帳號（14.6 第 4 點）、設定檔損毀時的自動備份（SPEC 2.9 第 6 點）與還原到新設定檔（14.8）取代 |
| 帳號：清單與拖曳排序（2.4） | Phase 11 新增 | `account.sort_order` | 帳號與寄件身分 | 帳號頁的上移、下移（資料夾窗格跟著改變） |
| 帳號：刪除（2.4） | Phase 11 新增 | `IAccountUseCases.RemoveAccountAsync` 經移除帳號的流程 | 帳號與寄件身分 | 帳號頁與帳號節點的右鍵選單（`folder.removeAccount`）；先列出受影響的草稿、待寄等（規格 14.6 第 4 點） |
| 帳號：新增（2.4） | 保留 | `account.add` 精靈 | 帳號與寄件身分 | |
| 帳號：狀態標示（2.4） | 保留 | 資料夾窗格帳號節點的狀態圖示與說明（SPEC 5.19 第 1 點） | — | |
| 帳號：Reconnect、Update Connection Settings、Re-authenticate（2.4） | Phase 11 新增 | `account.reconfigure`、`account.signInAgain`、`account.viewCertificate` | 帳號與寄件身分 | 帳號頁與帳號狀態的動作：重新設定開啟精靈的設定步驟並帶入現有值，重新登入與檢視憑證在帳號頁 |
| 帳號：Error Details（2.4） | Phase 11 新增 | 診斷與需要處理中心（規格 14.4、14.5） | 資料與維護 | |
| 帳號：Try now（2.4） | 保留 | 帳號狀態的「重試」「立即同步」 | — | |
| 帳號：Account Label（2.4） | Phase 11 新增 | `account.display_name` | 帳號與寄件身分 | 帳號頁的名稱（規格 14.2 第 7 點） |
| 帳號：Sender Name（2.4） | 改名 | `identity.display_name` | 帳號與寄件身分 | 逐寄件身分 |
| 帳號：Automatic CC／BCC（2.4） | 捨棄 | 無 | — | SPEC 7.13 R1 |
| 帳號：Aliases（2.4） | 改名 | `identity` 中 `is_account = 0` 的寄件身分 | 帳號與寄件身分 | 另有回覆地址與預設簽名 |
| 帳號：新郵件的預設別名（逐帳號，2.4） | 改名 | `compose.DefaultIdentity`（全域一個） | 撰寫與寄送 | 只屬於一個帳號的檢視用該帳號的帳號身分（SPEC 7.4 第 9 點），不提供逐帳號的預設別名 |
| 帳號：Account Color（2.4） | Phase 11 新增 | `account.identity_color`（1 ～ 8，自動指派） | 帳號與寄件身分 | 規格 14.2 第 7 點 |
| 帳號：Manage Contacts（2.4） | 改名 | 聯絡人工作區（`nav.goToContacts`） | — | 聯絡人不分帳號 |
| 帳號：Add Shared Mailbox（Office 365，2.4） | 之後的 Phase | 無 | — | Microsoft 共用信箱列在候選區（task_plan.md；SPEC 4.20） |
| 帳號：Rebuild Cache（單一帳號，2.4） | Phase 11 新增 | 資料與維護的清除與重建（規格 14.6） | 資料與維護 | 不提供單一帳號的重建 |
| 外觀：版面三張圖與 Apply Layout（2.5） | 改名 | `layout.ReadingPane` | 外觀與版面 | 即時套用 |
| 外觀：Change Theme 主題挑選器（2.5） | 捨棄 | 無 | — | 主題只有三種，以分段控制項直接選 |
| 外觀：Window Controls and Menus（2.5） | 捨棄 | 無 | — | 僅 Linux |
| 外觀：Scaling 滑桿（2.5） | 改名 | `appearance.TextSize`；`view.fontScale.*` | 外觀與版面 | |
| 外觀：Tray icon for new messages（2.5） | 捨棄 | 無 | — | 同 `trayIconStyle` |
| 外觀：Tray icon theme（2.5） | 捨棄 | 無 | — | 僅 Linux |
| 快捷鍵：範本下拉（2.6） | 改名 | `shortcuts.Template` | 快捷鍵 | |
| 快捷鍵：Clear All、Restore Defaults、各組 Clear（2.6） | Phase 11 新增 | `ShortcutService.RestoreDefault`（逐命令）與 `RestoreAllDefaults` | 快捷鍵 | 設定中心「快捷鍵」的恢復預設與全部恢復預設 |
| 快捷鍵：單鍵快捷鍵開關（2.6） | 保留 | `shortcuts.SingleKeyShortcuts` | 快捷鍵 | |
| 快捷鍵：搜尋指令或按鍵、Find by key、衝突計數（2.6） | Phase 11 新增 | 設定中心的快捷鍵頁（P11-08：搜尋、依作用域分類、衝突檢查） | 快捷鍵 | `ShortcutService.FindConflicts` 已有 |
| 快捷鍵：每列錄製新增、移除、標記已自訂（2.6） | Phase 11 新增 | `shortcuts.CustomBindings`（`SetCustomBindings` 已有） | 快捷鍵 | |
| 快捷鍵：Edit custom shortcuts（在檔案總管顯示 `keymap.json`，2.6） | 捨棄 | 無 | — | 自訂綁定由介面編輯 |
| 快捷鍵：base → 平台 → 範本 → 使用者的分層（2.6） | 改名 | 範本（`src/MailDesk.Presentation/Commands/ShortcutTemplates.cs`）→ 自訂綁定兩層 | 快捷鍵 | |
| 規則：依帳號切換、新增、改名、排序、刪除、停用原因與啟用（2.7） | 保留 | 規則管理視窗 | 規則 | |
| 規則：條件與動作（含 Forward to，2.7） | 改名 | SPEC 10.2 的條件與動作 | 規則 | 規則沒有轉寄（SPEC 10.10） |
| 規則：Process entire inbox（2.7） | 改名 | 對任何資料夾重跑，另有模擬執行 | 規則 | |
| 規則：只套用於上次啟動後到達的新信（2.7） | 改名 | 初次同步完成後新到達的郵件（SPEC 10.3 第 1 點） | 規則 | |

## 5. 第 9 章另外提出的項目（7 項）

| Legacy 項目 | 決定 | MailDesk 的對應 | 設定中心的分類 | 說明 |
|-------------|------|-----------------|----------------|------|
| 設定匯出與匯入（不含機密，9.4 第 1 點） | 捨棄 | 無 | — | 規格 14.10：以備份取代 |
| 設定檔的版本、遷移、原子寫入、損毀時保留備份（9.4 第 1 點） | 保留 | `src/MailDesk.Infrastructure/Settings/JsonSettingsStore.cs`（SPEC 2.9 第 6 點） | — | 已實作；啟動時改用預設值的情況列入需要處理中心（規格 14.4 第 2 點） |
| 字型大小選項（9.4 第 10 點） | 保留 | `appearance.TextSize` | 外觀與版面 | |
| 開機啟動做成精靈最後一頁的勾選項（9.4 第 4 點） | 捨棄 | 無 | — | 規格 13.5 第 1 點：精靈與第一次啟動都不開啟，只在設定中心勾選 |
| 「停用硬體加速」的進階選項（9.4 第 11 點） | 捨棄 | 無 | — | WPF 與 WebView2 各自處理繪製失敗，不提供這個選項 |
| 「診斷」區：開啟記錄、詳細記錄 30 分鐘（9.3） | Phase 11 新增 | 診斷頁與詳細記錄（規格 14.5）；「關於」可開啟設定檔目錄（14.2 第 8 點） | 資料與維護 | |
| 第一個帳號依供應者預設版面與快捷鍵（9.1 第 6 點） | 捨棄 | 無 | — | MailDesk 不依供應者改變版面或範本（預設閱讀窗格在右、Outlook 範本）；Legacy 9.1 列為必須保留，MailDesk 決定不沿用 |

## 6. 統計

| 範圍 | 項數 | 保留 | 改名 | Phase 11 新增 | 之後的 Phase | 捨棄 |
|------|------|------|------|---------------|--------------|------|
| 1.2 schema 鍵 | 44 | 1 | 10 | 6 | 4 | 23 |
| 1.3 schema 以外的鍵 | 35 | 1 | 12 | 0 | 5 | 17 |
| 1.4 `config.json` 以外的狀態 | 15 | 0 | 6 | 0 | 0 | 9 |
| **設定鍵合計** | **94** | **2** | **28** | **6** | **9** | **49** |
| 第 2 章的介面功能 | 52 | 5 | 16 | 17 | 1 | 13 |
| 第 9 章另外的項目 | 7 | 2 | 0 | 1 | 0 | 4 |

---

