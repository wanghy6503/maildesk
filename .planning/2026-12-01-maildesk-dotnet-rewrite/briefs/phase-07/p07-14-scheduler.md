# P07-14 本機排程服務

- **Effort**：high　**依賴**：P03-02（已完成）、P07-01（已完成）
- **先讀**：`common.md`、規格 8.7、8.8；`src/MailDesk.Infrastructure/Scheduling/IScheduleHandler.cs`（契約）；`src/MailDesk.Infrastructure/Storage/Migrations/0008_schedule.sql`。
- **擁有的移轉指令稿**：`0008_schedule.sql`。
- **已整合的相鄰任務**：P07-11（`w2-api.md`）實作了種類 `send` 的 `SendScheduleHandler`，而且**直接以 SQL 寫入與取消 `schedule` 的列**（建立寄送、立即寄送、變更時間、返回草稿；寄送被刪除時由觸發程序刪除排程）。所以你的服務必須提供「重新評估」的方法，並在註冊時讓寄送的變動通知（`ISubmissionReader.Changed`）觸發重新評估（容器中沒有寄送服務時略過）；處理常式只能在「等待中 → 已觸發或已錯過」的條件更新成功之後呼叫。之後可以把 P07-11 改為使用你的寫入 API：在回報中提出建議即可，不要修改 `src/MailDesk.Infrastructure/Sending/**`。

## 目標

通用的持久化本機排程：寄送的倒數與延後寄送是第一個使用者（P07-11 實作種類 `send` 的處理常式），Phase 9 的稍後處理與未回覆提醒會加入新的種類。

## 範圍（獨佔）

- `src/MailDesk.Infrastructure/Scheduling/**`（`IScheduleHandler.cs` 是契約，不修改）、需要時 `src/MailDesk.Core/Scheduling/**`（給 Presentation 使用的介面，例如查詢某個擁有者的排程）。
- `src/MailDesk.Infrastructure/Storage/Migrations/0008_schedule.sql`。
- `tests/MailDesk.Infrastructure.Tests/Scheduling/**`（需要時 `tests/MailDesk.Core.Tests/Scheduling/**`）。

## 內容

1. **排程的寫入 API**：在呼叫端的寫入交易中建立排程（種類、擁有者、到期時間）、取消某個擁有者的等待中排程、變更到期時間；也提供自己開交易的非同步版本。寫入之後通知服務重新評估（交易提交後）。
2. **服務**（主機的背景服務）：
   - 以注入的 `TimeProvider` 只為最早到期的等待中排程設一個計時器（`TimeProvider.CreateTimer`，測試可以用假的時間來源推進）。
   - 到期時，在一個寫入交易中：以「狀態仍是等待中」為條件改為已觸發或已錯過（現在晚於到期時間加 60 秒即錯過），記下觸發時間，並呼叫該種類的 `IScheduleHandler`；處理常式擲出例外時回復，記錄錯誤，該排程在 1 分鐘後再評估一次（不要無限快速重試）。沒有登錄處理常式的種類記錄錯誤並保持等待中。
   - 啟動時：到期時間早於現在減 60 秒的等待中排程一律改為已錯過（同樣呼叫處理常式），其餘照常排定。
   - 系統從睡眠恢復與系統時間改變時重新評估（桌面程式已經在睡眠恢復時通知同步，看 `src/MailDesk.Desktop/Program.cs` 的 `PowerModeChanged`；你提供一個通知方法，接線由 Main 做或你做最小修改並標示）。
   - 停止時取消計時器，不等待處理常式以外的工作。
3. **讀取**：某個擁有者的排程（種類、擁有者 → 到期時間與狀態），供介面顯示倒數或預定時間。
4. **清理**：已觸發、已錯過、已取消的排程保留 7 天後由背景維護刪除（看 `Storage/Maintenance` 的既有作法加入，或由服務自己定期執行）。
5. 處理常式依種類以相依注入登錄（`IEnumerable<IScheduleHandler>`），同一種類重複登錄時啟動失敗並說明。

## 驗收條件

- 時間推移測試：到期準時觸發；晚 59 秒仍觸發、晚 61 秒是錯過；多個排程依到期順序；新增更早的排程會重設計時器；取消後不觸發；變更時間。
- 啟動時的錯過判斷；睡眠恢復（呼叫通知方法後立即評估）跨過到期時間時是錯過（M16 的寄送部分以此為基礎）。
- 觸發與取消競爭只有一個成功；處理常式擲出例外時排程維持等待中並在之後再評估；觸發的狀態與處理常式的寫入在同一個交易（以會擲例外的處理常式證明一起回復）。
- `dotnet test --project tests/MailDesk.Infrastructure.Tests --filter-namespace "*Scheduling*"` 通過；架構測試通過。

## 禁止事項

- 不自動補做錯過的排程；不以輪詢代替計時器（重新評估只在事件發生時）；不在寫入交易中等待。
