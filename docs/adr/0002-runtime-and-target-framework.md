# ADR-0002：執行平台、目標框架與版本策略

- 狀態：已採納（2026-12-01，使用者確認採 .NET 11）
- 日期：2026-12-01

## 背景

使用者要求以 .NET 重寫並盡量使用最新版相依套件。規劃當日（2026-12-01）的事實：

- .NET 11 已於 2026-11-10 正式發布，屬 STS，支援至 2028-11-14。
- .NET 10 屬 LTS，同樣支援至 2028-11-14。兩者終止支援日相同。
- 開發機已安裝 .NET SDK 10.0.404 與 9.0.319，尚未安裝 .NET 11 SDK；winget 提供 `Microsoft.DotNet.SDK.11` 版本 11.0.100。
- 開發機為 Windows 11 Pro x64、螢幕縮放 175%、已安裝 WebView2 Evergreen Runtime。
- 產品定位是 Windows 個人桌面郵件用戶端，需要通知、系統匣、`mailto:`、DPAPI 等 Windows 整合。

## 決策

1. 目標框架採 **.NET 11**。不含 UI 的專案使用 `net11.0`；WPF 相關專案使用 `net11.0-windows10.0.19041.0`（Windows SDK 版本若在 Phase 1 驗證時需要調整，於本 ADR 更新）。
2. 語言版本使用該 SDK 的預設正式版 C#，不啟用 preview 語言功能。
3. 以 `global.json` 釘選 SDK `11.0.100`，`rollForward` 設為 `latestFeature`，讓後續修補版 SDK 可直接使用。
4. 驗收平台為 **Windows 11 x64**。Windows 10 與 ARM64 不列入本計畫的驗收範圍；程式不刻意阻擋，但不宣稱支援。
5. NuGet 採集中版本管理（`Directory.Packages.props`）與 lock file；所有套件釘選確切版本，選用規劃當日的最新穩定版，不使用 prerelease，除非該功能只有 prerelease 提供且另立 ADR。
6. 發行採 self-contained，不要求使用者另外安裝 .NET Runtime；WebView2 使用系統的 Evergreen Runtime，啟動時檢查並提示。
7. 所有不含 UI 的專案維持不相依 Windows 專屬 API 的編譯目標，Windows 專屬能力集中在桌面專案與明確標註平台的基礎設施實作。

## 理由

- .NET 11 與 .NET 10 的支援期限相同，選較新者不損失支援年限，且符合「盡量使用最新版」的要求。
- 主要相依套件（MailKit 5、Microsoft.Extensions.* 11、Microsoft.Data.Sqlite 11）都已有對應 .NET 11 世代的正式版。
- 釘選 SDK 與套件版本，確保任何人或任何 Subagent 在同一 commit 得到相同的建置結果。

## 已評估的替代方案

| 方案 | 優點 | 不採用的原因 |
|------|------|--------------|
| .NET 10 LTS | 開發機已安裝，生態最成熟 | 支援期限與 .NET 11 相同，沒有額外年限優勢；不符合最新版要求 |
| 多目標（net10.0＋net11.0） | 可隨時回退 | 桌面應用只需一個執行目標，多目標徒增建置與測試成本 |

## 影響

- Phase 1 的第一個動作是取得 .NET 11 SDK。預設以 winget 安裝（可能出現系統權限提示）；若使用者不希望變更系統，可改用官方安裝指令稿裝到專案內的隔離目錄。
- .NET 11 發布僅三週，若在 Phase 1 的驗證中遇到阻斷性問題（例如 WPF 或關鍵套件不相容），回退到 `net10.0` 只需修改目標框架屬性，並在本 ADR 記錄。

## 驗證方式

- Phase 1：`dotnet --list-sdks` 顯示 11.0.x；全方案以 .NET 11 建置零警告；self-contained 發行物可在開發機啟動。
- Phase 16：在乾淨環境驗證安裝與啟動。
