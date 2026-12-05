# 已整合任務的公開 API 摘要（Phase 7）

本檔隨每次整合更新。之後的任務只依這裡與原始碼的文件註解使用前面任務的 API，不要依賴它們的內部實作。

## P07-04 草稿領域與推導規則（`5828a00`，`src/MailDesk.Core/Compose/`）

全部是純函式：不碰資料庫、不放介面文字、不依賴目前時間或全域亂數。

**型別**
- 列舉：`DraftKind`（New、Reply、ReplyAll、Forward、ForwardAsAttachment、Resend）、`DraftFormat`（Html、Plain）、`QuoteKind`、`ComposeFocus`（To、Subject、Body）。
- `SendingIdentity(Id, Account, Address, DisplayName, ReplyTo, DefaultSignature, IsAccountIdentity, SortOrder, Version)`。
- `DraftAddresses(To, Cc, Bcc)`：`Empty`、依序列出全部位址的 `All`。
- `SourceMessage(Message, Thread, Account, MessageIdHeader, References, From, To, Cc, ReplyTo, Subject, Date)`，另有 `Attachments` 與 `InlineParts`（元素 `SourcePart(Section, FileName, ContentType, Size, ContentId)`）。

**我的位址**：`AddressEquivalence.Normalize(string)`、`AreEquivalent(a, b)`、`Deduplicate(IEnumerable<EmailAddress>)`；`MyAddresses.From(identities)` 之後 `.IsMe(address)`。

**推導**：`DraftDerivation.Create(DraftRequest) → DraftSeed`。
- `DraftRequest(Kind, Format, Identities, Formatting)`；選用的 init 屬性 `Source`、`Content`（`QuoteSource(Html, Text)`：呼叫端以內容管線消毒後的 HTML 與純文字）、`ViewAccount`、`DefaultIdentity`、`Mailto`。
- `DraftSeed`：種類、格式、帳號（多帳號而且沒有身分時為 null，呼叫端歸給排序第一的帳號）、身分、收件者、主旨、`ShowSubject`、`References`、`Source`、`Thread`（null 表示建新討論串）、`Quote`、`ForwardHeader`、`BodyLines`、`ImportHtml`（再次寄送）、`PartsToCopy`（`SourcePartCopy`：一般附件、內嵌資源或完整原始郵件）、`InitialFocus`。
- 在地化文字由 `ComposeFormatting` 傳入：引言範本、轉寄標頭的標題與標籤、日期時間格式、文化特性、時區、沒有主旨時 `.eml` 的檔名。
- 個別規則：`DraftSubject.ForReply`、`ForForward`、`StripPrefixes`；`DraftReferences.FromSource(source)`；`IdentitySelection.ForReplyOrForward`、`ForResend`、`ForNewMessage(identities, viewAccount, defaultIdentity)`；`DraftDerivation.SelectReplyTarget(IEnumerable<ReplyCandidate>)`（`IsVisible` 由呼叫端提供）；`ReferencedContentIds(html)`、`FormatAddress(address)`。

**回覆收件者**：`ReplyRecipients.ForReply`、`ForReplyAll`、`CanReplyAll(source, me)`（`mail.replyAll` 的可用性用它）、`Convert(current, manualAddresses, from, to, source, me)`（回覆與全部回覆互轉）。

**mailto:**：`Mailto.TryParse(string?, out MailtoMessage?)`（To、Cc、Bcc、Subject、BodyLines；不擲例外）。

**位址**：`AddressParser.Parse(text) → AddressToken(DisplayName, Address, IsValid)`、`AddressToken.ToEmailAddress()`；`AddressValidation.IsValid(address)`、`HasAsciiLocalPart(address)`。

**Message-ID**：`DraftMessageId.Create(address, RandomFill)`（正式環境傳 `RandomNumberGenerator.Fill`）、`DomainOf(messageId)`、`AsciiDomainOf(address)`。

**初始文件**：`InitialDocument.Create(seed, SignatureContent?) → string`（編輯器協定的 JSON），`SignatureContent(Id?, Html, Text)`。

**送出前檢查**：`SendCheck.Evaluate(SendCheckFacts) → SendCheckResult(Blockers, Warnings)`（`CanSend`）；輸入 `SendIdentityStatus`、`SendCheckAttachment(Id, FileName, State, Size, IsInline)`；輸出 `SendBlockerKind`、`SendWarningKind`；`SendCheck.MentionsAttachment(text)`。附件仍在加入時的 20 秒等待由呼叫端處理。

**行為上的決定**（已寫回規格）：名稱只在兩邊都有名稱時比較；引號字串中的空白不合法；網域依 DNS 標籤規則；轉寄標頭省略所有空值的列；純文字轉寄的標頭為「標籤: 值」、原文不加 `> `、轉寄的引文沒有引言；再次寄送也複製匯入 HTML 參照的內嵌資源；引文的 `sourceMessageId` 是來源的 Message-ID 標頭（沒有時為空字串）；初始焦點只看收件者欄位。

## P07-11 提交狀態機（`6a4a4bc`）

**Core（`MailDesk.Core.Sending`）**
- 狀態：`SubmissionState`（Scheduled、Queued、Submitting、OutcomeUnknown、NeedsAttention、Accepted；已取消不保存）、`SubmissionAttentionReason`（含 `ServerRejected`：DATA 或內容送完後、歡迎訊息與 EHLO 的 5xx）、`SentCopyPolicy`、`SentCopyState`、`SendAction`、`SubmissionReplyKind`。
- 提交結果（P07-12 產生）：`SubmissionAccepted(ServerResponse)`、`SubmissionRetryableFailure(Error, NetworkUnavailable = false)`、`SubmissionPermanentFailure(Reason, Error, RejectedRecipients, ServerResponse)`、`SubmissionAuthenticationFailure(Error)`、`SubmissionOutcomeUnknown(Error)`；錯誤細節 `SubmissionError(Category?, Reason, Code?)`（`SubmissionError.From(MailError)`）、`RejectedRecipient(Address, Code, Message?)`。
- 純邏輯：`SubmissionRules.Decide(SubmissionFacts, SubmissionEvent, failureReason?) → SubmissionTransition`（不允許時 `IsAllowed` 為否、`Current` 帶目前狀態）、`AllowedActions(facts, copyState)`、`RetryDelay(n)`、`MaxAttempts`、`CopyStateWhenAccepted`。
- 讀取與命令：`ISubmissionReader`（`ListAsync`、`GetAsync`、`IsSendingPausedAsync`、`event Changed`；每筆 `OutboxEntry` 含兩組狀態、排程時間、最後的錯誤與合法動作）、`ISubmissionCommands`（`SendNow`、`ReturnToDraft`、`Reschedule`、`Retry`、`Discard`、`ConfirmSent`、`Resend`、`SetSendingPaused`），回傳 `SubmissionCommandResult(Status: Completed/NotAllowed/NotFound, State, Draft)`。
- 需要處理時的動作依原因：寄件者已刪除只能返回草稿；排程已錯過只有立即寄送與返回草稿；其餘為重試、返回草稿、捨棄（永久的 SMTP 拒絕也可以重試，因為確定沒有寄出）。

**Infrastructure（`MailDesk.Infrastructure.Sending`）**
- `SubmissionStore`（在呼叫端的寫入交易中執行）：`Create(t, NewSubmission)`（凍結交易的寄送部分：版本、寄件副本政策、`send` 排程、`MarkSubmitted`）、各命令的交易版本、`CompleteWithFoundCopy(t, id, FoundSentCopy)`、`Begin(t, id)`（`SubmissionStarted(Ticket)`／`SubmissionBlocked(reason)`／`SubmissionNotStartable(state)`）、`RecordResult`、`RecoverInterrupted`、`ScheduleDue`、`ScheduleMissed`、`ReadPostSendWork(t, account)`、`CompletePostSend(t, id)`、`PurgeFinished(t, acceptedBefore)`。
- `SubmissionService`（實作 `ISubmissionCommands`）另有寄送工作者用的 `ReadStartableAsync(account)`（`Ready` 清單與 `NextAttemptAt`）、`BeginAsync`、`RecordResultAsync(id, result)`（不接受取消）、`CompleteWithFoundCopyAsync`、`RecoverInterruptedAsync`（啟動時、寄送工作者開始之前呼叫）。
- `StorageSubmissionReader`（`FinishedRetention` 24 小時）、`SubmissionChangeNotifier`、`SendScheduleHandler`（種類 `send`）、`SubmissionContentSource`、註冊 `AddSending()`（需要容器中已有 `IDraftSubmissionParticipant`）。
- 返回草稿與捨棄刪除寄送，觸發程序 `submission_deletes_schedules` 一併刪除它的排程（帳號移除的串聯刪除也會觸發）；立即寄送與變更時間把排程改為已取消。
- `header_message_id` 不含角括號（與 `message` 表相同）。
- 「需要重新授權」只在帳號狀態中，寄送工作者（P07-12）要自己擋住；排程服務（P07-14）在等待中 → 已觸發或已錯過的條件更新成功後才呼叫處理常式，而且寄送會直接寫入或取消排程，排程服務需要因此重新評估。

## P07-02 編輯器網頁端（`b32bba2`，`src/web/src/editor`）

- 協定的補充見 `editor-protocol.md` 第 8 節（工作階段、修訂、主機要濾掉動態 token、圖片的虛擬主機 `https://compose-images.maildesk.invalid/` 等）。
- `model.ts`（允許清單與嚴格檢查、色盤）、`schema.ts`（節點與標記都自寫，不註冊快捷鍵與輸入規則）、`serialize.ts`（`serialize(doc, format, { imageAlt })` → `{ html, text, userText, unfilledVariables }`）、`paste.ts`、`commands.ts`、`keys.ts`、`node-views.ts`、`protocol.ts`、`app.ts`。
- 已知限制：編輯器內部的複製貼上會遺失圖片與範本變數（走同一條外部貼上管線）；HTML 拖放與 `filesDropped` 未在 WebView2 中測試；真實注音輸入法待人工驗證。
## P07-05a 本機草稿儲存（`164e58b`）

**重算**：編輯中草稿的本機草稿郵件（識別鍵 `d:<id>`）在重算時多一份本機副本（草稿集合，沒有時所有郵件檢視；已讀加草稿；沒有世代與 UID），只在 `MailStore.Recompute.cs` 加入，操作策略讀到的副本中沒有它。被取代的伺服器副本以 `message.is_superseded` 表示（重算維護），不計入成員關係、彙總與討論串內容、不是孤兒。草稿角色的集合換人或被刪除時本機副本跟著重算（`MailStore.Collections.cs` 的掛點）。`ThreadMessage.Draft`（`DraftId?`）標出本機草稿郵件。規格已改為「已提交的草稿也取代伺服器副本」——**目前程式只有編輯中與已捨棄會取代，P07-05b 要補上已提交**。

**Core（`src/MailDesk.Core/Compose/Drafts/IDraftService.cs`）**：`CreateAsync(DraftCreateRequest)`（重複按回覆沿用既有草稿並互轉種類，連按兩下只一份）、`FindReplyDraftAsync(MessageId)`、`GetAsync(DraftId)`（完整編輯狀態）、`SaveAsync(DraftSaveRequest)`（條件式整份保存：Saved、Conflict、NotEditable、InvalidIdentity）、`AddFilesAsync`、`AddPastedImageAsync`、`RemoveAttachmentAsync`、`RetryAttachmentAsync`、`OpenAttachmentAsync`（給 `setImageSources`）、`WaitForAttachmentsAsync`（寄送前的等待，呼叫端以取消設定上限）、`OpenAsync`、`CloseAsync`（關閉時刪除未修改的草稿）、`DiscardAsync`、`UndoDiscardAsync`、`DiscardServerDraftAsync`、`AdoptAsync(MessageId)`、`RecoverAfterCrashAsync()`、`RenderQuoteAsync(DraftId, quoteHtml)`（顯示用 HTML，`cid:` 換成 `data:`）、`RefreshQuoteAsync`、`Watch(DraftId, Action<DraftChangeKinds>)`。

**Infrastructure**：`DraftStore`（實作 `IDraftSubmissionParticipant`；方法都在呼叫端的寫入交易中同步執行）、`DraftReader.ReadState(conn, tx, id)`（寫入交易中傳 `t.Connection`、`t.Transaction`）、`DraftChangeFeed.Publish`（DraftService 以外的寫入者在工作結束前呼叫 `DraftStore.Changes(t).Snapshot()`，提交後再發布）、`DraftComposer`、`DraftAttachmentWorker`（`WhenIdleAsync()`）、`DraftQuoteRenderer`、`ComposeStrings`；註冊 `AddCompose()`（內含 `AddDraftStorage()`，需要先有 `AddMailboxStorage` 與 `AddContentDownloads`）。桌面程式啟動時呼叫一次 `RecoverAfterCrashAsync`，關閉前 `await DraftAttachmentWorker.WhenIdleAsync()`。

**留給第二段（P07-05b）的資料狀態**：「可能有伺服器副本」是 `remote_uid` 不是空的，或 `remote_state` 是 uploading 或 synced；沒有伺服器副本的已捨棄草稿由第一段在 10 秒後刪除，其餘留給第二段。`CompleteSent` 與新信改屬其他帳號時留下捨棄時間為「現在減 10 秒」的墓碑（不必等待、不能復原）；改帳號後新帳號的伺服器記錄清空（等待上傳），舊帳號的副本由墓碑記錄。捨棄伺服器上的草稿建立的墓碑：修訂 0、`remote_state` synced、伺服器副本指向那封郵件（Gmail 另記 X-GM-MSGID）。刪除墓碑的「別人的副本」時只能刪草稿（寄出的郵件也帶同一個 Message-ID）；新信改帳號又改回時，墓碑與編輯中的草稿會共用同一個 Message-ID。

**限制**：每次保存回覆草稿會觸發來源討論串的閱讀區重讀（P07-07、P07-09 要避免打斷內嵌的撰寫檢視）；下載中的附件暫存在記憶體（上限 25 MB）；來源只有純文字時引文 HTML 是空字串，HTML 草稿要改顯示 `quote.text`。
## P07-06 收件者欄位（`36c752b`）

- **Core**（`src/MailDesk.Core/Compose/Recipients/`）：`IRecipientSuggestions.FindAsync(IReadOnlyList<AccountId> accounts, string query, int limit, CancellationToken)` → `RecipientSuggestion(Address, DisplayName, Score, LastSeenAt)`（草稿有身分時傳它的帳號，身分為空時傳所有帳號）；`RecipientMatching.Matches`、`Merge`。
- **Infrastructure**：`HistoryRecipientSuggestions`（包裝 `IRecipientHistoryReader`）、`AddRecipientSuggestions()`（已接上桌面程式）。
- **Presentation**（`src/MailDesk.Presentation/Compose/Recipients/`）：`RecipientFieldsViewModel(IRecipientSuggestions, Action<Exception>? onSuggestionFailure)`——`To`、`Cc`、`Bcc`；`Addresses`（`DraftAddresses`）與 `SetAddresses`（程式設定，不使草稿成為已修改）；`Changed`（`RecipientsChangedEventArgs.Source`：`User`、`Program`）、`FocusRequested`；`IsCcVisible`、`IsBccVisible`、`ShowCcCommand`、`ShowBccCommand`；`Move(token, kind)`；`SuggestionAccounts`；`HasOpenSuggestions`、`CloseSuggestions()`（Esc 用）；`CommitInput()`（保存與寄送前呼叫）。`RecipientFieldViewModel`、`RecipientAutocompleteViewModel`、`RecipientText`（剪貼簿格式 `MailDesk.Recipients`）。
- **DesignSystem**：`RecipientInput`（欄位名稱、標記、輸入框與彈出的建議清單；`IsComposing`、`AccessibleName`）、`RecipientWrapPanel`；`RecipientChip` 加 `EditRequested`、叫用模式、`RecipientProblem.Unsupported`。
- **Desktop**：`src/MailDesk.Desktop/Compose/Recipients/RecipientFieldsView.xaml`（整個欄位宣告為文字輸入；按鍵、組字、貼上、複製、拖曳、右鍵選單）。
- **P07-07 要做的接線**：建立 VM 放進 `RecipientFieldsView`；撰寫檢視根節點 `KeyboardScope.Scope = Compose`；設定 `SuggestionAccounts`；`SetAddresses` 載入、`Changed` 的 `User` 使草稿成為已修改；`compose.showCc`、`compose.showBcc` 呼叫 `ShowCc()`、`ShowBcc()`；保存與寄送前 `CommitInput()`；`IEscapeContext.HasOpenPopup`／`CloseTopmostPopup` 接上 `HasOpenSuggestions`／`CloseSuggestions()`。
- 限制：分詞比對時配接器讀出帳號的全部歷史再篩選；每次輸入查詢一次（過時的結果丟棄）；焦點在標記上時 Ctrl+V 不處理。
## P07-03 編輯器主機與橋接（`5275a21`）

- **Presentation**（`src/MailDesk.Presentation/Compose/Editor/`，不含 WPF）：`IComposeEditor`——`Format`、`IsReady`、`Revision`；`Start(ComposeEditorFormat)`（以新的工作階段重新載入頁面，不重建 WebView2）、`EndDraft()`；`SetDocumentAsync(json)`、`ImportHtmlAsync(html)`、`RunCommandAsync(ComposeEditorCommand)` → `ComposeEditorStatus`（Applied、StaleRevision、Rejected、Composing、TimedOut、PageLost、NotStarted）；`RequestContentAsync()` → `ComposeEditorContentResult`（遇到 `stale-revision` 自動以新修訂重送最多 10 次）；`SetQuoteDisplay(id, html)`、`SetImageSources(IReadOnlyDictionary<cid, ComposeEditorImage>)`、`SetLocked(bool)`、`Focus(ComposeEditorFocusPosition)`；事件 `Ready`（在處理常式中送文件；頁面重新初始化後引文顯示、圖片來源、唯讀狀態由實作重送，ViewModel 只要重送文件）、`PageLost`、`Changed`、`SelectionChanged`、`ContentReported`、`ImagePasted`、`FilesDropped`（路徑）、`FocusLeft`、`ConfirmationRequested`。`ComposeEditorCommand` 的靜態成員與工廠（`ToggleBold`、`SetColor("c3")`、`InsertImage(...)`、`SetSignature`、`ApplyTemplate(json)` 等）；`ComposeEditorImage.FromFile/FromBytes`；`ComposeEditorAppearance.FilterTokens`、`LanguageFor`、`Strings()`；`ComposeEditorConnection`（實作，`Diagnostic` 事件供承載者記錄）。測試替身 `FakeComposeEditor` 在 `tests/MailDesk.Presentation.Tests/Compose/Editor/`。
- **Desktop**（`src/MailDesk.Desktop/Compose/`）：`ComposeEditorHost(...)`、`Attach(WebRegion)` → `ComposeEditorView`（`Editor`、`FocusHandOff`（`Func<方向, bool>`）、`AttachShortcuts(resolver, isModalOverlayOpen, showReason)`、`Dispose()`）；資產 `compose.maildesk.invalid`、圖片 `compose-images.maildesk.invalid/<工作階段>/<代號>`、使用者資料夾 `<設定檔>/webview/compose`；`AddComposeEditorHost()` 已接上桌面程式；`MailDesk.Desktop.csproj` 把 `dist\editor` 帶進輸出的 `web\editor`。
- 主機在每個文件要求之後送一則 `barrier-<序號>` 訊息（編輯器一定以 `unknown-type` 依序拒絕），藉此確定沒有回應的成功；之後若在協定加入明確的確認訊息可以取代。
- 編輯器在文字輸入中自己處理 Ctrl+Z、Ctrl+Y、Ctrl+Shift+Z（Main 在整合時加入，因為按鍵解析把文字輸入中的這些組合交給控制項）。
- 限制：WebView2 1.0.4370.26 沒有設定拼字檢查語言的 API（以 `--lang` 與頁面的 `lang`、`spellcheck` 屬性）；瀏覽器程序結束只引發 `PageLost(BrowserExited)`，要網頁區重新載入才恢復；`Focus()` 的實際取得焦點未測（需要前景）。

## P07-10 MIME 組裝與快照（`e63080e`，`src/MailDesk.Infrastructure/Mime/Composing/`）

- 輸入 `MessageAssembly`（用途 `MessageAssemblyPurpose.Submission`／`DraftCopy`、`MessageSender(DisplayName, Address, ReplyTo?)`、收件者 `DraftAddresses`、主旨、Message-ID、In-Reply-To、References、凍結的時間（含時區位移）、格式、HTML 與純文字、`AssemblyAttachment(FileName, ContentType, AttachmentContent)`（內嵌另設 `ContentId`；內容 `FromStore(ContentHash)`、`FromStream(Func<Stream>)`、`FromBytes`）、草稿修訂）。
- `IMessageAssembler`：`Assemble(MessageAssembly, ct)` → `AssembledMessage(byte[] Bytes, string MessageId, SubmissionEnvelope? Envelope)`（同步，可以在寫入交易中呼叫）；`AssembleToStoreAsync(...)` → `StoredAssembledMessage(ContentHash Content, long Size, string MessageId, SubmissionEnvelope? Envelope)`（可直接填進 P07-11 的 `NewSubmission`）。失敗：`ArgumentException`（Message-ID 空、快照沒有收件者、草稿副本修訂不大於 0）、`MessageAssemblyException`（`AttachmentContentMissing`、`NotCanonical`）。`AddMessageAssembly()` 已接上桌面程式。
- `DraftAssemblyReader.Read(conn, tx, DraftId, purpose, date)` → `MessageAssembly?`：在呼叫端的交易中由草稿建立輸入（寄送快照要求身分屬於帳號、附件都就緒，否則 `InvalidOperationException`；草稿副本沒有身分時以帳號身分為 From、略過未就緒的附件）。
- `CanonicalMime.IsCanonical(bytes, out problem)`、`CreateFormatOptions()`；`MessageAssembler.DraftRevisionHeader`。
- 凍結的寫法（給 P07-15）：先讀取 → 組裝並寫入內容檔案區（非同步）→ 在寫入交易中以草稿修訂為條件建立寄送；失敗留下的內容檔案由清理回收。Message-ID 換網域（規格 8.3 第 3 點）由凍結的一方以 `with { MessageId = … }` 處理。`LocalDomain` 常數在 P07-12。
- 細節：HTML 部分是編輯器的片段（不包成完整文件）；`multipart/related` 帶 `type="text/html"`；空主旨仍寫 Subject；To 空時省略；文字類附件也用 base64；`message/rfc822` 用 base64（已寫入規格）。記憶體峰值約為快照大小的 3 ～ 4 倍。
## P07-14 本機排程（`04f8724`）

- **Core**（`MailDesk.Core.Scheduling`）：`ScheduleState`（Pending、Fired、Missed、Cancelled）、`ScheduleEntry(Id, Kind, OwnerId, DueAt, State, CreatedAt, FiredAt)`、`IScheduleReader.ListAsync(kind, ownerId)`（依建立順序，最後一個是最新的）、`ILocalScheduler.Reevaluate()`（只排入工作，可在介面執行緒呼叫；桌面程式已在睡眠恢復與系統時間改變時呼叫）。
- **Infrastructure**（`MailDesk.Infrastructure.Scheduling`）：`ScheduleStore`——交易版本 `Create(t, kind, ownerId, dueAt)`、`Cancel(t, kind, ownerId)`（回傳 0 表示已觸發或錯過、取消失敗）、`Reschedule(t, kind, ownerId, dueAt)`，與自己開交易的 `CreateAsync`、`CancelAsync`、`RescheduleAsync`；每個交易引發一次 `Written`，服務在交易結束後重新評估。`ScheduleService`（`ILocalScheduler`、`IHostedService`；`MissedTolerance` 60 秒、`RetryDelay` 1 分鐘、`Retention` 7 天；`WhenIdleAsync()`、`PurgeFinishedAsync`）；`StorageScheduleReader`；`AddScheduling()`（已接上；容器中有 `ISubmissionReader` 時訂閱 `Changed` 以重新評估寄送直接寫入的排程）。
- 處理常式擲例外時整個交易回復、那一個排程 1 分鐘後再評估（因此通常會成為已錯過）；沒有處理常式的種類只記錄一次錯誤、本次執行期間不再評估。
- 新的排程種類（Phase 9 的稍後處理、提醒）：實作 `IScheduleHandler`、以 `ScheduleStore` 建立與取消。
- 已知：錯過的排程 7 天後清理，待寄匣的 `OutboxEntry.Schedule` 屆時變空（P07-16 顯示時要能處理）；P07-11 仍以 SQL 直接寫排程（之後可改用 `ScheduleStore`）。
## P07-12 SMTP 傳輸與寄送工作者（`5ac7800`，`src/MailDesk.Infrastructure/Sending/Transport/`）

- `ISubmissionTransport.SubmitAsync(SubmissionTicket, AccountConnectionSettings, ct)` → `SubmissionResult`（失敗都以結果回傳；只有應用程式關閉時的取消擲出 `OperationCanceledException`，寄送留在提交中）；`SmtpSubmissionTransport`；`SmtpSubmissionClassifier`（`Classify(Exception, contentStarted, recipientReplies)`、`Accepted`、`TooLarge`、`Redact`、`StatusCode`、`EnhancedCode`；錯誤原因常數 `Size`、`MailFrom`、`RcptTo`、`Data`、`MessageData`、`Unexpected`——P07-15、P07-16 要對應介面文字）。
- `SendingWorker`（主機服務；啟動先 `RecoverInterruptedAsync`；同帳號依序、不同帳號平行；網路不可用、帳號需要重新授權／需要設定／停用時不開始；驗證被拒 30 秒與 120 秒後各重試一次，第三次回報帳號狀態；`ShutdownGrace` 10 秒）。`AddSmtpSending()` 已接上（在同步之後登錄，所以先於同步停止）。
- 同步執行者新增 `OutgoingAuthenticationFailed`（`IAccountSyncActor`、`AccountSyncActor`、`MailSyncSupervisor`；走同步自己遇到驗證失敗的同一條路徑）。
- `Protocols/Smtp`：`SmtpSession.MaxSize`、`SendAsync(FormatOptions, SmtpSendRequest, ct)`；`SmtpConnector.LocalDomain` 改為 public（`[127.0.0.1]`）。
- `RejectedRecipient.Message` 寫入前已去掉位址（文件註解待更新）。
## P07-07 撰寫介面（`e660db1`）

- **Core**：`IIdentityDirectory.ListAsync(ct)`（啟用中帳號的所有身分，依帳號再依身分排序；實作 `StorageIdentityDirectory`、`AddIdentityDirectory()`）；`ISignatureSource.GetAsync(SignatureId, ct) → SignatureContent?`（**留給 P07-08 實作**；沒有實作時換身分不插入新簽名，只在新身分沒有預設簽名時移除舊的）。
- **Presentation**（`src/MailDesk.Presentation/Compose/`）：`ComposeViewModel(DraftId, ComposeServices)`——`LoadAsync`、`AttachEditor`／`DetachEditor`、`SaveNowAsync`、`CloseAsync`、`DiscardAsync`、`ReloadAfterConversionAsync`；`SelectedIdentity`、`IdentityOptions`、`IsIdentityRequired`、`Subject`、`IsSubjectVisible`、`Toolbar`、`Attachments`、`LocalStatusText`、`ServerStatusText`、`Notice`、`WindowTitle`、`IsInline`、`Confirmations`；事件 `FocusRequested`、`LinkRequested`、`Closed`；`RunFormatAsync(commandId)`、`SetLocked`、附件與圖片的加入。`ComposeLauncher : IComposeLauncher`（所有開啟中檢視的擁有者：`Active`、`Inline`、`Activated(vm)`、`PopOutAsync(vm)`、`DiscardAsync(vm)`（10 秒復原））。`IComposeHost`（桌面實作）。`ComposeCommands`（`Bind(registry)`、`FindUnavailableReason`、`Send`、`FindSendUnavailableReason`）。**寄送的介面**：`IComposeSendHandler.SendAsync(ComposeViewModel, ComposeSendAction, ct) → bool`（P07-15 實作；沒有時寄送不可用，原因「寄送功能尚未提供」）。`IComposeFilePicker`、`ComposePreferences`（設定檔 `compose` 區段：`ReplyInNewWindow`、`Format`、`DefaultIdentity`）。
- **Desktop**：`ComposeView`、`ComposeWindow`、`ComposeShell`、`ComposeEscapeContext`；`AddComposeInterface()`（同時註冊 `IComposeLauncher`；已接上）。`MainWindow` 的閱讀區包成 `ReadingArea`，下方是內嵌撰寫區（`Border`，沒有輔助介面）與分隔線；關閉主視窗前保存並關閉所有撰寫檢視。
- 命令：`message.reply`／`replyAll`／`forward`／`resend`、`mail.forwardAsAttachment`、`compose.*`、`format.*`，分類「撰寫」「格式」；撰寫作用域的預設綁定；清單右鍵選單加入回覆、全部回覆、轉寄（`MailMenus.cs`）。`compose.insertTemplate` 目前不可用（P07-08）。
- 端對端：`tests/MailDesk.E2E.Tests/Compose/ComposeJourneyTests.cs` 的 C01（內嵌回覆的建立、編輯、關閉、重開）、C02（新信的獨立視窗）、C03（明確執行：Tab 與 Shift+Tab）在整合時由 Main 執行並通過。
- 限制：純文字草稿換身分不替換簽名；建立時沒取得的引文還沒有「重試加入」的介面；附件加入中只顯示不確定的進度；內嵌撰寫區的高度沒有保存；閱讀區郵件卡片「更多」選單的逐封回覆與轉寄留給 P07-09。
## P07-05b 草稿與伺服器的同步（`516b361`）

- **寄出類工作的掛點**（`MailDesk.Infrastructure.Sync.Outbound`，P07-13 沿用）：`IOutboundWorkSource { int Order; IAccountOutboundWork Create(AccountId, IOutboundWorkHost); }`（以相依注入登錄，每個執行者為自己的帳號建立一個工作、結束時釋放）；`OutboundWorkOrder.DraftSync = 100`、`OutboundWorkOrder.SentCopy = 200`；`IOutboundWorkHost.Wake()`（任何執行緒；沒連上時留到恢復連線）；`IAccountOutboundWork : IDisposable`——`RunAsync(IOutboundSession, ct)` → 下一次到期時間、`FolderSynced(FolderId)`（擲出的 `MailErrorException` 當作帳號層級的失敗）；`IOutboundSession`——`Account`、`Capabilities`、`UsesLabels`、`Folders`、`FolderById`、`FolderByRole`、`CommandAsync<T>(Func<ImapSession, ct, Task<T>>)`（沿用執行者的失敗語意）、`SelectAsync(path)`、`SyncFolderAsync(FolderId)`、`ListFoldersAsync()`。`IAccountSyncActor.WakeOutbound()`、`MailSyncSupervisor.WakeOutbound(AccountId)`。
- **IMAP**（`ImapSession.Outbound.cs`）：`AppendAsync(path, bytes, flags)` → `AppendedCopy?`（沒有 APPENDUID 時 null）、`SearchMessageIdAsync(messageId)`（子字串比對，要再核對）、`FetchCopiesAsync(uids, headers)`（ENVELOPE、指定標頭，Gmail 另有 X-GM-MSGID）、`SearchGmailMessageIdAsync`、`FetchGmailMessageIdsAsync`；`ImapOperation.Append`。
- **草稿同步**（`MailDesk.Infrastructure.Compose.Sync`）：`AddDraftSync()`（已接上）。儲存 `DraftSyncStore`、規則 `DraftSyncRules`（重試 1、5、15 分鐘，之後每小時）。只送 `UID STORE +FLAGS.SILENT (\Deleted)` 加 `UID EXPUNGE`，只刪草稿資料夾（Gmail 的草稿標籤信箱）中的副本；APPEND 前先寫入上傳中。`0006` 加 `remote_deleted_at`。
- 規則上的補充：衝突時若原本記錄的副本也不見了，同一個交易清除記錄、之後重新上傳；被取代的上一份副本交給立即到期的墓碑刪除，10 分鐘後已確認狀態仍看得到時再刪一次。
- 限制：UIDVALIDITY 改變時自己的舊副本會被當成別人的副本（已同步而關閉的草稿採用它；開啟中會多出一份衝突副本）；Gmail 的刪除語意只有重播測試，P07-17 以真實帳號驗證；`remote_error_category`／`remote_error_reason` 是 `MailErrorCategory`／`MailErrorReason` 或組裝失敗的原因（介面要對應文字）；`Watch` 的訂閱者在關閉時會收到 `DraftChangeKinds.None`。

## P07-09 閱讀區的草稿卡片與逐封命令（`f70353a`；回歸修正 `9d71453`）

- 閱讀頁協定：頁面訊息 `cardFocused { messageId | null }`、`cardAction { messageId, action }`（`reply`、`replyAll`、`forward`、`more`、`continueDraft`、`discardDraft`）；卡片欄位 `conflict`、`actions`（上限 6）。
- `ReadingViewModel`：`MessageCommands`、`DraftActions`、`FocusedMessage`、`SetFocusedMessage`（同時寫入 `WorkspaceContext.SetFocusedMessage`）、`RefreshCardActions()`、`CardActionAsync`；`IReadingMessageCommands`、`ReadingMessageCommandIds`（已改用 `CommandIds` 的常數）。
- `Presentation/Drafts/DraftActions`（`OpenAsync`、`ContinueServerDraftAsync`、`DiscardAsync`、`DiscardServerDraftAsync`（10 秒復原）、`FindConflictAsync`）、`DraftRecoveryNotice.CheckAsync`（啟動時已接上）。
- `ThreadSummary.HasConflictDraft`、`MailRow` 的「衝突的版本」標籤。
- 已知：帳號沒有草稿資料夾時草稿不在草稿檢視也不計數（兩者一致，規格 7.7 第 3 點待決定）；獨立閱讀視窗沒有接上卡片動作。
- **回歸**（Main 在整合後的啟動煙霧測試發現）：`ComposeCommands` 的回覆事實只記一封郵件，多張卡片互相擠掉而不停讀取、凍住介面；改為逐封快取（上限 256）並加回歸測試。

## P07-15 寄送（`72aa0f8`）

- **Core**（`src/MailDesk.Core/Sending/Freezing/ISendFreezer.cs`）：`PrepareAsync(DraftId, userText, unfilledVariables)` → `SendPreparation?`（`Draft`、`Revision`、`Check`、`HasPendingAttachments`、`Addresses`）、`WaitForAttachmentsAsync(DraftId)` → `bool`（上限 20 秒）、`FreezeAsync(SendFreezeRequest(Draft, ExpectedRevision) { Action, Countdown, SendAt })` → `SendFreezeResult`（`SendFreezeStatus`：Frozen、DraftNotEditable、DraftChanged、IdentityUnavailable、NoRecipients、AttachmentsNotReady、AttachmentContentMissing、SendTimeInPast）。
- **Infrastructure**：`SendFreezer`（讀取 → 組裝寫入快照 → 寫入交易中確認修訂、附件、身分不變再 `SubmissionStore.Create`；換網域時 `DraftStore.ReplaceMessageId`）、`AddSendFreezing()`（已接上）。
- **Presentation**（`src/MailDesk.Presentation/Sending/`）：`SendCoordinator`（`IComposeSendHandler` 的實作）、`SendLaterPickerViewModel`、`ISendLaterPresenter`、`SendingPreferences`（`sending.undoSeconds`：0、5、10、20、30）、**`SendingText`**（`AttentionReason(reason)`、`ErrorReason(string?)`、`RecipientSummary(...)`——P07-16 直接沿用）、`SendingStrings`。
- **Desktop**：`SendLaterWindow`、`SendLaterPresenter`、`AddSendingInterface()`（已接上）。回饋服務的 `Countdown` 加 `Close()`、`CountdownOutcome.Closed`、`CountdownOptions`；`MainWindow` 的倒數按鈕接上立即執行、剩餘秒數更新。`ComposeViewModel` 加 `RequestFocus(target)`、`ShowNotice(string?)` 與焦點目標 `Identity`、`Attachments`。
- 端對端 `SendJourneyTests` 的 S01（回覆經測試 SMTP 寄出）、S02（倒數中取消回到草稿）、S03（延後寄送；目前直接查資料庫，P07-16 之後改查待寄匣）由 Main 執行並通過。
- 已知：阻擋對話框多一顆取消按鈕（`DialogHost` 一律顯示）；警告對話框的主要按鈕是破壞性樣式（為了預設取消）；倒數通知與其他短暫通知共用位置，可能被擠掉；`ScriptedSmtpServer` 不轉交到收件匣。
## P07-13 寄件副本、核對與送出後的處理（`d5f80ba`）

- **Core**：`SentCopyRules`（`Decide(SentCopyState, SentCopyEvent, failures)`、`RetryDelay(n)`、`MaxRetries` 3、`DuplicateWindow` 10 分鐘）；`ISentCopyCommands`（`ReconcileAsync(SubmissionId)`：只在結果待確認時允許，記下要求、連線時尋找；`RetryCopyAsync(SubmissionId)`：只在寄件副本失敗時允許）回傳 `SubmissionCommandResult`；`OutboxEntry.Reconciliation`（`SubmissionReconciliation(ReconciliationState Requested|NotFound, CheckedAt)`）。策略表新增 `MailActionKind.MarkAnswered`、`MarkForwarded`（指定單一郵件）；`CopyFacts.Answered`、`Forwarded`。
- **Infrastructure**：`Sending/SentCopy/`（`SentCopyStore`、`SentCopyCommands`、`SentCopyWorkSource`（`Order = SentCopy`）、`SentCopyWork`、`SentCopyReasons`：`NoSentFolder`、`SnapshotMissing`、`NotSavedByServer`）、`AddSentCopy()`（已接上）；`Sending/PostSend/PostSendProcessor`；`ImapSession.StoreKeywordAsync`、`ForwardedKeyword`；`MailOperations` 公開交易版本的 `Perform`。`0007` 加 `reconcile_state`、`reconciled_at`。
- 介面要對應的原因：`SentCopyReasons` 與 `MailErrorReason` 的名稱。

## P07-08 寄件身分、簽名與範本（`dce5eed`）

- **Core**：`IIdentityManager`（`ListAsync`、`AddAsync(AccountId, IdentityEdit)`、`UpdateAsync`、`DeleteAsync`、`Changed`；`IdentityChangeResult`）、`IdentityRules`；`ISignatureLibrary`（CRUD、`ReadImageAsync`、`CopyImagesToDraftAsync`（不使草稿成為已修改））；`ITemplateLibrary`（同上，複製圖片使草稿成為已修改）；`TemplateDocument`、`TemplateRules`。
- **Infrastructure**：`StorageIdentityManager`（身分改變時同一個交易重算帳號所有討論串）、`StorageSignatureLibrary`（也實作 `ISignatureSource`）、`StorageTemplateLibrary`、`ComposeAssetStore`、`ComposeAssetContentSource`；`AddIdentityManagement()`、`AddSignatureLibrary()`、`AddTemplateLibrary()`（已接上）。`MailRules.Summarize` 改收 `MyAddresses`；`MailStore.RecomputeAccountThreads(t, account)`。`DraftComposer` 插入預設簽名時一併複製它的圖片。
- **Presentation／Desktop**：`ComposeViewModel` 的簽名選單、插入範本、從草稿建立範本；`compose.insertTemplate` 接上；`ComposeManagementViewModel`（三頁）、`IComposeManagementLauncher.Open(page, account?, draft?, createTemplateFromDraft)`、`ComposeManagementWindow`、`AddComposeManagementInterface()`（已接上）；撰寫的「更多」選單與帳號右鍵選單的「管理…」。
- 決定：換寄件者是使用者的修改（使草稿成為已修改），簽名的替換本身不另外標記（規格 7.3 第 1 點、7.12 第 2 點）。
- 已知：管理視窗的編輯器沒有接命令系統（快捷鍵無效）；純文字草稿沒有簽名選單；刪除別名後草稿的伺服器副本要等下次編輯才更新 From；端對端 M01、M02 在整合後失敗（管理視窗沒有出現），交回 P07-08 除錯中。