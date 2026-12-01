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
| `MailDesk.Core` | `net11.0` | 領域模型、狀態機、用例、對外部能力的介面 | 只有基礎類別庫與 `Microsoft.Extensions.*` 的抽象套件 |
| `MailDesk.Infrastructure` | `net11.0` | 設定檔目錄、日誌、單一執行個體、SQLite，以及之後的協定、OAuth、AI 等實作 | Core |
| `MailDesk.Presentation` | `net11.0` | 啟動參數、ViewModel、命令；不含任何 WPF 型別 | Core |
| `MailDesk.DesignSystem` | `net11.0-windows` | 設計 tokens、樣式與共用的 WPF 元件 | 沒有專案相依 |
| `MailDesk.Desktop` | `net11.0-windows` | 進入點、視窗、WebView2 承載、Windows 整合、相依注入組裝 | 以上全部 |

這張表由 `tests/MailDesk.Architecture.Tests` 強制執行：同時檢查專案檔宣告的參考與編譯後組件的實際參考。新增產品專案而沒有對應規則時測試會失敗。規則的來源是 [ADR-0004](adr/0004-solution-structure-and-dependency-rules.md)。

各專案內依功能分資料夾（例如 `Profiles`、`Logging`、`SingleInstance`、`Startup`），不依技術分層命名最上層資料夾。

## 啟動流程

進入點是 `MailDesk.Desktop` 的 `Program.Main`。順序是刻意安排的：任何一步不成立，都在碰到使用者資料之前結束。

1. **解析啟動參數。** 無法辨識的參數讓啟動直接失敗（結束代碼 2），避免打錯選項名稱時悄悄落到真實的設定檔。
2. **決定設定檔目錄。** 由 `--profile` 指定，否則是 `%LOCALAPPDATA%\MailDesk`；路徑正規化後作為識別同一個設定檔的鍵。
3. **確認單一執行個體。** 以設定檔目錄為範圍。已有執行個體時，把自己的啟動參數交給它並等它確認，然後結束（結束代碼 0）；既有的執行個體把主視窗帶到前面。不同的設定檔可以各自執行。
4. **建立設定檔目錄、開啟日誌。**
5. **建立主機與相依注入容器，啟動背景服務。**
6. **套用外觀、顯示主視窗、進入訊息迴圈。**
7. **主視窗關閉後**停止接收喚起通知、停止背景服務、記錄結束代碼。

| 結束代碼 | 意義 |
|----------|------|
| 0 | 正常結束，或已把啟動參數交給既有的執行個體 |
| 1 | 發生未處理的例外，已記錄並結束 |
| 2 | 啟動參數或設定檔目錄不合法；沒有建立或修改任何資料 |
| 3 | 同一個設定檔已有執行個體，但它沒有在時限內回應 |

### 單一執行個體

鎖與傳遞參數的通道是同一個具名管道，名稱由設定檔目錄的雜湊組成。系統保證同名的管道只有一個程序能建立第一個實例，建立成功的就是第一個執行個體；程序結束時由系統回收，當機不會留下無主的鎖。管道只允許同一位使用者連線，訊息有長度上限，單次交換有時限。

### 未處理的例外

一律記錄。介面執行緒上的未處理例外代表程式處於未知狀態，記錄後走正常的關閉流程結束（結束代碼 1），而不是繼續執行；沒有人等待的背景工作失敗只記錄，不結束程式。

目前沒有對使用者顯示的錯誤畫面，這部分與在地化一起在設計系統的階段提供。

## 設定檔目錄

一個設定檔目錄容納單一使用者的全部本機資料。測試與開發只要換一個目錄就與真實資料完全隔離。

| 路徑 | 內容 |
|------|------|
| `logs/` | 診斷日誌 |

資料庫、內容檔案與設定檔的位置在實作儲存時加入，設計見 [ADR-0005](adr/0005-local-storage-and-reactive-data.md)。

## 日誌

- 位置：設定檔目錄的 `logs/maildesk-<日期>.log`。
- 輪替：每天一個檔案；單檔超過 10 MB 時再切分；保留最近 14 個檔案。
- 層級：資訊以上。
- **遮罩：** 每一行在寫入前都先轉成文字再遮罩，所以不論機密出現在訊息、屬性或例外的哪個部分都會被處理。遮罩的對象是驗證標頭的憑證、名稱像密碼或權杖的欄位值、授權流程導回網址中的授權碼、JWT、電子郵件位址的帳號部分（保留網域），以及使用者設定檔路徑中的登入名稱。
- 遮罩是最後一道防線，不是記錄機密的許可。日誌只記錄時間、操作識別、帳號代碼、錯誤分類與耗時，不記錄郵件內容、提示詞、回應或附件，規則見 [ADR-0009](adr/0009-secrets-oauth-and-security-boundaries.md)。

## 介面

- **外殼**使用 WPF 與 WPF-UI（Mica 視窗、標題列、導覽等元件），外觀可跟隨系統或由 `--theme` 指定。設計系統（語意 tokens、郵件專用元件、Gallery）在下一個階段建立，見 [ADR-0003](adr/0003-ui-framework-and-design-system.md)。
- **網頁內容**（郵件閱讀區與撰寫編輯器）使用標準的 WebView2 控制項。它是獨立的子視窗，同一個視窗內的 WPF 元素無法畫在它上面；需要出現在上方的介面以彈出層呈現，或在開啟前把網頁區換成快照。見 [ADR-0012](adr/0012-web-content-hosting-and-overlays.md)。
- **閱讀與撰寫是兩個信任區**：閱讀區承載不可信的郵件 HTML，以沙箱框架與內容安全政策隔離，而且閱讀區的瀏覽器沒有對外網路，它需要的資源都由主機提供；編輯器只載入應用程式自己的資產。見 [ADR-0007](adr/0007-html-rendering-and-compose-editor.md)。網頁資產以 TypeScript 撰寫，放在 `src/web/`，建置期打包，執行期不載入任何外部資源。

## 尚未實作的部分

| 範圍 | 設計紀錄 |
|------|----------|
| 本機儲存、即時查詢、全文搜尋 | [ADR-0005](adr/0005-local-storage-and-reactive-data.md) |
| 帳號、IMAP 同步、操作日誌、寄送 | [ADR-0006](adr/0006-mail-protocols-and-sync-engine.md) |
| HTML 閱讀與撰寫 | [ADR-0007](adr/0007-html-rendering-and-compose-editor.md) |
| AI | [ADR-0008](adr/0008-ai-architecture-and-trust-boundaries.md) |
| 機密保存與 OAuth | [ADR-0009](adr/0009-secrets-oauth-and-security-boundaries.md) |

## 建置

- 目標框架、分析規則與警告視為錯誤集中在根目錄的 `Directory.Build.props`。
- 套件版本集中在 `Directory.Packages.props`，一律釘選確切版本；每個專案都有鎖定檔。
- 所有專案的建置輸出集中在根目錄的 `artifacts/`；以環境變數 `ArtifactsPath` 可以導向別處。
- 指令與前置需求見 [開發指南](DEVELOPMENT.md)，測試見 [測試與驗證](TESTING.md)。
