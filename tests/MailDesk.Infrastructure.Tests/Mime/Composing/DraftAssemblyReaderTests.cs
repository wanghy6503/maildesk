using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Compose;
using MimeKit;
using static MailDesk.Infrastructure.Tests.Mime.Composing.AssemblyTesting;

namespace MailDesk.Infrastructure.Tests.Mime.Composing;

/// <summary>由草稿服務保存的草稿建立組裝的輸入，再組裝成郵件。</summary>
public sealed class DraftAssemblyReaderTests : IAsyncDisposable
{
    private const string SourceHtml = "<p>Original<img src=\"cid:logo@example.net\" alt=\"logo\"></p>";

    private readonly ComposeFixture _fixture = new();

    private static CancellationToken Token => ComposeFixture.Token;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task Saved_reply_becomes_a_snapshot_with_the_identity_threading_inline_image_and_file_attachment()
    {
        ComposeAccount account = await _fixture.AccountAsync("me@example.com", "王小明");
        StoredMessage source = await _fixture.ReceivedAsync(account, SourceHtml);
        DraftId draft = (await _fixture.Service.CreateAsync(new DraftCreateRequest(DraftKind.Reply, DraftFormat.Html) { Source = source.Id }, Token)).Draft!.Value;
        string file = Path.Combine(_fixture.ScratchDirectory, "季度報告.pdf");
        await File.WriteAllBytesAsync(file, Pdf, Token);
        await _fixture.Service.AddFilesAsync(draft, [file], Token);
        await _fixture.Service.WaitForAttachmentsAsync(draft, Token);
        await _fixture.Service.SaveAsync(
            new DraftSaveRequest(
                draft,
                1,
                account.Identity,
                new DraftAddresses([new EmailAddress("Alice Chen", "alice@example.net")], [], [new EmailAddress(null, "hidden@example.org")]),
                "Re: Quarterly report",
                DraftFormat.Html,
                "{}",
                "<div dir=\"auto\"><div>Thanks</div><img src=\"cid:logo@example.net\"></div>",
                "Thanks",
                UserModified: true),
            Token);
        DraftEditState state = (await _fixture.Service.GetAsync(draft, Token))!;

        MessageAssembly message = (await _fixture.Storage.ReadAsync(
            (connection, transaction) => DraftAssemblyReader.Read(connection, transaction, draft, MessageAssemblyPurpose.Submission, AssemblyFixture.FrozenAt),
            Token))!;

        Assert.Equal(new MessageSender("王小明", "me@example.com", null), message.From);
        Assert.Equal((state.MessageIdHeader, "source1@example.net"), (message.MessageId, message.InReplyTo));
        Assert.Equal(["root@example.net", "source1@example.net"], message.References);
        Assert.Equal(("Re: Quarterly report", DraftFormat.Html, "Thanks", 0L), (message.Subject, message.Format, message.Text, message.DraftRevision));
        Assert.Equal(["logo.png", "季度報告.pdf"], message.Attachments.Select(attachment => attachment.FileName));

        AssembledMessage assembled = new MessageAssembler(_fixture.Content).Assemble(message, Token);
        using MimeMessage parsed = Parse(assembled.Bytes);
        Assert.Equal("multipart/mixed(multipart/alternative(text/plain,multipart/related(text/html,image/png)),application/pdf)", Structure(parsed.Body));
        Assert.Empty(parsed.Bcc);
        Assert.Equal(["alice@example.net", "hidden@example.org"], assembled.Envelope!.Recipients);
        Assert.Equal(Pdf, Decoded(parsed.Attachments.OfType<MimePart>().Single()));
    }

    [Fact]
    public async Task Draft_copy_carries_the_revision_and_skips_attachments_that_are_not_ready()
    {
        ComposeAccount account = await _fixture.AccountAsync();
        DraftId draft = (await _fixture.Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Plain), Token)).Draft!.Value;
        string path = Path.Combine(_fixture.ScratchDirectory, "locked.txt");
        await File.WriteAllBytesAsync(path, Pdf, Token);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await _fixture.Service.AddFilesAsync(draft, [path], Token);
            await _fixture.Service.WaitForAttachmentsAsync(draft, Token);
        }

        await _fixture.Service.SaveAsync(
            new DraftSaveRequest(draft, 1, account.Identity, DraftAddresses.Empty, "Notes", DraftFormat.Plain, "{}", string.Empty, "Line", UserModified: true),
            Token);

        MessageAssembly copy = (await _fixture.Storage.ReadAsync(
            (connection, transaction) => DraftAssemblyReader.Read(connection, transaction, draft, MessageAssemblyPurpose.DraftCopy, AssemblyFixture.FrozenAt),
            Token))!;

        Assert.Equal((MessageAssemblyPurpose.DraftCopy, 2L), (copy.Purpose, copy.DraftRevision));
        Assert.Empty(copy.Attachments);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.Storage.ReadAsync(
            (connection, transaction) => DraftAssemblyReader.Read(connection, transaction, draft, MessageAssemblyPurpose.Submission, AssemblyFixture.FrozenAt),
            Token));
        using MimeMessage parsed = Parse(new MessageAssembler(_fixture.Content).Assemble(copy, Token).Bytes);
        Assert.Equal("2", parsed.Headers[MessageAssembler.DraftRevisionHeader]);
    }

    [Fact]
    public async Task Missing_draft_reads_as_null()
    {
        await _fixture.AccountAsync();

        MessageAssembly? message = await _fixture.Storage.ReadAsync(
            (connection, transaction) => DraftAssemblyReader.Read(connection, transaction, new DraftId(999), MessageAssemblyPurpose.Submission, AssemblyFixture.FrozenAt),
            Token);

        Assert.Null(message);
    }
}
