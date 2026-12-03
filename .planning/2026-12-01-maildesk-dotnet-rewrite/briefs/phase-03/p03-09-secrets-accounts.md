# P03-09 機密與帳號設定（Effort：high）

## 目標

實作以 DPAPI 逐項加密的機密儲存，以及帳號連線設定（帶版本的 JSON，只含機密的參照）的讀寫，並證明機密不會出現在資料庫、設定檔與日誌中。Phase 4 的帳號建立與 OAuth 流程會直接使用這兩個元件。

## 你獨佔的範圍

- `src/MailDesk.Infrastructure/Secrets/`、`src/MailDesk.Infrastructure/Accounts/`
- `src/MailDesk.Core/Accounts/`（新資料夾）：帳號連線設定的模型與機密參照的型別，Presentation 之後會在帳號設定畫面使用；Core 不能參考任何儲存或加密套件。
- 對應的測試資料夾：`tests/MailDesk.Infrastructure.Tests/Secrets/`、`tests/MailDesk.Infrastructure.Tests/Accounts/`、`tests/MailDesk.Core.Tests/Accounts/`
- **例外**：你可以在 `Directory.Packages.props` 加入 `<PackageVersion Include="System.Security.Cryptography.ProtectedData" Version="11.0.0" />`，並在 `src/MailDesk.Infrastructure/MailDesk.Infrastructure.csproj` 加入對它的參考；這是唯一允許修改的共用檔案，回報中註明。

## 規格

`docs/SPEC.md` 3.1、3.16（全部）、3.17 的 D13、3.20 的對應列；`docs/adr/0009-secrets-oauth-and-security-boundaries.md` 第 1 ～ 4、8、15 點。帳號列（`account` 資料表）的建立與刪除屬於 P03-03；你只讀寫 `account.settings` 欄位。

## 設計要求

1. **機密儲存**：每個機密一個檔案 `secrets/<識別碼>.bin`（位置由 `ProfileLayout.SecretsDirectory` 提供，使用時才建立）。識別碼是隨機產生的不透明值，以 Core 中的值型別表示並驗證格式（路徑只由驗證過的識別碼組成）。內容以 DPAPI（目前使用者範圍）加密，熵值包含識別碼。寫入是原子的：暫存檔加取代；取代被其他程式短暫佔用時參考 `JsonSettingsStore` 的短暫重試作法。
2. **讀取結果**是「值」、「不存在」、「無法解密」三者之一（以型別表達，不以例外表達常態結果）。無法解密的檔案不被讀取、建立、刪除以外的任何操作改變；只有明確的取代（使用者重新驗證成功後呼叫）會覆寫它。沒有任何「修復」或「重設」的自動路徑。
3. **平台**：Infrastructure 的目標框架是跨平台的 `net11.0`，DPAPI 只在 Windows 可用。以平台分析器能接受的方式處理（例如在建構時以 `OperatingSystem.IsWindows()` 檢查並在其他平台明確擲出不支援的例外），不得以關閉分析器警告了事。
4. **帳號連線設定**：Core 中的模型涵蓋收信與寄信伺服器各自的主機、連接埠、安全性（連線即加密、STARTTLS、不加密）、使用者名稱、驗證方式（密碼、OAuth 2.0）與機密參照；JSON 帶版本編號。讀寫以 `IStorageWriter`／`IStorageReader` 存取 `account.settings`，寫入要記錄 `AccountChanged`。讀到無法解析或較新版本的設定時回報為「需要重新設定」的結果，不覆寫原內容；列舉值以名稱保存，讀到不認得的值時的處理要與 `JsonSettingsStore` 的規則一致或在回報中說明差異。
5. **移除帳號時的機密清理**：提供「列出某個帳號設定參照的所有機密」與「刪除這些機密」的方法，讓帳號移除的流程（之後由 Phase 4 串起來）可以在刪除帳號列之前呼叫。
6. **不出現機密**：機密值不得出現在例外訊息、`ToString()`、日誌與 JSON 中；模型的 `ToString()` 不輸出機密參照以外的敏感資料。
7. **日誌**：`Microsoft.Extensions.Logging` 的 `ILogger` 與 `[LoggerMessage]`；只記錄機密識別碼的前幾碼與錯誤分類。

## 驗收條件

- 機密：建立後讀回相同的值；檔案改名成另一個識別碼後讀取得到「無法解密」；檔案內容被破壞時得到「無法解密」且檔案位元組不變；不存在得到「不存在」；取代與刪除；寫入途中失敗（暫存檔殘留）不影響既有的值。
- 機密不出現在設定檔與日誌：以實際的 `JsonSettingsStore` 與檔案日誌（`FileLogging`）各寫入一次含帳號設定的流程後，掃描設定檔、日誌檔與資料庫（以 `TestStorage` 的連線查詢所有文字欄位）都找不到機密的明文；機密檔案本身也不含明文。
- 解不開的機密回報為需要重新驗證，不被空值覆寫：有測試證明讀到「無法解密」之後，任何讀取與設定寫入都不改變該檔案。
- 帳號設定：往返序列化、版本與無法解析的處理、不認得的列舉值。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過，你的測試全部通過。

## 禁止

- 不修改契約檔、`0001_initial.sql`、`TestStorage.cs`、`ProfileLayout.cs`。
- 不實作 OAuth 流程、帳號建立的使用者介面、連線測試（Phase 4）。
