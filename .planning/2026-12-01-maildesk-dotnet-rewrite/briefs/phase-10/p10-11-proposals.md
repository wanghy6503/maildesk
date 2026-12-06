# P10-11 提案與確認流程

- **Effort**：high　**依賴**：P10-01（`src/MailDesk.Core/Ai/Proposals/AiProposals.cs`、`src/MailDesk.Core/Ai/Access/MailboxAccess.cs`）、P06-06（操作介面）
- **先讀**：`briefs/phase-10/common.md`；規格 11.1 第 3 點、11.9（主要依據）、11.11 第 1 ～ 3 點、11.18；ADR-0019 第 5 ～ 6 點；第 6 章（`IMailOperations`、動作策略與檢視、復原與短暫通知）、10.4（稍後處理）、7.x（草稿服務、`mailto:` 的純文字內文如何成為草稿、`IComposeLauncher`）。現有程式：`IMailOperations`、`IUndoHistory`、`MailActionPlanner`、`ISnoozeService`、`IDraftService`、`IComposeLauncher`、`StatusBarService` 的通知、規則的管理視窗（新視窗的寫法）、操作命令與短暫通知（`Presentation/Operations`）。存取政策 `IMailboxAccessPolicy` 的實作由 P10-10 同時進行，你以假的實作測試。

## 範圍

1. **儲存**（Infrastructure `Ai/Proposals`；移轉 `0019_ai_proposals.sql`，你擁有；基準中沒有 `0017`、`0018` 時建立佔位檔）：提案的全部欄位（11.9 第 1 點），作用的討論串另存建立時的寄件者與主旨快照（顯示用）。實作 `IAiProposalSink`（只記錄並通知，**不執行任何動作**）；另定義給介面使用的 Core 介面（例如 `IAiProposalStore`）：列出與觀察待確認的提案、取得詳情、**原子地**把待確認改為處理中（同一個提案只能被採用一次）、記錄採用的結果或失敗、拒絕、過期（24 小時；啟動時把已結束的助手對話中待確認的提案標為過期——助手的工作階段在應用程式結束時都已結束）。
2. **執行**（Presentation `Ai/Proposals`）——**唯一**能讓提案產生副作用的地方，只由使用者的確認（或「在本次對話內記住」）觸發：
   - 先以 `IMailboxAccessPolicy` 再次檢查等級與每個作用對象（`CheckThreadsAsync` 或 `CheckAccountAsync`）；不允許時整個提案失敗，訊息不說明是哪一項。
   - 整理類：`IMailOperations.PerformAsync`（來源為使用者，選擇合適的檢視讓封存、搬移、標籤的語意正確，並寫清楚你的選擇），完成後 `IUndoHistory.Push` 並顯示帶「復原」的短暫通知，與使用者自己執行一樣。
   - 稍後處理：`ISnoozeService`。
   - 草稿與回覆草稿：草稿服務建立草稿（收件者、主旨、純文字內文；沿用 `mailto:` 把純文字放進草稿的既有做法），再以 `IComposeLauncher` 開啟。**寄送要求**同樣只建立草稿並開啟，焦點放在「傳送」（沒有既有的方式時，以撰寫檢視的最小擴充提供，寫清楚）；**沒有任何程式路徑自動寄出**。
   - 結果寫回儲存（操作批次、草稿識別碼或失敗原因）。
3. **確認的介面**：
   - 提案卡片（WPF 控制項，助手的對話與提案清單共用）：來源、種類、受影響的討論串（寄件者、主旨、日期；超過 10 個時可以展開）、參數（可以修改：目的資料夾或標籤、喚回時間、草稿的帳號與寄件身分、收件者、主旨、內文）、模型的說明（以引文的樣式、純文字）、「採用」「拒絕」；整理類多一個「這次對話中同類的動作不再詢問」。草稿類註明「不會自動寄出」。
   - 「在本次對話內記住」：以（工作階段、帳號、種類）為範圍保存在記憶體；之後符合的提案自動經同一個執行路徑採用（仍記錄、可以復原），草稿與寄送類一律不適用。
   - **提案清單視窗**（命令 `ai.proposals.open`，與規則的管理視窗相同的形式）：列出待確認與最近處理過的提案，可以逐一確認；MCP 來源的提案到達時以通知列說明「外部代理「名稱」提出 N 項待確認的動作」並提供開啟清單（同一個來源的通知合併，不重複堆疊）。
4. 介面文字放在你的資源檔；命令標題加進 `CommandStrings`；命令登錄與快捷鍵（不需要預設的快捷鍵）。

## 不要做

- 建立提案的工具（P10-10）、助手的對話（P10-12）、MCP（P10-15）。

## 允許修改的共用檔案

- `CommandStrings` 與命令登錄的新增；撰寫檢視為「焦點放在傳送」的最小擴充；相依注入在你的範圍內提供 `AddAiProposals()` 與介面的註冊方法。

## 驗收

- **沒有旁路**（測試證明）：`IAiProposalSink.SubmitAsync` 不呼叫任何執行；只有確認命令與「記住」的自動採用會呼叫執行器（以假的 `IMailOperations`、`ISnoozeService`、`IDraftService`、`IComposeLauncher` 記錄呼叫）；同一個提案同時採用兩次只執行一次；拒絕、過期、失敗的提案不能再採用。
- 執行時再次檢查政策：授權被移除或討論串被搬到排除的資料夾之後採用，提案失敗且沒有任何呼叫。
- 整理類採用後可以復原（`IUndoHistory` 收到項目）；草稿類只建立並開啟草稿；寄送要求沒有呼叫任何寄送或凍結的服務。
- 「在本次對話內記住」只作用在同一個工作階段、帳號與種類的整理類提案。
- 過期（注入時間）與啟動時的過期。
- 提案卡片與清單的 ViewModel 測試（參數修改、展開、狀態、通知合併）。
- `pwsh scripts/check.ps1 -Check Build,Format`、架構測試、Core、Infrastructure、Presentation 中你新增與受影響的測試通過。
