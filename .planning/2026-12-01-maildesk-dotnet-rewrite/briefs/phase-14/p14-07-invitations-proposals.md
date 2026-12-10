# P14-07 邀請的寄送與提議新時間（Effort：high）

先讀 `briefs/phase-14/common.md`。

## 目標

依能力描述由 MailDesk 寄出 iTIP 邀請與取消（伺服器不代寄時），恰好一次；來賓提議新時間（`COUNTER`），主辦人在邀請卡片接受或拒絕提議；來賓在取消的邀請卡片「從行事曆移除」。

## 規格

第 18.14 節（全部）、18.2（角色）、18.8 第 5 點（來賓刪除與單次刪除）、18.17（`calendar_invitation`、D58）；10.7（R1 的邀請卡片與回覆的寄送方式）、17.9（卡片的行事曆部分）；ADR-0025 第 11 ～ 13 點。

## 基準中已有的實際介面

- **邀請的接點**（P14-05，已合併）：`ICalendarInvitationPlanner`（在確認寫入的交易中被呼叫，回傳要記錄的邀請列）與預設不記錄的實作；資料表 `calendar_invitation`（移轉 `0025`）。啟動訊息會附上 P14-05 回報的介面摘要。
- **編輯**：Core `ICalendarEditing`（接受提議以一般的 `UpdateAsync`；來賓的移除以 `DeleteAsync`）；引擎 `src/MailDesk.Infrastructure/Calendar/Editing/`。
- **R1 的回覆寄送**：`src/MailDesk.Infrastructure/Invites/StorageMessageInvites.cs` 的 `ReplyAsync`（行事曆檔寫入內容區、建立帶行事曆部分的草稿、`ISendFreezer.FreezeAsync` 交給提交狀態機）與 `InviteReplyCalendar`（iTIP `REPLY` 的組成）——邀請與取消的寄送沿用同樣的組裝方式與寄件身分的選擇。
- **邀請卡片**：`src/MailDesk.Presentation/Reading/`（`ReadingInvite.cs`、`ReadingInviteCardBuilder.cs`、`ReadingViewModel.Invites.cs`、`InviteStrings`）、Core `src/MailDesk.Core/Invites/`（`InviteMethod` 目前把 `COUNTER` 歸為其他）、Infrastructure `Invites/CalendarInviteParser.cs`、`Invites/Calendar/InviteCalendarPlanner.cs`。
- **編輯器的「提議新時間」入口**（P14-02）：`src/MailDesk.Presentation/Calendar/Editing/` 發出的要求；啟動訊息會寫明。
- **移除被取消的事件**：Core `ICalendarCancellations.RemoveCancelledAsync(resource, occurrence?)`（`src/MailDesk.Core/Calendar/CalendarCancellationContracts.cs`，由 P14-05 的續做實作並登錄）；卡片的「從行事曆移除」使用它。
- **沒有歸屬、交給你的兩件事**：詳情中來賓的「提議新時間」按鈕（規格 18.15 第 2 點，P14-04 沒有做）；桌面程式的 `AddCalendarEditorInterface(proposeNewTime)` 目前沒有傳入提議的入口（`src/MailDesk.Desktop/Shell/ShellServiceCollectionExtensions.cs` 的那一行由你修改）。

## 獨佔的範圍

- `src/MailDesk.Infrastructure/Calendar/Invitations/`（新：規劃者的實作、寄送服務、iTIP 的組成）、`src/MailDesk.Infrastructure/Invites/`（`COUNTER` 的解析與提議的寄送）、`src/MailDesk.Core/Invites/`（`InviteMethod` 加入 `Counter`、`DeclineCounter` 與提議的契約；只加不改既有的語意）、`src/MailDesk.Core/Calendar/` 中新的檔案（提議的服務契約）。
- `src/MailDesk.Presentation/Reading/` 的邀請卡片（提議的顯示、接受與拒絕；取消的「從行事曆移除」；來賓的「提議新時間」）、`src/MailDesk.Presentation/Calendar/Editing/` 中提議新時間的對話框（與 P14-02 的入口接上）。
- 登錄的擴充方法（新的檔案）；`tests/MailDesk.Architecture.Tests/SideEffectRules.cs`（寄送與提議的服務）。
- 測試：`tests/MailDesk.Infrastructure.Tests/Calendar/Invitations/`、`tests/MailDesk.Infrastructure.Tests/Invites/`、`tests/MailDesk.Presentation.Tests/Reading/`、`tests/MailDesk.Integration.Tests/`（行事曆與寄送：Radicale 加上行程內的 SMTP 伺服器）。
- 不改意圖、送出與衝突（P14-05）——規劃者只決定要寄什麼。

## 要做的事

1. **規劃者**（18.14 第 1、2 點）：依能力描述的「伺服器代寄邀請」、我是主辦人、有其他與會者，從寫入之前與之後的原文與 `ChangedFields` 決定 `REQUEST`（整個資源或只含例外）、`CANCEL`（被移除的來賓、刪除、刪除某一次）與收件者；只改提醒或顯示為時不寄；分割時對兩個系列各寄一份。
2. **iTIP 的內容**（第 3 點）：以寫入的原文為基礎加上 `METHOD`、去掉 `VALARM`；主旨與純文字摘要（在地化，以帳號的介面語言）；`text/calendar; method=…` 的部分。
3. **寄送服務**（第 4、5 點，D58）：處理待寄的記錄（啟動時、每次記錄之後）：在一個交易中建立草稿並記下草稿 → 凍結 → 標示完成；有草稿而未凍結的凍結它；已凍結的不再建立；失敗（例如寄件身分已不存在）列入需要處理（新的需要處理來源或併入行事曆寫入的來源）。還原後的暫停期間不寄。
4. **提議新時間**（第 6 點）：來賓寄 `COUNTER` 給主辦人（只有我的 `ATTENDEE`、`PARTSTAT=TENTATIVE`、新的時間、說明）；本機的副本不變。
5. **收到提議**（第 7 點）：解析 `COUNTER`；卡片顯示「某某提議改成⋯⋯」與說明；我是主辦人而且我的行事曆中有那個事件時提供「接受提議」（以 `ICalendarEditing.UpdateAsync` 改時間，範圍依 `RECURRENCE-ID`）與「拒絕提議」（寄 `DECLINECOUNTER`）。
6. **收到取消**（第 8 點）：有我的副本時「從行事曆移除」（整個事件刪除我的副本，某一次以單次刪除、不改序號）。

## 驗收條件

- 規劃者的表格化測試：伺服器代寄時不記錄；每種修改對應的方法與收件者；只改提醒不寄；分割；不是主辦人時不寄。
- **恰好一次**：寫入確認後、凍結前當機，重新啟動後寄出一次；凍結後當機不再寄；從未送出寫入的意圖是早已套用時不寄，**已送出寫入、之後是早已套用（寫入與確認之間當機或讀不回來）時照常寄出**（規格 18.14 第 4 點：送出寫入之前記為「等待寫入」，確認時改為待寄；這個機制由 P14-05 的續做實作，你的寄送服務只處理待寄的記錄）。
- 對 Radicale 加上行程內的 SMTP 伺服器（Integration）：建立有來賓的事件之後 SMTP 收到一封 `REQUEST`；移除一位來賓收到 `CANCEL`；刪除收到 `CANCEL`；伺服器代寄的能力描述下沒有郵件。
- 提議：`COUNTER` 的組成與解析；接受提議後事件的時間改變並寄出更新；拒絕寄出 `DECLINECOUNTER`；取消的「從行事曆移除」。
- Presentation：卡片的提議、取消的移除、提議新時間的對話框；無障礙稽核涵蓋新的卡片內容。
- 架構測試（含副作用規則）、`check.ps1 -Check Build,Format`；Integration 只跑相關的命名空間。
