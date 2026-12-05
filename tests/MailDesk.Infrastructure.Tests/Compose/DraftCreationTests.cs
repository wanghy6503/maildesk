using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Compose;

/// <summary>
/// 經協調服務建立每一種草稿：欄位以推導規則為準、來源內文先下載並以內容管線消毒成引文、附件與內嵌資源的複製
/// （含以附件轉寄的原始郵件與離線時的失敗）、簽名、重複按回覆只得到一份，以及採用伺服器上的草稿。
/// </summary>
public sealed class DraftCreationTests : IAsyncDisposable
{
    private const string SourceHtml = "<p>Original <b>text</b><img src=\"cid:logo@example.net\" alt=\"logo\"><script>alert(1)</script></p>";

    private readonly ComposeFixture _fixture = new();

    private static CancellationToken Token => ComposeFixture.Token;

    private DraftService Service => _fixture.Service;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task A_new_message_takes_the_account_identity_of_the_viewed_account_and_a_Message_ID_of_its_domain()
    {
        await _fixture.AccountAsync("me@example.com");
        ComposeAccount second = await _fixture.AccountAsync("other@example.org");

        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html) { ViewAccount = second.Id }, Token);

        DraftEditState state = (await Service.GetAsync(result.Draft!.Value, Token))!;
        Assert.Equal(DraftCreateStatus.Created, result.Status);
        Assert.Equal((second.Id, second.Identity, DraftKind.New, DraftState.Editing), (state.Account, state.Identity, state.Kind, state.State));
        Assert.Matches("^<[a-z2-7]{26}@example\\.org>$", state.MessageIdHeader);
        Assert.Equal((1L, true, ComposeFocus.Recipients, true), (state.Revision, state.IsPristine, state.InitialFocus, state.ShowSubject));
        Assert.Contains("\"paragraph\"", state.Document, StringComparison.Ordinal);
        Assert.NotNull(state.LocalMessage);
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT thread_count FROM folder WHERE id = @id", new { id = second.Drafts.Value }));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_new_message_with_several_accounts_and_no_view_account_has_no_identity_and_belongs_to_the_first_account()
    {
        ComposeAccount first = await _fixture.AccountAsync("me@example.com");
        await _fixture.AccountAsync("other@example.org");

        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token);

        DraftEditState state = (await Service.GetAsync(result.Draft!.Value, Token))!;
        Assert.Null(state.Identity);
        Assert.Equal(first.Id, state.Account);
        Assert.EndsWith("@example.com>", state.MessageIdHeader, StringComparison.Ordinal);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Without_any_account_no_draft_is_created()
    {
        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token);

        Assert.Equal(new DraftCreateResult(DraftCreateStatus.NoAccount, null), result);
    }

    [Fact]
    public async Task A_mailto_request_fills_the_recipients_the_subject_and_the_body()
    {
        await _fixture.AccountAsync();
        Assert.True(Mailto.TryParse("mailto:bob@example.org?cc=carol@example.net&subject=Lunch&body=Hi%0Athere", out MailtoMessage? mailto));

        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html) { Mailto = mailto }, Token);

        DraftEditState state = (await Service.GetAsync(result.Draft!.Value, Token))!;
        Assert.Equal(["bob@example.org"], state.Addresses.To.Select(a => a.Address));
        Assert.Equal(["carol@example.net"], state.Addresses.Cc.Select(a => a.Address));
        Assert.Equal(("Lunch", ComposeFocus.Body), (state.Subject, state.InitialFocus));
        Assert.Contains("\"there\"", state.Document, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reply_downloads_and_sanitizes_the_quote_joins_the_source_thread_and_copies_the_quoted_inline_image()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage source = await _fixture.ReceivedAsync(account, SourceHtml);

        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.Reply, DraftFormat.Html) { Source = source.Id }, Token);
        await Service.WaitForAttachmentsAsync(result.Draft!.Value, Token);

        DraftEditState state = (await Service.GetAsync(result.Draft.Value, Token))!;
        Assert.Equal((DraftKind.Reply, account.Identity, "Re: Quarterly report"), (state.Kind, state.Identity, state.Subject));
        Assert.Equal(["alice@example.net"], state.Addresses.To.Select(a => a.Address));
        Assert.Equal((false, ComposeFocus.Body, source.Thread, source.Id), (state.ShowSubject, state.InitialFocus, state.Thread, state.Source));
        Dictionary<string, string> quote = EditorDocument.Attributes(state.Document, "quote")!;
        Assert.Equal("2026年12月1日 上午 8:00 Alice Chen <alice@example.net> 寫道：", quote["attribution"]);
        Assert.Equal(("<source1@example.net>", "reply", "true"), (quote["sourceMessageId"], quote["kind"], quote["collapsed"]));
        Assert.Contains("cid:logo@example.net", quote["html"], StringComparison.Ordinal);
        Assert.Contains("<b>text</b>", quote["html"], StringComparison.Ordinal);
        Assert.DoesNotContain("script", quote["html"], StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Original text", quote["text"]);
        Assert.Equal(("source1@example.net", "[\"root@example.net\",\"source1@example.net\"]"), DraftHeaders(result.Draft.Value));

        DraftAttachment logo = Assert.Single(state.Attachments);
        Assert.Equal(("logo@example.net", DraftAttachmentState.Ready, (long)ComposeFixture.Png.Length), (logo.ContentId, logo.State, logo.Size));
        Assert.Equal(2L, _fixture.Scalar<long>("SELECT message_count FROM thread WHERE id = @id", new { id = source.Thread.Value }));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_reply_while_offline_has_only_the_attribution_and_the_quote_can_be_retried_later()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage source = await _fixture.ReceivedAsync(account, SourceHtml);
        _fixture.Server.Online = false;

        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.Reply, DraftFormat.Html) { Source = source.Id }, Token);

        DraftEditState offline = (await Service.GetAsync(result.Draft!.Value, Token))!;
        Dictionary<string, string> unavailable = EditorDocument.Attributes(offline.Document, "quote")!;
        Assert.EndsWith("寫道：", unavailable["attribution"], StringComparison.Ordinal);
        Assert.Equal((string.Empty, string.Empty), (unavailable["html"], unavailable["text"]));
        Assert.Empty(offline.Attachments);
        Assert.Null(await Service.RefreshQuoteAsync(result.Draft.Value, Token));

        _fixture.Server.Online = true;
        DraftQuote? quote = await Service.RefreshQuoteAsync(result.Draft.Value, Token);
        await Service.WaitForAttachmentsAsync(result.Draft.Value, Token);

        Assert.NotNull(quote);
        Assert.True(quote.IsContentAvailable);
        Assert.Contains("cid:logo@example.net", quote.Html, StringComparison.Ordinal);
        Assert.Contains("Alice Chen", quote.Attribution, StringComparison.Ordinal);
        DraftAttachment logo = Assert.Single((await Service.GetAsync(result.Draft.Value, Token))!.Attachments);
        Assert.Equal(("logo@example.net", DraftAttachmentState.Ready), (logo.ContentId, logo.State));
    }

    [Fact]
    public async Task Replying_again_reuses_the_reply_draft_and_converts_it_to_reply_all()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage source = await _fixture.ReceivedAsync(account, SourceHtml, cc: "carol@example.net");

        Task<DraftCreateResult> first = Service.CreateAsync(new DraftCreateRequest(DraftKind.Reply, DraftFormat.Html) { Source = source.Id }, Token);
        Task<DraftCreateResult> second = Service.CreateAsync(new DraftCreateRequest(DraftKind.Reply, DraftFormat.Html) { Source = source.Id }, Token);
        DraftCreateResult[] replies = await Task.WhenAll(first, second);
        DraftCreateResult all = await Service.CreateAsync(new DraftCreateRequest(DraftKind.ReplyAll, DraftFormat.Html) { Source = source.Id }, Token);

        Assert.Equal(replies[0].Draft, replies[1].Draft);
        Assert.Equal((DraftCreateStatus.Reused, replies[0].Draft), (all.Status, all.Draft));
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT count(*) FROM draft"));
        DraftEditState state = (await Service.GetAsync(all.Draft!.Value, Token))!;
        Assert.Equal(DraftKind.ReplyAll, state.Kind);
        Assert.Equal(["bob@example.org", "carol@example.net"], state.Addresses.Cc.Select(a => a.Address));
        Assert.Equal(all.Draft, await Service.FindReplyDraftAsync(source.Id, Token));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_forward_has_a_forward_header_and_copies_the_attachments_and_the_quoted_inline_image()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage source = await _fixture.ReceivedAsync(account, SourceHtml);

        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.Forward, DraftFormat.Html) { Source = source.Id }, Token);
        await Service.WaitForAttachmentsAsync(result.Draft!.Value, Token);

        DraftEditState state = (await Service.GetAsync(result.Draft.Value, Token))!;
        Assert.Equal(("Fwd: Quarterly report", ComposeFocus.Recipients), (state.Subject, state.InitialFocus));
        Assert.Equal("---------- 轉寄的郵件 ----------", EditorDocument.Attributes(state.Document, "forwardHeader")!["title"]);
        Assert.Equal(("forward", "false"), (EditorDocument.Attributes(state.Document, "quote")!["kind"], EditorDocument.Attributes(state.Document, "quote")!["collapsed"]));
        Assert.Equal(source.Thread, state.Thread);
        Assert.Equal<(string?, string)>((null, "[\"root@example.net\",\"source1@example.net\"]"), DraftHeaders(result.Draft.Value));
        Assert.Equal(["report.pdf", "logo.png"], state.Attachments.Select(a => a.FileName));
        Assert.All(state.Attachments, attachment => Assert.Equal(DraftAttachmentState.Ready, attachment.State));
        Assert.Equal(new string?[] { null, "logo@example.net" }, state.Attachments.Select(a => a.ContentId));

        DraftAttachmentContent? pdf = await Service.OpenAttachmentAsync(result.Draft.Value, state.Attachments[0].Id, Token);
        Assert.NotNull(pdf);
        await using (pdf.Content)
        {
            using var reader = new StreamReader(pdf.Content);
            Assert.Equal("%PDF", await reader.ReadToEndAsync(Token));
        }
    }

    [Fact]
    public async Task Forwarding_as_an_attachment_copies_the_original_message_and_fails_while_offline_until_retried()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage online = await _fixture.ReceivedAsync(account, SourceHtml, uid: 1);
        StoredMessage offline = await _fixture.ReceivedAsync(account, SourceHtml, uid: 2, subject: string.Empty);

        DraftCreateResult attached = await Service.CreateAsync(new DraftCreateRequest(DraftKind.ForwardAsAttachment, DraftFormat.Html) { Source = online.Id }, Token);
        await Service.WaitForAttachmentsAsync(attached.Draft!.Value, Token);
        _fixture.Server.Online = false;
        DraftCreateResult failed = await Service.CreateAsync(new DraftCreateRequest(DraftKind.ForwardAsAttachment, DraftFormat.Html) { Source = offline.Id }, Token);
        await Service.WaitForAttachmentsAsync(failed.Draft!.Value, Token);

        DraftAttachment original = Assert.Single((await Service.GetAsync(attached.Draft.Value, Token))!.Attachments);
        Assert.Equal(("Quarterly report.eml", "message/rfc822", DraftAttachmentState.Ready), (original.FileName, original.ContentType, original.State));
        DraftAttachment missing = Assert.Single((await Service.GetAsync(failed.Draft.Value, Token))!.Attachments);
        Assert.Equal(("無主旨.eml", DraftAttachmentState.Failed, DraftAttachmentFailure.SourceUnavailable, true), (missing.FileName, missing.State, missing.Failure, missing.CanRetry));
        Assert.DoesNotContain("寫道：", (await Service.GetAsync(failed.Draft.Value, Token))!.Document, StringComparison.Ordinal);

        _fixture.Server.Online = true;
        Assert.True(await Service.RetryAttachmentAsync(failed.Draft.Value, missing.Id, Token));
        await Service.WaitForAttachmentsAsync(failed.Draft.Value, Token);

        Assert.Equal(DraftAttachmentState.Ready, Assert.Single((await Service.GetAsync(failed.Draft.Value, Token))!.Attachments).State);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_resend_imports_the_source_body_into_a_new_thread_with_the_source_recipients_and_no_signature()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        await _fixture.SignatureAsync(account.Identity, "<p>Signature HTML</p>", "Signature text");
        StoredMessage source = await _fixture.ReceivedAsync(account, SourceHtml);

        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.Resend, DraftFormat.Html) { Source = source.Id }, Token);
        await Service.WaitForAttachmentsAsync(result.Draft!.Value, Token);

        DraftEditState state = (await Service.GetAsync(result.Draft.Value, Token))!;
        Assert.Equal(("Quarterly report", DraftKind.Resend), (state.Subject, state.Kind));
        Assert.Equal(["me@example.com", "bob@example.org"], state.Addresses.To.Select(a => a.Address));
        Assert.NotEqual(source.Thread, state.Thread);
        Assert.Contains("Original", state.ImportHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("script", state.ImportHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Signature", state.Document, StringComparison.Ordinal);
        Assert.Equal(["report.pdf", "logo.png"], state.Attachments.Select(a => a.FileName));
    }

    [Fact]
    public async Task The_default_signature_of_the_identity_is_in_the_initial_document()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        SignatureId signature = await _fixture.SignatureAsync(account.Identity, "<p>Signature HTML</p>", "Signature text");

        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token);

        string document = (await Service.GetAsync(result.Draft!.Value, Token))!.Document!;
        Assert.Contains("\"signature\"", document, StringComparison.Ordinal);
        Assert.Contains($"\"id\":\"{signature.Value}\"", document, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plain_text_reply_quotes_the_text_of_an_html_only_source()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage source = await _fixture.ReceivedAsync(account, "<div>First line<br>Second line</div><p>Next paragraph</p><style>p{color:red}</style>");

        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.Reply, DraftFormat.Plain) { Source = source.Id }, Token);

        List<string> lines = EditorDocument.Paragraphs((await Service.GetAsync(result.Draft!.Value, Token))!.Document);
        int start = lines.FindIndex(line => line.EndsWith("寫道：", StringComparison.Ordinal));
        Assert.Equal(["> First line", "> Second line", ">", "> Next paragraph"], lines.Skip(start + 1));
        Assert.DoesNotContain(lines, line => line.Contains("color", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_missing_source_creates_no_draft()
    {
        ComposeAccount account = await _fixture.AccountAsync();

        DraftCreateResult result = await Service.CreateAsync(new DraftCreateRequest(DraftKind.Reply, DraftFormat.Html) { Source = new MessageId(12345) }, Token);
        DraftCreateResult local = await Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token);
        MessageId localMessage = (await Service.GetAsync(local.Draft!.Value, Token))!.LocalMessage!.Value;
        DraftCreateResult replyToDraft = await Service.CreateAsync(new DraftCreateRequest(DraftKind.Forward, DraftFormat.Html) { Source = localMessage }, Token);

        Assert.Equal(DraftCreateStatus.SourceNotFound, result.Status);
        Assert.Equal(DraftCreateStatus.SourceNotFound, replyToDraft.Status);
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT count(*) FROM draft WHERE account_id = @id", new { id = account.Id.Value }));
    }

    [Fact]
    public async Task Adopting_a_server_draft_imports_it_and_records_it_as_the_server_copy()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage server = await ServerDraftAsync(account, "<p>Draft from another client</p>");

        DraftAdoptResult adopted = await Service.AdoptAsync(server.Id, Token);
        await Service.WaitForAttachmentsAsync(adopted.Draft!.Value, Token);
        DraftAdoptResult again = await Service.AdoptAsync(server.Id, Token);

        Assert.Equal(DraftAdoptStatus.Created, adopted.Status);
        Assert.Equal((DraftAdoptStatus.AlreadyLocal, adopted.Draft), (again.Status, again.Draft));
        DraftEditState state = (await Service.GetAsync(adopted.Draft.Value, Token))!;
        Assert.Equal(("<other-client@example.com>", "Planning", DraftKind.New), (state.MessageIdHeader, state.Subject, state.Kind));
        Assert.Equal(["bob@example.org"], state.Addresses.To.Select(a => a.Address));
        Assert.Equal(account.Identity, state.Identity);
        Assert.Null(state.Document);
        Assert.Contains("Draft from another client", state.ImportHtml, StringComparison.Ordinal);
        Assert.Equal((DraftServerState.Synced, true), (state.Server.State, state.IsPristine));
        Assert.Equal(DraftAttachmentState.Ready, Assert.Single(state.Attachments).State);
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT is_superseded FROM message WHERE id = @id", new { id = server.Id.Value }));
        Assert.Equal(77L, _fixture.Scalar<long>("SELECT remote_uid FROM draft WHERE id = @id", new { id = adopted.Draft.Value.Value }));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_server_draft_whose_content_cannot_be_downloaded_is_not_adopted()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage server = await ServerDraftAsync(account, "<p>Draft</p>");
        _fixture.Server.Online = false;

        DraftAdoptResult result = await Service.AdoptAsync(server.Id, Token);
        DraftAdoptResult notADraft = await Service.AdoptAsync((await _fixture.ReceivedAsync(account, "<p>x</p>", uid: 9)).Id, Token);

        Assert.Equal(new DraftAdoptResult(DraftAdoptStatus.ContentUnavailable, null), result);
        Assert.Equal(DraftAdoptStatus.NotAdoptable, notADraft.Status);
        Assert.Equal(0L, _fixture.Scalar<long>("SELECT count(*) FROM draft"));
    }

    /// <summary>另一個用戶端放在草稿資料夾的草稿：HTML 內文與一個附件，內容還在伺服器上。</summary>
    private async Task<StoredMessage> ServerDraftAsync(ComposeAccount account, string html)
    {
        StoredMessage stored = await _fixture.WriteAsync(t =>
        {
            var message = new IncomingMessage
            {
                MessageIdHeader = "<other-client@example.com>",
                Subject = "Planning",
                Addresses = new MessageAddresses { From = [new EmailAddress(null, account.Address)], To = [new EmailAddress(null, "bob@example.org")] },
                Date = ComposeFixture.Start,
                ReceivedAt = ComposeFixture.Start,
                Parts =
                [
                    new MessagePart("1", "text/html", PartRole.Body) { Charset = "utf-8" },
                    new MessagePart("2", "text/plain", PartRole.Attachment) { FileName = "notes.txt", Size = 5 },
                ],
            };
            StoredMessage written = _fixture.Store.WriteMessage(t, account.Id, message);
            _fixture.Store.UpsertPlacement(t, written.Id, account.Drafts, 1, 77, PlacementFlagSet.Seen | PlacementFlagSet.Draft);
            return written;
        });
        _fixture.Server.Put(stored.Id, "1", Encoding.UTF8.GetBytes(html));
        _fixture.Server.Put(stored.Id, "2", "notes"u8.ToArray());
        return stored;
    }

    private (string? InReplyTo, string References) DraftHeaders(DraftId draft) =>
        _fixture.Query<(string?, string)>("SELECT in_reply_to, reference_ids FROM draft WHERE id = @id", new { id = draft.Value }).Single();
}
