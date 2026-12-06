# 架構

本文件描述 MailDesk **目前已經實作**的結構，以及尚未實作的部分記錄在哪一份決策紀錄。每一項選擇的理由在 [架構決策紀錄](adr/README.md)，這裡只說明現況。

## 概觀

MailDesk 是單一程序的 Windows 桌面應用程式。介面以 WPF 繪製，郵件內容與編輯器以 WebView2 呈現；同步、寄送、排程與 AI 工作以背景服務執行在同一個程序內。

```mermaid
flowchart TD
    Desktop["MailDesk.Desktop<br/>視窗、WebView2 承載、Windows 整合、啟動組裝"]
    Presentation["MailDesk.Presentation<br/>ViewModel、命令、工作脈絡"]
    DesignSystem["MailDesk.DesignSystem<br/>設計 tokens、樣式、WPF 元件"]
    Infrastructure["MailDesk.Infrastructure<br/>儲存、郵件協定、日誌等實作"]
    Core["MailDesk.Core<br/>領域模型、狀態機、用例、對外部能力的介面"]

    Desktop --> Presentation
    Desktop --> DesignSystem
    Desktop --> Infrastructure
    Desktop --> Core
    Presentation --> Core
    Infrastructure --> Core
```

## 專案與相依方向

| 專案 | 目標框架 | 責任 | 可以相依 |
|------|----------|------|----------|
| `MailDesk.Core` | `net11.0` | 讀取契約與它的模型、設定儲存的介面；之後的領域模型、狀態機與用例 | 只有基礎類別庫與 `Microsoft.Extensions.*` 的抽象套件 |
| `MailDesk.Infrastructure` | `net11.0` | 設定檔目錄、日誌、單一執行個體、設定儲存、範例資料，以及之後的儲存、協定、OAuth、AI 等實作 | Core |
| `MailDesk.Presentation` | `net11.0` | 啟動參數、在地化、偏好、命令系統、工作脈絡、ViewModel；不含任何 WPF 型別 | Core |
| `MailDesk.DesignSystem` | `net11.0-windows` | 設計 tokens、主題服務、樣式與共用的 WPF 元件 | 沒有專案相依 |
| `MailDesk.Desktop` | `net11.0-windows` | 進入點、視窗、把按鍵與 ViewModel 接到介面的轉接、Windows 整合、相依注入組裝 | 以上全部 |

這張表由 `tests/MailDesk.Architecture.Tests` 強制執行：同時檢查專案檔宣告的參考與編譯後組件的實際參考。新增產品專案而沒有對應規則時測試會失敗。規則的來源是 [ADR-0004](adr/0004-solution-structure-and-dependency-rules.md)。

各專案內依功能分資料夾，不依技術分層命名最上層資料夾：

| 專案 | 資料夾 |
|------|--------|
| Core | `Mailbox`（讀取契約）、`Mail`（郵件識別碼的配置、識別鍵、參照取樣）、`Accounts`（帳號連線設定與 OAuth 用戶端、機密與連線憑證的介面、錯誤分類、OAuth 登入與用戶端登錄的介面、帳號用例與登入檢查的介面、帳號狀態的投影；`Providers` 供應者描述與自動帶入）、`Sync`（同步的契約型別、同步規劃器、帳號同步的狀態與控制介面）、`Content`（內文、附件與原始郵件的下載請求與結果）、`Settings`、`Compose`（寄件身分與我的位址、回覆與轉寄的推導、主旨前綴、References、`mailto:`、Message-ID、送出前檢查等純函式；`Drafts` 草稿服務的契約、`Identities`、`Recipients`、`Signatures`、`Templates`）、`Sending`（提交與寄件副本的狀態表、待寄匣的讀取與命令的介面；`Freezing` 凍結的介面）、`Scheduling`（本機排程的模型、讀取與重新評估的介面） |
| Infrastructure | `Profiles`、`Logging`、`SingleInstance`、`Settings`、`SampleData`、`Storage`（`Core` 儲存核心、`Mail` 郵件儲存、`Content` 內容檔案區、`Search` 全文索引、`Recipients` 收件者歷史與自動完成、`Drafts` 本機草稿與草稿同步的記錄、`Identities` 寄件身分、`Signatures` 簽名與內嵌圖片、`Templates` 範本、`Migrations` 移轉指令稿）、`Accounts`（帳號設定與連線憑證的來源、帳號用例、登入檢查、機密清理）、`Secrets`、`OAuth`（授權碼流程、轉址接收器、權杖管理、用戶端登錄）、`Protocols`（IMAP 配接器與 IMAP、SMTP 的連線建立）、`Mime`（摘要到寫入模型的對應、部分的角色、解碼與摘要；`Composing` MIME 組裝與規範形式）、`Sync`（同步執行者、帳號監督者、同步檢查點的讀寫、伺服器與資料庫的比對；`Outbound` 寄出類工作的掛勾）、`Downloads`（內文與附件的按需下載、背景預抓）、`Compose`（草稿服務：建立與推導、引文的下載與消毒、附件；`Sync` 草稿同步）、`Sending`（寄送的儲存與狀態轉換、寄送排程的處理常式；`Freezing` 凍結、`Transport` SMTP 傳輸與寄送工作者、`SentCopy` 寄件副本與核對、`PostSend` 送出後的處理）、`Scheduling`（本機排程服務與儲存） |
| Presentation | `Startup`、`Localization`、`Settings`、`Commands`、`CommandPalette`、`ShortcutHelp`、`Workspace`、`Mailbox`、`Reading`、`Compose`（撰寫檢視的 ViewModel、自動儲存、撰寫與格式命令、開啟撰寫檢視的入口；`Editor` 編輯器頁面的協定與連線、`Recipients` 收件者欄位、`Management` 身分、簽名與範本的管理）、`Drafts`（草稿卡片的動作、當機復原的通知）、`Sending`（送出前檢查與凍結的協調、倒數、延後寄送的選擇器）、`Outbox`（待寄匣） |
| DesignSystem | `Tokens`、`Theming`、`Themes`、`Interaction`、`Overlays`，以及各類元件的樣式 |
| Desktop | `Startup`、`Localization`、`Input`、`CommandPalette`、`ShortcutHelp`、`Compose`（內嵌撰寫區與獨立撰寫視窗、編輯器的 WebView2 主機、收件者欄位的檢視、`Management` 管理視窗）、`Sending`（延後寄送的視窗）、`Outbox`（待寄匣的檢視） |

## 啟動流程

進入點是 `MailDesk.Desktop` 的 `Program.Main`。順序是刻意安排的：任何一步不成立，都在碰到使用者資料之前結束。

1. **解析啟動參數。** 無法辨識的參數讓啟動直接失敗（結束代碼 2），避免打錯選項名稱時悄悄落到真實的設定檔。錯誤寫到標準錯誤並以訊息視窗列出；這時還讀不到語言偏好，訊息使用系統的介面語言。
2. **決定設定檔目錄。** 由 `--profile` 指定，否則是 `%LOCALAPPDATA%\MailDesk`；路徑正規化後作為識別同一個設定檔的鍵。
3. **確認單一執行個體。** 以設定檔目錄為範圍。已有執行個體時，把自己的啟動參數交給它並等它確認，然後結束（結束代碼 0）；既有的執行個體把主視窗帶到前面。不同的設定檔可以各自執行。
4. **建立設定檔目錄、開啟日誌。**
5. **建立主機與相依注入容器，讀取設定檔。** 設定檔損壞或由較新的版本寫入時改名保留為備份並以預設值繼續；讀不到（例如被其他程式鎖住）時不繼續啟動。
   郵件資料庫在這一步之後、主視窗出現之前以移轉執行器升到最新版本（升級前備份）；資料庫的版本比應用程式新或移轉失敗時不繼續啟動（結束代碼 1），資料庫不被修改。程式一開始就設定 MIME 解析（登錄字碼頁的編碼提供者、放寬單一標頭的長度上限），Big5、GB18030 的郵件才能解碼。
   主機在移轉之後才啟動，它的背景服務依序是儲存的維護、同步的監督者（為每個啟用的帳號啟動同步執行者）、內容的預抓與機密的清理、本機排程（先把錯過的排程標為已錯過）與寄送工作者（先把上次在提交中結束的寄送標為結果待確認）；範例資料沒有郵件資料庫，也沒有帳號、同步、草稿與寄送。
6. **決定介面文化。** 依語言偏好，在建立任何介面物件之前決定；執行期間不再切換。
7. **套用外觀、顯示主視窗、進入訊息迴圈。** 外觀由主題服務依保存的偏好套用；`--theme` 只影響本次執行。系統從睡眠恢復時通知同步重設退避並重新連線；恢復與系統時間改變時也讓本機排程重新評估，睡眠跨過的排程因此是已錯過，不會在醒來後補做。
8. **主視窗關閉後**停止接收喚起通知、停止背景服務（與啟動相反的順序：寄送工作者（正在提交的寄送最多等 10 秒，仍未完成時中斷，下次啟動時是結果待確認）、本機排程、機密的清理、內容的預抓、帳號同步（IDLE 以 DONE 結束、連線登出）、內容檔案的清理與每小時的快取回收；孤兒郵件由同步執行者依帳號清除），在背景執行緒上把寫入佇列中剩下的請求執行完再關閉資料庫，記錄結束代碼。

以 `--unattended` 啟動時，任何一步都不顯示會等待使用者回應的視窗，只以結束代碼、標準錯誤與日誌表達結果；自動化測試都使用它。

| 結束代碼 | 意義 |
|----------|------|
| 0 | 正常結束，或已把啟動參數交給既有的執行個體 |
| 1 | 發生未處理的例外，或在主視窗出現之前啟動失敗；已記錄並結束 |
| 2 | 啟動參數或設定檔目錄不合法；沒有建立或修改任何資料 |
| 3 | 同一個設定檔已有執行個體，但它沒有在時限內回應 |

### 單一執行個體

鎖與傳遞參數的通道是同一個具名管道，名稱由設定檔目錄的雜湊組成。系統保證同名的管道只有一個程序能建立第一個實例，建立成功的就是第一個執行個體；程序結束時由系統回收，當機不會留下無主的鎖。管道只允許同一位使用者連線，訊息有長度上限，單次交換有時限。

### 未處理的例外

一律記錄。介面執行緒上的未處理例外代表程式處於未知狀態，記錄後以訊息視窗告知使用者並指出日誌的位置，再走正常的關閉流程結束（結束代碼 1），而不是繼續執行；沒有人等待的背景工作失敗只記錄，不結束程式。主視窗出現之前的失敗以同樣的方式處理。

這些訊息視窗使用系統原生的訊息視窗：這時主題與應用程式資源可能還沒有載入，或已處於未知狀態。

## 設定檔目錄

一個設定檔目錄容納單一使用者的全部本機資料。測試與開發只要換一個目錄就與真實資料完全隔離。

| 路徑 | 內容 |
|------|------|
| `logs/` | 診斷日誌 |
| `settings.json` | 使用者的設定 |
| `settings.backup-<時間>.json` | 無法使用而被保留下來的設定檔 |
| `mail.db`（與 `-wal`、`-shm`） | 郵件資料庫 |
| `content/` | 以內容雜湊定址的郵件內容與附件 |
| `secrets/` | 逐項以 DPAPI 加密的機密，一個機密一個檔案 |
| `backups/` | schema 移轉之前的資料庫備份，保留最近三份 |

## 設定

設定檔是一個 JSON 檔：版本編號加上依名稱分開的區段。儲存不認識任何區段的型別；每個功能自行定義自己的區段（外觀、語言、快捷鍵、版面），以區段名稱讀寫。

- 介面在 Core（`ISettingsStore`），檔案實作在 Infrastructure。
- 整份內容在開啟時讀進記憶體；每次寫入先完整寫到暫存檔再取代原檔。
- 讀到較舊的版本時依序套用升級步驟；讀到無法解析或較新版本的檔案時改名保留，以預設值開始，並讓介面得知以便告知使用者。
- 單一區段無法還原成要求的型別時，只有該區段使用預設值。

## 本機儲存

規則在 [規格第 3 章](SPEC.md#3-領域模型資料不變條件與儲存)，理由在 [ADR-0005](adr/0005-local-storage-and-reactive-data.md)。程式在 `MailDesk.Infrastructure.Storage`。

```mermaid
flowchart LR
    Caller["同步、使用者操作、維護"] -->|寫入請求（優先級、來源）| Writer["單一寫入者<br/>專用執行緒、一條連線"]
    Writer -->|交易中| Mail["郵件儲存<br/>寫入並記下被動到的郵件與討論串"]
    Writer -->|提交前，依登錄順序| Recompute["郵件儲存的重算<br/>旗標、討論串、成員關係、計數"]
    Recompute --> Search["全文索引<br/>整列重寫被動到的郵件"]
    Search -->|提交| Feed["變更集"]
    Feed --> Live["即時查詢、資料夾窗格"]
    Live -->|唯讀連線| Reader["讀取端"]
```

- **儲存核心**（`Storage/Core`）：唯一的寫入連線在專用執行緒上，依優先級（互動、同步、背景）執行請求，每個請求一個 `BEGIN IMMEDIATE` 交易；提交之前依登錄順序呼叫交易參與者，任何一步擲出例外就回復整個交易。提交之後依序發布變更集（帶有受影響的帳號、集合、討論串與郵件，討論串另帶交易前後所屬的集合）。讀取以唯讀連線池在讀取交易中執行。啟動時由移轉執行器把資料庫升到最新版本，升級前先備份；寫入佇列清空時執行截斷式檢查點。
- **郵件儲存**（`Storage/Mail`）：寫入方法只寫原始的事實（郵件、副本、標籤、MIME 部分）並記下被動到的郵件與討論串；它同時是第一個交易參與者，在提交前重算郵件的旗標、整列重算討論串與它在各集合的成員關係，再以成員關係的新舊差異更新集合的計數。成員關係只由一個函式計算，之後的待辦意圖只需要改那裡。隨機操作測試在每一步把結果與測試端獨立實作的從頭計算比對。
- **全文索引**（`Storage/Search`）：第二個交易參與者，對交易中新增、下載了內文或被清除的郵件，在同一個交易中整列重寫兩個不存內容的 FTS5 索引；索引的 rowid 就是郵件識別碼，而郵件識別碼由收信時間產生，所以依 rowid 由新到舊列舉就是依時間由新到舊。
- **內容檔案區**（`Storage/Content`）：資料庫之外以 SHA-256 定址的檔案。寫入先完成檔案再由交易參照；清理依所有參照來源的聯集，只刪除本次啟動之前建立、而且本次執行沒有寫入過的檔案。
- **機密與帳號設定**（`Secrets`、`Accounts`）：機密是 `secrets/` 下各自以 DPAPI 加密的檔案，資料庫只存參照；帳號的連線設定是存在帳號列的帶版本 JSON。
- **當機一致性**以真的強制終止寫入程序的測試驗證（`tests/MailDesk.StorageCrashHost`），見 [測試與驗證](TESTING.md)。

## 在地化

- 介面文字放在資源檔，預設語言是台灣繁體中文，並提供英文。每個功能資料夾擁有自己的資源檔，經由 `StringTable` 取得；XAML 以標記延伸取得同一份文字。
- 語言在啟動時決定（跟隨系統、台灣繁體中文、英文），變更在下次啟動時生效。
- **假語系**（`--pseudo-locale`）把每段文字加上標記並加長，用來在截圖中找出沒有經過資源檔的文字與容不下較長翻譯的版面。
- 架構測試掃描整個 `src/`：程式碼與 XAML 中不得有寫死的中日韓文字，每個資源檔都要有索引鍵與預留位置相同的英文版本。範例資料的郵件內容是資料，不在此限。

## 日誌

- 位置：設定檔目錄的 `logs/maildesk-<日期>.log`。
- 輪替：每天一個檔案；單檔超過 10 MB 時再切分；保留最近 14 個檔案。
- 層級：資訊以上。
- **遮罩：** 每一行在寫入前都先轉成文字再遮罩，所以不論機密出現在訊息、屬性或例外的哪個部分都會被處理。遮罩的對象是驗證標頭的憑證、名稱像密碼或權杖的欄位值、授權流程導回網址中的授權碼、JWT、電子郵件位址的帳號部分（保留網域），以及使用者設定檔路徑中的登入名稱。
- 遮罩是最後一道防線，不是記錄機密的許可。日誌只記錄時間、操作識別、帳號代碼、錯誤分類與耗時，不記錄郵件內容、提示詞、回應或附件，規則見 [ADR-0009](adr/0009-secrets-oauth-and-security-boundaries.md)。

## 設計系統

規格在 [設計系統](design/DESIGN_SYSTEM.md)，這裡說明它如何運作。

- **單一來源。** 所有 token 定義在 `src/MailDesk.DesignSystem/Tokens/tokens.json`。`tools/MailDesk.TokenGenerator` 由它產生 WPF 的資源字典（淺色、深色、高對比的色彩，非色彩的 token，兩種密度）與網頁用的 CSS 變數；產生物簽入存放庫，測試逐位元組比對它們與來源是否一致。
- **對比由測試保證。** 來源檔列出必須達到最低對比的前景與背景配對，測試在淺色與深色主題逐一計算。修改任何色值只要讓一組低於門檻，測試就失敗。
- **單一入口字典。** 應用程式與 Gallery 只合併 `Themes/MailDesk.xaml`，它依固定順序合併 WPF-UI 的字典、token 字典、橋接字典與各類元件的樣式。
- **主題服務**在執行期依外觀設定（主題、強調色來源、密度、字級）與系統狀態替換入口字典中會變動的部分，所有以動態資源參考 token 的介面即時更新。它同時處理：
  - 系統啟用對比主題時一律改用高對比，色值取自系統目前的系統色。
  - 使用系統強調色時，先把它調整到符合對比要求再套用。
  - 系統關閉動畫效果時，動態時間歸零。
  - 提供目前生效的 CSS 變數，供網頁內容使用。
- **橋接字典**把 WPF-UI 調色盤中的強調色、文字色與選取色指向 MailDesk 的 token，未改寫樣式的 WPF-UI 控制項因此使用相同的顏色。它由主題服務依目前的實際色值在程式中建立。
- **互動狀態。** 樣式以設計系統自己的附加屬性判斷滑過、按下與鍵盤焦點，而不是直接使用只能由真實輸入改變的屬性；Gallery 因此可以在靜態截圖中強制呈現任何一種狀態。
- **Gallery**（`tools/MailDesk.Gallery`）以反射探索頁面，逐一展示元件與狀態，並以一個指令輸出每頁在各種外觀組合下的截圖。用法見 [Gallery](notes/gallery.md)。

## 命令系統

所有使用者操作都經由單一的命令登錄表（`MailDesk.Presentation.Commands`），快捷鍵、選單、命令列與命令面板共用同一個來源。行為的規則在 [規格 2.6 與 2.7](SPEC.md#26-命令)。

- **定義與執行分開。** 登錄表保存每個命令的識別字、標題、圖示、作用域與需要的作用對象；執行者由擁有該功能的模組在組裝時綁定。組裝完成後可以檢查是否有命令既沒有執行者也沒有可用性規則。
- **可用性一定附帶原因。** 命令是否可用由作用對象與帳號狀態計算，與畫面上有沒有對應的按鈕無關。不可用的按鈕看起來是停用的但仍可取得焦點；使用者啟動它時，由命令系統回應並說明原因。按鈕與快捷鍵走同一條路徑。
- **按鍵解析**是不含 WPF 的邏輯：輸入是按鍵、焦點所在的作用域、焦點是否在文字輸入控制項、是否正在組字、是否有強制回應的覆蓋介面；輸出是已執行、不可用加原因、等待序列的下一鍵，或未處理。桌面專案只負責把 WPF 的按鍵事件轉成這個輸入。
- **Esc** 是一張有順序的表，一次只處理第一個成立的項目；它需要的工作區狀態由外殼經由一個介面提供。
- **快捷鍵**有 Outlook 與 Gmail 兩個範本、單鍵快捷鍵的開關與使用者自訂；衝突在保存前偵測。

## 工作脈絡與讀取契約

- **讀取契約**（`MailDesk.Core.Mailbox`）是介面取得資料的唯一途徑：帳號與資料夾樹、依檢視描述開啟的討論串清單即時查詢、討論串內容。清單查詢以游標向後延伸，變動以識別碼回報新增、更新、移除（含原因）與順序，並帶有世代編號讓呼叫端丟棄過期的結果。有兩個實作：郵件資料庫（`Storage/Lists` 的清單即時查詢、`Storage/Reading` 的資料夾窗格與討論串內容，由 `AddMailboxStorage` 一次註冊），以及 `--sample-data` 使用的記憶體內範例資料（不開啟資料庫）。
- **工作脈絡**（`MailDesk.Presentation.Workspace`）是不含 WPF 的模型：目前的檢視、選取（含錨點與前導項目）、閱讀窗格的位置與可見性、返回堆疊、每個檢視的狀態保存、焦點區域的循環，以及命令作用對象的解析。清單控制項不保存選取，只把滑鼠與鍵盤輸入轉成對這個模型的呼叫。規則在 [規格 2.1 到 2.5](SPEC.md#21-工作區與檢視)，理由在 [ADR-0013](adr/0013-workspace-interaction-model.md)。
- **ViewModel**（`Mailbox`、`Reading`）訂閱讀取契約並把變動增量套用到集合；介面執行緒的切換由建構時傳入的同步內容決定，測試中使用同步的實作。

## 撰寫、草稿與寄送

規則在 [規格第 7、8 章](SPEC.md#7-撰寫與草稿)，理由在 [ADR-0016](adr/0016-compose-drafts-and-sending.md)。以範例資料啟動時沒有草稿服務與寄送，撰寫與寄送的命令不可用。

```mermaid
flowchart LR
    Compose["撰寫檢視<br/>Presentation.Compose"] -->|IDraftService| Drafts["草稿服務<br/>Infrastructure.Compose"]
    Drafts --> DraftStore["本機草稿<br/>Storage/Drafts"]
    Compose -->|IComposeSendHandler| Coordinator["寄送的協調<br/>Presentation.Sending"]
    Coordinator -->|ISendFreezer| Freezer["凍結<br/>Sending/Freezing"]
    Freezer --> Assembler["MIME 組裝<br/>Mime/Composing"]
    Freezer --> Submissions["寄送的儲存與狀態轉換<br/>Sending"]
    Scheduler["本機排程<br/>Scheduling"] -->|IScheduleHandler| Submissions
    Submissions --> Worker["寄送工作者<br/>Sending/Transport"]
    Worker -->|SMTP| Server["郵件伺服器"]
    Actor["同步執行者<br/>Sync"] -->|IOutboundWorkSource| Outbound["草稿同步、寄件副本、送出後的處理<br/>Compose/Sync、Sending/SentCopy、Sending/PostSend"]
    Outbound -->|IMAP| Server
    Outbox["待寄匣<br/>Presentation.Outbox"] -->|ISubmissionReader、ISubmissionCommands| Submissions
```

- **契約與純規則在 Core。** `Compose` 的推導（回覆的收件者、主旨前綴、References、身分的選擇、`mailto:`、初始的文件）與送出前檢查是不讀資料庫的純函式；草稿、身分、簽名、範本與收件者建議的服務介面在它的子資料夾。`Sending` 是提交與寄件副本的狀態表、待寄匣的讀取（`ISubmissionReader`）與命令（`ISubmissionCommands`、`ISentCopyCommands`），`Sending/Freezing` 是凍結（`ISendFreezer`）；`Scheduling` 是排程的讀取與重新評估。Presentation 只經由這些介面使用撰寫與寄送。
- **草稿。** `Compose` 的草稿服務建立草稿（下載並消毒引文、複製來源的附件與內嵌資源）、保存修訂、捨棄與當機復原；資料在 `Storage/Drafts`。本機草稿郵件與被取代的伺服器副本由郵件儲存的重算維護，所以清單、計數與閱讀區不需要另一個來源。
- **寄出類工作。** 需要 IMAP 的工作由帳號的同步執行者在操作日誌與資料夾命令之後執行，不另外建立連線：每一種工作實作 `IOutboundWorkSource`（`Sync/Outbound`），依 `OutboundWorkOrder` 先草稿同步（`Compose/Sync`）、再寄件副本（`Sending/SentCopy`，含結果待確認的核對與 `Sending/PostSend` 的送出後的處理）。送出後的已回覆、已轉寄與封存是來源為自動的批次，經過操作日誌送出。
- **寄送。** `Sending/Freezing` 在一個交易中組裝規範形式的 MIME（`Mime/Composing`）、寫入快照、建立寄送並把草稿改為已提交；`Sending` 的儲存以目前的狀態為條件執行每一個轉換，介面與排程的要求都是這樣的轉換。`Sending/Transport` 的寄送工作者（主機服務）逐帳號依序、每次以新的 SMTP 連線提交，並依傳送進度分類結果。
- **本機排程。** `Scheduling` 的排程服務（主機服務）只為最早到期的排程設一個計時器；處理常式依種類以 `IScheduleHandler` 登錄（寄送的是 `Sending` 的寄送排程處理常式），排程的狀態與擁有者的轉換在同一個交易中寫入。之後的稍後處理與提醒以新的種類加入。
- **介面。** Presentation 的 `ComposeLauncher` 是開啟撰寫檢視的唯一入口（`IComposeLauncher`），擁有所有開啟中的撰寫檢視；顯示由 Desktop 的 `Compose` 承載（閱讀區下方的內嵌撰寫區、獨立撰寫視窗）。`Sending` 的寄送協調處理送出前檢查、等待附件、凍結與倒數通知；`Outbox` 是待寄匣。編輯器以標準的 WebView2 控制項承載 `src/web/src/editor` 的網頁資產，使用自己的使用者資料夾，只提供編輯器的資產與已登錄的圖片，其他請求與導覽一律拒絕；收件者欄位的控制項在 DesignSystem 的 `Mail`。

## 介面

- **外殼**使用 WPF 與 WPF-UI（Mica 視窗、標題列、導覽等元件），建立在上述的設計系統之上，見 [ADR-0003](adr/0003-ui-framework-and-design-system.md)。
- **網頁內容**（郵件閱讀區與撰寫編輯器）使用標準的 WebView2 控制項。它是獨立的子視窗，同一個視窗內的 WPF 元素無法畫在它上面；需要出現在上方的介面以彈出層呈現，或在開啟前把網頁區換成快照。見 [ADR-0012](adr/0012-web-content-hosting-and-overlays.md)。
- **閱讀與撰寫是兩個信任區**：閱讀區承載不可信的郵件 HTML，以沙箱框架與內容安全政策隔離，而且閱讀區的瀏覽器沒有對外網路，它需要的資源都由主機提供；編輯器只載入應用程式自己的資產。見 [ADR-0007](adr/0007-html-rendering-and-compose-editor.md)。網頁資產以 TypeScript 撰寫，放在 `src/web/`，建置期打包，執行期不載入任何外部資源。

## 尚未實作的部分

| 範圍 | 設計紀錄 |
|------|----------|
| AI | [ADR-0008](adr/0008-ai-architecture-and-trust-boundaries.md) |
| OAuth（機密保存已實作，見「本機儲存」） | [ADR-0009](adr/0009-secrets-oauth-and-security-boundaries.md) |
| 搜尋介面與查詢語法（全文索引已實作） | [ADR-0005](adr/0005-local-storage-and-reactive-data.md) |

## 建置

- 目標框架、分析規則與警告視為錯誤集中在根目錄的 `Directory.Build.props`。
- 套件版本集中在 `Directory.Packages.props`，一律釘選確切版本；每個專案都有鎖定檔。
- 所有專案的建置輸出集中在根目錄的 `artifacts/`；以環境變數 `ArtifactsPath` 可以導向別處。
- 指令與前置需求見 [開發指南](DEVELOPMENT.md)，測試見 [測試與驗證](TESTING.md)。
