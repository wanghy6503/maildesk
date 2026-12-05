# P07-10 MIME 組裝與快照

- **Effort**：high　**依賴**：P07-04（已整合，API 摘要見 `w2-api.md`）；P07-02 的序列化輸出格式見 `editor-protocol.md`
- **先讀**：`common.md`、`w2-api.md`、規格 7.3 第 4 點、7.6 第 4 ～ 6 點、7.9 第 3 點（草稿副本的差別）、8.3、8.4；ADR-0006 第 21、23 點；`docs/notes/mailkit5-usage.md` 第 0 節、第 6.6、6.7 節、第 7 節。

## 目標

以 MimeKit 把一份草稿的保存結果組裝成**規範形式**的 MIME 位元組：寄送的快照（沒有 Bcc 標頭）與草稿上傳的副本（保留 Bcc、加 `X-MailDesk-Draft-Revision`），並證明快照解析後重新序列化逐位元組相同、經 SMTP 與 APPEND 後也相同。

## 範圍（獨佔）

- `src/MailDesk.Infrastructure/Mime/Composing/**`（新建）。
- `tests/MailDesk.Infrastructure.Tests/Mime/Composing/**`；需要時 `tests/MailDesk.Integration.Tests/Mime/Composing/**`（以行程內 SMTP 伺服器與 Dovecot 驗證線路與寄件備份中的位元組）。
- 不碰 `Mime/` 下既有的解析程式。

## 內容

1. **輸入**（你定義的記錄）：身分（顯示名稱、位址、回覆地址）、收件者、副本、密件副本、主旨、Message-ID、In-Reply-To、References、凍結的時間與時區位移、格式（HTML 或純文字）、序列化的 HTML 與純文字、附件清單（檔名、內容類型、內容的讀取方式（內容檔案區的雜湊或資料流）、Content-ID、是否內嵌、是否為 `message/rfc822`）、用途（寄送的快照或草稿副本，草稿副本另帶修訂）。
2. **結構與標頭**（規格 8.4 第 1、2 點）：省略空的層；內嵌圖片只包含 HTML 參照到的 Content-ID（參照的判斷以 `cid:` 的值比對，不分大小寫）；沒有 Bcc（快照）；不加 User-Agent、X-Mailer；Date 帶時區位移；不讓 MimeKit 自己產生 Message-ID 或以電腦名稱為網域的任何值（`new MimeMessage()` 會產生，要覆寫）。
3. **規範形式**（第 3 點）：所有文字部分 UTF-8 quoted-printable、其他 base64、CRLF、每行不超過 998 位元組、以換行結尾、標頭 RFC 2047；序列化時明確指定 `NewLineFormat.Dos`。組裝之後以 `MimeMessage.Load` 解析再序列化，位元組不同時擲例外（防止之後的改動悄悄破壞快照）。
4. **檔名**（第 4 點）：`Content-Disposition` 的 `filename` 用 RFC 2231、`Content-Type` 的 `name` 用 RFC 2047（在參數本身設定編碼方式）。
5. **以附件轉寄**：附件是 `message/rfc822`，內容是來源的原始位元組，檔名為來源主旨加 `.eml`（主旨中不能用於檔名的字元替換）。
6. **輸出**：位元組（或寫入內容檔案區並回傳雜湊與大小），以及信封（MAIL FROM、去重的 RCPT TO）。
7. **SMTP 的 LocalDomain 常數**（`[127.0.0.1]`）放在這裡或 P07-12 都可以；決定後在回報中說明。

## 驗收條件

- **黃金樣本測試**：純文字、HTML、HTML 加內嵌圖片、HTML 加附件、全部都有、以附件轉寄，各一份固定輸入的輸出（Date 與 boundary 以注入的方式固定），與簽入的樣本逐位元組比較。
- **密件副本不外洩**：快照中沒有 Bcc 標頭、任何部分都不含密件副本的位址；信封包含它；草稿副本保留 Bcc 標頭。
- **M13**：三個以上附件、兩張內嵌圖片、中文長檔名（超過 75 個位元組，會折行）、中文主旨與顯示名稱；解析回來的檔名、主旨、名稱、內容雜湊都與輸入相同；沒被參照的內嵌附件不出現。
- 規範形式的檢查：每行長度、換行、編碼；解析後重新序列化逐位元組相同。
- 經行程內 SMTP 伺服器寄出、與以 APPEND 附加到 Dovecot 的位元組都等於快照（可以放在 Integration，沿用 MailKit 使用指南第 6.7 節的作法）。
- `dotnet test` 對你的測試通過；`Build,Format`、架構測試通過。

## 禁止事項

- 不在快照中放任何揭露電腦名稱或應用程式版本的標頭；不在組裝之後再修改位元組。
