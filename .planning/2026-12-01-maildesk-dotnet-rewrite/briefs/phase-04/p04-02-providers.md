# P04-02 供應者描述與自動帶入（Effort：medium）

## 目標

建立內建的供應者描述表，以及新增帳號時依位址自動帶入、預填伺服器設定與手動設定時依連接埠帶入加密方式的規則。全部是 Core 中的純資料與純函式：不連線、不查 DNS、不讀寫檔案。使用者是之後的帳號新增用例與精靈（P04-10、Phase 5），以及命令列診斷的 `add-password`。

## 你獨佔的範圍

- `src/MailDesk.Core/Accounts/Providers/`（新資料夾，命名空間 `MailDesk.Core.Accounts.Providers`）
- `tests/MailDesk.Core.Tests/Accounts/Providers/`

## 規格

`docs/SPEC.md` 4.2（全部）、4.3 第 1 ～ 3 點（連線設定第 2 版的欄位，你只產生它的「建議值」）、4.4 第 2 點（STARTTLS 不退回明文）、3.16（帳號設定與機密）。OAuth 的端點、範圍與轉址位址不在你的描述中，屬於 P04-03 的 OAuth 描述；你的描述只以 `OAuthProvider`（Core 既有的列舉）指出「這個供應者以哪一個 OAuth 供應者登入」。

## 設計要求

1. **供應者描述**（4.2 第 1 點）：識別（穩定的英文代碼，之後會寫入設定與日誌）、顯示名稱（品牌名稱，不翻譯）、驗證方式（OAuth 並指出 `OAuthProvider`，或密碼並註明是否需要應用程式密碼）、收信與寄信伺服器的預設主機、連接埠與加密方式（`ConnectionSecurity`）、使用者名稱的形式（完整位址，或 @ 之前的部分）、所屬的電子郵件網域、設定說明的資源鍵（只定義鍵，文字由 Phase 5 的精靈在資源檔中提供；鍵的命名規則寫在描述型別的註解中）。
2. **內建描述**至少有 Google（Gmail 與 Google Workspace）、Microsoft（Outlook.com 與 Microsoft 365）、iCloud、Yahoo、Fastmail。伺服器值與網域清單以供應者的官方說明為準；Legacy 的表格可以參考：`E:/public/project/mailspring/mailspring/app/internal_packages/onboarding/lib/account-providers.tsx`、`mailspring-provider-settings.json`、`mailcore-provider-settings.json`（唯讀，不得修改；摘要在 Planning 的 `research/legacy-05-shell-settings-onboarding.md` 3.3、3.5 節，路徑是 `.planning/2026-12-01-maildesk-dotnet-rewrite/research/`）。網域清單包含常見的地區網域（例如 Yahoo 的 `yahoo.com.tw`、Microsoft 的 `hotmail.com`、`live.com`、`msn.com`），每個網域只屬於一個描述，以測試固定。Microsoft 365 與 Google Workspace 的自訂網域無法由網域判斷，由使用者選擇供應者（4.2 第 4 點）。
3. **自動帶入**（4.2 第 3、4 點）：輸入位址時，網域（不分大小寫、去掉頭尾空白；不接受沒有 @ 或網域空白的輸入）等於某個描述的網域就使用該描述；都不符合時以 `imap.<網域>`（993、連線即加密）與 `smtp.<網域>`（465、連線即加密）預填。結果要能分辨「符合的描述」與「依網域猜測的建議」，介面會以不同方式呈現。使用者名稱依描述的形式由位址產生。網域比對是精確相等，`mail.gmail.com` 這類子網域不視為 Google。國際化網域：以 `IdnMapping` 轉成 ASCII 後比對與組成主機名稱，無法轉換時視為不合法的輸入。
4. **連接埠帶入加密方式**（4.2 第 5 點）：993、465 → 連線即加密；143、587、25 → STARTTLS；其他連接埠沒有預設（由使用者選擇）。不加密只能由使用者明確選擇：規則永遠不會建議不加密。
5. **不連線**：整個資料夾不使用任何網路、DNS、檔案或時鐘的 API。驗收要求「以沒有網路的替身驗證」：本設計沒有任何網路相依，所以改以測試證明這一點，例如以反射或中繼資料檢查 `MailDesk.Core.Accounts.Providers` 命名空間的型別沒有參考 `System.Net`、`System.IO` 等命名空間的型別（`System.Globalization.IdnMapping` 除外），再加上行為測試。你若有更直接的證明方式，在回報中說明。
6. 輸出的是**建議值**，不是 `ServerSettings`：`ServerSettings` 需要機密參照，而機密在使用者輸入密碼或完成 OAuth 之後才建立（4.6 第 1 點）。提供一個簡單的方法，讓帳號用例在有了機密之後，把建議值與使用者的修改組成 `ServerSettings`，不重複驗證規則。

## 驗收條件

- 描述表的表格化測試：每個內建描述的伺服器、連接埠、加密方式、驗證方式、使用者名稱形式；所有網域不重複、都是小寫的 ASCII。
- 網域比對與預填的表格化測試：大小寫與空白、子網域不符合、不認得的網域預填、國際化網域、不合法的輸入。
- 連接埠規則的表格化測試，包含「永遠不建議不加密」。
- 自動帶入不發出任何網路請求的測試（見設計要求第 5 點）。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過，你的測試全部通過。

## 禁止

- 不實作任何連線、登入檢查、OAuth、帳號的建立與保存（P04-03、P04-04、P04-10）。
- 不新增 DNS（MX、SRV）或 Autoconfig 的偵測（候選功能，不在本 Phase）。
- 不修改 `src/MailDesk.Core/Accounts/` 根目錄下的既有檔案。
