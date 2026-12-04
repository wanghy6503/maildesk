# P05-08 獨立閱讀視窗（建議 Effort：medium）

先讀 `briefs/phase-05/common.md`（共同規則）、`briefs/phase-05/w2-wave1-api.md`（Wave 1 的 API），再讀本說明。Wave 2 已全部整合；本 Wave 只有你一個任務，外殼的共用檔可以直接修改（仍只加必要的部分，回報中列出）。

## 目標

實作規格 5.15：把選取的討論串開在獨立的視窗中，與閱讀窗格使用同一個閱讀元件、內容管線與閱讀區瀏覽器政策，共用主程序的服務；同時接上 5.13 第 1 點「顯示完整內容」在獨立視窗中以不截斷的方式顯示。

## 範圍

- `src/MailDesk.Desktop/Reading/` 的新檔案（獨立閱讀視窗與它的開啟、去重、關閉後焦點的協調）、`src/MailDesk.Presentation/Reading/` 中與獨立視窗直接相關的部分（不改閱讀窗格的既有行為；需要的擴充點以最小修改加入並說明）。
- 命令：「在新視窗中開啟」的執行者（命令由 P05-07 登錄）；清單右鍵選單加入這個命令（`ListPaneView` 的 `ContextMenuEntries`）。
- 視窗位置：`WindowPlacementStore` 目前固定讀寫 `WindowPlacement.SectionName`；改為可以指定區段（主視窗維持原區段），獨立閱讀視窗共用一個新的區段。
- 對應的測試資料夾：`tests/MailDesk.Presentation.Tests/Reading/`、`tests/MailDesk.WebView.Tests/` 的新檔案、`tests/MailDesk.E2E.Tests/` 的新檔案。

## P05-07 提供的元件

- **`ReadingViewModel`**（`Presentation/Reading`）：閱讀窗格的全部狀態與動作（卡片、展開、內文、通知、附件、放行、即時更新）。目前以單一實例註冊在 `AddReadingPane()`，跟隨 `WorkspaceContext` 的選取；獨立視窗需要一個**固定顯示某個討論串**、不跟隨清單選取的實例——以最小修改加入（例如建構時給定討論串、或抽出「顯示哪個討論串」的來源），並證明主閱讀區的既有測試（`ReadingViewModelTests` 41 個）不受影響。建構子的相依：`WorkspaceContext, ThreadListViewModel, IThreadReader, IMailboxDirectory, IMessageBodySource, IMessageRenderer, IThreadContentWatcher, IRemoteContentAllowList, ConfirmationService, IAttachmentFiles, TimeProvider, SynchronizationContext, IMessageContentService?`；其中 `ConfirmationService` 要用獨立視窗自己的（對話框出現在那個視窗）。
- **`ReadingPaneHost`**（`Desktop/Reading`，`IDisposable`）：`new ReadingPaneHost(reading, readerHost, region, links, text, logger)` 把一個 `ReadingViewModel` 接到一個 `WebRegion` 上的閱讀頁（`Ready` 時重送完整狀態、渲染程序當掉時以 `ReaderPage.Reload()` 復原）。主視窗的接線在 `ShellContext.CreateReadingPane(WebRegion)`，可以參考。
- **`LinkConfirmation`**：以獨立視窗自己的 `ConfirmationService` 另外建立（`AddReaderHost()` 註冊的那一個綁定主視窗）。
- **命令**：`reading.openInNewWindow` 已登錄並綁定在 `ReadingCommandBindings`；設定 `ReadingCommandBindings.OpenInNewWindow`（`Action<ThreadId>?`）就接上，沒設定時命令不做事。`reading.expandAll`、`collapseAll`、`originalColors` 作用在主閱讀區；獨立視窗的標頭按鈕直接呼叫它自己的 `ReadingViewModel`。
- **`IAttachmentFiles`**（`WpfAttachmentFiles`）沿用同一個單一實例；它的檔案對話框沒有指定擁有者視窗，獨立視窗中另存時對話框的擁有者要正確（必要時以最小修改加入擁有者參數）。
- **截斷**：`RenderedMessage.Truncated` 決定卡片的 `truncated` 通知；「顯示完整內容」以 `MessageRenderRequest` 既有的 `Untruncated: true` 產生（只放寬字元數上限）；`ReadingViewModel` 目前一律以預設值請求，獨立視窗中被要求完整顯示的那封郵件要帶這個參數。

## 要點

1. **開啟**：作用在唯一選取的討論串（命令、清單的右鍵選單、討論串標頭的按鈕）；多選或沒有選取時命令不可執行。同一個討論串已經有視窗時把它帶到前面，不開第二個（以討論串識別碼去重；視窗關閉時移除登記）。
2. **內容**：只有討論串標頭與郵件卡片，使用閱讀窗格同一套元件；閱讀頁以 `ReaderHost.Attach` 取得，使用同一個閱讀區的使用者資料夾（`webview/reader`）；`LinkConfirmation` 以這個視窗自己的 `ConfirmationService` 建立（對話框出現在這個視窗上）。不建立第二個同步或寫入者。
3. **討論串消失**：郵件全部被移除時，視窗顯示「這個討論串已不存在」（資源檔），不自動關閉。
4. **關閉**：若主視窗可見而且該討論串仍在目前的清單中，鍵盤焦點回到清單中的該討論串；否則不搬動焦點。
5. **位置與大小**：所有獨立閱讀視窗共用一組，保存在設定，還原時以 `WindowPlacements.Restore` 確保落在可見的螢幕範圍；同時開多個視窗時後開的稍微錯開，避免完全重疊。
6. **顯示完整內容**：卡片 `truncated` 通知的「顯示完整內容」在獨立視窗中開啟同一個討論串，該郵件以不截斷的方式呈現（其餘上限與政策不變）。
7. **主題與字級**：與主視窗同步變更（沿用 `ThemeService` 的事件）。

## 驗收條件

1. ViewModel 或協調者的測試：去重（同一討論串第二次開啟只帶到前面）、多選與沒有選取時不可執行、討論串消失時的狀態、關閉時的焦點規則（主視窗不可見、討論串不在清單中兩種情形不搬動焦點）、位置的保存與還原（含螢幕配置改變）。
2. WebView 測試證明獨立視窗與主閱讀區的請求政策相同：以同一組攻擊樣本與政策檢查（資產以外 403、框架零請求、新視窗與下載拒絕、點擊連結的導覽被取消並交給連結確認），在獨立視窗的設定下全部通過。
3. 端對端測試：以合成資料的設定檔啟動，從清單開啟一個討論串的獨立視窗（以 UI Automation 的命令或叫用模式，不送按鍵），視窗內容出現；再次開啟只有一個視窗；關閉後焦點回到清單中的該討論串（以 UI Automation 的焦點元素判斷；不得把視窗帶到前景，若焦點的驗證需要前景就標為未驗證並說明）。截圖（受測視窗自己的畫面）兩種主題各一張。
4. `Build,Format,Web`、架構測試、相關的單元測試通過。

## 注意

- 「帶到前面」是產品行為；測試只驗證沒有開第二個視窗，不驗證前景。
- 獨立視窗與主視窗在同一個介面執行緒；不要為它建立新的執行緒或 `Dispatcher`。
- 主視窗關閉時一併關閉所有獨立閱讀視窗（程式以 `application.Run(window)` 執行，預設在最後一個視窗關閉才結束；不處理的話關閉主視窗後只剩獨立視窗，程式繼續同步）。
