# Legacy 盤點 05：主程序、設定、帳號建立、佈景主題、視窗與作業系統整合

- 基準：Legacy Mailspring master `7a8ab27`（app 2.0.0）
- 範圍：`app/src/browser/*`（不含 `view-*`、`local-ai-*`、`local-model*`）、`app/src/config*`、`app/dot-mailspring/`、內建套件 `preferences`、`onboarding`、`theme-picker`、`ui-*`、`custom-fonts`、`custom-sounds`、`system-tray`、`unread-notifications`、`notifications`（僅系統整合部分）、`app/src/intl.ts`、`app/lang/`、外掛系統、`app/build/`
- 路徑一律相對於 Legacy 根目錄 `E:/public/project/mailspring/mailspring`；格式為 `路徑:行號`
- 標記慣例：未加註者為「程式碼已確認」；「推論」表示由程式碼推得但未實際執行驗證；「未確認」表示無法從程式碼確定
- 本報告不含任何 OAuth client secret / API key 實值，只說明其存在與位置

---

## 0. 全局速覽

| 面向 | Legacy 現況（一句話） |
|---|---|
| 設定儲存 | 單一 `config.json`（根鍵 `"*"`），主程序持有、以 IPC 廣播給所有視窗；schema 只涵蓋 45 個鍵，另有 30+ 個鍵散落各套件，部分狀態還藏在 Chromium `localStorage` |
| 偏好設定 UI | 主視窗內的 root sheet（非獨立視窗），左側清單 10 個分頁；大部分欄位由 schema 自動產生表單 |
| 帳號建立 | 獨立的無邊框 900×600 onboarding 視窗；Gmail / Office 365 / Outlook.com 走系統瀏覽器 + loopback（127.0.0.1/localhost:12141）+ PKCE + state；其餘走密碼／App Password，連線測試交給 `mailsync --mode test` |
| 視窗模型 | 主視窗（永不關閉、隱藏到系統匣）+ onboarding + 撰寫彈出 + 討論串彈出；以「hot window」預熱加速彈出 |
| Windows 整合 | 系統匣（GUID 固定）、工作列 overlay 徽章、Jump List、Toast（protocol activation）、Focus Assist 勿擾、Squirrel 安裝／更新、mailto 註冊、開機啟動、GPU 崩潰自動降級 |
| 主題 | LESS 變數主題 7 個（含「自動」），即時切換；系統強調色；介面縮放 0.8–1.4 |
| 語系 | 118 個語言檔，19 個「已驗證」語言（含 `zh-TW`，完整度 98.3%）；支援 RTL |
| 外掛 | 執行期載入 `internal_packages` + 使用者 `packages/`；ComponentRegistry / ExtensionRegistry 等擴充點 |

---

## 1. 設定全集

**結論：新版設定中心應以下列 45 個 schema 鍵 + 約 30 個非 schema 鍵為基準，並把散落在 `localStorage`、標記檔、套件私有鍵中的狀態一併收編到單一具型別的設定模型。**

### 1.1 儲存機制（程式碼已確認）

| 項目 | 行為 | 出處 |
|---|---|---|
| 設定目錄 | Windows：`%APPDATA%\Mailspring`（`app.getPath('appData')` + `Mailspring`；dev 為 `Mailspring-dev`）；可用 `--config-dir-path` 覆寫；同時設為 Electron `userData` | `app/src/browser/main.js:45-69` |
| 初次建立 | 目錄不存在時複製 `app/dot-mailspring/` 範本（`config.json`、空的 `keymap.json`、空 `packages/`）；目錄權限改為 700 | `app/src/browser/config-persistence-manager.ts:31-57` |
| 預設內容 | `env: "production"`、`core.themes: ["ui-light"]`、`core.disabledPackages`（9 個選用套件） | `app/dot-mailspring/config.json:1-21` |
| 檔案格式 | JSON，根為 `{"*": {...}}` | `app/src/browser/config-persistence-manager.ts:88-92,135` |
| 寫入 | 每次 set 立即 `atomicWriteFileSync`；失敗重試 3 次後跳出「Okay / Try Again」對話框 | `config-persistence-manager.ts:131-157` |
| 讀取失敗 | 對話框「Quit / Try Again / Reset Configuration」；Reset 會刪檔並重寫範本 | `config-persistence-manager.ts:59-119` |
| 跨視窗同步 | 主程序 `ConfigPersistenceManager` 為唯一真相；每次變更送 `on-config-reloaded` 給所有視窗（排除來源視窗） | `config-persistence-manager.ts:172-189`；`app/src/config.ts:341-351` |
| 型別強制 | JSON-schema 子集：`integer/number/boolean/string/object/array/null` coercion、`minimum/maximum`、`enum`；無法 coercion 時拒絕寫入並回報錯誤 | `app/src/config.ts:760-928` |
| 取值 | 使用者值與 schema 預設值深度合併（`_.defaults`） | `app/src/config.ts:610-624` |
| 遷移 | `ConfigMigrator.migrate()` 為空實作 | `app/src/browser/config-migrator.ts:1-11` |
| 套件 schema | 套件 `main` 匯出 `config` 物件時以套件名為前綴註冊 schema | `app/src/package.ts:69-72` |
| 語系預讀 | 因 schema 本身含翻譯字串，語系初始化時直接讀 `config.json` 取 `core.intl.language` | `app/src/intl.ts:184-217` |

### 1.2 Schema 鍵全表（`app/src/config-schema.ts`，共 45 個葉節點）

表中「UI」欄：G=偏好設定>一般、A=外觀、S=快捷鍵、—=無 UI。

#### 一般／工作區

| 鍵 | 型別 | 預設 | 說明（原 title） | UI | 行號 |
|---|---|---|---|---|---|
| `core.intl.language` | string | `''`（自動） | Interface Language；變更需重新啟動 | G（語言區塊） | 10-14 |
| `core.updates.checkAutomatically` | boolean | `true` | Automatically check for updates（Snap 版隱藏） | G | 30-34 |
| `core.workspace.mode` | enum `split`/`list`/`splitVertical` | `list` | 版面配置（單欄／左右雙欄／上下雙欄） | A、檢視選單 | 50-54 |
| `core.workspace.systemTray` | boolean | `true` | Show icon in menu bar / system tray | G | 55-65 |
| `core.workspace.trayIconStyle` | enum `blue`/`red`/`none` | `blue` | 系統匣未讀圖示樣式 | A | 66-70 |
| `core.workspace.traySystemTheme` | enum `automatic`/`light`/`dark` | `automatic` | 系統匣圖示深淺（UI 僅 Linux） | A（Linux） | 71-75 |
| `core.workspace.showImportant` | boolean | `true` | Gmail 重要標記（僅 Gmail） | G | 76-80 |
| `core.workspace.showUnreadForAllCategories` | boolean | `false` | 所有資料夾／標籤顯示未讀數 | G | 81-85 |
| `core.workspace.use24HourClock` | boolean | `false` | 24 小時制 | G | 86-90 |
| `core.workspace.menubarStyle` | enum `default`/`autohide`/`hamburger` | `hamburger` | 視窗框與選單樣式（UI 僅 Linux；需重啟） | A（Linux） | 91-95 |
| `core.workspace.interfaceZoom` | number | `1` | 介面縮放；`advanced:true` 使一般頁不顯示，改由外觀頁滑桿 0.8–1.4 / 0.05 | A | 96-101 |
| `core.disabledPackages` | string[] | `[]`（範本另給 9 個） | 停用的選用套件 | — | 104-110 |
| `core.themes` | string[] | `['ui-light']` | **已無程式讀取**（實際用 `core.theme`，見 1.3） | — | 111-117 |
| `core.keymapTemplate` | string | `Gmail` | 快捷鍵範本（Apple Mail / Gmail / Inbox by Gmail / Outlook） | S | 118-121 |
| `core.keymapSingleKeys` | boolean | `true` | 允許單鍵快捷鍵（如 E 封存） | S | 122-125 |
| `core.appearance.useSystemAccent` | boolean | `true` | 使用系統強調色 | A | 40-44 |
| `core.sync.verboseUntil` | number（時間戳） | `0` | 詳細 IMAP/SMTP 記錄到期時間；由選單切換、設 30 分鐘 | —（開發者選單） | 20-24；`app/src/flux/mailsync-bridge.ts:179-190` |

#### 閱讀

| 鍵 | 型別 | 預設 | 說明 | UI | 行號 |
|---|---|---|---|---|---|
| `core.reading.markAsReadDelay` | integer enum `0`/`500`/`2000`/`-1` | `500` | 標為已讀時機：立即／0.5 秒／2 秒／手動 | G | 144-155 |
| `core.reading.autoloadImages` | boolean | `true` | 自動載入郵件圖片 | G | 156-160 |
| `core.reading.detailedHeaders` | boolean | `false` | 預設顯示完整標頭 | G | 161-165 |
| `core.reading.detailedNames` | boolean | `false` | 顯示所有收件者全名 | G | 166-170 |
| `core.reading.restrictMaxWidth` | boolean | `false` | 限制郵件寬度 | G | 171-175 |
| `core.reading.backspaceDelete` | boolean | `false` | 滑動／Backspace 改為丟垃圾桶 | G | 176-180 |
| `core.reading.swipeDisabled` | boolean | `false` | 停用討論串清單滑動手勢 | G | 181-185 |
| `core.reading.descendingOrderMessageList` | boolean | `false` | 對話以新到舊排列 | G | 186-190 |
| `core.reading.emailRenderMode` | enum `light`/`dark` | `light` | 郵件內文淺色／深色呈現 | G | 191-197 |

#### 撰寫

| 鍵 | 型別 | 預設 | 說明 | UI | 行號 |
|---|---|---|---|---|---|
| `core.composing.html` | boolean | `true` | 富文字編輯（附註：按住 Alt 可單次純文字） | G | 203-211 |
| `core.composing.spellcheck` | boolean | `true` | 拼字檢查 | G | 212-216 |
| `core.composing.grammarCheck` | boolean | `false` | 文法檢查 | G | 217-221 |
| `core.composing.spellcheckDefaultLanguage` | enum（`''` + 38 語言碼） | `''`（系統） | 拼字語言；`platforms: win32, linux` | G | 222-309 |

#### 寄送

| 鍵 | 型別 | 預設 | 說明 | UI | 行號 |
|---|---|---|---|---|---|
| `core.sending.sounds` | boolean | `true` | 寄出音效 | G | 315-319 |
| `core.sending.defaultSendType` | enum `send`/`send-and-archive` | `send` | 預設寄送行為 | G | 320-326 |
| `core.sending.defaultReplyType` | enum `reply`/`reply-all` | `reply-all` | 預設回覆行為 | G | 327-333 |
| `core.sending.undoSend` | number enum `5000`/`15000`/`30000`/`60000`/`0` | `5000` | 寄出後可復原秒數（0=停用） | G | 334-346 |

#### 附件／聯絡人

| 鍵 | 型別 | 預設 | 說明 | UI | 行號 |
|---|---|---|---|---|---|
| `core.attachments.openFolderAfterDownload` | boolean | `false` | 下載後開啟所在資料夾 | G | 129-133 |
| `core.attachments.displayFilePreview` | boolean | `true` | 附件縮圖預覽 | G | 134-138 |
| `core.contacts.findInMailDisabled` | string[]（accountId） | `[]` | 停用「從郵件找聯絡人」的帳號 | 聯絡人頁提示列 | 352-358 |

#### 通知

| 鍵 | 型別 | 預設 | 說明 | UI | 行號 |
|---|---|---|---|---|---|
| `core.notifications.enabled` | boolean | `true` | 新未讀郵件通知 | G | 364-368 |
| `core.notifications.enabledForCalendarAlerts` | boolean | `true` | 行事曆提醒通知 | G | 369-373 |
| `core.notifications.enabledForRepeatedTrackingEvents` | boolean | `true` | 重複開信／點擊追蹤通知 | G | 374-378 |
| `core.notifications.sounds` | boolean | `true` | 新信音效 | G | 379-383 |
| `core.notifications.unsnoozeToTop` | boolean | `true` | 取消延後時置頂 | G | 384-388 |
| `core.notifications.countBadge` | enum `hide`/`unread`/`total` | `unread` | 應用程式圖示徽章 | G | 389-399 |
| `core.notifications.countBadgeAllAccounts` | boolean | `false` | 徽章計入所有帳號（否則僅目前視角） | G | 400-404 |

### 1.3 不在 schema 但實際被讀寫的設定鍵（`config.json`）

| 鍵 | 型別／內容 | 用途 | 出處 |
|---|---|---|---|
| `core.theme` | string（主題套件名） | 目前主題；新使用者未設時預設 `ui-automatic` | `app/src/theme-manager.ts:9,152-157,260-263` |
| `core.appearance.lightThemeName` / `darkThemeName` | string | 自動模式下的淺／深主題（預設 `ui-light` / `ui-dark`） | `app/src/theme-manager.ts:11-12,227-241` |
| `core.sending.defaultAccountIdForSend` | `'selected-mailbox'` 或 accountId | 新郵件預設寄件帳號；**於 UI 執行期動態注入 schema 物件** | `app/internal_packages/preferences/lib/tabs/sending-section.tsx:6-29`；`app/src/flux/stores/draft-factory.ts:475` |
| `core.composing.grammarCheckLanguage` | string（預設 `auto`） | 文法檢查語言 | `app/internal_packages/composer-grammar-check/lib/grammar-check-service.ts:89` |
| `core.composing.grammarCheckDisabledRules` | 逗號分隔字串 | 已忽略的文法規則 | 同檔 `:92,108`；`grammar-check-store.ts:66` |
| `core.tutorial.seen` | string[] | 已看過的教學提示 | `app/src/components/decorators/has-tutorial-tip.tsx:20-40` |
| `core.workspace.hiddenLocations` | object | 使用者隱藏的版面區塊 | `app/src/flux/stores/workspace-store.ts:121,196-202` |
| `core.messageListSidebar.panel` | string | 郵件側欄目前面板 | `app/internal_packages/message-list/lib/sidebar-panels.tsx:7` |
| `core.translation.disabled` / `automatic` | string[]（語言） | 翻譯功能偏好（Pro） | `app/internal_packages/translation/lib/message-header.tsx:41-48` |
| `core.mcp.enabled` / `port` / `accessLevel` / `token` / `enabledAccounts` | bool / number（2587）/ `read-only`\|`read-write`\|`read-write-send` / string / object | 內建 MCP Server | `app/internal_packages/mcp-server/lib/mcp-server-manager.ts:34-52`；`mcp-access-control.ts:41-42`；`preferences-mcp.tsx:98-148` |
| `core.views.*`（approvals、pinned、agentCode、agentRevisions、localModel…） | 多種 | Views / 本機 AI（他人分析） | `app/src/browser/view-sandbox-policy.ts:89`；`app/internal_packages/views/lib/nav/pins.ts:3` |
| `accounts` | Account JSON 陣列（**不含密碼／token**） | 帳號清單；主程序以此判斷顯示主視窗或 onboarding | `app/src/flux/stores/account-store.ts:14,88,150-159`；`app/src/browser/application.ts:353-361` |
| `accountsVersion` | number | 帳號清單版本，變更時各視窗重載 | `account-store.ts:15,40` |
| `containerFolderDefault` | string | 自訂資料夾的預設容器資料夾 | `account-store.ts:16,87,235-237` |
| `credentials` | 加密字串 | 所有帳號密碼／refresh token 的密文（Electron `safeStorage`，Windows 為 DPAPI） | `app/src/key-manager.ts:13-25,131-209` |
| `identity` | object（不含 token） | Mailspring ID 個資與方案；token 另存 KeyManager | `app/src/flux/stores/identity-store.ts:104-130` |
| `signatures` / `defaultSignatures` | object / `{accountId: signatureId}` | 簽名檔與各帳號預設簽名 | `app/src/flux/stores/signature-store.ts:36-37,77-113` |
| `mailspring.disabledCalendars` | string[] | 隱藏的行事曆 | `app/internal_packages/main-calendar/lib/calendar-alerts.ts:28` 等 |
| `mailspring.calendarView` / `mailspring.calendarAgendaOpen` | string / bool | 行事曆檢視狀態 | `app/internal_packages/main-calendar/lib/core/mailspring-calendar.tsx:112-113` |
| `calendar.colors.<calendarId>` | string | 使用者自訂行事曆色 | `app/internal_packages/main-calendar/lib/core/calendar-helpers.tsx:180` |
| `calendar.firedAlerts` | — | 已觸發的行事曆提醒 | `calendar-alerts.ts:29` |
| `plugins.<pluginId>.defaultOn` | boolean | 撰寫器外掛切換鈕（如開信追蹤）預設開關 | `app/src/components/metadata-composer-toggle-button.tsx:56-127` |
| `mailto.prompted-about-default` | boolean | 是否已詢問設為預設郵件程式 | `app/internal_packages/notifications/lib/items/default-client-notif.tsx:6,68-72` |
| `env` | `production`\|`staging`\|… | 決定更新伺服器與 ID 伺服器 | `app/src/browser/autoupdate-manager.ts:63`；`app/src/flux/mailspring-api-request.ts:36` |
| `askedAboutAppMove` / `addedToDock` | boolean | 僅 macOS | `app/src/browser/application.ts:291-318` |
| `unread-notifications.enabled` | boolean（套件 schema） | **無程式讀取**；實際開關為 `core.notifications.enabled` | `app/internal_packages/unread-notifications/lib/main.ts:305-310,37` |

### 1.4 不在 `config.json` 的持久狀態

| 位置 | 鍵／檔案 | 內容 | 出處 |
|---|---|---|---|
| Chromium `localStorage` | `window-state-<windowType>` | 視窗位置大小、最大化／全螢幕、欄寬、上下雙欄高度 | `app/src/app-env.ts:595-713,969-990` |
| `localStorage` | `MailRules-V2` / `MailRules-Auto-Since` | **郵件規則本體**與「僅套用此時間後的新信」基準 | `app/src/flux/stores/mail-rules-store.ts:18-19,64-76` |
| `localStorage` | `recipientWarningBlacklist` | 「忽略收件者警告」清單（一般頁有重設鈕） | `app/src/flux/stores/draft-editing-session.ts:404-411`；`preferences-general.tsx:24-26` |
| `localStorage` | `fixStaleWin32LaunchOnSystemStart` | 一次性遷移舊開機捷徑 | `app/src/app-env.ts:144-172` |
| `localStorage` | `translated-*`、`pp-cache-v3-*`、`mailspring-view-state:*` 等 | 翻譯／聯絡人資料快取／Views 狀態 | `translation/lib/message-header.tsx:34-221`；`participant-profile-data-source.ts:5` |
| 設定目錄檔案 | `keymap.json` | 使用者自訂快捷鍵 | `app/src/keymap-manager.ts:229-231` |
| 設定目錄 | `templates/` | 郵件範本（每檔一個 HTML） | `app/internal_packages/composer-templates/lib/template-store.ts:30` |
| 設定目錄 | `packages/`、`dev/packages/` | 使用者外掛與主題 | `app/src/package-manager.ts:34-40` |
| 設定目錄 | `edgehill.db(-wal/-shm)` | 本機郵件資料庫 | `app/src/browser/application.ts:387-391` |
| 設定目錄 | `disable-hardware-acceleration`、`software-rendering-cache-cleared` | GPU 降級標記 | `app/src/browser/hardware-acceleration-recovery.ts:24-25` |
| 設定目錄 | `compile-cache/less`、`less-rtl` | LESS 編譯快取 | `app/src/browser/theme-recovery.ts:17-21` |

---

## 2. 偏好設定 UI

**結論：偏好設定是主視窗內的 root sheet，左欄 10 個分頁；核心欄位由 schema 自動產生（checkbox / select），帳號、簽名、規則、快捷鍵則是各自的手寫編輯器。**

### 2.1 容器與導覽

- 註冊為 `Preferences` root sheet，三種版面都是 `PreferencesSidebar` + `Preferences`（`app/internal_packages/preferences/lib/main.tsx:114-129`）。
- 開啟偏好設定時會先顯示主視窗（`application:show-main-window`）再切 sheet（`app/src/flux/stores/preferences-ui-store.ts:76-81`）；`core:show-keybindings` 直接跳快捷鍵頁（同檔 `:62-65`）。
- 分頁依 `order` 排序（未指定為 Infinity）（同檔 `:105-110`）。
- 導覽列底部「設定」鈕的右鍵選單：使用者名稱／Email、偏好設定（Ctrl+,）、變更主題、新增帳號、管理帳號（`main.tsx:18-52`）。
- 一般欄位渲染器 `ConfigSchemaItem`：object→分組標題；enum→select；boolean→checkbox；其他型別（number、array）不渲染；`advanced` 不顯示；`platforms` 過濾平台（`tabs/config-schema-item.tsx:27-108`）。

### 2.2 分頁清單

| 順序 | tabId | 名稱 | 來源 | 主要內容 |
|---|---|---|---|---|
| 1 | General | 一般 | `preferences/lib/tabs/preferences-general.tsx` | 見 2.3 |
| 2 | Accounts | 帳號 | `preferences-accounts.tsx` | 見 2.4 |
| 3 | Subscription | 訂閱 | `preferences-identity.tsx` | Mailspring ID / Basic / Pro 方案介紹、升級、管理帳單（`:191-289`） |
| 4 | Appearance | 外觀 | `preferences-appearance.tsx` | 見 2.5 |
| 5 | Shortcuts | 快捷鍵 | `preferences-keymaps.tsx` | 見 2.6 |
| 6 | Mail Rules | 郵件規則 | `preferences-mail-rules.tsx` | 見 2.7 |
| 10 | MCP | MCP Server | `mcp-server/lib/main.ts:17-23` | 啟用開關、狀態、一鍵加入 Claude Desktop / ChatGPT Desktop / Claude Code、存取等級（唯讀／整理與草稿／完整）、帳號與資料夾限制、Port、Endpoint、Bearer Token 重產（`preferences-mcp.tsx:322-450`） |
| ∞ | Folders | 資料夾 | `category-mapper/lib/main.ts:4-10` | 預設容器資料夾；各帳號特殊資料夾角色對應（Gmail 不可改）（`preferences-category-mapper.tsx:100-140`） |
| ∞ | Signatures | 簽名 | `composer-signature/lib/main.ts:12-19` | 簽名清單、名稱、範本樣式、資訊欄位、照片（無／Gravatar／公司標誌／自訂圖）、預覽、原始 HTML 編輯、「預設用於哪些帳號」（`preferences-signatures.tsx:100-340`；`signature-photo-picker.tsx:41-217`） |
| ∞ | Templates | 範本 | `composer-templates/lib/main.ts:14-21` | 範本名稱、主旨（選填）、內容編輯、開啟範本資料夾（`preferences-templates.tsx:73-218`） |

### 2.3 一般（General）

依畫面順序（`preferences-general.tsx:56-126`）：

1. **工作區**（`workspace-section.tsx:147-201`）
   - 設為預設郵件程式（checkbox；Windows 若無法偵測則改為按鈕）（`:16-87`）
   - 開機時啟動（`:89-145`）
   - `systemTray`、`showImportant`、`showUnreadForAllCategories`、`use24HourClock`、`updates.checkAutomatically`（Snap 隱藏）
2. **介面語言**：自動（系統）／已貢獻語言／實驗性語言；與目前不符時顯示「Relaunch」（`language-section.tsx:4-69`）
3. **閱讀**：`core.reading.*` 全部 9 項
4. **寄送**：`core.sending.*` 4 項 + 動態的「新郵件寄件帳號」；下方「Reset Emails that Ignore Warnings」按鈕
5. **撰寫**：`core.composing.*` 4 項（拼字語言僅 Windows/Linux）
6. **通知**：`core.notifications.*` 7 項
7. **附件**：2 項
8. **本機資料**：Reset Cache（`application:reset-database`，刪 `edgehill.db` 後重啟）；Reset Accounts and Settings（確認後刪除整個設定目錄並重啟）（`preferences-general.tsx:28-54`）

### 2.4 帳號（Accounts）

- 左欄帳號清單：可拖曳排序、刪除、新增；狀態標示「Cannot authenticate」「Sync error」「Offline - Retrying...」（`preferences-account-list.tsx:34-106`）。
- 右欄帳號詳細（`preferences-account-details.tsx:346-443`），文字欄位於 blur 時儲存（`:55-56`）：

| 區塊 | 行為 |
|---|---|
| 同步錯誤橫幅 | 驗證失敗（含憑證不受信任的三種文案）／同步錯誤／離線；動作：Reconnect、Error Details...（以 800×600 唯讀視窗顯示 mailsync 記錄尾段）、Try now（`:266-344,222-262`） |
| Account Label | 帳號顯示名稱 |
| Sender Name | 寄件者名稱 |
| Automatic CC / BCC | 類型（CC/BCC）+ 逗號分隔地址（`:22-53`） |
| Aliases | 可編輯清單；輸入自動轉成 `Name <email>`；有別名時可選「新郵件預設別名」（`:110-178,381-407`） |
| Account Color | 色彩選擇器 + 重設 |
| Account Settings | Manage Contacts；Gmail 為「Re-authenticate...」，其他為「Update Connection Settings...」（皆以現有帳號 JSON + 密鑰重開 onboarding）；Office 365 另有「Add Shared Mailbox...」（`:180-197,423-438`） |
| Local Data | Rebuild Cache...（單一帳號重建） |

### 2.5 外觀（Appearance）

`preferences-appearance.tsx:338-381`：

| 區塊 | 行為 |
|---|---|
| Layout | 三張圖：Single Panel / Two Panel / Two Panel Vertical；需按「Apply Layout」才套用（`:126-184,301-336`） |
| Theme and Style | 「Change Theme...」開主題挑選器；`useSystemAccent` checkbox |
| Window Controls and Menus | 僅 Linux（`:58-124`） |
| Scaling | 滑桿 0.8–1.4、步進 0.05，即時套用（`:9-56`）；以 `webFrame.setZoomFactor` 實作，onboarding 固定 1（`app/src/flux/stores/workspace-store.ts:141-149`） |
| Tray icon for new messages | 藍色／紅新藍舊／不指示，附圖示預覽（`:186-247`） |
| Tray icon theme | 僅 Linux（`:249-299`） |

### 2.6 快捷鍵（Shortcuts）

`preferences-keymaps.tsx:270-358`；指令清單 `tabs/keymaps/displayed-keybindings.ts:3-94`（6 組：Application 3、Actions 19、Selection 7、Composer 14、Navigation 5、Jumping 10，共 58 個指令）。

- 範本下拉（讀 `app/keymaps/templates/*.json`：Apple Mail、Gmail、Inbox by Gmail、Outlook）。
- Clear All、Restore Defaults（清空 `keymap.json`）、各組 Clear。
- 單鍵快捷鍵開關（說明：口述輸入時避免誤觸）。
- 搜尋指令或按鍵；「Find by key」錄製按鍵反查；衝突計數提示（新增的鍵同時觸發其他指令）。
- 每列可「+」錄製新增、移除既有綁定；標記「已自訂」。
- 「Edit custom shortcuts」在檔案總管顯示 `keymap.json`。
- 按鍵定義分層：`keymaps/base.json` → `base-<platform>.json` → 範本 → 使用者 `keymap.json`（`app/src/keymap-manager.ts:246-281`）。

### 2.7 郵件規則（Mail Rules）

- 以帳號切換；規則清單可新增、重新命名、拖曳排序、刪除；被停用的規則顯示原因與「Enable」（`preferences-mail-rules.tsx:130-300`）。
- 條件模式 Any/All；條件欄位：From、To、Cc、Bcc、Recipient、Reply to、Attachment name、Has attachment、Starred、Subject、Body（`app/src/mail-rules-templates.ts:5-104`）。
- 動作：Mark as Read、Move to Trash、Star、Forward to；Gmail 另有 Move to Label、Apply Label、Archive、Mark as Important；IMAP 有 Move Message to folder（同檔 `:106-175`）。
- 「Process entire inbox」批次重跑，可中止並顯示進度（`preferences-mail-rules.tsx:300-356`）。
- 規則只套用於「上次啟動後」到達的新信（`app/src/flux/stores/mail-rules-store.ts:60-67`）。

---

## 3. Onboarding 流程

**結論：onboarding 以「頁面堆疊」驅動；OAuth 供應商一律用系統瀏覽器 + 本機 loopback 伺服器 + PKCE(S256) + state，非 OAuth 供應商以「名稱／Email／密碼」三欄 + 自動偵測，失敗時退到完整 IMAP/SMTP 表單；最終連線測試由同步引擎 `mailsync --mode test` 執行。**

### 3.1 入口與起始頁

| 情境 | 起始頁堆疊 | 出處 |
|---|---|---|
| 首次安裝（無帳號、無 ID） | `welcome` | `onboarding-store.ts:71-74` |
| 有帳號但登出 Mailspring ID | `authenticate` | `:66-70` |
| 已有 ID、無帳號 | `account-choose` | `:61-65` |
| 新增帳號（選單／偏好設定） | `account-choose` | `:58-60` |
| 重新連線（帶 `existingAccountJSON`） | gmail→`account-settings-gmail`；office365→`-o365`；outlook→`-outlook`；imap→`account-settings`+`account-settings-imap`；其他→`account-settings` | `:43-57` |
| O365 共用信箱 | 同上 + `o365SharedMailbox` 旗標，直接顯示共用信箱表單 | `page-account-settings-o365.tsx:40-47` |

- onboarding 視窗啟用時強制使用基礎主題（`AppEnv.themes.forceBaseTheme()`）（`onboarding/lib/main.ts:7`）。
- **首次 onboarding 會在未詢問使用者的情況下自動開啟「開機時啟動」**（無帳號時）（`onboarding/lib/main.ts:13-27`）。
- 左上角按鈕：深度 >1 為「上一頁」（若內嵌 webview 可返回則先返回）；深度 1 為「關閉」，無帳號時直接結束程式（`page-top-bar.tsx:11-24`）；`initial-preferences` 與 `account-choose` 不允許返回（`onboarding-root.tsx:96`）。

### 3.2 頁面與轉換

| 頁面 id | 內容 | 前進到 | 出處 |
|---|---|---|---|
| `welcome` | 「Welcome to Mailspring」大字 + 圖 + Get Started | `tutorial` | `page-welcome.tsx:1-35` |
| `tutorial` | 3 張功能介紹（Compose with context / Track opens and clicks / Send on your own schedule） | `authenticate` | `page-tutorial.tsx:8-100` |
| `authenticate` | 內嵌 webview 載入 Mailspring ID 伺服器 `/onboarding`（可略過）；讀 DOM `#identity-result` 取 base64 JSON；webview 使用 `in-memory-only` partition | 首帳號→`account-choose`；否則完成 | `page-authenticate.tsx:1-43`；`onboarding-store.ts:138-159`；`app/src/components/webview.tsx:135,219` |
| `account-choose` | 9 個供應商方塊 | 依供應商 | `page-account-choose.tsx`；`onboarding-store.ts:88-109` |
| `account-settings-gmail` | OAuth（Google） | 成功→加入帳號 | `page-account-settings-gmail.tsx` |
| `account-settings-o365` | OAuth（Microsoft，`office365`）+ 共用信箱 | 同上 | `page-account-settings-o365.tsx` |
| `account-settings-outlook` | OAuth（Microsoft，`outlook`） | 同上 | `page-account-settings-outlook.tsx` |
| `account-settings` | 名稱／Email／密碼（Yahoo、iCloud、FastMail、GMX、Yandex、IMAP） | 自動偵測成功→測試；否則→`account-settings-imap` | `page-account-settings.tsx:71-91` |
| `account-settings-imap` | 完整 IMAP/SMTP 雙欄表單；視窗調為 900×660 | 測試 | `page-account-settings-imap.tsx:92-283` |
| `account-certificate` | 不受信任憑證審查：每個服務列出 Issued to/by、有效期、SHA-256、問題原因；「Accept and Connect」 | 接受後重試 | `page-account-certificate.tsx:42-197`；`certificate-review.ts:44-105` |
| `account-onboarding-success` | 「Successfully connected to X! Adding your account…」 | — | `page-account-onboarding-success.tsx` |
| `initial-preferences` | 僅首帳號：版面（單欄／雙欄）、快捷鍵範本、電子報訂閱勾選 | 有 Pro→完成；否則→`initial-subscription` | `page-initial-preferences.tsx:154-205` |
| `initial-subscription` | Mailspring Pro 推銷頁 | 完成 | `page-initial-subscription.tsx:8-127` |

完成時送 `account-setup-successful`：主程序建立主視窗，等主視窗載入後關閉 onboarding（`app/src/browser/application.ts:873-890`）。

### 3.3 支援的供應商與預設連線來源

`account-providers.tsx:3-169`：

| provider | 顯示名稱 | 驗證方式 | 畫面提示 | 預設伺服器來源 |
|---|---|---|---|---|
| `gmail` | Gmail or G Suite | OAuth 2.0（Google） | — | `mailcore-provider-settings.json` 的 gmail 範本（domain/MX 比對） |
| `office365` | Office 365 | OAuth 2.0（Microsoft v2.0 common） | 需組織啟用 IMAP 與 Authenticated SMTP | mailcore `office365` 範本 |
| `outlook` | Outlook.com / Hotmail | OAuth 2.0（同 O365 端點與 client） | 可能需啟用 IMAP/SMTP | mailcore `outlook` 範本 |
| `yahoo` | Yahoo | 應用程式密碼 | 需建立 App Password（附說明連結） | mailspring 表 `yahoo`：`imap.mail.yahoo.com:993 SSL`、`smtp.mail.yahoo.com:465 SSL` |
| `icloud` | iCloud | 應用程式密碼 | 需 App Password | `imap.mail.me.com:993 SSL`、`smtp.mail.me.com:587 STARTTLS` |
| `fastmail` | FastMail | 應用程式密碼（IMAP 類型） | 需 App Password | `imap.fastmail.com:993`、`smtp.fastmail.com:465` |
| `gmx` | GMX | 密碼 | 需先於 GMX 啟用 IMAP | alias → `gmx.com` |
| `yandex` | Yandex | 密碼／兩步驟時 App Password | 啟用 IMAP、綁手機 | `imap.yandex.ru:993`、`smtp.yandex.ru:465`、使用者名稱不含網域 |
| `imap` | IMAP / SMTP | 密碼 | — | 自動偵測鏈（3.5） |

（伺服器值見 `onboarding/lib/mailspring-provider-settings.json`，共 1064 筆、其中 758 筆為 alias；`mailcore-provider-settings.json` 34 筆，含 `domain-match` / `mx-match` 正規式。）

### 3.4 OAuth 實作細節

| 項目 | Google | Microsoft（office365 / outlook） | 出處 |
|---|---|---|---|
| 瀏覽器 | 系統預設瀏覽器 `shell.openExternal`（延遲 600ms）；1.5 秒後顯示「頁面沒開？複製此 URL」 | 同左 | `oauth-signin-page.tsx:108-119,286-314` |
| Redirect | `http://127.0.0.1:12141`（根路徑） | `http://localhost:12141/desktop` | `onboarding-helpers.ts:520-547`；`onboarding-constants.ts:3` |
| 本機伺服器 | Node `http` 監聽固定埠 12141；無法啟動時對話框建議改用 IMAP + App Password | 同左 | `oauth-signin-page.tsx:121-156` |
| 授權端點 | `accounts.google.com/o/oauth2/auth`，`access_type=offline`、`prompt=select_account consent` | `login.microsoftonline.com/common/oauth2/v2.0/authorize`，`response_mode=query`、`prompt=select_account` | `onboarding-helpers.ts:520-547` |
| PKCE | 有，S256；verifier 為 32 bytes base64url（43 字元），**每次載入 onboarding 只產生一次** | 同左 | `onboarding-constants.ts:67-85` |
| state | 32 bytes 隨機，只接受最新一次產生的值，`timingSafeEqual` 比對 | 同左 | `onboarding-constants.ts:87-105`；`oauth-signin-page.tsx:59-68,130-135` |
| Scopes | `https://mail.google.com/`、userinfo.email、userinfo.profile、contacts、calendar | `openid email profile user.read offline_access Contacts.ReadWrite(.Shared) Calendars.ReadWrite(.Shared)`、`IMAP.AccessAsUser.All`、`SMTP.Send`，預設再加 `Mail.ReadWrite Mail.Send`（Graph 寄信） | `onboarding-constants.ts:30-65` |
| Token 交換 | `oauth2/v4/token`，需 client secret | `/common/oauth2/v2.0/token`，交換時去掉 outlook.office.com scopes（同一 refresh token 不能同時換兩種 audience）；主程序移除送往 login.microsoftonline.com 的 `Origin` 標頭以避免 AADSTS90023 | `onboarding-helpers.ts:326-338,413-432`；`app/src/browser/main.js:407-427` |
| 取得身分 | `oauth2/v1/userinfo` | Graph `/me`；`mail`→`userPrincipalName`→id_token 的 email/preferred_username；都沒有則「此帳號沒有信箱」 | `onboarding-helpers.ts:340-349,434-474` |
| 帳號設定 | `refresh_client_id` + `refresh_token` | 同左 + `graph_send`（同意 Mail.Send/ReadWrite 才為真） | `onboarding-helpers.ts:351-360,403-411,490-494` |
| 管理員核准退路 | — | 被拒或等待管理員時提供「Sign in without Microsoft 365 sending」（不要求 Graph 寄信 scopes，改走 SMTP） | `page-account-settings-o365.tsx:28-38`；`oauth-signin-page.tsx:206-214,272-280` |
| 共用信箱 | — | 以本人 token 存取；共用地址當 IMAP 帳號，SMTP 使用者維持本人；`smtp_verification: 'login'`（不寄測試信）、`create_helper_folders: false`、不用 Graph 寄信 | `onboarding-helpers.ts:476-500` |
| 完成頁 | 302 轉址到 Mailspring ID 伺服器的 `/oauth/finished` | 同左 | `oauth-signin-page.tsx:141-143` |

機密資訊：
- Google OAuth client secret 以 AES-256-CTR 混淆後內嵌於 `app/internal_packages/onboarding/lib/onboarding-constants.ts:19-28`，可用環境變數 `MS_GMAIL_CLIENT_SECRET` 覆寫；Google / Microsoft client ID 同檔 `:5-7,38-39`（可用 `MS_GMAIL_CLIENT_ID`、`MS_O365_CLIENT_ID` 覆寫）。新版必須自行註冊 MailDesk 專屬的 OAuth 應用，不可沿用。
- Windows Toast activator CLSID、系統匣 GUID 為 Mailspring 專屬識別值（`app/src/browser/main.js:288`；`app/src/browser/system-tray-manager.ts:13`），新版需自行產生。

### 3.5 非 OAuth 帳號自動偵測鏈（`expandAccountForSetup`）

`onboarding-helpers.ts:193-324`，依序：

1. 查網域 MX（`dns.resolveMx`）→ 用 `mailcore-provider-settings.json` 的 `domain-match` / `mx-match` 比對（可辨識「自有網域但託管在 Google」）→ 命中即用（`:194-245`）。
2. 取 `mailspring-provider-settings.json` 的網域或 provider 範本（含 alias 解析）（`:144-148,249`）。
3. 非 OAuth 時嘗試 Thunderbird Autoconfig：`https://autoconfig.<domain>/mail/config-v1.1.xml`，再 `https://<domain>/.well-known/autoconfig/mail/config-v1.1.xml`（`:253-255,585-722`）。
4. 有 mailspring 範本則用之；否則查 RFC 6186 SRV（`_imaps._tcp`→`_imap._tcp`、`_submissions._tcp`→`_submission._tcp`，逾時 2.5 秒）；**SRV 指向網域外主機時要求使用者確認**（顯示「可能被偽造」警告）（`:96-140,257-282`；`page-account-settings-imap.tsx:40-66`）。
5. 都沒有：`imap.<domain>` / `smtp.<domain>` 猜測（`:271-281`）。
6. 埠／安全性互補規則：無資料→IMAP 993 SSL、SMTP 465 SSL；587→STARTTLS；143/25→none（`:284-304`）。
7. 使用者名稱格式 `email` 或 `email-without-domain`；SMTP 密碼預設同 IMAP 密碼；Proton 類帳號透過範本設 `container_folder: "Folders"`（`:150-163,198-202`）。

### 3.6 IMAP/SMTP 手動表單

`page-account-settings-imap.tsx`：

| 欄位 | IMAP | SMTP | 備註 |
|---|---|---|---|
| Server | `settings.imap_host` | `settings.smtp_host` | 送出前 trim（`onboarding-helpers.ts:550-555`） |
| Port | 下拉（標準埠）+ Custom 輸入 | 同 | 改埠自動切換安全性：143→none、993→SSL/TLS、25→none、465→SSL/TLS、587→STARTTLS（`:112-136`） |
| Security | SSL / TLS、STARTTLS、None | 同 | `:200-217` |
| Allow insecure SSL | checkbox | checkbox | `*_allow_insecure_ssl`（`:220-231`） |
| Username / Password | 必填 | 選填（部分閘道不需驗證） | `:68-90` |
| Custom Container Folder | 僅 IMAP | — | `:256-262` |

驗證：IMAP 帳密與兩端 host 必填、埠需為整數（`:68-90`）。基本表單：名稱、Email（regex）、密碼必填（`page-account-settings.tsx:47-69`）。

### 3.7 連線測試與錯誤呈現

- 測試：`finalizeAndValidateAccount` 計算帳號 id（sha256(email + imap/smtp host/username) 前 8 碼）→ 啟動 `MailsyncProcess.test()`（`--mode test`）測 IMAP 與 SMTP → 成功記 `authedAt`（`onboarding-helpers.ts:38-51,549-583`；`app/src/mailsync-process.ts:558-560`）。Gmail 測試同時確認「全部郵件」資料夾存在（`onboarding-helpers.ts:364-366`）。
- 錯誤碼對應的在地化訊息表（連線錯誤、驗證錯誤、Gmail IMAP 未啟用、需應用程式專用密碼、Outlook 需網頁登入、TLS 不可用、憑證錯誤…共 28 種）（`app/src/mailsync-process.ts:29-84`）。錯誤物件附 `rawLog`（已移除機密）、`errorAdvice`、`certificates`（`:324-350`）。
- 呈現規則（`decorators/create-page-for-form.tsx:142-236`）：
  - 用 IMAP 填 `imap.gmail.com` 時先警告改用 Google OAuth（每次執行只問一次）。
  - 回傳 `certificates` → 跳到憑證審查頁；接受後把 `<service>_certificate_sha256` 存入設定、mailsync 只接受該指紋（`certificate-review.ts:5-14`）。
  - 基本表單失敗（IMAP）→ 自動帶到完整表單；若錯誤附 `errorAdvice`（TLS 握手被拒）則自動勾選兩端「Allow insecure SSL」。
  - 驗證錯誤 → 標紅對應帳密欄位；HTTP 401 時顯示「是否已啟用 Yahoo 存取」或「某些供應商需要 App Password」並附說明連結（`:270-300`）。
  - 錯誤訊息下方「View Log」把記錄寫入暫存檔並以系統程式開啟（`form-error-message.tsx:21-29`）。
  - OAuth 錯誤：網路錯誤統一文案；state 不符、使用者拒絕、無信箱皆視為使用者錯誤不回報 Sentry（`oauth-signin-page.tsx:165-214`）。
  - 變更 host 時清除先前接受的憑證指紋（`create-page-for-form.tsx:94-99`）。

### 3.8 帳號建立後的初始動作

1. `AccountStore.addAccount`：`KeyManager.extractAndStoreAccountSecrets` 把密碼／refresh token 抽出加密存 `credentials`，乾淨帳號寫入 `accounts`；同 id 或同 email 視為重新連線並覆寫設定（`app/src/flux/stores/account-store.ts:241-271`）。
2. 重新連線時 `Actions.restartAccountSync`（`onboarding-store.ts:161-173`）。
3. 首帳號：進入「初始偏好」，依供應商自動設定版面與快捷鍵：Gmail→單欄 + Gmail 鍵；Office 365 / Outlook→雙欄 + Outlook 鍵；其他→雙欄 + Outlook 鍵（macOS 為 Apple Mail）（`page-initial-preferences.tsx:63-88`）。
4. 非首帳號：成功畫面停留 2 秒後關閉 onboarding（`onboarding-store.ts:187-195`）。
5. 主視窗建立後同步引擎開始同步（推論：由主視窗的 MailsyncBridge 依 `accounts` 啟動各帳號 mailsync 程序；細節屬同步引擎分析範圍）。

---

## 4. 視窗模型

**結論：只有 4 種真正的視窗（主、onboarding、撰寫彈出、討論串彈出；另有開發用 spec 與數個顯示不受信任內容的輔助視窗）；行事曆、聯絡人、活動、偏好設定都是主視窗內的 sheet。**

### 4.1 視窗類型

| 類型 | windowKey / windowType | 建立方式 | 屬性 | 出處 |
|---|---|---|---|---|
| 主視窗 | `default` / `default` | `ensureWindowsForTokenState`：有帳號才建立 | 預設 900×600（之後還原上次）、最小 875×250、`neverClose`、不節流背景計時器、Windows 顯示工具列選單鈕、隱藏原生選單列 | `app/src/browser/window-manager.ts:256-270`；`app/src/app-env.ts:737-741,107-110` |
| Onboarding | `onboarding` / `onboarding` | 無帳號、新增帳號、重新連線 | 900×600、無邊框、不可調整、先隱藏後由頁面置中顯示 | `window-manager.ts:272-282`；`onboarding-root.tsx:60-64` |
| 撰寫彈出 | `composer-<headerMessageId>` / `composer` | `DraftStore` 送 `new-window`；同 key 已存在則聚焦 | 先隱藏，草稿就緒才顯示；標題「New Message」/「Message」 | `app/src/flux/stores/draft-store.ts:455-471` |
| 討論串彈出 | `thread-<threadId>` / `thread-popout` | `MessageStore._onPopoutThread` | 立即顯示；帶 perspective JSON | `app/src/flux/stores/message-store.ts:384-396` |
| Spec | `spec` | `--test` | 開發用 | `window-manager.ts:284-294` |
| 輔助視窗 | — | 列印預覽、Quick Preview、顯示原始碼、錯誤記錄 | `nodeIntegration:false`；導覽被鎖在本機頁面 | `app/src/browser/auxiliary-window-guard.ts`；`preferences-account-details.tsx:250-261` |

- 每種視窗載入的套件由各套件 `package.json` 的 `windowTypes` 決定（如 `composer` 只在 default/composer/thread-popout 載入）（`app/src/package-manager.ts:102`；`app/src/package.ts:53`）。
- 渲染端可傳給 `new-window` 的參數白名單：`title, hidden, windowKey, windowType, windowProps, width, height, bounds`（`app/src/browser/application.ts:54-71`）。

### 4.2 生命週期與 hot window

- **預熱（hot window）**：啟動時先建立一個隱藏、已載入大部分 JS 的空視窗（`emptyWindow`）；要開彈出視窗時直接改寫其 loadSettings、觸發 `populateHotWindow` 載入該類型套件並顯示，同時在下一個事件迴圈再預熱一個新的（`app/src/browser/window-launcher.ts:8-17,89-167`；`app/src/app-env.ts:743-803`）。
- frame / bootstrap 不同或要求 `coldStartOnly` 時改用冷啟動視窗（`window-launcher.ts:180-191`）；Wayland 一律冷啟動（不適用 Windows）。
- 退出前銷毀 hot window，避免阻擋結束（`application.ts:601-609`；`window-launcher.ts:169-178`）。
- 渲染程序崩潰：主視窗已載入→自動 reload；其他→對話框「Close Window / Reload / Keep It Open」；無回應→「Close / Keep Waiting」（文案未在地化）（`app/src/browser/mailspring-window.ts:391-459`）。
- 主視窗內的導覽不可跳出（`will-navigate` 一律阻擋、`window.open` 一律拒絕）（`mailspring-window.ts:383-389`）。

### 4.3 狀態保存與多螢幕

| 項目 | 行為 | 出處 |
|---|---|---|
| 儲存位置 | `localStorage['window-state-<windowType>']`：`windowDimensions{x,y,width,height,maximized,fullScreen}`、`columnWidths{id:width}`、`threadListVerticalHeight` | `app/src/app-env.ts:595-713,969-990` |
| 還原 | 僅 root 視窗（主視窗）呼叫 `restoreWindowDimensions`；彈出視窗不還原位置（推論：沿用 hot window 預設大小） | `app-env.ts:662-684,737-760` |
| 多螢幕 | 只要儲存矩形與任一螢幕 workArea 相交即視為有效；Windows 最小化時的 -32000 或拔掉的螢幕視為無效 | `app-env.ts:625-640` |
| 預設尺寸 | 主螢幕工作區，最大 1440×900 置中 | `app-env.ts:642-660` |
| 背景啟動 | `--background` 時不最大化、不顯示 | `app-env.ts:677-679`；`window-manager.ts:162-195` |

### 4.4 關閉主視窗、系統匣與結束

- 關閉任一視窗時：若為最後一個可見視窗且系統匣停用（且非 macOS）→結束程式；主視窗（`neverClose`）→改為隱藏（全螢幕先退出全螢幕）（`mailspring-window.ts:321-357`）。
- `core.workspace.systemTray` 預設 `true`，因此 Windows 預設關窗＝縮到系統匣。
- 保險機制：Windows/Linux 若 25 秒內沒有可見視窗且主視窗未載入成功，自動結束（`window-manager.ts:225-248`）。
- 結束：系統匣「Quit Mailspring」、選單 Exit（`application:quit`）。

### 4.5 單一執行個體、命令列與協定

| 項目 | 行為 | 出處 |
|---|---|---|
| 單一執行個體 | `requestSingleInstanceLock({argv})`，第二次啟動以 `additionalData` 原樣傳遞 argv（避免 Chromium 重排參數）；dev 模式不鎖 | `app/src/browser/single-instance.js:10-27`；`main.js:371-381` |
| 參數解析 | 以 `mailto:` / `mailspring:` 開頭→URL；含 `/` 或 `\` 且非 `-` 開頭→檔案路徑；忽略 squirrel 參數；`--background`、`--config-dir-path`、`--safe` | `main.js:91-231` |
| 第二次啟動 | `handleLaunchOptions`：有檔案或 URL 時不搶焦點（`preserveHiddenOrMinimized`），否則還原／顯示／聚焦主視窗（或 onboarding）；初始化完成前先排隊 | `application.ts:242-289,348-362`；`window-manager.ts:162-195` |
| `mailto:` | 轉給主視窗→建立草稿並開撰寫彈出視窗；**無主視窗（尚無帳號）時直接忽略** | `application.ts:1082-1105`；`draft-store.ts:473-480` |
| `mailspring://` | `notification-click/notification-action`（Toast 回呼）、`open-inbox`、`open-preferences`、`open-calendar`、`plugins`（外掛啟停）、`install-view`、其他→以網址開討論串（`openThreadFromWeb`） | `application.ts:1106-1133` |
| 協定註冊 | 啟動時 `setAsDefaultProtocolClient('mailspring')`；`mailspring:` 也是內部資源協定（`<config>/dev/packages`、`<config>/packages`、`internal_packages`，含路徑穿越防護） | `application.ts:220-225`；`app/src/browser/mailspring-protocol-handler.ts:16-63` |
| 開啟檔案 | 傳入的檔案路徑一律當「新郵件附件」（Send To） | `application.ts:281-283,1139-1144` |
| `.eml` | **不支援開啟檢視**；只有匯出（單封 Save as .eml、資料夾匯出 .eml/mbox） | `app/menus/win32.js:138`；`app/src/flux/tasks/get-many-rfc2822-task.ts:31-69` |

---

## 5. 系統整合（以 Windows 為主）

**結論：Legacy 在 Windows 上已具備完整的「常駐型郵件程式」整合（系統匣、徽章、Toast 動作、勿擾、開機啟動、mailto 註冊、自動更新、GPU 降級），但多處以 Squirrel、reg.exe、手繪點陣圖等權宜方式實作。**

### 5.1 系統匣

| 項目 | 行為 | 出處 |
|---|---|---|
| 建立 | 封裝版以固定 GUID 建立，讓 Windows 在每次更新換路徑後仍記得「釘選在工作列」 | `app/src/browser/system-tray-manager.ts:7-24` |
| 左鍵 | 無可見視窗→顯示主視窗；有→隱藏所有可見視窗（切換） | `:146-155` |
| 右鍵選單（Windows） | New Message、Preferences、分隔線、Quit Mailspring（非 Windows 多一個「Open Inbox」） | `:26-53` |
| 提示文字 | `"<n> unread messages"`（**未在地化**） | `:55-57` |
| 圖示狀態 | Inbox Zero／有信／新信（紅）／未讀（藍）；依 `trayIconStyle`：blue＝有未讀即藍、red＝背景時新信紅、前景時藍、none＝不指示 | `app/internal_packages/system-tray/lib/system-tray-icon-store.ts:10-24,136-154` |
| 深淺 | Windows 依 `nativeTheme.shouldUseDarkColors` 切換 `-dark` 變體；使用多尺寸 `.ico` 以避免高 DPI 模糊 | `:71-112` |
| 開關 | `core.workspace.systemTray` 即時建立／銷毀 | `system-tray-manager.ts:79-85` |

### 5.2 工作列

| 項目 | 行為 | 出處 |
|---|---|---|
| 徽章 | `BadgeStore` 依 `countBadge`（hide/unread/total）與 `countBadgeAllAccounts` 計算收件匣數，上限 999+；只有主視窗送出 | `app/src/flux/stores/badge-store.ts:41-91` |
| Overlay 圖示 | Windows 以 16×16 BGRA 點陣手繪藍色圓 + 3×5 像素數字，上限 99+；附無障礙描述 | `app/src/browser/windows-taskbar-manager.ts:84-220` |
| 閃爍 | 每次顯示通知且主視窗未聚焦時 `flashFrame` 5 秒 | `windows-taskbar-manager.ts:110-140`；`notification-ipc.ts:219-222` |
| Jump List | Compose New Message（`mailto:`）、Inbox（`mailspring://open-inbox`）、Preferences（`mailspring://open-preferences`） | `windows-taskbar-manager.ts:30-72` |

### 5.3 原生通知

| 項目 | 行為 | 出處 |
|---|---|---|
| 觸發條件 | 新建立（`headersSyncComplete` 首次出現）、未讀、日期晚於啟動、非自己寄出、位於收件匣；收到後等 400ms 合併更新（讀取狀態、規則結果） | `app/internal_packages/unread-notifications/lib/main.ts:36-105,256-302` |
| 單封內容 | 標題＝寄件者、副標＝主旨、內文＝摘要（無主旨時副標＝摘要）；group＝討論串 | `main.ts:144-200`；`app/src/native-notifications.ts:235-290` |
| 摘要通知 | 佇列 ≥5 封時改一則「N new messages」+ 寄件者清單；**英文硬寫、未在地化** | `main.ts:117-142,232-235`；`native-notifications.ts:214-226,300-325,438-440` |
| 節流 | 一次一則、間隔 2 秒 | `main.ts:224-246` |
| 動作按鈕 | Windows Toast XML：Mark as Read、Archive；以 `mailspring://notification-action?...` protocol activation 回到程式（程式關閉時也能啟動） | `native-notifications.ts:249-289`；`notification-ipc.ts:247-263` |
| 行內回覆 | 只有 macOS；Windows 的 Toast 未加入輸入框 | `native-notifications.ts:364-388` |
| 點擊 | 顯示主視窗→聚焦該帳號收件匣→選取該討論串；Windows 另以 1.5 秒後備路徑避免 protocol 失效 | `main.ts:181-189`；`notification-ipc.ts:159-180` |
| 自動移除 | 討論串被讀取時關閉其通知 | `main.ts:107-115` |
| 勿擾 | Windows 讀 Focus Assist（`windows-focus-assist` 原生模組；優先順序／僅鬧鐘皆視為勿擾），快取 5 秒；勿擾時不顯示通知也不播音效 | `app/src/dnd-utils-windows.ts:1-50`；`native-notifications.ts:123-127,341-343`；`app/src/registries/sound-registry.ts:7-14` |
| 安全 | 圖示路徑只接受程式 `static/` 目錄；所有內容 XML escape | `notification-ipc.ts:38-79`；`native-notifications.ts:193-205` |
| AUMID | `com.squirrel.mailspring.mailspring`，並在登錄檔註冊顯示名稱；設定 Toast activator CLSID | `main.js:283-290,332-342`；`windows-updater.js:200-239` |

### 5.4 音效

- 註冊 4 種：`send`、`confirm`、`hit-send`、`new-mail`（ogg）（`app/internal_packages/custom-sounds/lib/main.ts:3-8`）。
- 寄出：`core.sending.sounds` 控制 `hit-send`（按下）與 `send`（完成）（`app/src/flux/stores/draft-store.ts:219-220`；`app/src/flux/tasks/send-draft-task.ts:150-151`）。
- 新信：`core.notifications.sounds`；一波新信只響一次（5 秒靜默期）；Windows 以 HTML Audio 播放（`unread-notifications/lib/main.ts:248-254,294-299`）。
- `app/static/sounds/mail_sent.ogg`、`new_mail.ogg`：推論為未使用（所有註冊皆指向 `mailspring://custom-sounds/...`）。

### 5.5 開機啟動

- Windows：`app.setLoginItemSettings`，路徑指向 Squirrel `Update.exe`，參數 `--processStart mailspring.exe --process-start-args "--background"`（`app/src/system-start-service.ts:63-107`）。
- 舊版 Startup 資料夾捷徑的一次性遷移（`app/src/app-env.ts:136-172`（呼叫於 `:139-143`，實作於 `:148-172`））。
- 首次 onboarding 自動開啟（見 3.1）。

### 5.6 預設郵件用戶端

| 項目 | 行為 | 出處 |
|---|---|---|
| 註冊（每次啟動） | 匯入 `.reg` 範本到 HKCU：`Classes\Mailspring.Url.mailto`、`Clients\Mail\Mailspring`（Capabilities、URLAssociations mailto、StartMenu）、`RegisteredApplications`；命令列經 `Update.exe --processStart` | `main.js:326-342`；`windows-updater.js:113-189`；`app/build/resources/win/mailspring-mailto-registration.reg` |
| 偵測 | `reg.exe query` 兩個 `UrlAssociations\mailto\UserChoice`，輸出含「Mailspring」即視為預設 | `app/src/default-client-helper.ts:21-43` |
| 設為預設 | 再註冊一次後開 `ms-settings:defaultapps?registeredAppUser=Mailspring` 讓使用者自行選（Win7 才能直接寫預設，需提權） | `default-client-helper.ts:45-108`；`windows-updater.js:116-136,170-182` |
| 取消預設 | 同樣只開設定頁 | `default-client-helper.ts:45-55` |
| 首次詢問 | 主視窗頂端提示列「要設為預設郵件程式嗎？」Yes/No，只問一次 | `notifications/lib/items/default-client-notif.tsx:6-95` |

### 5.7 自動更新

| 項目 | 行為 | 出處 |
|---|---|---|
| Feed | `https://updates.getmailspring.com/check/{platform}/{arch}/{version}/{identityId 或 anonymous}/stable?osVersion=`；staging 換主機 | `app/src/browser/autoupdate-manager.ts:44-75` |
| 檢查 | 啟動後與每 30 分鐘一次（`core.updates.checkAutomatically`）；選單「Check for Updates」會顯示「無更新／錯誤」對話框 | `:77-137,169-215` |
| Windows 流程 | GET JSON → 有 `url` 則 `Update.exe --update <url>` 背景下載 → `update-downloaded` → 主視窗顯示更新提示列（Install / 檢視 changelog）→ `application:install-update` → `Update.exe --processStartAndWait` 重啟 | `autoupdate-impl-win32.ts:10-42`；`windows-updater.js:262-275`；`notifications/lib/items/update-notification.tsx:47-76` |
| 非 Squirrel 安裝 | `supportsUpdates=false` → 狀態 unsupported | `autoupdate-impl-win32.ts:6-8` |
| 選單狀態 | 「Restart and Install Update」/「Check for Updates」/「Downloading Update」依狀態切換 | `app/src/browser/application-menu.ts:26,181`；`app/menus/win32.js:234-245` |
| Squirrel 事件 | install/updated：建立捷徑、複製 VisualElementsManifest、註冊 AUMID 與 Toast CLSID 後立即結束（15 秒限制）；uninstall：移除捷徑；obsolete：結束 | `main.js:248-281`；`windows-updater.js:282-400` |

### 5.8 硬體加速與復原

- 僅 Windows：主視窗或 onboarding 在首次載入前渲染程序崩潰（crashed / abnormal-exit / launch-failed）→ 寫入 `disable-hardware-acceleration` 標記並重啟；之後每次啟動都 `disableHardwareAcceleration` + `--disable-gpu` + `--disable-direct-composition`，並在第一次清除 `GPUCache`、`Code Cache`、`Cache`（`app/src/browser/hardware-acceleration-recovery.ts:13-157`；`main.js:385-389`；`mailspring-window.ts:422-435`）。
- 已在軟體渲染下仍崩潰則不再重啟、改顯示崩潰對話框（`hardware-acceleration-recovery.ts:69-105`）。
- **無 UI 開關**；要恢復 GPU 必須手動刪標記檔。

### 5.9 睡眠／喚醒與其他

- `powerMonitor` `resume` / `unlock-screen` → 主視窗 `system-resumed`，讓同步引擎立即重連（否則要等滿 120 秒重試）（`app/src/browser/application.ts:741-750`）。
- 系統強調色／深淺色變化：主程序 `SystemAccentWatcher` 監聽 `accent-color-changed`、`nativeTheme updated` 並廣播（`app/src/browser/system-accent-watcher.ts:35-72`；`application.ts:195-201`）。
- 主視窗不節流背景計時器（`mailspring-window.ts:140-147`）。

---

## 6. 佈景主題

**結論：使用者感受到的外觀選項是「主題（7 選 1，含自動）＋自動模式的淺／深對應＋系統強調色＋版面三選一＋介面縮放＋郵件內文深淺＋限制閱讀寬度」；沒有字型或字級設定。**

### 6.1 機制（供理解，不沿用）

- 主題是 `theme: "ui"` 的套件，只提供 LESS 變數（`ui-variables.less`）與覆寫樣式；同時只有一個主題，基礎永遠是 `ui-light`；切換時重編所有 LESS 並替換 `<style>`（`app/src/theme-manager.ts:71-183,265-291`）。
- 基礎變數約 140 個（顏色、字型族、字級 base 14px、間距、圓角、陰影、按鈕、輸入框、清單、工具列、側欄、狀態色）（`app/static/style/base/ui-variables.less:19-251`）。
- 系統強調色以 CSS 變數 `--system-accent` 覆蓋 `@accent-primary`，並自動加深至白字對比 ≥3:1（`theme-manager.ts:34-69,346-360`）。
- 主題深淺判定：探測背景色用 CSS `contrast-color()`（`theme-manager.ts:24-32,433-442`）。
- 外部主題目錄被檔案監看、修改即熱重載（`theme-manager.ts:293-332`）。
- 主題 LESS 編譯失敗：對話框「Reset Theme and Restart」→ 重設三個主題鍵 + 清 LESS 快取 + 重啟（`application.ts:687-719`；`theme-recovery.ts:10-48`）。

### 6.2 內建主題差異

| 套件 | 名稱 | 特徵（主要變數） | 出處 |
|---|---|---|---|
| `ui-light` | Light | 基礎主題：白底、`#f6f6f6` 次背景、強調色 `#419bf9` | `static/style/base/ui-variables.less:28-50` |
| `ui-dark` | Dark | 背景 `#212121`、次背景／工具列／側欄 `#121212`、文字 `#eee`、強調色預設綠 `#58b660` | `ui-dark/styles/ui-variables.less` |
| `ui-darkside` | Darkside | 深色側欄 `#313042` + 珊瑚色強調 `#f18260`；註解中另附 Luna/Zond/Gemini/Mercury 配色供手改 | `ui-darkside/styles/ui-variables.less:6-25` |
| `ui-taiga` | Taiga | 白色側欄與工具列、灰藍文字、強調色 `#5dade1`（Mailbox 風格） | `ui-taiga/styles/variables.less:4-7` |
| `ui-ubuntu` | Ubuntu | 橘色強調 `#f07746`、深色工具列 `#41403b` | `ui-ubuntu/styles/ui-variables.less` |
| `ui-less-is-more` | Less Is More | 極簡、白底灰字 `#566c75`、浮動工具列、附背景圖 | `ui-less-is-more/styles/index.less:25-30` |
| `ui-automatic` | Automatic | 不含樣式，依 OS 深淺色解析為 `lightThemeName` / `darkThemeName`；新使用者預設 | `ui-automatic/package.json`；`theme-manager.ts:147-157,213-225` |

### 6.3 使用者可見的外觀選項總表

| 選項 | 位置 | 值 | 即時套用 |
|---|---|---|---|
| 主題 | 主題挑選器（模態 250×390，點選即套用；含「Create a Theme」連結） | 7 個內建 + 使用者安裝 | 是 |
| 自動模式淺色／深色主題 | 主題挑選器「When light / When dark」 | 任一主題 | 是 |
| 跟隨系統深淺色 | 選「Automatic」主題 | — | 是（監聽 OS） |
| 系統強調色 | 外觀頁 | 開／關 | 是 |
| 版面 | 外觀頁、檢視選單 | 單欄／左右雙欄／上下雙欄 | 按 Apply |
| 介面縮放 | 外觀頁 | 0.8–1.4 | 是（onboarding 固定 1） |
| 郵件內文呈現 | 一般 > 閱讀 | 淺色／深色 | 是 |
| 限制閱讀寬度 | 一般 > 閱讀 | 開／關 | 是 |
| 系統匣圖示樣式 | 外觀頁 | blue / red / none | 是 |

- 字型：內建字族 `Nylas-Pro`（7 個字重 OTF），由 `custom-fonts` 套件以 `@font-face` 提供，無使用者選項（`app/internal_packages/custom-fonts/styles/fonts.less`；`static/style/base/ui-variables.less:88-113`）。
- 字級：無獨立設定，只能用介面縮放。撰寫器內的字型／字級工具列屬撰寫分析範圍（未確認）。
- 主題挑選器入口：外觀頁按鈕、設定鈕選單、Windows 選單「Change Theme...」、指令 `window:launch-theme-picker`（`theme-picker/lib/main.tsx:6-15`）。

---

## 7. 語系

**結論：118 個語言檔中 19 個列為「已驗證」，`zh-TW` 屬已驗證且完整度 98.3%（缺 30 句，全為近期新增的快捷鍵／更新相關字串）；翻譯是「英文原文當 key」的 JSON 字典。**

| 項目 | 內容 | 出處 |
|---|---|---|
| 語言檔 | `app/lang/*.json` 共 118 個；`en.json` 1776 句 | `app/lang/` |
| 已驗證語言（自動選用的候選） | en、de、es、es_419、fr、ko、pl、ja、zh-CN、zh-TW、pt、pt-BR、gl、tr、ru、cs、uk、hu、he | `app/src/intl.ts:30-50` |
| 自動語系 | 系統語系（或其語言部分）在已驗證清單才採用，否則 en-US | `intl.ts:163-171` |
| 載入順序 | 先載入語言檔（如 `zh.json`），再以完整地區檔（如 `zh-TW.json`）覆蓋 | `intl.ts:201-216` |
| 參數 | `%@` 依序、`%1$@` 可重排；React 版 `localizedReactFragment` | `intl.ts:219-264` |
| 切換 | 設定 `core.intl.language`，需重新啟動 | `language-section.tsx:4-23` |
| RTL | 19 個 RTL 語言碼（ar、fa、he、ur…）；RTL 時根節點 `dir="rtl"`，並有獨立 LESS RTL 快取 | `intl.ts:5-25`；`app/src/app-env.ts:869-871`；`theme-recovery.ts:17-21` |
| 完整度 | 18 個已驗證語言皆 1746/1776（98.3%）；sv 54%；其餘多為約 49% 的機器翻譯 | 本次以腳本比對 `en.json` 鍵數（推論：未計入程式中未收錄於 `en.json` 的字串） |
| zh-TW 缺漏 | 30 句（如「%@ shortcuts you added also run other commands.」「Automatically check for updates」「Clear All」「Find by key」「No shortcuts match.」）；缺漏時顯示英文 | 腳本比對結果 |
| zh-TW 用語 | 已為台灣用語（偏好設定、寄送、封存、收件匣）；`zh.json`（868 句，作為基底）混用兩岸詞彙（如「收件箱」），但其內容已被 `zh-TW.json` 全數覆蓋 | 腳本比對結果 |
| 未在地化的硬寫英文 | 系統匣提示、摘要通知、崩潰／無回應對話框、設定檔讀寫失敗詳細說明 | 見 5.1、5.3、4.2、1.1 |
| 工具 | `scripts/format-localizations.js`、`scripts/improve-localization.js` | `scripts/` |

---

## 8. 外掛擴充點與封裝／更新

**結論：Legacy 的「外掛」本質是執行期載入的內部模組系統；新版可把需要的擴充點改為編譯期模組介面，不需要使用者外掛載入器。**

### 8.1 外掛系統摘要

| 項目 | 內容 | 出處 |
|---|---|---|
| 搜尋路徑 | `internal_packages/`、`<config>/packages/`、（dev）`<config>/dev/packages/`；`--safe` 不載入使用者套件 | `app/src/package-manager.ts:30-41` |
| 啟用條件 | `windowTypes` 符合目前視窗（或 `all`）；`isOptional` 且列於 `core.disabledPackages` 者不啟用 | `package-manager.ts:100-131`；`package.ts:53,99-101` |
| 生命週期 | `activate()` / `deactivate()` / `serialize()`；可匯出 `config` 註冊 schema | `package.ts:60-80` |
| 安裝 | 指令 `window:install-package`（選資料夾→驗證 `package.json` 與 `engines.mailspring`→複製到 `packages/`）；「Create a Plugin」開範本 repo | `package-manager.ts:195-290`；`app/menus/win32.js:177-178` |
| 擴充點 | `ComponentRegistry`（role / location 注入 React 元件，如 `Composer:ActionButton`、`ThreadListIcon`、`MessageHeader`、`NavRail:FooterItem`）；`ExtensionRegistry`（Composer：`sendActions`、`warningsForSending`、`prepareNewDraft`、`applyTransformsForSending`；MessageView：`formatMessageBody`、`renderedMessageBodyIntoDocument`、`filterMessageFiles`；ThreadList；AccountSidebar）；`CommandRegistry`；`SoundRegistry`；`ServiceRegistry`；`DatabaseObjectRegistry`；`PreferencesUIStore.registerPreferencesTab`；`WorkspaceStore.defineSheet` | `PLUGIN_SYSTEM_ARCHITECTURE.md:238-368`；`app/src/flux/stores/preferences-ui-store.ts:105-117` |
| 協定 | `mailspring://plugins` 由網頁切換外掛狀態 | `application.ts:1124-1125` |
| 限制 | 無管理 UI、無市集、無沙箱、版本檢查寬鬆 | `PLUGIN_SYSTEM_ARCHITECTURE.md:434-457` |

建議保留為「編譯期模組介面」的能力：撰寫流程攔截（寄送前警告、寄送動作、寄送前內容轉換）、郵件內文處理管線（格式化、渲染後處理、附件過濾）、偏好設定分頁註冊、指令／快捷鍵註冊、音效註冊、Sheet／區塊註冊。

### 8.2 封裝與更新概要

| 項目 | 內容 | 出處 |
|---|---|---|
| 封裝 | `electron-packager`；Windows 圖示 `mailspring-square.ico`；asar 解包 mailsync、`.node`、`.dll`、系統匣 `.ico` 等；宣告 `mailspring`、`mailto` 協定 | `app/build/build.js:264-300` |
| 安裝包 | `electron-winstaller`（Squirrel.Windows）產生 `MailspringSetup.exe`；安裝於 `%LOCALAPPDATA%\Mailspring\app-x.y.z`，旁有 `Update.exe`；有 loading.gif | `app/build/create-signed-windows-installer.js:13-119`；`windows-updater.js:31-37` |
| 簽章 | `WINDOWS_SIGN_PARAMS` 交給 Squirrel 用新版 signtool 簽章，先做 smoke test | `create-signed-windows-installer.js:19-104` |
| 其他資源 | `VisualElementsManifest.xml`（開始選單磚）、`elevate.cmd/.vbs`、mailto `.reg` 範本 | `app/build/resources/win/` |
| 驗證 | `app/build/verify-windows-signatures.js` | 同目錄 |
| 更新 | 見 5.7 | — |

---

## 9. 結論清單

### 9.1（a）必須保留的行為與設定

1. **設定項**：1.2 的閱讀、撰寫、寄送、通知、附件全部項目（語意與預設值照舊，例如 `undoSend` 5 秒、`markAsReadDelay` 0.5 秒、`defaultReplyType` reply-all、`countBadge` unread）；`use24HourClock`、`showUnreadForAllCategories`、`showImportant`、版面三模式、介面縮放、系統強調色、主題（含自動）、快捷鍵範本 + 單鍵開關 + 使用者自訂。
2. **非 schema 但屬使用者資料**：帳號清單、別名／預設別名、自動 CC/BCC、帳號色、簽名與各帳號預設簽名、郵件規則、範本、預設寄件帳號、容器資料夾、行事曆可見性與顏色、忽略收件者警告清單。
3. **常駐行為**：關閉主視窗預設縮到系統匣；系統匣左鍵切換顯示、右鍵「新郵件／偏好設定／結束」；徽章（工作列 overlay）；Jump List；`--background` 開機啟動；喚醒後立即同步。
4. **通知**：只通知「啟動後新到、收件匣、未讀、非自己寄出」；≥5 封合併摘要；Toast 動作（標為已讀、封存）；讀取後自動移除；Focus Assist 期間不通知、不播音效；一波新信只響一次。
5. **單一執行個體**與第二次啟動參數轉送；`mailto:` 開撰寫視窗；命令列檔案當附件；Jump List / 通知經自訂協定回到程式。
6. **Onboarding**：供應商清單與各自提示文案；OAuth 用系統瀏覽器 + loopback + PKCE + state；Microsoft 管理員核准退路（不要求 Graph 寄信）；O365 共用信箱；自動偵測鏈（MX→已知供應商表→Autoconfig→SRV（網域外需確認）→猜測）；改埠自動切安全性；憑證審查與指紋釘選；失敗自動帶到完整表單並給出可行建議；首帳號依供應商預設版面與快捷鍵。
7. **安全性**：密碼／token 只存在加密儲存（DPAPI），設定檔中的帳號 JSON 不含機密；通知內容 XML escape；內部協定資源路徑穿越防護；不受信任內容的視窗不可驅動主程序。
8. **強韌性**：設定檔損毀時可「重試／重設」；GPU 崩潰自動降級為軟體渲染；主題失效可一鍵重設；主視窗崩潰自動重載。
9. **多螢幕還原**：還原位置前檢查是否仍與任一螢幕相交，否則置中預設尺寸。
10. **語系**：繁體中文（台灣）為一級語言；支援參數重排；保留 RTL 能力（新版可延後但不要寫死 LTR）。

### 9.2（b）不應複製的技術債

| 技術債 | 說明 | 出處 |
|---|---|---|
| 設定分散多處 | `config.json`（含加密帳密 blob）、`localStorage`（郵件規則、視窗狀態、警告清單）、標記檔、套件私有鍵混用 | 1.3、1.4 |
| Schema 與實際鍵不一致 | `core.themes` 死鍵、`core.theme`/`appearance.*Name` 不在 schema、`unread-notifications.enabled` 死鍵、`defaultAccountIdForSend` 於 UI 執行期改寫 schema 物件 | `config-schema.ts:111-117`；`theme-manager.ts:9-12`；`unread-notifications/lib/main.ts:305-310`；`sending-section.tsx:6-29` |
| 無設定遷移 | `ConfigMigrator.migrate()` 空實作，靠「讀不到就給預設」 | `config-migrator.ts:10` |
| 每次 set 同步寫檔 + 全量 IPC 廣播 | 拖動縮放滑桿即連續寫檔 | `config-persistence-manager.ts:172-179` |
| 郵件規則存在 Chromium localStorage | 不在設定匯出／重設範圍內、難以備份 | `mail-rules-store.ts:64-76` |
| 未經同意自動開啟開機啟動 | onboarding 首次自動設定 | `onboarding/lib/main.ts:13-27` |
| 固定 OAuth loopback 埠 12141 | 被佔用即失敗；PKCE verifier 在 onboarding 生命週期內重用 | `onboarding-constants.ts:3,67-85`；`oauth-signin-page.tsx:145-155` |
| 用 DOM 字串抓 Mailspring ID 結果 | `executeJavaScript` 讀 `#identity-result` | `page-authenticate.tsx:17-34` |
| reg.exe + 暫存 `.reg` 檔註冊 mailto、每次啟動都匯入 | 應由安裝程式一次完成 | `windows-updater.js:113-189`；`main.js:332-342` |
| 手繪 3×5 像素徽章 | 低 DPI、不可在地化數字 | `windows-taskbar-manager.ts:147-220` |
| 硬寫英文 | 系統匣提示、摘要通知、崩潰對話框、設定錯誤說明 | 見 7 |
| Toast 點擊雙路徑 + 1.5 秒延遲去重 | protocol activation 與 Electron click 競態 | `notification-ipc.ts:159-180` |
| hot window 預熱 | Electron 啟動慢的權宜之計；WPF 不需要 | `window-launcher.ts:8-17` |
| 視窗狀態以 windowType 為 key 存 localStorage | 彈出視窗位置不記憶 | `app-env.ts:969-990` |
| GPU 降級不可逆且無 UI | 只能手刪標記檔 | `hardware-acceleration-recovery.ts:13-24` |
| 更新 feed 帶 Mailspring ID | 隱私疑慮 | `autoupdate-manager.ts:45-71` |
| 執行期外掛載入、無沙箱 | 安全與相容性負擔 | `PLUGIN_SYSTEM_ARCHITECTURE.md:434-443` |
| `@electron/remote`、`nodeIntegration:true` 等 Electron 特有安全負擔 | 不適用 WPF | `mailspring-window.ts:126-136` |

### 9.3（c）可以捨棄的功能與設定（附理由）

| 項目 | 理由 |
|---|---|
| LESS 主題系統、使用者自製主題、主題熱重載、主題錯誤復原、`Create a Theme` | 新版改用 WPF ResourceDictionary 內建主題；使用者感受到的是「淺／深／跟隨系統 + 強調色」 |
| Darkside / Taiga / Ubuntu / Less Is More 四個主題 | 小眾配色；可用「強調色」與「密度」選項取代（如需保留，建議只保留「淺、深、跟隨系統」三種，另提供強調色） |
| `core.workspace.menubarStyle`、`traySystemTheme`、Wayland 相關分支、Snap 判斷 | 僅 Linux |
| `askedAboutAppMove`、`addedToDock`、Dock 選單、macOS Focus 音效、macOS 行內回覆 | 僅 macOS |
| 執行期外掛安裝／停用（`core.disabledPackages`、`window:install-package`、`mailspring://plugins`、`dev/packages`、`--safe`） | 改為編譯期模組；不支援第三方外掛 |
| Mailspring ID 登入頁、Tutorial 推銷頁、`initial-subscription` Pro 推銷頁、訂閱分頁、電子報訂閱 | MailDesk 不依賴 Mailspring 雲端身分與付費方案（推論：取決於產品定位，若無帳號體系即可移除） |
| 開發者選單（Run with Debug Flags、Toggle Component Regions、Screenshot Mode、Create Plugin） | 開發用；可保留「開啟記錄」「詳細記錄 30 分鐘」於「診斷」區 |
| hot window、`emptyWindow` 機制 | WPF 開窗成本低 |
| `core.keymapTemplate` 的「Inbox by Gmail」範本 | 產品已停止服務 |
| Windows 7 提權寫 HKLM 分支 | 不支援 Win7 |
| MCP Server 分頁 | 屬 AI 整合範疇，應由新版 AI 設計重新決定（非直接捨棄，而是不照搬） |

### 9.4（d）對新版 WPF 桌面應用的具體建議

1. **設定中心**：以強型別 `MailDeskSettings` 記錄（分類：一般、閱讀、撰寫、寄送、通知、外觀、快捷鍵、帳號、進階／診斷），JSON 檔存 `%APPDATA%\MailDesk\settings.json`，含 `schemaVersion` 與遷移管線；寫入採 debounce + 原子寫入；損毀時保留備份並提供「重設」。郵件規則、簽名、範本、帳號改存本機資料庫或各自檔案，**不要**放進 WebView／瀏覽器儲存。提供設定匯出／匯入（不含機密）。
2. **機密**：帳密與 refresh token 用 Windows Credential Manager 或 DPAPI（`ProtectedData`，CurrentUser）逐帳號儲存；設定檔只存參照。
3. **偏好設定 UI**：獨立的設定視窗或主視窗內頁面皆可，但改為「左側分類 + 搜尋」；版面變更即時預覽免 Apply；所有選項都要有說明文字與台灣用語；Linux/mac 專屬項目移除。
4. **Onboarding**：使用 MSAL.NET（Microsoft，系統瀏覽器 + loopback，支援 WAM broker）與 Google 官方 OAuth（loopback、PKCE、動態埠）；每次嘗試重新產生 PKCE 與 state；保留「管理員核准」退路與共用信箱流程；自動偵測鏈照搬語意，並把 SRV 網域外確認、憑證指紋審查保留為一級畫面；開機啟動改為 onboarding 最後一頁的勾選項（預設可勾選但需使用者看得到）。
5. **連線測試**：抽象成 `IAccountConnectionTester`（IMAP 登入 + 列出收件匣／全部郵件、SMTP 驗證或 Graph 權限檢查），錯誤以列舉碼對應在地化訊息與「建議動作」（啟用 IMAP、建立 App Password、允許不安全 TLS…）。
6. **視窗**：主視窗 + 撰寫視窗 + 討論串視窗 + 首次設定精靈；每個視窗類型（撰寫視窗共用一組）記住位置大小，還原前用 `Screen`／`MonitorFromRect` 檢查是否仍在螢幕內；支援 Per-Monitor V2 DPI。
7. **單一執行個體**：以具名 Mutex + 具名管道（或 `Microsoft.Windows.AppLifecycle` 的 redirect activation）轉送 argv；協定與 `mailto:` 由同一路由處理；主視窗不存在時（尚無帳號）要排隊而非丟棄 `mailto:`。
8. **Windows 整合**：系統匣（`H.NotifyIcon` 之類）、工作列 overlay 用向量繪製含 DPI 的徽章、Jump List（`System.Windows.Shell.JumpList`）、Toast 用 Windows App SDK `AppNotificationManager`（前景／背景啟動回呼，可加入行內回覆輸入框），勿擾用 `UserNotificationListener`/Focus 狀態或系統自帶的通知抑制；預設郵件程式以安裝程式寫入 `RegisteredApplications` + Capabilities，App 內只開 `ms-settings:defaultapps`。
9. **安裝與更新**：MSIX（含協定與 mailto 宣告、開機啟動 `StartupTask`）或 Velopack；更新 feed 不帶使用者識別；提供「自動檢查更新」開關與手動檢查。
10. **主題**：淺色／深色／跟隨系統 + 強調色（可跟隨 Windows 強調色並自動校正對比）+ 介面縮放（WPF `LayoutTransform` 或字級階梯）+ 郵件內文深色模式 + 閱讀寬度限制；新增「字型大小」選項以取代單純縮放。
11. **硬體加速**：WPF 預設 GPU；提供「停用硬體加速」進階選項（`RenderOptions.ProcessRenderMode`），並保留「啟動崩潰自動降級」但可在設定中恢復。
12. **語系**：以 `.resx` 或 JSON 資源，`zh-TW` 為首發語言；英文原文當 key 的作法改為穩定 key；所有系統匣、通知、對話框字串都要在地化；保留參數重排；先支援 LTR 但版面避免寫死方向。
13. **擴充點**：定義編譯期介面 `IComposerExtension`（寄送前警告、轉換、寄送動作）、`IMessageBodyProcessor`、`ISettingsPage`、`ICommand`；AI 功能以這些介面接入，而不是外掛載入器。

---

## 附錄 A：未能確認的事項

1. 彈出視窗（撰寫／討論串）實際開啟尺寸與位置：程式未呼叫還原，推論為 hot window 預設尺寸（Electron 預設 800×600），未實測。
2. 帳號加入後 mailsync 程序的實際啟動時機與順序（屬同步引擎分析範圍）。
3. `zh-TW` 完整度僅以 `en.json` 鍵數比對；程式中若有未收錄進 `en.json` 的 `localized()` 字串，實際缺漏可能更多。
4. `app/static/sounds/*.ogg` 是否完全未使用（推論未使用）。
5. Mailspring ID 伺服器 `/onboarding` 頁的內容與「略過」流程細節（遠端網頁，不在程式庫中）。
6. 撰寫器內字型／字級選項（屬撰寫分析範圍）。
7. `calendar.firedAlerts` 的資料型別（只看到鍵名）。
8. `app.setBadgeCount` 在 Windows 上的效果：依 Electron 文件推論為無作用，實際以 overlay 圖示呈現。
9. Squirrel `--squirrel-uninstall` 是否清除登錄檔 mailto 註冊（`windows-updater.js:385` 之後未完整閱讀）。
