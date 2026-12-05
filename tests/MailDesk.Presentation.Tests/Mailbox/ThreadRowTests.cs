using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Tests.Reading;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Mailbox;

public sealed class ThreadRowTests
{
    private static readonly DateTimeOffset Now = FixedTimeProvider.Thursday;
    private static readonly TimeZoneInfo Zone = FixedTimeProvider.Taipei;

    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");
    private static readonly EmailAddress Bob = new("黃柏翰", "bohan@example.com");
    private static readonly EmailAddress Carol = new("吳品妍", "pinyan@example.org");
    private static readonly EmailAddress Dave = new("蔡承恩", "chengen@example.com");

    [Fact]
    public void One_participant_shows_the_name()
    {
        using CultureScope culture = CultureScope.Chinese();

        Assert.Equal("張郁庭", ThreadRowText.Participants(Mail.Thread(1, senders: [Alice])));
    }

    [Fact]
    public void A_missing_name_falls_back_to_the_address()
    {
        using CultureScope culture = CultureScope.Chinese();

        Assert.Equal("billing@example.net", ThreadRowText.Participants(Mail.Thread(1, senders: [new EmailAddress(null, "billing@example.net")])));
        Assert.Equal("blank@example.net", ThreadRowText.Participants(Mail.Thread(1, senders: [new EmailAddress(" ", "blank@example.net")])));
    }

    [Fact]
    public void Several_participants_show_the_first_two_and_count_the_rest()
    {
        using CultureScope culture = CultureScope.Chinese();

        Assert.Equal("張郁庭、黃柏翰", ThreadRowText.Participants(Mail.Thread(1, senders: [Alice, Bob])));
        Assert.Equal("張郁庭、黃柏翰 與另外 2 人", ThreadRowText.Participants(Mail.Thread(1, senders: [Alice, Bob, Carol, Dave])));
    }

    [Fact]
    public void Threads_sent_only_by_the_user_show_the_recipients()
    {
        using CultureScope culture = CultureScope.Chinese();

        Assert.Equal("收件者：吳品妍、蔡承恩", ThreadRowText.Participants(Mail.Thread(1, senders: [], recipients: [Carol, Dave])));
        Assert.Equal("（沒有收件者）", ThreadRowText.Participants(Mail.Thread(1, senders: [], recipients: [])));
    }

    [Fact]
    public void The_accounts_own_address_is_shown_as_me()
    {
        using CultureScope culture = CultureScope.Chinese();
        var self = new EmailAddress("青嶼科技", Mail.WorkAccount.Address);

        Assert.Equal("我", ThreadRowText.Participants(Mail.Thread(1, senders: [self]), ThreadRowText.OwnAddresses(Mail.WorkAccount)));
        Assert.Equal(
            "我、張郁庭",
            ThreadRowText.Participants(Mail.Thread(1, senders: [self, Alice]), ThreadRowText.OwnAddresses(Mail.WorkAccount)));
        Assert.Equal(
            "收件者：我",
            ThreadRowText.Participants(Mail.Thread(1, senders: [], recipients: [self]), ThreadRowText.OwnAddresses(Mail.WorkAccount)));
    }

    [Fact]
    public void The_accounts_own_address_is_matched_without_regard_to_case()
    {
        using CultureScope culture = CultureScope.Chinese();
        var shouting = new EmailAddress("青嶼科技", Mail.WorkAccount.Address.ToUpperInvariant());

        Assert.Equal("我", ThreadRowText.Participants(Mail.Thread(1, senders: [shouting]), ThreadRowText.OwnAddresses(Mail.WorkAccount)));
    }

    [Fact]
    public void Another_accounts_address_is_not_shown_as_me()
    {
        using CultureScope culture = CultureScope.Chinese();
        var other = new EmailAddress("個人信箱", Mail.PersonalAccount.Address);

        Assert.Equal("個人信箱", ThreadRowText.Participants(Mail.Thread(1, senders: [other]), ThreadRowText.OwnAddresses(Mail.WorkAccount)));
    }

    [Fact]
    public async Task Rows_show_me_for_the_account_the_thread_belongs_to()
    {
        using CultureScope culture = CultureScope.Chinese();
        var self = new EmailAddress("青嶼科技", Mail.WorkAccount.Address);

        ThreadRowViewModel row = await Row(Mail.Thread(1, account: Mail.Work, senders: [self, Alice]), showsAccount: false);

        Assert.Equal("我、張郁庭", row.Participants);
    }

    [Fact]
    public void Participant_summaries_follow_the_interface_language()
    {
        using CultureScope culture = CultureScope.English();

        Assert.Equal("張郁庭, 黃柏翰 and 2 more", ThreadRowText.Participants(Mail.Thread(1, senders: [Alice, Bob, Carol, Dave])));
        Assert.Equal("To: 吳品妍", ThreadRowText.Participants(Mail.Thread(1, senders: [], recipients: [Carol])));
    }

    [Theory]
    [InlineData(0, "t")]
    [InlineData(1, "ddd")]
    [InlineData(6, "ddd")]
    [InlineData(7, "M")]
    [InlineData(300, "M")]
    [InlineData(400, "d")]
    public void The_time_shows_hours_today_the_weekday_within_six_days_the_date_this_year_and_the_full_date_before(int daysAgo, string format)
    {
        using CultureScope culture = CultureScope.Chinese();
        DateTimeOffset time = new DateTimeOffset(2026, 12, 24, 9, 5, 0, TimeSpan.FromHours(8)).AddDays(-daysAgo);

        string text = ThreadRowText.Time(time, Now, Zone);

        Assert.Equal(time.DateTime.ToString(format, CultureInfo.CurrentCulture), text);
    }

    [Fact]
    public void The_day_boundary_follows_the_users_time_zone()
    {
        using CultureScope culture = CultureScope.Chinese();
        var justAfterMidnight = new DateTimeOffset(2026, 12, 24, 0, 10, 0, TimeSpan.FromHours(8));
        var lateYesterday = new DateTimeOffset(2026, 12, 23, 23, 50, 0, TimeSpan.FromHours(8));

        Assert.Equal(justAfterMidnight.DateTime.ToString("t", CultureInfo.CurrentCulture), ThreadRowText.Time(justAfterMidnight.ToUniversalTime(), Now, Zone));
        Assert.Equal(lateYesterday.DateTime.ToString("ddd", CultureInfo.CurrentCulture), ThreadRowText.Time(lateYesterday.ToUniversalTime(), Now, Zone));
    }

    [Fact]
    public void The_full_time_includes_the_date_and_the_time()
    {
        using CultureScope culture = CultureScope.Chinese();
        var time = new DateTimeOffset(2025, 3, 4, 14, 32, 0, TimeSpan.FromHours(8));

        Assert.Equal(time.DateTime.ToString("f", CultureInfo.CurrentCulture), ThreadRowText.FullTime(time, Zone));
    }

    [Fact]
    public async Task The_automation_name_lists_only_the_states_that_apply_in_the_design_order()
    {
        using CultureScope culture = CultureScope.Chinese();
        ThreadSummary summary = Mail.Thread(
            1,
            Now.AddHours(-1),
            subject: "合約草案",
            senders: [Alice],
            messageCount: 3,
            unread: true,
            starred: true,
            attachments: true,
            draft: true,
            pendingSync: true,
            needsAttention: true);
        ThreadRowViewModel row = await Row(summary, showsAccount: true);

        Assert.Equal(
            string.Join("，", "未讀", "張郁庭", "合約草案", row.FullTimeText, "3 封郵件", "含草稿", "有附件", "已加星號", "這個變更還沒有送到伺服器。", "需要處理", "青嶼科技"),
            row.AutomationName);
    }

    [Fact]
    public async Task The_automation_name_of_a_plain_thread_is_sender_subject_and_time()
    {
        using CultureScope culture = CultureScope.Chinese();
        ThreadRowViewModel row = await Row(Mail.Thread(1, Now.AddHours(-1), subject: "週會議程", senders: [Bob]), showsAccount: false);

        Assert.Equal(string.Join("，", "黃柏翰", "週會議程", row.FullTimeText), row.AutomationName);
    }

    [Fact]
    public async Task A_thread_without_a_subject_says_so_and_a_missing_body_shows_no_snippet()
    {
        using CultureScope culture = CultureScope.Chinese();
        ThreadRowViewModel row = await Row(Mail.Thread(1, subject: string.Empty, snippet: null), showsAccount: false);

        Assert.Equal("（沒有主旨）", row.Subject);
        Assert.False(row.HasSubject);
        Assert.Null(row.Snippet);
    }

    [Fact]
    public async Task The_message_count_is_shown_only_for_more_than_one_message()
    {
        using CultureScope culture = CultureScope.Chinese();

        Assert.False((await Row(Mail.Thread(1, messageCount: 1), showsAccount: false)).ShowsMessageCount);
        Assert.True((await Row(Mail.Thread(1, messageCount: 2), showsAccount: false)).ShowsMessageCount);
    }

    [Fact]
    public async Task A_row_exposes_every_state_of_its_thread()
    {
        using CultureScope culture = CultureScope.Chinese();
        ThreadRowViewModel row = await Row(
            Mail.Thread(1, unread: true, starred: true, attachments: true, draft: true, pendingSync: true, needsAttention: true),
            showsAccount: true);

        Assert.True(row.IsUnread && row.IsStarred && row.HasAttachments && row.HasDraft && row.IsPendingSync && row.NeedsAttention);
        Assert.True(row.ShowsAccount);
        Assert.Equal("青嶼科技", row.AccountName);
        Assert.Equal(1, row.AccountColor);
    }

    // 經由清單產生一列，與實際使用的路徑相同；待同步的圖示在變更建立一段時間之後才顯示，所以讓時間前進到那之後
    private static async Task<ThreadRowViewModel> Row(ThreadSummary summary, bool showsAccount)
    {
        var workspace = new WorkspaceContext(showsAccount ? Inbox : new MailboxView(MailboxViewKind.UnifiedInbox, Mail.Work));
        var source = new FakeThreadSource { Data = _ => [summary] };
        var directory = new FakeDirectory();
        var time = new ManualTimeProvider(Now);
        using var list = new ThreadListViewModel(workspace, source, directory, Mail.NoSync(), time, new InlineSynchronizationContext());
        await list.ActivateAsync(TestContext.Current.CancellationToken);
        time.Advance(PendingSyncTracker.Delay);
        return list.Rows.Single();
    }
}
