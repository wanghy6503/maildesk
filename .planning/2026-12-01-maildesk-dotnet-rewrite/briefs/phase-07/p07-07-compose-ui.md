# P07-07 撰寫介面

- **Effort**：high　**依賴**：P07-03（編輯器主機）、P07-04、P07-05a（草稿服務）、P07-06（收件者欄位），都已整合（API 見 `w2-api.md`）
- **先讀**：`common.md`、`w2-api.md`（全部）、`editor-protocol.md`、規格 7.1、7.3 第 1 點（未修改）、7.4 第 8、9、15、16 點、7.5（工具列對應的命令）、7.6（附件的介面行為）、7.8、7.10（全部）、7.12 第 2 點（換身分時的簽名替換）、2.5、2.6（命令與作用域）；`docs/design/DESIGN_SYSTEM.md`；`src/MailDesk.Presentation/Compose/IComposeLauncher.cs`（契約，你實作它）。
- **與你平行的任務**：P07-09（草稿清單、閱讀區的草稿卡片與逐封命令、當機復原的通知）經由 `IComposeLauncher` 開啟草稿，不碰撰寫檢視；你不碰閱讀頁（`src/web/src/reader`）與 `ReadingViewModel`。

## 目標

撰寫檢視（閱讀區內嵌與獨立視窗共用）與它的 ViewModel：寄件者、收件者、副本、密件副本、主旨、格式工具列、編輯器、附件清單、分開顯示的本機與伺服器保存狀態、捨棄、彈出為獨立視窗、關閉；自動儲存；撰寫相關命令的登錄與執行；`IComposeLauncher` 的實作。寄送的實際處理是 P07-15：你提供寄送按鈕與 `compose.send`、`compose.sendLater` 命令的定義，以及一個由 P07-15 實作的寄送處理介面（沒有實作時命令不可用並說明原因）。

## 範圍（獨佔）

- `src/MailDesk.Presentation/Compose/**`（`IComposeLauncher.cs` 是契約；`Editor/` 是 P07-03 的、`Recipients/` 是 P07-06 的，只使用不修改）：`ComposeViewModel`、工具列狀態、附件清單的 ViewModel、保存狀態、自動儲存的排程、`IComposeLauncher` 的實作、撰寫命令的執行者與可用性、資源檔 `ComposeStrings`。
- `src/MailDesk.Core/Compose/Identities/**`（新建）：唯讀的身分查詢介面（列出所有帳號的身分，依帳號與排序），`src/MailDesk.Infrastructure/Storage/Identities/**` 實作它（只讀 `identity` 表）。身分的管理（新增、修改、刪除）是 P07-08。
- `src/MailDesk.Desktop/Compose/**`（`Editor`、`Recipients` 子資料夾以外；P07-03 的主機控制項只使用）：`ComposeView`（使用者控制項）、獨立撰寫視窗、閱讀區的內嵌承載（閱讀窗格下方的撰寫區與分隔線）、附件的拖放與貼上、檔案對話框、註冊方法。
- **允許修改的既有共用檔**（只做接線所需的最小修改，每一處在回報中列出）：`src/MailDesk.Presentation/Commands/CommandIds.cs`、`CommandStrings*.resx`、命令登錄與預設綁定（`WorkspaceCommands.cs`、`ShortcutTemplates.cs` 之類）、`src/MailDesk.Desktop/Shell/**` 與 `MainWindow.xaml(.cs)`（內嵌撰寫區的位置）、`ShellServiceCollectionExtensions` 等相依注入的組裝。
- 測試：`tests/MailDesk.Presentation.Tests/Compose/**`（`Editor`、`Recipients` 以外）、`tests/MailDesk.Infrastructure.Tests/Storage/Identities/**`；端對端測試寫在 `tests/MailDesk.E2E.Tests/Compose/**`，**只撰寫、不執行**（Main 在整合後執行）。

## 內容

1. **ComposeViewModel**：以 `IDraftService.GetAsync` 載入草稿；寄件者選擇器（依帳號分組；回覆與轉寄只列來源帳號的身分；身分為空時必填提示）；三個收件者欄位（P07-06 的 ViewModel，使用者修改使草稿成為已修改）；主旨（回覆預設收起，以「主旨」連結展開）；編輯器（P07-03 的 `IComposeEditor`：`setDocument` 或 `importHtml`、`setQuoteDisplay`（`RenderQuoteAsync`）、`setImageSources`（內嵌附件）、`changed` 的 `origin` 決定是否已修改）；工具列按鈕依 `selection` 的狀態；附件清單（P07-05a 的附件 API，加入中顯示進度、失敗顯示原因與重試、移除；拖放、貼上檔案、`imagePasted` 成為內嵌圖片、`filesDropped` 的路徑）；保存狀態分本機與伺服器（`Watch` 的通知）。
2. **自動儲存**（規格 7.8 第 1 點）：300 毫秒沒有新改變或距上次 2 秒時保存；保存中有新改變則完成後再保存；關閉、彈出、切換身分、附件改變時立即保存；`requestContent` 遇到 `composing` 由主機重試、遇到 `stale-revision` 以新修訂重送；`SaveAsync` 回 Conflict 時停止自動儲存並以行內訊息說明（另一個視窗修改了這份草稿）。開啟時 `OpenAsync`、關閉時 `CloseAsync`（未修改的草稿被刪除）；關閉時保存未完成就等待，保存失敗不關閉。
3. **換身分**：簽名依規格 7.12 第 2 點替換（目前的簽名節點是舊身分的預設簽名時換成新身分的預設簽名或移除）；新信改到其他帳號的身分時草稿改屬於該帳號（P07-05a 的保存會處理）。簽名內容的取得：P07-08 之前沒有簽名資料，提供一個介面（例如 `ISignatureSource`）讓 P07-08 實作，沒有實作時不插入簽名。
4. **內嵌與獨立視窗**（規格 7.10 第 2、3 點）：新信一律獨立視窗；回覆與轉寄預設內嵌在閱讀區下方（設定「在新視窗中回覆」，保存在設定檔的 `compose` 區段）；內嵌時選取別的討論串先保存再關閉；同一份草稿只在一個檢視中開啟（再開啟時啟用已開啟的）；彈出為獨立視窗（保存後在新視窗開啟同一份草稿，內嵌的關閉）。獨立視窗的標題是主旨（空白時「新郵件」），最小 480×360。
5. **命令**（規格 7.10 的命令表）：登錄 `message.reply`、`message.replyAll`、`message.forward`、`mail.forwardAsAttachment`、`message.resend`、`compose.*`、`format.*` 與預設綁定；`mail.compose`、`mail.reply`、`mail.replyAll`、`mail.forward` 的執行者（經 `IComposeLauncher`）；`mail.replyAll` 的可用性用 P07-04 的 `CanReplyAll`；撰寫作用域的綁定遮蔽外層（Ctrl+U 是底線）；格式命令下發給編輯器。右鍵選單加入回覆、全部回覆、轉寄。
6. **焦點**（第 4 點）：初始焦點依草稿種子；Tab 順序；與編輯器的焦點交接（P07-03 的機制）。
7. **捨棄**：`compose.discard` 經 `DiscardAsync`，以短暫通知提供 10 秒的「復原」（`UndoDiscardAsync`）；撰寫檢視關閉。
8. 純文字格式：不顯示工具列；格式轉換經編輯器命令（HTML 轉純文字先確認）。

## 驗收條件

- ViewModel 測試（以 P07-03 的假編輯器、P07-05a 服務的測試替身）：
  - **多帳號時不猜測寄件帳號**：跨帳號檢視、沒有預設身分時寄件者為空並標示必填；單帳號檢視帶入該帳號身分。
  - **已有值的副本欄位一定可見**；沒有值時可以展開、清空後 Backspace 收起。
  - 回覆的主旨欄預設收起；轉寄與新信顯示。
  - 自動儲存的時機（300 毫秒、2 秒上限、保存中的新改變、組字中的重試、衝突時停止）；未修改的判定（主機造成的改變與引文的展開不算）。
  - 換身分的簽名替換規則；新信換到其他帳號的身分。
  - 附件的加入、失敗、重試、移除，貼上圖片成為內嵌圖片。
  - 命令的可用性與撰寫作用域的遮蔽；`mail.replyAll` 對單一收件者的郵件不可用。
  - 內嵌時切換討論串先保存再關閉；同一份草稿只開一個檢視。
- 你撰寫的端對端測試（Main 執行）：完成回覆草稿的建立、編輯、關閉與重開（內容保留）；新信在獨立視窗；鍵盤 Tab 在欄位與編輯器之間移動。
- `Build,Format`、相關的 Presentation 與 Infrastructure 測試、架構測試通過。

## 禁止事項

- 不在平行階段執行桌面端對端測試；不修改閱讀頁與 `ReadingViewModel`（P07-09 的範圍）；不實作寄送（P07-15）。
