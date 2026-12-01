using System.Globalization;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.SampleData;

namespace MailDesk.Infrastructure.Tests.SampleData;

public sealed class SampleMailboxContentTests
{
    // 星期四：本週、上週、本月與更早的月份都有可能有內容
    private static readonly FixedTimeProvider Thursday = FixedTimeProvider.At(2026, 12, 24, 15, 30);

    [Fact]
    public async Task The_same_now_produces_the_same_data()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var first = new SampleMailbox(FixedTimeProvider.At(2026, 12, 24, 15, 30));
        var second = new SampleMailbox(FixedTimeProvider.At(2026, 12, 24, 15, 30));

        Assert.Equal(Describe(first.Threads), Describe(second.Threads));
        foreach (ThreadSummary thread in first.Threads.Take(20))
        {
            ThreadContent? a = await first.GetThreadAsync(thread.Id, cancellationToken);
            ThreadContent? b = await second.GetThreadAsync(thread.Id, cancellationToken);
            Assert.Equal(
                a!.Messages.Select(m => (m.Id, m.From, m.Date, m.IsUnread, m.IsDraft, m.Body)),
                b!.Messages.Select(m => (m.Id, m.From, m.Date, m.IsUnread, m.IsDraft, m.Body)));
        }
    }

    [Fact]
    public void A_different_now_moves_the_data_in_time()
    {
        var earlier = new SampleMailbox(FixedTimeProvider.At(2026, 12, 24, 15, 30));
        var later = new SampleMailbox(FixedTimeProvider.At(2027, 3, 2, 9, 0));

        Assert.NotEqual(
            earlier.Threads.Select(t => t.LastActivity),
            later.Threads.Select(t => t.LastActivity));
    }

    [Fact]
    public void Nothing_is_dated_after_now()
    {
        var mailbox = new SampleMailbox(FixedTimeProvider.At(2026, 12, 24, 0, 2));

        Assert.All(mailbox.Threads, thread => Assert.True(thread.LastActivity <= new DateTimeOffset(2026, 12, 24, 0, 2, 0, TimeSpan.FromHours(8))));
    }

    [Fact]
    public async Task There_are_two_or_three_accounts_and_about_two_hundred_threads()
    {
        var mailbox = new SampleMailbox(Thursday);

        MailboxDirectory directory = await mailbox.GetAsync(TestContext.Current.CancellationToken);

        Assert.InRange(directory.Accounts.Count, 2, 3);
        Assert.InRange(mailbox.Threads.Count, 150, 250);
        Assert.All(directory.Accounts, entry => Assert.InRange(entry.Account.IdentityColor, 1, 8));
    }

    [Fact]
    public async Task Accounts_have_nested_folders_and_a_label_based_account()
    {
        var mailbox = new SampleMailbox(Thursday);

        MailboxDirectory directory = await mailbox.GetAsync(TestContext.Current.CancellationToken);

        IEnumerable<MailFolder> all = directory.Accounts.SelectMany(entry => Flatten(entry.Folders));
        Assert.Contains(all, folder => folder.Children.Count > 0);
        Assert.Contains(directory.Accounts, entry => Flatten(entry.Folders).Any(folder => folder.IsLabel));
        foreach (FolderRole role in new[] { FolderRole.Inbox, FolderRole.Sent, FolderRole.Drafts, FolderRole.Trash, FolderRole.Archive, FolderRole.Junk, FolderRole.General })
        {
            Assert.Contains(all, folder => folder.Role == role);
        }
    }

    [Fact]
    public void Every_address_uses_a_reserved_example_domain()
    {
        var mailbox = new SampleMailbox(Thursday);

        IEnumerable<string> addresses = mailbox.Threads.SelectMany(t => t.Senders.Concat(t.Recipients)).Select(a => a.Address);
        Assert.All(addresses, address =>
        {
            string domain = address[(address.IndexOf('@', StringComparison.Ordinal) + 1)..];
            Assert.Matches(@"(^|\.)example\.(com|org|net)$", domain);
        });
    }

    public static TheoryData<string> States() =>
    [
        "unread", "read", "starred", "attachments", "draft", "multiple messages", "pending sync", "needs attention",
        "no subject", "body not downloaded", "long sender name", "long subject", "mixed Chinese and English",
        "emoji", "multiple participants", "sent by self only", "sender without display name",
    ];

    [Theory]
    [MemberData(nameof(States))]
    public void Every_state_the_mail_row_shows_appears_at_least_once(string state)
    {
        var mailbox = new SampleMailbox(Thursday);

        Func<ThreadSummary, bool> has = state switch
        {
            "unread" => t => t.IsUnread,
            "read" => t => !t.IsUnread,
            "starred" => t => t.IsStarred,
            "attachments" => t => t.HasAttachments,
            "draft" => t => t.HasDraft,
            "multiple messages" => t => t.MessageCount > 1,
            "pending sync" => t => t.IsPendingSync,
            "needs attention" => t => t.NeedsAttention,
            "no subject" => t => t.Subject.Length == 0,
            "body not downloaded" => t => t.Snippet is null,
            "long sender name" => t => t.Senders.Any(s => (s.DisplayName ?? s.Address).Length > 30),
            "long subject" => t => t.Subject.Length > 60,
            "mixed Chinese and English" => t => HasCjk(t.Subject) && t.Subject.Any(char.IsAsciiLetter),
            "emoji" => t => t.Subject.EnumerateRunes().Any(r => r.Value >= 0x1F300),
            "multiple participants" => t => t.Senders.Count >= 3,
            "sent by self only" => t => t.Senders.Count == 0 && t.Recipients.Count > 0,
            "sender without display name" => t => t.Senders.Any(s => s.DisplayName is null),
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        };

        Assert.Contains(mailbox.Threads, thread => has(thread));
    }

    [Fact]
    public void Content_is_mostly_Traditional_Chinese_with_some_English()
    {
        var mailbox = new SampleMailbox(Thursday);

        int chinese = mailbox.Threads.Count(t => HasCjk(t.Subject));
        int english = mailbox.Threads.Count(t => t.Subject.Length > 0 && !HasCjk(t.Subject));

        Assert.True(chinese > english, $"{chinese} Chinese subjects, {english} English subjects");
        Assert.True(english > 10, $"{english} English subjects");
    }

    [Theory]
    [InlineData(DayOfWeek.Sunday)]
    [InlineData(DayOfWeek.Monday)]
    public void Every_date_group_has_content(DayOfWeek firstDayOfWeek)
    {
        var mailbox = new SampleMailbox(Thursday);
        var today = new DateOnly(2026, 12, 24);

        HashSet<string> groups = [.. mailbox.Threads.Select(t => Group(DateOnly.FromDateTime(t.LastActivity.ToOffset(TimeSpan.FromHours(8)).DateTime), today, firstDayOfWeek))];

        Assert.Contains("today", groups);
        Assert.Contains("yesterday", groups);
        Assert.Contains("this week", groups);
        Assert.Contains("last week", groups);
        Assert.Contains("this month", groups);
        Assert.Contains(groups, group => group.StartsWith("month ", StringComparison.Ordinal));
        Assert.Contains("month 2025-12", groups);
    }

    [Theory]
    [InlineData(2027, 3, 1)]
    [InlineData(2027, 1, 4)]
    [InlineData(2026, 7, 31)]
    public void Each_of_the_last_three_weeks_has_threads_on_every_day_whatever_today_is(int year, int month, int day)
    {
        var mailbox = new SampleMailbox(FixedTimeProvider.At(year, month, day, 8, 0));
        var today = new DateOnly(year, month, day);

        HashSet<DateOnly> days = [.. mailbox.Threads.Select(t => DateOnly.FromDateTime(t.LastActivity.ToOffset(TimeSpan.FromHours(8)).DateTime))];

        for (int ago = 0; ago <= 20; ago++)
        {
            Assert.Contains(today.AddDays(-ago), days);
        }
    }

    private static string Group(DateOnly day, DateOnly today, DayOfWeek firstDayOfWeek)
    {
        DateOnly weekStart = today.AddDays(-(((int)today.DayOfWeek - (int)firstDayOfWeek + 7) % 7));
        return day >= today ? "today"
            : day == today.AddDays(-1) ? "yesterday"
            : day >= weekStart ? "this week"
            : day >= weekStart.AddDays(-7) ? "last week"
            : day.Year == today.Year && day.Month == today.Month ? "this month"
            : string.Create(CultureInfo.InvariantCulture, $"month {day:yyyy-MM}");
    }

    private static bool HasCjk(string text) => text.Any(c => c is >= '一' and <= '鿿');

    private static IEnumerable<MailFolder> Flatten(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(folder => Flatten(folder.Children).Prepend(folder));

    private static string Describe(IEnumerable<ThreadSummary> threads)
    {
        var text = new StringBuilder();
        foreach (ThreadSummary t in threads)
        {
            text.Append(CultureInfo.InvariantCulture, $"{t.Id.Value}|{t.Account.Value}|{t.Subject}|{t.Snippet}|{t.LastActivity:O}|{t.MessageCount}|");
            text.Append(CultureInfo.InvariantCulture, $"{t.IsUnread}{t.IsStarred}{t.HasAttachments}{t.HasDraft}{t.IsPendingSync}{t.NeedsAttention}|");
            text.AppendJoin(',', t.Senders.Select(s => s.Address)).Append('|').AppendJoin(',', t.Recipients.Select(s => s.Address)).AppendLine();
        }

        return text.ToString();
    }
}
