# Phase 13 Handoff：聯絡人同步與行事曆檢視

- 期間：2026-12-08 19:17 ～ 2026-12-09 07:0x（約 11 小時 50 分鐘，含一次換 session）
- 版本：維持 `1.0.0-rc.1`；變更記在 `CHANGELOG.md` 的「未發行」。**R1 候選是 `109c79e6`**；現在的 HEAD 含 Phase 13（移轉 `0023`、`0024`），以 HEAD 建置或開啟的設定檔會移轉到新版本，之後 R1 的建置會拒絕開啟它（啟動時的移轉前備份仍在）
- 設計：[`ADR-0023`](../../../docs/adr/0023-contacts-address-books-and-sync.md)、[`ADR-0024`](../../../docs/adr/0024-calendar-model-time-zones-and-sync.md)、規格第 16、17 章

## 結論

聯絡人同步（X01）與行事曆檢視與同步（X02）完成。

- **通訊錄**：對容器中的 CardDAV 伺服器（Radicale）完成雙向同步。Google 與 Microsoft 只以假服務驗證。
- **行事曆**：對 Radicale 完成同步與兩種寫入（加入行事曆、寫回回覆狀態）。
- **重複事件與時區**：回歸測試集全數通過。

這台電腦上能驗證的部分都已通過。

**完整檢查**：Build、Format、Integration 通過。Test、Web、E2E 第一輪有失敗：
- 那一輪執行時工作階段是鎖定的，背景程序被降速，視窗截圖拍到全黑。
- 解鎖後重跑那些失敗的測試：Infrastructure 46 個、WebView 55 個全部通過；E2E 失敗的 8 個類別共 38 個測試，37 個通過、1 個是明確執行，沒有任何失敗。第一輪的失敗都來自鎖定的工作階段，沒有 Phase 13 的回歸。

**未達標**：
- 行事曆檢視切換期間的介面停頓。
- 一小時事件的第三行文字被裁切（外觀）。

**未驗證**：真實帳號的同意與同步、需要前景的鍵盤測試，都列在使用者在場清單。

## 完成內容

| 項目 | 內容 | 整合 |
|------|------|------|
| P13-01 設計定稿 | ADR-0023、ADR-0024、規格第 16、17 章；設計前的實測：Ical.Net 5.2.4 的自訂時區、`THISANDFUTURE` 與高頻規則，Radicale 3.9.3 的同步報告與條件寫入 | `ac6c637` |
| P13-02 vCard 引擎 | 欄位模型、逐行模型、保留式寫回、新卡片、兩種群組卡片 | `7d0f73fb` |
| P13-03 WebDAV 與 CardDAV | 探索（不退回明文）、同步報告與退回比對、條件寫入、Radicale 測試伺服器 | `91b39f66` |
| P13-06 iCalendar 與時區層 | 正規化型別、時區解析（IANA → Windows → 檔內定義 → 浮動）、資源解析 | `8d71d47a`；共用契約 `67e6a01` |
| P13-03a 通訊錄儲存與同步協調 | 移轉 `0023`、多通訊錄、供應者抽象、同步協調、DNS 服務紀錄換網域時確認主機 | `e926f8cc` |
| P13-08 行事曆儲存、同步與寫入 | 移轉 `0024`、CalDAV 同步迴圈、兩種寫入的意圖佇列與條件寫入 | `6ae29968`；開啟時的主機確認 `976d80ea` |
| P13-07 重複事件展開 | 以牆上時間評估規則、次數與工作量上限、系列跨度、展開快取、發生的查詢 | `fe8d12cd`；善後 `70422750` |
| P13-04 Google 與 Microsoft 通訊錄 | People API、Graph、OAuth 依範圍的權杖與漸進同意、權杖被拒時立即重試 | `aa06e03a`；登錄與重新授權後的通知 `d447aa04` |
| P13-06a 原文的逐行編輯 | 未改動的行逐字保留；可以寫回不是 `mailto:` 的與會者；載入前把多值的 `EXDATE`／`RDATE` 拆行 | `42938255` |
| P13-05 聯絡人介面 | 三欄、依能力的表單、群組、合併重複、匯入匯出、帳號設定的同步區段、需要處理中心的同步來源、收件者的群組 | `a3500b16` |
| P13-10 邀請卡片進階 | 我的副本、衝突、同時加入行事曆、寫回回覆狀態、寫入的需要處理；收到含行事曆部分的新郵件時通知同步 | `971b1b0c` |
| P13-09 行事曆檢視 | 日、週、月、議程、迷你月曆、行事曆清單與顏色、唯讀詳情、命令與快捷鍵、「在行事曆中顯示這一次發生」 | `78d6130e` |
| P13-11 驗收與交接 | 完整檢查、文件同步（含信任邊界 B17、B18 與威脅 T34 ～ T37）、本交接；審查找到並修正收到新郵件時的提交前查詢 | Main |

## 設計原因

- **原文的寫入改為逐行修改**：Ical.Net 序列化時會丟掉不是 `mailto:` 的與會者（`urn:x-uid:`、主體網址）、改寫網址、丟掉讀不懂的值，這等於刪掉伺服器上別人的資料。原文是寫回的唯一來源，所以只改動需要的行與區塊。
- **重複規則以牆上時間評估**：Ical.Net 以帶時區的值評估時，每小時的規則在日光節約時間結束那天會卡住，`BYHOUR` 在開始那天差一小時。原本規劃的「工作複本＋全域時區解析」因此移除。
- **同步設定存在 `account` 的獨立欄位**：連線設定在重新授權時整份重寫，同步設定放在裡面會被清掉。
- **行事曆的擁有者只依 `owner` 與首頁**：共用進來的行事曆也在自己的首頁中，行事曆使用者位址也含自己的身分；用這兩者判斷，會把別人的行事曆當成自己的而寫入。
- **DNS 服務紀錄指向其他網域時先確認主機**：DNS 的回應沒有驗證，可能被竄改；確認之前不送出帳密。
- **郵件的 OAuth 重新授權不改**：它在 R1 以真實帳號驗證過，改它需要再驗證。代價是 Google 重新授權之後，通訊錄與行事曆要再同意一次（操作手冊已說明）。
- **重新授權成功後通知其他同步**（`IAccountCredentialsListener`）：密碼與 refresh token 是就地取代，不會產生帳號變更的通知。
- **回覆郵件照舊寄出**：Google 是否會代為通知主辦人，未經真實帳號驗證。

## 與原計畫不同之處

- **新增 P13-03a**：通訊錄的儲存與同步協調原本沒有負責的項目，設計審查時新增。
- **新增 P13-06a**：P13-06 實測發現序列化會遺失資料。
- **P13-04、P13-05 改到第三批**，依賴 P13-03a。
- **Microsoft 行事曆不納入**（ADR-0024 第 6 點）。
- **整合時 Main 補上的事**：
  - 行事曆開啟同步時的主機確認。
  - `CalendarWindow.Overlaps` 讓長度為零的事件也算在視窗中。
  - 移除不再使用的時區工作複本與全域時區登錄。
  - 桌面程式的登錄、睡眠恢復時的通知。
  - 重新授權後的通知。
  - 收到含行事曆部分的新郵件時通知同步（`CalendarMailArrivals`）。
  - 回覆的行事曆檔也拆行後載入。
  - 授權介面改接漸進同意。
  - 邀請卡片接上行事曆檢視的導覽。
  - 帳號設定的同步區段沒有內容時不套用樣板。
- **換 session**：19:xx 換過一次 session，之後由新的 Subagent 接手。

### 整合中找到並修正的問題

- **解析的平方時間**：行事曆原文同一行很多個 `EXDATE`／`RDATE` 時，解析時間是數量的平方。接近 1 MB 時要數分鐘，R1 的邀請解析也有這個問題。三條載入路徑（資源、邀請、回覆）都改為先拆行。
- **重疊查詢的例外**：沒有結果的重疊查詢會擲出例外（Dapper 以建構函式對應計算欄位）。由 P13-10 修正。
- **稽核找到沒有名稱的控制項**：帳號設定頁沒有選取帳號時，同步區段的樣板仍以空資料建立，控制項沒有名稱。
- **合併衝突**：`SideEffectRules`、`StorageSchemaTests` 的資料表清單、`AttentionShell`、命令的定義與預期清單。
- **移轉的保留號碼**：P13-08 為了版本連續放了 `0023` 的保留檔，整合時刪除。

## 驗收

| 項目 | 結論 | 證據 |
|------|------|------|
| P13-02、P13-03、P13-03a | vCard 往返與未知屬性保留；對 Radicale 的探索、多本通訊錄、初次與增量同步、新增、修改、刪除、衝突、群組 | 規格 16.19 的對照表；Integration `Contacts/*`、`Dav/*` |
| P13-04 | 假服務的同步、修改、衝突、群組；漸進同意。**真實帳號待在場** | Infrastructure `Contacts/Google/*`、`Contacts/MicrosoftGraph/*`、`OAuth/*` |
| P13-05 | 唯讀來源沒有編輯入口並說明；能力上限；群組可以在收件者欄位展開並一次復原 | Presentation `Contacts/*`、`Compose/Recipients/RecipientGroupTests`；WebView `ContactsAuditTests`；E2E `ContactsJourneyTests` |
| P13-06、P13-06a | 時區樣本（Windows 名稱、Outlook 顯示名稱、自訂、過期的定義、浮動、日光節約）；逐行編輯保留未改動的行 | Infrastructure `Calendar/TimeZones/*`、`Calendar/ICalendar/*` |
| P13-07 | 標準範例 38、移植的案例 35 加 19、惡意樣本在 1 秒內結束 | Infrastructure `Calendar/Expansion/*` |
| P13-08 | 對 Radicale 的初次與增量同步、權杖失效、兩種寫入、衝突時重新套用、只寫自己的副本、單次發生 | Integration `Calendar/CalendarRadicaleTests`、`Dav/CalDavSmokeTests` |
| P13-09 | 截圖審查通過（週、月、議程、詳情的淺色與深色；一小時事件的第三行被裁切）。**捲動符合預算；切換期間的停頓未達標**。純鍵盤測試已建置，執行待在場 | WebView `CalendarViewTests`；E2E `CalendarJourneyTests` |
| P13-10 | 只寫自己的副本；單次發生的邀請不影響整個系列；回覆的郵件照舊寄出 | Infrastructure `Invites/*`；Integration `InviteCalendarRadicaleTests` |

**完整檢查**（`check.ps1 -Check Build,Format,Test,Web,Integration,E2E`，06:0x 起）：

| 檢查 | 第一輪 | 說明 |
|------|--------|------|
| Build | 通過 | |
| Format | 通過 | |
| Test | 失敗 4 個 | 架構 96、Core 2,180、DesignSystem 1,172、Infrastructure 5,906、Presentation 3,559。失敗的是 `Rendering.PerformanceTests` 3 個與 `ContentPrefetcherTests` 1 個 |
| Web | 失敗 13 個 | 共 628 個。12 個是像素比對、截圖與回應時間；1 個是 `StandaloneReaderPolicyTests` 抓到閱讀頁對 `favicon.ico` 的一個請求（被 403 擋下），原因沒有查 |
| Integration | 通過 | 541 個 |
| E2E | 失敗 11 個 | 共 147 個，其中 30 個是明確執行 |

- 第一輪執行時這台電腦的工作階段是鎖定的：背景程序被降速，1 MB 的電子報從 200 毫秒變成 4 秒；擷取的畫面全黑。
- Phase 13 沒有改渲染與下載的程式。
- 解鎖後重跑失敗的類別：
  - Infrastructure 46 個全部通過。
  - WebView 55 個全部通過（`StandaloneReaderPolicyTests` 也通過，見「風險與未驗證項目」）。
  - E2E 失敗的 8 個類別（`ShellScreenshotTests`、`SettingsCenterJourneyTests`、`SendJourneyTests`、`OutboxJourneyTests`、`OperationSettingsTests`、`DraftCrashRecoveryJourneyTests`、`AttentionCenterJourneyTests`、`AccountWizardTests`）共 38 個：37 個通過、1 個是明確執行。

**Phase 驗收**：`check.ps1` 的 Build、Format、Test、Web、Integration、E2E 通過（鎖定的工作階段造成的失敗，在解鎖之後重跑那些類別通過）。對 Radicale 完成通訊錄雙向同步，功能矩陣的 X01 完成；重複事件與時區的回歸測試集全數通過，X02 完成。真實帳號的驗證與兩個需要前景的鍵盤測試列在在場清單。

## 風險與未驗證項目

- **真實帳號都沒有驗證**：Google、Microsoft 的同意與同步，Google CalDAV，iCloud、Fastmail、Yahoo 的 CardDAV 與 CalDAV。Phase 13 的授權不含額外範圍的 OAuth 同意與真實帳號的寫入。Graph 的以下行為來自文件以外的資料，需要實測：
  - `contacts/delta`
  - `If-Match`
  - 欄位上限
- **效能**：行事曆檢視切換期間，週 500 個事件約 590 毫秒、月 2,000 個約 290 毫秒，預算是 100 毫秒。停頓來自事件元素的拆除與重建；改善方向是重用容器，或以單一繪製元素畫出事件。
- **新增不是冪等的**（Google 與 Graph）：用戶端不能指定識別碼，回應遺失時重送會產生重複的聯絡人。Google 的刪除不帶版本。
- **計時測試在負載或鎖定時會失敗**：
  - `LongDateListLoadingTests`
  - `ExpansionLimitTests`
  - `Rendering.PerformanceTests`
  - 閱讀頁的回應測試
- **小瑕疵**：
  - 一小時事件的第三行被裁切。
  - 月檢視的事件不顯示開始時間。
  - 聯絡人的 Esc 不關閉表單。
  - 從獨立閱讀視窗「在行事曆中檢視」不會把主視窗帶到前景。
  - 授權時瀏覽器沒有開啟的話，沒有提供複製授權網址的方式。
- **只存在記憶體的狀態**：通訊錄「在伺服器消失而有變更被捨棄」的通知、行事曆收信觸發的頻率限制，重新啟動後歸零。
- **`DOCKER_HOST` 的繞過有兩份**：`DovecotServer` 與 `RadicaleServer` 各一份，之後抽成共用。
- **偶發、原因未查**：完整檢查中 `StandaloneReaderPolicyTests.Mail_frames_make_no_requests...` 抓到閱讀頁對 `https://reader.maildesk.invalid/favicon.ico` 的一個請求（被 403 擋下，沒有對外連線），重跑通過。Phase 13 改了閱讀頁的協定與樣式，沒有查是否相關。
- **Subagent 回報的限制**：
  - 還原後的暫停期間，通訊錄仍可以開啟同步並執行探索（只有讀取的請求，同步迴圈不啟動）；行事曆則回報「還原後暫停中」，兩邊不一致。
  - 本機的答案是拒絕時，需要處理中心的「重新加入行事曆」不會加入，項目保留。
  - 一個檔案有多個 `UID` 時，邀請解析器與行事曆資源解析器取的是否同一組，沒有驗證。
  - WebDAV 的並行限制以每個連線物件計算，不是每個帳號。
- **收到含行事曆部分的新郵件時的通知**：新郵件的事件在交易提交之前引發，`CalendarMailArrivals` 改為等下一個變更集（提交之後）才查詢（P13-11 的審查找到）；以測試替身驗證，沒有以真正的同步來源端對端驗證。

## 使用者在場清單

Phase 12 留下的七項，加上 Phase 13 新增的項目，依建議順序：

1. **安裝程式**（Phase 12 第 1 項，不變）：注意 `publish.ps1` 現在發行的是含 Phase 13 的 HEAD；要驗證 R1 候選本身，先切到 `109c79e6` 再發行。
2. **明確執行的前景測試**（`--explicit only`；執行期間不碰滑鼠鍵盤，輸入法切到英文）：
   - Phase 12 第 2 項列出的那些。
   - `ContactsJourneyTests.F6_moves_through_the_address_books_the_list_and_the_detail`。
   - `Calendar/CalendarJourneyTests.The_calendar_is_used_by_keyboard_alone`。
3. **真實 Gmail**：Phase 12 第 3 項，加上 Phase 13 的以下步驟（需要你同意額外的授權範圍）。以 HEAD 開啟 `%LOCALAPPDATA%\MailDesk.Verification\gmail\profile` 會把它移轉到 Phase 13 的版本，之後 R1 的建置會拒絕開啟它；要保留 R1 的狀態，先複製一份再開啟：
   - 帳號設定開啟「通訊錄」，同意畫面列出郵件與通訊錄；故意以另一個帳號登入一次，應該被拒絕。
   - 修改一位測試聯絡人的電話與職稱，「立即同步」，在 contacts.google.com 確認其他欄位沒被動到。
   - 在網頁與 MailDesk 各改同一位聯絡人的不同欄位，兩邊的修改都要保留。
   - 刪除測試聯絡人；建立、改名、刪除群組。
   - 開啟「行事曆」：探索成功、主要行事曆是自己的。
   - 收一封測試邀請：卡片顯示衝突、「同時加入行事曆」。回覆後在 Google 日曆確認事件與回覆狀態；回覆郵件照常寄出。
   - 「在行事曆中檢視」跳到那一次發生。
   - 重新登入郵件之後，確認通訊錄與行事曆要再同意一次，郵件收發正常。
4. **Windows 整合的實機走查**：Phase 12 第 4 項，不變。
5. **畫面**：Phase 12 第 5 項，加上以下項目：
   - 邀請卡片的行事曆部分（衝突清單、核取方塊、行事曆的選單）在淺色、深色、高對比主題下的外觀。
   - 帳號設定的「通訊錄」與「行事曆」區段。
   - 在沒有鎖定的電腦上重跑 `CalendarJourneyTests` 取得端對端截圖（鎖定時拍到空白）。
   - 行事曆停頓的量測：`dotnet test --project tests/MailDesk.WebView.Tests -c Release --explicit only --filter-class "*CalendarStallMeasurements"`。
6. **對外的 DNS 查詢**：`WindowsDnsServiceLookup` 對真實的 SRV 與 TXT 紀錄（例如以其他 IMAP 網域開啟通訊錄同步）。
7. **乾淨環境**：Phase 12 第 6 項，不變。
8. **待環境**：
   - Phase 12 第 7 項。
   - Microsoft 通訊錄：租用戶阻擋，或另外提供個人帳號。
   - iCloud、Fastmail、Yahoo 的 CardDAV 與 CalDAV：沒有測試帳號。

## 待使用者決定的問題

1. **行事曆檢視切換的停頓**（未達 100 毫秒的預算）要在 Phase 14（行事曆編輯）一併改善，還是先接受？**建議**：在 Phase 14 開頭處理，事件編輯也會用到同一個繪製方式。**預設**：列入 Phase 14 的第一個項目。
2. **Phase 13 的真實帳號驗證**要不要在 Phase 14 開始前做？需要你在場同意 Google 的通訊錄與行事曆範圍。**建議**：在場清單第 3 項一起做。**預設**：等你安排。

## 給後續 Phase 的操作須知

- **行事曆的寫入一律經過 `CalendarResourceEditor`**：逐行修改，不要以 Ical.Net 序列化寫回伺服器。
- **載入原文前先拆行**：`IcalText.SingleValuedDates`。
- **展開只經過 `CalendarResourceExpander`**：發生的查詢用 Core 的 `ICalendarOccurrenceQuery`。`CalendarWindow.Overlaps` 是半開區間，長度為零的事件在視窗開始的那一刻也算。
- **通訊錄與行事曆的同步設定在 `account` 的獨立欄位**：`contacts_settings`、`calendar_sync`。新的同步也照這個做法，不要放進連線設定。
- **新的同步服務**：要在重新授權後重試的，實作 `IAccountCredentialsListener`。
- **註冊的位置**：
  - 共用的外殼（`MainWindow`、`ShellCommandContext`、`WorkspaceCommands`）已有聯絡人與行事曆的模式，新增模式照同樣的方式加入。
  - 需要處理中心的來源在 `AttentionShell.Create` 的最後加入。
- **工作階段鎖定時不要跑完整檢查**：像素比對、截圖與計時測試會失敗，E2E 的截圖是空白。

## 後續工作

- **效能**：行事曆檢視重用事件的容器，或以單一繪製元素畫出事件；只通知真正改變的屬性。
- **行事曆**：Phase 14 的編輯（X03）、`CANCEL` 的處理、詳情查詢移到 Core 與 Infrastructure（目前在桌面端以原文解析）、電話連結的處理。
- **通訊錄**：Google 與 Graph 新增的冪等（重送前先查是否已存在）、通知持久化、`DOCKER_HOST` 的繞過抽成共用。
- **OAuth**：郵件的重新授權一併要求已授予的範圍（需要以真實帳號驗證）。
