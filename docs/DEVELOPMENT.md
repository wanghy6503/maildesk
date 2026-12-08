# 開發指南

本文件說明建置與驗證 MailDesk 所需的環境，以及日常使用的指令。

## 前置需求

下表的「實測版本」是 2026-12-01 在開發機上確認可用的版本，不是最低需求。

| 工具 | 實測版本 | 用途 | 何時需要 |
|------|----------|------|----------|
| Windows | 11 Pro 10.0.26300（x64） | 執行與驗收平台 | 一律需要 |
| .NET SDK | 11.0.100 | 建置、測試、格式檢查 | 一律需要 |
| PowerShell | 7.6.10 | 執行 `scripts/` 下的指令稿 | 一律需要 |
| Git | 2.55.0 | 版本控制 | 一律需要 |
| WebView2 Runtime（Evergreen） | 158.0.4370.45 | 顯示 HTML 郵件與編輯器 | 執行應用程式與網頁內容測試 |
| Node.js／npm | 24.22.1／11.19.1 | 建置閱讀頁與編輯器的網頁資產（只在建置期使用） | 建置網頁資產 |
| Docker | 29.9.3（Linux 容器） | 啟動 IMAP 測試伺服器 | 協定整合測試 |
| Visual Studio 2022 建置工具（含 VC x64） | 17.14 | 建置隨附的原生元件（`tools/opencc`） | 升級 OpenCC 時 |

### .NET SDK

SDK 版本由存放庫根目錄的 `global.json` 釘選為 `11.0.100`，並允許使用同一個主要版本內較新的 SDK。安裝方式：

```powershell
winget install --id Microsoft.DotNet.SDK.11 --exact
```

在存放庫根目錄執行 `dotnet --version`，結果應為 `11.0.x`。

## 常用指令

所有指令都在存放庫根目錄執行。

```powershell
# 建置整個方案；任何警告都視為錯誤
dotnet build MailDesk.slnx

# 執行所有測試專案（包括需要 Docker、WebView2 與互動式桌面的專案；日常改用下方的品質關卡）
dotnet test --solution MailDesk.slnx

# 只執行單一測試專案
dotnet test --project tests/MailDesk.Presentation.Tests

# 檢查格式與程式碼風格；去掉 --verify-no-changes 會直接修正
dotnet format MailDesk.slnx --verify-no-changes

# 以隔離的設定檔目錄啟動應用程式
dotnet run --project src/MailDesk.Desktop -- --profile "$env:TEMP\maildesk-dev"
```

測試使用 Microsoft Testing Platform 執行（由 `global.json` 指定），篩選測試的選項與舊的 VSTest 不同，例如 `--filter-class`、`--filter-method`、`--filter-trait`。執行 `dotnet test --project <專案> --help` 可列出所有選項。

## 品質關卡

`scripts/check.ps1` 是驗證的單一入口：依序執行指定的範圍，最後印出每個範圍的結果（passed／failed／skipped）與耗時。全部通過時結束代碼為 0，否則為 1。可以在任何目錄執行，指令稿會自行切換到存放庫根目錄。

```powershell
# 預設範圍：Build、Format、Test
pwsh scripts/check.ps1

# 指定範圍（不分大小寫，列出的順序不影響執行順序）與組態
pwsh scripts/check.ps1 -Check Build,Test,Web -Configuration Release

# 把建置輸出導向別的目錄（設定本次執行的 ArtifactsPath 環境變數）
pwsh scripts/check.ps1 -ArtifactsPath "$env:TEMP\maildesk-check"
```

| 範圍 | 執行內容 | 額外需求 |
|------|----------|----------|
| `Build` | `dotnet build MailDesk.slnx`，警告即錯誤 | 無 |
| `Format` | `dotnet format MailDesk.slnx --verify-no-changes` | 無 |
| `Test` | `tests/` 下名稱以 `.Tests` 結尾的測試專案，排除 `.Integration.Tests`、`.E2E.Tests`、`.WebView.Tests` | 無 |
| `Web` | 在 `src/web` 執行 `npm ci` 與 `npm run check`，再執行 `tests/MailDesk.WebView.Tests` | Node.js／npm、WebView2 Runtime |
| `Integration` | `tests/MailDesk.Integration.Tests` | Docker（Linux 容器） |
| `E2E` | `tests/MailDesk.E2E.Tests` | 互動式桌面工作階段（會開啟真實視窗） |
| `Perf` | `dotnet run --project tools/MailDesk.PerfLab -c Release` | 無 |

行為規則：

- 範圍一律依上表順序執行。
- 未知的範圍名稱會在執行任何步驟前被拒絕。
- 要求的範圍若找不到目標（專案或目錄不存在、沒有符合條件的測試專案）視為失敗，不會略過。
- `Build` 失敗時其餘範圍標記為 skipped；其他範圍失敗時繼續執行，一次回報所有問題。
- 同一次執行中 `Build` 成功後，後續範圍不再重建（`dotnet test --no-build`、`dotnet format --no-restore`）；單獨執行時各範圍會自行建置。

## 建置輸出

所有專案的 `bin` 與 `obj` 集中在根目錄的 `artifacts/`，原始碼目錄內不會出現建置輸出。

多個建置同時進行時（例如平行作業的多個工作目錄共用同一個輸出位置），以環境變數 `ArtifactsPath` 把輸出導向各自的目錄，避免互相鎖檔：

```powershell
$env:ArtifactsPath = "$PWD\artifacts\task-a"
dotnet build MailDesk.slnx
```

## 相依套件

- 版本集中在 `Directory.Packages.props`，一律釘選確切版本，不使用 prerelease。
- 每個專案都有 `packages.lock.json`；新增或升級套件後，把更新的鎖定檔一併提交。
- 新增相依前先確認授權與 GPL-3.0 相容，之後執行 `pwsh scripts/New-ThirdPartyNotices.ps1` 重新產生 [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)；架構測試檢查產品依賴的每個套件與網頁資產都列在其中。

## 啟動參數

開發與測試常用的參數如下；完整的清單（包括 `--compose`、`mailto:`、`.eml`、`--background`、`--unregister`、`--mcp-stdio`）見 [操作手冊](OPERATIONS.md#啟動參數) 與規格 1.1、13.2。

| 參數 | 說明 |
|------|------|
| `--profile <目錄>` | 指定設定檔目錄。所有本機資料都讀寫在這個目錄；未指定時使用 `%LOCALAPPDATA%MailDesk`。測試與開發一律指定隔離的目錄。 |
| `--theme <system|light|dark|highcontrast>` | 指定本次執行的外觀模式，不改變已保存的偏好。 |
| `--sample-data` | 以內建的範例資料啟動，不開啟郵件資料庫。 |
| `--pseudo-locale` | 以假語系顯示介面，找出沒有經過資源檔的文字與容不下較長翻譯的版面。 |
| `--unattended` | 不顯示任何等待回應的視窗，只以結束代碼、標準錯誤與日誌表達結果；自動化測試都使用它。 |

參數可寫成 `--name value` 或 `--name=value`。無法辨識的參數會讓應用程式拒絕啟動。

## 發行與封裝

`scripts/publish.ps1` 以自足式 win-x64 發行並以 `vpk` 封裝成安裝程式、更新套件與可攜版；`vpk` 是本機工具，先執行 `dotnet tool restore`。參數、產物與發行前的檢查見 [操作手冊](OPERATIONS.md#發行)。

## 合成資料

`tools/MailDesk.SyntheticMail` 以固定種子產生逼真的郵件資料（多帳號、資料夾與標籤、中英文、長 HTML、討論串與附件中繼資料），經由產品的寫入路徑寫進一個設定檔目錄，之後以 `--profile` 開啟它：

```powershell
dotnet run --project tools/MailDesk.SyntheticMail -c Release -- --profile artifacts/profiles/synthetic-10k --messages 10000 --seed 1
dotnet run --project src/MailDesk.Desktop -- --profile artifacts/profiles/synthetic-10k
```

同一組參數產生的資料庫逐位元組相同。目錄已有資料時拒絕，加上 `--overwrite` 才會取代（目錄中有設定檔以外的檔案時一律拒絕）。一萬封約需半分鐘，十萬封約五分鐘，時間主要花在把每個內文檔案寫到磁碟。

## 網頁資產

閱讀頁與編輯器的原始碼在 `src/web/`，以 TypeScript 撰寫，建置結果在 `src/web/dist/`（不進存放庫）。

```powershell
cd src/web
npm ci            # 依鎖定檔安裝
npm run check     # 型別檢查、靜態檢查、單元測試、建置
npm run build     # 只建置
```

- 相依套件一律寫確切版本，連同 `package-lock.json` 一起提交。
- `tests/MailDesk.WebView.Tests` 會載入 `src/web/dist` 的建置結果；找不到時測試會失敗並說明要先建置。品質關卡的 `Web` 範圍會依序執行安裝、檢查與這些測試。

## 已知的環境狀況

- **`PATH` 很長的機器。** npm 在 Windows 上預設以 `cmd.exe` 執行指令稿，而 `cmd.exe` 對環境變數有長度上限；`PATH` 接近 8,000 個字元時會找不到 `node_modules` 內的工具（例如 `'tsc' is not recognized`）。`src/web/.npmrc` 因此指定以 PowerShell 執行指令稿，不需要另外處理。
- **同時裝有 Java 版 Testcontainers 的機器。** Java 版寫入使用者家目錄的 `.testcontainers.properties` 格式與 .NET 版不相容，會讓 .NET 版在啟動容器前就失敗。協定測試的基礎設施已在測試程序內處理，不需要修改那個檔案。

## 程式碼規範

- 格式與命名規則定義在 `.editorconfig`，建置時即檢查。
- 程式碼與設定檔的註解直接說明設計意圖與限制，不引用文件、路徑或任何編號。
- 相依方向由專案參考強制執行，規則見 [ADR-0004](adr/0004-solution-structure-and-dependency-rules.md)。
