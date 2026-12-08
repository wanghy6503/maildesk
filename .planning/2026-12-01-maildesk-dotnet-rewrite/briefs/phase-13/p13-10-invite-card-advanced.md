# P13-10 邀請卡片的進階：衝突、加入行事曆、回覆狀態的寫回（Effort：high）

先讀 `briefs/phase-13/common.md`。

## 目標

在 R1 的會議邀請卡片上加入：在行事曆中（有我的副本時）、時間衝突的提示、回覆時「同時加入行事曆」與行事曆的選擇、副本落後的處理，以及回覆後把回覆狀態寫回我的副本。帳號沒有開啟行事曆同步時，卡片的行為與 R1 完全相同。

## 規格

第 17.9 節（全部）、17.8（寫入的規則，由 P13-08 的服務執行；你負責決定何時新增哪一種意圖）、17.2 第 2 點（擁有者）、10.7（R1 的卡片與回覆，回覆的郵件照舊寄出，17.8 第 6 點）、D53。

## 契約（整合後的基準中已有，啟動訊息會寫明檔案）

- P13-07 的發生查詢服務中的「與時段重疊的發生」。
- P13-08 的我的副本查詢、行事曆清單（可寫入、擁有者）、新增意圖的服務（加入行事曆、寫回回覆狀態）、「這個資源有尚未同步的變更」。
- P13-09 的「前往某個行事曆事件的某一次發生」。
- P13-06 的資源解析（從邀請的原文取得系列與單次的識別、序號、時間戳記、來賓看得到的內容）。
- **P13-08 的實際介面**（`src/MailDesk.Core/Calendar/CalendarSyncContracts.cs`）：`ICalendarWrites`：`FindMyCopyAsync(account, invitation)`（我的副本與「副本較舊」的判斷）、`GetWritableCalendarsAsync`、`AddToCalendarAsync(CalendarAddRequest)`、`WriteBackAnswerAsync(CalendarAnswerRequest)`、`HasUnsyncedChangesAsync`、需要處理的寫入 `GetProblemsAsync`、`RetryAsync`、`DiscardAsync`；`ICalendarSync.CalendarMailArrived(account)`（收到含行事曆部分的新郵件時觸發同步）。`ICalendarDirectory`（行事曆清單）在 Core 的 `CalendarContracts.cs`。
- **需要處理中心的行事曆寫入**：比照 `src/MailDesk.Presentation/Attention/` 的既有來源與 `src/MailDesk.Desktop/Attention/AttentionShell.cs` 的接法，新增 `CalendarWriteAttentionSource`（`GetProblemsAsync` 的項目與再試、捨棄；404 的副本提供「加入行事曆」）。這兩個位置也在你的範圍（`AttentionShell.cs` 只在最後加一段）。行事曆同步狀態的需要處理由 P13-05 負責。

## P13-07 已合併的部分

- **邀請的時段**：邀請的原文不在行事曆的儲存中，用 `src/MailDesk.Infrastructure/Calendar/Expansion/CalendarResourceExpander.cs` 的 `Upcoming(CalendarResourceSnapshot resource, DateTimeOffset now, DateTimeZone localZone, ct)` 取得系列從現在起的下一次發生（正在進行的也算；只往後找 366 天），以邀請的原文組一個 `CalendarResourceSnapshot`（`src/MailDesk.Infrastructure/Calendar/CalendarContracts.cs`）。只針對某一次的邀請取那一次（`Expand` 以那一次附近的視窗，或直接用解析的開始與結束）。
- **衝突**：Core 的 `ICalendarOccurrenceQuery.FindConflictsAsync(slot, CalendarConflictCriteria(ExcludedUid), ct)`（排除規則依規格 17.9 第 2 點，已實作在查詢服務中）。
## 獨佔的範圍

- `src/MailDesk.Infrastructure/Invites/`：在既有的邀請服務中加入行事曆的部分（R1 的回覆流程不變）；可以新增 `Invites/Calendar/` 子資料夾。
- `src/MailDesk.Core/Invites/`：卡片的資料型別加入新的欄位。
- 閱讀區的卡片：請找出 R1 的卡片 ViewModel 與它在閱讀頁或卡片中的呈現（`Presentation/Reading` 的邀請、閱讀頁的網頁資產或 WPF 的卡片），加入新的區塊與「同時加入行事曆」的選擇；記住每個帳號上次選擇的行事曆（設定）。
- 資源檔：邀請卡片的字串檔（新增鍵）。
- 測試：`tests/MailDesk.Infrastructure.Tests/Invites/`、`tests/MailDesk.Presentation.Tests/Reading/` 的邀請測試、必要時 `tests/MailDesk.WebView.Tests/ReadingPane/`；Integration 的一個端對端：Radicale 上有行事曆時，收到邀請 → 接受並加入行事曆 → 伺服器上出現資源、我的 `PARTSTAT` 正確 → 回覆的郵件照舊寄出（測試的 SMTP 伺服器）。
- 不改 P13-06 ～ P13-09 的檔案（需要時在回報中提出）。

## 要做的事

1. **在行事曆中**（17.9 第 1 點）：我的副本（P13-08 的查詢）與「在行事曆中檢視」（P13-09 的導覽）。
2. **衝突**（17.9 第 2 點）：只在方法是邀請或更新、我的答案還不是接受或拒絕時；時段的選擇（系列取現在之後的下一次發生、只針對某一次的取那一次、已經過去的不檢查——現在以注入的 `TimeProvider`）；排除條件；顯示前 3 個與總數；點按標題跳轉。
3. **加入行事曆**（17.9 第 3 點）：只在沒有副本、帳號有可寫入的自己的行事曆時；預設勾選；行事曆的預設選擇與記住上次選擇；拒絕不加入；回覆成功送出（凍結並提交）後新增「加入行事曆」的意圖。
4. **副本落後**（17.9 第 4 點）：比較序號、時間戳記與來賓看得到的內容；卡片顯示邀請的版本與說明；回覆時寫回意圖要求以邀請的版本取代。
5. **寫回回覆狀態**（17.9 第 5 點）：有我的副本時回覆後新增意圖；只針對某一次的邀請只影響那一次（D53，意圖的內容要帶 `RECURRENCE-ID`）；主辦人是自己時不寫回。
6. **失敗**：行事曆的寫入失敗不影響回覆的郵件；寫入的需要處理項目由 P13-08 產生，卡片顯示「尚未同步」直到完成。

## 驗收條件

- Infrastructure 與 Presentation：沒有開啟行事曆同步時卡片與 R1 相同（既有的 `Invites/*`、`Reading/ReadingInviteTests` 通過）；有副本時的「在行事曆中」；衝突的時段選擇、排除條件與顯示（含背對背不算、全天不算、空閒不算、相同 `UID` 不算、已過去不檢查）；加入行事曆的出現條件、預設與記住的選擇、拒絕不加入；副本落後的判斷（序號、時間戳記、只有來賓看不到的差異時不算落後）；單次發生的邀請只寫那一次；主辦人是自己時不寫回；回覆郵件在行事曆寫入失敗時仍然寄出。
- Integration（Radicale 加測試的 SMTP 伺服器）：第 6 段的端對端，以及「已有副本 → 回覆暫定 → 伺服器上只有我的 `PARTSTAT` 改變、其他屬性保留」。
- 架構測試、`check.ps1 -Check Build,Format`。
