# 專案開發完成後需要你處理的事項（草稿，Phase 14 與完整性稽核完成後定稿）

> 這份清單可以單獨閱讀，不需要翻其他交接。每一項寫明要做什麼、為什麼需要你、以及我的建議。
> 草稿狀態：Phase 12、13 留下的項目已整理；Phase 14 的項目與稽核的提議在完成後補上。

## 一、待你決定的問題

1. **安裝程式要在哪裡驗證？**（安裝會在電腦上建立開始功能表與解除安裝的項目）
   - 選項：（a）啟用 Windows 沙箱（系統功能，要重新開機；最乾淨、用完即丟）；（b）提供一台虛擬機；（c）你在場時直接在這台電腦安裝與解除安裝，測試結束時移除。
   - 建議：（a）。沒有回覆時以（c）進行。
2. **`1.0.0-rc.1` 何時改為 `1.0.0`、更新來源放在哪裡？**
   - 建議：安裝程式與前景測試（第二節第 1、2 項）通過後改為 `1.0.0`；更新來源等有 https 的位置（例如 GitHub Releases 或內部的 https 伺服器）再設定，在此之前發行物不檢查更新。
   - 預設：維持 `1.0.0-rc.1`、不設定更新來源。
3. **驗證資料夾（存放庫外，`%LOCALAPPDATA%\MailDesk.Verification\gmail\`）中含登入權杖與真實郵件的副本要不要刪除？**
   - `profile-before-p11-15-20261207-2227`、`profile-before-p11-15-step3`：兩份設定檔副本。
   - `p11-15\p11-15-backup.mdbackup`：未加密的備份檔。
   - `p11-15\restored-1`、`p11-15\restored-2`：真實 Gmail 驗證（第二節第 3 項）還要用。
   - 建議：刪除前三份；`restored-1`、`restored-2` 在真實 Gmail 驗證完成後再決定。預設：都不動。

## 二、需要你在場的驗證（依建議順序）

這些需要螢幕、前景、你本人的登入同意、系統設定，或真實帳號的寫入，我不能自己做。

1. **安裝程式**（地點依第一節第 1 題）
   - `pwsh scripts/publish.ps1`，然後 `pwsh scripts/Test-SetupInstall.ps1 -Confirm -ProfileDirectory <測試目錄>`。
   - 中途在設定中心開啟「預設郵件程式」與「開機啟動」，再驗證解除安裝會把它們移除、設定檔目錄保留。
   - 以本機目錄當更新來源，在安裝過的建置以含空白的 `--profile` 執行「下載並重新啟動」，確認回到同一個設定檔。
   - `publish.ps1` 發行的是目前的 HEAD；若要驗證 R1 候選本身，先切到 `109c79e6` 再發行。
2. **明確執行的前景測試**（`--explicit only`；執行期間不碰滑鼠鍵盤，輸入法切到英文）
   - `Accessibility/KeyboardJourneyTests`（J01 ～ J08 的 7 個）、`SearchJourneyTests` 的 J03 鍵盤、`ShellKeyboardTests`、`OperationKeyboardTests`、`OperationMouseTests`、`DraftCardJourneyTests`、`FolderManagementJourneyTests` 的 2 個、`ComposeJourneyTests` 的 C03、`SettingsCenterJourneyTests` 的 Ctrl+,、系統列印對話框（`PrintHostTests`）。
   - `ContactsJourneyTests.F6_moves_through_the_address_books_the_list_and_the_detail`。
   - `Calendar/CalendarJourneyTests.The_calendar_is_used_by_keyboard_alone`。
   - （Phase 14 的前景測試，定稿時補上）
3. **真實 Gmail**（寫入與額外的授權範圍需要你同意）
   - 開始前：以目前的建置開啟 `%LOCALAPPDATA%\MailDesk.Verification\gmail\profile` 會把它移轉到新版，之後 R1 的建置會拒絕開啟它；要保留 R1 的狀態，先複製一份再開啟。
   - 郵件：寄一封給帳號自己；新郵件通知與通知上的「標為已讀」「封存」經操作日誌同步到伺服器並可以復原（`NotificationSystemTests` 一併）。
   - 還原：重新登入驗證資料夾中的還原設定檔 `p11-15\restored-1`，確認暫停期間伺服器沒有變化、待寄不寄出，再於還原核對中恢復。
   - 本機封存：把封存的郵件上傳到新建的測試標籤。
   - 通訊錄：帳號設定開啟「通訊錄」，同意畫面列出郵件與通訊錄；故意以另一個帳號登入一次，應該被拒絕。修改一位測試聯絡人的電話與職稱並「立即同步」，在 contacts.google.com 確認其他欄位沒被動到；在網頁與 MailDesk 各改同一位聯絡人的不同欄位，兩邊的修改都要保留；刪除測試聯絡人；建立、改名、刪除群組。
   - 行事曆：開啟「行事曆」，探索成功、主要行事曆是自己的；收一封測試邀請，卡片顯示衝突與「同時加入行事曆」，回覆後在 Google 日曆確認事件與回覆狀態，回覆郵件照常寄出；「在行事曆中檢視」跳到那一次發生。
   - 重新登入郵件之後，確認通訊錄與行事曆要再同意一次，郵件收發正常。
   - （Phase 14 的行事曆編輯步驟，定稿時補上）
4. **Windows 整合的實機走查**
   - 系統匣選單與徽章外觀、關閉主視窗縮到系統匣、第二次啟動帶回主視窗。
   - `mailto:` 與預設郵件程式（`DefaultMailProgramSystemTests`：實機註冊、開啟系統的預設應用程式設定、再移除）。
   - 開機啟動的勾選與取消。
5. **畫面**
   - U03 在 100%、125%、150%、200% 縮放下的版面。
   - 英文設定檔在「稍後處理」的自訂日期顯示 M/d/yyyy（中文 yyyy/M/d）。
   - 真實的注音、倉頡輸入與從 Excel 貼上（U02）。
   - 邀請卡片的行事曆部分（衝突清單、核取方塊、行事曆的選單）在淺色、深色、高對比主題下的外觀；帳號設定的「通訊錄」與「行事曆」區段。
   - 在沒有鎖定的電腦上重跑 `CalendarJourneyTests` 取得端對端截圖（鎖定時拍到空白）。
   - （Phase 14 的畫面，定稿時補上）
6. **對外的 DNS 查詢**：`WindowsDnsServiceLookup` 對真實的 SRV 與 TXT 紀錄（例如以其他 IMAP 網域開啟通訊錄同步）。
7. **乾淨環境**（環境由你決定）：在沒有開發工具的 Windows 安裝、首次啟動、新增帳號、收寄信與升級。
8. **行事曆提醒的系統通知**（會顯示真正的 Windows 通知，需要你在場）：
   - 建立一個幾分鐘後開始、有提醒的事件，等它的通知出現：通知中心的名稱是 MailDesk；選擇欄位選「10 分鐘後」再按「稍後提醒」，10 分鐘後再出現；按通知會顯示主視窗、切到行事曆並選取那一次發生。
   - 開啟勿擾時不彈出；結束 MailDesk 時行事曆提醒的通知被清除，新郵件的通知不受影響。
   - 改變 Windows 的時區、讓電腦睡眠再恢復，提醒依新的時間重新計算。

## 三、等環境才能驗證

- 混合 DPI 的兩台螢幕（這台電腦只有一台）。
- Microsoft 帳號：郵件與通訊錄（租用戶阻擋，或另外提供個人帳號）。
- Claude（Anthropic）的真實端點。
- iCloud、Fastmail、Yahoo 的 CardDAV 與 CalDAV（沒有測試帳號）。

## 四、需要你授權的新工作（稽核後補上）

（完整性稽核完成後填入：需要新 Phase 或把候選功能納入計畫的提議，每項附範圍、理由與建議。）
