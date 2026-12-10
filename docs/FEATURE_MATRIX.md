# MailDesk 功能取捨矩陣

本文件列出每一項功能的處置、做法與所屬 Phase，是範圍的唯一依據。Legacy 的功能不論保留或刪除都要出現在這裡；範圍變更必須更新本文件。每個 Phase 完成時，在「狀態」欄填入驗收證據的位置。

- 行為依據：`.planning/2026-12-01-maildesk-dotnet-rewrite/research/` 的 Legacy 分析報告。
- 範圍原則：[ADR-0001](adr/0001-rewrite-strategy-and-scope.md)。

## 處置代碼

| 代碼 | 意義 |
|------|------|
| 保留 | 行為與 Legacy 大致相同，以新架構實作 |
| 重設計 | 保留使用者價值，行為或實作方式有明確改變 |
| AI 取代 | 原本依賴 Mailspring 雲端，改由使用者自選的模型完成 |
| 新增 | Legacy 沒有的功能 |
| 擴充 | 已規劃，排在 R1 之後的擴充 Phase |
| 候選 | 尚未排入 Phase，日後依需求評估 |
| 刪除 | 不移植 |

## 1. 核心功能（R1 範圍）

| ID | 功能 | 處置 | MailDesk 的做法與必須達到的行為 | Phase | 狀態 |
|----|------|------|--------------------------------|-------|------|
| F01 | 多帳號與統一收件匣 | 保留 | 可依帳號或全部帳號瀏覽；郵件歸屬與寄件身分永遠可辨識 | 4、5 | 完成：[Phase 4 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-04-accounts-sync.md)、[Phase 5 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-05-workspace-reading.md) |
| F02 | Gmail、Microsoft、通用 IMAP／SMTP 帳號 | 重設計 | IMAP／SMTP 搭配 OAuth 或密碼；OAuth 用戶端由使用者提供；只對實際驗證過的服務宣告支援 | 4、5 | Gmail 與通用 IMAP／SMTP 完成（[Phase 5 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-05-workspace-reading.md)、[供應者相容性](PROVIDER_MATRIX.md)）；Microsoft 待環境驗證 |
| F03 | 資料夾、標籤、特殊資料夾 | 保留 | 區分 Gmail 標籤與一般資料夾；建立、更名、刪除；角色可手動對應且不被覆蓋 | 4、6 | 完成：[Phase 4 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-04-accounts-sync.md)（同步與角色偵測）、[Phase 6 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-06-mail-operations.md)（管理與指定用途）；Gmail 標籤的建立、更名、刪除只以重播驗證 |
| F04 | 討論串與逐封閱讀 | 保留 | 以提供者討論串識別或參照鏈歸併，不以主旨合併；展開與摺疊、引文摺疊、逐封操作 | 4、5 | 歸併與閱讀完成（[Phase 4 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-04-accounts-sync.md)、[Phase 5 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-05-workspace-reading.md)）；逐封操作完成（[Phase 6 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-06-mail-operations.md)） |
| F05 | 三種閱讀版面 | 重設計 | 閱讀窗格在右側、下方或關閉；窄視窗自動調整但不覆寫偏好；導覽可收合 | 2 | 完成：[Phase 2 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-02-design-system-shell.md) |
| F06 | 已讀、星號、封存 | 重設計 | 明確意圖而非切換；單封與多選；離線可操作並可追蹤 | 6 | 完成：[Phase 6 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-06-mail-operations.md) |
| F07 | 搬移、垃圾郵件、垃圾桶、永久刪除 | 重設計 | 行為分開；永久刪除獨立確認；絕不以清除整個資料夾的方式刪信 | 6 | 完成：[Phase 6 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-06-mail-operations.md)；真實 Gmail 只驗證標籤，封存與垃圾桶以重播與 Dovecot 驗證 |
| F08 | 新郵件、回覆、全部回覆、轉寄 | 保留 | 欄位推導、引文格式與 Legacy 規則一致；References 使用完整鏈；保留原信內嵌圖片 | 7 | 完成：[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md)（以 Dovecot、可編寫行為的 SMTP 伺服器與 Gmail 重播驗證）；真實 Gmail 寄給帳號自己已驗證（[Phase 10 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-10-ai.md)） |
| F09 | 寄件別名與簽名 | 保留 | 每帳號多個寄件身分；每身分預設簽名；不自動改用其他帳號寄送 | 7 | 完成：[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md) |
| F10 | HTML 與純文字編輯 | 重設計 | 新編輯器；以文件模型為真實來源；格式轉換有提示 | 7 | 完成：[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md)；真實的注音、倉頡輸入與 Excel 貼上待環境驗證（只有模擬的組字與剪貼簿樣本） |
| F11 | 草稿自動儲存與同步 | 重設計 | 本機即時復原；同步到伺服器草稿資料夾；衝突保留副本 | 7 | 完成：[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md)（同步以 Dovecot 與 Gmail 重播驗證；真實 Gmail 的草稿同步在 [Phase 10 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-10-ai.md) 驗證） |
| F12 | 附件、內嵌圖片、拖放與貼上 | 保留 | Unicode 檔名、多檔、內嵌圖片；原始位元組不被改動；按需下載 | 5、7 | 完成：[Phase 5 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-05-workspace-reading.md)（閱讀端）、[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md)（撰寫端） |
| F13 | 郵件範本 | 保留 | 主旨與內容、變數填值；與 AI 提示詞範本分開 | 7 | 完成：[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md) |
| F14 | 撤銷寄送 | 重設計 | 送出前倒數，由本機排程執行；提交開始後不宣稱可召回 | 7 | 完成：[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md)；倒數秒數在設定中心「撰寫與寄送」（[Phase 11 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md)） |
| F15 | 延後寄送 | 重設計 | 本機持久化排程；錯過時間時等待使用者處理 | 7 | 完成：[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md) |
| F16 | 稍後處理與未回覆提醒 | 重設計 | 本機狀態，不依賴雲端也不寄信給自己；新回覆可提前喚回 | 9 | 完成（Phase 9） |
| F17 | 來信規則 | 重設計 | 存在資料庫；只套用於新到郵件；模擬執行；失敗時停用並說明 | 9 | 完成（Phase 9；端對端以預設動作驗證） |
| F18 | 搜尋、篩選、儲存搜尋 | 重設計 | 在工作區內搜尋；中文可查；顯示涵蓋範圍；離開時回到原位置 | 8 | 完成：[Phase 8 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-08-search-opencc.md)（J03 的鍵盤路徑待使用者在場時跑） |
| F19 | 附件預覽與列印 | 保留 | 與閱讀使用同一安全政策；不啟用巨集 | 11 | 完成：[Phase 11 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md)；系統列印對話框待使用者在場 |
| F20 | 原始郵件、EML 匯入與匯出 | 重設計 | 完整原始內容才可匯出原件；匯入到本機封存，不自動上傳 | 11 | 完成：[Phase 11 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md) |
| F21 | 主題、字級、密度 | 重設計 | 跟隨系統、淺色、深色、高對比；標準與緊密；以原色顯示郵件 | 2、11 | 主題、字級、密度（[Phase 2 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-02-design-system-shell.md)）與以原色顯示（[Phase 5 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-05-workspace-reading.md)）完成；外觀的設定集中到設定中心的外觀頁，標題列的快速設定保留主題、密度、字級與閱讀窗格（[Phase 11 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md)）；高對比以系統色彩即時套用、焦點框在三種主題可見、日期與數字依介面文化（[Phase 12 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-12-r1-release.md)） |
| F22 | 快捷鍵與鍵盤導覽 | 重設計 | 單一命令系統；Gmail 與 Outlook 風格範本；可重新綁定；焦點不被背景工作搶走 | 2、11 | 單一命令系統與鍵盤導覽完成（[Phase 2 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-02-design-system-shell.md)）；風格範本與重新綁定在設定中心的快捷鍵頁（依作用域、搜尋、錄製、衝突檢查、恢復預設，[Phase 11 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md)）；主要畫面的自動化稽核零違規、短暫通知可以 F6 到達、J01 ～ J08 的純鍵盤端對端測試（[Phase 12 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-12-r1-release.md)；明確執行的鍵盤測試待使用者在場） |
| F23 | 獨立閱讀與撰寫視窗 | 保留 | 視窗狀態可恢復；多視窗仍只有一個同步與寄送協調者 | 5、7、11 | 獨立閱讀視窗（[Phase 5 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-05-workspace-reading.md)）與獨立撰寫視窗（[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md)）完成；視窗狀態恢復與單一協調者完成（[Phase 11 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md)），混合 DPI 的兩台螢幕待環境驗證 |
| F24 | Windows 整合 | 保留 | 系統匣、通知、`mailto:`、開機啟動、未讀徽章、檔案拖放 | 11 | 系統匣、通知、`mailto:`、開機啟動、未讀徽章完成：[Phase 11 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md)；真正的系統通知、系統匣外觀、預設郵件程式的實機註冊待使用者在場；檔案拖放：撰寫視窗的附件拖放完成（F12），把檔案拖到主視窗開新郵件不是 Legacy 在 Windows 上的行為，不做 |
| F25 | 收件者自動完成與本機聯絡人 | 保留 | 依往來頻率排名；本機編輯；基本 vCard 匯入匯出 | 7、9 | 收件者自動完成完成（[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md)）；本機聯絡人的編輯與 vCard 完成（Phase 9） |
| F26 | 簡體轉台灣繁體顯示（OpenCC） | 新增 | 全域、帳號、單封三層設定；原件不變；簡繁皆可搜尋 | 8 | 完成：[Phase 8 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-08-search-opencc.md) |
| F27 | 自選模型的 AI 助手 | 新增／AI 取代 | 多供應者與模型；摘要、翻譯、待辦擷取、回覆草稿、潤稿、自訂動作 | 10 | 完成：[Phase 10 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-10-ai.md)；OpenAI 相容以本機測試模型驗證，Claude（Anthropic）以本機假端點驗證、真實端點待環境驗證 |
| F28 | 同步與寄件診斷 | 新增 | 需要處理的項目集中呈現，可針對單項處理 | 6、7、11 | 郵件操作的部分（活動明細、需要處理、行內通知，[Phase 6 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-06-mail-operations.md)）與寄件的部分（待寄匣、寄送與寄件副本的需要處理，[Phase 7 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-07-compose-send.md)）完成；需要處理中心、健康檢查與診斷匯出完成（[Phase 11 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md)） |
| F29 | 備份、還原、快取管理 | 新增 | 保存不可重建的資料；還原後暫停遠端寫入與寄件 | 11 | 完成：[Phase 11 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md)；在真實設定檔上還原後的重新登入與恢復核對待使用者在場 |
| F30 | 一般操作的復原 | 保留 | 多層復原；反向意圖；不可逆與結果不明的操作不承諾可復原 | 6 | 完成：[Phase 6 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-06-mail-operations.md) |
| F31 | 命令面板與快捷鍵速查 | 新增 | 所有命令可搜尋並執行；顯示目前綁定 | 2 | 完成：[Phase 2 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-02-design-system-shell.md) |
| F32 | 帳號新增精靈 | 重設計 | 依供應者顯示實際需要的資訊；登入、收信、寄信分別驗證；不寄測試信 | 5 | 完成：[Phase 5 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-05-workspace-reading.md) |
| F33 | 遠端內容阻擋與追蹤像素移除 | 重設計 | 預設阻擋；可對單封或寄件者放行；對所有寄件者移除追蹤像素 | 5 | 完成：[Phase 5 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-05-workspace-reading.md) |
| F34 | 會議邀請卡片與回覆 | 保留（最小集合） | 解析邀請、顯示卡片、回覆主辦人、記住答案、提示較新版本 | 9 | 完成（Phase 9；回覆以行程內 SMTP 驗證） |
| F35 | 退訂 | 保留 | 一鍵退訂優先，其次郵件，其次網頁 | 9 | 完成（Phase 9） |
| F36 | 可疑郵件提示 | 重設計 | 回覆地址網域不符、連結文字與網址不符 | 9 | 提前於 Phase 5 完成（規格 5.11 第 4 點）：[Phase 5 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-05-workspace-reading.md) |
| F37 | 信內尋找 | 保留 | 在目前討論串內尋找文字 | 8 | 完成：[Phase 8 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-08-search-opencc.md) |
| F38 | 「詢問信箱」助手 | 新增 | 本機代理迴圈與唯讀工具；寫入只以提案呈現並需確認 | 10 | 完成：[Phase 10 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-10-ai.md) |
| F39 | 自然語言搜尋 | 新增 | 把描述轉成查詢條件，執行前可檢視與修改 | 10 | 完成：[Phase 10 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-10-ai.md) |
| F40 | 智慧整理（選用） | 新增 | 預設關閉；逐帳號啟用並設定預算；不自動搬動郵件 | 10 | 完成：[Phase 10 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-10-ai.md) |
| F41 | MCP 伺服器 | 重設計 | 預設關閉；本機連線與權杖；寫入只產生待確認的提案 | 10 | 完成：[Phase 10 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-10-ai.md)（官方 SDK 的用戶端經 HTTP 與標準輸入輸出模式實測） |
| F42 | 設定中心 | 重設計 | 所有設定集中並分類，取代分散的設定視窗 | 11 | 完成：[Phase 11 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-11-windows-settings.md) |
| F43 | 安裝與更新 | 重設計 | 每使用者安裝；升級前備份；更新機制於 Phase 12 定案 | 12 | 完成：[Phase 12 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-12-r1-release.md)（Velopack 每使用者安裝、自足式發行、啟動前置檢查、移轉前備份、解除安裝清除、不帶識別的更新檢查；可攜版的升級與移轉、降級的拒絕、原生相依與最小環境啟動已驗證；安裝程式的安裝、升級、解除安裝與乾淨環境待使用者在場或乾淨環境；未簽章） |

## 2. 擴充與候選

| ID | 功能 | 處置 | 說明 | Phase | 狀態 |
|----|------|------|------|-------|------|
| X01 | 聯絡人同步與完整管理 | 擴充 | CardDAV、Google、Microsoft 的通訊錄同步；編輯、群組、保留式 vCard 寫回 | 13 | 完成：[Phase 13 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-13-contacts-calendar.md)（對 Radicale 的雙向同步、Google 與 Microsoft 以假服務驗證；真實帳號待使用者在場） |
| X02 | 行事曆檢視與同步 | 擴充 | 資料模型、重複事件展開、CalDAV 與 Google 同步、日／週／月／議程檢視、邀請卡片的衝突提示與加入行事曆 | 13 | 完成：[Phase 13 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-13-contacts-calendar.md)（對 Radicale 的同步與兩種寫入、重複事件與時區的回歸測試集；Microsoft 行事曆不支援；檢視切換的停頓在 Phase 14 改善後達標；真實帳號待使用者在場） |
| X03 | 行事曆編輯 | 擴充 | 事件編輯器、重複事件編輯、拖曳、提醒通知、邀請寄送與提議新時間 | 14 | 完成：[Phase 14 交接](../.planning/2026-12-01-maildesk-dotnet-rewrite/handoffs/phase-14-calendar-editing.md)（對 Radicale 的建立、三種範圍的修改與刪除、分割、復原與重做、衝突；邀請以 Radicale 與行程內的 SMTP 驗證；真正的系統通知、需要前景的拖曳與鍵盤、真實帳號的邀請收送待使用者在場） |
| C01 | Microsoft Graph 郵件配接器 | 候選 | 只有在要使用的 Microsoft 帳號不允許 IMAP／SMTP 時才納入 | — | 候選 |
| C02 | 代理撰寫的自訂檢視 | 候選 | Legacy 2.0 的實驗性功能，安全面積大，待 R1 之後評估 | — | 候選 |
| C03 | 內建模型下載與推論 | 候選 | 本版以連接既有的本機或遠端端點為範圍 | — | 候選 |
| C04 | 稍後處理同步到伺服器資料夾 | 候選 | 讓其他裝置也看不到被延後的郵件；需處理應用程式未執行時的喚回 | — | 候選 |
| C05 | 關閉討論串檢視（逐封清單） | 候選 | 需要另一套清單讀取模型與動作目標規則 | — | 候選 |
| C06 | 郵件內容應用層加密、S/MIME、OpenPGP | 候選 | 需連同資料庫、內容檔案、索引、備份與金鑰復原一起設計 | — | 候選 |
| C07 | ARM64 與 Windows 10 驗收 | 候選 | 目前只驗收 Windows 11 x64 | — | 候選 |
| C08 | 以 DNS 與 Autoconfig 偵測伺服器 | 候選 | 自訂網域的 MX、SRV 記錄與網域自己的 Autoconfig；.NET 沒有 MX 與 SRV 的查詢 API，Autoconfig 需要對外請求。R1 只查本機的供應者描述表 | — | 候選 |
| C09 | Windows 帳戶管理員的單一登入與 Microsoft 共用信箱 | 候選 | WAM 只適用 Microsoft 帳號並需要 MSAL；共用信箱需要另一套使用者名稱與權杖的對應 | — | 候選 |
| C10 | Microsoft 行事曆 | 候選 | Graph 的行事曆與邀請的回覆；Phase 13 只同步 CalDAV（Microsoft 帳號顯示不支援），要有可用的 Microsoft 帳號才評估 | — | 候選 |

## 3. Legacy 內建套件逐項處置

| Legacy 套件 | 處置 | 對應 | 說明 |
|-------------|------|------|------|
| `account-sidebar` | 重設計 | F01、F03 | 可收合的導覽；拖放目標；行內建立與更名 |
| `activity` | 刪除 | — | 開信與連結追蹤的儀表板 |
| `attachments` | 保留 | F12 | 附件呈現與操作 |
| `category-mapper` | 保留 | F03 | 資料夾角色對應 |
| `category-picker` | 保留 | F06、F07 | 搬移與標籤選擇器：搜尋即建立、三態勾選 |
| `composer` | 重設計 | F08、F10 | 新編輯器與撰寫介面 |
| `composer-grammar-check` | AI 取代 | F27 | 手動潤稿與文法修正，不在每次打字時外傳草稿 |
| `composer-signature` | 保留 | F09 | 簽名照片不再上傳到雲端，改為內嵌圖片 |
| `composer-templates` | 保留 | F13 | |
| `contacts` | 保留／擴充 | F25、X01 | 本機聯絡人在 R1；通訊錄同步在擴充 |
| `custom-fonts` | 重設計 | F21 | 以外觀設定的字型與字級選項取代 |
| `custom-sounds` | 重設計 | F24 | 通知與寄送音效的開關 |
| `draft-list` | 保留 | F11 | 跨帳號草稿檢視，修正計數 |
| `events` | 保留（最小集合） | F34、X02 | 邀請卡片與回覆在 R1；衝突提示與寫入行事曆在擴充 |
| `github-contact-card` | 刪除 | — | 小眾且依賴第三方服務 |
| `link-tracking` | 刪除 | — | 追蹤功能 |
| `list-unsubscribe` | 保留 | F35 | |
| `main-calendar` | 擴充 | X02、X03 | |
| `mcp-server` | 重設計 | F41 | |
| `message-autoload-images` | 重設計 | F33 | 改為請求層阻擋，預設不自動載入 |
| `message-list` | 重設計 | F04 | 新閱讀器 |
| `message-view-on-github` | 刪除 | — | |
| `mode-switch` | 保留 | F05 | 版面切換 |
| `notifications` | 重設計 | F28 | 可堆疊的行內通知，不再只顯示一張 |
| `onboarding` | 重設計 | F32 | |
| `open-tracking` | 刪除 | — | 追蹤功能 |
| `participant-profile` | 部分保留 | F25 | 保留本機的相關討論串；刪除雲端資料補全 |
| `personal-level-indicators` | 刪除 | — | 資訊價值低 |
| `phishing-detection` | 重設計 | F36 | |
| `preferences` | 重設計 | F42 | |
| `print` | 保留 | F19 | |
| `remove-tracking-pixels` | 重設計 | F33 | 對所有寄件者生效 |
| `screenshot-mode` | 刪除 | — | 開發用途 |
| `send-and-archive` | 保留 | F14 | |
| `send-later` | 重設計 | F15 | 本機排程 |
| `send-reminders` | 重設計 | F16 | 本機提醒 |
| `system-tray` | 保留 | F24 | |
| `theme-picker`、`ui-*` 主題 | 重設計 | F21 | 以設計 tokens 的主題取代 LESS 主題；不相容舊主題 |
| `thread-list` | 重設計 | F01、F06 | 簡化的選取模型；滑過快速動作可自訂 |
| `thread-search` | 重設計 | F18 | |
| `thread-sharing` | 刪除 | — | 雲端分享 |
| `thread-snooze` | 重設計 | F16 | 本機狀態 |
| `translation` | AI 取代 | F27 | |
| `undo-redo` | 保留 | F30 | |
| `unread-notifications` | 保留 | F24 | |
| `views` | 候選 | C02 | |

## 4. Legacy 核心能力的處置

| 能力 | 處置 | 說明 |
|------|------|------|
| C++ 同步引擎與行程間協定 | 刪除 | 以 .NET 同步引擎取代，見 [ADR-0006](adr/0006-mail-protocols-and-sync-engine.md) |
| 第三方外掛系統與擴充點 | 刪除 | 功能以編譯期模組實作 |
| Mailspring ID、付費配額、升級提示 | 刪除 | |
| 雲端 metadata 同步 | 刪除 | 延遲動作改由本機排程 |
| 錯誤回報與遙測 | 刪除 | 只保留本機診斷日誌 |
| 多語系介面與由右至左排版 | 重設計 | 提供台灣繁體中文與英文；資源可擴充 |
| 拼字檢查 | 保留 | 使用瀏覽器引擎內建的拼字檢查 |
| 快速預覽 | 保留（簡化） | 常見格式的安全預覽，見 F19 |
| 資料夾匯出為 EML 或 mbox | 保留 | 見 F20 |
| 快捷鍵範本 | 重設計 | 保留 Gmail 與 Outlook 風格；移除無實作的綁定 |
| 本機模型摘要 | AI 取代 | 以連接本機端點的方式提供，見 F27 與 C03 |
| 自動更新 | 重設計 | 見 F43 |
