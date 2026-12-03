# P04-10 帳號用例、狀態投影與命令列診斷（Effort：high）

## 目標

1. 帳號的用例：登入檢查（含憑證放行的流程）、新增（含重新連線）、停用與啟用、移除、重新授權，以及啟動後的機密清理。
2. 狀態投影：把同步執行者發布的帳號狀態與錯誤，轉成介面可以直接呈現的「發生了什麼、使用者可以做什麼」。
3. 命令列診斷 `tools/MailDesk.SyncCli`：以與應用程式相同的元件新增帳號、同步、核對，供開發、Phase 驗收與 P04-11 的實帳驗證使用。

## 你獨佔的範圍

- `src/MailDesk.Core/Accounts/` 中的**新檔案**（用例的介面與結果型別、狀態投影的型別；介面層之後經由它們呼叫）；既有檔案不修改。
- `src/MailDesk.Infrastructure/Accounts/` 中的**新檔案**（用例的實作、登入檢查、機密清理）；既有的 `AccountSettingsStore`、`AccountSettingsDocument`、`MailCredentialSource` 不修改。
- `tools/MailDesk.SyncCli/`（新專案）：依 `tools/MailDesk.SyntheticMail` 的樣式（可執行檔，同時是測試引用的類別庫，只參考 Infrastructure）。**允許**：在 `MailDesk.slnx` 的 `/tools/` 資料夾加入這個專案（只加這一行）；在 `tests/MailDesk.Integration.Tests/MailDesk.Integration.Tests.csproj` 加入對它的專案參考（只加這一行）與因此產生的 `packages.lock.json` 變更。不加入新的套件（命令列參數自行解析）。執行個體鎖使用 `src/MailDesk.Infrastructure/SingleInstance/SingleInstanceGuard`。
- 測試：`tests/MailDesk.Infrastructure.Tests/Accounts/`、`tests/MailDesk.Core.Tests/Accounts/` 中的新檔案，`tests/MailDesk.Integration.Tests/Accounts/`、`tests/MailDesk.Integration.Tests/SyncCli/`。

## 規格

`docs/SPEC.md` 4.3（連線設定與登入檢查，特別是第 3、5 點）、4.4（憑證放行）、4.5 第 5、6、9 點（用戶端登錄、位址、撤銷）、4.6（帳號的新增、停用、移除、重新授權、機密的清理，全部，主要依據）、4.7 第 5、6、8 點（帳號狀態與轉換）、4.8（錯誤分類）、4.17（命令列診斷，全部）、3.16（帳號設定與機密）、1.3（執行個體鎖）。`docs/TESTING.md` 的 M14、M19。Legacy 的對照：`.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-05-shell-settings-onboarding.md` 第 3.5 ～ 3.8 節（Legacy 的連線測試會真的寄出一封信，不沿用）。

API：`briefs/phase-04/w2-wave1-api.md`（供應者描述與自動帶入、OAuth 與用戶端登錄、配接器與連線建立）、`briefs/phase-04/w3-wave2-api.md`（同步的狀態與控制 `IMailSyncService`、`AddMailSync`、比對工具 `SyncVerifier`、測試輔助）。郵件儲存的 `AddAccount`、`DeleteAccount`（回傳刪除後不再被參照的內容雜湊）；`AccountSettingsStore` 的 `ReadAsync`、`WriteAsync`、`ListSecretsAsync`；內容檔案區的 `DeleteUnreferencedAsync`；協定紀錄 `ProtocolLog`（容器中有它時所有連線都寫入）。

## 設計要求

1. **登入檢查**（4.3 第 5 點）：收信——連線、TLS 驗證、驗證、列出資料夾並確認有收件匣（使用標籤的帳號另確認有所有郵件）、登出；寄信——連線、TLS 驗證、EHLO、驗證、結束連線，不送出 MAIL、RCPT、DATA。兩者分別回報；失敗時回報錯誤的類別與原因；憑證不受信任時附上憑證資訊。每個步驟逾時 30 秒。**放行憑證**：使用者檢視後放行時，把指紋寫入該伺服器的設定再重新檢查（4.4 第 3 ～ 5 點），已存在的帳號之後呼叫 `IMailSyncService.SettingsChanged`；主機或連接埠改變時清除放行憑證（4.3 第 3 點）。
2. **新增**（4.6 第 1、2 點）：密碼類由使用者輸入密碼、OAuth 類以 `IOAuthAuthorizer` 完成登入；機密先建立，再做登入檢查；成功後在一個交易中建立帳號並寫入連線設定（含為帳號複製的 OAuth 用戶端）；檢查失敗或取消時刪除剛建立的機密。相同位址、相同收信主機的帳號已經存在時改為重新連線：以新的設定與機密取代，舊的機密在取代之後刪除。
3. **停用與啟用**（4.6 第 3 點）：寫入 `account.enabled`，並呼叫 `IMailSyncService.StopAccountAsync(account, AccountStopReason.Disabled)` 或 `StartAccountAsync(account)`。新增帳號成功後也呼叫 `StartAccountAsync`。
4. **移除**（4.6 第 4 點）：`StopAccountAsync(account, AccountStopReason.Removed)`（完成時已沒有連線、已排入的寫入已完成）→ 撤銷（失敗不阻止移除）→ 先以 `ListSecretsAsync` 取得帳號設定參照的機密 → 一個交易中 `DeleteAccount` → 以它回傳的雜湊 `DeleteUnreferencedAsync` → 刪除先前取得的所有機密。其他帳號的資料、設定、機密與 OAuth 用戶端登錄都不受影響。
5. **重新授權**（4.6 第 5 點、4.5 第 6 點）：OAuth 重新登入並核對位址（不符時不寫入任何東西）；密碼由使用者重新輸入；通過登入檢查後以取代寫入原本的機密——這是唯一會覆寫無法解密之機密的路徑。P04-03 建議的順序：以帳號自己的用戶端與帳號位址登入 → 以新機密做登入檢查 → 以它的值取代原本的機密 → 刪除新機密 → `ForgetAccessToken(原本的機密)`。完成後呼叫 `IMailSyncService.SettingsChanged(account)`，讓帳號離開需要重新授權並回到連線中。
6. **機密的清理**（4.6 第 6 點）：啟動後在背景刪除建立於本次啟動之前、而且沒有任何來源參照的機密檔案；參照來源以登錄表列舉（帳號的連線設定、OAuth 用戶端登錄；之後的機密種類加入自己的來源）；任何來源讀取失敗時這次不清理。
7. **狀態投影**（4.7 第 5 點的表）：把 `AccountSyncStatus`（狀態、`Error` 的類別與原因與憑證資訊、`NextAttemptAt`、`FailingFolders`）轉成介面可以呈現的投影：狀態、說明的資源鍵、可以執行的動作（啟用、重新設定、重新登入、檢視憑證、查看說明、重試、立即同步）與需要的資料（例如憑證資訊）。投影是純函式，以表格化測試固定每個狀態與原因的對應；文字由 Phase 5 的資源檔提供。
8. **命令列診斷**（4.17）：`tools/MailDesk.SyncCli`，指令與結束代碼依 4.17；一律以 `--profile` 指定設定檔目錄，與應用程式使用同一個執行個體鎖；啟動時呼叫 `MimeStartup.Configure()`、執行資料庫移轉；`add-password` 的密碼由標準輸入讀取；`add-oauth` 開啟系統瀏覽器（測試中以替身代替，不開啟真的瀏覽器）；`verify` 以一條專用的連線呼叫 `SyncVerifier.VerifyAsync`，列出差異，完全一致時結束代碼 0；`sync <帳號>` 以 `AccountSyncActor`（或不經主機的 `MailSyncSupervisor`）執行，訂閱狀態並印出進度，`--until-idle` 在狀態成為 `Synced` 時結束（有 `FailingFolders` 時結束代碼 1），進入需要設定、需要重新授權、需要處理或離線時印出錯誤的類別與原因並以結束代碼 1 結束；`--protocol-log` 把 `ProtocolLog` 加入容器。說明中只列出已實作的命令。
9. 提供 `IServiceCollection` 的擴充方法註冊用例與機密清理；桌面程式的接線（`DpapiSecretStore`、`AddOAuth`、`AddMailProtocols`、`AddMailSync`、啟動監督者與機密清理）由 Main 在整合時處理，你不修改 `src/MailDesk.Desktop`。命令列診斷自己組裝這些元件。

## 驗收條件

- 需要同步執行者的整合測試以 `SyncHarness` 或 `AddMailSync` 組裝（加入 `ProcessWideMimeSettings` 集合；不要修改 `tests/MailDesk.Integration.Tests/Sync/` 中的輔助類別，需要時在自己的資料夾包裝）。
- **登入檢查不寄送任何郵件**：對 Dovecot 與 `ScriptedSmtpServer`，成功的檢查中 SMTP 伺服器沒有收到 MAIL、RCPT、DATA；錯誤的密碼、不受信任的憑證（TLS 測試中繼）各自回報正確的類別與原因與憑證資訊；放行憑證後重新檢查成功。
- **M19**：兩個帳號都同步過之後移除帳號 A：A 的郵件、集合、檢查點、收件者歷史、設定與機密都被刪除，不再被參照的內容檔案被刪除；B 的資料、設定、機密、內容檔案與 OAuth 用戶端登錄完全不變（以前後比對證明）。
- 新增（密碼與 OAuth，OAuth 以 P04-03 的假的授權伺服器）、檢查失敗與取消時刪除剛建立的機密、重新連線取代舊的機密、停用與啟用、重新授權（位址不符時不寫入、成功時取代無法解密的機密並恢復同步）。
- **錯誤狀態可由測試觸發並恢復**：錯誤的密碼 → 需要重新授權 → 重新授權後恢復；不受信任的憑證 → 需要處理 → 放行後恢復；連線中斷 → 離線 → 恢復。
- 機密的清理：只刪除建立於本次啟動之前而且沒有被參照的機密；任何來源讀取失敗時不清理。
- 狀態投影的表格化測試。
- **命令列診斷**：對 Dovecot 執行 `add-password`、`sync --until-idle`、`accounts`、`verify`（一致時結束代碼 0；以其他用戶端製造差異但不同步時結束代碼 1 並列出差異）；參數錯誤時結束代碼 2；設定檔正被使用時不執行。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過；你的單元與整合測試全部通過；**`dotnet test --project tests/MailDesk.Architecture.Tests` 通過**（新增的工具專案若不需要相依規則，確認測試沒有因為新專案而失敗）。

## 禁止

- 不修改同步執行者、配接器、OAuth、MIME 建模、儲存的既有程式；需要變更時在回報中提出。
- 不實作帳號新增精靈與帳號設定的介面（Phase 5）。
- 不連到任何真實的郵件伺服器或授權伺服器、不開啟真的瀏覽器、不使用真實的用戶端註冊。
