using System.Globalization;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;
using ThreadMessage = MailDesk.Core.Mailbox.ThreadMessage;

namespace MailDesk.Infrastructure.Tests.Storage.Reading;

/// <summary>
/// 閱讀窗格需要的讀取端：討論串內容的新欄位（回覆至、密件副本、標頭識別、摘要、垃圾郵件的副本、所在位置、附件的部分編號），
/// 內文來源的四種結果，以及討論串的變化通知。
/// </summary>
public sealed class ReadingSourceTests : IDisposable
{
    private readonly MailFixture _mail = new();
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private readonly ContentStore _content;
    private readonly StorageThreadReader _reader;
    private readonly RecordingLogger<StorageBodySource> _logger = new();
    private readonly StorageBodySource _bodies;
    private readonly CultureInfo _culture = CultureInfo.CurrentUICulture;
    private AccountId _account;
    private FolderId _inbox;
    private FolderId _junk;
    private FolderId _trash;
    private long _uid;

    public ReadingSourceTests()
    {
        // 所在位置以介面語言的角色名稱呈現；固定語言，斷言才與執行環境無關
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-Hant-TW");
        Directory.CreateDirectory(_scratch);
        _content = new ContentStore(ProfileLayout.Resolve(_scratch).ContentDirectory, NullLogger<ContentStore>.Instance);
        _reader = new StorageThreadReader(_mail.Storage, _mail.Storage, _mail.Store, _content, NullLogger<StorageThreadReader>.Instance);
        _bodies = new StorageBodySource(_mail.Storage, _mail.Storage, _mail.Store, _content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), _logger);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private MailStore Store => _mail.Store;

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = _culture;
        _mail.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }

    [Fact]
    public async Task The_headers_a_card_shows_come_from_the_stored_message()
    {
        await SetUpAsync();
        IncomingMessage incoming = TestMail.Message("<first@test>", subject: "first", date: At(10), received: At(10));
        IncomingMessage reply = TestMail.Message("<second@test>", subject: "Re: first", date: At(20), received: At(20), inReplyTo: ["<first@test>"]) with
        {
            Addresses = new MessageAddresses
            {
                From = [new EmailAddress("Bob", "bob@example.org")],
                To = [new EmailAddress(null, "me@example.com")],
                Cc = [new EmailAddress(null, "carol@example.com")],
                Bcc = [new EmailAddress(null, "hidden@example.net")],
                ReplyTo = [new EmailAddress(null, "support@example.net")],
            },
        };
        StoredMessage first = await _mail.DeliverAsync(_account, _inbox, incoming, ++_uid);
        StoredMessage stored = await _mail.DeliverAsync(_account, _inbox, reply, ++_uid);
        await _mail.WriteAsync(t => Store.SetSnippet(t, stored.Id, "謝謝，收到了"));

        ThreadContent content = Assert.IsType<ThreadContent>(await _reader.GetThreadAsync(first.Thread, Token));

        ThreadMessage second = content.Messages[1];
        Assert.Equal("<second@test>", second.MessageIdHeader);
        Assert.Equal("<first@test>", second.InReplyTo);
        Assert.Equal([new EmailAddress(null, "support@example.net")], second.ReplyTo);
        Assert.Equal([new EmailAddress(null, "hidden@example.net")], second.Bcc);
        Assert.Equal("謝謝，收到了", second.Snippet);
        Assert.Equal(["收件匣"], second.Locations);
        Assert.False(second.HasJunkPlacement);
        Assert.False(second.OnlyInJunkOrTrash);
        Assert.Null(content.Messages[0].InReplyTo);
    }

    [Fact]
    public async Task A_copy_in_junk_or_trash_is_reported_for_every_message()
    {
        await SetUpAsync();
        StoredMessage inJunkOnly = await DeliverAsync("junk", 10, _junk);
        IncomingMessage both = TestMail.Message("<both@test>", subject: "junk", date: At(20), received: At(20), inReplyTo: ["<junk@test>"]);
        StoredMessage inBoth = await _mail.DeliverAsync(_account, _inbox, both, ++_uid);
        await _mail.DeliverAsync(_account, _junk, both, ++_uid);
        StoredMessage discarded = await DeliverAsync("gone", 30, _trash, replyTo: "junk");
        Assert.Equal(inJunkOnly.Thread, inBoth.Thread);

        IReadOnlyList<ThreadMessage> messages = Assert.IsType<ThreadContent>(await _reader.GetThreadAsync(inJunkOnly.Thread, Token)).Messages;

        Assert.Equal([true, true, false], messages.Select(m => m.HasJunkPlacement));
        Assert.Equal([true, false, true], messages.Select(m => m.OnlyInJunkOrTrash));
        Assert.Equal(["垃圾郵件"], messages[0].Locations);
        Assert.Equal(["垃圾郵件", "收件匣"], messages[1].Locations.Order(StringComparer.Ordinal));
        Assert.Equal(["垃圾桶"], messages[2].Locations);
        Assert.Equal(discarded.Id, messages[2].Id);
    }

    [Fact]
    public async Task Attachments_carry_the_section_whether_they_are_downloaded_and_whether_they_are_a_message()
    {
        await SetUpAsync();
        StoredMessage message = await DeliverAsync("files", 10, _inbox, parts:
        [
            new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
            new MessagePart("2", "application/pdf", PartRole.Attachment) { FileName = "報價單.pdf", Size = 12345 },
            new MessagePart("3", "message/rfc822", PartRole.Attachment) { FileName = "轉寄.eml", Size = 900 },
        ]);
        await WritePartAsync(message, "2", [1, 2, 3]);

        ThreadMessage shown = Assert.Single(Assert.IsType<ThreadContent>(await _reader.GetThreadAsync(message.Thread, Token)).Messages);

        Assert.Equal(["2", "3"], shown.Attachments.Select(a => a.Section));
        Assert.Equal([true, false], shown.Attachments.Select(a => a.IsDownloaded));
        Assert.Equal([false, true], shown.Attachments.Select(a => a.IsMessage));
    }

    [Fact]
    public async Task Every_body_part_is_returned_in_structure_order_with_the_inline_parts()
    {
        await SetUpAsync();
        StoredMessage message = await DeliverAsync("mixed", 10, _inbox, parts:
        [
            new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
            new MessagePart("2", "image/png", PartRole.Inline) { ContentId = "<logo@test>", Size = 300 },
            new MessagePart("3", "TEXT/HTML; charset=utf-8", PartRole.Body) { Charset = "utf-8" },
            new MessagePart("4", "image/gif", PartRole.Inline) { ContentId = "<later@test>", Size = 20 },
            new MessagePart("5", "application/pdf", PartRole.Attachment) { FileName = "a.pdf" },
        ]);
        await WritePartAsync(message, "1", Encoding.UTF8.GetBytes("純文字"));
        await WritePartAsync(message, "3", Encoding.UTF8.GetBytes("<p>網頁</p>"));
        await WritePartAsync(message, "2", [9, 9, 9]);

        BodyReadResult result = await _bodies.ReadBodiesAsync(message.Id, Token);

        Assert.Equal(BodyReadState.Available, result.State);
        Assert.Equal(
            [new BodyText("1", BodyTextFormat.PlainText, "純文字"), new BodyText("3", BodyTextFormat.Html, "<p>網頁</p>")],
            result.Bodies);
        Assert.Equal(["2", "4"], result.InlineParts.Select(part => part.Section));
        Assert.Equal(["<logo@test>", "<later@test>"], result.InlineParts.Select(part => part.ContentId));
        Assert.Equal([true, false], result.InlineParts.Select(part => part.IsDownloaded));
        Assert.Equal("image/png", result.InlineParts[0].ContentType);
    }

    [Fact]
    public async Task A_body_part_that_is_not_downloaded_makes_the_whole_message_not_downloaded()
    {
        await SetUpAsync();
        StoredMessage message = await DeliverAsync("half", 10, _inbox, parts:
        [
            new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
            new MessagePart("2", "text/html", PartRole.Body) { Charset = "utf-8" },
            new MessagePart("3", "image/png", PartRole.Inline) { ContentId = "<logo@test>" },
        ]);
        await WritePartAsync(message, "1", Encoding.UTF8.GetBytes("只有一段"));

        BodyReadResult result = await _bodies.ReadBodiesAsync(message.Id, Token);

        Assert.Equal(BodyReadState.NotDownloaded, result.State);
        Assert.Empty(result.Bodies);
        Assert.Equal(["3"], result.InlineParts.Select(part => part.Section));
    }

    [Fact]
    public async Task A_message_with_no_body_part_at_all_reads_as_available_with_no_bodies()
    {
        await SetUpAsync();
        StoredMessage message = await DeliverAsync("empty", 10, _inbox, parts:
        [
            new MessagePart("1", "application/pdf", PartRole.Attachment) { FileName = "only.pdf" },
        ]);

        BodyReadResult result = await _bodies.ReadBodiesAsync(message.Id, Token);

        Assert.Equal(BodyReadState.Available, result.State);
        Assert.Empty(result.Bodies);
        Assert.Empty(result.InlineParts);
    }

    [Fact]
    public async Task A_missing_content_file_reads_as_missing_and_its_reference_is_removed()
    {
        await SetUpAsync();
        StoredMessage message = await DeliverAsync("lost", 10, _inbox, parts: [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" }]);
        StoredContent stored = await WritePartAsync(message, "1", Encoding.UTF8.GetBytes("will be lost"));
        File.Delete(Path.Combine(ProfileLayout.Resolve(_scratch).ContentDirectory, stored.Hash.Value[..2], stored.Hash.Value));

        Assert.Equal(BodyReadState.Missing, (await _bodies.ReadBodiesAsync(message.Id, Token)).State);

        // 修正以維護請求非同步進行；之後同一封郵件成為尚未下載，呼叫端重新請求一次即可
        Assert.True(
            await EventuallyAsync(() => _mail.Scalar<long>("SELECT download_state FROM message WHERE id = @id", new { id = message.Id.Value }) == 0),
            "The reference to the missing content file was not removed.");
        Assert.Equal(BodyReadState.NotDownloaded, (await _bodies.ReadBodiesAsync(message.Id, Token)).State);
        Assert.Contains(_logger.Entries, entry => entry.EventName == "MissingContentReferenceRemoved");
    }

    [Fact]
    public async Task A_message_that_does_not_exist_or_is_an_orphan_is_not_found()
    {
        await SetUpAsync();
        long uid = ++_uid;
        StoredMessage message = await _mail.DeliverAsync(
            _account,
            _inbox,
            TestMail.Message("<gone@test>", subject: "gone", date: At(10), received: At(10), parts: [new MessagePart("1", "text/plain", PartRole.Body)]),
            uid);
        Assert.Equal(BodyReadState.NotDownloaded, (await _bodies.ReadBodiesAsync(message.Id, Token)).State);

        await _mail.WriteAsync(t => Store.RemovePlacement(t, _inbox, 1, uid));

        Assert.Equal(BodyReadState.NotFound, (await _bodies.ReadBodiesAsync(message.Id, Token)).State);
        Assert.Equal(BodyReadState.NotFound, (await _bodies.ReadBodiesAsync(new MessageId(message.Id.Value + 1000), Token)).State);
    }

    [Fact]
    public async Task A_watcher_is_told_about_new_messages_downloads_flags_and_removals_in_its_own_thread()
    {
        await SetUpAsync();
        StoredMessage watched = await DeliverAsync("watched", 10, _inbox, parts: [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" }]);
        StoredMessage other = await DeliverAsync("other", 10, _inbox);
        Assert.NotEqual(watched.Thread, other.Thread);

        var watcher = new StorageThreadContentWatcher(_mail.Storage);
        int notified = 0;
        using (watcher.Watch(watched.Thread, () => Interlocked.Increment(ref notified)))
        {
            // 另一個討論串的變動不通知
            await _mail.DeliverAsync(_account, _inbox, TestMail.Message("<other2@test>", subject: "other", date: At(11), received: At(11), inReplyTo: ["<other@test>"]), ++_uid);
            Assert.Equal(0, notified);

            // 新增郵件
            await _mail.DeliverAsync(_account, _inbox, TestMail.Message("<watched2@test>", subject: "watched", date: At(12), received: At(12), inReplyTo: ["<watched@test>"]), ++_uid);
            Assert.Equal(1, notified);

            // 下載完成
            await WritePartAsync(watched, "1", Encoding.UTF8.GetBytes("內文"));
            Assert.Equal(2, notified);

            // 旗標改變
            await _mail.WriteAsync(t => Store.UpsertPlacement(t, watched.Id, _inbox, 1, 1, PlacementFlagSet.Seen));
            Assert.Equal(3, notified);

            // 移除副本
            await _mail.WriteAsync(t => Store.RemovePlacement(t, _inbox, 1, 1));
            Assert.Equal(4, notified);
        }

        await _mail.DeliverAsync(_account, _inbox, TestMail.Message("<watched3@test>", subject: "watched", date: At(13), received: At(13), inReplyTo: ["<watched@test>"]), ++_uid);
        Assert.Equal(4, notified);
    }

    private static DateTimeOffset At(int minute) => MailFixture.Start.AddMinutes(minute);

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
        _junk = await _mail.CollectionAsync(_account, "Junk", CollectionRole.Junk);
        _trash = await _mail.CollectionAsync(_account, "Trash", CollectionRole.Trash);
    }

    private Task<StoredMessage> DeliverAsync(string name, int minute, FolderId folder, string? replyTo = null, MessagePart[]? parts = null) =>
        _mail.DeliverAsync(
            _account,
            folder,
            TestMail.Message(
                $"<{name}@test>",
                subject: replyTo ?? name,
                date: At(minute),
                received: At(minute),
                inReplyTo: replyTo is null ? null : [$"<{replyTo}@test>"],
                parts: parts),
            ++_uid);

    private async Task<StoredContent> WritePartAsync(StoredMessage message, string section, byte[] bytes)
    {
        StoredContent stored = await _content.WriteAsync(bytes, Token);
        await _mail.WriteAsync(t => Store.WritePartContent(t, message.Id, section, stored.Hash.Value, stored.Length));
        return stored;
    }
}
