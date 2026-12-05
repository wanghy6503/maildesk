using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Compose;

/// <summary>
/// 撰寫檢視經由草稿服務做的事：保存、從檔案加入附件（資料夾、超過上限、讀取失敗與重試）、貼上的圖片、
/// 引文的顯示用 HTML、變動通知，以及捨棄 10 秒之後的刪除與當機後的清單。
/// </summary>
public sealed class DraftEditingTests : IAsyncDisposable
{
    private readonly ComposeFixture _fixture = new();

    private static CancellationToken Token => ComposeFixture.Token;

    private DraftService Service => _fixture.Service;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task A_save_through_the_service_writes_a_new_revision_and_reports_a_conflict_for_a_stale_one()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        DraftId draft = await NewDraftAsync();

        DraftSaveResult saved = await Service.SaveAsync(Save(draft, 1, account.Identity, "Agenda"), Token);
        DraftSaveResult stale = await Service.SaveAsync(Save(draft, 1, account.Identity, "Other"), Token);

        Assert.Equal((DraftSaveStatus.Saved, 2L, ComposeFixture.Start), (saved.Status, saved.Revision, saved.SavedAt));
        Assert.Equal((DraftSaveStatus.Conflict, 2L, (DateTimeOffset?)null), (stale.Status, stale.Revision, stale.SavedAt));
        DraftEditState state = (await Service.GetAsync(draft, Token))!;
        Assert.Equal(("Agenda", "<p>Agenda</p>", "Agenda", false), (state.Subject, state.BodyHtml, state.BodyText, state.IsPristine));
        Assert.Equal(DraftServerState.Pending, state.Server.State);
        Assert.Equal(DraftSaveStatus.NotEditable, (await Service.SaveAsync(Save(new DraftId(999), 1, account.Identity, "x"), Token)).Status);
    }

    [Fact]
    public async Task Files_are_added_in_order_and_rejected_when_they_are_folders_missing_or_over_the_limit()
    {
        await _fixture.AccountAsync();
        DraftId draft = await NewDraftAsync();
        string small = File("small.txt", 100);
        string big = File("big.bin", 24_000_000);
        string tooBig = File("too-big.bin", 1_000_000);
        string folder = Directory.CreateDirectory(Path.Combine(_fixture.ScratchDirectory, "folder")).FullName;

        IReadOnlyList<AttachmentAddResult> results = await Service.AddFilesAsync(
            draft, [small, folder, Path.Combine(_fixture.ScratchDirectory, "missing.txt"), big, tooBig], Token);
        await Service.WaitForAttachmentsAsync(draft, Token);

        Assert.Equal(
            [AttachmentAddStatus.Added, AttachmentAddStatus.Folder, AttachmentAddStatus.Unreadable, AttachmentAddStatus.Added, AttachmentAddStatus.TooLarge],
            results.Select(r => r.Status));
        DraftEditState state = (await Service.GetAsync(draft, Token))!;
        Assert.Equal(["small.txt", "big.bin"], state.Attachments.Select(a => a.FileName));
        Assert.All(state.Attachments, a => Assert.Equal((DraftAttachmentState.Ready, DraftAttachmentSource.File), (a.State, a.Source)));
        Assert.Equal("text/plain", state.Attachments[0].ContentType);
        Assert.Equal([100L, 24_000_000L], state.Attachments.Select(a => a.Size));
        Assert.False(state.IsPristine);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_fails_and_can_be_retried()
    {
        await _fixture.AccountAsync();
        DraftId draft = await NewDraftAsync();
        string path = File("locked.txt", 10);
        AttachmentAddResult added;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            added = Assert.Single(await Service.AddFilesAsync(draft, [path], Token));
            await Service.WaitForAttachmentsAsync(draft, Token);
        }

        DraftAttachment failed = Assert.Single((await Service.GetAsync(draft, Token))!.Attachments);
        Assert.Equal((DraftAttachmentState.Failed, DraftAttachmentFailure.ReadFailed, true), (failed.State, failed.Failure, failed.CanRetry));

        Assert.True(await Service.RetryAttachmentAsync(draft, added.Attachment!.Value, Token));
        await Service.WaitForAttachmentsAsync(draft, Token);

        Assert.Equal(DraftAttachmentState.Ready, Assert.Single((await Service.GetAsync(draft, Token))!.Attachments).State);
        Assert.True(await Service.RemoveAttachmentAsync(draft, added.Attachment.Value, Token));
        Assert.Empty((await Service.GetAsync(draft, Token))!.Attachments);
    }

    [Fact]
    public async Task A_pasted_image_is_an_inline_image_in_an_html_draft_and_an_attachment_in_a_plain_text_draft()
    {
        await _fixture.AccountAsync();
        DraftId html = await NewDraftAsync();
        DraftId plain = (await Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Plain), Token)).Draft!.Value;

        PastedImageResult inline = await Service.AddPastedImageAsync(html, "image.png", "image/png", ComposeFixture.Png, Token);
        PastedImageResult attached = await Service.AddPastedImageAsync(plain, "image.png", "image/png", ComposeFixture.Png, Token);

        Assert.Equal(AttachmentAddStatus.Added, inline.Status);
        Assert.Matches("^[a-z2-7]{26}@example\\.com$", inline.ContentId);
        DraftAttachment image = Assert.Single((await Service.GetAsync(html, Token))!.Attachments);
        Assert.Equal((inline.ContentId, DraftAttachmentState.Ready, true, DraftAttachmentSource.Paste), (image.ContentId, image.State, image.IsInline, image.Source));
        Assert.Null(attached.ContentId);
        Assert.False(Assert.Single((await Service.GetAsync(plain, Token))!.Attachments).IsInline);
    }

    [Fact]
    public async Task A_pasted_image_over_the_limit_is_rejected()
    {
        await _fixture.AccountAsync();
        DraftId draft = await NewDraftAsync();
        await Service.AddFilesAsync(draft, [File("big.bin", 24_999_990)], Token);

        PastedImageResult result = await Service.AddPastedImageAsync(draft, "image.png", "image/png", ComposeFixture.Png, Token);

        Assert.Equal(new PastedImageResult(AttachmentAddStatus.TooLarge, null, null), result);
        await Service.WaitForAttachmentsAsync(draft, Token);
    }

    [Fact]
    public async Task The_quote_is_rendered_by_the_safe_renderer_with_its_inline_images_as_data_urls()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage source = await _fixture.ReceivedAsync(account, "<p>Quoted<img src=\"cid:logo@example.net\"><img src=\"https://tracker.example.com/a.png\" width=\"300\" height=\"200\"><script>x()</script></p>");
        DraftId draft = (await Service.CreateAsync(new DraftCreateRequest(DraftKind.Reply, DraftFormat.Html) { Source = source.Id }, Token)).Draft!.Value;
        await Service.WaitForAttachmentsAsync(draft, Token);

        string display = await Service.RenderQuoteAsync(draft, "<p>Quoted<img src=\"cid:logo@example.net\"><img src=\"https://tracker.example.com/a.png\" width=\"300\" height=\"200\"><script>x()</script></p>", Token);

        Assert.Contains("data:image/png;base64,", display, StringComparison.Ordinal);
        Assert.DoesNotContain("cid:", display, StringComparison.Ordinal);
        Assert.DoesNotContain("tracker.example.com", display, StringComparison.Ordinal);
        Assert.DoesNotContain("script", display, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Quoted", display, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Watchers_are_told_about_saves_attachments_and_state_changes()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        DraftId draft = await NewDraftAsync();
        var seen = new List<DraftChangeKinds>();
        using IDisposable watch = Service.Watch(draft, kinds =>
        {
            lock (seen)
            {
                seen.Add(kinds);
            }
        });

        await Service.SaveAsync(Save(draft, 1, account.Identity, "Agenda"), Token);
        await Service.AddPastedImageAsync(draft, "image.png", "image/png", ComposeFixture.Png, Token);
        await Service.DiscardAsync(draft, Token);

        lock (seen)
        {
            Assert.Equal([DraftChangeKinds.Saved, DraftChangeKinds.Attachments, DraftChangeKinds.State], seen);
        }
    }

    [Fact]
    public async Task A_discarded_draft_is_restorable_for_ten_seconds_and_then_deleted_by_the_service()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        DraftId restored = await NewDraftAsync();
        DraftId deleted = await NewDraftAsync();
        await Service.SaveAsync(Save(restored, 1, account.Identity, "Keep"), Token);

        Assert.True(await Service.DiscardAsync(restored, Token));
        Assert.True(await Service.DiscardAsync(deleted, Token));
        Assert.False(await Service.DiscardAsync(deleted, Token));
        _fixture.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(await Service.UndoDiscardAsync(restored, Token));
        _fixture.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Null(await Service.GetAsync(deleted, Token));
        DraftEditState state = (await Service.GetAsync(restored, Token))!;
        Assert.Equal(DraftState.Editing, state.State);
        Assert.NotNull(state.LocalMessage);
        Assert.False(await Service.UndoDiscardAsync(deleted, Token));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Discarding_a_server_draft_hides_it_and_undo_brings_it_back()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage server = await _fixture.WriteAsync(t =>
        {
            StoredMessage stored = _fixture.Store.WriteMessage(t, account.Id, TestMail.Message("<server-draft@example.com>"));
            _fixture.Store.UpsertPlacement(t, stored.Id, account.Drafts, 1, 5, PlacementFlagSet.Seen | PlacementFlagSet.Draft);
            return stored;
        });

        DraftId? tombstone = await Service.DiscardServerDraftAsync(server.Id, Token);

        Assert.Equal(0L, _fixture.Scalar<long>("SELECT thread_count FROM folder WHERE id = @id", new { id = account.Drafts.Value }));
        Assert.True(await Service.UndoDiscardAsync(tombstone!.Value, Token));
        Assert.Equal(1L, _fixture.Scalar<long>("SELECT thread_count FROM folder WHERE id = @id", new { id = account.Drafts.Value }));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Opening_closing_and_crash_recovery_follow_the_open_flag()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        DraftId pristine = await NewDraftAsync();
        DraftId edited = await NewDraftAsync();
        DraftId closedNormally = await NewDraftAsync();
        await Service.SaveAsync(Save(edited, 1, account.Identity, "Unsaved"), Token);
        await Service.SaveAsync(Save(closedNormally, 1, account.Identity, "Closed"), Token);
        Assert.True(await Service.OpenAsync(pristine, Token));
        Assert.True(await Service.OpenAsync(edited, Token));
        Assert.True(await Service.OpenAsync(closedNormally, Token));
        Assert.Equal(DraftCloseResult.Closed, await Service.CloseAsync(closedNormally, Token));

        IReadOnlyList<RecoveredDraft> recovered = await Service.RecoverAfterCrashAsync(Token);

        RecoveredDraft only = Assert.Single(recovered);
        Assert.Equal((edited, account.Id, "Unsaved", ComposeFixture.Start), (only.Draft, only.Account, only.Subject, only.SavedAt));
        Assert.Null(await Service.GetAsync(pristine, Token));
        Assert.Equal(DraftCloseResult.Deleted, await Service.CloseAsync(await NewDraftAsync(), Token));
        Assert.Equal(DraftCloseResult.NotFound, await Service.CloseAsync(pristine, Token));
        Assert.False(await Service.OpenAsync(pristine, Token));
    }

    private async Task<DraftId> NewDraftAsync() =>
        (await Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token)).Draft!.Value;

    private static DraftSaveRequest Save(DraftId draft, long revision, IdentityId identity, string subject) =>
        new(draft, revision, identity, new DraftAddresses([new EmailAddress(null, "bob@example.org")], [], []), subject, DraftFormat.Html, "{}", $"<p>{subject}</p>", subject, UserModified: true);

    private string File(string name, long length)
    {
        string path = Path.Combine(_fixture.ScratchDirectory, name);
        using (var stream = new FileStream(path, FileMode.Create))
        {
            stream.SetLength(length);
        }

        return path;
    }
}
