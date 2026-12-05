# 編輯器的文件模型與橋接協定（P07-02 與 P07-03 共同遵守的契約）

P07-02 實作網頁端（`src/web/src/editor`），P07-03 實作主機端（`src/MailDesk.Desktop/Compose` 等）。兩邊同時開發，**以本文件為準**；需要改變時兩邊都在回報中提出，由 Main 決定。之後 P07-04 的初始文件產生器與 P07-07 的撰寫介面也依本文件產生與解讀文件。

## 1. 信封

沿用閱讀頁與 Phase 1 原型的信封（`src/web/src/shared/envelope.ts`）：每則訊息是 JSON 物件，必有 `type` 與 `session`（主機在 `init` 指定的工作階段字串，`[A-Za-z0-9-]{8,64}`）。主機訊息中會改變或讀取文件的，帶 `revision`（主機知道的最新文件修訂，見第 3 節）。未知的 `type`、不符的 `session`、過期的 `revision`、多餘或缺少的欄位、型別錯誤，雙方都以 `rejected` 拒絕（或在主機端記錄並忽略），不部分處理。

## 2. 文件模型（JSON）

ProseMirror 的 JSON（`{"type": "doc", "content": [...]}`），節點與標記只能是下列名稱；屬性只能是列出的鍵。

**區塊節點**：`paragraph`（`align`: `left`｜`center`｜`right`，預設 `left`；`indent`: 0 ～ 4）、`bulletList`、`orderedList`（`start`: 正整數）、`listItem`、`blockquote`、`codeBlock`、`horizontalRule`、`table`、`tableRow`、`tableCell`、`tableHeader`（後兩者 `colspan`、`rowspan`: 正整數）、`image`（`cid`: 字串、`alt`: 字串、`width`、`height`: 正整數或 null）。

**行內節點**：`text`、`hardBreak`、`templateVariable`（`name`: 字串）。

**標記**：`bold`、`italic`、`underline`、`strike`、`code`、`link`（`href`: 只允許 `http:`、`https:`、`mailto:`）、`textColor`（`color`: `c1` ～ `c10`，固定色盤的代號，網頁端定義每個代號的實際色值）、`fontSize`（`size`: `small`｜`large`｜`huge`；標準字級沒有這個標記）。

**具型別的區塊節點**（atom，編輯器內不能直接編輯內容）：

| 節點 | 屬性 | 說明 |
|------|------|------|
| `signature` | `id`（字串，簽名識別碼的十進位或空字串表示臨時簽名）、`html`、`text` | 簽名的序列化 HTML（由本編輯器產生，可信任）與純文字 |
| `quote` | `sourceMessageId`（字串）、`kind`（`reply`｜`forward`）、`attribution`（字串，引言，主機已在地化）、`html`（消毒後、以 `cid:` 參照內嵌圖片）、`text`（純文字）、`collapsed`（布林） | 回覆或轉寄的原信 |
| `forwardHeader` | `title`、`rows`（陣列，每項 `{"label": 字串, "value": 字串}`，主機已在地化並省略空列） | 轉寄標頭 |

規則：

1. 文件中最多一個 `signature`、最多一個 `quote`、最多一個 `forwardHeader`；`forwardHeader` 只能緊接在 `quote` 之前。
2. 具型別的節點**不從貼上的 HTML 解析**（避免偽造）；只由主機的 `setDocument`、命令建立。
3. `quote.html` 是不可信內容：編輯器只能以 `sandbox=""`、`srcdoc` 的框架顯示它，顯示用的 HTML 由主機以 `setQuoteDisplay` 提供（`cid:` 已換成 `data:` 網址）；收到之前顯示 `quote.text`。
4. 純文字格式的文件只有 `paragraph`（沒有屬性）、`text`、`hardBreak`。

## 3. 修訂

- 編輯器維持一個整數修訂，初始為 0。每次文件改變（使用者輸入、命令、主機的 `setDocument`／`importHtml`）加一，並送出 `changed`。
- 主機的 `setDocument`、`importHtml` 必須帶**大於**目前修訂的 `revision`，編輯器把修訂設為它（等於主機宣告新的起點）。
- 其他會改變或讀取文件的主機訊息帶主機所知的最新修訂；小於編輯器目前的修訂是過期（`stale-revision`）、大於是不合法。主機收到 `rejected` 的 `stale-revision` 時，以最新的修訂重送或放棄（依操作的語意）。
- **組字中**：輸入法組字期間不送 `changed`，會改變或讀取文件的主機訊息以 `composing` 拒絕；組字結束後送一次 `changed`（內容可能不變）。

## 4. 主機 → 編輯器

| type | 欄位 | 說明 |
|------|------|------|
| `init` | `session`、`format`（`html`｜`plain`）、`spellcheck`（布林）、`language`（BCP 47，拼字檢查用）、`strings`（物件：介面文字，鍵見第 6 節）、`tokens`（物件：CSS 變數名稱到值，只允許 `--md-` 開頭的名稱與色彩、長度、字型的值） | 第一則訊息；之前收到的其他訊息一律拒絕。可以再送一次以改變外觀（tokens、strings），不影響文件 |
| `setDocument` | `revision`、`doc` | 取代整份文件；不符合 schema 時整份拒絕（`invalid-payload`），文件不變 |
| `importHtml` | `revision`、`html` | 以貼上相同的消毒與轉換規則把 HTML 轉為文件並取代整份文件（不產生具型別的節點）；送出 `importReport`（同 `pasteReport` 的欄位） |
| `runCommand` | `revision`、`command`、`args`（依命令，沒有參數時省略） | 見第 5 節的命令表 |
| `setQuoteDisplay` | `sourceMessageId`、`html` | 引文的顯示用 HTML；不改變文件、不帶修訂 |
| `setImageSources` | `sources`（物件：`cid` → 顯示網址，網址必須以主機在 `init` 前約定的虛擬主機開頭） | 內嵌圖片的顯示來源；不改變文件、不帶修訂 |
| `requestContent` | `revision`、`requestId`（`[A-Za-z0-9-]{1,64}`） | 要求目前的內容；編輯器以 `content` 回覆 |
| `setLocked` | `locked`（布林） | 唯讀（寄送等待附件時）；保留焦點與選取 |
| `focus` | `at`（`start`｜`end`｜`restore`） | 把鍵盤焦點交給編輯器 |

## 5. 命令（`runCommand`）

`toggleBold`、`toggleItalic`、`toggleUnderline`、`toggleStrike`、`toggleCode`、`setColor`（`{"color": "c1"…"c10"}` 或 `{"color": null}` 移除）、`setFontSize`（`{"size": "small"|"large"|"huge"|null}`）、`toggleBulletList`、`toggleOrderedList`、`toggleBlockquote`、`indent`、`outdent`、`setAlign`（`{"align": "left"|"center"|"right"}`）、`setLink`（`{"href": "…"}`；沒有選取時以網址為文字插入）、`unsetLink`、`clearFormatting`、`insertHorizontalRule`、`insertImage`（`{"cid", "alt", "width", "height"}`，在游標處插入）、`setSignature`（`{"id", "html", "text"}`：取代既有的簽名；沒有簽名時插在 `forwardHeader`／`quote` 之前，都沒有時插在文件最後；簽名之前補一個空段落）、`removeSignature`、`expandQuote`、`collapseQuote`、`removeQuote`（連同 `forwardHeader`）、`makeQuoteEditable`（把 `quote.html` 依 schema 轉為一般區塊，取代引文節點）、`applyTemplate`（`{"content": [區塊節點…]}`：取代 `signature`、`forwardHeader`、`quote` 以外的所有內容；`content` 不得含具型別的區塊節點）、`nextVariable`、`previousVariable`、`undo`、`redo`、`convertToPlain`、`convertToHtml`。

命令只在符合 schema 時執行；無法執行（例如沒有引文時 `expandQuote`）時回 `rejected` 的 `invalid-payload`。

## 6. 編輯器 → 主機

| type | 欄位 | 說明 |
|------|------|------|
| `ready` | — | 頁面載入、可以接受 `init` |
| `changed` | `revision`、`origin`（`user`｜`host`） | 文件改變；`user` 表示使用者的編輯（用來判斷草稿是否未修改），`host` 表示主機的訊息造成的 |
| `content` | `requestId`、`revision`、`doc`、`html`、`text`、`userText`、`unfilledVariables`（整數） | `html`、`text` 依規格 7.5 第 7 點序列化；`userText` 是不含 `signature`、`quote`、`forwardHeader` 的純文字（送出前檢查「提到附件」用） |
| `selection` | `focused`、`marks`（字串陣列）、`color`、`size`、`align`、`blocks`（字串陣列：游標所在的區塊型別由內到外）、`link`（目前連結的 href 或 null）、`canUndo`、`canRedo`、`inVariable` | 工具列狀態；選取改變時送出（節流到每 100 毫秒最多一次） |
| `pasteReport` | `flattenedTables`、`droppedImages`、`droppedElements`（整數） | 貼上時有內容被攤平或丟棄才送出 |
| `importReport` | 同上 | `importHtml` 完成後一定送出 |
| `imagePasted` | `name`、`mimeType`（`image/png`｜`image/jpeg`｜`image/gif`｜`image/webp`）、`data`（base64，最多 10 MB） | 貼上或拖入的圖片；主機保存為內嵌附件後以 `insertImage` 插入 |
| `filesDropped` | — | 檔案被拖入編輯器；以 `chrome.webview.postMessageWithAdditionalObjects` 附上檔案物件，主機取得路徑後加為附件 |
| `focusLeave` | `direction`（`next`｜`previous`） | 使用者以 Tab 或 Shift+Tab 離開編輯器（範本變數與清單中的 Tab 不算）；焦點交還主機 |
| `requestConfirm` | `action`（`makeQuoteEditable`） | 需要主機以對話框確認的動作；確認後主機送出對應的命令 |
| `rejected` | `reason`（`unknown-type`｜`wrong-session`｜`stale-revision`｜`invalid-payload`｜`composing`｜`not-initialized`）、`rejectedType` | 拒絕主機的訊息 |

介面文字 `strings` 的鍵（主機提供在地化的值）：`quoteExpand`、`quoteCollapse`、`quoteRemove`、`quoteMakeEditable`、`quoteUnavailable`、`variablePlaceholder`、`imageAlt`。

## 7. 安全與資源

- 編輯器頁面的內容安全政策：`default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' <主機約定的虛擬主機> data:; frame-src 'self'; connect-src 'none'; form-action 'none'; base-uri 'none'`；不允許行內樣式，編輯器函式庫注入樣式的功能關閉（`injectCSS: false`）。引文框架以 `srcdoc` 建立，繼承這份政策（無法對外連線）。
- 編輯器沒有對外網路：貼上的遠端圖片不載入、不保留。
- 編輯器不導覽、不開新視窗；連結在編輯器內不可點擊開啟。

## 8. 補充（P07-02 實作後定案，`b32bba2`）

1. **工作階段**：頁面網址帶 `?session=<值>` 時，`ready` 帶這個值，`init` 必須相同；沒帶時 `ready` 不含 `session`，由第一則 `init` 決定。主機一律在網址帶工作階段。
2. **修訂**：`setDocument`、`importHtml` 之後的 `changed` 的修訂等於主機給的修訂（不再加一），`origin` 是 `host`。編輯器送出的訊息只有 `changed` 與 `content` 帶修訂。
3. **讀取時有未回報的編輯**：`requestContent` 到達時若有尚未回報的使用者編輯，編輯器先送 `changed`，再以 `stale-revision` 拒絕；主機以新的修訂重送。
4. 不是物件的訊息以 `invalid-payload` 拒絕，`rejectedType` 為 null。
5. 再次送 `init` 不能改變格式（以 `invalid-payload` 拒絕）；格式只由 `convertToPlain`、`convertToHtml` 改變。
6. **`tokens` 的值**只接受色彩、長度、純數字與字型；含 `ms`、`cubic-bezier` 等值時整則 `init` 被拒，**主機必須先濾掉動態相關的 token**。
7. `strings.imageAlt` 是含 `{alt}` 的範本（例如「圖片：{alt}」，純文字序列化也使用）；`strings.variablePlaceholder` 是含 `{name}` 的範本。
8. **圖片網址**必須以 `https://compose-images.maildesk.invalid/` 開頭（已寫進編輯器頁面的內容安全政策）；主機要以這個虛擬主機提供內嵌圖片。`setImageSources` 每次整份取代；`setQuoteDisplay` 只保留最新的一份。
9. 使用者展開或摺疊引文時回報 `origin: host`，而且不進入復原紀錄（讀引文不使草稿成為已修改）。組字結束一定回報一次 `changed`（`origin: user`），內容可能不變。
10. 純文字格式只接受 `undo`、`redo`、`convertToHtml`、`applyTemplate`；簽名在純文字格式由主機以文字處理。
11. HTML 格式的段落由編輯器輸出時一定帶 `{align, indent}`；主機送入時可以省略（預設值）。純文字格式的段落沒有屬性。
12. **已知限制**：引文框架以 `srcdoc` 建立而繼承編輯器頁面的 `style-src 'self'`，原信的行內樣式與 `<style>` 在編輯器的引文預覽中不生效（只影響顯示，序列化保留原樣）；P07-17 的視覺審查時決定是否調整。
13. 序列化的段落是 `<div>`；小字級輸出 `x-small`；轉寄標頭的標籤以中日韓文字結尾時用全形冒號；`importHtml` 與「改為可編輯」保留 `cid:` 圖片，貼上時丟棄 `cid:` 圖片。14. `runCommand` 造成的改變以 `origin: host` 回報；使用者從工具列或快捷鍵下的格式、連結、插入圖片等命令，由主機自己標記為使用者的修改（P07-07）。
