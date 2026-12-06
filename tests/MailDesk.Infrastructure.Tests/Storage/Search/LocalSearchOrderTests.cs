using System.Globalization;
using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 依識別碼分段讀取時排序的邊界情形：識別碼由收信時間的秒產生，但本機草稿郵件保存時收信時間改變而識別碼不變，
/// 同一秒內的郵件識別碼依寫入順序而不是收信時間的毫秒，相同時間的討論串依討論串識別碼排序。
/// 每個情形以明確的預期順序檢查；頁大小 1 時（最早停止讀取的情形）也一樣，跨頁不重複也不遺漏。
/// </summary>
public sealed class LocalSearchOrderTests : IDisposable
{
    private readonly LocalSearchFixture _fixture = new();
    private long _uid = 1_000_000;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_local_draft_saved_after_newer_mail_is_ordered_by_its_last_save()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(a, "報價 草稿", "<draft@example.com>");
        var mail = new List<long>();
        for (int day = 1; day <= 6; day++)
        {
            mail.Add((await _fixture.DeliverAsync(a, inbox, new SearchMessage($"報價 第 {day} 天") { Minute = day * 24 * 60 })).Thread.Value);
        }

        // 第一次保存在所有郵件之前，識別碼因此最小；之後再保存，收信時間成為最晚
        _fixture.MailTime.Advance(TimeSpan.FromDays(10));
        await SaveAsync(draft, "報價 草稿 第二版");
        long draftThread = _fixture.Storage.Connection.ExecuteScalar<long>(
            "SELECT m.thread_id FROM draft d JOIN message m ON m.id = d.message_id WHERE d.id = @id", new { id = draft.Value });
        long[] expected = [draftThread, .. Enumerable.Reverse(mail)];

        Assert.Equal(expected, await _fixture.ThreadsAsync("報價"));
        Assert.Equal(expected, (await _fixture.SearchAsync(LocalSearchFixture.Everywhere("報價"), pageSize: 1)).Ids);
        Assert.Equal([draftThread], await _fixture.ThreadsAsync("is:draft"));
    }

    [Fact]
    public async Task Mail_received_within_one_second_is_ordered_by_milliseconds_not_by_identifier()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        DateTimeOffset second = LocalSearchFixture.Start.AddDays(3);
        long older = (await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 舊") { Minute = 1 })).Thread.Value;

        // 先寫入的郵件收信時間較晚：它的識別碼是那一秒的第一個，比後寫入的郵件小
        StoredMessage late = await WriteAsync(a, inbox, "報價 晚", second.AddMilliseconds(900));
        StoredMessage early = await WriteAsync(a, inbox, "報價 早", second.AddMilliseconds(100));
        Assert.True(late.Id.Value < early.Id.Value);

        long[] expected = [late.Thread.Value, early.Thread.Value, older];
        Assert.Equal(expected, (await _fixture.SearchAsync(LocalSearchFixture.Everywhere("報價"), pageSize: 1)).Ids);
        Assert.Equal(expected, await _fixture.ThreadsAsync("報價"));
    }

    [Fact]
    public async Task The_newest_matching_mail_of_a_thread_decides_its_place_even_when_older_matches_are_far_apart()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        StoredMessage root = await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 一年前") { MessageId = "<root@example.com>", Minute = 0 });
        long other = (await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 半年前") { Minute = 180 * 24 * 60 })).Thread.Value;
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("回覆：報價") { InReplyTo = "<root@example.com>", Minute = 365 * 24 * 60 });
        await _fixture.DeliverAsync(a, inbox, new SearchMessage("不相關的回覆") { InReplyTo = "<root@example.com>", Minute = 400 * 24 * 60 });

        // 討論串的最新一封不符合，位置由一年後的回覆決定；第一頁只要一個討論串時也一樣
        Assert.Equal([root.Thread.Value, other], (await _fixture.SearchAsync(LocalSearchFixture.Everywhere("報價"), pageSize: 1)).Ids);
        Assert.Equal([other, root.Thread.Value], await _fixture.ThreadsAsync("半年前 OR 一年前"));
    }

    [Fact]
    public async Task Pages_with_equal_times_neither_repeat_nor_skip_threads()
    {
        (AccountId a, FolderId inbox) = await _fixture.AccountAsync();
        var same = new List<long>();
        for (int i = 0; i < 5; i++)
        {
            same.Add((await _fixture.DeliverAsync(a, inbox, new SearchMessage($"報價 {i}") { Minute = 10 })).Thread.Value);
        }

        long earlier = (await _fixture.DeliverAsync(a, inbox, new SearchMessage("報價 早") { Minute = 5 })).Thread.Value;
        long[] expected = [.. same.OrderDescending(), earlier];

        Assert.Equal(expected, (await _fixture.SearchAsync(LocalSearchFixture.Everywhere("報價"), pageSize: 2)).Ids);
        Assert.Equal(expected, (await _fixture.SearchAsync(LocalSearchFixture.Everywhere("報價"), pageSize: 1)).Ids);
    }

    private async Task SaveAsync(DraftId draft, string subject)
    {
        long revision = _fixture.Storage.Connection.ExecuteScalar<long>("SELECT revision FROM draft WHERE id = @id", new { id = draft.Value });
        DraftSaveOutcome outcome = await _fixture.WriteAsync(
            t => _fixture.Drafts.Save(
                t,
                draft,
                revision,
                new DraftContent(null, new DraftAddresses([new EmailAddress(null, "alice@example.com")], [], []), subject, DraftFormat.Html, "{}", string.Empty, string.Empty),
                userModified: true),
            ChangeOrigin.LocalAction);
        Assert.Equal(DraftSaveStatus.Saved, outcome.Status);
    }

    /// <summary>以指定到毫秒的收信時間寫入一封郵件並放入資料夾。</summary>
    private Task<StoredMessage> WriteAsync(AccountId account, FolderId folder, string subject, DateTimeOffset received)
    {
        long uid = ++_uid;
        var message = new IncomingMessage
        {
            MessageIdHeader = string.Create(CultureInfo.InvariantCulture, $"<ms{uid}@example.com>"),
            Subject = subject,
            Addresses = new MessageAddresses { From = [new EmailAddress(null, "sender@example.com")], To = [new EmailAddress(null, "me@example.com")] },
            Date = received,
            ReceivedAt = received,
        };
        return _fixture.WriteAsync(t =>
        {
            StoredMessage stored = _fixture.Store.WriteMessage(t, account, message);
            _fixture.Store.UpsertPlacement(t, stored.Id, folder, 1, uid, PlacementFlagSet.Seen);
            return stored;
        });
    }
}
