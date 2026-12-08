# 第三方元件聲明

MailDesk 以 GPL-3.0-or-later 授權。本檔列出專案使用的第三方元件、版本、來源與授權；新增相依前必須先確認其授權與 GPL-3.0 相容，並在此登記。

版本以 [Directory.Packages.props](Directory.Packages.props) 與各專案的套件鎖定檔為準；本檔只列出專案直接參考的元件，以及隨它們一起散布的原生元件。授權資訊取自各套件自己宣告的授權。

## 隨產品散布的元件

MCP 伺服器以 ASP.NET Core 共用框架（.NET 的一部分，MIT）提供本機 HTTP；以框架相依的方式執行時，電腦需要安裝 ASP.NET Core 執行階段，發行版以自足式部署一併散布。

| 元件 | 版本 | 來源 | 授權 |
|------|------|------|------|
| AngleSharp | 1.11.0 | <https://github.com/AngleSharp/AngleSharp> | MIT |
| AngleSharp.Css | 1.6.0 | <https://github.com/AngleSharp/AngleSharp.Css> | MIT |
| Anthropic | 13.17.0 | <https://www.github.com/anthropics/anthropic-sdk-csharp> | Apache-2.0 |
| CommunityToolkit.Mvvm | 8.4.2 | <https://github.com/CommunityToolkit/dotnet> | MIT |
| Dapper | 2.1.100 | <https://github.com/DapperLib/Dapper> | Apache-2.0 |
| H.GeneratedIcons.System.Drawing | 2.4.1 | <https://github.com/HavenDV/H.NotifyIcon> | MIT |
| H.NotifyIcon | 2.4.1 | <https://github.com/HavenDV/H.NotifyIcon> | MIT |
| H.NotifyIcon.Wpf | 2.4.1 | <https://github.com/HavenDV/H.NotifyIcon> | MIT |
| HtmlSanitizer | 11.0.74 | <git://github.com/mganss/HtmlSanitizer> | MIT |
| Ical.Net | 5.2.4 | <https://github.com/ical-org/ical.net> | MIT |
| MailKit | 5.0.0 | <https://github.com/jstedfast/MailKit> | MIT |
| Microsoft.Data.Sqlite | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Data.Sqlite.Core | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.AI.Abstractions | 10.11.0 | <https://github.com/dotnet/extensions> | MIT |
| Microsoft.Extensions.Configuration | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Configuration.Binder | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Configuration.CommandLine | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Configuration.EnvironmentVariables | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Configuration.FileExtensions | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Configuration.Json | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Configuration.UserSecrets | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.DependencyInjection | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Diagnostics | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.FileProviders.Physical | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.FileSystemGlobbing | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Hosting | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Logging | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Logging.Configuration | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Logging.Console | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Logging.Debug | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Logging.EventLog | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Logging.EventSource | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Extensions.Options.ConfigurationExtensions | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Microsoft.Web.WebView2 | 1.0.4370.26 | <https://aka.ms/webview> | BSD-3-Clause |
| MimeKit.Core | 5.0.0 | <https://github.com/jstedfast/MimeKit> | MIT |
| ModelContextProtocol | 2.4.1 | <https://github.com/modelcontextprotocol/csharp-sdk> | Apache-2.0 |
| ModelContextProtocol.AspNetCore | 2.4.1 | <https://github.com/modelcontextprotocol/csharp-sdk> | Apache-2.0 |
| ModelContextProtocol.Core | 2.4.1 | <https://github.com/modelcontextprotocol/csharp-sdk> | Apache-2.0 |
| NodaTime | 3.3.7 | <https://github.com/nodatime/nodatime> | Apache-2.0 |
| Serilog | 4.4.1 | <https://github.com/serilog/serilog> | Apache-2.0 |
| Serilog.Extensions.Hosting | 11.0.0 | <https://github.com/serilog/serilog-extensions-hosting> | Apache-2.0 |
| Serilog.Extensions.Logging | 11.0.0 | <https://github.com/serilog/serilog-extensions-logging> | Apache-2.0 |
| Serilog.Sinks.File | 7.0.0 | <https://github.com/serilog/serilog-sinks-file> | Apache-2.0 |
| SQLite | 3.53.4 | <https://sqlite.org/> | 公有領域 |
| SQLitePCLRaw.bundle_e_sqlite3 | 3.0.5 | <https://github.com/ericsink/SQLitePCL.raw> | Apache-2.0 |
| SQLitePCLRaw.config.e_sqlite3 | 3.0.5 | <https://github.com/ericsink/SQLitePCL.raw> | Apache-2.0 |
| SQLitePCLRaw.core | 3.0.5 | <https://github.com/ericsink/SQLitePCL.raw> | Apache-2.0 |
| SQLitePCLRaw.provider.e_sqlite3 | 3.0.5 | <https://github.com/ericsink/SQLitePCL.raw> | Apache-2.0 |
| System.Security.Cryptography.ProtectedData | 11.0.0 | <https://github.com/dotnet/dotnet> | MIT |
| Velopack | 1.2.161 | <https://github.com/velopack/velopack> | MIT |
| WPF-UI | 4.3.0 | <https://github.com/lepoco/wpfui> | MIT |
| WPF-UI.Abstractions | 4.3.0 | <https://github.com/lepoco/wpfui> | MIT |

### 打包進網頁資產的元件

閱讀頁與編輯器的網頁資產在建置期打包，下列元件的程式碼包含在打包結果中。版本以 [src/web/package-lock.json](src/web/package-lock.json) 為準。

| 元件 | 版本 | 來源 | 授權 |
|------|------|------|------|
| @tiptap/core | 3.35.1 | <https://www.npmjs.com/package/@tiptap/core> | MIT |
| @tiptap/extension-list | 3.35.1 | <https://www.npmjs.com/package/@tiptap/extension-list> | MIT |
| @tiptap/extensions | 3.35.1 | <https://www.npmjs.com/package/@tiptap/extensions> | MIT |
| @tiptap/pm | 3.35.1 | <https://www.npmjs.com/package/@tiptap/pm> | MIT |
| orderedmap | 2.1.1 | <https://www.npmjs.com/package/orderedmap> | MIT |
| prosemirror-changeset | 2.4.6 | <https://www.npmjs.com/package/prosemirror-changeset> | MIT |
| prosemirror-commands | 1.7.2 | <https://www.npmjs.com/package/prosemirror-commands> | MIT |
| prosemirror-dropcursor | 1.8.4 | <https://www.npmjs.com/package/prosemirror-dropcursor> | MIT |
| prosemirror-gapcursor | 1.4.1 | <https://www.npmjs.com/package/prosemirror-gapcursor> | MIT |
| prosemirror-history | 1.5.2 | <https://www.npmjs.com/package/prosemirror-history> | MIT |
| prosemirror-inputrules | 1.7.0 | <https://www.npmjs.com/package/prosemirror-inputrules> | MIT |
| prosemirror-keymap | 1.2.3 | <https://www.npmjs.com/package/prosemirror-keymap> | MIT |
| prosemirror-model | 1.25.13 | <https://www.npmjs.com/package/prosemirror-model> | MIT |
| prosemirror-schema-list | 1.6.1 | <https://www.npmjs.com/package/prosemirror-schema-list> | MIT |
| prosemirror-state | 1.4.4 | <https://www.npmjs.com/package/prosemirror-state> | MIT |
| prosemirror-tables | 1.8.5 | <https://www.npmjs.com/package/prosemirror-tables> | MIT |
| prosemirror-transform | 1.12.7 | <https://www.npmjs.com/package/prosemirror-transform> | MIT |
| prosemirror-view | 1.44.0 | <https://www.npmjs.com/package/prosemirror-view> | MIT |
| rope-sequence | 1.3.4 | <https://www.npmjs.com/package/rope-sequence> | MIT |
| w3c-keyname | 2.2.8 | <https://www.npmjs.com/package/w3c-keyname> | MIT |

## 僅用於開發與測試的元件

這些元件不隨產品散布。

| 元件 | 版本 | 來源 | 授權 | 用途 |
|------|------|------|------|------|
| FlaUI.UIA3 | 5.0.0 | <https://github.com/FlaUI/FlaUI> | MIT | 端對端測試的 UI Automation |
| Microsoft.Web.WebView2 | 1.0.4370.26 | <https://aka.ms/webview> | BSD-3-Clause | 探測工具與網頁內容測試（之後也會成為產品相依） |
| Testcontainers | 4.17.0 | <https://github.com/testcontainers/testcontainers-dotnet> | MIT | 啟動測試用的 IMAP 伺服器容器 |
| xunit.v3 | 4.0.3 | <https://github.com/xunit/xunit> | Apache-2.0 | 測試框架 |
| TypeScript | 6.0.3 | <https://github.com/microsoft/TypeScript> | Apache-2.0 | 網頁資產的型別檢查 |
| Vite | 8.4.0 | <https://github.com/vitejs/vite> | MIT（內含的 Lightning CSS 為 MPL-2.0） | 網頁資產的打包 |
| Vitest | 5.1.2 | <https://github.com/vitest-dev/vitest> | MIT | 網頁資產的單元測試 |
| ESLint、`@eslint/js` | 10.16.0、10.0.1 | <https://github.com/eslint/eslint> | MIT | 網頁資產的靜態檢查 |
| typescript-eslint | 8.74.0 | <https://github.com/typescript-eslint/typescript-eslint> | MIT | 網頁資產的靜態檢查 |
| Dovecot 容器映像 | 2.4.5 | <https://hub.docker.com/r/dovecot/dovecot> | MIT 與 LGPL-2.1 | 測試執行時拉取的 IMAP 伺服器，不包含在存放庫或產品中 |
| OpenCC 官方 Windows 可攜包（`OpenCC-1.4.2-windows-x64-portable.zip`） | 1.4.2 | <https://github.com/BYVoid/OpenCC/releases> | Apache-2.0 | 產生 OpenCC 封裝的黃金樣本、建置時比對字典；由建置工具下載，不包含在存放庫或產品中 |
| OpenCC 的測試案例與美國憲法譯文 | 1.4.2 | <https://github.com/BYVoid/OpenCC> | Apache-2.0（憲法譯文屬公有領域） | OpenCC 封裝的黃金樣本語料的一部分（`tests/MailDesk.Infrastructure.Tests/Conversion/Golden`） |

## 隨附的原生元件

需要自行建置並隨產品散布的原生元件，除了版本與授權，還要記錄來源 commit、檔案雜湊與建置參數。

| 元件 | 版本 | 來源 commit | 雜湊（SHA-256） | 建置參數 | 授權 |
|------|------|-------------|-----------------|----------|------|
| OpenCC（`opencc.dll`、攤平後的 `s2tw`、`s2twp` 字典與設定檔），<https://github.com/BYVoid/OpenCC> | 1.4.2（標籤 `ver.1.4.2`） | `025f371dc76b598d77384fbdab90c937471844d8` | `opencc.dll`：`3912f2bbeb88b78e486eab8b4fd7e08ca6b14100f43cbbb766570412e5509374`；每個隨附檔案的雜湊見 [third_party/opencc/manifest.json](third_party/opencc/manifest.json) | x64 Release、`/MT`、`/Brepro`、`/utf-8`、`/d1trimfile`；只建 `libopencc`；字典群組在建置時攤平；步驟見 [tools/opencc/README.md](tools/opencc/README.md) | Apache-2.0 |
| marisa-trie（隨 OpenCC 原始碼提供，靜態連結進 `opencc.dll`） | 0.3.1 | 同上 | 同上 | 同上 | BSD-2-Clause 或 LGPL-2.1-or-later 擇一（MailDesk 依 BSD-2-Clause 使用） |
| darts-clone（隨 OpenCC 原始碼提供的標頭檔，編譯進 `opencc.dll`） | 0.32h | 同上 | 同上 | 同上 | BSD-2-Clause |
| RapidJSON（隨 OpenCC 原始碼提供的標頭檔，編譯進 `opencc.dll`） | 1.1.0 | 同上 | 同上 | 同上 | MIT |

授權全文隨檔案安裝在應用程式目錄的 `opencc` 子目錄（`LICENSE` 與 `licenses/`），來源是 [third_party/opencc/](third_party/opencc/)。

## 移植自 Mailspring 的資料性內容

MailDesk 的程式碼全部重新撰寫，但部分資料性內容（例如對照表與清單）直接參考 Mailspring（GPL-3.0）。

| 內容 | 位置 | 來源 |
|------|------|------|
| （尚無） | | |
