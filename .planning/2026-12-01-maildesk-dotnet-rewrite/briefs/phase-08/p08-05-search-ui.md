# P08-05 搜尋介面

- **Effort**：high　**依賴**：P08-02（查詢語言、本機查詢與搜尋清單的狀態，已整合）、P08-06（信內尋找的標示入口，已整合）；與 P08-04（遠端搜尋）平行
- **先讀**：`briefs/phase-08/common.md`；規格 9.4、9.7、9.8（主要依據）、9.9 第 5 點、2.1、2.7（Esc 的優先序）、6.4；ADR-0013 決策 5 ～ 7；UI/UX 建議書的搜尋工作區與 J03（`../docs/MailDesk-UI-UX-Redesign-Proposal.zh-TW.md` 第 5.5 節與 J03，唯讀）。現有程式：`src/MailDesk.Core/Search/`（`SearchQueryParser`、`SearchNode.Conditions()` 與 `Remove`、`SearchListStatus`、`SearchCoverage`、遠端的 `RemoteSearchStatus` 與 `ISearchThreadListQuery.SearchServerForMore`——遠端的實作由平行的 P08-04 完成，你以這個契約與測試替身開發）、`src/MailDesk.Presentation/Mailbox/ThreadListViewModel.cs`（`SearchStatus`、空狀態的種類）、`src/MailDesk.Presentation/Workspace/WorkspaceContext.cs`（`Search`、返回堆疊）、搜尋欄控制項（`src/MailDesk.DesignSystem/Mail/MailSearchBox.cs`）、外殼的搜尋接線（`src/MailDesk.Desktop/MainWindow.xaml(.cs)` 的 `AttachSearch`）、資料夾窗格（`FolderTreeViewModel`、`FolderPaneView`）、信內尋找的標示入口（`ReadingViewModel.FindInThread?.HighlightTerms`）。

## 範圍

1. **搜尋欄**：聚焦時顯示範圍 chip（目前檢視的種類、帳號與資料夾或標籤）；清單的篩選以 chip 顯示；按 Enter 或選擇建議才執行，組字期間的 Enter 不送出；移除範圍 chip 擴大為該帳號的所有郵件、再移除帳號 chip 為所有帳號（檢視描述的種類改為所有郵件）；執行後語法樹的條件詞項顯示為可移除的 token，移除時以 `Remove` 得到新的查詢文字重新搜尋。
2. **建議**：最多 8 項、上下鍵、Enter 採用；空白時運算子提示與最近的搜尋（`recent_search`，最多 10 筆、可清除）；欄位名稱補全；`from:`／`to:`／`cc:` 的聯絡人（收件者歷史，依往來頻率）；`in:`／`label:` 的資料夾與標籤（依資料夾窗格的順序）；`after:`／`before:` 的日期；自由文字兩個字元以上的聯絡人。取得可取消、過期的不顯示、組字期間不更新。
3. **狀態與涵蓋範圍**：清單上方的說明列與清單位置的空狀態依 9.8 第 5 點的表（搜尋中、沒有結果且涵蓋完整、部分內文未下載、回補未完成、索引更新中、遠端搜尋中與每個帳號的狀態、搜尋沒有完成與「繼續搜尋」——`DisableTimeBudget` 後重新載入、查詢無效與無效的詞項、查詢已修正），以及「也搜尋垃圾桶與垃圾郵件」（檢視描述的 `SearchIncludesTrashAndSpam`）、「再找 200 封」（`SearchServerForMore`）。只採用目前世代的狀態。
4. **結果的呈現**：清單列的主旨與摘要中符合的文字以強調樣式標示（以與索引相同的正規化比對：NFKC、不分大小寫）；開啟討論串時以 `FindInThread.HighlightTerms` 標示內文中的文字詞項。
5. **儲存搜尋**：移轉 `0010_saved_search.sql`（你擁有：`saved_search` 與 `recent_search`，見規格 9.11）；「儲存這個搜尋」（預設名稱是查詢文字）、資料夾窗格的「已儲存的搜尋」區段（有項目時才顯示）、重新命名、刪除、調整順序；開啟它就是在該範圍執行該查詢（加入返回堆疊）；範圍中的帳號或資料夾已不存在時說明並提供刪除或改為所有郵件。說明文字不暗示伺服器端。
6. **Esc 與返回**：依 2.7；在搜尋結果中更換文字、範圍或條件不加入返回紀錄；離開搜尋還原搜尋前的檢視、選取、捲動與焦點（既有的返回堆疊，確認並補測試）。
7. **命令**：「搜尋」（聚焦搜尋欄，沿用既有的命令或新增，預設 Ctrl+E，衝突時在回報中說明）、「儲存這個搜尋」。命令標題加進 `CommandStrings`。
8. 範例資料模式（沒有 `ISearchIndexStatus` 與本機搜尋）時，搜尋欄照常、狀態以替身處理，不因缺少服務而失敗。

## 不要做

- 查詢的解析與執行（已完成）；遠端搜尋的執行（P08-04）；簡繁通用（P08-09）；信內尋找本身（已完成）。

## 允許修改的共用檔案

- 搜尋欄控制項、外殼的搜尋接線、清單的空狀態與說明列、資料夾窗格中新增的區段、`WorkspaceContext` 中與搜尋有關的部分（不改變一般檢視的行為）、`MailboxView` 中與搜尋範圍有關的最小部分。
- `CommandIds`、`CommandStrings`（中英文）、預設的快捷鍵表：只新增你的命令。
- 相依注入：在你的範圍內提供 `Add…()`，由 Main 接到桌面程式。

## 驗收

- ViewModel 測試：範圍 chip 的內容與移除後的檢視描述、篩選 chip、條件 token 的移除、建議的各種來源與取消、組字期間不送出也不更新建議、每個狀態的說明與動作、切換範圍或查詢時過期的狀態與結果不倒灌、最近的搜尋（上限與清除）、儲存搜尋的新增／重新命名／刪除／排序／開啟／範圍失效、Esc 的優先序與返回還原。
- 控制項測試：搜尋欄的 chip、token 與建議清單的鍵盤操作與 UI Automation（名稱、角色）。
- 移轉的測試。
- `pwsh scripts/check.ps1 -Check Build,Format`、架構測試、Presentation、DesignSystem 與你修改到的專案的測試通過。
- 回報中列出打算的端對端情境（J03：在收件匣按 Ctrl+E、輸入、Enter、開啟結果、Esc 回到原位；移除範圍 chip；無結果時也搜尋垃圾桶與垃圾郵件；儲存搜尋後從資料夾窗格開啟）。
