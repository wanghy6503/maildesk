# P05-07 閱讀窗格（建議 Effort：xhigh）

先讀 `briefs/phase-05/common.md`（共同規則）與 `briefs/phase-05/w2-wave1-api.md`（Wave 1 的 API），再讀本說明。

## 目標

把 Wave 1 的元件接成可用的閱讀窗格（規格 5.2 ～ 5.5、5.8 第 3、4 點、5.11、5.12、5.14、5.17）：選取討論串後，郵件卡片依規則展開，內文經內容管線呈現在閱讀頁中，尚未下載的內文按需下載，遠端內容可以放行，附件可以下載、開啟與另存，閱讀中的討論串即時更新。取代目前把內文當純文字的 `Desktop/Shell/ReadingPage.cs`。

## 範圍（只修改這些）

- `src/MailDesk.Core/Reading/`：連結文字與網址不符、可疑郵件（5.11）的純規則（把 P05-02 `Rendering` 與 P05-04 `Presentation/Reading/Links` 中重複的「文字與網址不符」判斷移到這裡共用，兩處改為呼叫它）；附件檔名的淨化（5.14 第 4 點）與危險類型的判斷（清單放在只含那張表的檔案）；遠端內容放行的介面（依寄件者，持久）。
- `src/MailDesk.Infrastructure/Storage/Reading/`：`StorageThreadReader` 填入 `ThreadMessage`、`AttachmentInfo` 新的 init 屬性；實作 `IMessageBodySource`、`IThreadContentWatcher`（以變更集判斷討論串的郵件新增或移除、部分下載完成、旗標改變）；寄件者放行的保存（設定或資料庫，二擇一並說明）。`src/MailDesk.Infrastructure/SampleData/`：範例資料實作同樣的介面並加入幾封 HTML 郵件（含 `cid:` 圖片與附件），以及範例資料模式下的 `IMessagePartContent`。
- `src/MailDesk.Presentation/Reading/`：`ReadingViewModel` 改寫（卡片模型、展開規則、內文請求與狀態、通知、附件動作、放行、以原色顯示、即時更新）；資源檔加入閱讀頁的 20 個字串鍵（範例在 `src/web/src/reader/fixtures/host.init.json`）與通知、內文狀態的文字。
- `src/MailDesk.Desktop/Views/ReadingPaneView.*`、`src/MailDesk.Desktop/Reading/` 的新檔案（閱讀頁協定的 C# 型別與契約測試、窗格與 `ReaderHost` 的接線、附件的另存與開啟、`ProcessFailed` 的處理）；移除 `Desktop/Shell/ReadingPage.cs`。
- 對應的測試資料夾；`tests/MailDesk.E2E.Tests/` 的新檔案。

## 要點

1. **閱讀頁**：以 `ReaderHost.Attach` 取得 `ReaderPage`；`ReaderBridgeSchema` 登記頁面的訊息與欄位，`showThread`、`clear` 列為取代頁面內容的訊息；`Ready` 時重送 `init` 與完整狀態；欄位的值在 C# 端驗證。協定的 C# 型別以 `src/web/src/reader/fixtures/` 的每一份範例做契約測試（讀入、驗證、序列化後仍通過頁面的規則）。渲染程序當掉（`CoreWebView2.ProcessFailed`）時重新載入頁面並在 `Ready` 重送狀態。`ShowsJunkMail` 依討論串中是否有郵件有垃圾郵件的副本。
2. **討論串標頭**（原生）：主旨、標籤、命令（在新視窗中開啟——先以命令登錄，執行交給 P05-08；全部展開；全部摺疊；以原色顯示）。
3. **郵件與展開**：5.3 的順序、隱藏（垃圾郵件與垃圾桶）、預設展開、摺疊群組、全部展開與摺疊、重新讀取時保留展開狀態。
4. **內文**：展開而只有標頭的郵件以 `IMessageContentService.RequestBodiesAsync` 請求（`Displayed` 是最後一封展開的）；以 `IMessageBodySource.ReadBodiesAsync` 讀取；`Missing` 時重新請求一次；依 5.5 第 3 點的表呈現每一種結果（帳號層級的結果以 `AccountStatusProjection` 顯示帳號的狀態，不逐封重試）；以 `IMessageRenderer` 產生框架內容。`PendingInlineSections` 下載完成（觀察器通知）後重新產生。
5. **遠端內容**：通知的兩個動作；這封郵件的放行只在記憶體；寄件者的放行持久保存；有垃圾郵件副本的郵件一律不取得（通知說明原因、沒有放行動作）。
6. **可疑郵件**（5.11）：五項檢查都以 Core 的規則計算（第 4 項用 `RenderedMessage.DeceptiveLinkCount`），每封郵件各自檢查。
7. **附件**（5.14）：附件列（含 `InlineSectionsForAttachments` 與 `message/rfc822`）、`DownloadPartAsync` 的進度與取消；另存（單一、全部另存到資料夾）的檔名淨化與不覆寫；寫到磁碟的檔案加上 `Zone.Identifier`（`ZoneId=3`）；開啟先下載到 `<設定檔>/cache/open/<隨機名稱>/` 再以檔案路徑交給系統（`ShellExecute`，不經過命令列），啟動時刪除超過一天的；危險類型開啟前確認並顯示真正的副檔名、不提供「不再詢問」。
8. **即時更新**：`IThreadContentWatcher` 的通知在 500 毫秒內重新讀取並以 `updateCard`／重送 `showThread` 就地更新，不移動捲動位置與鍵盤焦點；被移除的郵件以 `removeCard`。
9. **字級倍率**：頁面目前由 `--md-font-body-size ÷ 14` 推得；若要加 `--md-font-scale`，在回報中提出（設計系統的 `CssVariables` 不在你的範圍）。

## 驗收條件

1. Core 規則的表格化測試：附件檔名（路徑穿越、保留名稱、雙向字元、控制字元、結尾的點與空白、過長、空白、NFC、同名編號）、危險類型、文字與網址不符、五項可疑郵件檢查。
2. Infrastructure：`StorageThreadReader` 的新欄位與 `IMessageBodySource` 的四種結果、`IThreadContentWatcher` 的通知（新增、移除、下載完成、旗標）、範例資料的實作、寄件者放行的保存。
3. ViewModel 測試：展開規則與隱藏、每一種內文結果、放行、可疑郵件、附件的每一種狀態與動作、即時更新保留展開狀態、`Ready` 重送狀態。
4. 協定的契約測試涵蓋每一份範例。
5. 端對端測試（合成資料庫中加入含 `cid:` 圖片、遠端圖片與附件的 HTML 郵件，內文與內嵌部分預先下載）：開啟討論串、內嵌圖片顯示（以受測視窗自己的截圖比對色相）、遠端內容通知出現、放行這個寄件者後通知改變而且重新啟動後仍是放行（代取本身因為測試網域無法連線而維持佔位——代取的成功路徑由組成測試以注入的網路證明）、以另存新檔把附件存到暫存資料夾（以 UI Automation 操作檔案對話框）並確認檔案內容與 `Zone.Identifier`。不得以「開啟」啟動系統程式。
6. `Build,Format,Web`、架構測試、相關的單元與整合測試通過；截圖（兩種主題）的路徑寫在回報中。

## 注意

- P05-06 同時在做資料夾窗格與清單；不碰它們。
- 不寫入郵件狀態（自動標已讀在第 6 章）。
- 渲染與下載都可能在背景執行緒完成；更新介面前回到介面執行緒。
- `docs/notes/reader-process-model.md` 與 `findings.md` 的 Phase 5 一節記錄了瀏覽器的實測行為（框架寬度改變時頁面會重建框架、展開一百封時記憶體約 627 MB 等）。
