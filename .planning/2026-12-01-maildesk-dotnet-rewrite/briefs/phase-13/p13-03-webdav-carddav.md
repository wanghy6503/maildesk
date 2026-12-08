# P13-03 WebDAV 核心與 CardDAV 用戶端（Effort：high）

先讀 `briefs/phase-13/common.md`。

## 目標

建立 CardDAV 與 CalDAV 共用的 WebDAV 核心（探索、`PROPFIND`、`REPORT`、增量同步、條件寫入、來源限制、安全的 XML），在它上面建立 CardDAV 的用戶端，並建立容器中的 DAV 測試伺服器。下一批的「通訊錄儲存與同步協調」（P13-03a）把你的 CardDAV 用戶端與 vCard 引擎組成通訊錄的供應者；「行事曆同步」（P13-08）以你的核心實作 CalDAV。所以核心的公開介面要以「服務種類」（CardDAV、CalDAV）參數化，不寫死通訊錄。

## 規格

第 16.6 節（探索與連線，全部）、16.7 第 2 點（CardDAV 同步的步驟）、16.9 第 3 ～ 7 點（送出的請求與結果的分類）、17.7 第 2、3、6 點（CalDAV 探索需要的屬性、`calendar-multiget`、資源名稱），以及 4.4（TLS 與憑證）、4.8（錯誤的類別與退避，供你的結果分類對應）。

## 獨佔的範圍

- `src/MailDesk.Infrastructure/Dav/`（新）：WebDAV 核心。
- `src/MailDesk.Infrastructure/Contacts/CardDav/`（新）：CardDAV 用戶端。
- `tests/MailDesk.ProtocolTesting/Dav/`（新）：Radicale 測試伺服器（容器）與種子資料的輔助。
- `tests/MailDesk.Infrastructure.Tests/Dav/`、`tests/MailDesk.Infrastructure.Tests/Contacts/CardDav/`、`tests/MailDesk.Integration.Tests/Dav/`（新）。
- 不改資料庫、不改帳號設定的型別與儲存、不改 OAuth、不改介面。

## 要做的事

1. **傳輸**：以注入的 `HttpClient`（或處理常式的工廠）送出請求；只接受 https（http 的網址在送出之前拒絕）；憑證驗證沿用帳號的規則（4.4：系統信任，或帳號已信任的指紋），請找出 `src/MailDesk.Infrastructure/Protocols/CertificateCheck.cs` 與 IMAP、SMTP 的使用方式並重用，不另寫一套；請求逾時 60 秒；回應本文上限 20 MB（超過時中止並分類為資料錯誤）。
2. **驗證**：一個驗證的抽象，兩種實作：Basic（使用者名稱與密碼，由呼叫端提供）與 Bearer（由呼叫端提供取得 access token 的委派；OAuth 的授權範圍由後續的任務接上）。401 的處理（4.8 第 4 點的重試節奏）由呼叫端決定，你只要把 401 分類為「憑證被拒」並允許以新的權杖重送。
3. **來源限制**（D50）：服務的來源是探索起點的可註冊網域（`src/MailDesk.Core/Reading/RegistrableDomains.cs`）；轉址（最多 5 次、只接受 https 與同一個可註冊網域）、主體、集合與資源的網址都要通過檢查，不通過時不送出帳密、以明確的原因失敗。驗證標頭只在通過檢查的請求上附加（`HttpClient` 的自動轉址要關閉，自己處理轉址）。
4. **XML**：`DtdProcessing.Prohibit`、不解析外部實體；解析 `multistatus`（每個 `response` 的 `href`、`propstat` 的狀態與屬性、整體的 `status`、`sync-token`）；網址以請求的網址為基底解析成絕對網址。
5. **探索**（參數化 CardDAV 或 CalDAV）：起點依序為呼叫端提供的網址（供應者的端點或使用者輸入）、`_carddavs._tcp`／`_caldavs._tcp` 的 SRV 紀錄（有 `TXT` 的 `path` 時使用）、`https://<網域>/.well-known/carddav`（或 `caldav`）。SRV 查詢以可注入的介面提供，正式的實作用 Windows 的 `DnsQuery_W`（`LibraryImport`），查詢失敗視為沒有紀錄。取得起點後：`current-user-principal` → `addressbook-home-set`（CalDAV：`calendar-home-set`、`calendar-user-address-set`、`schedule-outbox-URL`）→ `Depth: 1` 列出集合並取得呼叫端指定的屬性。探索的結果包含：起點、主體、首頁集合、每個集合的網址與屬性。
6. **增量同步**（參數化 `addressbook-multiget` 或 `calendar-multiget`）：
   - `sync-collection`（`sync-level: 1`、`getetag`），區分「權杖失效」（403 或 409 加上 `valid-sync-token`）與其他錯誤；伺服器不支援（`supported-report-set` 沒有，或回 501、403 而沒有 `valid-sync-token`）時回報不支援。
   - 退回比對：`getctag` 與 `Depth: 1` 的 `getetag` 清單。
   - multiget：分批（呼叫端指定，CardDAV 100、CalDAV 50），每個資源的內容上限 1 MB（超過的回報「太大」與網址，不讀內容）。
   - 結果是「新增或改變的資源（網址、ETag、內容）、消失的網址、新的權杖或 `getctag`」。
7. **條件寫入**：`PUT` 新資源（`If-None-Match: *`，名稱是呼叫端給的，你提供以密碼學等級的亂數產生 `<UUID>.vcf`／`.ics` 的輔助）、`PUT` 既有資源（`If-Match`）、`DELETE`（`If-Match`）、`GET`。結果分類：成功（新的 ETag；沒有回 ETag 時標示需要讀回）、版本衝突（412）、不存在（404、410）、被拒絕（403、409 以外的 4xx、`415`、`413`）、暫時錯誤（5xx、逾時、連線錯誤，帶 `Retry-After`）、憑證被拒（401）。
8. **CardDAV 用戶端**（`Contacts/CardDav`）：在核心之上：探索通訊錄服務、列出通訊錄（名稱、說明、`getctag`、`sync-token`、`supported-address-data`（決定 vCard 版本）、`current-user-privilege-set`（沒有 `write` 時唯讀）、`supported-report-set`）、取得一本通訊錄的變更、讀取、建立、修改、刪除 vCard。**不解析 vCard**（內容以字串進出；vCard 的對應由下一批組合）。
9. **測試伺服器**（`ProtocolTesting/Dav`）：Radicale 3.9.3，映像以摘要釘選 `tomsquest/docker-radicale@sha256:e94e2fb715e01455c0cde86efa3fb7d755251bcc515c9bef081579863aee6058`；以 Testcontainers 啟動（`DOCKER_HOST` 的繞過比照 `DovecotServer`），設定檔與帳號檔（htpasswd 明文）在測試的暫存目錄中產生；以 `ProtocolTesting/Tls/TlsRelay` 加自簽憑證提供 https（客戶端以帳號信任的指紋接受）；提供建立通訊錄與行事曆集合（擴充 `MKCOL`）、放入 vCard 與 `.ics` 的輔助，讓 P13-03a 與 P13-08 重用。已知的實測行為在 findings 的「Phase 13 設計調查」。

## 驗收條件

- 對 Radicale（Integration）：`/.well-known/carddav` 轉址後的探索、主體與首頁、兩本通訊錄的列出與屬性；初次 `sync-collection`、新增修改刪除之後的增量、無效權杖的辨識與退回比對；`addressbook-multiget` 分批；`If-None-Match: *` 的建立與重複建立的 412、正確與錯誤 `If-Match` 的修改、過期 ETag 的刪除 412、不存在的 404；CalDAV 的探索（`calendar-home-set`）與 `calendar-multiget` 至少一個煙霧測試。
- 以行程內的假伺服器或假的處理常式（Infrastructure.Tests）：http 的網址被拒、轉址到 http 或其他可註冊網域時不送出驗證標頭並失敗、同一個可註冊網域的分割主機可以使用（例如 `contacts.example.com` 到 `p12-contacts.example.com`）、`DOCTYPE` 的回應被拒、超過大小上限的回應中止、`supported-report-set` 沒有 `sync-collection` 時走退回比對、每一種寫入結果的分類、`Retry-After` 的讀取、SRV 與 `TXT` 的使用順序（假的查詢）。
- 日誌不含網址的路徑、帳密與內容（以測試的日誌收集器斷言至少一個情境）。
- 架構測試、`check.ps1 -Check Build,Format`、你新增的 Infrastructure 與 Integration 測試類別通過。
