# P05-05 帳號新增精靈（建議 Effort：high）

先讀 `briefs/phase-05/common.md`（共同規則），再讀本說明。

## 目標

實作規格 5.18：使用者從沒有帳號的乾淨設定檔開始，以精靈新增一個帳號（OAuth、應用程式專用密碼或手動設定），看到收信與寄信伺服器分別的檢查結果，必要時審查並信任伺服器的憑證，完成後帳號出現在資料夾窗格並開始初次同步。

## 範圍（只修改這些）

- `src/MailDesk.Presentation/Accounts/`（新）：精靈的 ViewModel、步驟模型、錯誤與憑證的呈現模型、資源檔 `AccountWizardStrings.resx`／`.en.resx`（含 5 個供應者的設定說明 `ProviderSetupHelp_Google`、`_Microsoft`、`_ICloud`、`_Yahoo`、`_Fastmail`，以及 `MailErrorReason` 對應的說明文字）。
- `src/MailDesk.Desktop/Accounts/`（新）：精靈的 XAML 與程式碼後置、檔案選擇的實作、一個 `AddAccountWizard()` 註冊方法（由 Main 接到 `ShellServiceCollectionExtensions`）。
- `tests/MailDesk.Presentation.Tests/Accounts/`（新）、`tests/MailDesk.E2E.Tests/` 的新檔案、`tests/MailDesk.Integration.Tests/Accounts/` 的新檔案。
- 進入點需要的最小修改（回報中逐一列出）：在命令登錄表加入「新增帳號」命令（`account.add`）、工作區沒有帳號時空狀態的主要按鈕、資料夾窗格底部的「新增帳號」。這些檔案屬於外殼，只加入必要的幾行。

## 契約（使用，不修改）

- `IAccountUseCases.AddPasswordAccountAsync(PasswordAccountRequest, password, ct)`、`AddOAuthAccountAsync(OAuthAccountRequest, Action<OAuthAuthorizationStarted>?, ct)` → `AccountSetupResult`（`Outcome`：`Added`、`Reconnected`、`SignInCheckFailed`、`OAuthSignInFailed`、`OAuthClientUnavailable`、`Cancelled`；`Check` 是 `SignInCheckResult`，每個伺服器的 `Error` 與 `UntrustedCertificate`）。
- 新增時信任憑證：以 `PasswordAccountRequest`／`OAuthAccountRequest` 的 `IncomingPinnedCertificate`、`OutgoingPinnedCertificate`（SHA-256 指紋）重新呼叫新增（`TrustCertificateAsync` 只用於已存在的帳號）。
- `IOAuthClientRegistry.GetAsync(provider)`、`ImportGoogleAsync(clientFileContent)`（`OAuthClientImportResult`，失敗原因 `OAuthClientImportProblem`）、`ImportMicrosoftAsync(clientId, tenant)`。
- `ProviderAutofill.TrySuggest(address, out ConnectionSuggestion)`、`MailProviders`（`Core/Accounts/Providers`）。
- `IMailSyncService.Subscribe`／`StatusOf` 與 `AccountStatusProjection.Project`（完成後顯示初次同步的狀態，由 P05-06 在資料夾窗格呈現；精靈只需要在完成時選取新帳號的收件匣，或交給呼叫端）。
- 覆蓋介面：沿用 Phase 2 的對話框服務與 `OverlayCoordinator`（精靈開啟期間網頁區以快照取代）。

## 驗收條件

1. ViewModel 測試（假的 `IAccountUseCases`、`IOAuthClientRegistry`）涵蓋：位址格式驗證；依網域選擇三種流程；沒有 OAuth 用戶端時顯示匯入步驟、匯入失敗的每種原因；OAuth 等待中取消；兩個伺服器分別的成功與失敗；不受信任的憑證顯示主體、簽發者、有效期間與指紋，信任後帶指紋重新新增；修改設定後重試；`Added` 與 `Reconnected` 的完成；所有使用者可見文字來自資源檔。
2. 整合測試（`tests/MailDesk.Integration.Tests/Accounts/`）：精靈的 ViewModel 接上真正的 `AccountUseCases` 與 Dovecot 測試伺服器，以手動設定新增帳號成功；以自簽憑證的 TLS 中繼觸發不受信任的憑證，信任後新增成功。OAuth：以既有的假授權伺服器（P04-03 的測試輔助）與替換掉系統瀏覽器的啟動器（以 HTTP 直接跟隨授權網址）走完授權碼交換；Dovecot 沒有 XOAUTH2 時，斷言精靈到達檢查步驟、OAuth 登入成功、收信伺服器回報驗證失敗，並在回報中說明這個限制。
3. 端對端測試：以乾淨的設定檔啟動桌面程式，經由 UI Automation 的 `ValuePattern` 與 `InvokePattern`（不送按鍵、不搶前景）以手動設定在 Dovecot 測試伺服器新增帳號，精靈關閉後資料夾窗格出現該帳號並能看到收件匣的討論串（Dovecot 預先灌入幾封郵件）。
4. 精靈與它的每個狀態有 UI Automation 名稱；以 175% 縮放與兩種主題截圖（受測視窗自己的畫面），截圖放在建置輸出的測試結果目錄，回報中附上路徑。
5. `Build,Format` 與架構測試通過；Presentation 與 Integration 的相關測試通過。

## 注意

- 精靈只使用 Core 的介面；Presentation 不得參考 Infrastructure 或任何 WPF、WebView2 組件（架構測試會擋）。檔案選擇、開啟說明網址這類需要原生能力的動作，在 Presentation 定義介面、在 Desktop 實作。
- 密碼欄位使用 `PasswordBox`；密碼只在呼叫新增時以字串傳入，不保存在 ViewModel 的屬性中超過需要的時間，不寫入日誌。
- 匯入 OAuth 用戶端時檔案留在原處，只讀取內容（不複製檔案）。
- 不寄出任何郵件（檢查本身不寄信，精靈也不要做「寄測試信」）。
- 端對端與整合測試需要 Docker；Dovecot 的使用方式見 `docs/notes/protocol-testing.md` 與 `tests/MailDesk.Integration.Tests/Sync/SyncHarness`、`Accounts/AccountEnvironment`（可以參考，不要修改它們）。
