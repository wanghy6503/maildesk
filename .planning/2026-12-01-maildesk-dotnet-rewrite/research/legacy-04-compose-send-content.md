# Legacy 分析 04：撰寫、寄送、訊息內容管線與郵件規則

- Legacy 基準：master commit `7a8ab27`（app 2.0.0）。Legacy 根目錄 = `E:/public/project/mailspring/mailspring`，下文所有路徑皆相對於該根目錄，格式為 `路徑:行號`。
- 證據等級標記：**[確認]** = 已讀程式碼確認；**[推論]** = 由多處程式碼串接推得、未實測；**[未確認]** = 程式碼不在本 repo（例如 C++ `mailsync` 子模組為空目錄）或無法判定。
- 本報告只描述 App（Electron renderer）端行為；寄送、IMAP/SMTP、metadata 到期事件等由原生 `mailsync` 處理的部分一律標 [未確認]。

---

## 0. 架構速覽（一句話：三套外掛機制 + 一個 Slate v0 編輯器 + 以 metadata 驅動的延遲動作）

| 層 | 主要檔案 | 說明 |
|---|---|---|
| UI 注入 | `app/internal_packages/composer/lib/composer-view.tsx` | 透過 `InjectedComponentSet` 角色 `Composer:ActionButton`、`Composer:Footer`、`Composer:ActionBarWorkspace`、`Composer:FromFieldComponents` 注入外掛 UI（`composer-view.tsx:241-251,581-604`、`account-contact-field.tsx:130-145`） |
| 草稿 Hook | `app/src/extensions/composer-extension.ts` | `prepareNewDraft`、`warningsForSending`、`applyTransformsForSending`、`sendActions`、（非介面宣告但實際使用）`needsPerRecipientBodies`、`onSendSuccess`（`send-draft-task.ts:62-64,155-160`） |
| 編輯器 | `app/src/components/composer-editor/*` | Slate **v0**（`slate`、`slate-react`、`slate-html-serializer`），HTML ⇄ Slate Value 互轉於 `conversion.tsx` |
| 狀態 | `draft-store.ts` / `draft-editing-session.ts` / `draft-change-set.ts` / `draft-factory.ts` | 草稿就是 `Message{draft:true}`；以 `headerMessageId` 為唯一識別 |
| 延遲動作 | `send-later`、`undo-redo`、`thread-snooze`、`send-reminders` | 皆把 `{expiration}` 寫入 plugin metadata，由 `mailsync` 發出 `metadata-expiration` 資料庫事件喚醒 App 執行 |
| 顯示管線 | `message-body-processor.ts` → `email-frame.tsx` | DOMPurify → MessageView 擴充（字串層）→ 寫入 sandbox iframe → Autolink / 圖片調整 / 擴充（DOM 層） |

---

## 1. 撰寫視窗

**結論：欄位採「To/From/Subject 常駐、Cc/Bcc/Reply-To 有值才展開」；收件者以 token 欄位實作，自動完成依 `Contact.refs`（往來次數）排序；格式工具列是固定的 Slate 外掛集合；附件單檔與總量上限皆 25MB。**

### 1.1 欄位顯示與展開規則 [確認]

| 欄位 | 初始顯示條件 | 之後自動展開 | 手動顯示 | 自動隱藏 |
|---|---|---|---|---|
| To | 永遠（`composer-header.tsx:100`） | — | `mod+shift+t` 聚焦（`composer/keymaps/composer.json:2`） | 不會 |
| Cc | `draft.cc.length>0`（`composer-header.tsx:101`） | draft 變更後 cc 有值（`composer-header.tsx:83-97`） | 標頭「Cc」連結或 `mod+shift+c`（`composer-header-actions.tsx:28-41`、`composer.json:3`） | 欄位清空時再按 Backspace 觸發 `onEmptied` → `hideField`（`composer-header.tsx:198`、`tokenizing-text-field.tsx:748-750`） |
| Bcc | `draft.bcc.length>0` | 同上 | 「Bcc」或 `mod+shift+b` | 同上 |
| Reply-To | `draft.replyTo.length>0` | 同上 | 「Reply-To」連結（無快捷鍵） | 同上 |
| From | 永遠（`composer-header.tsx:104`） | — | `mod+shift+f` 綁定但 handler 是空函式（`composer-view.tsx:72`） | 不會 |
| Subject | `_shouldEnableSubject()`：主旨空白 → 顯示；`isForwarded()` → 顯示；有 `replyToHeaderMessageId` → **隱藏**；其餘顯示（`composer-header.tsx:113-124`） | — | 「Subject」連結（`composer-header-actions.tsx:73-86`） | 不會 |

- 欄位是「實際加入/移除 DOM」而非 CSS 隱藏，以維持 Shift+Tab 順序（`composer-header.tsx:164-165`）。
- **From 下拉**：若有多帳號或第一個帳號有別名才顯示下拉，否則純文字（`account-contact-field.tsx:65-77`）。回覆中/已有 `threadId` 的草稿只能在**同帳號**內選別名（`composer-header.tsx:14-23`）。選擇 From 後會把新帳號的 `autoaddress`（自動 Cc/Bcc）加入（去重）並呼叫 `ensureCorrectAccount()`（`account-contact-field.tsx:27-43`）。
- 初始焦點：To 為空或 Subject 為空 → 聚焦標頭（To 空則 To，否則 Subject），否則聚焦內文（`composer-view.tsx:153-168`、`composer-header.tsx:55-61`）。草稿 `date` 在 3 秒內者視為新建，會自動捲動到視窗內並聚焦（`composer-view.tsx:106-115`）。

### 1.2 收件者 token 行為 [確認]

| 行為 | 規則 | 位置 |
|---|---|---|
| 斷詞鍵 | `,`、`;` 一律斷；輸入內容已是合法 email 時空白鍵也斷；Tab/Enter 嘗試提交 | `participants-text-field.tsx:212-218`、`tokenizing-text-field.tsx:495-521` |
| 提交選擇 | 輸入值符合 email regex → 直接用原字串；否則取選中的自動完成項，否則第一個完成項 | `participants-text-field.tsx:201-210`、`tokenizing-text-field.tsx:580-609` |
| 字串解析 | `ContactStore.parseContactsInString`：以 email regex 逐一掃描；email 前後為 `(`/`<` 與 `)`/`>` 時，往前找到上一個 `, ; \n \r` 之後的文字作為名稱；去除名稱/email 外層引號；未取得名稱則以 email 當名稱，並（非 `skipNameLookup` 時）用 `searchContacts(email,{limit:1})` 補回聯絡人名稱 | `contact-store.ts:100-165` |
| 無法解析 | 整段字串當成一個 email 的（無效）Contact | `participants-text-field.tsx:91-93` |
| 貼上 | 若剪貼簿有 `mailspring-token-items`（App 內複製的 token JSON）→ 直接加入；否則純文字與現有輸入合併，若含合法 email 立即 tokenize（`skipNameLookup`），否則只刷新完成清單 | `tokenizing-text-field.tsx:826-848` |
| 驗證 | `Contact.isValid()`：email regex 必須「完整」匹配整個 email 字串；無效 token 以樣式標示，寄送時擋下 | `contact.ts:549-557`、`participants-text-field.tsx:229` |
| 拖放 | token 可拖曳（資料型別 `mailspring-token-items` + `text/plain`），`dropEffect=move`；加入任一欄位前會先從所有欄位移除同 email → 拖放是「移動」不是「複製」，也保證同一人不會同時在 To/Cc/Bcc | `tokenizing-text-field.tsx:453-475,708-718`、`participants-text-field.tsx:156-166` |
| 鍵盤編修 | 左鍵於游標位置 0 時選取最後一個 token；Shift/Meta+左右擴選；Backspace/Delete 刪除選取 token（無選取時先選取最後一個）；雙擊 token 進入編輯，Enter/Escape 結束；編輯結果可展開成多個 token | `tokenizing-text-field.tsx:490-578,744-767,186-210`、`participants-text-field.tsx:109-118` |
| 滑鼠選取 | 單擊單選、Shift 範圍選、Meta 加選 | `tokenizing-text-field.tsx:667-706` |
| 失焦 | 有 `relatedTarget` 時把未完成輸入 tokenize；整個 App 失焦則保留原狀 | `tokenizing-text-field.tsx:621-638` |
| 右鍵選單 | 「Copy <email>」、「Remove」 | `participants-text-field.tsx:174-199` |
| 聯絡人群組 | 自動完成同時搜尋 ContactGroup；選取群組後展開為成員 Contact | `participants-text-field.tsx:141-149,231-238` |
| 已使用者排除 | 完成清單排除已在本欄位的 token（以 email 為 key） | `tokenizing-text-field.tsx:856-879` |

### 1.3 自動完成排名來源 [確認]

- `searchContacts(search,{limit=10})`：SQLite 全文搜尋（`matchLimit:null` 不設上限、背景執行）+ `refs > 0` + `hidden = false`，依 **`refs` 遞減**排序，取 `limit × 帳號數` 筆（`contact-store.ts:39-78`）。
- 後處理：排除使用者在「`core.contacts.findInMailDisabled`」中停用的帳號的 `source==='mail'` 聯絡人（`contact-store.ts:167-174`）；以 email 小寫去重，優先保留有名稱者（`contact-store.ts:176-190`）；再交給 `ContactSearchResults` 角色的擴充補充結果（`contact-store.ts:44-46,70-72`）。
- 群組：`ContactGroup.name` 以前綴比對，最多 4 筆（`contact-store.ts:17-26`）。
- [推論] `refs` 由 `mailsync` 依寄收件次數累計（App 端無寫入邏輯）。

### 1.4 內嵌撰寫 vs 彈出視窗 [確認]

| 情境 | 呈現 | 位置 |
|---|---|---|
| 新信（Compose 按鈕、`application:new-message`、mailto:、檔案「傳送到」） | 一律彈出視窗 | `draft-store.ts:444-448,473-503` |
| 回覆／全部回覆 | 預設在討論串內嵌；`popout:true` 或 `core:reply-new-window` 類快捷鍵時彈出 | `draft-store.ts:236-286`、`app/keymaps/templates/Gmail.json:55-59` |
| 轉寄 | 同回覆 | `draft-store.ts:288-340` |
| 內嵌轉彈出 | 標頭「彈出」圖示；以 `windowKey=composer-<headerMessageId>` 避免重複開窗；先 `commit()` 再把 `draftJSON` 傳進新視窗 | `composer-header-actions.tsx:88-108`、`draft-store.ts:450-471` |
| 彈出視窗 | 最小尺寸 480×250；視窗標題跟隨主旨，空白時為「New Message」/「Message」 | `composer/lib/main.tsx:36-77,115` |

### 1.5 格式工具列與編輯功能全集 [確認]

工具列順序由外掛陣列順序決定（`conversion.tsx:55-65`、`composer-editor-toolbar.tsx:90-110`）；工具列延遲 400ms 才渲染並在捲動時浮動置頂（`composer-editor-toolbar.tsx:27-75`）。

| 功能 | 工具列 | 快捷鍵 | 自動轉換 | 序列化結果 | 位置 |
|---|---|---|---|---|---|
| 粗體 | ✔ | `mod+b` | `**文字*`+`*` | `<strong>` | `base-mark-plugins.tsx:97-106,355`、`markdown-plugins.tsx:8-19`、`keymaps/base.json:49` |
| 斜體 | ✔ | `mod+i` | `*文字`+`*` | `<em>` | `base-mark-plugins.tsx:107-116,357` |
| 底線 | ✔ | `mod+u` | — | `<u>` | `base-mark-plugins.tsx:117-127,356` |
| 刪除線 | ✔ | — | — | `<strike>` | `base-mark-plugins.tsx:129-138` |
| 行內程式碼 | ✗（無按鈕） | — | `` `文字` `` | `<code>` | `base-mark-plugins.tsx:140-144`、`markdown-plugins.tsx:80-89` |
| 文字色彩 | 色彩選擇器（預設 #000000） | — | — | `<span style="color">` | `base-mark-plugins.tsx:146-152,309` |
| 字型 | 9 種（Sans Serif、Serif、Fixed Width、Comic Sans MS、Garamond、Georgia、Tahoma、Trebuchet MS、Verdana） | — | — | `<font style="font-family">` | `base-mark-plugins.tsx:23-34,171-177,310-326` |
| 字級 | Small=1、Normal=2、Large=4、Huge=6；預設值 2 不輸出 | — | — | `<font size=N>`（或貼上來的 px 值為 `font-size`） | `base-mark-plugins.tsx:15-21,153-170,327-351` |
| 引文區塊 | ✔ | `mod+shift+9` | — | `<blockquote>` | `base-block-plugins.tsx:126-143,438-441` |
| 程式碼區塊 | ✔（圖示 sticky-note） | — | ```` `` ```` + `` ` `` | `<code><pre style=背景>` | `base-block-plugins.tsx:144-217`、`markdown-plugins.tsx:70-78` |
| 編號清單 | ✔ | `mod+shift+7` | 行首 `1. ` | `<ol><li>` | `base-block-plugins.tsx:218-233,442-445,564-571` |
| 項目清單 | ✔ | `mod+shift+8` | 行首 `- ` | `<ul><li>` | `base-block-plugins.tsx:234-249,446-449,556-563` |
| 縮排/取消縮排 | ✗ | `mod+]` / `mod+[` | — | 實作上是把 div 轉成 blockquote（並非真縮排） | `base-block-plugins.tsx:450-461`、`keymaps/base.json:55-56` |
| H1/H2 | ✗（僅保留貼上內容） | — | — | `<h1>`/`<h2>` | `base-block-plugins.tsx:255-264` |
| 連結 | ✔（輸入框，placeholder `http://`；空值=移除） | `mod+k`（以模擬點擊工具列按鈕實作） | 輸入 URL/email 後按空白或 Enter 自動成連結；貼上純 URL 自動成連結 | `<a href title>`；編輯器內 Ctrl/Meta/Alt+點擊開啟 | `link-plugins.tsx:12-22,84-111,139-197`、`toolbar-component-factories.tsx:161-198` |
| Emoji | ✔（彈出選擇器） | 輸入 `:名稱` 浮動建議（最多 6 筆，`:` 後最多 10 字元） | — | 送出為 Unicode 字元，編輯器內以圖片顯示 | `emoji-plugins.tsx:24,168,280-304` |
| 範本變數 | 僅在範本編輯器顯示（`toolbarSectionClass:'templates hide-in-composer'`） | Tab/Shift+Tab 在變數間跳轉 | `{{名稱}}` | `<span data-tvar="名稱">` | `template-plugins.tsx:64-127,129-172` |
| 內嵌圖片 | 無按鈕；拖放/貼上圖片自動內嵌 | — | — | `<img src="cid:…" width height>`，可在編輯器內縮放 | `inline-attachment-plugins.tsx:10-110` |
| 表格/img/center/signature | 無法編輯，整塊成為 `uneditable` void block，可整塊刪除 | — | — | 原 HTML（經 DOMPurify） | `uneditable-plugins.tsx:7-111` |
| 清除格式 | **不存在** [確認：所有外掛無此功能] | — | — | — | `conversion.tsx:55-65` |
| 全選 | — | `core:select-all`（處理 void 節點） | — | — | `base-block-plugins.tsx:430-437` |

其他編輯行為 [確認]：
- Enter 在 blockquote 內 → 直接跳出引文（`base-block-plugins.tsx:535-550`）；程式碼區塊內 Enter 為軟換行（`base-block-plugins.tsx:486-490`）。
- 文件開頭按 Backspace 不做事（避免刪掉下方區塊）（`base-block-plugins.tsx:493-510`）。
- 引文預設摺疊：非轉寄且引文位於結尾時隱藏，顯示「•••」可展開或整段移除（`base-block-plugins.tsx:412-420`、`composer/lib/quoted-text-control.tsx:1-41`、`composer-view.tsx:225-234`）；使用者若在引文中間插入文字（non-trailing blockquote）會強制展開（`composer-view.tsx:118-127`）。
- 拼字檢查由 `core.composing.spellcheck` 控制，直接開關 contenteditable 的 `spellCheck`（`composer-editor.tsx:394`）。
- 純文字模式（`core.composing.html=false` 或按住 Alt 建立）：`<textarea cols=72 wrap=hard>`，自動以 72 字元軟換行，軟換行以 `\n` + 零寬空白（U+200B）標記，寄出前移除 ZWS（`composer-editor-plaintext.tsx:121-160`、`plaintext.ts:1-115`、`draft-factory.ts:30-33`、`send-draft-task.ts:66-70`）。純文字模式下翻譯、簽名、範本外掛、追蹤按鈕皆隱藏。

### 1.6 快捷鍵（撰寫相關）[確認]

| 命令 | 預設 | 來源 |
|---|---|---|
| `composer:send-message` | `mod+enter`（Apple Mail 範本 `mod+shift+d`、Outlook 範本 `alt+s`） | `composer/keymaps/composer.json:6`、`keymaps/templates/*.json` |
| `composer:delete-empty-draft` | `mod+escape`（僅 pristine 草稿） | `composer.json:8`、`composer-view.tsx:74-77` |
| `composer:select-attachment` | `mod+shift+a` | `keymaps/base.json:58` |
| `composer:focus-to` / `show-and-focus-cc` / `show-and-focus-bcc` | `mod+shift+t` / `c` / `b` | `composer.json:2-4` |
| `composer:show-and-focus-from` | `mod+shift+f`（無作用） | `composer.json:5`、`composer-view.tsx:72` |
| 格式 | 見 1.5 表 | `keymaps/base.json:48-56` |
| 回覆/全部回覆/轉寄/新信 | 依鍵盤範本（Gmail：`r`/`a`/`f`/`c`；Outlook：`mod+r`/`mod+shift+r`/`mod+f`/`mod+n`） | `keymaps/templates/*.json` |

### 1.7 拖放與貼上 [確認]

| 來源 | 處理 | 位置 |
|---|---|---|
| 外部檔案拖放 | 一律加為附件；若為圖片且是 HTML 草稿 → 產生 `contentId` 並插入內嵌圖片 | `composer-view.tsx:345-357,428-455` |
| App 內附件/圖片拖放（`text/mailspring-file-url`、`file://` uri-list） | 同上 | `composer-view.tsx:326-343` |
| 討論串拖放（`ThreadsDragType`） | 從 `mailsync` 取原始 RFC822，存成 `.eml` 附件；有佔位 spinner；取不到時分兩種錯誤訊息 | `composer-view.tsx:367-426` |
| Slate 內部拖放 | 交給 Slate | `composer-view.tsx:308-312` |
| 寄送進行中 | 拒絕任何拖放/新增檔案 | `composer-view.tsx:303-306,428-431` |
| 貼上檔案 | 剪貼簿含 file item 且「沒有」有意義的 rich text（含 `<table>` 或非空文字）時才當附件；檔案總管複製的檔案保留原檔名，截圖類 blob 寫入暫存檔 `Pasted File.<ext>`（png/jpeg/jpg/gif/bmp/webp/tiff） | `composer-editor.tsx:416-490` |
| 貼上 HTML | 先 `SanitizeTransformer.runSync`（DOMPurify）→ `InlineStyleTransformer.runSync`（同步 IPC 到主行程用 juice 內聯 CSS）→ `convertFromHTML` | `composer-editor.tsx:255-277` |
| 貼上純文字 | 先把 CRLF/CR 正規化成 LF 再插入 | `composer-editor.tsx:279-298` |
| App 內複製 | 寫入 `text/html` + `text/plain` + Slate fragment；在 uneditable 區塊內複製交給瀏覽器 | `composer-editor.tsx:176-204` |

`convertFromHTML` 的 HTML 清理規則（所有載入編輯器的 HTML 都會經過）[確認] `conversion.tsx:85-155,272-421`：
1. 以 `collapse-whitespace` 移除節點間空白。
2. 移除 `<meta>`、`<style>`、`<title>`（假設樣式已內聯）。
3. 移除 `style="display:none"` 節點（郵件預覽摘要常用）。
4. 移除寬高皆為 1px 的 `<img>`（避免回覆/轉寄帶出他人追蹤像素）。
5. `<p>` 轉 `<div>`，並在非空兄弟節點前補 `<br>`（除非 margin 明確為 0）；連續空 `<p>` 去重。
6. 等寬字型的 div/blockquote 轉為程式碼區塊（排除 `gmail_default`）（`base-block-plugins.tsx:307-313`）。
7. 無樣式的空 `<div>` 丟棄（`base-block-plugins.tsx:315-323`）。
8. 色彩：近黑/近白中性色、以及 App 自身預設文字色不保留（避免深色網頁貼上後收件者看不到字）（`base-mark-plugins.tsx:40-84`）；字級 14px 視為預設不保留（`base-mark-plugins.tsx:90-92`）。
9. 修正「區塊與行內混雜子節點」、移除尾端空白區塊、合併相鄰文字節點（`conversion.tsx:282-418`）。
10. 序列化時連續空白轉 `&nbsp;`（Gmail 相容），單獨 `\r` 轉 nbsp（`conversion.tsx:187-222`）。

### 1.8 附件與內嵌圖片 [確認]

- 單檔上限 **25MB**（`25 * 1000000` 位元組，十進位）；資料夾不可附加（`attachment-store.ts:563-571`）。
- 總量上限：加入前檢查「既有檔案總和 ≥ 25MB」才拒絕（**未把新檔計入**，可超過 25MB）（`attachment-store.ts:586-589`）。
- 檔案先複製到 App 內部路徑再掛到草稿；同一草稿的新增作業序列化，保證順序（`attachment-store.ts:467-518,583-584`）。
- 「附加檔案」對話框可多選（`attachment-store.ts:450-465`）。
- 內嵌圖片 = `File.contentId` 有值；附件區只顯示無 `contentId` 的檔案（`composer/lib/attachments-area.tsx:17-18`）；寄送時移除 body 中已不存在 `cid:` 引用的內嵌檔案（`draft-store.ts:645-653`）。
- 轉寄 / 再次寄送以 `copyFilesForDraft` 為新草稿複製檔案（COW clone）（`attachment-store.ts:602-627`、`draft-factory.ts:245,275`）。

---

## 2. 草稿生命週期

**結論：草稿以 `headerMessageId`（`<UUID>@getmailspring.com`）為主鍵，所有欄位推導集中在 `DraftFactory`；變更經 `DraftChangeSet` 以「閒置 10 秒」防抖寫入 SQLite（由 `SyncbackDraftTask` 交給 mailsync 同步到伺服器 Drafts 資料夾）；pristine 草稿在 composer 卸載時刪除。**

### 2.1 建立情境與欄位決定 [確認]

共同預設（`draft-factory.ts:57-91`）：`body` = HTML 模式 `<br/>`、純文字 `''`；`headerMessageId = UUID大寫@getmailspring.com`；`from=[account.defaultMe()]`；`pristine:true`；`plaintext = !useHTML()`；之後附加帳號 `autoaddress`（type 為 cc 或 bcc 時把該字串解析出的聯絡人加入）。純文字模式先以 72 字元 wrap。

帳號選擇 `_accountForNewDraft`（`draft-factory.ts:474-492`）：`core.sending.defaultAccountIdForSend` → 多帳號視角下以「目前焦點討論串」的帳號 → 視角第一個帳號 → 第一個帳號。

| 情境 | To | Cc | Subject | From | threadId / 關聯 | Body | 位置 |
|---|---|---|---|---|---|---|---|
| 新信 | 空 | autoaddress | 空 | 預設帳號 defaultMe | 無 | `<br/>` + 簽名 | `draft-store.ts:444-448` |
| 寄給聯絡人 | 指定聯絡人 | autoaddress | 空 | 同上 | 無 | 同上 | `draft-store.ts:439-442` |
| 回覆 | `participantsForReply().to` | 空（+autoaddress） | `subjectWithPrefix(subj,'Re:')` | `_fromContactForReply` | `threadId`、`replyToHeaderMessageId` | 見 2.2 | `draft-factory.ts:189-229` |
| 全部回覆 | `participantsForReplyAll().to` | `participantsForReplyAll().cc` | 同上 | 同上 | 同上 | 同上 | 同上 |
| 轉寄 | 空 | autoaddress | `subjectWithPrefix(subj,'Fwd:')` | `_fromContactForReply` | `threadId`、`forwardedHeaderMessageId`；複製全部附件 | 見 2.2 | `draft-factory.ts:231-271` |
| 轉寄為附件 | 空 | autoaddress | `Fwd: ${subject}`（**不經** `subjectWithPrefix`，會產生 `Fwd: Re: …`） | **帳號 defaultMe（不做別名推導）** | **無 threadId、無 forwardedHeaderMessageId** | 空 + `.eml` 附件 | `message-list/lib/message-list.tsx:150-186` |
| 再次寄送（Send Again） | 原 to | 原 cc | 原 subject | 原 from | 刻意不帶 thread/回覆關聯 | 原 body 原樣（不套用新信格式、不加簽名？見註） | `draft-factory.ts:273-293` |
| mailto: | 解析 | 解析 | 解析 | 預設帳號 | 無 | HTML 模式下 `\n`→`<br/>` 再 DOMPurify | `draft-factory.ts:93-165` |
| 快速回覆（Quick Reply） | 同回覆 | — | 同回覆 | 同回覆 | 同回覆 | `${body}\n\n${原回覆body}`，直接送出 | `draft-store.ts:218-234` |
| 規則自動轉寄 | 指定地址 | — | `Fwd:` | 同轉寄 | 同轉寄 | 同轉寄，立即送出 | `draft-store.ts:304-321`、`mail-rules-processor.ts:106-113` |
| 提醒/喚回信 | 自己 | 空 | 討論串主旨（不加 Re:） | `{帳號email, name:"<名稱> via Mailspring"}` | `replyToHeaderMessageId`=指定或最新訊息 | 固定英文 HTML | `draft-factory.ts:295-317` |

註：Send Again 的簽名 [推論]：`prepareNewDraft` 擴充於 `_finalizeAndPersistNewMessage` 才執行（`draft-store.ts:388-395`），呼叫端是否經過它未追蹤，標 [未確認]。

**mailto 解析細節**（`draft-factory.ts:93-165`）：先 `decodeURI`；只在 `subject|body|cc|to|from|bcc` 參數名處切割（容忍 body 內未跳脫的 `?`、`&`）；值中含 `?` 或 `&` 時不做 `decodeURIComponent`；`to` 不含 `@` 時才 decode。注意 `from` 參數會被解析但後續 `createDraft` 的 `from` 欄位會被覆寫為字串（[推論] 潛在型別錯誤）。

**`subjectWithPrefix` 規則**（`app/src/flux/models/utils.ts:327-335`）[確認]：
- 主旨以 `fwd:`（不分大小寫）開頭 → 只把第一個 `fwd:` 換成新前綴；
- 以 `re:` 開頭 → 換成新前綴；
- 否則 `前綴 + 空白 + 主旨`。
- 因此：回覆 `Fwd: X` → `Re: X`；轉寄 `Re: X` → `Fwd: X`；`RE: X` 回覆 → `Re: X`；`AW:`、`SV:`、`回覆:` 等在地化前綴**不辨識** → `Re: AW: X`。

### 2.2 收件者推導、引文格式與 From 身分 [確認]

**`participantsForReply()`**（`app/src/flux/models/message.ts:375-393`）：
1. 有 Reply-To 且 `replyTo[0]` 不是我 → To = replyTo；
2. 否則原信是我寄的（`from[0].isMe()`）→ To = 原 To；
3. 否則 To = 原 From。
4. 以 `toEquivalentEmailForm`（去掉 `+tag`、小寫）去重；Cc 永遠空。

**`participantsForReplyAll()`**（`message.ts:341-370`）：
- 排除集合 = 我（任一帳號或別名，`isMe` 用 `emailIsEquivalent`，忽略 `+tag`）＋原 From 的等價地址。
1. 有 Reply-To 且非我 → To = replyTo；Cc = 原 To+Cc 扣除排除集合；
2. 原信是我寄的 → To = 原 To；Cc = 原 Cc 扣除排除集合；
3. 否則 To = 原 From；Cc = 原 To+Cc 扣除排除集合。
4. To、Cc 各自以等價形式去重（**To 與 Cc 之間不互相去重**）。
- 「全部回覆」可用性：`to.length>1 || cc.length>0`（`message.ts:307-310`）；預設回覆類型 `core.sending.defaultReplyType` 預設 `reply-all`，但不可全部回覆時降為 reply（`message-list/lib/message-list.tsx:214-225`、`config-schema.ts:327-333`）。

**回覆目標訊息**：未指定時取討論串最新 10 封中第一封「非隱藏」訊息（`draft-store.ts:377-383`）；鍵盤 reply 取最後一封非草稿訊息（`message-list.tsx:209-211`）。

**既有草稿重用**（`draft-factory.ts:167-187,319-416`）：
- `prefer-existing`（快捷鍵 reply）：同討論串中 `replyToHeaderMessageId` 等於目標訊息、且未在寄送中的草稿 → 取最後一個；
- `prefer-existing-if-pristine`（點擊回覆區/按鈕）：只重用 pristine 的；
- 包含「剛建立尚未被 mailsync 回報」的草稿（`_draftsAwaitingFirstSave`）；
- 重用時切換類型：reply → 移除「只在 reply-all 集合、不在 reply 集合」的人；reply-all → 只增不減（`draft-factory.ts:378-416`）。
- 雙擊防重：同一 (thread,message,type,behavior,popout) 的請求共用同一 Promise（`draft-store.ts:249-286`）。

**引文格式**（HTML 模式）（`draft-factory.ts:214-227`）：
```html
<br/><br/>
<div class="gmail_quote_attribution">On {MMM D YYYY, at h:mm a}, {From.toString()} wrote:</div>
<blockquote class="gmail_quote" style="margin:0 0 0 .8ex;border-left:1px #ccc solid;padding-left:1ex;">
  {prevBody}<br/>
</blockquote>
```
- attribution 文字**固定英文、未在地化**，日期格式 `moment(...).format('MMM D YYYY, [at] h:mm a')`（`message.ts:434-440`）。
- `prevBody`（`draft-factory.ts:35-55`）：原信為純文字則轉 HTML（`white-space:pre-wrap` div）；**移除所有 `<img src="cid:…">`（內嵌圖片在回覆/轉寄中遺失，程式註解 TODO）**；DOMPurify；juice 內聯樣式。
- 純文字模式：`\n\n{attribution}\n> 引文…`，每行加 `> `（已有 `>` 則加深）（`plaintext.ts:7-9`、`draft-factory.ts:36-41,227`）。

**轉寄格式**（`draft-factory.ts:231-271`）：
```html
<br/><div class="gmail_quote"><br>
---------- Forwarded Message ---------<br><br>
From: {from}<br>Subject: {subject}<br>Date: {MMM D YYYY, at h:mm a}<br>To: {to}<br>Cc: {cc}<br><br>
{body}<br/></div>
```
- `From:` 標籤**未在地化**，其他標籤經 `localized()`；To/Cc 為空時省略；聯絡人以 `Contact.toString()` 並 HTML escape。
- [推論] 轉寄時原信內嵌圖片：body 中 cid img 被移除，但檔案帶著 `contentId` 複製進草稿 → 附件區不顯示（過濾 contentId）且寄送時因 body 無引用被刪除 → **內嵌圖片在轉寄中完全遺失**（`draft-factory.ts:47-51,245`、`attachments-area.tsx:17-18`、`draft-store.ts:645-653`）。

**From 身分/別名選擇 `_fromContactForReply`**（`draft-factory.ts:418-472`）：
1. 掃描原信 To+Cc 每個收件者 × 帳號每個別名（email 比較為 trim+小寫，**`+tag` 視為不同**）：
   - email 相同且非預設 email，且名稱相同且非預設名稱 → 立即採用該別名；
   - 否則 (email 相同且非預設) 或 (名稱相同且非預設) → 暫存為候選，繼續找更佳者。
2. 有候選 → 採用候選。
3. 否則若收件者含 `+`：去掉 tag 後等於某別名 email（且非預設）→ 採用該別名（回覆用設定的別名地址，而不是帶 tag 的地址）。
4. 否則 defaultMe。
- 注意只看 To/Cc，**不看 Delivered-To / Bcc**；帳號固定為原信帳號。

**簽名插入位置**：見第 4 章（插在第一個 `gmail_quote` 元素之前，否則結尾）。

### 2.3 自動儲存、同步與多視窗 [確認]

| 項目 | 規則 | 位置 |
|---|---|---|
| 防抖 | 每次 `changes.add()` 設 `pristine=false` 並啟動計時器：閒置 **10,000ms** 後 commit；計時器啟動未滿 2,000ms 的新變更不重設（會略早觸發） | `draft-change-set.ts:14-15,49-61,79-91` |
| 不存檔的變更 | 只有 selection / decorations 的 Slate 操作 `skipSaving`（不設 pristine、不排程） | `composer-view.tsx:211-223` |
| commit | 等待進行中的 commit，若仍有 dirty 欄位則 `SyncbackDraftTask`，`waitForPerformLocal` 後才 resolve | `draft-change-set.ts:100-112`、`draft-editing-session.ts:529-536` |
| 強制 commit 時機 | 送出前、彈出前、composer 卸載、視窗關閉、翻譯完成 | `draft-store.ts:458,662`、`inflates-draft-client-id.tsx:97-104`、`draft-store.ts:137-189` |
| 本機→遠端 | `SyncbackDraftTask` 交給 mailsync；找不到 Drafts 資料夾時錯誤對話框 | `syncback-draft-task.ts:7-40` [遠端同步細節未確認] |
| 外部變更合併 | DB 變更進來時，**dirty 欄位鎖定不覆寫**，其他欄位接受（多視窗/多裝置同時編輯的衝突策略：本地優先、欄位粒度） | `draft-editing-session.ts:479-527` |
| 多視窗 | 每個視窗有自己的 DraftStore/Session；彈出時以 `draftJSON` 建立 session；DB 事件透過 IPC 廣播到所有視窗 | `composer/lib/main.tsx:31-38`、`mailsync-bridge.ts:526-527,565-579` |
| body 雙表示 | `draft.body`（HTML）與 `bodyEditorState`（Slate Value）以 property descriptor 互相延遲轉換；程式寫入 body 時盡量保留 undo 歷史 | `draft-editing-session.ts:51-157` |
| 帳號搬移 | From 改到其他帳號時：以同 headerMessageId 在新帳號建立草稿（帶 plugin metadata），再刪除舊帳號草稿 | `draft-editing-session.ts:420-477` |

### 2.4 Pristine 丟棄、關閉行為與 ID [確認]

- composer 元件卸載時：commit，若仍 pristine → `destroyDraft`（`inflates-draft-client-id.tsx:57-61,106-113`）。
- 視窗 `beforeunload`：**彈出視窗**中 pristine → `DestroyDraftTask` + 刪除草稿擁有的暫存檔；其他 dirty → commit；最多等 **700ms** 再關閉（主視窗不刪 pristine，因無法得知彈出視窗是否在編輯）（`draft-store.ts:137-189`）。
- `destroyDraft`：結束 session、取消該草稿所有排隊中的 Syncback/Send task、有 `id` 才排 `DestroyDraftTask`；在彈出視窗則關閉視窗（`draft-store.ts:505-560`）。
- ID：`headerMessageId` 由 App 產生並用作所有識別；`id` 由 mailsync 寫入後才存在（`draft-store.ts:400-402`、`draft-editing-session.ts:434-436`）。每 5 分鐘呼叫 `slate.resetMemoization()` 對抗 Slate 快取洩漏（`draft-store.ts:85-93`）。

---

## 3. 寄送流程

**結論：送出 = 前置驗證對話框 → 等待附件 → commit → 若啟用 Undo Send 則寫入 `send-later` metadata（預設 5 秒）由 mailsync 到期事件觸發真正寄送；所有延遲寄送皆依賴 App 執行中與 mailsync 的 metadata 到期機制。**

### 3.1 送出前檢查（全部警告/錯誤條件）[確認]

執行點：`ComposerView._isValidDraft`（`composer-view.tsx:457-539`），對話框文案皆經 `localized()`。

| 類別 | 條件 | 文案（原文） | 位置 |
|---|---|---|---|
| 錯誤（擋下） | 任一收件者 `isValid()` 為假 | `${email} is not a valid email address - please remove or edit it before sending.`（**此句未在地化**） | `draft-editing-session.ts:332-337` |
| 錯誤 | To+Cc+Bcc 皆空 | `You need to provide one or more recipients before sending the message.` | `draft-editing-session.ts:358-362` |
| 錯誤 | From 不屬於任何帳號/別名 | `The From address is not one of your accounts or aliases. Choose a From address and try again.` | `draft-editing-session.ts:276-285,292-294` |
| 警告 | 主旨空白 | `The subject field is blank.` | `draft-editing-session.ts:296-298` |
| 警告 | 去除引文與簽名後的 body（**原始 HTML 字串**）小寫含 `attach` 且無附件 | `The message mentions an attachment but none are attached.` | `draft-editing-session.ts:300-311` |
| 警告 | 稱呼檢查：所有收件者皆有名稱且非機器地址時，以 regex 找 `(Yo|Hey|Hi|Morning|Afternoon|Evening|Dear) 大寫名稱`，名稱不在收件者姓名/名/姓/縮寫/首字母/常見親屬稱謂清單中 | `The message is addressed to a name that doesn't appear to be a recipient ("%@")` | `draft-editing-session.ts:324-399`、`utils.ts:679-`（稱謂清單）、`utils.ts:766-`（`likelyNonHumanEmail`） |
| 警告（擴充） | 範本：body 含 `<code ... empty ...>` | `The message contains an empty template area.` | `composer-templates/lib/template-composer-extension.ts:3-9` |

- 對話框：錯誤只顯示第一則（按鈕「Edit Message / Cancel」）；收件者警告三按鈕「Send Anyway / Send & Ignore Warnings For This Email / Cancel」，第二個會把所有收件者 email 寫入 `localStorage.recipientWarningBlacklist`（`composer-view.tsx:494-520`、`draft-editing-session.ts:401-414`）；其他警告「Send Anyway / Cancel」，多則以 `. ` 串接。
- 範本空白區警告的 regex 對應的是舊格式 `<code class="var empty">`；新格式 `<span data-tvar>` 不會觸發 → [推論] 此警告實質失效。

### 3.2 送出主流程 [確認]

`SendActionButton._onSendWithAction` → 播放 `hit-send` 音效（`core.sending.sounds`）→ `Actions.sendDraft(headerMessageId,{actionKey})`（`composer/lib/send-action-button.tsx:79-86`）→ `DraftStore._onSendDraft`（`draft-store.ts:562-721`）：

1. `delay` 預設 `core.sending.undoSend`；找不到 send action 丟例外。
2. 若有附件新增進行中：composer 變唯讀（`locked`，保留焦點與選取），最多等 **20 秒**（`SendWaitForAddsMSec`），逾時顯示 `Files are still being attached to this message. Try sending again.`（`draft-store.ts:32,574-582,731-753`、`composer-editor.tsx:206-225,406-414`）。
3. 標記 `_draftsSending`；`applyMountedEditorValue()` 確保最後一個 Slate 變更寫入。
4. `ensureCorrectAccount()`；失敗時清除寄送旗標並顯示錯誤。
5. 移除 body 已不引用的內嵌圖片。
6. 若 `delay>0`：`addPluginMetadata('send-later',{expiration: now+delay, isUndoSend:true, actionKey})`。
7. commit → teardown → 從 DB 依 `headerMessageId` 重新讀取最終草稿（找不到時 150ms 後重試一次）→ 更新 body 快取。
8. `delay>0`：排入「僅供 Undo 使用」的 `SyncbackMetadataTask`（undoValue `{expiration:null,isUndoSend:true}`），**不立刻寄**；`delay=0`：`sendAction.performSendAction({draft})`。
9. 彈出視窗則關閉。

`SendDraftTask.forSending`（`send-draft-task.ts:51-86`）：clone 草稿；純文字移除 ZWS；若任一擴充 `needsPerRecipientBodies`（追蹤）且帳號非 Graph 寄送 → 為每位收件者（含 Bcc）各跑一次 `applyTransformsForSending` 產生 `perRecipientBodies`，`self` 保留未追蹤版本作為寄件備份；HTML 轉換在惰性 Document 上進行（避免載入圖片）並禁止擴充直接改 `draft.body`（`send-draft-task.ts:15-48`）。`willBeQueued` 再次檢查 From 帳號一致（`send-draft-task.ts:125-140`）。

### 3.3 Undo Send [確認]

| 項目 | 內容 |
|---|---|
| 設定鍵 | `core.sending.undoSend`，數值毫秒，預設 **5000**，選項 5000/15000/30000/60000/0（0=停用）（`config-schema.ts:334-346`） |
| 機制 | 寫入草稿 `send-later` metadata 的 `expiration`；mailsync 到期時發出 `metadata-expiration` DB 事件 → `send-later` 外掛清除 metadata 並 `sendDraft(..., {delay:0, actionKey})`（`send-later/lib/main.ts:26-63`） |
| UI | undo-redo toast：倒數圓圈、「Sending soon...」、「Send now instead」（把 expiration 改成現在）、「Undo」（`core:undo`）（`undo-redo/lib/undo-redo-toast.tsx:14-60,113-133`） |
| 取消 | `core:undo` 執行 undo-only task 的 undoValue → `expiration:null` → DraftStore 偵測 `isUndoSend && !expiration` 清除「寄送中」狀態，草稿重新出現（`draft-store.ts:203-212`） |
| 相依 | 只在主視窗監聽到期事件（`send-later/lib/main.ts:69-71`）；**App 未執行則不會寄出**；到期事件由 mailsync 產生 [未確認其計時器實作與離線行為] |

### 3.4 Send Later / Send and Archive / 其他 Send Action [確認]

- **Send Later**：composer 工具列按鈕 → 日期 popover → `isValidDraft()` 驗證 → 首次設定時檢查 `FeatureUsageStore.markUsedOrUpgrade('send-later')`（免費版有次數限制，需 Mailspring ID）→ `addPluginMetadata('send-later',{expiration})`，彈出視窗會關閉（`send-later/lib/send-later-button.tsx:72-113`）。到期同 Undo Send 流程。草稿列表顯示狀態（`send-later/lib/main.ts:65-67`）。持久化 = 草稿 plugin metadata（存於 mailsync 資料庫；[推論] 同步到 Mailspring 雲端 metadata 服務以跨裝置，`SyncbackMetadataTask`）。
- **Send and Archive**：只對有 `threadId` 的草稿可用；寄出後以 `TaskFactory.tasksForArchiving` 封存整個討論串（`send-and-archive/lib/send-and-archive-extension.ts:5-25`）。預設送出行為 `core.sending.defaultSendType`（`send`/`send-and-archive`）（`config-schema.ts:320-326`、`send-actions-store.ts:82-99`）。
- Send action 的 `configKey` 由 title dasherize 而來（`send-actions-store.ts:61-76`）。

### 3.5 寄出後、失敗處理與 Outbox [確認]

- 成功（mailsync 回報 task complete）：`draftDeliverySucceeded`；播放 `send` 音效（非 silent）；呼叫擴充 `onSendSuccess`（追蹤用量計數）（`send-draft-task.ts:142-161`、`mailsync-bridge.ts:550-562`）。草稿擁有的暫存附件由 `draftDeliverySucceeded` 處理（[推論] AttachmentStore 監聽）。
- 失敗錯誤碼與文案（`send-draft-task.ts:163-236`）：`no-sent-folder`、`no-trash-folder`、`send-partially-failed`（列出成功收件者 + SMTP 錯誤）、`smtp-auth-disabled`（Microsoft 三種情境）、`send-failed`、其他未知。
- 失敗 UI：若該討論串正開著 → 錯誤對話框；否則把草稿開成彈出視窗並顯示錯誤（延遲 300ms）（`draft-store.ts:774-794`）。**App 端無自動重試** [確認：無重試邏輯]；[未確認] mailsync 內部重試。
- Outbox：`OutboxStore` 收集佇列中的 `SendDraftTask`/`SyncbackDraftTask`（`outbox-store.ts:6-25`），但 `itemsForAccount` 以不存在的 `task.draftAccountId` 過濾 → **永遠回傳空陣列**（`outbox-store.ts:26-28`，全 repo 無其他 `draftAccountId` 定義）→ 草稿清單的寄送狀態整合實質失效（`draft-list/lib/draft-list-store.ts:77`）。

---

## 4. 簽名與範本

**結論：簽名存在 config（`signatures`/`defaultSignatures`），以 email 對應預設簽名、以 `<signature id>` 標記插入；範本是設定目錄下的 `.html` 檔，變數只是「待填空格」（無自動填值）。**

### 4.1 簽名 [確認]

| 項目 | 內容 | 位置 |
|---|---|---|
| 儲存 | `AppEnv.config` 鍵 `signatures`：`{[id]: {id,title,body(HTML),data:{title,templateName,...欄位}}}`；`defaultSignatures`：`{[email]: signatureId}` | `signature-store.ts:5-21,36-37,108-114` |
| 首次預設 | 無簽名時建立 `initial`：「Sent from Mailspring, the best free email app for work」（含連結），套用到所有帳號 email | `signature-store.ts:39-60` |
| 預設對應 | **以 email 為鍵**（帳號主地址或別名皆可，因 `signatureForEmail(from.email)`）；偏好設定中以「選中簽名 × 帳號」切換 | `signature-store.ts:104-106,140-149`、`signature-account-default-picker.tsx` |
| 新草稿插入 | `prepareNewDraft`：非純文字、依 From email 找預設簽名 → `applySignature` | `composer-signature/lib/signature-composer-extension.ts:4-16` |
| 插入位置 | 先移除既有 `<signature id=…>…</signature>`；插在第一個 `<… gmail_quote` 元素前，否則結尾；前方尾端 `<br/>`/`<div></div>` 少於 2 個時補一個 `<br/>`；切換簽名時不補空白 | `signature-utils.ts:47-77`、`regexp-utils.ts:215-217,312-314` |
| 切換 | From 欄位旁下拉（「No signature」、各簽名、「Edit Signatures...」）；**改 From 時自動切換為新地址的預設簽名** | `signature-composer-dropdown.tsx:69-76,85-125` |
| 編輯 | 5 種視覺範本 SignatureA–E（姓名、職稱、電話、email、傳真、地址、網站、社群連結、主題色）或原始 HTML textarea；貼上 HTML 先 DOMPurify；儲存前 juice 內聯 | `templates.tsx:234-`、`constants.ts:7-69`、`preferences-signatures.tsx:42-83,184-190` |
| 圖片 | 照片來源：Gravatar（SHA-256 email hash）、公司 logo（`logo.getmailspring.com`）、自訂 URL、上傳 → **上傳到 Mailspring 伺服器**（`MailspringAPIRequest.postStaticAsset`，需 Mailspring ID），PNG/GIF/SVG 保持 PNG，其他轉 JPEG q=0.65 | `constants.ts:117-131`、`signature-photo-picker.tsx:95-146,159-160` |

邊界情況：
- `mailspringSignatureRegex` 為 `/<signature id="…">[^]*<\/signature>/`（貪婪）→ body 中若有多個 `</signature>`（例如引文內含他人用 Mailspring 的簽名）可能誤刪到最後一個 [推論]（`regexp-utils.ts:215-217`）。`currentSignatureId` 只在引文之前搜尋（`signature-utils.ts:35-45`），但 `applySignature` 的 replace 作用於整個 body（`signature-utils.ts:56-58`）。
- 純文字草稿不插入簽名。

### 4.2 範本 [確認]

| 項目 | 內容 | 位置 |
|---|---|---|
| 儲存 | `<configDir>/templates/*.html`，一檔一範本，檔名即名稱；`fs.watch` 監看變更；首次建立「Welcome to Templates」 | `template-store.ts:31-59,67-78` |
| 主旨 | 檔首 `<meta name="subject" content="…"/>` | `template-file.ts:11-12,39-62` |
| 名稱規則 | 只允許英數、`\u00C0-\u017F`、`_`、`-`、空白；重名自動加序號 | `template-store.ts:19,207-229` |
| 從草稿建立 | 名稱與主旨取自草稿主旨；body 去除引文與簽名；回覆/轉寄的主旨不存 | `template-store.ts:155-189` |
| 插入 | 若草稿非 pristine 且 body 非空，或主旨會被取代 → 確認對話框「Replace draft contents?」；新 body = 範本 + 原 body 從 `<signature` / `gmail_quote_attribution` / `gmail_quote` 起的部分（**保留簽名與引文**）；回覆/轉寄不改主旨 | `template-store.ts:325-367` |
| 變數 | `{{name}}` 或工具列 → `<span data-tvar>`；Tab 在變數間跳轉；選中變數後打字即取代；**無任何自動填值（收件者名稱、日期等）** | `template-plugins.tsx:64-172` |
| 提示 | Footer：`Press "tab" to quickly move between the blanks…` | `composer-templates/lib/template-status-bar.tsx:28` |
| 選擇器 | 搜尋名稱/主旨、「Save Draft as Template...」、「Manage Templates...」 | `template-picker.tsx:29-95` |
| 編輯器 | 偏好設定內使用同一個 `ComposerEditor`，直接 `writeFileSync` | `preferences-templates.tsx:4,29,50` |
| 圖片 | 無專門處理；範本中圖片走一般 HTML（`<img>` 會變成 uneditable block）[推論] |

安全注意：範本檔 HTML 讀入後未先經 DOMPurify，直接經 `session.changes.add({body})` → `convertFromHTML`；只有 table/img/center/signature 進 uneditable 時才 sanitize（`template-store.ts:358-366`、`uneditable-plugins.tsx:85-100`）。且 DOMPurify 設定 `ALLOW_DATA_ATTR:false`，若未來對範本 sanitize 會把 `data-tvar` 刪掉（`sanitize-transformer.ts:286`）。

---

## 5. 翻譯、文法檢查、拼字

**結論：翻譯與文法檢查都是 Mailspring 雲端 API（需 Mailspring ID、免費版限次），拼字是 Chromium 內建 Hunspell/OS 拼字服務；三者在新版都應改為本機或可替換供應者。**

### 5.1 翻譯 [確認]

| 項目 | 內容 | 位置 |
|---|---|---|
| 撰寫端 | 工具列按鈕 → 12 種語言選單 → `markUsedOrUpgrade('translation')` → 翻譯整個 body → `changes.add({body})` + commit（純文字模式隱藏） | `translation/lib/composer-button.tsx:20-64`、`service.ts:11-24` |
| 閱讀端 | 訊息掛載 1 秒後取 iframe `innerText` 前 1000 字（<50 字不偵測）→ 經 Chrome 擴充 `chrome.i18n.detectLanguage`（CLD）→ 與 UI 語系不同時顯示橫幅；可設「總是自動翻譯此語言」（需 Pro）、「永不」；不翻自己寄的信 | `message-header.tsx:113-175`、`static/extensions/chrome-i18n/main.js:5-13`、設定鍵 `core.translation.automatic`/`core.translation.disabled`（`message-header.tsx:41-48`） |
| 演算法 | 去除引文 → 逐一走文字節點，跳過 script/style、`.notranslate`、純 URL、美式地址、等寬字型、<12px 小字；每段包成 `<b>`，單次最多約 5000 字元；LRU 快取 1000 段；結果依序填回；再把引文接回 | `service.ts:142-286` |
| API | `POST identity:/api/translate`，`{lang,text,format:'html'}`，逾時 5000ms | `service.ts:238-246` |
| 快取 | 已翻譯 body 存 `localStorage['translated-<messageId>']`，索引最多 150 筆；以 MessageView 擴充 `formatMessageBody` 替換顯示 body | `message-header.tsx:52-64,206-224` |

**安全缺口** [確認＋推論]：翻譯輸入是**原始未消毒的** `message.body`（`message-header.tsx:197`），輸出直接存入 localStorage，並在 `formatMessageBody` 階段（**在 DOMPurify 之後**執行，`message-body-processor.ts:179-198`）覆寫 body → 翻譯後顯示的 HTML **未經 sanitize**，且若此擴充排在 autoload-images 之後，也會繞過遠端圖片阻擋。iframe 無 `allow-scripts` 與 CSP `script-src 'self'` 可擋腳本，但表單、遠端資源、`meta refresh` 類風險未被 DOMPurify 移除。擴充執行順序為註冊順序（`extension-registry.ts:14-37`），實際先後 [未確認]。

### 5.2 文法檢查 [確認]

- 設定 `core.composing.grammarCheck`（預設 false）、`grammarCheckLanguage`（預設 auto）、`grammarCheckDisabledRules`（`config-schema.ts:217-221`、`grammar-check-service.ts:88-99`）。
- 後端：`POST identity:/api/grammar/check {messageId,text,language}`，回應為 LanguageTool 格式；過濾 `issueType==='misspelling'`（交給拼字）；400=配額用完、429=限流、502=後端不可用（`grammar-check-service.ts:116-166`）。
- 需同時滿足：已啟用、`FeatureUsageStore.isUsable('grammar-check')`、有 Mailspring ID（`grammar-check-store.ts:106-107,163-166`）。
- 以「段落（block）」為單位追蹤 dirty，輸入後 800ms 防抖、開啟時 300ms 檢查一次；IME 組字中延後套用 decorations（`grammar-check-plugins.tsx:80-122,575-578`）。
- 結果以 Slate decorations 呈現（`GRAMMAR_ERROR_MARK`），不寫入草稿內容。

### 5.3 拼字 [確認]

- Electron session 內建拼字；啟動 5 秒後初始化（`spellchecker.ts:13-33`）。
- 語言：`core.composing.spellcheckDefaultLanguage`（空字串 = OS 語系 `app.getLocale()`），只能**單一語言**；不支援時退回語言主碼（`spellchecker.ts:35-45`、`config-schema.ts:222-309`，此設定只在 win32/linux 顯示）。
- **無自動語言偵測**：註解寫「as the user types… change spellcheck」但全 repo 只有上述 `setSpellCheckerLanguages` 呼叫 [確認]（`spellchecker.ts:21-22,41-43`）。
- 右鍵選單：建議字、「No Guesses Found」、「Learn Spelling」（加入 session 字典）（`window-event-handler.ts:172-206`）；舊 `custom-dict.json` 遷移後刪除（`spellchecker.ts:47-65`）。

---

## 6. 追蹤功能（Open / Link Tracking）

**結論：兩者都是「預設開啟」的雲端功能（`link.getmailspring.com`），寄送時改寫 HTML 並產生每位收件者不同 body；新版刪除時需清理 7 類接點。**

### 6.1 實作 [確認]

| 項目 | Open tracking | Link tracking |
|---|---|---|
| 開關 | `MetadataComposerToggleButton`；**`plugins.<id>.defaultOn !== false` 且仍有額度時，composer 掛載即自動開啟** | 同左 |
| 草稿標記 | metadata `open-tracking: {open_count:0, open_data:[]}` | metadata `link-tracking: {...}` |
| 寄送轉換 | 在第一個 `.gmail_quote` 前（或結尾）插入 `<img alt="" src="https://link.getmailspring.com/o/<base64url({messageId,accountId,recipient})>.png">`（刻意避開阻擋器特徵） | 所有非引文內 `<a href>`（需符合 urlRegex）改成 `…/link/<headerMessageId>/<index>?redirect=<原URL>&recipient=<base64(email)>`；連結清單寫回 metadata |
| 每收件者 body | `needsPerRecipientBodies` → `perRecipientBodies[email]`，`self` 為未追蹤版本；Graph 帳號則所有人共用一份（recipient=null、`shared_body`） | 同左 |
| 閱讀端 | 討論串列表圖示、訊息標頭狀態 | 寄出信件中於追蹤連結旁插入小圓點，顯示點擊次數 popover |
| 用量 | `onSendSuccess` → `FeatureUsageStore.markUsed` | 同左 |
| 位置 | `open-tracking/lib/open-tracking-composer-extension.ts:26-93`、`open-tracking-button.tsx`、`package.json:5-9` | `link-tracking/lib/link-tracking-composer-extension.ts:47-102`、`link-tracking-message-extension.tsx`、`package.json:5-9` |

共用元件：`app/src/components/metadata-composer-toggle-button.tsx:45-129`（預設開啟邏輯在 45-67）。

### 6.2 刪除後需清理的接點（清單）[確認]

1. 兩個外掛目錄 `app/internal_packages/open-tracking`、`link-tracking`。
2. `SendDraftTask` 的 `perRecipientBodies`、`needsPerRecipientBodies`、`sendsViaGraph` 分支與 `onSendSuccess` 迴圈（`send-draft-task.ts:57-83,98-100,154-160`）；新版 MIME 組裝可回到「一封信一份 body」。
3. `ComposerExtension` 介面上的追蹤專用 hook（`applyTransformsForSending` 若無其他使用者亦可移除）。
4. `remove-tracking-pixels` 中「移除自己帳號的 Mailspring 讀取像素」邏輯（`getmailspring.com/open/…`、`me=`、`/o/<token>.png` 解碼）（`remove-tracking-pixels/lib/main.ts:173-193`）。
5. `ensureCorrectAccount` 搬移時攜帶 tracking metadata 的註解/行為（`draft-editing-session.ts:453-455`）。
6. 其他引用：`activity` 外掛（活動動態完全建立在追蹤資料上：`activity/lib/activity-data-source.ts`、`activity-events.ts`、`plugin-helpers.ts`）、`preferences/lib/tabs/preferences-identity.tsx`、`mcp-server/lib/mcp-tools.ts`、`account.ts` 的 `sendsViaGraph` 用途需重新檢視。
7. FeatureUsage / Mailspring ID 對 `open-tracking`、`link-tracking` 的額度與升級文案。

---

## 7. Snooze 與 Send Reminders

**結論：Snooze 與提醒都靠 plugin metadata 的 `expiration` + mailsync `metadata-expiration` 事件；喚回時會「寄一封給自己的隱藏信」把討論串頂到收件匣，這是 Mailspring 雲端時代的權宜做法。**

### 7.1 Snooze [確認]

| 項目 | 內容 | 位置 |
|---|---|---|
| 選項 | Later Today、Tonight、Tomorrow、This Weekend、Next Week、Next Month + 自訂 | `thread-snooze/lib/snooze-popover.tsx:10-28` |
| 授權 | `markUsedOrUpgrade('snooze')`（免費版限次） | `snooze-store.ts:35-44` |
| 移動 | Gmail（Label 帳號）：加 `snoozed` 標籤、移除 Inbox 標籤；IMAP（Folder 帳號）：從 Inbox 移到 `snoozed` 角色資料夾（只移 Inbox 那份） | `snooze-utils.ts:30-63` |
| 記錄 | 每個討論串 `SyncbackMetadataTask(thread-snooze, {expiration})` | `snooze-store.ts:52-62` |
| 喚回 | 主視窗收到 `metadata-expiration`（Thread）→ 清除 expiration（避免重複通知）→ 只對仍在 snoozed 類別的討論串移回 Inbox | `snooze-store.ts:82-117` |
| 頂到最上 | `core.notifications.unsnoozeToTop`（預設 true）：寄一封 `"<名稱> via Mailspring"` 給自己的提醒信（`Message.isHidden` 隱藏）；否則只標未讀 | `snooze-utils.ts:65-90`、`draft-factory.ts:295-317`、`message.ts:452-458`、`config-schema.ts:384-388` |
| 相依 | snoozed 資料夾/標籤的建立與 `metadata-expiration` 事件來自 mailsync [未確認]；App 不執行則不會喚回 [推論] |

邊界：提醒信 HTML 有孤立 `</p>`（`snooze-utils.ts:69-73`）；喚回信實際寄出 SMTP，會出現在其他裝置與伺服器寄件備份 [推論]。

### 7.2 Send Reminders [確認]

| 項目 | 內容 | 位置 |
|---|---|---|
| 設定 | composer 按鈕在草稿上寫入 metadata `thread:send-reminders`（mailsync 寄出時自動提升到討論串、去掉 `thread:` 前綴）；`pristine=false` | `send-reminders-utils.ts:77-95`、`send-reminders-constants.ts:7-11` |
| 觸發條件 | 討論串 metadata 有 `expiration`；首次看到時記錄 `lastReplyTimestamp`（= `thread.lastMessageReceivedTimestamp`）；之後若該時間戳改變（有人回覆）→ 清空 metadata；`metadata-expiration` 且到期且無新回覆 → 設 `shouldNotify:true` 並寄提醒信給自己 | `send-reminders-store.ts:40-94` |
| 通知解除 | 使用者聚焦後離開該討論串 → 清空 metadata | `send-reminders-store.ts:96-110` |
| 額度 | `markUsedOrUpgrade('send-reminders')` | `send-reminders-utils.ts:26-45` |
| 其他 UI | 側欄「Reminders」視角、列表時間戳、標頭 | `send-reminders-mailbox-perspective.ts`、`send-reminders-thread-timestamp.tsx`、`send-reminders-headers.tsx` |

---

## 8. 訊息內容管線（Message.body → 畫面）

**結論：只有一層 DOMPurify（allowlist 很寬，含 form/input/style）＋字串 regex 的圖片阻擋＋無 `allow-scripts` 的同源 sandbox iframe；安全主要靠 iframe sandbox 與主視窗 CSP，存在多個繞過與縱深不足之處。**

### 8.1 轉換步驟與順序 [確認]

| # | 階段 | 動作 | 位置 |
|---|---|---|---|
| 1 | 快取查詢 | 鍵 = `message.id`；最近 50 筆；DB 中該訊息有任何變更 → 250ms 防抖重算；`autoloadImages` 設定改變或白名單變更 → 全清 | `message-body-processor.ts:22-55,120-153,203-211`、`autoload-images-store.ts:22-24,92-105` |
| 2 | 截斷 | body > **300,000** 字元截斷並顯示「[Message Clipped - Show All]」；完整版另開 `javascript:false, nodeIntegration:false` 視窗顯示 | `message-body-processor.ts:14,160-167`、`message-item-body.tsx:108-133,207` |
| 3 | 純文字分流 | `plaintext` 不消毒，之後以 `innerText` 寫入 | `message-body-processor.ts:169-174`、`email-frame.tsx:115-125` |
| 4 | DOMPurify | 見 8.2 | `message-body-processor.ts:179`、`sanitize-transformer.ts` |
| 5 | MessageView 擴充（字串）`formatMessageBody`，依註冊順序 | remove-tracking-pixels（移除像素）、message-autoload-images（遠端資源改 `#`）、translation（替換為譯文）、screenshot-mode、events（隱藏 ICS 用 `filterMessageFiles`）；例外時回滾該擴充 | `message-body-processor.ts:181-198` |
| 6 | cid 替換 | `cid:` → 已下載附件的 `file://` 路徑；下載中顯示 spinner；其餘 cid → 透明像素 | `message-item-body.tsx:135-170` |
| 7 | 引文摺疊 | 預設隱藏（轉寄信預設展開）；`QuotedHTMLTransformer.removeQuotedHTML(...,{keepIfWholeBodyIsQuote:true})` | `message-item-body.tsx:70`、`email-frame.tsx:106-111` |
| 8 | 寫入 iframe | `doc.open/write`：`<!DOCTYPE html>` + 主題樣式 + 渲染模式樣式 + `<div id=inbox-html-wrapper>` | `email-frame.tsx:113-149` |
| 9 | 深色模式 | iframe 與文件根強制 `color-scheme` 跟隨 App 主題；偵測郵件自身 dark-mode 規則（`adapts-to-dark-mode`）；`prepareEmailColors` 依背景與 WCAG 對比把近黑文字換成主題文字色，或給白底；`core.reading.emailRenderMode=dark` 時以 `filter: invert(100%) hue-rotate(180deg)`（圖片再反轉回來） | `email-frame.tsx:31-35,134-148`、`email-color-detection.ts:118-189`、`email-frame-styles-store.ts:47-63`、`config-schema.ts:191-197` |
| 10 | 下一幀 | `Autolink(doc.body,{async:true})`（requestIdleCallback 分批）、`adjustImages`（修 `%20` 前綴、設定 `max-width:100vw` 等比）、擴充 `renderedMessageBodyIntoDocument`（例如 link-tracking 圓點） | `email-frame.tsx:169-195`、`adjust-images.ts:1-64` |
| 11 | 高度自適應 | ResizeObserver 觀察 iframe `<html>`；先設 0 再取 `scrollHeight`；有水平捲軸則 +20px | `email-frame.tsx:53-63,198-234` |
| 12 | 標頭元件 | `message:BodyHeader`（翻譯橫幅、退訂、自動載圖提示）、`MessageListHeaders`（釣魚警示） | `message-item-body.tsx:196-201` |

### 8.2 DOMPurify allowlist [確認] `sanitize-transformer.ts:8-301`

- 允許標籤（摘要）：一般排版與語意標籤、`table` 家族、`img`、`picture`、`source`、`track`、`canvas`、`style`、`title`、`html`、`body`、`signature`，以及**互動元素 `form`、`input`、`button`、`select`、`option`、`textarea`、`datalist`、`dialog`、`details`/`summary`、`menu`/`menuitem`、`progress`、`meter`、`output`**（註解：保留行銷郵件 RSVP 表單）。不允許：`script`、`iframe`、`object`、`embed`、`link`、`meta`、`base`、`svg`、`math`、`video`、`audio`、`keygen`。
- 允許屬性：含 `style`、`class`、`id`、`href`、`src`、`srcset`、`background`、`action`、`method`、`formmethod`、`enctype`、`target`、`download`、`tabindex`、`accesskey`、`contextmenu` 等 100+ 個；`ALLOW_DATA_ATTR:false`。
- URI：允許 `http(s)`、`ftp(s)`、`mailto`、`tel`、`callto`、`sms`、`cid`、`xmpp` 及無 scheme；排除 `file:`。
- `FORCE_BODY:true`（保留 head 內 `<style>`）；`<style>` 經 `CSSStyleSheet.replaceSync` 移除 `@import`（`sanitize-transformer.ts:254-273`）。

### 8.3 各階段細節與邊界

**引文偵測**（`quoted-html-transformer.ts:52-84,209-447`）[確認]：
- 偵測器：`.gmail_quote`、`[class*=yahoo_quoted]`、所有 `blockquote`、`<b>/<span>` 的 `Sent:`/`Date:` + 同層 `To:` 與 `Subject:` 之後全部、`-------- Original message --------` 等 5 種英文標記之後全部。
- 尾端簽名未被包在引文內時一併視為引文（`unwrapped-signature-detector.ts:26-54`）；先移除尾端「Confidentiality Notice」、Google Groups 退訂說明、引文下方的 `gmail_signature`（`quoted-html-transformer.ts:299-360`）。
- 引文後面還有非引文文字或非 1px 圖片 → 視為行內回覆，保留（`quoted-html-transformer.ts:229-280`）。
- 移除引文後再往回刪除「On … wrote:」字串（`quote-string-detector.ts:17-53`）與尾端多餘 `<br>`。
- 已知限制：標記字串只有英文（Outlook 中文「寄件者:」、德文「Von:」不辨識）；`blockquote` 一律視為引文（郵件本文中正常使用的 blockquote 也會被摺疊）。

**Autolink**（`autolinker.ts:70-121`）[確認]：比對 email（排除 `x.y/…@` 型）、電話（非 aggressive）、`mailspring:` 命令、URL，取最長匹配；文字節點長度 4–5000 才處理；跳過 `<a>`/script/style 內；所有有 href 的元素補 `title=href`。

**追蹤像素移除**（`remove-tracking-pixels/lib/main.ts:159-196`）[確認]：**只在「我寄出的信」才移除 23 個已知追蹤服務的圖片**（`isFromMe` 條件，`main.ts:162-171`）；他人寄來的信只移除 Mailspring 自己的讀取像素。以 `<img … src="…">` regex 處理（只認雙引號 src）。回覆/轉寄草稿亦套用（`prepareNewDraft`，`main.ts:204-208`）。

**遠端圖片阻擋與白名單**（`message-autoload-images/lib/*`）[確認]：
- 設定 `core.reading.autoloadImages` 預設 **true**（預設載入）；垃圾郵件匣一律阻擋（`autoload-images-store.ts:44-61`、`config-schema.ts:156-160`）。
- 白名單：寄件者等價 email 永久白名單存 `<configDir>/autoload-images-whitelist.txt`（每行一個）；單封臨時允許存記憶體（`autoload-images-store.ts:13,64-108`）。
- 阻擋法：以 regex 把 `src=`/`background=`/`poster=`/`srcset=`/`url(`/`@import` 後的 URL 換成 `#`，並刪除 `<link>`（`autoload-images-store.ts:26-42`、`autoload-images-extension.ts:5-16`）。
- 已知缺口 [推論]：字串 regex 可被繞過（例如 CSS `image-set()`、未列出的屬性/寫法、HTML entity 編碼）；lookahead `(?=[cid:|\w*://])` 是字元類別誤用。缺乏網路層攔截。

**釣魚警示**（`phishing-detection/lib/main.tsx:51-82`）[確認]：唯一規則 = Reply-To 第一個地址的「註冊網域」（`tld.registered`）≠ From 的註冊網域 → 顯示「This message looks suspicious! It originates from X but replies will go to Y.」；**只檢查討論串第一封訊息**（`MessageStore.items()[0]`）；不檢查顯示名稱冒充、連結文字與 href 不符、同形字網域等。

**退訂偵測**（`list-unsubscribe/lib/*`）[確認]：
- 優先序：RFC 8058 one-click（需 `List-Unsubscribe-Post: List-Unsubscribe=One-Click` 且 https；POST、`credentials:'omit'`、`redirect:'error'`）→ header `mailto:`（開 composer 讓使用者確認）→ header http(s)（外部瀏覽器）→ 本文連結（cheerio 解析，href 或連結文字符合多語 regex）（`main.tsx:13-65,79-154`、`unsubscribe-service.ts:30-203`）。
- 邊界：regex 帶 `g` 旗標又用 `.test()`，`lastIndex` 狀態會造成漏判 [推論]（`main.tsx:13-65,93,99`）；本文 fallback 永遠標為 `https` 型別即使 href 是 http/mailto（`main.tsx:146-150`）。

**iframe 沙箱、CSP、連結開啟**[確認]：
- `sandbox="allow-forms allow-same-origin"`（**無** `allow-scripts`、`allow-popups`、`allow-top-navigation`）（`email-frame.tsx:245-254`）。
- iframe 為 about:blank 同源文件，繼承主視窗 CSP：`script-src 'self'`、`img-src * data: mailspring: file:`、`style-src * 'unsafe-inline'`、`default-src *`，**未設定 `form-action`**（`app/static/index.html:6`）。
- 主視窗 `nodeIntegration:true, contextIsolation:false`（`app/src/browser/mailspring-window.ts:127-128`）→ 若 iframe 內任何腳本得以執行，同源即可觸及 `parent.require`。
- 點擊：攔截所有 `href` 點擊；`file:` 一律封鎖；無 scheme 補 `http://`（`//` 補 `https:`）；Mailspring 帳務網址走 SSO；其餘交 `openLink`（`evented-iframe.tsx:200-258`）。`openLink`：`mailto:`/`mailspring:` 交 App 內處理，`http(s)`/`tel:` 用 `shell.openExternal`（`window-event-handler.ts:331-376`）。
- 右鍵選單：連結（開啟/複製）、mailto（寫信/複製地址）、圖片（儲存/複製）、文字（複製/搜尋）（`evented-iframe.tsx:331-440`）。

### 8.4 安全性做法與缺口總表

| # | 現況 | 風險 | 位置 |
|---|---|---|---|
| S1 | DOMPurify allowlist 保留 `form/input/button` 且 iframe `allow-forms`、CSP 無 `form-action` | 郵件內偽造登入表單可直接 POST 到攻擊者站點（釣魚） | `sanitize-transformer.ts:3-7,46,57,100`、`email-frame.tsx:247`、`static/index.html:6` |
| S2 | 翻譯結果未消毒即替換顯示 body | 繞過 DOMPurify 與（視順序）圖片阻擋 | `message-header.tsx:52-64,197`、`message-body-processor.ts:179-198` |
| S3 | 遠端圖片阻擋為字串 regex；預設 autoload=true | 追蹤/隱私外洩、可繞過 | `autoload-images-store.ts:26-61` |
| S4 | 追蹤像素清單只對「自己寄的信」生效 | 名不副實；他人追蹤像素照常載入 | `remove-tracking-pixels/lib/main.ts:162-171` |
| S5 | 同源 iframe + 主視窗 nodeIntegration | 縱深防禦不足（唯一屏障是 sandbox 無 allow-scripts 與 CSP） | `mailspring-window.ts:127-128`、`email-frame.tsx:247` |
| S6 | 郵件內 `mailspring:` 連結被 Autolink 並可由 App 內部處理 | 外部內容可觸發 App 內部命令 | `autolinker.ts:94`、`window-event-handler.ts:356-361` |
| S7 | 範本檔、mailto body 以外的部分程式路徑直接進 Slate；只有 uneditable 區塊在渲染邊界 sanitize | 依賴 Slate 不渲染危險屬性 | `uneditable-plugins.tsx:17-52`、`template-store.ts:358-366` |
| S8 | 釣魚判斷只有 Reply-To 網域比對 | 偵測力極弱 | `phishing-detection/lib/main.tsx:62-79` |
| 已做好 | `@import` 移除、`file:` URI 封鎖、`data-*` 一律移除、貼上 HTML 先消毒、完整版另開無 JS 視窗、one-click 退訂不帶 cookie 不跟隨轉址 | — | 如前述 |

---

## 9. 郵件規則

**結論：規則是存在 localStorage 的「每帳號、有序」條件/動作清單，只在主視窗對「首次安裝後到達、mailsync 標記 `rulesReady` 的新信」執行；可手動對收件匣重跑。**

### 9.1 條件與動作全集 [確認]

條件（`mail-rules-templates.ts:5-104`，比較子 `scenario-editor-models.ts:44-127`）：

| key | 名稱 | 取值 | 型別 |
|---|---|---|---|
| `from`/`to`/`cc`/`bcc`/`replyTo` | From/To/Cc/Bcc/Reply to | 該欄位所有 email **與名稱** | String |
| `anyRecipient` | Recipient | To+Cc+Bcc 的 email 與名稱 | String |
| `anyAttachmentName` | Attachment name | 所有附件檔名 | String |
| `hasAttachment` | Has attachment | `'true'`/`'false'` | Enum（`isEqual`） |
| `starred` | Starred | `'true'`/`'false'` | Enum |
| `subject` | Subject | 主旨 | String |
| `body` | Body | **原始 HTML body**（含標籤） | String |

String 比較子：`contains`、`doesNotContain`（陣列需全部不含）、`beginsWith`、`endsWith`、`equals`、`matchesExpression`（`new RegExp(desired,'gi')`）；皆不分大小寫；其餘陣列為「任一符合」。

動作（`mail-rules-templates.ts:106-178`、`mail-rules-processor.ts:52-180`）：

| key | 適用 | 行為 |
|---|---|---|
| `markAsRead` | 全部 | 已讀則略過 |
| `moveToTrash` | 全部 | 移到 Trash 資料夾 |
| `star` | 全部 | 已加星則略過 |
| `forward` | 全部 | `composeAndSendForward` 立即轉寄到輸入地址（**繞過送出前檢查與 Undo Send**？見註） |
| `changeFolder` | Folder 帳號 | 依 id，找不到時以 `valueName`（displayName）唯一比對 |
| `applyLabel` / `moveToLabel` / `archive` / `markAsImportant` | Label 帳號（Gmail） | moveToLabel = 加目標標籤並移除所有非鎖定標籤；archive = 移除 Inbox 標籤 |

註：`composeAndSendForward` → `Actions.sendDraft(headerMessageId)` 未傳 delay → 使用 `core.sending.undoSend`，故規則轉寄**也會延遲 5 秒並出現 Undo toast** [推論]（`draft-store.ts:304-321,566-567`）。

### 9.2 比對模式、套用時機與防護 [確認]

| 項目 | 內容 | 位置 |
|---|---|---|
| 模式 | `conditionMode` = `all`（預設）或 `any`；規則只比對同帳號訊息 | `mail-rules-processor.ts:242-259`、`mail-rules-store.ts:164-181` |
| 觸發 | DB `persist` 事件中 `rawJSON.rulesReady` 為真的訊息（mailsync 對每封訊息只標一次：首次同時具備 body 且有 Sent/Drafts/Spam/Trash 以外的副本） | `mail-rules-store.ts:106-129` |
| 排除 | 草稿、`date ≤ MailRules-Auto-Since`、我寄給別人的信（From 是本帳號且收件者不含本帳號） | `mail-rules-store.ts:117-144` |
| Auto-Since | `localStorage['MailRules-Auto-Since']` **只在第一次執行時設定一次**（註解說「上次執行以來」但實作是「首次安裝以來」） | `mail-rules-store.ts:61-68` |
| 執行順序 | 規則依清單順序逐條執行（可拖曳排序）；同一規則內同討論串只處理一次；每條規則的動作 task 等 `waitForPerformLocal`（上限 10 秒）才跑下一條，因為後續規則重新讀取討論串 | `mail-rules-processor.ts:183-228,261-294` |
| 動作作用對象 | **討論串**（條件是訊息層級，動作套用到整串） | `mail-rules-processor.ts:201-221` |
| 不可復原 | 規則產生的 task 一律 `canBeUndone=false` | `mail-rules-processor.ts:274-277` |
| 錯誤處理 | 條件或動作失敗（無效 regex、找不到資料夾）→ 停用該規則並記錄 `disabledReason`，通知列顯示 | `mail-rules-processor.ts:222-226,288-293`、`notifications/lib/items/disabled-mail-rules-notif.tsx` |
| 重跑 | 偏好設定「對收件匣重跑」：以 `lastMessageReceivedTimestamp` 分頁每批 50 個討論串、批次間隔 500ms，有進度計數；停用任一規則會取消所有重跑 | `mail-rules-store.ts:222-302,204-205` |
| 視窗 | [推論] 只在主視窗：`MailRulesStore` 由 `notifications` 外掛（預設只載入 default 視窗）匯入而實例化 | `notifications/package.json`、`package.ts:53` |
| 儲存 | `localStorage['MailRules-V2']` JSON，1 秒防抖寫入 | `mail-rules-store.ts:18,70-77,211-218` |

### 9.3 已知限制 [確認／推論]

- 規則只在 App 執行中才套用（離線期間到達的信在下次啟動同步時套用，前提是 date 晚於 Auto-Since）。
- 存 localStorage → 不跨裝置、不在設定匯出範圍 [推論]。
- 重跑時 `DatabaseStore.findAll(Message,…)` 未 `.include(Message.attributes.body)`；`body` 是 `JoinedData` 欄位（`message.ts:116-119`），其他查詢都明確 include（例如 `draft-store.ts:374-380`）→ `Body` 條件在重跑中取不到 body 而永不匹配（`mail-rules-store.ts:281-283`）[高度可信推論，未實測]。
- `Body contains` 比對原始 HTML，可能誤中標籤/樣式文字。
- 只有 Inbox 可重跑；無「停止處理後續規則」選項；無「標未讀」「刪除永久」「自動回覆」等動作。
- `matchesExpression` 帶 `g` 旗標每次新建 RegExp，無 ReDoS 防護。

---

## 10. 結論清單

### 10.1 (a) 必須保留的行為（可測試規則）

**回覆/轉寄欄位推導**
- R1 回覆：Given 原信有 Reply-To 且 Reply-To[0] 不是我，Then To = Reply-To；Else if 原信 From 是我，Then To = 原 To；Else To = 原 From。Cc 為空（帳號 autoaddress 例外）。
- R2 全部回覆：To 同 R1 三分支；Cc = （分支1、3：原 To+Cc；分支2：原 Cc）扣除「我的所有帳號與別名（忽略 `+tag`、大小寫）」及「原 From 的等價地址」；To、Cc 各自依等價形式去重。
- R3 全部回覆可用 ⇔ R2 結果 `To.length>1 || Cc.length>0`；不可用時「預設回覆類型 = reply-all」自動降為 reply。
- R4 回覆目標 = 討論串中最後一封非草稿、非隱藏訊息。
- R5 再按一次回覆（同目標訊息）應開啟既有回覆草稿而非新建；從 reply 切到 reply-all 只增不減收件者，反向則移除僅屬 reply-all 的人。
- R6 主旨前綴：以 `Re:`/`Fwd:`（不分大小寫）開頭時取代該前綴，否則加前綴與空白；**建議新版擴充辨識 `RE`、`FW`、`AW`、`SV`、`回覆`、`轉寄` 等在地化前綴並避免重疊（新增需求，非 Legacy 行為）**。
- R7 From 別名：在原信 To/Cc 中，email 與名稱皆符合某非預設別名者優先；其次 email 或名稱符合；其次「去掉 `+tag` 後等於某別名」；都沒有用帳號預設身分。帳號固定為原信帳號。
- R8 回覆的主旨欄預設隱藏（可點「Subject」展開）；轉寄與新信顯示。
- R9 引文：HTML 為 `gmail_quote_attribution` div（`On {日期}, {寄件者} wrote:`）+ `blockquote.gmail_quote`（左框線樣式）；純文字為每行 `> ` 前綴並可加深；轉寄為 `---------- Forwarded Message ---------` + From/Subject/Date/To/Cc 標頭區塊。新版應在地化 attribution，但保留 `gmail_quote` class 以維持跨客戶端引文辨識。
- R10 草稿中引文預設摺疊（轉寄或引文非結尾時展開），可一鍵移除引文。

**草稿與寄送**
- R11 Pristine（未經使用者修改）草稿在關閉 composer 時自動刪除；任何使用者編輯（不含游標/選取）使草稿非 pristine。
- R12 自動儲存：閒置後寫入（Legacy 10 秒），關閉、彈出、送出前強制寫入；外部同步回來的變更不得覆寫使用者正在編輯（dirty）的欄位。
- R13 送出前錯誤：無收件者、任一收件者格式無效、From 非本人帳號/別名 → 阻擋；警告：空主旨、提到 attach 但無附件、稱呼與收件者不符（可對收件者永久忽略）→ 可「仍要寄送」。
- R14 送出時若有附件仍在加入，等待（上限 20 秒）並鎖定編輯；逾時中止並提示。
- R15 Undo Send：預設 5 秒，可選 5/15/30/60 秒或停用；倒數期間可「立即寄送」或「復原」，復原後草稿完整回到編輯狀態。
- R16 Send Later 到期時以使用者當初選擇的送出動作（如 Send and Archive）寄出。
- R17 寄送失敗：草稿保留並重新開啟顯示可理解的錯誤（找不到寄件備份/垃圾桶資料夾、部分收件者失敗、SMTP AUTH 被停用等）。
- R18 改 From 到其他帳號時，草稿搬移到該帳號並自動切換為該地址的預設簽名、加入該帳號自動 Cc/Bcc。
- R19 單檔附件上限 25MB（新版應修正總量檢查包含新檔）；貼上/拖放圖片在 HTML 草稿中自動內嵌。

**收件者欄位**
- R20 `,` `;` 斷詞；合法 email 後空白斷詞；貼上多地址字串可解析 `Name <email>`、`"Name" <email>`、`(email)`；同一地址不可同時出現在 To/Cc/Bcc（加入時從其他欄位移除）；token 可拖曳在欄位間移動、雙擊編輯。
- R21 自動完成以往來頻率排序、同 email 去重偏好有名稱者，並支援聯絡人群組展開。

**閱讀**
- R22 被摺疊的引文判定：Gmail/Yahoo/blockquote/「Original Message」/Outlook 標頭區塊；後方有實質內容時不摺疊（行內回覆）；整封都是引文時不摺疊。
- R23 遠端內容阻擋：垃圾郵件一律阻擋；可單封允許、可對寄件者永久允許。
- R24 Reply-To 註冊網域與 From 不同時顯示警示（至少保留，建議強化）。
- R25 退訂優先序：RFC 8058 one-click（不帶 cookie、不跟隨轉址）→ mailto（開草稿讓使用者確認）→ 網頁。

**郵件規則**
- R26 規則每帳號、有序執行；條件 any/all；同規則同討論串只套用一次；只套用於新到達的信（不含自己寄給別人的信、草稿）；動作失敗時停用規則並告知原因；可手動對收件匣重跑並顯示進度。

### 10.2 (b) 不應複製的技術債

| # | 技術債 | 位置 |
|---|---|---|
| D1 | Slate v0 + 大量崩潰修補（選取遺失、surrogate、CRLF、IME、正規化、定期 resetMemoization） | `composer-editor.tsx:20-67,304-352`、`base-block-plugins.tsx:29-54,512-529`、`draft-store.ts:85-93`、`patch-chrome-ime.ts`、`patch-slate-normalizing.ts` |
| D2 | body 的 HTML⇄編輯器狀態雙表示以 property descriptor 熱接；`fastCloneDraft` 淺拷貝共享狀態 | `draft-editing-session.ts:51-179` |
| D3 | HTML 作為草稿真實來源並靠 regex 操作（簽名、範本插入點、引文起點、cid 移除、attach 偵測） | `signature-utils.ts`、`template-store.ts:349-361`、`draft-factory.ts:46-51`、`draft-editing-session.ts:300-311` |
| D4 | 遠端圖片阻擋、追蹤像素移除以字串 regex 改寫 HTML | `autoload-images-store.ts:26-42`、`remove-tracking-pixels/lib/main.ts:138-157` |
| D5 | 草稿/延遲動作依賴 Mailspring 雲端 metadata 與原生 `metadata-expiration` 事件；以「寄信給自己」實作喚回/提醒 | `send-later/lib/main.ts`、`snooze-utils.ts:65-90`、`send-reminders-store.ts:31-38` |
| D6 | `headerMessageId` 使用 `@getmailspring.com` 網域 | `draft-factory.ts:66` |
| D7 | 規則存 localStorage、Auto-Since 只設一次、重跑未載入 body | `mail-rules-store.ts:18-19,61-68,281-283` |
| D8 | ExtensionRegistry 排序比較子回傳 boolean（排序未定義） | `extension-registry.ts:24` |
| D9 | OutboxStore 依不存在屬性過濾，永遠空 | `outbox-store.ts:26-28` |
| D10 | 範本空白區警告 regex 對應舊格式，已失效 | `template-composer-extension.ts:3-9` |
| D11 | 退訂/regex 使用 `g` 旗標搭配 `.test()` 造成狀態漏判 | `list-unsubscribe/lib/main.ts:13-65,93,99` |
| D12 | attribution 與錯誤訊息部分未在地化（`On … wrote:`、`From:`、無效 email 錯誤） | `message.ts:434-436`、`draft-factory.ts:238`、`draft-editing-session.ts:335` |
| D13 | 轉寄/回覆時內嵌圖片遺失（cid img 被移除、檔案又因無引用被刪） | `draft-factory.ts:45-51`、`draft-store.ts:645-653` |
| D14 | 「轉寄為附件」不走 `subjectWithPrefix`、不帶 thread 關聯、不做別名推導 | `message-list.tsx:150-186` |
| D15 | mod+k 以 DOM 查詢並模擬點擊工具列按鈕；縮排實作為轉 blockquote | `link-plugins.tsx:161-182`、`base-block-plugins.tsx:450-461` |
| D16 | 同步 IPC（`sendSync`）到主行程做 CSS 內聯（貼上時阻塞 UI） | `inline-style-transformer.ts:35-39`、`application.ts:721-737` |
| D17 | 主視窗 nodeIntegration + 同源 iframe 顯示郵件 | `mailspring-window.ts:127-128`、`email-frame.tsx:245-254` |
| D18 | 附件總量檢查不含新檔 | `attachment-store.ts:586-589` |

### 10.3 (c) 可以捨棄的功能

| 功能 | 理由 |
|---|---|
| Open / Link tracking（含 activity 動態） | 隱私爭議、預設開啟、完全依賴 Mailspring 雲端；第 6.2 節列出清理點 |
| Mailspring 雲端翻譯、文法檢查 | 可由 MailDesk 的 AI 整合取代（本機或使用者自選供應者） |
| 簽名照片上傳到 Mailspring 伺服器、公司 logo 服務 | 雲端相依；改為內嵌圖片（cid）或使用者自有 URL |
| 「寄信給自己」的喚回/提醒信 | 改以本機排程 + 本機通知/置頂狀態實作 |
| FeatureUsage 額度、升級彈窗、Tutorial tip | 商業模式綁定 |
| `mailspring:` 命令連結自動連結 | 安全風險，無使用者價值 |
| H1/H2 只保留不產生、Comic Sans 等字型清單 | 低價值；以精簡樣式集取代 |
| 舊格式 `<code class="var">` 範本變數、`custom-dict.json` 遷移、`MessageStoreExtension` | 已棄用相容碼 |
| 純文字 72 字元硬換行 + ZWS 軟換行機制 | 改為 `format=flowed` 或單純不換行（由 MIME 組裝決定） |

### 10.4 (d) 對新版的具體建議（WebView2 + ProseMirror 系編輯器 + .NET MIME 組裝）

**編輯器（WebView2 內 ProseMirror/Tiptap）**
1. 文件模型以 ProseMirror JSON 為草稿真實來源，HTML 只在儲存到伺服器 Drafts 與寄送時由單一序列化器產生；簽名、引文、轉寄標頭、範本變數都做成**具型別的節點**（例如 `signature{id}`、`quote{source}`、`forwardHeader`、`templateVar{name}`），消除 D3 的 regex 操作。
2. 貼上管線：WebView2 內先以 DOMPurify（composer 專用較嚴設定）消毒 → ProseMirror schema 解析（schema 本身即 allowlist）→ 保留 Legacy 的清理規則（1.7 節 1–10）作為 `transformPastedHTML` 測試案例；CSS 內聯改在 .NET 端以 PreMailer.Net 非同步處理或於貼上時只保留 inline style，不用同步 IPC。
3. 編輯器與 .NET 之間只傳 JSON 與指令（`setContent`、`insertImage(cid)`、`getDocument`），WebView2 關閉 host object 以外的權限，啟用 `IsScriptEnabled` 但不暴露檔案系統。
4. 快捷鍵在 .NET 層集中管理後下發，保留 1.6 表的命令名稱與預設綁定；補上「清除格式」。
5. 內嵌圖片：節點保存 `cid` + 本機暫存路徑，顯示時以 WebView2 虛擬主機對應（`SetVirtualHostNameToFolderMapping`）而非 `file://`；回覆/轉寄時**保留**原信內嵌圖片（修 D13）。

**草稿與寄送（.NET）**
6. 把 `DraftFactory` 規則（R1–R10、mailto 解析）抽成純函式領域服務並以 10.1 規則寫單元測試；`headerMessageId` 改用寄件者網域或 MailDesk 自有網域。
7. 自動儲存：本機 SQLite 即時（或 1–2 秒防抖）保存，伺服器 Drafts 同步另以較長防抖/關閉時執行；保留「dirty 欄位不被遠端覆寫」語意。
8. Undo Send / Send Later / Snooze / Reminder 統一由本機排程服務（持久化佇列 + 啟動時補執行逾期項目）實作，不依賴雲端 metadata；Snooze 可保留伺服器 Snoozed 資料夾/標籤以便跨客戶端可見，但喚回由本機完成，不寄信給自己。
9. MIME 組裝以 MimeKit：`multipart/alternative`（HTML + 由文件模型產生的純文字）+ `multipart/related`（內嵌 cid）+ `multipart/mixed`（附件）；設定 `In-Reply-To`/`References`（目前 App 端只帶 `replyToHeaderMessageId`，References 由 mailsync 產生 [未確認]）。
10. 附件上限改為可依帳號/供應商設定（預設 25MB），總量檢查含新檔；大檔提示改用雲端連結屬未來功能。
11. 送出前檢查改為可擴充的驗證器清單（含 AI 驅動的「提到附件」「稱呼不符」多語判斷），文案全部在地化。

**內容顯示（WebView2）**
12. 每封信獨立 WebView2（或單一 WebView2 + 每封 sandbox iframe），**JavaScript 停用**、`form` 提交攔截（`NavigationStarting`/`WebResourceRequested` 拒絕非 GET 與所有導覽），以 CSP `default-src 'none'; img-src cid: data: https:（依允許狀態）; style-src 'unsafe-inline'; form-action 'none'` 寫入文件。
13. 遠端圖片阻擋改為網路層：`WebResourceRequested` 攔截所有外部請求，依「設定/白名單/垃圾郵件」決策，並統一移除已知追蹤像素（對所有寄件者，修 S4）；預設值建議改為「不自動載入」或「僅信任寄件者」。
14. DOMPurify 設定改嚴：移除 `form/input/button/select/textarea/dialog` 等互動元素（或轉為惰性文字），保留 `@import` 移除與 `file:` 封鎖；翻譯/AI 改寫後的 HTML 必須再次經過同一消毒管線（修 S2）。
15. 引文偵測、Autolink、深色模式色彩調整保留演算法但補多語標記（寄件者:/Von:/De:/差出人: 等），並把快取鍵定為 `(messageId, bodyHash, 顯示設定版本)`。
16. 外部連結一律以系統瀏覽器開啟，開啟前顯示實際網址（hover/狀態列），並把「連結文字網址 ≠ href 網域」納入釣魚判斷；釣魚警示檢查所有訊息而非第一封。
17. 高度自適應改由頁內 `ResizeObserver` → `postMessage` 回報給 .NET（需最小化 script，或在 JS 停用時以固定高度 + 內部捲動取代），此為 JS 停用與自適應高度之間的權衡，需在設計階段決定。

**郵件規則**
18. 規則存 MailDesk 資料庫（可匯出/匯入），保留條件/動作/any-all/順序/失敗停用語意；`Body` 比對改用純文字版本；加入「停止處理後續規則」與 regex 逾時；以「最後處理的訊息 UID/時間」取代一次性 Auto-Since；規則轉寄應明確決定是否走 Undo Send 延遲（Legacy 推論為會延遲）。

---

## 附錄：未確認事項

| # | 事項 | 原因 |
|---|---|---|
| U1 | `metadata-expiration` 事件的產生方式（計時器、離線/重啟後補發、是否需雲端） | `mailsync` 子模組在 repo 中為空 |
| U2 | 草稿同步到伺服器 Drafts 資料夾的時機與衝突處理、`References` 標頭產生 | 同上 |
| U3 | plugin metadata 是否同步到 Mailspring 雲端以及未登入時行為 | 僅見 `SyncbackMetadataTask`，伺服器端不在 repo |
| U4 | `Contact.refs` 的累計規則 | 由 mailsync 寫入 |
| U5 | MessageView 擴充實際執行順序（影響翻譯是否繞過圖片阻擋） | 取決於外掛啟用順序，且排序比較子有缺陷 |
| U6 | Send Again 是否經 `prepareNewDraft`（是否自動加簽名） | 未追蹤呼叫端 |
| U7 | `snoozed` 角色資料夾/標籤由誰建立 | 推測為 mailsync |
| U8 | 寄送失敗時 mailsync 內部是否重試 | 原生程式碼不在 repo |
| U9 | 重跑規則時 Body 條件確實永不匹配 | `body` 為 `JoinedData` 需 include，邏輯上成立但未實測 |
| U10 | mailto `from` 參數被當字串覆寫 `from` 欄位後的實際行為 | 未實測 |
