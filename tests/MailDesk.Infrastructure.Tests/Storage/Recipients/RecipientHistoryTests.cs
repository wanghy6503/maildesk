using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using static MailDesk.Infrastructure.Tests.Storage.Recipients.RecipientFixture;

namespace MailDesk.Infrastructure.Tests.Storage.Recipients;

/// <summary>
/// 收件者歷史的計算：寄出與收到、不計的郵件、只計新建立的郵件、顯示名稱與最後往來時間，以及不跨帳號。
/// </summary>
public sealed class RecipientHistoryTests
{
    private static readonly DateTimeOffset T1 = MailFixture.Start.AddHours(1);
    private static readonly DateTimeOffset T2 = MailFixture.Start.AddHours(2);
    private static readonly DateTimeOffset T3 = MailFixture.Start.AddHours(3);

    private static long Ms(DateTimeOffset time) => time.ToUnixTimeMilliseconds();

    [Fact]
    public async Task Received_message_counts_from_to_and_cc_as_received_except_the_account_itself()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        await fixture.DeliverAsync(account, inbox, fixture.Mail(
            A("alice@example.com", "Alice"), to: [A(Me), A("bob@example.com")], cc: [A("carol@example.org")], bcc: [A("dave@example.net")], received: T1));

        Assert.Equal(
            [
                new RecipientRow("alice@example.com", "Alice", 0, 1, Ms(T1)),
                new RecipientRow("bob@example.com", null, 0, 1, Ms(T1)),
                new RecipientRow("carol@example.org", null, 0, 1, Ms(T1)),
            ],
            fixture.Rows(account));
    }

    [Theory]
    [InlineData("me@example.com")]
    [InlineData("ME@Example.COM")]
    [InlineData(" me@example.com ")]
    public async Task Message_from_the_account_counts_to_cc_and_bcc_as_sent(string from)
    {
        using var fixture = new RecipientFixture();
        (AccountId account, _) = await fixture.SetupAsync();
        FolderId sent = await fixture.CollectionAsync(account, "Sent", CollectionRole.Sent);

        await fixture.DeliverAsync(account, sent, fixture.Mail(
            A(from, "Me"), to: [A("Bob@Example.com", "Bob")], cc: [A("carol@example.org")], bcc: [A("dave@example.net"), A(Me)], received: T1));

        Assert.Equal(
            [
                new RecipientRow("bob@example.com", "Bob", 1, 0, Ms(T1)),
                new RecipientRow("carol@example.org", null, 1, 0, Ms(T1)),
                new RecipientRow("dave@example.net", null, 1, 0, Ms(T1)),
            ],
            fixture.Rows(account));
    }

    [Fact]
    public async Task Sent_and_received_counts_accumulate_per_address()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        await fixture.DeliverAsync(account, inbox, fixture.Mail(A("bob@example.com"), received: T1));
        await fixture.DeliverAsync(account, inbox, fixture.Mail(A("bob@example.com"), received: T2));
        await fixture.DeliverAsync(account, inbox, fixture.Mail(A(Me), to: [A("bob@example.com")], received: T3));

        Assert.Equal(new RecipientRow("bob@example.com", null, 1, 2, Ms(T3)), fixture.Row(account, "bob@example.com"));
    }

    [Fact]
    public async Task Address_repeated_in_one_message_counts_once_and_keeps_the_first_non_empty_name()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        await fixture.DeliverAsync(account, inbox, fixture.Mail(
            A("alice@example.com"), to: [A(Me), A("BOB@example.com"), A("alice@example.com", "Alice")], cc: [A("bob@example.com", "Bob")], received: T1));

        Assert.Equal(
            [
                new RecipientRow("alice@example.com", "Alice", 0, 1, Ms(T1)),
                new RecipientRow("bob@example.com", "Bob", 0, 1, Ms(T1)),
            ],
            fixture.Rows(account));
    }

    public static TheoryData<string, PlacementFlagSet, CollectionRole> NotCounted => new()
    {
        { "draft flag", PlacementFlagSet.Draft, CollectionRole.Inbox },
        { "drafts folder", PlacementFlagSet.None, CollectionRole.Drafts },
        { "only in junk", PlacementFlagSet.None, CollectionRole.Junk },
        { "only in trash", PlacementFlagSet.None, CollectionRole.Trash },
    };

    [Theory]
    [MemberData(nameof(NotCounted))]
    public async Task Drafts_and_messages_only_in_junk_or_trash_are_not_counted(string reason, PlacementFlagSet flags, CollectionRole role)
    {
        using var fixture = new RecipientFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId folder = await fixture.CollectionAsync(account, "Folder", role);

        await fixture.DeliverAsync(account, folder, fixture.Mail(A("alice@example.com"), to: [A(Me), A("bob@example.com")]), flags);
        await fixture.DeliverAsync(account, folder, fixture.Mail(A(Me), to: [A("carol@example.com")]), flags);

        Assert.True(fixture.Rows(account).Count == 0, reason);
    }

    [Fact]
    public async Task Message_written_without_any_copy_is_not_counted()
    {
        using var fixture = new RecipientFixture();
        AccountId account = await fixture.AddAccountAsync();

        await fixture.WriteAsync(t => fixture.Store.WriteMessage(t, account, fixture.Mail(A("alice@example.com"))));

        Assert.Empty(fixture.Rows(account));
    }

    [Fact]
    public async Task Visibility_is_judged_at_the_end_of_the_transaction()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        FolderId junk = await fixture.CollectionAsync(account, "Junk", CollectionRole.Junk);
        IncomingMessage mail = fixture.Mail(A("alice@example.com"), received: T1);

        // 先寫入垃圾郵件中的副本，同一個交易再寫入收件匣中的副本：交易結束時可見，所以計算一次
        await fixture.WriteAsync(t =>
        {
            fixture.Place(t, account, junk, mail);
            fixture.Place(t, account, inbox, mail);
        });

        Assert.Equal(new RecipientRow("alice@example.com", null, 0, 1, Ms(T1)), Assert.Single(fixture.Rows(account)));
    }

    [Fact]
    public async Task Gmail_message_in_spam_is_not_counted_but_one_in_all_mail_is()
    {
        using var fixture = new RecipientFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        FolderId spam = await fixture.CollectionAsync(account, "[Gmail]/Spam", CollectionRole.Junk);

        await fixture.DeliverAsync(account, spam, fixture.Mail(A("spammer@example.org")) with { ProviderMessageId = "1" });
        await fixture.DeliverAsync(account, all, fixture.Mail(A("alice@example.com")) with { ProviderMessageId = "2" });

        Assert.Equal(["alice@example.com"], fixture.Rows(account).Select(r => r.Address));
    }

    [Theory]
    [InlineData(25, true)]
    [InlineData(26, false)]
    public async Task Message_with_more_than_25_addresses_in_from_to_and_cc_is_not_counted(int participants, bool counted)
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        // From 一個、To 有帳號本身與其他人，其餘在 Cc；帳號本身也算在合計中
        EmailAddress[] others = [.. Enumerable.Range(1, participants - 3).Select(i => A($"p{i}@example.com"))];
        await fixture.DeliverAsync(account, inbox, fixture.Mail(A("alice@example.com"), to: [A(Me), A("bob@example.com")], cc: others));

        Assert.Equal(counted ? participants - 1 : 0, fixture.Rows(account).Count);
    }

    [Fact]
    public async Task Bcc_does_not_count_towards_the_25_address_limit()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        EmailAddress[] to = [.. Enumerable.Range(1, 24).Select(i => A($"to{i}@example.com"))];
        EmailAddress[] bcc = [.. Enumerable.Range(1, 10).Select(i => A($"bcc{i}@example.com"))];

        await fixture.DeliverAsync(account, inbox, fixture.Mail(A(Me), to: to, bcc: bcc));

        Assert.Equal(34, fixture.Rows(account).Count(r => r.SentCount == 1));
    }

    [Fact]
    public async Task Second_copy_of_the_same_message_in_another_folder_is_not_counted_again()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        FolderId archive = await fixture.CollectionAsync(account, "Archive", CollectionRole.Archive);
        FolderId other = await fixture.CollectionAsync(account, "Other");
        IncomingMessage mail = fixture.Mail(A("alice@example.com"), received: T1);

        await fixture.DeliverAsync(account, inbox, mail);
        StoredMessage again = await fixture.DeliverAsync(account, archive, mail with { ReceivedAt = T2 });
        await fixture.WriteAsync(t =>
        {
            fixture.Place(t, account, other, mail);
            fixture.Place(t, account, other, mail);
        });

        Assert.False(again.Created);
        Assert.Equal(new RecipientRow("alice@example.com", null, 0, 1, Ms(T1)), Assert.Single(fixture.Rows(account)));
    }

    [Fact]
    public async Task Same_message_written_twice_in_its_creating_transaction_is_counted_once()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        FolderId sent = await fixture.CollectionAsync(account, "Sent", CollectionRole.Sent);
        IncomingMessage toSelf = fixture.Mail(A(Me), to: [A(Me), A("bob@example.com")], received: T1);

        await fixture.WriteAsync(t =>
        {
            fixture.Place(t, account, sent, toSelf);
            fixture.Place(t, account, inbox, toSelf);
        });

        Assert.Equal(new RecipientRow("bob@example.com", null, 1, 0, Ms(T1)), Assert.Single(fixture.Rows(account)));
    }

    [Fact]
    public async Task Rewriting_after_a_generation_reset_does_not_count_again()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        IncomingMessage first = fixture.Mail(A("alice@example.com"), received: T1);
        IncomingMessage second = fixture.Mail(A(Me), to: [A("bob@example.com")], received: T2);
        await fixture.WriteAsync(t =>
        {
            fixture.Place(t, account, inbox, first);
            fixture.Place(t, account, inbox, second);
        });

        // 世代改變：移除舊世代的副本，以新世代重新寫入同樣的郵件
        await fixture.WriteAsync(t =>
        {
            fixture.Store.RemovePlacementsOutsideEpoch(t, inbox, 2);
            fixture.Place(t, account, inbox, first, uidValidity: 2);
            fixture.Place(t, account, inbox, second, uidValidity: 2);
        });

        Assert.Equal(
            [
                new RecipientRow("alice@example.com", null, 0, 1, Ms(T1)),
                new RecipientRow("bob@example.com", null, 1, 0, Ms(T2)),
            ],
            fixture.Rows(account));
    }

    [Fact]
    public async Task Orphaned_message_that_reappears_is_not_counted_again()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        FolderId archive = await fixture.CollectionAsync(account, "Archive", CollectionRole.Archive);
        IncomingMessage mail = fixture.Mail(A("alice@example.com"), received: T1);
        await fixture.DeliverAsync(account, inbox, mail);

        // 其他用戶端把郵件搬到封存：先看到來源的刪除（成為孤兒），之後才在目的地看到
        await fixture.WriteAsync(t => fixture.Store.RemovePlacementsOutsideEpoch(t, inbox, 2));
        await fixture.DeliverAsync(account, archive, mail);

        Assert.Equal(1, Assert.Single(fixture.Rows(account)).ReceivedCount);
    }

    public static TheoryData<string, int[]> WriteOrders => new()
    {
        { "backfill from new to old", [3, 2, 1] },
        { "incremental from old to new", [1, 2, 3] },
    };

    [Theory]
    [MemberData(nameof(WriteOrders))]
    public async Task Display_name_and_last_seen_come_from_the_newest_message_in_either_write_order(string order, int[] hours)
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        foreach (int hour in hours)
        {
            await fixture.DeliverAsync(account, inbox, fixture.Mail(A("bob@example.com", $"Bob {hour}"), received: MailFixture.Start.AddHours(hour)));
        }

        RecipientRow? row = fixture.Row(account, "bob@example.com");
        Assert.True(row == new RecipientRow("bob@example.com", "Bob 3", 0, 3, Ms(T3)), $"{order}: {row}");
    }

    [Theory]
    [MemberData(nameof(WriteOrders))]
    public async Task Empty_name_never_replaces_an_existing_name_in_either_write_order(string order, int[] hours)
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        // 最新的郵件沒有名稱，第 2 小時的郵件名稱是 Bob 2
        foreach (int hour in hours)
        {
            string? name = hour switch
            {
                1 => "Bob 1",
                2 => "Bob 2",
                _ => "   ",
            };
            await fixture.DeliverAsync(account, inbox, fixture.Mail(A("bob@example.com", name), received: MailFixture.Start.AddHours(hour)));
        }

        RecipientRow? row = fixture.Row(account, "bob@example.com");
        Assert.True(row == new RecipientRow("bob@example.com", "Bob 2", 0, 3, Ms(T3)), $"{order}: {row}");
    }

    [Fact]
    public async Task Within_one_transaction_the_newest_message_decides_the_name_regardless_of_write_order()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        await fixture.WriteAsync(t =>
        {
            fixture.Place(t, account, inbox, fixture.Mail(A("bob@example.com", "Bob 3"), received: T3));
            fixture.Place(t, account, inbox, fixture.Mail(A("bob@example.com", "Bob 1"), received: T1));
            fixture.Place(t, account, inbox, fixture.Mail(A("bob@example.com", "Bob 2"), received: T2));
        });

        Assert.Equal(new RecipientRow("bob@example.com", "Bob 3", 0, 3, Ms(T3)), fixture.Row(account, "bob@example.com"));
    }

    [Fact]
    public async Task Last_seen_never_moves_backwards()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        await fixture.DeliverAsync(account, inbox, fixture.Mail(A("bob@example.com"), received: T3));
        await fixture.DeliverAsync(account, inbox, fixture.Mail(A(Me), to: [A("bob@example.com")], received: T1));

        Assert.Equal(new RecipientRow("bob@example.com", null, 1, 1, Ms(T3)), fixture.Row(account, "bob@example.com"));
    }

    [Fact]
    public async Task Two_accounts_keep_separate_histories_for_the_same_address()
    {
        using var fixture = new RecipientFixture();
        (AccountId first, FolderId firstInbox) = await fixture.SetupAsync("first@example.com");
        (AccountId second, FolderId secondInbox) = await fixture.SetupAsync("second@example.org");

        await fixture.DeliverAsync(first, firstInbox, fixture.Mail(A("alice@example.com", "Alice A"), to: [A("first@example.com")], received: T1));
        await fixture.DeliverAsync(first, firstInbox, fixture.Mail(A("alice@example.com", "Alice A"), to: [A("first@example.com")], received: T2));
        await fixture.DeliverAsync(second, secondInbox, fixture.Mail(A("second@example.org"), to: [A("alice@example.com", "Alice B")], received: T3));

        RecipientRow firstRow = new("alice@example.com", "Alice A", 0, 2, Ms(T2));
        RecipientRow secondRow = new("alice@example.com", "Alice B", 1, 0, Ms(T3));
        Assert.Equal([firstRow], fixture.Rows(first));
        Assert.Equal([secondRow], fixture.Rows(second));

        await fixture.WriteAsync(t => fixture.Store.DeleteAccount(t, first));

        Assert.Empty(fixture.Rows(first));
        Assert.Equal([secondRow], fixture.Rows(second));
    }

    [Fact]
    public async Task Other_account_address_is_an_ordinary_recipient()
    {
        using var fixture = new RecipientFixture();
        (AccountId first, FolderId firstInbox) = await fixture.SetupAsync("first@example.com");
        await fixture.SetupAsync("second@example.org");

        await fixture.DeliverAsync(first, firstInbox, fixture.Mail(A("second@example.org"), to: [A("first@example.com")], received: T1));

        Assert.Equal([new RecipientRow("second@example.org", null, 0, 1, Ms(T1))], fixture.Rows(first));
    }
}
