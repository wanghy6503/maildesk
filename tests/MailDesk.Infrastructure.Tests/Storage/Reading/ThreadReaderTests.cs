using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;
using ThreadMessage = MailDesk.Core.Mailbox.ThreadMessage;

namespace MailDesk.Infrastructure.Tests.Storage.Reading;

/// <summary>
/// 討論串內容：只列存在的郵件、依收信時間由舊到新、旗標、附件、內文是否可顯示，
/// 以及內文的選擇、字元集解碼與尚未下載、郵件不存在、內容檔案遺失時的結果。
/// </summary>
public sealed class ThreadReaderTests : IDisposable
{
    private readonly MailFixture _mail = new();
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private readonly ContentStore _content;
    private readonly RecordingLogger<StorageThreadReader> _logger = new();
    private readonly StorageThreadReader _reader;
    private AccountId _account;
    private FolderId _inbox;
    private FolderId _drafts;
    private long _uid;

    public ThreadReaderTests()
    {
        Directory.CreateDirectory(_scratch);
        _content = new ContentStore(ProfileLayout.Resolve(_scratch).ContentDirectory, NullLogger<ContentStore>.Instance);
        _reader = new StorageThreadReader(_mail.Storage, _mail.Storage, _mail.Store, _content, _logger);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private MailStore Store => _mail.Store;

    public void Dispose()
    {
        _mail.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }

    [Fact]
    public async Task Existing_messages_are_listed_oldest_first_with_their_flags_and_orphans_are_left_out()
    {
        await SetUpAsync();
        (StoredMessage first, _) = await DeliverAsync("first", minute: 10, PlacementFlagSet.Seen);
        (StoredMessage orphan, long orphanUid) = await DeliverAsync("orphan", minute: 20, PlacementFlagSet.None, replyTo: "first");
        (StoredMessage last, _) = await DeliverAsync("last", minute: 30, PlacementFlagSet.None, replyTo: "first", cc: ["carol@example.com"]);
        (StoredMessage middle, _) = await DeliverAsync("middle", minute: 15, PlacementFlagSet.None, replyTo: "first", folder: _drafts);
        await _mail.WriteAsync(t => Store.RemovePlacement(t, _inbox, 1, orphanUid));
        Assert.Equal(first.Thread, last.Thread);
        Assert.Equal(first.Thread, middle.Thread);
        Assert.Equal(first.Thread, orphan.Thread);

        ThreadContent content = Assert.IsType<ThreadContent>(await _reader.GetThreadAsync(first.Thread, Token));

        Assert.Equal(first.Thread, content.Id);
        Assert.Equal(_account, content.Account);
        Assert.Equal("first", content.Subject);
        Assert.Equal([first.Id, middle.Id, last.Id], content.Messages.Select(m => m.Id));
        Assert.Equal([false, false, true], content.Messages.Select(m => m.IsUnread));
        Assert.Equal([false, true, false], content.Messages.Select(m => m.IsDraft));
        Assert.Equal([At(10), At(15), At(30)], content.Messages.Select(m => m.Date));

        ThreadMessage newest = content.Messages[2];
        Assert.Equal(new EmailAddress(null, "alice@example.com"), newest.From);
        Assert.Equal([new EmailAddress(null, "me@example.com")], newest.To);
        Assert.Equal([new EmailAddress(null, "carol@example.com")], newest.Cc);
        Assert.All(content.Messages, m => Assert.Equal(BodyAvailability.HeadersOnly, m.Body));
        Assert.All(content.Messages, m => Assert.Empty(m.Attachments));

        // 不使用標籤的帳號沒有標籤
        Assert.Empty(content.Labels);
    }

    [Fact]
    public async Task A_label_account_lists_each_label_of_the_messages_in_all_mail_once_and_ignores_the_trash()
    {
        _account = await _mail.AddAccountAsync("g@example.com", usesLabels: true);
        FolderId allMail = await _mail.CollectionAsync(_account, "[Gmail]/All Mail", CollectionRole.All);
        FolderId trash = await _mail.CollectionAsync(_account, "[Gmail]/Trash", CollectionRole.Trash);
        FolderId inbox = await _mail.CollectionAsync(_account, "INBOX", CollectionRole.Inbox, CollectionKind.Label);
        FolderId work = await _mail.CollectionAsync(_account, "Projects/Work", kind: CollectionKind.Label);
        FolderId travel = await _mail.CollectionAsync(_account, "Travel", kind: CollectionKind.Label);
        (StoredMessage first, _) = await DeliverAsync("first", minute: 10, PlacementFlagSet.Seen, folder: allMail);
        (StoredMessage second, _) = await DeliverAsync("second", minute: 20, PlacementFlagSet.None, replyTo: "first", folder: allMail);
        (StoredMessage deleted, _) = await DeliverAsync("deleted", minute: 30, PlacementFlagSet.None, replyTo: "first", folder: trash);
        await _mail.WriteAsync(t =>
        {
            Store.SetLabels(t, first.Id, [inbox, work]);
            Store.SetLabels(t, second.Id, [work]);
            Store.SetLabels(t, deleted.Id, [travel]);
        });
        Assert.Equal(first.Thread, deleted.Thread);

        ThreadContent content = Assert.IsType<ThreadContent>(await _reader.GetThreadAsync(first.Thread, Token));

        // 同一個標籤只出現一次；只在垃圾桶中的郵件的標籤不算（所有郵件看不到它）
        Assert.Equal([inbox, work], content.Labels.Select(label => label.Id));
        Assert.Equal([FolderRole.Inbox, FolderRole.General], content.Labels.Select(label => label.Role));
        Assert.Equal("Work", content.Labels[1].Name);
        Assert.False(string.IsNullOrWhiteSpace(content.Labels[0].Name));
    }

    [Fact]
    public async Task A_thread_that_does_not_exist_or_has_only_orphans_has_no_content()
    {
        await SetUpAsync();
        (StoredMessage only, long uid) = await DeliverAsync("only", minute: 10, PlacementFlagSet.Seen);
        await _mail.WriteAsync(t => Store.RemovePlacement(t, _inbox, 1, uid));

        Assert.Null(await _reader.GetThreadAsync(only.Thread, Token));
        Assert.Null(await _reader.GetThreadAsync(new ThreadId(only.Thread.Value + 1000), Token));
    }

    [Fact]
    public async Task Attachments_are_the_parts_with_the_attachment_role()
    {
        await SetUpAsync();
        (StoredMessage message, _) = await DeliverAsync("with-files", minute: 10, PlacementFlagSet.Seen, parts:
        [
            new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8", Size = 10 },
            new MessagePart("2", "image/png", PartRole.Inline) { FileName = "logo.png", Size = 300 },
            new MessagePart("3", "application/pdf", PartRole.Attachment) { FileName = "報價單.pdf", Size = 12345 },
            new MessagePart("4", "application/octet-stream", PartRole.Attachment),
        ]);

        ThreadMessage shown = Assert.Single(Assert.IsType<ThreadContent>(await _reader.GetThreadAsync(message.Thread, Token)).Messages);

        Assert.Equal(
            [
                new AttachmentInfo("報價單.pdf", 12345, "application/pdf") { Section = "3" },
                new AttachmentInfo(string.Empty, 0, "application/octet-stream") { Section = "4" },
            ],
            shown.Attachments);
    }

    [Fact]
    public async Task The_body_is_shown_once_every_body_part_is_downloaded_and_its_utf8_text_is_decoded()
    {
        await SetUpAsync();
        (StoredMessage message, _) = await DeliverAsync("plain", minute: 10, PlacementFlagSet.Seen, parts: [BodyPart("1", "text/plain", "utf-8")]);
        Assert.Null(await _reader.GetBodyAsync(message.Id, Token));
        Assert.Equal(BodyAvailability.HeadersOnly, await AvailabilityAsync(message));

        await WriteBodyAsync(message, "1", Encoding.UTF8.GetBytes("你好，Wörld"));

        Assert.Equal(BodyAvailability.Available, await AvailabilityAsync(message));
        Assert.Equal(new MessageBody(message.Id, "你好，Wörld", MessageBodyFormat.PlainText), await _reader.GetBodyAsync(message.Id, Token));
    }

    [Fact]
    public async Task A_big5_body_is_decoded_with_its_charset()
    {
        await SetUpAsync();
        (StoredMessage message, _) = await DeliverAsync("big5", minute: 10, PlacementFlagSet.Seen, parts: [BodyPart("1", "text/plain", "Big5")]);
        byte[] big5 = CodePagesEncodingProvider.Instance.GetEncoding("big5")!.GetBytes("會議記錄已更新");
        Assert.NotEqual("會議記錄已更新", Encoding.UTF8.GetString(big5));

        await WriteBodyAsync(message, "1", big5);

        Assert.Equal("會議記錄已更新", (await _reader.GetBodyAsync(message.Id, Token))?.Content);
    }

    [Fact]
    public async Task A_charset_alias_is_resolved_with_the_shared_body_decoder()
    {
        // x-gbk 以前不被認得而以 UTF-8 解碼成替代字元；現在與摘要、全文索引一樣經過別名表成為 GB18030
        await SetUpAsync();
        (StoredMessage message, _) = await DeliverAsync("gbk", minute: 10, PlacementFlagSet.Seen, parts: [BodyPart("1", "text/plain", "x-gbk")]);

        await WriteBodyAsync(message, "1", CodePagesEncodingProvider.Instance.GetEncoding("gb18030")!.GetBytes("会议纪要已更新"));

        Assert.Equal("会议纪要已更新", (await _reader.GetBodyAsync(message.Id, Token))?.Content);
    }

    [Fact]
    public async Task Html_is_preferred_over_plain_text_and_a_missing_charset_is_read_as_utf8()
    {
        await SetUpAsync();
        (StoredMessage message, _) = await DeliverAsync("alternative", minute: 10, PlacementFlagSet.Seen, parts:
        [
            BodyPart("1.1", "text/plain", "utf-8"),
            BodyPart("1.2", "TEXT/HTML", charset: null),
        ]);
        await WriteBodyAsync(message, "1.1", Encoding.UTF8.GetBytes("plain"));
        await WriteBodyAsync(message, "1.2", Encoding.UTF8.GetBytes("<p>網頁</p>"));

        Assert.Equal(new MessageBody(message.Id, "<p>網頁</p>", MessageBodyFormat.Html), await _reader.GetBodyAsync(message.Id, Token));
    }

    [Fact]
    public async Task A_message_that_does_not_exist_or_is_an_orphan_has_no_body()
    {
        await SetUpAsync();
        (StoredMessage message, long uid) = await DeliverAsync("gone", minute: 10, PlacementFlagSet.Seen, parts: [BodyPart("1", "text/plain", "utf-8")]);
        await WriteBodyAsync(message, "1", Encoding.UTF8.GetBytes("text"));
        Assert.NotNull(await _reader.GetBodyAsync(message.Id, Token));

        await _mail.WriteAsync(t => Store.RemovePlacement(t, _inbox, 1, uid));

        Assert.Null(await _reader.GetBodyAsync(message.Id, Token));
        Assert.Null(await _reader.GetBodyAsync(new MessageId(message.Id.Value + 1), Token));
    }

    [Fact]
    public async Task A_missing_content_file_reads_as_not_downloaded_and_its_reference_is_removed()
    {
        await SetUpAsync();
        (StoredMessage message, _) = await DeliverAsync("lost", minute: 10, PlacementFlagSet.Seen, parts: [BodyPart("1", "text/plain", "utf-8")]);
        StoredContent stored = await WriteBodyAsync(message, "1", Encoding.UTF8.GetBytes("will be lost"));
        File.Delete(Path.Combine(ProfileLayout.Resolve(_scratch).ContentDirectory, stored.Hash.Value[..2], stored.Hash.Value));

        Assert.Null(await _reader.GetBodyAsync(message.Id, Token));

        // 修正以維護請求非同步進行；測試的寫入同步完成，仍以等待界定失敗
        Assert.True(
            await EventuallyAsync(() => _mail.Scalar<long>("SELECT download_state FROM message WHERE id = @id", new { id = message.Id.Value }) == 0),
            "The reference to the missing content file was not removed.");
        Assert.Null(_mail.Scalar<string?>("SELECT content_hash FROM message_part WHERE message_id = @id", new { id = message.Id.Value }));
        Assert.Equal(BodyAvailability.HeadersOnly, await AvailabilityAsync(message));
        Assert.Equal(ChangeOrigin.Maintenance, _mail.LastChanges.Origin);
        Assert.Contains(_logger.Entries, entry => entry.EventName == "MissingContentReferenceRemoved");
    }

    [Fact]
    public async Task Each_message_carries_its_unsubscribe_headers_as_stored()
    {
        await SetUpAsync();
        IncomingMessage list = TestMail.Message("<digest@test>", subject: "digest", date: At(10), received: At(10)) with
        {
            ListUnsubscribe = "<mailto:leave@example.com>, <https://lists.example.com/u/1>",
            ListUnsubscribePost = "List-Unsubscribe=One-Click",
        };
        StoredMessage stored = await _mail.DeliverAsync(_account, _inbox, list, ++_uid, PlacementFlagSet.None);
        (StoredMessage plain, _) = await DeliverAsync("reply", minute: 20, PlacementFlagSet.None, replyTo: "digest");

        ThreadContent content = Assert.IsType<ThreadContent>(await _reader.GetThreadAsync(stored.Thread, Token));

        Assert.Equal([stored.Id, plain.Id], content.Messages.Select(m => m.Id));
        Assert.Equal("<mailto:leave@example.com>, <https://lists.example.com/u/1>", content.Messages[0].ListUnsubscribe);
        Assert.Equal("List-Unsubscribe=One-Click", content.Messages[0].ListUnsubscribePost);
        Assert.Null(content.Messages[1].ListUnsubscribe);
        Assert.Null(content.Messages[1].ListUnsubscribePost);
    }

    private static DateTimeOffset At(int minute) => MailFixture.Start.AddMinutes(minute);

    private static MessagePart BodyPart(string section, string contentType, string? charset) =>
        new(section, contentType, PartRole.Body) { Charset = charset };

    private static async Task<bool> EventuallyAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(10, Token);
        }

        return true;
    }

    private async Task SetUpAsync()
    {
        _account = await _mail.AddAccountAsync();
        _inbox = await _mail.CollectionAsync(_account, "INBOX", CollectionRole.Inbox);
        _drafts = await _mail.CollectionAsync(_account, "Drafts", CollectionRole.Drafts);
    }

    private async Task<(StoredMessage Message, long Uid)> DeliverAsync(
        string name,
        int minute,
        PlacementFlagSet flags,
        string? replyTo = null,
        string[]? cc = null,
        FolderId? folder = null,
        MessagePart[]? parts = null)
    {
        long uid = ++_uid;
        IncomingMessage message = TestMail.Message(
            $"<{name}@test>",
            subject: name,
            cc: cc,
            date: At(minute),
            received: At(minute),
            inReplyTo: replyTo is null ? null : [$"<{replyTo}@test>"],
            parts: parts);
        StoredMessage stored = await _mail.DeliverAsync(_account, folder ?? _inbox, message, uid, flags);
        return (stored, uid);
    }

    /// <summary>把內容寫入內容檔案區，再由交易參照它，與同步下載內文的順序相同。</summary>
    private async Task<StoredContent> WriteBodyAsync(StoredMessage message, string section, byte[] bytes)
    {
        StoredContent stored = await _content.WriteAsync(bytes, Token);
        await _mail.WriteAsync(t => Store.WritePartContent(t, message.Id, section, stored.Hash.Value, stored.Length));
        return stored;
    }

    private async Task<BodyAvailability> AvailabilityAsync(StoredMessage message) =>
        Assert.Single(Assert.IsType<ThreadContent>(await _reader.GetThreadAsync(message.Thread, Token)).Messages).Body;
}
