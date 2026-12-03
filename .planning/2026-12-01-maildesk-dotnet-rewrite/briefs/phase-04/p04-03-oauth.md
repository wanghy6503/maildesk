# P04-03 OAuth 與權杖管理（Effort：xhigh）

## 目標

自行實作 OAuth 2.0 授權碼流程（PKCE、loopback 轉址）、Google 與 Microsoft 的 OAuth 描述、OAuth 用戶端登錄的匯入與讀寫、access token 的快取與刷新與輪替、撤銷、權杖端點錯誤的分類，以及 `IMailCredentialSource` 的實作（密碼與 access token）。不採用 MSAL、`Google.Apis.Auth` 或任何 OAuth 函式庫，理由見 ADR-0014。之後的帳號新增與重新授權（P04-10）、IMAP 與 SMTP 的連線（P04-04）都經由你的公開 API 取得憑證。

## 你獨佔的範圍

- `src/MailDesk.Infrastructure/OAuth/`（新資料夾，命名空間 `MailDesk.Infrastructure.OAuth`）
- `src/MailDesk.Infrastructure/Accounts/` 中的**新檔案**（例如 `IMailCredentialSource` 的實作）；既有的 `AccountSettingsStore.cs`、`AccountSettingsDocument.cs` 不修改。
- `src/MailDesk.Core/Accounts/` 中的**新檔案**：帳號用例需要的介面與結果型別（例如用戶端登錄的介面、登入流程的結果）；既有檔案不修改。
- 對應的測試資料夾：`tests/MailDesk.Infrastructure.Tests/OAuth/`、`tests/MailDesk.Infrastructure.Tests/Accounts/` 與 `tests/MailDesk.Core.Tests/Accounts/` 中的新檔案。

## 規格

`docs/SPEC.md` 4.5（全部，主要依據）、4.3 第 1、2 點（OAuth 用戶端與 refresh token 在連線設定中的位置；用戶端密鑰是帳號自己的機密）、4.6 第 1、5、6 點（新增、重新授權與機密清理會怎麼使用你的 API）、4.7 的狀態表與 4.8 的錯誤表（你的錯誤會變成哪個帳號狀態）、4.8 第 4 點（access token 被拒）、3.16（機密的規則：無法解密的機密只有重新授權會覆寫）。`docs/adr/0014-oauth-implementation.md`、`docs/adr/0009-secrets-oauth-and-security-boundaries.md` 第 1 ～ 8、15 點。Legacy 的作法與教訓：`.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-05-shell-settings-onboarding.md` 3.4 節、`legacy-02-sync-engine.md` 第 6 節（固定埠 12141 被佔用就無法登入、內嵌用戶端密鑰，都不沿用）。

## 設計要求

1. **OAuth 描述**（4.5 第 3、4 點）：授權、權杖、撤銷（只有 Google）端點，範圍與額外的授權參數，轉址位址的主機名稱與路徑，是否需要用戶端密鑰，帳號位址取自 id_token 的哪些宣告。Google：授權 `https://accounts.google.com/o/oauth2/v2/auth`、權杖 `https://oauth2.googleapis.com/token`、撤銷 `https://oauth2.googleapis.com/revoke`。Microsoft：`https://login.microsoftonline.com/<租用戶>/oauth2/v2.0/authorize` 與 `/token`，租用戶取自用戶端登錄，沒有時是 `common`；權杖請求（交換與刷新）都要帶 `scope`。所有端點都必須是 https，描述的建構會檢查。轉址路徑：兩者都是根路徑 `/`（使用者在入口網站註冊的是不含路徑的位址），P04-11 以真實帳號驗證；把它放在描述中，之後不符時只改描述。
2. **授權流程**（4.5 第 1、2 點）：PKCE（S256，verifier 是 32 個隨機位元組的 base64url）與 state（32 個隨機位元組），以注入的「開啟瀏覽器」介面開啟授權網址，同時讓呼叫端取得網址（介面要提供複製）。正式的實作以系統預設瀏覽器開啟（`Process.Start` 搭配 `UseShellExecute`），測試以替身代替；整個測試過程不得開啟真的瀏覽器。
3. **轉址接收器**（4.5 第 2、3 點、ADR-0014 第 3 點）：`TcpListener` 綁定回送位址、作業系統指派的埠，不使用 `HttpListener`。只處理 `GET` 與描述中的路徑（其他路徑回 404 並繼續等待）；state 相符時回應不含指令碼的靜態頁面（請使用者回到 MailDesk）後關閉；state 不符或缺少時回 400、不交換權杖、繼續等待；state 相符而帶有 `error` 時以對應的原因結束（`access_denied` 是使用者拒絕）。等待 10 分鐘或使用者取消時結束。Microsoft 的主機名稱是 `localhost`：同一個埠同時在 `127.0.0.1` 與 `::1` 監聽，後者無法建立時只用前者。對惡意或異常的連線要穩健：每個連線的讀取有時間與大小上限，一個卡住或送出垃圾的連線不影響正確的請求。
4. **權杖交換**：以注入的 `HttpClient` 送出表單請求（每個請求 30 秒逾時）。交換的回應必須有 refresh token；授予的範圍（回應的 `scope`；沒有這個欄位時視為與請求相同）缺少郵件的範圍時，以「未授予郵件存取權限」失敗，不保存任何東西（4.5 第 4 點）。帳號的位址取自 id_token 的宣告（4.5 第 6 點，只解讀、不驗證簽章，所以不需要 JWT 函式庫）。
5. **登入的結果**給帳號用例（P04-10）使用：成功時建立 refresh token 的機密並回傳它的 `SecretId` 與位址，同時把這次交換得到的 access token 放進快取（之後的登入檢查不必立刻刷新）；用例在登入檢查失敗或取消時刪除這個機密。重新授權時呼叫端提供預期的位址，不相符（不分大小寫）時以「登入的是另一個帳號」失敗，**不建立任何機密**。取消、逾時、使用者拒絕、state 錯誤、未授予範圍、權杖端點的錯誤要能分辨，結果型別由你設計，放在 Core。
6. **OAuth 用戶端登錄**（4.5 第 5 點，`oauth_client` 資料表）：以 `IStorageWriter`／`IStorageReader` 讀寫。Google 匯入用戶端設定檔（`installed` 類型的 JSON），只取用 `client_id` 與 `client_secret`，忽略檔案中的網址；Microsoft 匯入應用程式識別碼與選用的租用戶。重新匯入時取代原本的登錄並刪除舊的密鑰；順序要讓任何一步失敗都不留下沒有參照的新密鑰、也不讓登錄參照已刪除的密鑰。另外提供：(a) 新增帳號時為帳號複製一份用戶端（新的密鑰機密，回傳帳號用的 `OAuthClientRegistration`，4.3 第 2 點）；(b) 列出登錄參照的所有機密，供 P04-10 的機密清理（4.6 第 6 點）使用。
7. **權杖管理**（4.5 第 7 點）：access token 只在記憶體中，以 refresh token 的 `SecretId` 為鍵；剩餘少於 5 分鐘時先刷新；回應沒有 `expires_in` 時視為 1 小時。同一個 refresh token 同時只有一個刷新請求，其他呼叫等待它的結果（包含失敗）。回應帶有新的 refresh token 時，先以 `ISecretStore.Replace` 寫入，再使用新的 access token；寫入失敗時記錄錯誤，本次執行仍使用新的權杖。`Reject` 只在快取中仍是被拒的那個 access token 時丟棄它，不丟掉其他連線剛刷新的權杖。時間以 `TimeProvider` 取得。
8. **錯誤分類**（4.5 第 8 點、4.8 的表）：以 `MailErrorException` 回報，原因依 RFC 6749 的 `error` 欄位與 Microsoft 回應的 `error_codes`（數字）判斷，不比對任何描述文字。`invalid_grant`、`interaction_required`、`consent_required` → `AuthorizationRevoked`；`invalid_client`、`unauthorized_client` → `ClientRegistrationInvalid`；`access_denied` 與 Microsoft 屬於條件式存取或系統管理員封鎖的錯誤代碼 → `AccessBlocked`（授權端點的使用者拒絕是 `AuthorizationDenied`）；`temporarily_unavailable` 與 HTTP 5xx → `ServerUnavailable`；連線失敗與逾時 → `Unreachable`／`TimedOut`；回應無法解讀（例如被攔截網頁改寫）→ `UnexpectedResponse`。Microsoft 錯誤代碼的對應以表格化測試固定，在註解中說明每個代碼的意義。`MailError.Diagnostic` 放 `error` 與 Microsoft 的錯誤代碼、追蹤識別碼（`trace_id`、`correlation_id`）；這些也寫入日誌，讓問題可以診斷（M14）。
9. **撤銷**（4.5 第 9 點）：描述有撤銷端點時以 refresh token 呼叫；失敗只記錄、回報結果，不擲出例外（移除帳號不因此停下）。
10. **`IMailCredentialSource` 的實作**：密碼 → 讀取機密，不存在是 `SecretMissing`、無法解密是 `SecretUndecryptable`；OAuth → 權杖管理的 access token，使用者名稱取自伺服器設定。收信與寄信的 OAuth 參照同一個 refresh token，共用同一份快取。帳號自己的用戶端密鑰讀不到時同樣以 `SecretMissing`／`SecretUndecryptable` 回報。
11. **機密不外洩**：授權碼、code verifier、access token、refresh token、用戶端密鑰不得出現在日誌、例外訊息、`ToString()` 與任何檔案中；HTTP 請求與回應的內容不寫入日誌。
12. 提供 `IServiceCollection` 的擴充方法註冊你的元件（Main 在整合時接到桌面程式，你不修改 `src/MailDesk.Desktop`）。

## 驗收條件

- **假的授權伺服器**：以行程內的替身實作 Google 與 Microsoft 的權杖端點行為（以注入的 `HttpMessageHandler`，或行程內的 HTTP 伺服器），它會核對 PKCE（以 S256 驗證 code verifier）、授權碼只能使用一次、refresh token 輪替、撤銷。「瀏覽器」替身解析授權網址，以真實的 HTTP 請求呼叫你的轉址接收器。以它測試：
  - 完整流程（Google、Microsoft 各一）：取得位址、refresh token 存入機密、access token 進入快取。
  - 刷新與輪替：快到期時刷新；新的 refresh token 以取代寫入；取代失敗時仍使用新的權杖並記錄錯誤；並行的多個取得只送出一個刷新請求。
  - 權杖被撤銷（`invalid_grant`）→ `AuthorizationRevoked`；用戶端無效 → `ClientRegistrationInvalid`；未授予郵件範圍 → 失敗且沒有建立任何機密；`temporarily_unavailable`、5xx、網路錯誤 → 可重試的類別；Microsoft 的條件式存取代碼 → `AccessBlocked` 且日誌有錯誤代碼與追蹤識別碼。
  - state 不符 → 400、沒有交換權杖、流程繼續等待正確的請求；錯誤的路徑 → 404；使用者拒絕；逾時；取消；卡住或送出垃圾的連線不影響之後正確的請求；重新授權的位址不符時不建立機密。
- 轉址接收器：作業系統指派的埠；Microsoft 的 `localhost` 同時接受 IPv4 與 IPv6（環境沒有 IPv6 時只驗證 IPv4 並在回報中說明）；回應頁面不含 `<script>`。
- 用戶端登錄：Google 設定檔的匯入（含格式錯誤、`web` 類型、缺少欄位）、Microsoft 的匯入、重新匯入取代並刪除舊密鑰、為帳號複製用戶端、列出參照的機密。測試中的用戶端識別碼與密鑰都是虛構的。
- 機密不外洩：以記錄所有日誌的替身跑完上述每一種流程，所有日誌訊息、例外的訊息與 `ToString()` 都不含授權碼、code verifier、access token、refresh token、用戶端密鑰（測試以獨特的假值搜尋）。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過，你的測試全部通過。

## 禁止

- 不連到任何真實的授權伺服器、不開啟真的瀏覽器、不使用真實的用戶端註冊。
- 不實作帳號的新增、移除、重新授權用例與登入檢查（P04-10），也不實作 IMAP、SMTP 的連線（P04-04）。
- 不修改連線設定、`MailError` 等 Core 的既有契約；需要新的錯誤原因或欄位時在回報中提出。
