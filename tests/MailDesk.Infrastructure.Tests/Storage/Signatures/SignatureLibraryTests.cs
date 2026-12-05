using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Infrastructure.Storage.Signatures;
using MailDesk.Infrastructure.Tests.Compose;

namespace MailDesk.Infrastructure.Tests.Storage.Signatures;

/// <summary>簽名的保存、刪除與它的內嵌圖片（參照、清理、內容參照來源），以及圖片複製成草稿的內嵌附件。</summary>
public sealed class SignatureLibraryTests : IAsyncDisposable
{
    private const string Document = """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Me"}]}]}""";

    private readonly ComposeFixture _fixture = new();
    private readonly StorageSignatureLibrary _library;
    private int _changed;

    public SignatureLibraryTests()
    {
        _library = new StorageSignatureLibrary(_fixture.Storage, _fixture.Storage, _fixture.Content, _fixture.Feed, _fixture.Time);
        _library.Changed += (_, _) => _changed++;
    }

    private static CancellationToken Token => ComposeFixture.Token;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private static string HtmlWith(params string[] contentIds) =>
        "<div dir=\"auto\"><div>Me</div>" + string.Concat(contentIds.Select(cid => $"<img src=\"cid:{cid}\" alt=\"logo\">")) + "</div>";

    private static ComposeImageInput Image(string contentId, byte seed = 1) => new(contentId, "logo.png", "image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47, seed });

    [Fact]
    public async Task A_signature_is_created_listed_read_updated_and_deleted()
    {
        SignatureId id = await _library.CreateAsync(new SignatureEdit("  Work  ", Document, "<div>Me</div>", "Me"), Token);
        SignatureId other = await _library.CreateAsync(new SignatureEdit("another", Document, "<div>A</div>", "A"), Token);

        Assert.Equal([("another", other), ("Work", id)], (await _library.ListAsync(Token)).Select(s => (s.Name, s.Id)));
        SignatureDetails details = (await _library.GetAsync(id, Token))!;
        Assert.Equal(("Work", Document, "<div>Me</div>", "Me"), (details.Name, details.Document, details.Html, details.Text));

        Assert.True(await _library.UpdateAsync(id, new SignatureEdit("Work 2", Document, "<div>Me 2</div>", "Me 2"), Token));
        Assert.Equal("<div>Me 2</div>", (await _library.GetAsync(id, Token))!.Html);

        Assert.True(await _library.DeleteAsync(id, Token));
        Assert.Null(await _library.GetAsync(id, Token));
        Assert.False(await _library.UpdateAsync(id, new SignatureEdit("x", Document, string.Empty, string.Empty), Token));
        Assert.False(await _library.DeleteAsync(id, Token));
        Assert.Equal(4, _changed);
    }

    [Fact]
    public async Task A_signature_needs_a_name()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _library.CreateAsync(new SignatureEdit("   ", Document, string.Empty, string.Empty), Token));
    }

    [Fact]
    public async Task The_signature_source_returns_the_saved_html_and_text()
    {
        SignatureId id = await _library.CreateAsync(new SignatureEdit("Work", Document, "<div>Me</div>", "Me"), Token);
        ISignatureSource source = _library;

        Assert.Equal(new SignatureContent(id, "<div>Me</div>", "Me"), await source.GetAsync(id, Token));
        Assert.Null(await source.GetAsync(new SignatureId(999), Token));
    }

    [Fact]
    public async Task Deleting_a_signature_leaves_its_identities_without_a_default_signature()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        SignatureId id = await _library.CreateAsync(new SignatureEdit("Work", Document, "<div>Me</div>", "Me"), Token);
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE identity SET signature_id = @id", new { id = id.Value }, t.Transaction));

        await _library.DeleteAsync(id, Token);

        Assert.Null(_fixture.Scalar<long?>("SELECT signature_id FROM identity WHERE id = @id", new { id = account.Identity.Value }));
    }

    [Fact]
    public async Task Images_are_kept_while_referenced_and_removed_when_the_html_no_longer_references_them()
    {
        SignatureId id = await _library.CreateAsync(
            new SignatureEdit("Work", Document, HtmlWith("a@example.com", "b@example.com"), "Me") { NewImages = [Image("a@example.com", 1), Image("b@example.com", 2), Image("unused@example.com", 3)] },
            Token);

        SignatureDetails created = (await _library.GetAsync(id, Token))!;
        Assert.Equal(["a@example.com", "b@example.com"], created.Images.Select(image => image.ContentId));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 2], await _library.ReadImageAsync(created.Images[1].Id, Token));
        string[] hashes = [.. ReferencedHashes()];
        Assert.Equal(2, hashes.Length);

        await _library.UpdateAsync(id, new SignatureEdit("Work", Document, HtmlWith("b@example.com"), "Me"), Token);

        SignatureDetails updated = (await _library.GetAsync(id, Token))!;
        Assert.Equal(["b@example.com"], updated.Images.Select(image => image.ContentId));
        Assert.Single(ReferencedHashes());

        await _library.DeleteAsync(id, Token);
        Assert.Empty(ReferencedHashes());
        Assert.Equal(0, _fixture.Scalar<long>("SELECT count(*) FROM compose_asset"));
    }

    [Fact]
    public async Task Images_are_copied_into_a_draft_once_with_the_same_content_id_and_without_modifying_it()
    {
        await _fixture.AccountAsync();
        SignatureId id = await _library.CreateAsync(
            new SignatureEdit("Work", Document, HtmlWith("logo@example.com"), "Me") { NewImages = [Image("logo@example.com")] },
            Token);
        DraftId draft = (await _fixture.Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token)).Draft!.Value;
        var notified = new List<DraftChangeKinds>();
        using IDisposable watch = _fixture.Feed.Watch(draft, notified.Add);

        ComposeImageCopyResult first = await _library.CopyImagesToDraftAsync(id, draft, Token);
        ComposeImageCopyResult second = await _library.CopyImagesToDraftAsync(id, draft, Token);

        Assert.Equal(new ComposeImageCopyResult(1, 0, DraftEditable: true), first);
        Assert.Equal(new ComposeImageCopyResult(0, 0, DraftEditable: true), second);
        DraftEditState state = (await _fixture.Service.GetAsync(draft, Token))!;
        DraftAttachment attachment = Assert.Single(state.Attachments);
        Assert.Equal(("logo@example.com", DraftAttachmentState.Ready, DraftAttachmentSource.Asset), (attachment.ContentId, attachment.State, attachment.Source));
        Assert.True(state.IsPristine);
        Assert.Contains(DraftChangeKinds.Attachments, notified);
    }

    [Fact]
    public async Task Images_that_would_exceed_the_draft_limit_are_not_copied()
    {
        await _fixture.AccountAsync();
        SignatureId id = await _library.CreateAsync(
            new SignatureEdit("Work", Document, HtmlWith("logo@example.com"), "Me") { NewImages = [Image("logo@example.com")] },
            Token);
        DraftId draft = (await _fixture.Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token)).Draft!.Value;
        await _fixture.WriteAsync(t => t.Connection.Execute(
            "INSERT INTO draft_attachment (draft_id, ordinal, file_name, content_type, size, source, state) VALUES (@id, 0, 'big.bin', 'application/octet-stream', @size, 'file', 'adding')",
            new { id = draft.Value, size = ComposeAssetStore.MaxDraftBytes - 2 },
            t.Transaction));

        ComposeImageCopyResult result = await _library.CopyImagesToDraftAsync(id, draft, Token);

        Assert.Equal(new ComposeImageCopyResult(0, 1, DraftEditable: true), result);
    }

    [Fact]
    public async Task Nothing_is_copied_into_a_draft_that_is_not_being_edited()
    {
        SignatureId id = await _library.CreateAsync(new SignatureEdit("Work", Document, HtmlWith("logo@example.com"), "Me") { NewImages = [Image("logo@example.com")] }, Token);

        Assert.Equal(ComposeImageCopyResult.NotEditable, await _library.CopyImagesToDraftAsync(id, new DraftId(999), Token));
    }

    [Fact]
    public async Task A_new_draft_with_a_default_signature_carries_the_signature_images()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        SignatureId id = await _library.CreateAsync(
            new SignatureEdit("Work", Document, HtmlWith("logo@example.com"), "Me") { NewImages = [Image("logo@example.com")] },
            Token);
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE identity SET signature_id = @id WHERE id = @identity", new { id = id.Value, identity = account.Identity.Value }, t.Transaction));

        DraftId html = (await _fixture.Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token)).Draft!.Value;
        DraftId plain = (await _fixture.Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Plain), Token)).Draft!.Value;

        DraftAttachment attachment = Assert.Single((await _fixture.Service.GetAsync(html, Token))!.Attachments);
        Assert.Equal(("logo@example.com", DraftAttachmentState.Ready), (attachment.ContentId, attachment.State));
        Assert.Empty((await _fixture.Service.GetAsync(plain, Token))!.Attachments);
    }

    private IEnumerable<string> ReferencedHashes()
    {
        lock (_fixture.Storage.Gate)
        {
            using Microsoft.Data.Sqlite.SqliteTransaction transaction = _fixture.Database.Connection.BeginTransaction();
            return [.. new ComposeAssetContentSource().ReadReferencedHashes(_fixture.Database.Connection, transaction)];
        }
    }
}
