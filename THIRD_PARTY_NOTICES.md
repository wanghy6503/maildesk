# 第三方元件聲明

MailDesk 以 GPL-3.0-or-later 授權。本檔列出專案使用的第三方元件、版本、來源與授權；新增相依前必須先確認其授權與 GPL-3.0 相容，並在此登記。

版本以 [Directory.Packages.props](Directory.Packages.props) 與各專案的套件鎖定檔為準；本檔只列出專案直接參考的元件，以及隨它們一起散布的原生元件。授權資訊取自各套件自己宣告的授權。

## 隨產品散布的元件

| 元件 | 版本 | 來源 | 授權 |
|------|------|------|------|
| Microsoft.Data.Sqlite | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Hosting | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Serilog | 4.4.1 | <https://github.com/serilog/serilog> | Apache-2.0 |
| Serilog.Extensions.Hosting | 11.0.0 | <https://github.com/serilog/serilog-extensions-hosting> | Apache-2.0 |
| Serilog.Sinks.File | 7.0.0 | <https://github.com/serilog/serilog-sinks-file> | Apache-2.0 |
| SQLitePCLRaw.bundle_e_sqlite3（由 Microsoft.Data.Sqlite 帶入） | 3.0.5 | <https://github.com/ericsink/SQLitePCL.raw> | Apache-2.0 |
| SQLite 原生程式庫（由 SQLitePCLRaw 帶入的預先建置檔） | 3.53.4 | <https://sqlite.org/> | 公有領域 |
| WPF-UI | 4.3.0 | <https://github.com/lepoco/wpfui> | MIT |

## 僅用於開發與測試的元件

這些元件不隨產品散布。

| 元件 | 版本 | 來源 | 授權 | 用途 |
|------|------|------|------|------|
| FlaUI.UIA3 | 5.0.0 | <https://github.com/FlaUI/FlaUI> | MIT | 端對端測試的 UI Automation |
| MailKit | 5.0.0 | <https://github.com/jstedfast/MailKit> | MIT | 協定整合測試（之後也會成為產品相依） |
| Microsoft.Web.WebView2 | 1.0.4370.26 | <https://aka.ms/webview> | BSD-3-Clause | 探測工具與網頁內容測試（之後也會成為產品相依） |
| Testcontainers | 4.17.0 | <https://github.com/testcontainers/testcontainers-dotnet> | MIT | 啟動測試用的 IMAP 伺服器容器 |
| xunit.v3 | 4.0.3 | <https://github.com/xunit/xunit> | Apache-2.0 | 測試框架 |
| Dovecot 容器映像 | 2.4.5 | <https://hub.docker.com/r/dovecot/dovecot> | MIT 與 LGPL-2.1 | 測試執行時拉取的 IMAP 伺服器，不包含在存放庫或產品中 |

## 隨附的原生元件

需要自行建置並隨產品散布的原生元件，除了版本與授權，還要記錄來源 commit、檔案雜湊與建置參數。

| 元件 | 版本 | 來源 commit | 雜湊（SHA-256） | 建置參數 | 授權 |
|------|------|-------------|-----------------|----------|------|
| （尚無） | | | | | |

## 移植自 Mailspring 的資料性內容

MailDesk 的程式碼全部重新撰寫，但部分資料性內容（例如對照表與清單）直接參考 Mailspring（GPL-3.0）。

| 內容 | 位置 | 來源 |
|------|------|------|
| （尚無） | | |
