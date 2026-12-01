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
| Visual Studio 2022 建置工具（含 VC x64） | 17.14 | 建置隨附的原生元件 | 建置原生元件時 |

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

# 執行所有測試專案
dotnet test --solution MailDesk.slnx

# 只執行單一測試專案
dotnet test --project tests/MailDesk.Presentation.Tests

# 檢查格式與程式碼風格；去掉 --verify-no-changes 會直接修正
dotnet format MailDesk.slnx --verify-no-changes

# 以隔離的設定檔目錄啟動應用程式
dotnet run --project src/MailDesk.Desktop -- --profile "$env:TEMP\maildesk-dev"
```

測試使用 Microsoft Testing Platform 執行（由 `global.json` 指定），篩選測試的選項與舊的 VSTest 不同，例如 `--filter-class`、`--filter-method`、`--filter-trait`。執行 `dotnet test --project <專案> --help` 可列出所有選項。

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
- 新增相依前先確認授權與 GPL-3.0 相容，並登記在 [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)。

## 啟動參數

| 參數 | 說明 |
|------|------|
| `--profile <目錄>` | 指定設定檔目錄。所有本機資料都讀寫在這個目錄；未指定時使用 `%LOCALAPPDATA%\MailDesk`。測試與開發一律指定隔離的目錄。 |
| `--theme <system\|light\|dark>` | 指定本次執行的外觀模式，不改變已保存的偏好。 |

參數可寫成 `--name value` 或 `--name=value`。無法辨識的參數會讓應用程式拒絕啟動。

## 程式碼規範

- 格式與命名規則定義在 `.editorconfig`，建置時即檢查。
- 程式碼與設定檔的註解直接說明設計意圖與限制，不引用文件、路徑或任何編號。
- 相依方向由專案參考強制執行，規則見 [ADR-0004](adr/0004-solution-structure-and-dependency-rules.md)。
