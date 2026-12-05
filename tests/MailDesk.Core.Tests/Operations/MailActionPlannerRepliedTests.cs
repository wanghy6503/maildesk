using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using static MailDesk.Core.Tests.Operations.MailActionFacts;

namespace MailDesk.Core.Tests.Operations;

/// <summary>
/// 寄出回覆或轉寄之後的兩列策略：標上已回覆與標上已轉寄只作用在指定的那一封郵件，它每一份還沒有該旗標的副本都加上旗標，
/// 不論檢視與副本所在的資料夾；討論串中的其他郵件不動。
/// </summary>
public sealed class MailActionPlannerRepliedTests
{
    private static readonly MessageId Source = new(2);

    /// <summary>來源郵件（第 2 封）在收件匣與一般資料夾各有一份；第 1 封是同一個討論串中較早的郵件。</summary>
    private static ThreadFacts Replied(bool inboxAnswered = false, bool inboxForwarded = false) => Thread(
        1,
        Folders,
        Message(1, 0, [Copy(Inbox, 5)]),
        Message(2, 1, [Copy(Inbox, 6, answered: inboxAnswered, forwarded: inboxForwarded), Copy(Work, 16)]));

    public static TheoryData<MailActionKind, bool, bool, string> FolderRows => new()
    {
        // 每一份副本都加上，其他郵件不動
        { MailActionKind.MarkAnswered, false, false, "answered+ @Inbox e1 m2u6- | answered+ @Work e7 m2u16-" },
        { MailActionKind.MarkForwarded, false, false, "forwarded+ @Inbox e1 m2u6- | forwarded+ @Work e7 m2u16-" },

        // 已經有該旗標的副本不是目標；另一個旗標不算
        { MailActionKind.MarkAnswered, true, false, "answered+ @Work e7 m2u16-" },
        { MailActionKind.MarkForwarded, true, false, "forwarded+ @Inbox e1 m2u6- | forwarded+ @Work e7 m2u16-" },
        { MailActionKind.MarkForwarded, false, true, "forwarded+ @Work e7 m2u16-" },
    };

    /// <summary>不使用標籤的帳號：來源郵件每一份還沒有旗標的副本成為一個設定旗標的目標，依資料夾分成操作。</summary>
    [Theory]
    [MemberData(nameof(FolderRows))]
    public void Marking_the_source_sets_the_flag_on_each_of_its_copies_that_lacks_it(MailActionKind kind, bool inboxAnswered, bool inboxForwarded, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(kind, message: Source), AllMailView, Replied(inboxAnswered, inboxForwarded))));

    public static TheoryData<MailboxView> Views => new()
    {
        AllMailView,
        UnifiedInbox,
        FolderView(Work),
        FolderView(Archive),
        StarredView,
        SearchResults,
    };

    /// <summary>旗標屬於每一份副本，所以檢視不影響目標：寄出後的處理以沒有資料夾的檢視執行，其他檢視也得到同樣的計畫。</summary>
    [Theory]
    [MemberData(nameof(Views))]
    public void The_view_does_not_change_which_copies_are_marked(MailboxView view) =>
        Assert.Equal(
            "answered+ @Inbox e1 m2u6- | answered+ @Work e7 m2u16-",
            Describe(Plan(new MailAction(MailActionKind.MarkAnswered, message: Source), view, Replied())));

    /// <summary>每一份都已經有旗標時沒有需要變更（例如重新啟動之後再處理一次）。</summary>
    [Fact]
    public void A_source_already_marked_on_every_copy_is_unchanged()
    {
        ThreadFacts thread = Thread(1, Folders, Message(2, 1, [Copy(Inbox, 6, answered: true), Copy(Work, 16, answered: true)]));

        OperationPlan plan = Plan(new MailAction(MailActionKind.MarkAnswered, message: Source), AllMailView, thread);

        Assert.Equal("unchanged", Describe(plan));
        Assert.Equal([new ThreadId(1)], plan.Unchanged);
    }

    /// <summary>來源郵件已不在討論串中（被移到別的討論串或已清除）時沒有需要變更，不會改到其他郵件。</summary>
    [Fact]
    public void A_source_no_longer_in_the_thread_changes_nothing() =>
        Assert.Equal("unchanged", Describe(Plan(new MailAction(MailActionKind.MarkForwarded, message: new MessageId(99)), AllMailView, Replied())));

    /// <summary>使用標籤的帳號：郵件在所有郵件中只有一份副本，旗標加在它上面。</summary>
    [Fact]
    public void A_gmail_source_is_marked_on_its_all_mail_copy() =>
        Assert.Equal(
            "forwarded+ @AllMail e11 m2u30-",
            Describe(Plan(
                new MailAction(MailActionKind.MarkForwarded, message: Source),
                AllMailView,
                Thread(3, Labels, Message(2, 1, [Copy(AllMail, 30)], [GmailInbox])))));

    /// <summary>來源郵件剛被搬移、目的地的副本還沒繫結時，旗標以那份待定副本為目標，相依於那個搬移。</summary>
    [Fact]
    public void A_source_whose_copy_is_still_pending_is_marked_after_the_move() =>
        Assert.Equal(
            "answered+ @Archive j5 m2j5-",
            Describe(Plan(new MailAction(MailActionKind.MarkAnswered, message: Source), AllMailView, Thread(1, Folders, Message(2, 1, [Pending(5, Archive)])))));

    /// <summary>帳號不能操作（停用或範例資料）時略過，不寫入任何操作。</summary>
    [Fact]
    public void A_source_in_an_account_that_cannot_operate_is_skipped() =>
        Assert.Equal(
            "skip AccountUnavailable",
            Describe(Plan(new MailAction(MailActionKind.MarkAnswered, message: Source), AllMailView, [Replied()], WithAccounts(FolderAccount(canOperate: false)))));

    /// <summary>標上已回覆或已轉寄一定指定單一郵件，也不帶目的地。</summary>
    [Theory]
    [InlineData(MailActionKind.MarkAnswered)]
    [InlineData(MailActionKind.MarkForwarded)]
    public void Marking_replied_needs_exactly_one_named_message(MailActionKind kind)
    {
        Assert.Throws<ArgumentException>(() => new MailAction(kind));
        Assert.Throws<ArgumentException>(() => new MailAction(kind, target: Inbox, message: Source));
        Assert.Equal(Source, new MailAction(kind, message: Source).Message);
    }

    /// <summary>實際執行的動作就是它自己，批次的說明因此是「標上已回覆」或「標上已轉寄」。</summary>
    [Theory]
    [InlineData(MailActionKind.MarkAnswered)]
    [InlineData(MailActionKind.MarkForwarded)]
    public void Marking_replied_resolves_to_itself(MailActionKind kind) =>
        Assert.Equal(kind, MailActionPlanner.ResolveKind(new MailAction(kind, message: Source), AllMailView, FolderAccount()));
}
