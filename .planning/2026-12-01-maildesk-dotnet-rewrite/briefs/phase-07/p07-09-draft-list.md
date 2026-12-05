# P07-09 草稿清單、閱讀區的草稿卡片與復原入口

- **Effort**：high（原計畫 `medium`；加入了閱讀區的逐封命令與草稿卡片）　**依賴**：P07-05a（已整合，API 見 `w2-api.md`）
- **先讀**：`common.md`、`w2-api.md`（P07-05a 段落）、規格 7.7（全部）、7.8 第 2、3 點、7.9 第 5 ～ 7 點（捨棄、衝突副本、採用的介面行為）、7.10 第 5、6 點、6.7 第 2 點與 6.15 第 7、8 點（逐封命令與右鍵選單）、5.3 ～ 5.4、5.17（閱讀頁的橋接協定）；`src/MailDesk.Presentation/Compose/IComposeLauncher.cs`（契約，你使用它開啟草稿；實作是 P07-07，你的測試用假的）；Phase 6 交接的「逐封命令的作用對象」（閱讀區沒有回報哪一封有焦點，逐封命令一律作用在最後一封）。
- **與你平行的任務**：P07-07（撰寫介面）不碰閱讀頁與 `ReadingViewModel`；你不碰撰寫檢視。

## 目標

讓本機草稿在清單與閱讀區中可用：草稿檢視與計數、閱讀區的草稿卡片（本機草稿與其他用戶端建立的伺服器草稿）、衝突副本的標示、捨棄與復原、當機後的復原通知；並補上 Phase 6 留下的閱讀區逐封命令（閱讀頁回報有焦點的郵件卡片、卡片上的回覆、全部回覆、轉寄與更多按鈕）。

## 範圍（獨佔）

- `src/web/src/reader/**`：卡片焦點的回報、卡片的動作按鈕、草稿卡片的呈現（「草稿」、收件者、摘要、「繼續編輯」「捨棄」，衝突副本加「衝突的版本」）；協定的新訊息與它的測試與 fixtures。
- `src/MailDesk.Desktop/Reading/**`（`ReaderProtocol.cs` 等）、`src/MailDesk.Presentation/Reading/**`（`ReadingViewModel`、`ReadingCardBuilder`、`ReadingCards` 等）：卡片焦點決定單一郵件的作用對象、卡片按鈕轉成命令、草稿卡片的動作。
- `src/MailDesk.Presentation/Drafts/**`（新建）：當機復原的通知、捨棄的復原通知（若 P07-07 也需要，提供可共用的元件並在回報中說明）、草稿清單列上的衝突標示所需的 ViewModel 資料。
- **允許修改的既有共用檔**（最小修改，每一處在回報中列出）：`src/MailDesk.Core/Mailbox/ThreadList.cs`（清單列加上「衝突的版本」等需要的欄位時）、`Storage/Lists/ThreadListReader.cs`、`DesignSystem/Mail/MailRow.*`（衝突標示）、`Desktop/Shell` 的啟動接線（當機復原的通知在主視窗出現後顯示）。
- 測試：`src/web` 的 vitest、`tests/MailDesk.WebView.Tests/Reader/**`（不需要前景的）、`tests/MailDesk.Presentation.Tests/Reading/**`、`.../Drafts/**`、需要時 `tests/MailDesk.Infrastructure.Tests/Storage/Lists/**`；端對端測試寫在 `tests/MailDesk.E2E.Tests/Drafts/**`，**只撰寫、不執行**。

## 內容

1. **草稿檢視與計數**：本機副本已讓草稿出現在草稿檢視並計入計數（P07-05a）；確認資料夾窗格的草稿計數等於草稿檢視的列數（含跨帳號）、被取代的伺服器副本不重複計算，有缺口時修正讀取端。清單列對衝突副本顯示「衝突的版本」標示。
2. **草稿卡片**（規格 7.7 第 5、7 點）：討論串內容中有 `ThreadMessage.Draft` 的郵件以草稿卡片顯示，不下載、不顯示內文；「繼續編輯」經 `IComposeLauncher.OpenDraftAsync`，「捨棄」經 `IDraftService.DiscardAsync` 並以短暫通知提供 10 秒的「復原」。伺服器上不屬於本機草稿的草稿郵件也顯示為草稿卡片：「繼續編輯」先 `AdoptAsync` 再開啟，「捨棄」經 `DiscardServerDraftAsync`。
3. **逐封命令**（規格 7.10 第 5 點、6.7 第 2 點）：閱讀頁在卡片取得焦點（鍵盤或點擊）時回報主機；單一郵件的作用對象是有焦點的卡片（沒有時沿用最後一封）；卡片標頭提供回覆、全部回覆、轉寄與「更多」（逐封命令的選單：將這封標為未讀、加上或移除這封的星號、刪除這封、以附件轉寄、再次寄送（由我的身分寄出時））。按鈕經命令系統執行（可用性與原因相同）。右鍵選單（6.15 第 7 點）加入回覆、全部回覆、轉寄的部分若 P07-07 已登錄命令，你只要確保作用對象正確。
4. **當機復原的通知**（規格 7.8 第 2、3 點）：啟動時呼叫 `RecoverAfterCrashAsync`，有草稿時以通知列出（「開啟」開啟每一份、「略過」），未修改的不列出。
5. 閱讀頁的協定變更要有契約測試（C# 與網頁兩端），沿用閱讀頁的信封與驗證規則。

## 驗收條件

- **草稿計數正確**：資料夾窗格的草稿計數等於草稿檢視的列數（本機草稿、跨帳號、有被取代的伺服器副本時）——讀取端的測試。
- **衝突草稿可分別開啟**：原本的草稿與衝突副本各自是清單的一列與一張草稿卡片，「繼續編輯」開啟各自的草稿（以假的 `IComposeLauncher` 斷言）。
- 逐封命令作用在有焦點的卡片：ViewModel 測試與閱讀頁的協定測試；卡片按鈕經命令系統執行。
- 草稿卡片的捨棄與 10 秒復原；伺服器草稿的採用與捨棄。
- 當機復原通知的內容與動作。
- 你撰寫的端對端測試（Main 執行）：在閱讀區以鍵盤移到第二封郵件後按逐封的回覆，回覆的是那一封；草稿卡片的繼續編輯與捨棄。
- `pwsh scripts/check.ps1 -Check Build,Format`、`npm run check`（`src/web`）、相關的 Presentation 與 WebView 測試、架構測試通過。

## 禁止事項

- 不修改撰寫檢視（P07-07）；不讓閱讀頁直接開啟撰寫檢視（一律經主機與 `IComposeLauncher`）；不在平行階段執行桌面端對端測試。
