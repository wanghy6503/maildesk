using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Reading;

/// <summary>依郵件與部分編號開啟已下載的部分：只提供存在的郵件中已下載、內容檔案仍在的部分。</summary>
public sealed class MessagePartContentTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private readonly MailFixture _mail = new();
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private readonly ContentStore _content;
    private readonly MessagePartContent _parts;
    private AccountId _account;
    private FolderId _inbox;

    public MessagePartContentTests()
    {
        Directory.CreateDirectory(_scratch);
        _content = new ContentStore(ProfileLayout.Resolve(_scratch).ContentDirectory, NullLogger<ContentStore>.Instance);
        _parts = new MessagePartContent(_mail.Storage, _content);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _mail.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }

    [Fact]
    public async Task A_downloaded_part_opens_with_its_bytes_and_its_lowercase_media_type()
    {
        StoredMessage message = await DeliverAsync();
        StoredContent stored = await _content.WriteAsync(Png, Token);
        await _mail.WriteAsync(t => _mail.Store.WritePartContent(t, message.Id, "2", stored.Hash.Value, stored.Length));

        OpenedPart part = Assert.IsType<OpenedPart>(await _parts.OpenAsync(message.Id, "2", Token));
        await using (part.Content)
        {
            using var buffer = new MemoryStream();
            await part.Content.CopyToAsync(buffer, Token);
            Assert.Equal(Png, buffer.ToArray());
        }

        Assert.Equal("image/png", part.ContentType);
        Assert.Equal(Png.Length, part.Length);
    }

    [Fact]
    public async Task A_part_that_is_not_downloaded_or_does_not_exist_has_no_content()
    {
        StoredMessage message = await DeliverAsync();

        Assert.Null(await _parts.OpenAsync(message.Id, "2", Token));
        Assert.Null(await _parts.OpenAsync(message.Id, "9", Token));
        Assert.Null(await _parts.OpenAsync(new MessageId(message.Id.Value + 1), "2", Token));
    }

    [Fact]
    public async Task A_part_whose_content_file_is_missing_has_no_content()
    {
        StoredMessage message = await DeliverAsync();
        await _mail.WriteAsync(t => _mail.Store.WritePartContent(t, message.Id, "2", new string('a', 64), 11));

        Assert.Null(await _parts.OpenAsync(message.Id, "2", Token));
    }

    [Fact]
    public async Task The_parts_of_an_orphan_are_not_provided()
    {
        StoredMessage message = await DeliverAsync();
        StoredContent stored = await _content.WriteAsync(Png, Token);
        await _mail.WriteAsync(t => _mail.Store.WritePartContent(t, message.Id, "2", stored.Hash.Value, stored.Length));
        await _mail.WriteAsync(t => _mail.Store.RemovePlacement(t, _inbox, 1, 1));

        Assert.Null(await _parts.OpenAsync(message.Id, "2", Token));
    }

    private async Task<StoredMessage> DeliverAsync()
    {
        _account = await _mail.AddAccountAsync();
        _inbox = await _mail.CollectionAsync(_account, "INBOX", CollectionRole.Inbox);
        IncomingMessage message = TestMail.Message(
            "<inline@test>",
            subject: "inline",
            parts:
            [
                new MessagePart("1", "text/html", PartRole.Body) { Charset = "utf-8", Size = 100 },
                new MessagePart("2", "Image/PNG; name=a.png", PartRole.Inline) { ContentId = "a@example.com", Size = Png.Length },
            ]);
        return await _mail.DeliverAsync(_account, _inbox, message, 1, PlacementFlagSet.None);
    }
}
