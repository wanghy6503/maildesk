using Dapper;
using MailDesk.Core.Mail;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>郵件識別碼由第一次寫入時的收信時間產生，之後不再改變。</summary>
public sealed class MessageIdTests
{
    [Fact]
    public async Task Ids_follow_the_received_time_and_increase_within_the_same_second()
    {
        using var fixture = new MailFixture();
        (AccountId account, _) = await SetupAsync(fixture);
        DateTimeOffset second = MailFixture.Start.AddSeconds(30);

        StoredMessage[] stored = await fixture.WriteAsync(t =>
            new[] { second.AddMilliseconds(900), second.AddSeconds(-10), second, second.AddMilliseconds(1), second.AddSeconds(5) }
                .Select((received, i) => fixture.Store.WriteMessage(t, account, TestMail.Message($"<{i}@x>", received: received)))
                .ToArray());

        long s = second.ToUnixTimeSeconds();
        Assert.Equal(
            [(s << 20) | 0, ((s - 10) << 20) | 0, (s << 20) | 1, (s << 20) | 2, (s + 5) << 20],
            stored.Select(m => m.Id.Value));
    }

    [Fact]
    public async Task Exhausted_sequence_moves_to_the_next_second()
    {
        using var fixture = new MailFixture();
        (AccountId account, _) = await SetupAsync(fixture);
        long s = MailFixture.Start.ToUnixTimeSeconds();
        StoredMessage existing = await fixture.WriteAsync(t => fixture.Store.WriteMessage(t, account, TestMail.Message("<seed@x>", received: MailFixture.Start.AddDays(1))));

        // 讓這一秒的最後一個序號已被使用：直接把一封郵件的識別碼改成那個值
        fixture.Connection.Execute("UPDATE message SET id = @id WHERE id = @old", new { id = MessageIdLayout.LastIdOf(s), old = existing.Id.Value });
        StoredMessage next = await fixture.WriteAsync(t => fixture.Store.WriteMessage(t, account, TestMail.Message("<next@x>", received: MailFixture.Start)));

        Assert.Equal((s + 1) << 20, next.Id.Value);
    }

    [Theory]
    [InlineData(1960, 0L)]
    [InlineData(9999, MessageIdLayout.MaxSecond)]
    public async Task Negative_and_too_large_received_times_are_clamped(int year, long second)
    {
        using var fixture = new MailFixture();
        (AccountId account, _) = await SetupAsync(fixture);
        var received = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero);

        StoredMessage message = await fixture.WriteAsync(t => fixture.Store.WriteMessage(t, account, TestMail.Message("<a@x>", received: received)));

        Assert.Equal(second << 20, message.Id.Value);
        Assert.Equal(received.ToUnixTimeMilliseconds(), fixture.Scalar<long>("SELECT received_at FROM message"));
    }

    [Fact]
    public async Task Received_time_falls_back_to_the_date_header_and_then_to_the_write_time()
    {
        using var fixture = new MailFixture();
        (AccountId account, _) = await SetupAsync(fixture);
        DateTimeOffset date = MailFixture.Start.AddDays(-3);
        fixture.Time.Advance(TimeSpan.FromHours(5));

        (StoredMessage byDate, StoredMessage byNow) = await fixture.WriteAsync(t => (
            fixture.Store.WriteMessage(t, account, TestMail.Message("<a@x>", date: date) with { ReceivedAt = null }),
            fixture.Store.WriteMessage(t, account, TestMail.Message("<b@x>") with { ReceivedAt = null, Date = null })));

        Assert.Equal(date.ToUnixTimeSeconds() << 20, byDate.Id.Value);
        Assert.Equal(fixture.Time.Now.ToUnixTimeSeconds() << 20, byNow.Id.Value);
        Assert.Equal(
            [date.ToUnixTimeMilliseconds(), fixture.Time.Now.ToUnixTimeMilliseconds()],
            fixture.Query<long>("SELECT received_at FROM message ORDER BY id"));
    }

    [Fact]
    public async Task Id_and_received_time_do_not_change_when_a_later_copy_reports_another_time()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        FolderId archive = await fixture.CollectionAsync(account, "Archive", CollectionRole.Archive);
        StoredMessage first = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>"), uid: 1);

        StoredMessage copy = await fixture.DeliverAsync(account, archive, TestMail.Message("<a@x>", received: MailFixture.Start.AddDays(10)), uid: 1);

        Assert.Equal(first.Id, copy.Id);
        Assert.Equal([(first.Id.Value, MailFixture.Start.ToUnixTimeMilliseconds())], fixture.Query<(long, long)>("SELECT id, received_at FROM message"));
    }

    [Fact]
    public async Task Id_of_a_purged_message_can_be_given_to_a_message_first_seen_in_the_same_second()
    {
        using var fixture = new MailFixture();
        (AccountId account, _) = await SetupAsync(fixture);
        StoredMessage purged = await fixture.WriteAsync(t => fixture.Store.WriteMessage(t, account, TestMail.Message("<a@x>")));
        fixture.Time.Advance(TimeSpan.FromDays(2));
        await fixture.WriteAsync(t => fixture.Store.PurgeOrphans(t, account, fixture.Time.Now - TimeSpan.FromDays(1), 10));

        StoredMessage later = await fixture.WriteAsync(t => fixture.Store.WriteMessage(t, account, TestMail.Message("<b@x>")));

        Assert.Equal(purged.Id, later.Id);
        Assert.NotEqual(purged.Thread, later.Thread);
    }

    private static async Task<(AccountId Account, FolderId Inbox)> SetupAsync(MailFixture fixture)
    {
        AccountId account = await fixture.AddAccountAsync();
        return (account, await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox));
    }
}
