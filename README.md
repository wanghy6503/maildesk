# MailDesk

MailDesk 是以 .NET 重新設計並重寫的 Windows 桌面郵件用戶端，行為參考 Mailspring，目標是功能完整、整合 AI，並具備現代化的介面與操作體驗。

專案目前在開發初期，尚未提供可安裝的版本。進度與範圍見 [功能取捨矩陣](docs/FEATURE_MATRIX.md) 與 [變更紀錄](CHANGELOG.md)。

## 技術概觀

| 項目 | 選擇 |
|------|------|
| 執行平台 | .NET 11、Windows 11 x64 |
| 介面 | WPF、WPF-UI、自有設計系統；HTML 郵件與編輯器使用 WebView2 |
| 郵件協定 | IMAP／SMTP（MailKit 5） |
| 本機儲存 | SQLite（單一寫入者、FTS5 全文搜尋） |

每一項選擇的背景、理由與替代方案記錄在 [架構決策紀錄](docs/adr/README.md)。

## 目錄結構

| 路徑 | 內容 |
|------|------|
| `src/MailDesk.Core` | 領域模型、狀態機、用例與對外部能力的介面 |
| `src/MailDesk.Infrastructure` | 儲存、郵件協定、OAuth、AI 供應者等實作 |
| `src/MailDesk.Presentation` | ViewModel、命令與工作脈絡，不含任何 WPF 型別 |
| `src/MailDesk.DesignSystem` | 設計 tokens、樣式與共用的 WPF 元件 |
| `src/MailDesk.Desktop` | 視窗與畫面、WebView2 承載、Windows 整合與啟動組裝 |
| `tests/` | 測試專案 |
| `tools/` | 開發與驗證用的工具程式 |
| `docs/` | 規格、架構決策與開發文件 |

## 建置與測試

前置需求與詳細說明見 [開發指南](docs/DEVELOPMENT.md)。

```powershell
dotnet build MailDesk.slnx
dotnet test --solution MailDesk.slnx
dotnet format MailDesk.slnx --verify-no-changes
```

## 授權

本專案以 [GPL-3.0-or-later](LICENSE) 授權。使用的第三方元件與其授權列在 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
