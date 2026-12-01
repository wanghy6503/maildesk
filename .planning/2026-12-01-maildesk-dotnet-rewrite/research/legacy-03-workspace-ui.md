# Legacy Mailspring 主視窗工作區 UI／互動盤點（legacy-03）

- 基準：Legacy master commit `7a8ab27`（app 2.0.0）。所有路徑皆相對於 Legacy 根目錄 `E:/public/project/mailspring/mailspring`。
- 標記慣例：**[確認]** 已讀程式碼確認；**[推論]** 由程式碼結構推得、未實際執行；**[未確認]** 查不到或證據不足。
- 平台基準：以 Windows（`process.platform === 'win32'`）行為為主；`mod` 在 Windows 等於 `Ctrl`（`app/src/keymap-manager.ts:45-46`）。
- `screenshots/hero_graphic_mac@2x.png` 為舊版 macOS 行銷圖（無 Nav Rail），僅供版面輔助參考 [推論]。

---

## 1. 版面與視窗骨架

**結論：Legacy 以「Sheet 堆疊 × Column 位置 × 外掛注入元件」組出畫面，三種版面模式只差在 Threads 根 Sheet 的欄位清單；欄寬存在 savedState，視窗最小寬度＝各欄最小寬度總和，沒有真正的響應式收合。**

### 1.1 Sheet／Column／Toolbar 模型 [確認]

| 概念 | 說明 | 依據 |
|---|---|---|
| Sheet | 一個「頁面」宣告：`id`、各模式的欄位清單 `columns[mode]`、`supportedModes`、`root`、Toolbar Left/Right、Header、Footer | `app/src/flux/stores/workspace-store.ts:43-61`, `:387-426` |
| Sheet 堆疊 | `_sheetStack`；`pushSheet`/`popSheet`/`popToRootSheet`；切換根 Sheet 會清空堆疊且不播動畫 | `workspace-store.ts:155-170`, `:439-466` |
| Location（欄位） | `defineLocation(col)` 產生 `{id, Toolbar:{id}}`；外掛以 `ComponentRegistry.register(Comp, {location, modes})` 注入 | `workspace-store.ts:374-379` |
| 內建 Sheet | `Global`（全域 toolbar/footer 掛點）、`Threads`（root）、`Thread`（list 模式閱讀頁）；`Drafts` 由 draft-list 定義（root, 只支援 list） | `workspace-store.ts:125-135`；`app/internal_packages/draft-list/lib/main.ts:8` |
| 欄位渲染 | `Sheet` 依目前模式取欄位，跳過隱藏欄；欄寬上下限取自注入元件的 `containerStyles.minWidth/maxWidth`；最大 maxWidth 那欄設為彈性（FLEX=10000），其左側欄把手在右、右側欄把手在左 | `app/src/sheet.tsx:163-234` |
| 欄位 ARIA | `RootSidebar`=complementary「Account sidebar」、`ThreadList`/`MessageList`=region、`MessageListSidebar`=complementary「Contact panel」 | `sheet.tsx:12-23` |
| Toolbar | 每個 Sheet 一條 Toolbar，各欄 toolbar 以絕對定位對齊下方欄位（量測 DOM）；第 0 欄 toolbar 延伸覆蓋 Nav Rail 上方；depth>0 自動加「Back」按鈕（標題＝下層 Sheet 的 backTitle 或目前信箱名） | `app/src/sheet-toolbar.tsx:306-355`, `:394-396`, `:52-110` |
| 視窗外框 | `SheetContainer`：上方 header(toolbar) → 左 Nav Rail → 中間 Header 注入區 / `<main>`（Sheet 堆疊）/ Footer 注入區；被蓋住的 Sheet 設 `inert`；推入 Sheet 播 125ms 動畫 | `app/src/sheet-container.tsx:120-155`, `:157-229` |
| Windows 選單按鈕 | win32 一律在最右側 toolbar 顯示「漢堡」按鈕，點擊彈出整個應用程式選單 | `sheet-toolbar.tsx:184-222`, `:233-237` |
| Nav Rail | 主視窗左側直欄：`NavRail:Item`（Mail order 1、Calendar、Activity、Contacts）、`NavRail:Section`（Views）、`NavRail:FooterItem`（Preferences）；tooltip 延遲 350ms；徽章 >99 顯示「99+」 | `app/src/components/nav-rail.tsx:47`, `:153-157`, `:180-221`；`app/internal_packages/{activity/lib/main.tsx:71, contacts/lib/main.tsx:147, main-calendar/lib/main.tsx:116, preferences/lib/main.tsx:130, views/lib/main.ts:109}` |
| 介面縮放 | `core.workspace.interfaceZoom`（預設 1，advanced）以 `webFrame.setZoomFactor` 套用；禁止捏合縮放 | `workspace-store.ts:99-107`, `:141-149`；`app/src/config-schema.ts:96-101` |
| 視窗標題 | 開啟討論串時設為 `Mailspring · <主旨>` | `app/src/flux/stores/message-store.ts:207-210` |

### 1.2 三種版面模式 [確認]

設定鍵 `core.workspace.mode`，enum `['split','list','splitVertical']`，**schema 預設 `list`**（`app/src/config-schema.ts:50-54`）。但 Onboarding 會依第一個帳號覆寫：Gmail→`list`＋Gmail 快捷鍵；Outlook/EAS/O365→`split`＋Outlook；其他→`split`＋（Windows 上）Outlook 快捷鍵（`app/internal_packages/onboarding/lib/page-initial-preferences.tsx:70-86`）。

| 模式 | Threads 根 Sheet 欄位 | 閱讀行為 | 選單名稱 / 偏好設定名稱 | 依據 |
|---|---|---|---|---|
| `list` | RootSidebar │ ThreadList | 開啟討論串＝推入 `Thread` Sheet（MessageList │ MessageListSidebar），Esc/Back 返回 | 「Reading Pane Off」/「Single Panel」 | `workspace-store.ts:130,135,207-221`；`app/menus/win32.js:45-58`；`app/internal_packages/preferences/lib/tabs/preferences-appearance.tsx:309-313` |
| `split` | RootSidebar │ ThreadList │ MessageList │ MessageListSidebar（左右並排） | 點選即在右側閱讀窗格顯示 | 「Horizontal Reading Pane」/「Two Panel」 | `workspace-store.ts:131`；`win32.js:59-72` |
| `splitVertical` | RootSidebar │ ThreadList │ MessageListSidebar；ThreadList 欄內再上下切：上＝清單（可拖拉高度，預設 400、最小 100），下＝MessageList toolbar＋MessageList | 上下分割閱讀 | 「Vertical Reading Pane」/「Two Panel Vertical」 | `workspace-store.ts:132`；`app/internal_packages/thread-list/lib/thread-list-vertical.tsx:13-47`；`win32.js:73-86` |

- 切換方式：View 選單 radio（無預設快捷鍵）或偏好設定 Appearance 的「Apply Layout」；切換時先清除焦點與鍵盤游標（避免一開閱讀窗格就把信標成已讀），再 `popToRootSheet` [確認]（`workspace-store.ts:235-250`, `:252-273`；`preferences-appearance.tsx:164-180`）。
- 命名不一致：`split`（左右並排）在選單叫「Horizontal」，`splitVertical`（上下）叫「Vertical」，與 Outlook「右側／下方」的直覺相反 [確認＋判斷]。
- 若根 Sheet 不支援偏好模式，退回該 Sheet 第一個支援模式（例如 Drafts 只有 list）（`workspace-store.ts:281-290`）。

### 1.3 欄寬、最小視窗寬度與窄視窗 [確認]

| 欄位 | min / max（px） | 依據 |
|---|---|---|
| RootSidebar（帳號側欄） | 165 / 250（CSS 變數可覆寫） | `app/internal_packages/account-sidebar/lib/components/account-sidebar.tsx:22-25` |
| ThreadList | 100 / 3000 | `app/internal_packages/thread-list/lib/thread-list.tsx:43-46` |
| MessageList | 480 / 999999（成為彈性欄） | `app/internal_packages/message-list/lib/message-list.tsx:66-69` |
| MessageListSidebar（聯絡人面板） | 220 / 300 | `app/internal_packages/message-list/lib/sidebar-plugin-container.tsx:69-75` |

- 欄寬存於 `AppEnv.savedState.columnWidths[locationId]`；Calendar/Contacts/Preferences 的側欄與 RootSidebar 共用同一寬度鍵，切換區段時 toolbar 不跳動（`app/src/sheet.tsx:25-31`, `:158-161`；`app/src/app-env.ts:693-705`）。
- `splitVertical` 清單高度存於 `savedState.threadListVerticalHeight`（`app-env.ts:707-713`）。
- 視窗最小寬度＝目前可見欄 minWidth 總和；若目前視窗比它窄會被強制放大（`sheet.tsx:92-93`；`app-env.ts:459-467`）。split 模式含聯絡人面板時約 165+100+480+220＝965px [推論，依上表加總]。
- 窄視窗唯一的自適應：ThreadList 寬度 <540px 時改用「窄列」版型（item 高 85px），否則「寬列」表格版型（item 高 36px）（`thread-list.tsx:96-104`, `:256-269`）。
- `ResizableRegion` 只有滑鼠拖拉，無鍵盤調整寬度（程式碼中無 keydown 處理）[確認：`app/src/components/resizable-region.tsx` 全檔無鍵盤事件]。

### 1.4 側欄收合 [確認]

- 通用機制 `Actions.toggleWorkspaceLocationHidden(location)`，隱藏清單持久化於 `core.workspace.hiddenLocations`（`workspace-store.ts:121`, `:191-205`）。
- **實際只用在 MessageListSidebar（聯絡人面板）**：mode-switch 的「Show/Hide Sidebar」按鈕（list 模式在 Thread Sheet 右上；split 模式在 Threads Sheet 右上），且只有在已開啟討論串時才顯示（`app/internal_packages/mode-switch/lib/mode-toggle.tsx:53-66`；`mode-switch/lib/main.ts:21-30`）。
- split 系列模式在「沒有開啟任何討論串」時自動隱藏聯絡人面板（`workspace-store.ts:350-362`）。
- **帳號側欄（RootSidebar）無法收合或隱藏**，也沒有窄視窗自動摺疊 [確認：全專案 `toggleWorkspaceLocationHidden` 呼叫只有 mode-toggle]。

---

## 2. 帳號側欄（account-sidebar）

**結論：側欄是「標準區（統一/單帳號）＋每帳號使用者資料夾區」的樹，計數規則保守（預設只有 Inbox 顯示未讀），支援拖放收信、行內建立/重新命名、右鍵管理，但不能自訂排序或隱藏資料夾。**

### 2.1 結構 [確認]

| 區段 | 內容與排序 | 依據 |
|---|---|---|
| 頂部 | Account Switcher（下拉圖示）：選單列出「All Accounts」＋各帳號（勾選目前範圍，加速鍵 Ctrl+1..），再加「Add Account...」「Manage Accounts...」 | `app/internal_packages/account-sidebar/lib/components/account-switcher.tsx:13-39`；`account-commands.ts:26-71` |
| 標準區（單帳號） | Inbox, Unread, Starred, 其餘標準資料夾（排除 drafts、snoozed）…, Drafts；外掛項目（如 Snoozed）以 `insertAtTop` 插在第 3 位或附加在尾端 | `account-sidebar/lib/sidebar-section.ts:44-82` |
| 標準區（多帳號＝統一信箱「All Accounts」） | Inbox, Unread, Starred, Important, Sent, Archive/All, Spam, Trash, …, Drafts；每項有子項＝各帳號同角色資料夾 | `sidebar-section.ts:84-169` |
| 使用者分類區 | 每帳號一段；單帳號標題「Folders」或「Labels」（依 Inbox 是 Label 判斷 Gmail），多帳號時標題＝帳號名稱、可收合、左側色條＝帳號色 | `sidebar-section.ts:171-248`；`sidebar-store.ts:143-163` |
| 巢狀 | 依路徑分隔字元（`subcategorySplitRegex`）建樹，子項顯示名稱去掉父路徑前綴 | `sidebar-section.ts:187-215` |
| 標準角色 | inbox, important, snoozed, sent, drafts, all, spam, archive, trash；隱藏角色（不出現在使用者區/標籤列）sent, drafts, all, archive, starred, important, snoozed, `[Mailspring]` | `app/src/flux/models/category.ts:17-40` |
| 帳號範圍 | `sidebarAccountIds` 存於 savedState，順序跟隨帳號偏好排序 | `app/src/flux/stores/focused-perspective-store.ts:45-57` |

### 2.2 計數、收合、選取 [確認]

- 未讀數：只有 Inbox 一律顯示；其他分類需開啟 `core.workspace.showUnreadForAllCategories`（預設 false）。Inbox 徽章用 Alt 樣式（`sidebar-item.ts:28-34`, `:293-296`；`config-schema.ts:81-85`）。Drafts 的「數字」實為寄送中/外寄匣筆數（`app/src/mailbox-perspective.ts:267-273`），同樣受上述規則限制。
- 收合狀態存 `savedState.sidebarKeysCollapsed`：項目預設**收合**、區段預設**展開**（`sidebar-item.ts:39-52`；`sidebar-section.ts:21-34`）。
- 點選項目＝`Actions.focusMailboxPerspective`；若該視角屬於別的根 Sheet（如 Drafts）會切換根 Sheet（`sidebar-item.ts:349-351`；`focused-perspective-store.ts:193-200`）。
- 鍵盤：tree 角色，↑↓ 移動、→ 展開/進子項、← 收合/回父項、Home/End、Enter/Space 選取（`app/src/components/outline-view.tsx:258-351`）；焦點在 tree 內時全域方向鍵快捷鍵被抑制（`app/src/keymap-manager.ts:93-104`）。

### 2.3 拖放 [確認]

- 接受 `ThreadsDragType`；拖到目前所在視角不接受；以 dataTransfer type 編碼帳號 ID 判斷能否跨帳號接收；放下呼叫 `perspective.receiveThreadIds`（`sidebar-item.ts:319-347`）。
- 拖曳懸停 650ms 自動展開收合中的項目或區段（`outline-view-item.tsx:195-205`；`outline-view.tsx:132-139`）。
- 視角接收語意：Starred＝加星號、Unread＝標未讀（加上移動）、Search 結果不可接收（`mailbox-perspective.ts:313-322`, `:605-617`；`app/internal_packages/thread-search/lib/search-mailbox-perspective.tsx:76-78`）。

### 2.4 右鍵選單與分類管理 [確認]

右鍵與「•••」按鈕（僅可編輯項目顯示）開同一個原生選單，分三組（`app/src/components/outline-view-item.tsx:173-182`, `:271-329`, `:386-396`）：

| 群組 | 項目 | 條件 / 行為 | 依據 |
|---|---|---|---|
| 內容 | Mark All as Read | 有分類的項目；查 DB 全部未讀討論串，可 Undo | `sidebar-item.ts:173-203`, `:374-376` |
| 組織 | New Subfolder.../New Sublabel... | 可編輯項目；展開並插入行內輸入框；子路徑分隔字元由既有路徑前綴推測（`.` `/` `\`，預設 `/`） | `outline-view-item.tsx:234-250`；`sidebar-item.ts:205-248` |
| 組織 | Rename <Folder/Label> | 雙擊或選單進入行內編輯；Enter 送出、Esc/失焦取消；只改最後一段名稱 | `outline-view-item.tsx:215-232`, `:257-269`；`sidebar-item.ts:250-285` |
| 組織 | Delete <Folder/Label> | 原生確認對話框「無法復原」；`DestroyCategoryTask`（不可 Undo） | `sidebar-item.ts:54-83` |
| 匯出 | Export folder as .eml files... / as .mbox file... | 非 drafts/starred/unread；mbox 同目的檔不可並行 | `sidebar-item.ts:85-171`, `:370-373` |

- 區段標題的「＋」建立頂層分類（行內輸入「Create new item」）（`outline-view.tsx:117-192`；`sidebar-section.ts:244-246`）。
- 標準資料夾 `editable:false, deletable:false`（`sidebar-section.ts:54-56`, `:118-123`）。
- **不支援**：自訂資料夾排序、隱藏資料夾、我的最愛/釘選 [確認：無相關程式碼]。

---

## 3. 郵件清單（thread-list）

**結論：清單是虛擬化的 `MultiselectList`（固定列高、只渲染可見範圍±2 列），同一套資料有寬/窄兩種列版型；選取模型在 list 與 split 模式下語意不同（游標 vs 焦點），這是 Legacy 最複雜也最容易讓人困惑的地方。**

### 3.1 每列資訊 [確認]

| 元素 | 規則 | 依據 |
|---|---|---|
| 參與者摘要 | 取非草稿訊息的 `from`；若全部訊息都是我寄的改取 `to`；連續同人合併；>3 人時顯示「第一位 ... 倒數兩位」；多人時用精簡名（`core.reading.detailedNames`=false）；有未讀訊息的人名粗體；訊息數 >1 附「(N)」；左側帳號色條 | `app/internal_packages/thread-list/lib/thread-list-participants.tsx:6-82`, `:121-146`, `:156` |
| 主旨 | 空白顯示「(No Subject)」；emoji 包 span | `thread-list-columns.tsx:29-51` |
| Snippet | 取最後一則有 snippet 的訊息 | `thread-list-columns.tsx:53-62` |
| 時間 | 在 Sent 視角用最後寄出時間，其他用最後收到時間；今天顯示時:分、5 天內「週X 時:分」、一年內「月 日」、更早加年；`core.workspace.use24HourClock` | `thread-list-columns.tsx:19-25`；`app/src/date-utils.ts:525-555` |
| 狀態圖示（單一槽） | 優先序：外掛 class → 已加星號 → 未讀（藍點） → 我最後回覆/轉寄（回覆/轉寄箭頭）→ 無；hover 顯示星號；點擊切換星號 | `thread-list-icon.tsx:13-80` |
| 重要標記 | Gmail Important（`core.workspace.showImportant` 預設 true），任一帳號支援就顯示欄位 | `app/src/components/mail-important-icon.tsx:17`, `:40-66` |
| 附件 | 有「應顯示圖示」的附件才畫迴紋針（排除內嵌圖） | `thread-list-columns.tsx:115-119` |
| 草稿 | 討論串含草稿顯示鉛筆圖示 | `thread-list-columns.tsx:90-101` |
| 標籤 | 僅 Gmail（`usesLabels`）；排除隱藏角色、目前所在分類、spam/trash；外掛可注入（如 Snoozed 標籤） | `app/src/components/mail-label-set.tsx:39-77` |
| 外掛圖示 | `ThreadListIcon` 角色（開信追蹤、Personal Level 等） | `thread-list-columns.tsx:74-81` |
| ARIA | 「未讀, 參與者, 主旨, 時間, N messages, has attachment, starred」 | `thread-list-aria-utils.ts:1-30` |

### 3.2 寬／窄兩種列版型 [確認]

| 版型 | 欄位 | 依據 |
|---|---|---|
| 寬（≥540px） | [list 模式才有勾選框] │ ★圖示＋重要＋外掛圖示 │ 參與者（200px）│ 標籤＋主旨＋snippet＋附件（flex 4）│ 時間 │ Hover 快速動作 | `thread-list-columns.tsx:64-170`, `:246`；`app/src/components/multiselect-list.tsx:97-100` |
| 窄（<540px） | 左圖示欄（狀態、外掛圖示最多 1 個、重要）＋三行：參與者/鉛筆/附件/時間；主旨；snippet＋標籤 | `thread-list-columns.tsx:172-245` |

**窄版型沒有 Hover 快速動作欄**（`Narrow = [cNarrow]`）（`thread-list-columns.tsx:245`）。

### 3.3 選取模型 [確認]

| 互動 | list 模式（`MultiselectListInteractionHandler`） | split 系列（`MultiselectSplitInteractionHandler`） |
|---|---|---|
| 單擊 | `onFocusItem` → 推入 Thread Sheet 開信 | 設焦點（右側顯示）並清空選取 |
| Ctrl+單擊 | 切換選取，移動鍵盤游標 | 先把焦點轉成選取，再切換 |
| Shift+單擊 | `expandTo` 範圍選取 | 同左（先轉換焦點） |
| 勾選框 | 顯示（Ctrl 語意，Shift 範圍） | 不顯示 |
| ↑↓ | 根 Sheet：移動**鍵盤游標**；在 Thread Sheet：直接切換開啟的信 | 無選取時移動**焦點**（即開信）；有選取時移動游標 |
| Shift+↑↓ | 游標移動並 `walk` 擴選 | 先轉換焦點再擴選 |
| Enter | 開啟游標所在 | 無作用 |
| x（Gmail） | 切換游標所在列的選取 | 只做一致性檢查 |
| 一致性 | — | 有選取時焦點清空；選取剩 1 筆時自動轉回焦點 |
| 依據 | `app/src/components/multiselect-list-interaction-handler.ts:37-95` | `app/src/components/multiselect-split-interaction-handler.ts:36-118` |

- 樣式 class：`selected`、`next-is-selected`、`focused`（split）、`keyboard-cursor`（list 永遠顯示；split 只在多選時）（`multiselect-list.tsx:199-216`）。
- 雙擊列＝彈出獨立討論串視窗（`thread-list.tsx:133`）。
- 移除後自動前進：焦點/游標所在列被移出清單時，前進到相鄰列；若上一列未讀或已到底則往上（`thread-list-store.ts:61-119`）。
- 右鍵或拖曳時，若點到的列在選取中則作用於整個選取，否則只作用該列（`multiselect-list.tsx:362-376`）。

### 3.4 快速動作、滑動、拖放 [確認]

| 功能 | 細節 | 依據 |
|---|---|---|
| Hover 快速動作 | Trash（可移到 trash 時）、Archive（可封存時），外掛注入 Snooze；寬版型才有 | `thread-list-quick-actions.tsx:13-84`；`thread-list-columns.tsx:150-170`；`app/internal_packages/thread-snooze/lib/main.ts:19` |
| 右滑 | 執行該視角的「移除」任務（封存/移到資料夾/取消星號…），class 依任務類型；`core.reading.swipeDisabled` 可關閉 | `thread-list.tsx:152-191` |
| 左滑 | 僅 Inbox 且 thread-snooze 啟用時：開 Snooze 彈出面板 | `thread-list.tsx:195-214` |
| 手勢來源 | 觸控板水平滾輪（|X|>|Y|）與觸控；觸發距離 110px | `app/src/components/swipe-container.tsx:149-158`, `:177-207` |
| 移除目的地 | 依帳號偏好封存或垃圾桶（`core.reading.backspaceDelete`，預設 false＝封存）；在 Archive 視角移到垃圾桶；在 Spam/Trash 視角「移除」無作用 | `app/src/flux/models/account.ts:244`；`mailbox-perspective.ts:551-589` |
| 拖曳 | 多列拖曳產生「N threads」拖曳圖；可拖到側欄分類；閱讀區主旨也可拖曳 | `thread-list.tsx:237-252`；`message-list.tsx:507-517` |

### 3.5 批次工具列與狀態畫面 [確認]

- list 模式：有選取時，ThreadList toolbar 被「選取列」覆蓋：動作按鈕＋「N threads selected」＋「Clear Selection」（`thread-list-toolbar.tsx:22-27`；`app/src/components/multiselect-toolbar.tsx:20-48`）。搜尋列因此被遮住，`core:focus-search` 會先取消全選（`thread-search-bar.tsx:346-354`）。
- split 模式：動作按鈕在 MessageList toolbar，作用對象＝焦點討論串，否則＝選取（`message-list-toolbar.tsx:7-21`）；多選時閱讀區顯示「卡片堆疊＋N Selected Messages＋Clear Selection」（`selected-items-stack.tsx:28-70`）。
- 動作按鈕群（順序）：Move 群（Archive、Spam/Not Spam、隱藏的移除命令、Trash）、Category 群（Move to Folder、Apply Label）、Flag 群（Star、隱藏的 Important 命令、Mark Read/Unread），外掛加 Snooze、Send Reminders、Share、View on GitHub（`thread-toolbar-buttons.tsx:450-477`；`category-picker/lib/toolbar-category-picker.tsx:55-93`）。
- list 模式 Thread Sheet 另有 上一封/下一封 箭頭（到頭尾時 disabled）（`thread-toolbar-buttons.tsx:479-520`；`thread-list/lib/main.ts:46-54`）。
- 空狀態：Inbox 為「Hooray! You’re done.」＋每日輪替 5 種 Inbox Zero 動畫（iframe）；其他視角顯示角色圖示＋視角 `emptyMessage()`；同步中改顯示「Loading Messages… Show Progress」（`app/src/components/empty-list-state.tsx:14`, `:89-98`, `:176-200`；`syncing-list-state.tsx`）。
- 有資料但仍同步中：清單底部 footer「Looking for more messages… Show Progress」（`thread-list.tsx:86-94`）。
- Trash/Spam 視角頂部條：「Showing N threads with deleted messages」＋「Empty trash now」（`thread-list-empty-folder-bar.tsx:37-89`）。
- 捲動提示：拖拉捲軸時顯示該位置的日期（`thread-list-scroll-tooltip.tsx:6-17`）。

### 3.6 分頁 / 虛擬化 [確認]

- `ListTabular` 依 `scrollTop / itemHeight` 算可見範圍，前後多渲染 2 列，並把範圍回報資料來源 `setRetainedRange` → `QuerySubscription.replaceRange`（視窗化查詢，非分頁按鈕）（`app/src/components/list-tabular.tsx:254-263`, `:306-340`）。
- 每個討論串再訂閱其訊息（取得參與者、草稿、snippet），新增討論串時一次批次查訊息（`thread-list-data-source.ts:22-90`）。
- 被移除的列播 125ms 覆蓋動畫；一次移除 >8 列則不播（`list-tabular.tsx:356-390`）。

### 3.7 右鍵選單全項目 [確認]（`app/internal_packages/thread-list/lib/thread-list-context-menu.ts:58-94`）

| 順序 | 項目 | 條件 |
|---|---|---|
| 1 | Search for <對方 email> | 單一討論串 |
| 2 | Search for <主旨前 35 字> | 單一討論串（送出 `subject:"..."`） |
| — | 分隔線 | |
| 3 | Reply / 4 Reply All / 5 Forward / 6 Forward as Attachment | 單一討論串；Reply All 需最後一封可回覆全部；皆以**彈出視窗**撰寫 |
| — | 分隔線 | |
| 7 | Archive | 可封存時 |
| 8 | Mark as Read / Unread | 全部已讀時顯示 Unread |
| 9 | Star / Remove Star(s) | |
| — | 分隔線 | |
| 10 | Trash | 可移到垃圾桶時 |
| 11 | Mark as Spam / Not Spam | 全部在 spam 時顯示 Not Spam |
| — | 分隔線 | |
| 12 | Copy mailbox permalink | 單一討論串 |
| — | 分隔線 | |
| 13 | Save as .eml... / Save N threads as .eml... | 多筆時選資料夾 |

---

## 4. 閱讀區（message-list）

**結論：討論串以「最新/未讀/草稿展開，其餘摺疊，連續 ≥3 封再壓成『N older messages』」呈現；訊息內容在 sandbox iframe，引文預設摺疊、遠端圖片依設定與白名單控制；動作分散在訊息標頭下拉、「⋯」選單與主旨列圖示。**

### 4.1 討論串呈現規則 [確認]

| 規則 | 細節 | 依據 |
|---|---|---|
| 預設展開 | 所有未讀訊息、最後一則草稿、最後一則訊息 | `app/src/flux/stores/message-store.ts:332-349` |
| 最新一則 | 不能被摺疊 | `app/internal_packages/message-list/lib/message-item.tsx:99-104` |
| 摺疊群組 | 第一封永不壓縮；連續 ≥3 封摺疊訊息壓成「N older messages」條（點擊全部展開）；換討論串時重設 | `message-list.tsx:74`, `:394-442`, `:564-597`, `:483-492` |
| 全部展開/收合 | 主旨列圖示或 `message-list:toggle-expanded`；收合時保留最後一封 | `message-store.ts:241-249`；`subject-line-icons.tsx:78-100` |
| 隱藏訊息 | 全部副本都在 spam/trash 的訊息預設隱藏；頂部提示「N messages ... hidden」＋「Show all messages」（在 spam/trash 視角則反向） | `message-store.ts:35-50`；`message-list-hidden-messages-toggle.tsx:33-69` |
| 排序 | `core.reading.descendingOrderMessageList`（預設 false）反轉；草稿排在其回覆的訊息後 | `message-list.tsx:325-328`；`message-store.ts:351-364` |
| 摺疊列 | 寄件者（精簡名）、snippet、草稿鉛筆、時間、附件圖示 | `message-item.tsx:308-345` |
| 引文 | 非轉寄訊息預設移除引文（整封都是引文則保留），底部「•••」切換；純文字訊息不處理 | `message-item-body.tsx:65-71`, `:23-40`；`email-frame.tsx:106-111` |
| 過長訊息 | 被截斷時顯示「[Message Clipped - Show All]」，另開視窗顯示完整內容 | `message-item-body.tsx:108-133`, `:207` |
| 回覆區 | 最後一封非草稿下方「Write a reply…」（按住 Alt 變「plain text reply」）；依 `core.sending.defaultReplyType`（預設 reply-all）決定類型 | `message-list.tsx:380-388`, `:214-225`, `:661-716`；`config-schema.ts:327-333` |
| 寬度 | `core.reading.restrictMaxWidth` 限制閱讀寬度 | `message-list.tsx:617`；`email-frame.tsx:151-153` |
| 深色郵件 | 主旨列燈泡切換 `core.reading.emailRenderMode`（light/dark），iframe 依主題設定 color-scheme | `subject-line-icons.tsx:17-76`；`email-frame.tsx:31-35` |

### 4.2 訊息標頭與寄件/收件細節 [確認]

- 標頭：From（精簡）、To（To+Cc+Bcc 合併，超過 5 人顯示「and N more」）、時間（短格式，tooltip 完整時間；詳細模式中等格式）、外掛狀態（如開信追蹤）、MessageControls（`message-item.tsx:180-231`；`message-participants.tsx:7`, `:35-55`, `:178-202`；`message-timestamp.tsx:10-17`）。
- 詳細標頭：點收件人摘要或左側三角形展開，顯示 From/Reply-To（排除與 From 相同者）/To/Cc/Bcc 完整「名稱 <email>」、Subject、Folder chips；預設值 `core.reading.detailedHeaders`=false（`message-item.tsx:56`, `:78-89`, `:233-306`；`message-participants.tsx:148-176`）。
- 點擊名稱/地址會全選該文字方便複製；聯絡人右鍵：「Copy "email"」（有選取時改為 Copy）、「Email <名稱>」（`message-participants.tsx:57-87`）。
- **訊息標頭沒有寄件者頭像**；頭像只出現在聯絡人面板（`ContactProfilePhoto` 僅被 participant-profile 與 contacts 使用）[確認：grep 結果]。

### 4.3 訊息層級動作 [確認]

| 位置 | 項目 | 依據 |
|---|---|---|
| 主按鈕＋下拉（ButtonDropdown） | 主按鈕＝預設回覆類型；下拉：其餘回覆類型、Forward、Show Original（不能回覆全部時只有 Reply/Forward/Show Original） | `message-controls.tsx:25-73`, `:216-226` |
| 「⋯」選單 | Log Data（開發用）、Show Original、Copy Debug Info to Clipboard、—、Download as .eml、外掛 `MessageActionMenuItem`（內建無註冊者） | `message-controls.tsx:119-155` |
| Show Original | 下載 RFC822 到暫存檔，另開 800×600 視窗（停用 JS） | `message-controls.tsx:157-195` |
| 主旨列圖示 | Expand/Collapse All（>1 封時）、Print Thread、深色模式切換、Popout（主視窗）/Pop in（彈出視窗） | `subject-line-icons.tsx:78-155` |
| 主旨 | 可拖曳（同清單拖曳格式）；有選取時右鍵 Copy；Gmail 標籤可在此移除 | `message-list.tsx:519-562` |
| 郵件內容右鍵 | 依目標：mailto 連結→Compose New Message / Copy Email Address；連結→Open Link / Copy Link Address；圖片→Save Image... / Copy Image；文字→Copy / Search Google for '...' | `app/src/components/evented-iframe.tsx:327-481` |

### 4.4 附件 [確認]

- 非圖片附件以卡片列出，圖片附件以縮圖卡片；內嵌（cid）且已出現在內文的檔案不列出；>1 個檔案時顯示「N attachments – Download All」（`message-item.tsx:114-164`；`app/internal_packages/attachments/lib/message-attachments.tsx:58-67`）。
- 操作：雙擊開啟、動作圖示另存、Space 或預覽圖示「快速預覽」、右鍵（Open / Preview / Save Into... / Remove〔撰寫時〕）、可拖曳到桌面；下載中顯示進度條（`app/src/components/attachment-items.tsx:19-50`, `:53-75`, `:140-178`, `:205-250`）。
- 縮圖預覽：`core.attachments.displayFilePreview`（預設 true）；下載後開資料夾：`core.attachments.openFolderAfterDownload`（預設 false）（`config-schema.ts:126-139`）。
- 快速預覽（quickpreview）：獨立視窗＋嚴格 CSP；跨平台策略 pdf.js（pdf）、mammoth（docx）、snarkdown（md）、xlsx（試算表類）、prism（程式碼/文字）；縮圖產生逾時 5 秒、檔案上限 5MB；macOS 才用 Quick Look（`app/src/quickpreview/index.ts:23-119`）。

### 4.5 遠端圖片政策 [確認]

- `core.reading.autoloadImages` 預設 **true**；但位於 Spam 的訊息一律封鎖（`app/internal_packages/message-autoload-images/lib/autoload-images-store.ts:43-60`；`config-schema.ts:156-160`）。
- 封鎖時內文頂端條：「Show Images」（僅此封）｜「Always show images from <寄件者>」（寫入設定目錄的 `autoload-images-whitelist.txt`）（`autoload-images-header.tsx:52-61`；`autoload-images-store.ts:10`, `:95-107`）。
- 判斷範圍含 `src/background/srcset/@import url()` 與 `<link>` 標籤（`autoload-images-store.ts:25-41`）。另有 remove-tracking-pixels、phishing-detection 套件 [未確認其 UI 細節]。

### 4.6 聯絡人面板（MessageListSidebar）[確認]

- 頂部「面板切換」分頁：預設「Participants」，外掛可註冊 `MessageListSidebar:Panel`（Calendar 事件面板、Views）；選擇記在 `core.messageListSidebar.panel`；面板可「暫時宣告」為作用中（`sidebar-panels.tsx:5-34`, `:68-85`）。
- Participants 面板：下拉選擇討論串中的聯絡人（`sidebar-participant-picker.tsx:48-81`）→ 聯絡人卡片（`MessageListSidebar:ContactCard`）：
  - Participant Profile：Pro 功能，停留 2 秒才查詢 Mailspring identity API（`/api/info-for-email-v2`），結果 localStorage 快取 200 筆；顯示頭像、姓名、職稱、地點、社群連結、公司資訊；非 Pro 顯示「Try it Now」試用（`sidebar-participant-profile.tsx:214-305`；`participant-profile-data-source.ts:4-6`, `:34-37`）。
  - Related Threads：停留 1 秒後本機搜尋 `from:<email>` 前 25 筆，預設顯示 3 筆、可「Show more」，點擊切換焦點（`sidebar-related-threads.tsx:48-125`）。
  - GitHub 卡片：以 email 查 GitHub 使用者與 repo（`github-contact-card/lib/github-user-store.ts:64-80`）。

### 4.7 列印、彈出、鍵盤、標已讀 [確認]

- 列印：取主視窗樣式與各訊息 iframe HTML，產生暫存 HTML 開列印視窗（含「Print」「Save as PDF」「Close」按鈕；摺疊訊息不會列印並提示）（`app/internal_packages/print/lib/printer.ts:7-37`；`print-window.ts:43-55`, `:92-123`；`print/static/print.js:74-85`）。
- 彈出：`thread-popout` 視窗（windowKey `thread-<id>` 避免重複），帶入目前視角以正確隱藏訊息；彈出後主視窗 list 模式返回清單（`message-store.ts:384-395`；`message-list.tsx:244-252`；`message-list/lib/main.tsx:35-51`）。
- 鍵盤：訊息列表為 roving tabindex 的 `role=list`，↑↓ 移動、Enter/Space 展開/收合或展開壓縮群組；PgUp/PgDn/Space 捲動閱讀區（`message-list.tsx:266-314`, `:125-126`）。
- 標已讀時機：焦點切換以 100ms 前後緣 debounce 載入；訊息載入完成後依 `core.reading.markAsReadDelay`（0／500〔預設〕／2000／-1＝手動）延遲，若仍是同一討論串才標已讀；此動作 `canBeUndone:false`（不出 Undo toast）（`message-store.ts:162-205`, `:212-239`；`config-schema.ts:144-155`）。

---

## 5. 搜尋

**結論：搜尋是「Gmail 風格查詢語法 → AST → 本機 FTS5／遠端 IMAP 或 X-GM-RAW」的雙軌設計；遠端只用來把更多內文下載進本機索引，結果永遠由本機查詢產生，最多 1000 筆。**

### 5.1 搜尋列互動 [確認]

- 位置：ThreadList toolbar（所有模式）（`app/internal_packages/thread-search/lib/main.tsx:25-29`）。
- Placeholder：單帳號「Search <帳號>」、多帳號「Search all mailboxes」、非 Inbox 視角「Search <視角名>」（`thread-search-bar.tsx:317-328`）。
- 聚焦時自動預填目前視角範圍：Starred→`is:starred `、Unread→`is:unread in:inbox `、Inbox→空、其他→`in:<role 或 "路徑">`（多分類用 OR）；失焦且未修改則清空（`thread-search-bar.tsx:81-105`, `:191-204`）。
- 建議清單（combobox/listbox）：
  - 空字串：顯示所有 token 提示（from/to/in/before/since/is/has/subject），底部「Pro tip… Learn more」（`search-bar-util.ts:67-131`；`thread-search-bar.tsx:403-420`）。
  - 正在輸入 token：補完 token；token 完整後提示值：from/to＝聯絡人（前 5 位）、in＝分類顯示名（依角色排序，最多 8）、before/since＝`yesterday`/`2 days ago`/`last week`/`last month`/`>=2018/05/31`、is＝unread/starred、has＝attachment（`search-bar-util.ts:44-129`）。
  - 自由文字 >2 字：聯絡人＋主旨相符討論串（排除 trash/spam，最多 10），依相符位置排序；選主旨建議在非 list 模式會直接開該討論串（`thread-search-bar.tsx:153-182`, `:271-273`；`search-bar-util.ts:29-42`）。
- 鍵盤：↑↓ 選建議、Enter 選建議或送出、Esc 清除；送出後失焦（`thread-search-bar.tsx:206-235`, `:300-315`）。
- Token 只是視覺高亮（contenteditable 疊層），不是可刪除的 chip（`tokenizing-contenteditable.tsx:83-109`）。
- 送出＝建立 `SearchMailboxPerspective` 取代目前視角；清空時回到搜尋前視角（`search-store.ts:52-73`）。搜尋中搜尋圖示變 spinner（`thread-search-bar.tsx:357-366`）。

### 5.2 查詢語法全集與 backend 差異

語法依 `app/src/services/search/search-query-parser.ts:150-182, 301-356`；本機 `search-query-backend-local.ts`；遠端 `search-query-backend-remote.ts`。

| 語法 | 說明 | 本機（SQLite FTS5） | 遠端 IMAP（非 Gmail） | 遠端 Gmail（X-GM-RAW） |
|---|---|---|---|---|
| `word` / `"phrase"` | 一般字詞 | `"text"*` 前綴比對全文（`local:130-133`） | `OR(from,to,cc,subject,body)`（`remote:79-92`） | 原字詞（必要時加引號）（`remote:172-174`） |
| `from:x` | 寄件者 | 部分值：`from_ : "x"*`；完整地址：FTS 縮小範圍＋Message 欄位精確比對（`local:115-118`, `:300-322`） | `from` | `from:` |
| `to:x` | 收件者（含 Cc/Bcc） | 同上用 `to_` 欄 | `to` | `to:` |
| `subject:x` | 主旨 | `subject : "x"*` | `subject` | `subject:` |
| `field:(a OR b)` | 欄位群組 | 展開為 `field:a OR field:b`（`parser:239-299`） | 同 | 同 |
| `in:x` | 分類（角色/完整路徑/顯示名，不分大小寫） | 子查詢 Folder/Label（`local:339-354`） | 僅頂層 AND 的 `in:` 可轉為資料夾範圍；在 OR/NOT 內→不送遠端（`remote:122-125`, `:317-357`） | 角色→`in:inbox` 等；使用者標籤→`label:"名稱"`；名稱含括號或不存在→不送遠端（`remote:128-137`, `:202-224`） |
| `is:unread` / `is:read` | 未讀/已讀 | `unread > 0` / `= 0`（討論串層級）（`local:356-358`） | `unread`；`is:read`→不送遠端（`remote:93-98`） | `is:unread`；`is:read` 不送 |
| `is:starred` / `is:unstarred` | 星號 | `starred > 0` / `= 0` | `flagged`；`is:unstarred` 不送 | `is:starred`；`is:unstarred` 不送 |
| `has:attachment(s)` | 有附件 | 以 `data NOT LIKE '%"attachmentCount":0%'` 繞道（`local:364-368`） | **不支援**→不送遠端（`remote:105-111`） | `has:attachment` |
| `since:` / `after:` | 之後 | chrono 解析自然語言，比較 `lastMessageReceivedTimestamp`；無法解析→忽略此條件（`local:370-380`） | `since YYYY-MM-DD`（日精度） | `after:<epoch>` |
| `before:` | 之前 | 同上（`<`） | **不送遠端**（討論串層級語意） | 不送遠端 |
| `AND`（或空白） | 且 | 隱式 AND（`parser:371-397`, `:414-439`） | `and` | 空白 |
| `OR` | 或 | `OR` | `or` | `OR` |
| `NOT` | 非（二元：`a NOT b`） | `(a AND NOT b)` | 只允許「排除 trash/spam」的 NOT，其他 NOT→整個查詢不送遠端（`remote:243-265`, `:290-292`） | 同左；`-(...)` |
| `( )` | 群組 | 支援 | — | — |

- 已知解析缺陷：`is:unread NOT hello AND in:inbox` 會被解析成 `is:unread (NOT hello AND in:inbox)`（程式註解自承）（`search-query-parser.ts:398-407`）。`NOT` 只能接在左運算元之後，不支援前置 `-word` [確認：parser 無 `-` 處理]。
- 不支援：`cc:`、`bcc:`、`label:`、`is:important`、`larger:`、`filename:` 等 Gmail 語法 [確認：reserved 清單 `parser:56-76`]。
- 解析失敗時退回 `dbQuery.search(raw)` 全文搜尋，且不送遠端（`search-query-subscription.ts:45-75`, `:81-84`）。

### 5.3 本機 FTS 組裝 [確認]

1. `MatchCompatibleQueryCondenser` 把可用 MATCH 表達的子樹（from/to/subject/generic/AND/OR/NOT 組合）合併成單一 `MatchQueryExpression`；`in:`/`is:`/`has:`/日期保留為結構化條件；Thread 搜尋時完整地址的 from/to 另行處理（`search-query-backend-local.ts:165-255`, `:392-408`）。
2. 同運算子鏈攤平，避免 FTS5 約 40 層巢狀括號溢位（`local:30-48`）。
3. `StructuredSearchQueryVisitor` 產生 SQL WHERE：MATCH 子查詢 `Thread.id IN (SELECT content_id FROM ThreadSearch WHERE ThreadSearch MATCH '...')`（`local:382-389`）。
4. 查詢在背景執行，依最後收信時間遞減，**上限 1000 筆**；單帳號時加 accountId 條件（`search-query-subscription.ts:59-75`）。

### 5.4 遠端搜尋 [確認]

- 對每個「同步程序正在執行」的帳號送 `search-remote`（含 `criteria` 或 `gmailRaw`、`folderIds`、`fetchLimit: 500`）；同步引擎下載符合訊息內文進本機索引，觸發本機查詢重跑（`search-query-subscription.ts:17-19`, `:77-114`）。
- Gmail 預設搜尋 All Mail；查詢明確要求 trash/spam 時才加入這些資料夾（`remote:306-315`）。
- 「搜尋中」指示要等本機結果到齊且所有遠端回報完成；同步程序結束視為已回答；取消時送 `search-remote-cancel`（`search-query-subscription.ts:121-166`, `:195-210`）。
- 外掛可透過 `SearchBarResults` 角色加入討論串 ID（內建無註冊者）（`search-query-subscription.ts:181-193`）。

### 5.5 搜尋結果與一般清單差異 [確認]

| 項目 | 搜尋結果 | 依據 |
|---|---|---|
| 範圍 | 未明確 `in:trash/spam` 時自動加 `NOT (in:trash OR in:spam)` | `search-mailbox-perspective.tsx:56-74` |
| 空狀態 | 「No search results」＋「Search messages in trash and spam」按鈕 | `search-mailbox-perspective.tsx:33-54` |
| 拖放 | 不可接收拖入 | `:76-78` |
| 移除 | 依帳號偏好封存或垃圾桶，不限定來源資料夾 | `:84-95` |
| 筆數 | 最多 1000，`replaceRange` 未實作（TODO） | `search-query-subscription.ts:41-43`, `:69-72` |
| 名稱 | 「Searching <原視角>」 | `search-mailbox-perspective.tsx:30` |

### 5.6 信內尋找（Find in Thread）[確認]

- `core:find-in-thread` 開啟閱讀區頂部尋找列，若有摺疊訊息先全部展開；即時搜尋（≥2 字元），最多 999 筆；顯示「x of y」；Enter 下一筆、Shift+Enter 上一筆、Esc 關閉；捲軸上有命中刻度（`app/internal_packages/message-list/lib/find-in-thread.tsx:40-99`；`app/src/searchable-components/search-constants.ts`；`app/src/flux/stores/searchable-component-store.ts:87-139`；`message-list.tsx:624`）。
- 同時搜尋一般 DOM 與郵件 iframe（`searchable-component-store.ts:96-114`）。

---

## 6. 命令、快捷鍵與選單

**結論：命令是 DOM CustomEvent，由 `document.activeElement` 冒泡分派；絕大多數郵件命令「只在對應按鈕/元件掛載時」才註冊，所以快捷鍵是否有效取決於畫面狀態。預設 keymap 範本為 Gmail（單鍵快捷鍵預設開啟），且有一批範本綁定沒有任何實作。**

### 6.1 機制 [確認]

| 機制 | 說明 | 依據 |
|---|---|---|
| 分派 | `CommandRegistry.dispatch` 對 `document.activeElement` 發 bubbling CustomEvent | `app/src/registries/command-registry.ts:60-63` |
| 註冊 | `AppEnv.commands.add(element, name, cb)`；選單項目是否 enabled＝該命令有無 listener | `command-registry.ts:11-49`；`app/src/menu-manager.ts:79-101` |
| `application:*` | 由 renderer 轉送主程序（ipc `command`） | `app/src/keymap-manager.ts:312-318` |
| 掛載期註冊 | `KeyCommandsRegion.globalHandlers`、`BindGlobalCommands` 都註冊在 `document.body`，元件卸載即移除 | `app/src/components/key-commands-region.tsx:173-180`；`bind-global-commands.ts:20-60` |
| 圖層 | base（累加）→ template（取代該命令所有 base 綁定）→ package（累加）→ 使用者 `keymap.json`（取代） | `keymap-manager.ts:27-36`, `:323-347`；`app/keymaps/README.m` |
| 單鍵開關 | `core.keymapSingleKeys`（預設 true）；關閉時移除「無 Ctrl/Alt/Cmd 的字元鍵」綁定（WCAG 2.1.4） | `keymap-manager.ts:15-25`, `:348-354`；`config-schema.ts:118-125` |
| 文字輸入保護 | 在 input/textarea/contenteditable/撰寫器內，單鍵與 Ctrl+A/X/C/V/←/→ 不觸發；webview 內全部不觸發；tree 內方向鍵不觸發 | `keymap-manager.ts:53-106` |
| 選單加速鍵 | 只顯示含修飾鍵或 F 鍵的單一按鍵組合 | `menu-manager.ts:125-148` |
| 範本選擇 | `core.keymapTemplate` 預設 `Gmail`；可選 Gmail / Outlook / Apple Mail / Inbox by Gmail | `config-schema.ts:118-121`；`app/keymaps/templates/` |

作用域代號：**App**＝主程序；**Win**＝常駐 document.body；**M:元件**＝元件掛載時才有效；**✗**＝有綁定但無實作。

### 6.2 完整命令表（預設＝Windows＋Gmail 範本＋base＋套件）

| 命令 ID | 用途 | 預設 Windows 快捷鍵 | 無範本（僅 base） | 作用域／實作位置 |
|---|---|---|---|---|
| `core:undo` | 復原（文字框內為文字復原） | Ctrl+Z | 同 | Win `app/src/window-event-handler.ts:125-126` |
| `core:redo` | 重做 | Ctrl+Shift+Z, Ctrl+Y | 同 | Win `window-event-handler.ts:127-128` |
| `core:cut`/`copy`/`paste` | 剪下/複製/貼上 | Ctrl+X/C/V | 同 | Win `window-event-handler.ts:119-123` |
| `core:paste-and-match-style` | 純文字貼上 | Ctrl+Alt+Shift+V, Ctrl+Shift+V | 同 | Win `:124` |
| `core:select-all` | 全選（非文字框時轉為清單全選） | Ctrl+A | 同 | Win `:129-132` |
| `multiselect-list:select-all` | 清單全選 | Ctrl+A, `* a` | Ctrl+A | M:MultiselectList `app/src/components/multiselect-list.tsx:181` |
| `multiselect-list:deselect-all` | 取消全選 | `* n` | 無 | M:MultiselectList `:182` |
| `thread-list:select-read` / `-unread` / `-starred` / `-unstarred` | 依狀態選取（僅目前已載入範圍） | `* r` / `* u` / `* s` / `* t` | 無 | M:ThreadList `thread-list.tsx:127-130`, `:285-307` |
| `thread-list:mark-all-as-read` | 全部標為已讀（目前範圍） | 無（Edit 選單） | 無 | M:ThreadList `thread-list.tsx:131`, `:309-327` |
| `core:previous-item` / `core:next-item` | 上/下一個討論串 | ↑, K / ↓, J | ↑ / ↓ | M:MultiselectList `multiselect-list.tsx:174-175` |
| `core:select-up` / `core:select-down` | 擴選 | Shift+↑, Shift+K / Shift+↓, Shift+J | Shift+↑/↓ | M:MultiselectList `:176-177` |
| `core:select-item` | 切換選取 | X | 無 | M:MultiselectList `:173` |
| `core:focus-item` | 開啟（list 模式） | Enter, O | Enter | M:MultiselectList `:172` |
| `core:pop-sheet` | 返回清單／取消選取 | Esc, U | Esc | Win `workspace-store.ts:260`；M:MultiselectList `:180` |
| `core:list-page-up` / `-down` | 清單翻頁 | Shift+PgUp / Shift+PgDn | 同 | M:MultiselectList `:178-179` |
| `core:messages-page-up` / `-down` | 閱讀區翻頁 | PgUp, Shift+Space / PgDn, Space | 同 | M:MessageList `message-list.tsx:125-126` |
| `core:move-left` / `core:move-right` | 左右移動 | ← / → | 同 | 僅行事曆使用（`main-calendar/lib/core/mailspring-calendar.tsx:1614-1615`） |
| `core:select-left` / `core:select-right` | — | Shift+← / Shift+→ | 同 | [未確認] 郵件工作區無 handler |
| `navigation:go-to-inbox` | 前往收件匣 | `g i` | 無 | Win `focused-perspective-store.ts:61` |
| `navigation:go-to-unread` / `-starred` / `-sent` / `-drafts` / `-all` | 前往未讀/星號/寄件備份/草稿/所有郵件 | `g u` / `g s` / `g t` / `g d` / `g a` | 無 | Win `focused-perspective-store.ts:62-73` |
| `navigation:go-to-contacts` / `-tasks` / `-label` | — | `g c` / `g k` / `g l` | 無 | ✗（空函式 TODO `:74-76`） |
| `navigation:{list,split,splitVertical}-mode-{on,off}` | 切換版面 | 無（View 選單） | 無 | Win `workspace-store.ts:256-272` |
| `window:select-account-0..8` | 切換帳號範圍（0＝全部帳號，多帳號時） | Ctrl+1 … Ctrl+9 | 同 | Win `account-commands.ts:80-99` |
| `application:show-mail` | 郵件區段 | Ctrl+Shift+1, Ctrl+0 | 同 | App `app/src/browser/application.ts:475` |
| `application:show-calendar` / `-activity` / `-contacts` | 行事曆/活動/聯絡人 | Ctrl+Shift+2 / 3 / 4 | 同 | App `application.ts:481-491` |
| `application:new-message` | 新郵件 | C, D, Ctrl+N | **無** | App `application.ts:467` |
| `core:focus-search` | 聚焦搜尋 | `/` | **無** | M:ThreadSearchBar `thread-search-bar.tsx:346` |
| `core:find-in-thread` | 信內尋找 | Ctrl+F | **無** | M:FindInThread `find-in-thread.tsx:26` |
| `core:find-in-thread-next` / `-previous` | 下/上一筆 | Ctrl+G / Ctrl+Shift+G | 無 | M:FindInThread `:27-28` |
| `core:show-keybindings` | 開啟快捷鍵設定 | `?` | 同 | Win `app/src/flux/stores/preferences-ui-store.ts:62` |
| `application:open-help` | — | `?`（與上者同鍵） | 無 | ✗ |
| `application:more-actions` | — | `.` | 無 | ✗ |
| `core:focus-toolbar` | — | `,` | 無 | ✗ |
| `core:mute-conversation` | — | M | 無 | ✗ |
| `message-list:previous-message` / `next-message` | — | P / N | 無 | ✗ |
| `message-list:expand-all` / `collapse-all` | — | `;` / `:` | 無 | ✗ |
| `message-list:toggle-expanded` | 全部展開/收合 | 無（Thread 選單） | 無 | M:MessageList（>1 封）`message-list.tsx:129-131` |
| `core:reply` | 回覆 | R, Ctrl+R, Ctrl+Alt+R | **無** | M:MessageList `message-list.tsx:107-113` |
| `core:reply-all` | 回覆全部 | A, Ctrl+Shift+R, Ctrl+Alt+Shift+R | 無 | M:MessageList `:114-120` |
| `core:forward` | 轉寄 | F, Ctrl+Shift+F | 無 | M:MessageList `:121` |
| `core:forward-as-attachment` | 以附件轉寄 | 無 | 無 | M:MessageList `:122` |
| `core:reply-new-window` / `reply-all-new-window` / `forward-new-window` | — | Shift+R / Shift+A / Shift+F | 無 | ✗ |
| `core:save-as-eml` | 另存 .eml | 無 | 無 | M:MessageList `:123` |
| `core:print-thread` | 列印 | Ctrl+P | 同 | M:MessageList `:124` |
| `core:archive-item` | 封存 | E | **無** | M:ArchiveButton（可封存時）`thread-toolbar-buttons.tsx:42` |
| `core:delete-item` | 移到垃圾桶 | `#` | 無 | M:TrashButton `:85`；M:DraftList `app/internal_packages/draft-list/lib/draft-list.tsx:48` |
| `core:remove-from-view` | 依視角移除（封存/垃圾桶/取消星號…） | Backspace, Del | 同 | M:隱藏移除按鈕 `thread-toolbar-buttons.tsx:133`；M:DraftList `draft-list.tsx:50` |
| `core:gmail-remove-from-view` | 同上（Gmail 的 Y） | Y | 無 | `thread-toolbar-buttons.tsx:132`；`draft-list.tsx:49` |
| `core:remove-and-previous` / `remove-and-next` | 移除並顯示上/下一封 | `}` `]` / `{` `[` | 無 | `thread-toolbar-buttons.tsx:134-135` |
| `core:star-item` | 切換星號 | S | **無** | M:ToggleStarredButton `:300` |
| `core:mark-as-read` | 標已讀（選取中有未讀時才註冊） | Shift+I | 無 | M:ToggleUnreadButton `:349` |
| `core:mark-as-unread` | 標未讀（選取全已讀時才註冊） | Shift+U, `_` | 無 | M:ToggleUnreadButton `:348` |
| `core:mark-important` / `core:mark-unimportant` | Gmail 重要 | `+` `=` / `-` | 無 | M:隱藏重要按鈕（showImportant 且可用）`:183-184` |
| `core:report-as-spam` | 標為垃圾郵件 | `!` | 無 | M:MarkAsSpamButton `:257` |
| `core:report-not-spam` | 非垃圾郵件 | 無 | 無 | M:MarkAsSpamButton（全在 spam）`:231` |
| `core:change-folders` | 移動到資料夾（彈出面板） | V | 無 | M:MovePicker `category-picker/lib/toolbar-category-picker.tsx:49` |
| `core:change-labels` | 套用標籤（僅標籤型帳號） | L | 無 | M:MovePicker `:51-53` |
| `core:change-category` | — | （Outlook：Ctrl+Shift+V；Inbox：`.`） | 無 | ✗ |
| `core:snooze-item` | 延後 | Z, H | Z | M:Snooze 按鈕 `thread-snooze/lib/snooze-buttons.tsx:105` |
| `core:share-item-link` | 分享討論串 | 無 | 無 | M `thread-sharing/lib/thread-sharing-button.tsx:44` |
| `core:copy-mailbox-link` | 複製信箱永久連結 | Ctrl+L | 同 | M `thread-sharing-button.tsx:45` |
| `window:sync-mail-now` | 立即同步 | F5 | 同 | Win `window-event-handler.ts:87-89` |
| `application:open-preferences` | 偏好設定 | Ctrl+, | 同 | App `application.ts:517` |
| `application:add-account` | 新增帳號 | 無 | 無 | App `application.ts:454` |
| `application:quit` | 結束 | Ctrl+Q | 同 | App `application.ts:429` |
| `window:close` | 關閉視窗 | Ctrl+W | 同 | `application.ts:1027` |
| `window:toggle-full-screen` | 全螢幕 | F11 | 同 | `base-win32.json:7` |
| `window:reload` / `window:toggle-dev-tools` | 開發用 | Ctrl+Shift+R / Ctrl+Shift+I | 同 | `application.ts:1019-1022` |
| `window:toggle-component-regions` / `window:toggle-screenshot-mode` | 開發用 | 無 | 無 | Win `window-event-handler.ts:98`；`screenshot-mode/lib/main.ts:67` |
| `github:open` | 在 GitHub 開啟 | `mod-G`（格式異常，推論不會觸發） | 同 | M `message-view-on-github/lib/view-on-github-button.tsx:71`；`message-view-on-github/keymaps/github.json` |
| `views:reload-view` | Views 重新載入 | Ctrl+Alt+Shift+L | 同 | `views/lib/main.ts:118` |
| `composer:send-message` 等 | 撰寫器（範圍外，僅列出） | Ctrl+Enter；Ctrl+Shift+T/C/B/F；Ctrl+Esc | 同 | `app/internal_packages/composer/keymaps/composer.json` |

### 6.3 各 keymap 範本差異（只列有差異的命令）[確認]

| 命令 | Gmail（預設） | Outlook | Apple Mail | Inbox by Gmail |
|---|---|---|---|---|
| new-message | C, D, Ctrl+N | Ctrl+N, Ctrl+Shift+M | Ctrl+N | C, Ctrl+N |
| focus-search | `/` | F3, Ctrl+E | mod+alt+F | `/` |
| next/previous-item | J/K＋方向鍵 | 方向鍵（base） | `command+]` / `command+[`＋方向鍵 | J/K＋方向鍵 |
| focus-item | Enter, O | Enter, Ctrl+O | Enter | Enter, O |
| pop-sheet | Esc, U | Esc | Esc | Esc, U |
| archive-item | E | 無 | `command+ctrl+A` | E |
| delete-item | `#` | Ctrl+D | 無 | `#` |
| star-item | S | Ctrl+Shift+G | Ctrl+Shift+L | 無 |
| mark-as-read | Shift+I | Ctrl+Q | 無 | 無 |
| mark-as-unread | Shift+U, `_` | Ctrl+U | Ctrl+Shift+U | 無 |
| forward | F, Ctrl+Shift+F | Ctrl+F | Ctrl+Shift+F | F, Ctrl+Shift+F, Ctrl+Alt+Shift+F |
| reply / reply-all | R… / A… | Ctrl+R / Ctrl+Shift+R | 同 Outlook | R… / A… |
| find-in-thread | Ctrl+F | Ctrl+Shift+F, F4 | Ctrl+F | Ctrl+F |
| find next/prev | Ctrl+G / Ctrl+Shift+G | Shift+F4 / Ctrl+Shift+F4 | 同 Gmail | 同 Gmail |
| snooze | Z, H | Z, Ctrl+H | Z, Ctrl+H | Z, H |
| report-as-spam | `!` | 無 | Ctrl+Shift+J | `!` |
| go-to-inbox | `g i` | Ctrl+Shift+L | `command+ctrl+1` | `i` |
| go-to-sent | `g t` | Ctrl+Shift+O | `command+ctrl+3` | 無 |
| select-all | Ctrl+A, `* a` | Ctrl+A | Ctrl+A | Ctrl+A, Shift+X |
| undo | Ctrl+Z | Ctrl+Z, Alt+Backspace | 同 base | Ctrl+Z |
| send-message | （套件 Ctrl+Enter） | ＋Alt+S | ＋Ctrl+Shift+D | 同 |
| quit | Ctrl+Q（base） | `command+q`, Alt+F4（釋出 Ctrl+Q 給標已讀） | 同 base | 同 base |
| change-labels / change-folders | L / V | 無 | 無 | 無 |
| change-category（✗） | 無 | Ctrl+Shift+V | 無 | `.` |

依據：`app/keymaps/templates/Gmail.json:2-67`、`Outlook.json:2-32`、`Apple Mail.json:2-34`、`Inbox by Gmail.json:2-40`。

- Apple Mail 範本使用 `command+…`，在 Windows 上 `command` 不會被轉成 Ctrl（只有 `mod` 會），推論這些綁定在 Windows 不可用（`keymap-manager.ts:45-46`）[推論]。
- 潛在衝突（推論，未實測）：Outlook Ctrl+U（標未讀）與撰寫器 Ctrl+U（底線）；Outlook Ctrl+Shift+L（前往收件匣）與項目符號清單；Gmail Ctrl+Shift+F（轉寄）與撰寫器「聚焦 From」；Outlook Ctrl+Shift+V（✗）與純文字貼上。因為掛載期命令都在 `document.body`，在內嵌回覆撰寫器中按這些組合可能同時觸發兩個命令。

### 6.4 Windows 應用程式選單結構 [確認]（`app/menus/win32.js`，以漢堡按鈕彈出）

| 群組 | 項目 |
|---|---|
| Edit（`:6-39`） | Undo, Redo │ Cut, Copy, Paste, Paste and Match Style, Select All │ Select All Read / Unread / Starred / Unstarred │ Mark All as Read │ Find ▸（Find in Mailbox..., Find in Thread..., Find Next, Find Previous） |
| View（`:41-108`） | Reading Pane Off / Horizontal Reading Pane / Vertical Reading Pane（radio，以 on/off 成對命令＋hideWhenDisabled 實作勾選）│ Go to Inbox / Unread / Starred / Sent Mail / Drafts / All Mail │ Enter/Exit Full Screen |
| Thread（`:110-162`） | Reply, Reply All, Forward, Forward as Attachment │ Mark as Unread/Read/Spam/Not Spam, Mark as Important/Not Important, Star, Snooze... │ Share this thread..., Copy mailbox permalink, Save as .eml... │ Remove from view, Remove and show next/previous │ Move to Trash, Move to Archive, Move to Folder..., Apply Label... │ Expand / collapse conversation |
| Developer（`:163-193`） | （開發工具可用時）Run with Debug Flags │ Create/Install a Plugin... │ Reload, Toggle Developer Tools, Toggle Component Regions, Toggle Screenshot Mode │ Open Mailsync Logs, View License |
| Window（`:194-210`） | Minimize, Zoom │ Mail, Calendar, Contacts │（視窗清單）│（帳號捷徑：All Accounts/各帳號，動態插入 `account-commands.ts:101-123`）；Activity 由套件附加 |
| 頂層其餘（`:211-249`） | Help..., Getting Started Guide..., Mailspring Community... │ Sync New Mail Now │ Preferences, Add Account..., Change Theme..., Install Theme... │ VERSION、Restart and Install Update / Check for Updates / Downloading Update │ Print Current Thread │ Exit |

- 非郵件區段（Calendar/Contacts）作為根 Sheet 時，以其 `menu` 取代 Thread 與 View（`menu-manager.ts:69-76`；`workspace-store.ts:111`）。
- 沒有命令 listener 的項目自動 disabled；`hideWhenDisabled` 的項目隱藏（`menu-manager.ts:88-98`）。
- Windows 原生選單列是否顯示 [未確認]（`core.workspace.menubarStyle` 僅影響 Linux：`sheet-toolbar.tsx:184-190`）。

### 6.5 右鍵選單來源一覽 [確認]

| 位置 | 來源 |
|---|---|
| 郵件清單列 | `app/internal_packages/thread-list/lib/thread-list-context-menu.ts:58-94`（見 3.7） |
| 側欄分類 | `app/src/components/outline-view-item.tsx:271-329`（見 2.4） |
| Account Switcher（左鍵下拉） | `account-switcher.tsx:13-39` |
| 訊息參與者 | `message-participants.tsx:70-87` |
| 討論串主旨（有選取時） | `message-list.tsx:555-561` |
| 訊息「⋯」選單 | `message-controls.tsx:119-155` |
| 郵件內容（iframe） | `app/src/components/evented-iframe.tsx:327-481` |
| 附件 | `app/src/components/attachment-items.tsx:19-50`, `:213`, `:347` |

---

## 7. 回饋與狀態

**結論：回饋集中在三處：底部 Undo toast、側欄頂部「只顯示最高優先」的通知卡、側欄的同步活動條；錯誤多半用原生對話框，缺乏統一的非阻斷錯誤呈現。**

### 7.1 Undo / Redo toast [確認]

- 可復原操作：所有 `canBeUndone` 為真的 task——`ChangeMailTask` 子類（移動資料夾、標籤、星號、已讀/未讀）預設 true；`SyncbackMetadataTask` 有 `undoValue` 時（延後、寄送延遲）；行事曆事件有 `undoData` 時（`app/src/flux/tasks/change-mail-task.ts:59-60`；`syncback-metadata-task.ts:78-79`；`syncback-event-task.ts:149-150`）。一次 queue 多個 task 時要全部可復原才建立 undo 區塊（`app/src/flux/stores/undo-redo-store.ts:54`）。
- 不可復原：自動標已讀（`message-store.ts:230-235`）、刪除分類、清空垃圾桶、刪除草稿。
- Undo 為多層堆疊（Ctrl+Z 連續復原，Ctrl+Shift+Z/Ctrl+Y 重做）；新動作清空 redo（`undo-redo-store.ts:140-166`）。復原會等同步引擎回傳本機階段資料（最多 10 秒；2 秒內沒回應則用 client 版本）（`undo-redo-store.ts:7-14`, `:122-138`）；若移動實際沒改變任何東西則移除該 undo 項（`:99-120`）。
- Toast：位於 Global Footer；只顯示「最近一個」區塊；一般顯示 **3 秒**，滑鼠移入暫停、移出重新計時；文字＝各 task 的 `description()`，沒有則「Changes saved」；按鈕「Undo」（`app/internal_packages/undo-redo/lib/main.ts:4-10`；`undo-redo-toast.tsx:58-60`, `:135-145`, `:195-211`；`undo-redo-store.ts:92-97`）。
- Undo Send：倒數圓環＋秒數，「Sending soon...」、「Send now instead」、「Undo」；時間＝`core.sending.undoSend`（5/15/30/60 秒或停用，預設 5 秒）（`undo-redo-toast.tsx:62-133`；`config-schema.ts:334-346`）。

### 7.2 通知卡（側欄頂部）[確認]

同一時間只顯示 `data-priority` 最高的一張（`notif-wrapper.tsx:23-42`；`notifications/styles/styles.less:56-58`）；可關閉者記在 `savedState.dismissedNotificationAsks`（`app/src/components/notification.tsx:54-64`）。

| 類型 | 優先 | 內容／動作 | 依據 |
|---|---|---|---|
| UpdateNotification | 4 | 有新版：「Install」或「Download Now」、「View changelog」；可關閉 | `notifications/lib/items/update-notification.tsx:55-76` |
| AccountErrorNotification | 3 | 多帳號錯誤→「Manage」；驗證失敗→「Cannot authenticate with …」＋「Reconnect」；其他同步錯誤→「Try Again」 | `account-error-notif.tsx:72-133` |
| DisabledMailRulesNotification | 2 | 郵件規則被停用→「View Mail Rules」 | `disabled-mail-rules-notif.tsx:40-51` |
| DefaultClientNotification | 1 | 設為預設郵件程式？Yes/No | `default-client-notif.tsx:76-90` |
| DevModeNotification | 0 | 開發模式較慢 | `dev-mode-notif.tsx:20-26` |
| PleaseSubscribeNotification | 0 | 付費/帳單問題；可關閉 | `please-subscribe-notif.tsx:37-57` |
| OfflineNotification | 無優先（永遠顯示） | 「Offline」/「<email> is offline」/「N accounts are offline」＋「Try now」（立即同步）；錯誤狀態帳號不計 | `offline-notification.tsx:8-63` |

### 7.3 同步進度與錯誤 [確認]

- 側欄底部浮動「活動」區：寄送中任務（SyncbackActivity）、匯出任務（ExportActivity）、其他任務或同步摘要「Syncing your mailbox...」；點擊展開顯示各資料夾同步狀態與任務，「Hide」收合；清單的「Show Progress」連結也會展開（`notifications/lib/sidebar/activity-sidebar.tsx:50-141`；`syncing-list-state.tsx`）。
- 搜尋中：搜尋列 spinner（5.1）。訊息載入中：閱讀區 Spinner（`message-list.tsx:654`）。
- 錯誤呈現：多為原生對話框，例如「Could not download the original message」「Could not create folder」「mbox export already in progress」（`message-list.tsx:160-164`；`move-picker-popover.tsx:157-160`；`sidebar-item.ts:141-144`）；沒有統一的 InfoBar／錯誤佇列 [確認＋判斷]。

---

## 8. 其他工作區功能

**結論：周邊功能多為「以外掛注入既有欄位」的小套件；category-picker 的「搜尋即建立」與 category-mapper 的角色對應值得保留，Personal Level、GitHub 類卡片價值低。**

### 8.1 draft-list [確認]

- 獨立根 Sheet `Drafts`（只有 list 模式：RootSidebar │ DraftList）；側欄點 Drafts 即切換（`draft-list/lib/main.ts:7-22`）。
- 欄位：收件者（To+Cc+Bcc，空時「(No Recipients)」）│ 主旨＋純文字 snippet＋附件圖示 │ 狀態（時間；寄送進度條為 TODO 註解掉）；列高 39（`draft-list-columns.tsx:23-74`；`draft-list-send-status.tsx:13-24`；`draft-list.tsx:32`）。
- 雙擊以彈出視窗編輯（寄送中不可）；Delete/Backspace/Y 刪除選取草稿；工具列「Delete」（`draft-list.tsx:46-58`；`draft-toolbar-buttons.tsx:5-33`）。

### 8.2 category-picker（移動／標籤彈出面板）[確認]

| 面板 | 行為 | 依據 |
|---|---|---|
| Move to... | 搜尋框自動聚焦；列出標準資料夾＋分隔線＋使用者分類，排除 drafts/sent/snoozed、目前所在分類、（非 spam/trash 視角時）all；字詞比對粗體；有輸入時最後一列「"xxx" (create)」先建立再移動；Gmail 標籤「移動」＝移除所有標籤後加上新標籤；資料夾移動只移目前資料夾的副本 | `category-picker/lib/move-picker-popover.tsx:74-122`, `:137-197`, `:253-281` |
| Label as... | 只列使用者標籤；三態勾選（全有✓／部分－／無）；點已全有者移除，否則加上；可「(create)」 | `label-picker-popover.tsx:70-162`, `:168-206` |
| 觸發 | 工具列按鈕或 V/L；只在最上層 Sheet 開啟；**選取跨帳號時整個按鈕群不顯示** | `toolbar-category-picker.tsx:24-46`；`app/src/flux/stores/account-store.ts:299-303` |

### 8.3 category-mapper（資料夾角色對應）[確認]

- 偏好設定「Folders」分頁：每個非 Gmail 帳號可為 inbox/sent/drafts/spam/archive/trash 選擇實際資料夾（可搜尋下拉），送出 `ChangeRoleMappingTask`；Gmail（含以 IMAP 加入的 Google 主機）不可改並顯示說明；另有「Default Container Folder」文字欄（`category-mapper/lib/main.ts:3-11`；`preferences-category-mapper.tsx:14-23`, `:77-86`, `:114-142`）。

### 8.4 print [確認]：見 4.7。

### 8.5 personal-level-indicators [確認]

- 以 `ThreadListIcon` 注入：參與者含我且只有 2 人→雙箭頭（Level 2）；>2 人→單箭頭（Level 1）（`personal-level-indicators/lib/personal-level-icon.tsx:26-38`；`main.ts:17-19`）。套件標記 `isOptional`、`isHiddenOnPluginsPage`，預設啟用與否依 `core.disabledPackages`（預設空陣列）[推論：預設啟用]（`personal-level-indicators/package.json`；`app/src/package-manager.ts:128-129`）。

### 8.6 participant-profile / github-contact-card / message-view-on-github / screenshot-mode [確認]

- participant-profile：見 4.6（Pro 付費、遠端 API）。
- github-contact-card：GitHub 搜尋 API 以 email 找人與 repo（`github-user-store.ts:64-80`）。
- message-view-on-github：GitHub 通知信時在工具列顯示「Visit Thread on GitHub」（`view-on-github-button.tsx:139-157`；`github-store.ts:40-60`）。
- screenshot-mode：開發用，把文字換成方塊、標題改成「Mailspring」（`screenshot-mode/lib/main.ts:57-81`）。

---

## 9. 結論清單

### (a) 值得保留的 UX 優點與行為細節

1. **三種閱讀版面＋清單寬窄自動換版型**（540px 門檻），且切換版面時先清掉焦點避免誤標已讀（`workspace-store.ts:240-243`）。
2. **移除後自動前進到相鄰討論串**，並偏向未讀方向（`thread-list-store.ts:85-98`）——批次處理郵件的核心手感。
3. **list 模式閱讀頁中 ↑↓ 直接切換上/下一封**（`multiselect-list-interaction-handler.ts:89-95`）。
4. **討論串預設展開規則**（未讀＋最後一則＋最後草稿）與「N older messages」壓縮（門檻 3）。
5. **引文預設摺疊、轉寄訊息除外**；過長訊息截斷＋另開完整內容。
6. **視角感知的「移除」語意**（Inbox 封存、Starred 取消星號、Unread 標已讀、Archive 移到垃圾桶、Spam/Trash 不動作），統一套用在快捷鍵、滑動、拖曳（`mailbox-perspective.ts:551-628`）。
7. **多層 Undo 堆疊＋toast 滑鼠停留暫停**；Undo Send 倒數與「Send now instead」。
8. **搜尋**：聚焦時預填目前範圍、token 補完與值建議、本機＋遠端雙軌、無結果時一鍵改搜 trash/spam。
9. **category-picker 的「搜尋即建立」與標籤三態勾選**。
10. **側欄拖曳懸停自動展開（650ms）**、行內新增/重新命名分類。
11. **遠端圖片「此封顯示／永遠信任寄件者」**＋Spam 一律封鎖。
12. **快捷鍵範本＋單鍵快捷鍵總開關**（WCAG 2.1.4），以及文字輸入中自動抑制單鍵。
13. **標已讀延遲可設定（含手動）**，且自動標已讀不進 Undo。
14. 完整的 ARIA：listbox＋`aria-activedescendant`、tree、roving tabindex toolbar、訊息 list。

### (b) 應改善的 UX 問題

| # | 問題 | 證據 |
|---|---|---|
| 1 | **焦點／游標／選取三種概念且依模式語意不同**（list：點擊＝開信、↑↓ 移游標；split：點擊＝焦點並清選取、選取剩 1 自動轉焦點），使用者難以預測 | `multiselect-list-interaction-handler.ts`、`multiselect-split-interaction-handler.ts` 全檔 |
| 2 | **快捷鍵是否有效取決於按鈕是否掛載**：例如 list 模式只有游標、沒有選取時，`e` 封存無效（工具列只在有選取時渲染） | `multiselect-toolbar.tsx:36-40`；`thread-toolbar-buttons.tsx:42` [推論] |
| 3 | **範本綁定大量無實作**（Gmail 的 p/n/;/:/m/./,/Shift+R/A/F、g c/g k/g l、change-category、open-help），按了沒反應 | 6.2 表中 ✗ 列 |
| 4 | 版面模式命名不一致（選單 Horizontal/Vertical vs 偏好設定 Two Panel/Two Panel Vertical，且「Horizontal」實為左右並排） | `win32.js:45-86`；`preferences-appearance.tsx:309-313` |
| 5 | **帳號側欄不可收合**，視窗最小寬度＝欄最小寬總和（split 約 965px），小螢幕/分割畫面體驗差 | `sheet.tsx:92-93`；1.4 |
| 6 | 窄版型沒有 Hover 快速動作；快速動作只有 Trash/Archive 且無法自訂 | `thread-list-columns.tsx:245`, `:150-170` |
| 7 | 搜尋結果上限 1000、無分頁；`NOT` 優先序錯誤；不支援 `-word`、`cc:`、`label:`；token 只是高亮不是可刪 chip | `search-query-subscription.ts:41-43,72`；`search-query-parser.ts:398-407` |
| 8 | `has:attachment` 以 `LIKE` 掃描 JSON blob，大信箱效能疑慮 | `search-query-backend-local.ts:364-368` |
| 9 | 只顯示最高優先的一張通知，其餘被隱藏（例如帳號錯誤時看不到更新通知） | `notif-wrapper.tsx:23-42` |
| 10 | 錯誤多以原生阻斷對話框呈現，缺少非阻斷的錯誤／重試介面 | 7.3 |
| 11 | 訊息標頭沒有寄件者頭像；聯絡人資訊依賴付費遠端 API | 4.2、4.6 |
| 12 | 欄寬只能滑鼠拖拉，無鍵盤調整；多處 `div role=button tabIndex=-1`（「⋯」、星號）鍵盤難以到達 | `resizable-region.tsx`；`message-controls.tsx:227-243`；`thread-list-icon.tsx:70-79` |
| 13 | 右鍵 Reply/Forward 一律開彈出視窗，與閱讀區內嵌回覆行為不一致 | `thread-list-context-menu.ts:131-184` |
| 14 | 跨帳號選取時「移動/標籤」按鈕整組消失，沒有說明 | `toolbar-category-picker.tsx:44-46` |
| 15 | 潛在快捷鍵衝突（Outlook Ctrl+U 等）因命令都掛在 `document.body` | 6.3 [推論] |
| 16 | 選取「已讀/未讀/星號」只作用於已載入範圍，非整個資料夾 | `thread-list.tsx:285-307`；`list-data-source` `itemsCurrentlyInViewMatching` [推論] |

### (c) 可以捨棄的功能

| 功能 | 理由 |
|---|---|
| Inbox Zero iframe 動畫（5 種輪替） | 純裝飾、以 iframe 載入 HTML 動畫，WPF 可用輕量插圖＋文字取代（`empty-list-state.tsx:14,100-115`） |
| SelectedItemsStack 卡片堆疊動畫 | 改以閱讀窗格的「已選 N 封＋批次動作」面板，資訊量更高（`selected-items-stack.tsx`） |
| personal-level-indicators | 資訊價值低、佔用圖示槽；可改為篩選條件「直接寄給我」 |
| github-contact-card、message-view-on-github | 小眾開發者功能、依賴第三方 API；且 `github:open` 綁定格式疑似錯誤 |
| screenshot-mode、Toggle Component Regions、Log Data／Copy Debug Info 選單 | 開發用途，不應出現在使用者選單（可留在除錯建置） |
| participant-profile 的付費遠端查詢 | 依賴 Mailspring identity 服務與 Pro 授權，改寫後無此後端；保留「Related Threads」（純本機） |
| Inbox by Gmail、Apple Mail 範本 | 前者產品已停止；後者在 Windows 使用 `command+` 不可用，保留 Gmail／Outlook 即可 |
| 無實作的範本命令（6.2 ✗） | 要嘛實作要嘛移除，不要保留空綁定 |
| Sheet 堆疊的 list 模式「推頁」導覽 | 若新版採固定三欄＋可收合閱讀窗格，可用「閱讀窗格關閉時在清單位置原地開啟」取代，不必保留通用 Sheet 堆疊 [判斷] |
| 外掛注入式 Toolbar/Column（ComponentRegistry） | 重寫不需要第三方外掛相容性；改為固定命令系統＋少數擴充點即可，降低 Legacy 的 DOM 量測式 toolbar 對齊複雜度（`sheet-toolbar.tsx:306-355`） |

### (d) 對新版 WPF 設計的具體建議

1. **單一命令系統取代「掛載才註冊」**：以 `ICommand` 登錄表（命令 ID 沿用 6.2 表，便於遷移使用者 keymap）＋`CanExecute` 由「目前作用對象」（焦點討論串或選取集合）計算，快捷鍵、選單、工具列、右鍵、命令面板共用同一來源；作用域明確分為 App／Window／List／Reader／TextInput。
2. **簡化選取模型**：採 Outlook/Windows 慣例——「選取」即「目前項目」；單選＝閱讀窗格顯示；Ctrl/Shift 多選＝閱讀窗格改為批次動作面板；鍵盤游標只在多選時存在（WPF `ListView` 的 `SelectedItems`＋`CurrentItem` 即可對應）。
3. **版面**：保留三模式但改名為「閱讀窗格：右側／下方／關閉」；欄寬與窗格高度持久化；**導覽窗格（帳號側欄）可收合為圖示列**，並在視窗寬度不足時自動收合；最小寬度不要硬性加總。
4. **清單列**：使用 `VirtualizingStackPanel`（Recycling）；保留寬/窄雙版型（以寬度門檻切換 DataTemplate）；參與者摘要、時間格式、狀態圖示優先序照 3.1 規則；Hover 快速動作在兩種版型都提供並可自訂（封存/刪除/標記/延後/旗標）。
5. **滑動手勢**：Windows 觸控板支援 `ManipulationDelta`／Precision Touchpad 水平捲動，可保留右滑移除、左滑延後，提供開關（對應 `core.reading.swipeDisabled`）。
6. **閱讀區**：WebView2 呈現郵件（sandbox、停用 JS）；預設展開規則與「N 封較早郵件」壓縮照 4.1；標頭加入寄件者頭像（本機縮寫圓圈＋可選 Gravatar/BIMI，不依賴付費 API）；動作列改為 Fluent `CommandBar`（主要：回覆/全部回覆/轉寄；溢出：另存 .eml、檢視原始碼、列印）。
7. **遠端圖片**：保留「此封顯示／永遠信任寄件者／垃圾郵件一律封鎖」，以 `InfoBar` 呈現；白名單改存資料庫而非 txt。
8. **搜尋**：保留 Gmail 風格語法與 AST，但修正 `NOT` 優先序、支援前置 `-`、`cc:`、`label:`、`is:important`；搜尋框用 `AutoSuggestBox`＋可刪除的 token chip；結果支援分頁/增量載入（取代 1000 上限）；`has:attachment` 改用可索引欄位。
9. **回饋**：Undo 改為 Fluent `Toast/InfoBar`（保留 3 秒、滑鼠停留暫停、多層 Ctrl+Z）；通知改為可堆疊的 `InfoBar` 佇列（不要只顯示最高優先）；同步進度放在狀態列或導覽窗格底部，可展開明細；錯誤以非阻斷 InfoBar＋「重試」為主，只有破壞性操作才用對話框。
10. **快捷鍵範本**：保留 Gmail 與 Outlook 兩套（Windows 預設依帳號提供者，沿用 Onboarding 規則 `page-initial-preferences.tsx:70-86`），保留「單鍵快捷鍵」開關；提供快捷鍵速查（`?`）與命令面板（Ctrl+Shift+P 或 Ctrl+K）。
11. **可及性**：所有欄位分隔線可用鍵盤調整（F6 在窗格間循環、Alt+方向鍵調整寬度）；所有圖示按鈕可 Tab 到達並有 AutomationProperties.Name；沿用 Legacy 的 ARIA 語意對應到 UIA（List/Tree/Toolbar/Document）。
12. **category-picker**：以 Flyout＋搜尋框實作，保留「輸入即建立」與三態勾選；跨帳號選取時改為顯示說明而不是隱藏按鈕。

---

## 附錄：本報告未能確認的事項

1. Windows 主視窗是否顯示原生選單列（frame / autoHideMenuBar 設定未追到）。
2. `core:select-left` / `core:select-right` 在郵件工作區是否有任何 handler（僅見 keymap）。
3. personal-level-indicators 在新安裝時是否實際啟用（依 `disabledPackages` 預設空陣列推論為啟用）。
4. `github:open` 的 `mod-G` 綁定是否真的永遠不會觸發（依 Mousetrap 以 `+` 分隔推論）。
5. 快捷鍵衝突（Outlook Ctrl+U 等）在撰寫器內是否實際雙重觸發，未實測。
6. list 模式「只有游標、沒有選取」時按 `e` 無法封存的行為，係由程式碼推論，未實際執行驗證。
7. phishing-detection、remove-tracking-pixels、translation 等套件在閱讀區的 UI 細節未納入本次範圍。
8. 各 task 的 `description()` 實際文案（toast 文字）未逐一列出。
