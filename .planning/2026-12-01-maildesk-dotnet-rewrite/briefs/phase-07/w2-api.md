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
