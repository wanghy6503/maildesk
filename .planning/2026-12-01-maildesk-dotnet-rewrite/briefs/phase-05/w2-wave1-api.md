# Phase 5 Wave 1 的 API 摘要（Wave 2 必讀）

Wave 1 的四個項目已整合到 `feat/maildesk-rewrite`。本文件只摘要 Wave 2 會用到的公開 API 與使用時的注意事項；細節以程式碼的文件註解為準。

## 讀取模型的契約（Main，`6341942`）

- `ThreadMessage` 的 init 屬性：`ReplyTo`、`Bcc`、`InReplyTo`、`MessageIdHeader`、`Snippet`、`HasJunkPlacement`、`OnlyInJunkOrTrash`、`Locations`。`AttachmentInfo` 的 init 屬性：`Section`、`IsDownloaded`、`IsMessage`。目前的實作（`StorageThreadReader`、`SampleMailbox`）**還沒有填入**它們，由 P05-07 補上。
- `Core/Reading/ReadingSources.cs`：`IMessageBodySource.ReadBodiesAsync(message) → BodyReadResult(State, Bodies, InlineParts)`（`Available`、`NotDownloaded`、`Missing`、`NotFound`）、`IThreadContentWatcher.Watch(thread, changed)`。**尚未實作**，由 P05-07 在 Infrastructure 的讀取端實作並註冊。
- `Infrastructure/Reading/MessagePartContent.cs`：`IMessagePartContent.OpenAsync(message, section) → OpenedPart?`。

## P05-02 內容管線（`src/MailDesk.Infrastructure/Rendering`）

- 已註冊在外殼：`AddMessageRendering()`（單一實例的 `MessageRenderer`；以 `TryAddSingleton` 註冊 `IMessagePartContent`）。它需要郵件儲存（`IStorageReader`、`ContentStore`）與 `IRemoteImageFetcher`；**範例資料模式沒有郵件儲存**，P05-07 要在範例資料模式註冊一個不提供任何部分的 `IMessagePartContent`（或範例資料自己的實作），否則解析 `IMessageRenderer` 會失敗。
- `IMessageRenderer.RenderAsync(MessageRenderRequest, ct) → RenderedMessage`：解析在執行緒集區上做，可以從介面執行緒呼叫；只有取消會擲出例外。已放行而且不在垃圾郵件中時會等遠端圖片取得完成（或逾時）才傳回。`MessageRenderer.PipelineVersion`（1）、`MessageRenderer.FrameContentSecurityPolicy`。
- `RenderedMessage` 對應到閱讀頁卡片的 `body`：`FrameContent` → `frameContent`、`FrameCsp` → `frameCsp`、`HasQuote` → `hasQuote`、`QuoteFoldedByDefault` → `quoteCollapsed`、`Colors`（`Theme`／`OriginalOnPaper`／`MailAdapts`）→ `colorMode`（`theme`／`originalOnPaper`／`mailAdapts`）。`RemoteResourceCount`、`RemoteContentShown`、`TrackersRemoved` 決定 `remoteContent` 通知；`DeceptiveLinkCount` 是 5.11 第 4 點的一項；`Truncated` 決定 `truncated` 通知；`Problems` 決定 `dataProblem` 通知；`PendingInlineSections` 要求下載後重新產生；`InlineSectionsForAttachments` 加入附件列。
- 框架內容的約定：只有 body 的內容；可摺疊的末端引文包在 `div.md-quote`；純文字包在 `div.md-plain`（自帶 `white-space: pre-wrap`）；郵件自己寫的這兩個類別被移除；佔位圖片是保留寬高的 1×1 透明 GIF；失敗的部分是一個內容為在地化文字的 `div`。
- `ImageFormats.MaxImageBytes`（5 MB）、`MaxMessageImageBytes`（25 MB）；格式判斷一律用 `Reading/ImageSignature.Detect`。
- 已知：深色主題的色彩判斷把連結色也當成指定的文字色（Outlook 的回覆以紙面顯示），留給 P05-09 的視覺審查決定。

## P05-03 閱讀頁（`src/web/src/reader`）

- 協定的權威定義是 `protocol.ts`（`readHostMessage` 驗證主機送出的訊息；`readPageMessage` 是頁面訊息的主機端規則，供對照）與 `fixtures/`（17 份範例）。主機端的 C# 型別要以這些範例做契約測試（範例讀進來、反序列化、再序列化後與頁面的驗證規則一致）。
- 主機 → 頁面：`init`（`strings`：20 個鍵，見 `string-keys.ts`；`language`；`reducedMotion`）、`showThread`（`threadId`、`hidden`、`items`：卡片與摺疊群組，≤500）、`updateCard`（`messageId` 加上卡片的任何欄位）、`removeCard`、`scrollToCard`、`focusCard`、`clear`。識別碼格式 `^[A-Za-z0-9._:-]{1,64}$`。卡片的 `body` 是 `null`、`loading`、`message`（說明文字）或 `frame`（`frameContent`、`frameCsp`、`hasQuote`、`quoteCollapsed`、`colorMode`）。
- 頁面 → 主機：`ready`、`rejected`（`reason`、`rejectedType`、`source`：`host`／`frame`）、`toggleCard`（`messageId`、`expanded`）、`expandGroup`、`showHidden`、`noticeAction`（`messageId`、`kind`、`action`）、`attachmentAction`（`messageId`、`attachmentId`、`action`：open／save／cancel）、`saveAllAttachments`、`detailsToggled`。
- 行內通知的種類：`suspicious`、`remoteContent`、`truncated`、`bodyUnavailable`、`dataProblem`；每張卡片最多 8 則、種類不重複、每則最多 4 個動作。附件的 `icon` 有 13 種（見 `protocol.ts`）。
- 頁面的行為：同一個討論串重送 `showThread` 時就地更新（沒變的框架保留，捲動與焦點不動）——新增郵件以重送 `showThread` 表達；摺疊的卡片沒有框架；框架分批建立、同時載入中最多 4 個；寬度改變後 200 毫秒重建框架；根元素的 token 變數改變時重建框架；字級倍率由 `--md-font-body-size ÷ 14` 推得。
- 頁面不寫死任何介面文字；`init` 之前所有字串都是空的。字串鍵的中文範例在 `fixtures/host.init.json`，Wave 2 加進 .NET 的資源檔。

## P05-04 閱讀主機（`src/MailDesk.Desktop/Reading`、`src/MailDesk.Infrastructure/Reading`、`src/MailDesk.Presentation/Reading/Links`）

- 已註冊在外殼：`AddRemoteImages()`、`AddReaderHost()`。
- `ReaderHost.Attach(WebRegion region, ReaderBridgeSchema schema, LinkConfirmation links) → ReaderPage`：網頁區必須還沒載入、沒設過 `EnvironmentOptions`；之後不可再設它、不可呼叫 `NavigateToString`／`NavigateToFolder`。`Theme` 由呼叫端設定。
- `ReaderPage`：`Ready`（每次都是全新的頁面，要重送 `init` 與完整狀態）、`MessageReceived`（`ReaderMessage(Type, Revision, JsonObject Fields)`，只含登記過的欄位；**欄位的值由呼叫端驗證**）、`MessageRejected`、`bool Post(type, JsonObject?)`（頁面未就緒時 false）、`IsReady`、`Session`、`Region`、`ShowsJunkMail`（以整個討論串判斷，決定連結確認是否提供「不再詢問」）。事件在瀏覽器的事件處理常式中引發：可以呼叫 `Post`，不要同步等待瀏覽器或開對話框。
- `ReaderBridgeSchema(pageMessages, resettingHostMessages)`：登記頁面可以送的型別與欄位（`ready` 是內建的）；送出 `resettingHostMessages`（例如 `showThread`、`clear`）之後，頁面依舊內容送來的訊息當成過期丟棄。
- 連結確認：`LinkConfirmation(ConfirmationService, IExternalLinkOpener, ITextClipboard, TrustedLinkDomains).HandleAsync(LinkRequest) → LinkOutcome`；`AddReaderHost()` 註冊的那一個綁定主視窗的 `ConfirmationService`，獨立閱讀視窗要用自己的視窗另外建立。
- 遠端圖片：`IRemoteImageFetcher` 的實作 `RemoteImageFetcher`；`RemoteAddressPolicy`、`ImageSignature`（依內容判斷 PNG／JPEG／GIF／WebP）是公開的。
- 尚未處理：渲染程序當掉（`ProcessFailed`）時不會自動重新載入——P05-07 要在發生時重新載入頁面並在 `Ready` 重送狀態。

## P05-05 帳號新增精靈

- 開啟：`context.Execute(CommandIds.AddAccount)`（`account.add`）。新增成功後引發 `AccountWizardViewModel.AccountAdded`，`NewAccountInboxSelection` 在新帳號的收件匣出現在資料夾窗格時選取它。
- 進入點：清單空狀態的主要按鈕（`ListPaneView.UpdateEmptyAction`）、資料夾窗格底部的 `MailDesk.FolderPane.AddAccount`。P05-06 保留它們。
- 帳號的顯示名稱可能是空的：資料夾窗格的帳號節點要改為顯示位址（P05-06）。
