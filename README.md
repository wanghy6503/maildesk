# MailDesk

MailDesk 是以 .NET 重新設計並重寫的 Windows 桌面郵件用戶端，行為參考 Mailspring：多帳號的 IMAP／SMTP 郵件、離線可用的本機資料庫、可預測而且可以復原的郵件操作、簡體中文顯示為台灣繁體，以及由使用者自選模型、經使用者確認才會動作的 AI 助手。

每一項功能的範圍與處置見 [功能取捨矩陣](docs/FEATURE_MATRIX.md)，版本的變更見 [變更紀錄](CHANGELOG.md)。

## 主要功能

- **帳號**：IMAP／SMTP，搭配 OAuth（使用者自己的 OAuth 用戶端）或密碼；內建 Google、Microsoft、iCloud、Yahoo、Fastmail 的預設設定；統一收件匣。**目前只有 Gmail 以真實帳號驗證過**，其他供應者只以測試伺服器與重播驗證，見 [供應者相容性](docs/PROVIDER_MATRIX.md)。
- **閱讀**：討論串與逐封閱讀；HTML 郵件在沙箱中顯示，遠端內容預設封鎖；附件預覽、列印與另存 PDF、檢視原始郵件、獨立閱讀視窗。
- **郵件操作**：已讀、星號、封存、搬移、標籤、垃圾郵件與刪除都記在操作日誌中，離線也能操作，連線後送到伺服器，可以復原；結果不明時先核對，不盲目重做。
- **撰寫與寄送**：自動儲存的草稿與伺服器同步、簽名、範本、寄件身分；送出前檢查、送出前倒數、延後寄送；待寄匣與寄件副本的狀態機，連線中斷時不重複寄出。
- **搜尋**：本機全文搜尋（中文以單字索引）與結構化的查詢語言、遠端搜尋、儲存搜尋、信內尋找。
- **整理**：規則、稍後處理、未回覆提醒、本機聯絡人、會議邀請的回覆、退訂。
- **台灣繁體顯示**：以 OpenCC 把簡體中文顯示為台灣字形或台灣用語，原文不變，搜尋簡繁通用。
- **AI**：閱讀與撰寫助手、詢問信箱、自然語言搜尋、智慧整理與 MCP 伺服器；供應者由使用者設定（Claude、OpenAI 相容、Ollama），任何會改變郵件或寄信的動作都要使用者確認。
- **Windows 整合**：預設郵件程式、`mailto:` 與 `.eml`、開機啟動、系統匣、工作列徽章、新郵件通知、多視窗。
- **維運**：設定中心、需要處理中心、健康檢查與診斷匯出、備份與還原（還原後先暫停、核對後才恢復）、本機封存與 EML 匯入匯出、應用程式更新。

## 系統需求

- Windows 11 x64（ARM64 的 Windows 以 x64 模擬執行）
- Microsoft Edge WebView2 執行階段（Windows 11 通常已經內建；缺少時安裝程式會引導安裝）
- 不需要另外安裝 .NET；安裝不需要系統管理員權限

## 安裝

執行 `MailDesk.App-win-Setup.exe`，或解開可攜版 `MailDesk.App-win-Portable.zip`。安裝程式與執行檔目前沒有程式碼簽章，第一次執行時 Windows SmartScreen 會警告。安裝、新增帳號、備份與還原、升級、解除安裝與故障處理見 [操作手冊](docs/OPERATIONS.md)。

## 從原始碼建置

前置需求（.NET 11 SDK、PowerShell 7、Node.js、WebView2 執行階段，以及協定整合測試用的 Docker）與詳細說明見 [開發指南](docs/DEVELOPMENT.md)。

```powershell
# 建置、格式檢查與單元測試
pwsh scripts/check.ps1

# 網頁資產（閱讀頁與編輯器）與 WebView2 測試
pwsh scripts/check.ps1 -Check Build,Web

# 以隔離的設定檔目錄啟動應用程式
dotnet run --project src/MailDesk.Desktop -- --profile "$env:TEMP\maildesk-dev"

# 發行與封裝成安裝程式、更新套件與可攜版
dotnet tool restore
pwsh scripts/publish.ps1
```

## 文件

| 文件 | 內容 |
|------|------|
| [操作手冊](docs/OPERATIONS.md) | 安裝、新增帳號、資料的位置、備份與還原、升級、解除安裝、故障處理、啟動參數與發行 |
| [規格](docs/SPEC.md) | 行為、不變條件與可測試的規則 |
| [架構](docs/ARCHITECTURE.md) | 目前的程式結構、啟動流程與相依方向 |
| [架構決策紀錄](docs/adr/README.md) | 每一項設計選擇的背景、理由與替代方案 |
| [功能取捨矩陣](docs/FEATURE_MATRIX.md) | 做哪些功能、不做哪些，以及理由 |
| [供應者相容性](docs/PROVIDER_MATRIX.md) | 每個郵件供應者實際驗證的程度 |
| [信任邊界](docs/THREAT_BOUNDARIES.md) | 不可信的輸入、信任邊界與對應的防護 |
| [開發指南](docs/DEVELOPMENT.md) | 前置需求、指令與品質關卡 |
| [測試與驗證](docs/TESTING.md) | 測試專案、撰寫規則與高風險情境對照表 |
| [驗收報告](docs/VERIFICATION_REPORT.md) | R1 的驗收結果 |
| [安全檢視](docs/notes/security-review-r1.md) | R1 的安全檢視與發現 |
| [效能量測](docs/notes/performance-r1.md) | R1 的效能量測結果 |
| [用語表](docs/GLOSSARY.md) | 文件與程式碼共用的用語 |

## 目錄結構

| 路徑 | 內容 |
|------|------|
| `src/MailDesk.Core` | 領域模型、狀態機、用例與對外部能力的介面 |
| `src/MailDesk.Infrastructure` | 儲存、郵件協定、OAuth、AI 供應者等實作 |
| `src/MailDesk.Presentation` | ViewModel、命令與工作脈絡，不含任何 WPF 型別 |
| `src/MailDesk.DesignSystem` | 設計 tokens、樣式與共用的 WPF 元件 |
| `src/MailDesk.Desktop` | 視窗與畫面、WebView2 承載、Windows 整合、安裝與更新、啟動組裝 |
| `src/web` | 閱讀頁與編輯器的網頁資產（TypeScript） |
| `tests/` | 測試專案與測試用的子程序 |
| `scripts/` | 品質關卡、發行與封裝、發行前的檢查 |
| `tools/` | 開發與驗證用的工具程式、OpenCC 的建置 |
| `third_party/` | 隨附的第三方原生元件與字典 |
| `docs/` | 規格、架構決策、操作與開發文件 |

## 授權

本專案以 [GPL-3.0-or-later](LICENSE) 授權。使用的第三方元件與其授權列在 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
