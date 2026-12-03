# P04-07 MIME 解析與郵件建模（Effort：xhigh）

## 目標

把 IMAP 配接器取得的完整摘要（`FullMessageSummary`：ENVELOPE、BODYSTRUCTURE、標頭）轉成儲存寫入用的 `IncomingMessage`，包括 MIME 部分的角色判定與附件的中繼資料；提供內文文字的解碼（字元集與傳輸編碼）與摘要的產生；把退訂標頭加入郵件的寫入。單一郵件的資料問題不影響其他郵件。同步執行者（P04-06，平行開發）與之後的內文下載服務（P04-09）呼叫你的 API，不再自己處理 MIME。

## 你獨佔的範圍

- `src/MailDesk.Infrastructure/Mime/`（新資料夾，命名空間 `MailDesk.Infrastructure.Mime`）
- `src/MailDesk.Infrastructure/Storage/Mail/` 中，只為了退訂標頭修改：`MailModel.cs` 的 `IncomingMessage`（加兩個屬性）與 `MailStore.Messages.cs` 的 `WriteMessage`（寫入 `message.list_unsubscribe`、`list_unsubscribe_post`，這兩個欄位已由 `0002` 加入）。其他儲存的檔案不修改。
- 測試：`tests/MailDesk.Infrastructure.Tests/Mime/`、`tests/MailDesk.Integration.Tests/Mime/`；退訂欄位的寫入測試可以加在 `tests/MailDesk.Infrastructure.Tests/Storage/Mail/` 的新檔案中。

## 規格

`docs/SPEC.md` 4.14 第 1 點（部分的角色，主要依據）與第 6 點（解碼與摘要）、4.13 第 1、6、7 點（新郵件的對應、單一郵件的資料問題、退訂標頭）、4.1 第 7 點（啟動時放寬單一標頭的長度上限）、4.10 第 3、4 點（Gmail 的識別碼）、3.5（識別鍵用到的標頭）、3.10（MIME 部分與下載完整性）。`docs/notes/mailkit5-usage.md` 第 3.6 ～ 3.8 節與第 7 節（字元集、超長標頭、MimeKit 5）。`docs/TESTING.md` 的 O07。Legacy 的對照：`.planning/2026-12-01-maildesk-dotnet-rewrite/research/legacy-02-sync-engine.md` 第 3.7、10b 節（第 10 項：抓取整封原始郵件並把附件寫入磁碟）。

Wave 1 的 API 見 `briefs/phase-04/w2-wave1-api.md`。儲存的寫入模型見 `src/MailDesk.Infrastructure/Storage/Mail/MailModel.cs`（`IncomingMessage`、`MessagePart`、`PartRole`、`MessageAddresses`）。

## 設計要求

1. **對應**：`FullMessageSummary` → `IncomingMessage`。ENVELOPE 的位址轉成 Core 的 `EmailAddress`（沒有 `@` 的群組名稱不是位址，不列入；群組成員照常列入）；Message-ID、In-Reply-To、References（摘要中的 `References` 標頭）、主旨、Date、INTERNALDATE、大小；使用標籤的帳號帶 X-GM-MSGID、X-GM-THRID（十進位字串）；退訂標頭展開折行後的原始值。對應是純函式，不需要連線或資料庫。
2. **部分的角色**（4.14 第 1 點）：依 BODYSTRUCTURE 產生 `MessagePart` 清單（部分編號、內容類型、角色、字元集、檔名、Content-ID、解碼後大小的估計）。`multipart/alternative` 選能顯示的版本中最偏好的一個（`text/html` 優於 `text/plain`），其他是 `Other`；`multipart/related` 取根部分（`start` 參數，沒有時第一個）；其餘位置沒有檔名、Content-Disposition 不是 attachment 的 `text/plain` 與 `text/html` 也是內文；內嵌是 related 中根以外的部分與 Content-Disposition 為 inline 的圖片；`message/rfc822` 整個是一個附件，不展開；其他是 `Other`。巢狀的 alternative 與 related、mixed 裡的 alternative、只有附件的郵件、單一部分郵件都要涵蓋。部分編號在同一封郵件內不可重複。
3. **檔名**：Content-Disposition 的 `filename` 與 Content-Type 的 `name`，含 RFC 2231 的分段與字元集、RFC 2047 的編碼字（常見的錯誤用法：在參數中使用編碼字）；解碼失敗時保留可讀的部分，不擲例外。大小的估計：base64 約為八位元組數的 3/4，其他照原值。
4. **字元集與解碼**（4.14 第 6 點）：提供 (a) 解除傳輸編碼（base64、quoted-printable、7bit、8bit、binary；可以串流處理大的部分），給 P04-09 把下載的原始位元組轉成內容檔案；(b) 依宣告的字元集把內文位元組解碼成文字：先正規化字元集名稱（別名表，例如 `x-gbk`、`gb2312` → GB18030、`big5-hkscs`、`ks_c_5601-1987`、`utf8`、帶引號或空白的值），不認得時以 UTF-8 嚴格解碼、失敗再以 Latin-1，並以 `ILogger` 記錄（郵件識別碼與原因，不記內容）。Big5、GB18030 需要已登錄的字碼頁提供者（桌面程式啟動時已登錄；測試中自行登錄）。
5. **摘要**（3.10 第 5 點、4.14 第 6 點）：由內文文字產生：HTML 去掉標記、指令碼與樣式、解碼字元參照，合併空白後取前 400 個字元；純文字合併空白後取前 400 個字元。伺服器的預覽文字只在內文下載之前作為摘要（給 P04-06 寫入新郵件時使用）。`Storage/Search/SearchDocument.cs` 中已有私有的 HTML 轉文字與字元集解碼；行為一致時可以讓兩者共用你的實作，但這會改到範圍外的檔案，請在回報中提出，不要自行修改。
6. **單一郵件的資料問題**（4.13 第 6 點）：任何欄位無法解析（主旨的編碼字錯誤、日期格式錯誤、BODYSTRUCTURE 異常、字元集不認得）時，以 ENVELOPE 的值或空值寫入，郵件照常出現在清單中；對應函式永遠不因單一郵件的資料擲出例外，而是回傳結果並附上問題清單，呼叫端記錄日誌（郵件的 UID 與原因）。
7. **啟動設定**（4.1 第 7 點）：提供一個在建立任何郵件用戶端之前呼叫的方法，把 MimeKit 的單一標頭長度上限放寬為 1 MB；Main 會在桌面程式與命令列診斷的啟動流程中呼叫它（你不修改 `src/MailDesk.Desktop`）。要有測試證明超過預設 16 KB 的 References 標頭在設定後不會消失。
8. **退訂標頭**（4.13 第 7 點）：`IncomingMessage` 加 `ListUnsubscribe`、`ListUnsubscribePost`；`WriteMessage` 在建立郵件時寫入兩個欄位。郵件寫入後標頭欄位不再改變（既有的規則），所以已存在的郵件不更新。重要度標頭不保存。
9. 協定資料（字元集別名等）若含中日韓文字，放在只含那張表的檔案，並在回報中提出加入架構測試的例外清單；產品程式碼的其他地方不得出現中日韓字串（架構測試會檢查）。

## 驗收條件

- **快照測試**（O07 的解碼部分）：以樣本集驗證 MIME 結構到 `MessagePart` 的對應與內文解碼的結果，樣本至少包括：RFC 2047 的 Big5、GB18030、UTF-8 主旨與名稱；RFC 2231 的分段檔名與中文檔名；巢狀 multipart（mixed 內含 alternative 與 related）；只有 HTML、只有純文字、只有附件；`message/rfc822` 附件；宣告錯誤的字元集（宣告 Big5 實際是 UTF-8、宣告 ISO-8859-1 實際是 Big5、不存在的字元集名稱）；quoted-printable 與 base64 的內文。樣本用 MimeKit 產生或寫成原始字串，放在測試程式中（不得使用真實的郵件內容；網域只用 example.com 等）。
- **以 Dovecot 驗證真實的 BODYSTRUCTURE**：把樣本附加到 Dovecot（`ImapSeeder`），以 P04-04 的 `ImapSession.FetchSummariesAsync` 取得摘要再對應，結果與直接由 MIME 推得的預期一致；這證明 BODYSTRUCTURE 的部分編號與角色和實際下載的部分相符。
- 單一郵件的問題：格式錯誤的樣本產生結果與問題清單而不擲例外。
- 超長標頭的設定測試；退訂欄位的寫入與讀回測試。
- `pwsh scripts/check.ps1 -Check Build,Format` 通過；你的單元與整合測試全部通過；**`dotnet test --project tests/MailDesk.Architecture.Tests` 通過**。

## 禁止

- 不連線、不下載內容、不寫入內容檔案（P04-09）；不實作同步流程（P04-06）。
- 不修改 `Storage/Search`、`Storage/Reading` 與儲存的其他檔案；不修改 `src/MailDesk.Desktop`。
