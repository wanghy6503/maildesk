# 安裝、升級與解除安裝

MailDesk 以每使用者安裝的方式發布：安裝不需要系統管理員權限，也不會影響同一台電腦上的其他使用者。

## 兩個目錄

安裝與資料分開，解除安裝時才不會把郵件一起刪掉。

| 目錄 | 位置 | 內容 | 解除安裝時 |
|------|------|------|------------|
| 安裝根目錄 | `%LOCALAPPDATA%\MailDesk.App` | 程式本身、更新程式與各版本的檔案 | 整個刪除 |
| 設定檔目錄 | `%LOCALAPPDATA%\MailDesk` | 郵件資料庫、草稿、待寄、設定、日誌、備份與機密 | 保留 |

設定檔目錄可以用 `--profile` 指定到別的位置。它不能位於安裝根目錄之內：那樣解除安裝會把郵件一併刪除，所以程式在啟動時就會拒絕並說明。

## 安裝

執行 `MailDesk.App-win-Setup.exe`。安裝程式會：

- 把程式裝進安裝根目錄，並在開始功能表與桌面建立捷徑
- 在缺少瀏覽器元件（Microsoft Edge WebView2 執行階段）時引導安裝；Windows 11 通常已經內建
- **不**把 MailDesk 設成預設郵件程式，也**不**設定開機啟動

預設郵件程式與開機啟動只在你自己到設定中心開啟時才會寫入系統。

### SmartScreen 的警告

目前沒有程式碼簽章憑證，安裝程式與執行檔都未簽章。第一次執行時 Windows SmartScreen 會顯示「Windows 已保護您的電腦」。要繼續安裝，按「其他資訊」再按「仍要執行」。

### 可攜版

`MailDesk.App-win-Portable.zip` 解開即可執行，不寫入登錄，也不建立開始功能表的捷徑。它一樣可以更新，更新後的檔案留在解開的資料夾裡。

## 升級

更新來源在發行時指定。設定中心的「關於」頁可以看到目前的版本、上次檢查的時間與結果：

- 預設在啟動後與每天各檢查一次，可以關閉
- 檢查只取得版本清單，不送出使用者、裝置或安裝的識別碼，也不使用 Cookie
- 有新版本時在需要處理中心告知；**下載與重新啟動都要你按下**，不會在背景自行完成
- 更新在程式結束之後才套用，不會打斷正在寫的信

沒有設定更新來源的建置（例如自行建置的版本）不會檢查更新，介面上也不顯示更新的項目。

### 升級時的資料

新版本第一次開啟郵件資料庫時，如果資料庫需要移轉，會先備份再移轉；備份放在設定檔目錄的 `backups`，保留最近 3 份。移轉失敗時資料庫維持原狀，程式不會以空的資料庫啟動。

### 裝回舊版

舊版無法開啟新版寫過的資料庫。這時 MailDesk 會說明並結束（結束代碼 1），**不會修改資料庫**。要回到舊版，請改用 `--profile` 指向另一個設定檔目錄，再從 `backups` 中的備份還原。

## 解除安裝

從「設定 → 應用程式」解除安裝，或執行安裝根目錄中的 `Update.exe uninstall`。解除安裝會：

- 刪除整個安裝根目錄與開始功能表、桌面的捷徑
- 移除 MailDesk 在你的系統中所做的全部註冊：預設郵件程式、開機啟動與通知的應用程式識別

**設定檔目錄會保留。** 郵件、草稿、待寄的郵件與設定都還在，重新安裝之後可以接著用。

要連同資料一起刪除，解除安裝之後自行刪除 `%LOCALAPPDATA%\MailDesk`（或你以 `--profile` 指定的目錄）。這個動作無法復原，刪除之前先確認 `backups` 中的備份是否還需要。

只想移除註冊而不解除安裝時，執行 `MailDesk.exe --unregister`。

## 發行

發行與封裝由 [scripts/publish.ps1](../scripts/publish.ps1) 完成；封裝工具 `vpk` 釘選在 [.config/dotnet-tools.json](../.config/dotnet-tools.json)，不安裝到全域。

```
dotnet tool restore
pwsh scripts/publish.ps1 -Version 0.2.0 -UpdateFeed https://example.com/maildesk/releases
```

取得憑證之後以 `-SignParams` 傳入簽章參數即可簽章。

發行前的檢查：

- [scripts/Test-NativeDependencies.ps1](../scripts/Test-NativeDependencies.ps1)：發行輸出的原生相依在乾淨的 Windows 11 上都找得到
- [scripts/New-ThirdPartyNotices.ps1](../scripts/New-ThirdPartyNotices.ps1)：更新第三方元件聲明
- [scripts/Test-PortableUpdate.ps1](../scripts/Test-PortableUpdate.ps1)：以可攜版在暫存目錄完成一次更新與降級的驗證
- [scripts/Test-SetupInstall.ps1](../scripts/Test-SetupInstall.ps1)：安裝程式的完整驗證；它會真的在這台電腦安裝與解除安裝，只在乾淨的環境或使用者在場時執行
