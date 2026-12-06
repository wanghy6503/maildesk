# P09-07 會議邀請卡片與回覆

- **Effort**：high　**依賴**：P09-01、P05-07（閱讀區的附件與卡片，已完成）、P07-15（寄送的管線，已完成）
- **先讀**：`briefs/phase-09/common.md`；規格 10.1 第 3 點、10.7（主要依據）、10.11、4.14（MIME 部分的角色）、5.4（郵件卡片）、5.14（附件）、5.17（閱讀頁的協定）、第 8 章（凍結、MIME 組裝、提交）；ADR-0018 第 8 點；Legacy 研究報告 07 第 1 章（偵測、時區、REPLY、最小集合）；RFC 5545、RFC 5546（iTIP）。現有程式：MIME 部分（`message_part` 的角色與內容下載）、閱讀區的卡片與通知、寄送（凍結、MIME 組裝 `MessageAssembler`、`ISubmissionCommands`）、身分與我的位址（`IIdentityDirectory` 一類）、檔案的開啟（附件的「開啟」做法）。

## 套件

- 使用 **Ical.Net**（MIT）。Main 會在 `Directory.Packages.props` 釘選確切版本並更新 `packages.lock.json` 與第三方聲明；你在需要的專案加入 `PackageReference`（允許修改該 csproj 這一處）。若發現 Ical.Net 在 .NET 11 有問題，回報並提出替代。

## 範圍

1. **偵測與解析**：郵件中 `text/calendar` 的部分（內文中的或附件）下載後以 Ical.Net 解析；同一份邀請在內文與附件重複時只顯示一張卡片；方法（REQUEST、CANCEL、REPLY、其他）；時區（檔內的 VTIMEZONE、IANA 與 Windows 的名稱）、全天、重複規則的摘要、地點、主辦人、與會者、`UID`、`SEQUENCE`、`DTSTAMP`。解析失敗時不顯示卡片，附件照常。
2. **卡片**：10.7 第 2 點的內容；我的答案；新版本與取消的提示（10.7 第 4 點：同一個 `UID` 在同一個討論串或來自同一個主辦人的郵件中比較）。卡片的呈現依閱讀頁的做法（新的協定訊息加入白名單並驗證）。
3. **回覆**：接受、暫定、拒絕組成 iTIP `REPLY`（`METHOD:REPLY`、只含我自己的 `ATTENDEE` 與 `PARTSTAT`、`UID` 與 `SEQUENCE` 沿用、`ORGANIZER`、`DTSTAMP` 為現在）與一段說明文字，`multipart/alternative` 的 `text/calendar; method=REPLY` 部分，主旨前綴依介面語言；收件者是主辦人；寄件身分是出現在與會者中的身分（都不在時用帳號的位址並在卡片上說明）；經凍結與提交送出（不經撰寫檢視；送出前顯示確認對話框說明會寄給誰）。答案記錄在 `invite_response`（移轉 `0015_invites.sql`，你擁有）；可以再改答案。
4. **匯出**：「匯出為行事曆檔」存成 `.ics`（暫存資料夾、加上網際網路區域的來源標記與附件另存相同）並以系統的預設程式開啟；文字說明不宣稱已寫入行事曆。

## 允許修改的共用檔案

- 閱讀區的卡片與閱讀頁協定中新增的部分、寄送管線中組裝 iTIP 回覆所需的最小擴充（例如 MIME 組裝接受額外的 `text/calendar` 部分）、需要 Ical.Net 的 csproj 中的 `PackageReference`。
- 相依注入在你的範圍內提供 `Add…()`。

## 驗收

- 樣本邀請（自撰，不用真實邀請）的解析測試：時區（VTIMEZONE、IANA、Windows 名稱）、全天、重複（每週、每月、到期與次數）、取消、更新（較高的 `SEQUENCE`）、REPLY、損毀的檔案。
- 回覆郵件的內容：MIME 結構、`METHOD:REPLY`、只有我的 `ATTENDEE`、`PARTSTAT`、`UID` 與 `SEQUENCE`、收件者是主辦人、寄件身分的選擇；經行程內的 SMTP 伺服器實際送出並解析。
- 新版本與取消的提示；答案的記錄與再次修改；重複部分只有一張卡片。
- 匯出的 `.ics` 內容與來源標記。
- `pwsh scripts/check.ps1 -Check Build,Format,Web`、架構測試、Core、Infrastructure、Presentation 與受影響的測試通過。
- 回報中列出打算的端對端情境。
