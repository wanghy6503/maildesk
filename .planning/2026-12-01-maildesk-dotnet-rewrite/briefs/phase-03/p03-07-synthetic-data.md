# P03-07 合成資料產生器與效能基準（Effort：high）

## 目標

以固定種子產生逼真的郵件資料集（多帳號、多資料夾與標籤、中文與英文、長 HTML、附件中繼資料、討論串），經由產品的郵件儲存與寫入者寫進一個設定檔目錄，讓外殼可以 `--profile` 開啟它；並在 PerfLab 加入產品儲存的基準情境。

## 你獨佔的範圍

- `tools/MailDesk.SyntheticMail/`（新專案：類別庫加命令列，命名空間 `MailDesk.SyntheticMail`）
- `tools/MailDesk.PerfLab/Scenarios/` 中你新增的情境檔，以及在 `tools/MailDesk.PerfLab/Program.cs` 的情境清單加入它們
- `tests/MailDesk.Infrastructure.Tests/SyntheticMail/`（或在新專案旁建立測試，回報中說明）
- **例外**（回報中註明）：新專案加入 `MailDesk.slnx`；`tests/MailDesk.Infrastructure.Tests` 與 `tools/MailDesk.PerfLab` 的專案檔加入對新專案的參考（測試因此能用 `MailOracle.Verify` 核對產生的資料庫）。
- 新專案的 `packages.lock.json` 與受影響專案的鎖定檔會跟著改變，這是預期的。

## 規格

`docs/SPEC.md` 第 3 章（資料模型的語意，特別是 3.4 ～ 3.10）；`docs/notes/sqlite-fts-verification.md` 的語料設計（主旨與內文長度、帳號與資料夾分布）；`tools/MailDesk.PerfLab/Corpus/` 的既有語料產生器可以參考或重用。

## 設計要求

1. **資料形狀**：至少三個帳號（一個使用標籤的 Gmail 型帳號、兩個一般 IMAP 帳號），每個帳號有完整的角色資料夾與數個一般資料夾或標籤（含巢狀）；討論串長度的分布有長尾（大多一到三封、少數數十封）；有回覆、全部回覆、轉寄的 References 鏈；有寄給自己（同一資料夾兩份副本）、Gmail 標籤組合、星號、未讀、草稿、垃圾桶與垃圾郵件；中文與英文混合的主旨與內文；部分郵件有長 HTML 內文（數十 KB）與附件中繼資料（不必產生附件內容）；收信時間分布在三年內。內文的內容檔案要真的寫入內容檔案區，讓下載完整性、摘要與全文索引有資料。
2. **規模與參數**：郵件數（至少支援一萬與十萬）、帳號數、種子、輸出的設定檔目錄。同一組參數產生的資料逐位元組相同（時間以參數中的基準時刻為準，不讀系統時間）。
3. **寫入方式**：只經由產品的寫入者與郵件儲存的 API，以約 50 封一個交易、背景優先級寫入，與 Phase 4 的歷史同步相同的路徑。
4. **命令列**：`dotnet run --project tools/MailDesk.SyntheticMail -- --profile <目錄> --messages 10000 --seed 1`；目錄已存在且有資料時拒絕，除非加上覆寫參數。
5. **基準情境**（加入 PerfLab，輸出進既有的報告）：
   - 寫入量：一萬與十萬封的總時間與每秒郵件數、單一交易的 p50／p95。
   - 讀取模型：清單開啟（第一頁）、後續分頁、資料夾窗格的計數查詢，量 p50、p95、最大值。這一項經由讀取契約（`IThreadListSource`、`IMailboxDirectory`）量測，實作以工廠注入；SQLite 的實作在 W2、W3 才完成，你先以範例資料的實作驗證情境本身可以執行，整合時由 Main 換成 SQLite 的實作。

## 驗收條件

- 可產生一萬與十萬封資料集；產生後以從頭計算核對計數（使用郵件儲存提供的從頭計算）一致；同一組參數產生兩次的資料庫內容相同（比較方式寫在回報中）。
- 產生的目錄配置與 `ProfileLayout` 一致（資料庫、內容檔案區的位置），外殼以 `--profile` 開啟它的端對端驗證由 P03-06 負責。
- 寫入量的基準報告已輸出；讀取模型的情境以範例資料可以執行。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過，你的測試全部通過。

## 禁止

- 不修改產品程式（`src/`）；需要郵件儲存提供額外的 API 時在回報中提出。

## 可用的 API

讀 `briefs/phase-03/w2-storage-core-api.md`（與本檔同一資料夾）。

- 建立資料庫：`ProfileLayout.Resolve(目錄)`、`new StorageConnectionFactory(layout.DatabaseFile)`、`MigrationRunner(...).Migrate()`、`new StorageWriter(connections, [mailStore], TimeProvider, logger)`；`MailStore` 必須當成交易參與者。全文索引（P03-08）與你平行開發，產生器先不含它，整合時由 Main 加上。
- 內文：以 `ContentStore(layout.ContentDirectory, logger)` 寫入後，用 `WritePartContent` 參照；摘要以 `SetSnippet` 寫入。
- 從頭計算的核對：`tests/.../Storage/Mail/MailOracle.cs` 是測試端的 `internal` 實作。你的測試在 Infrastructure 測試專案中可以直接使用它核對產生的資料庫。
- 產生器與時間：以參數中的基準時刻建立固定的 `TimeProvider`（`MailStore` 用它記錄抓取時間等），不要使用系統時間。
