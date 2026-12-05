using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using static MailDesk.Core.Tests.Operations.MailActionFacts;

namespace MailDesk.Core.Tests.Operations;

/// <summary>
/// 一個批次怎麼組成：跨帳號、合法的多份副本、日誌中已經存在的待定副本、逐封的命令、
/// 從這個檢視移除與拖放的轉換，以及略過的原因。
/// </summary>
public sealed class MailActionPlannerBatchTests
{
    private static ThreadFacts FolderThread() => Thread(1, Folders, Message(1, 0, [Copy(Inbox, 5, seen: false)]));

    private static ThreadFacts LabelThread() => Thread(11, Labels, Message(1, 0, [Copy(AllMail, 20, seen: false)], [GmailInbox]));

    /// <summary>作用對象跨多個帳號時，每個帳號各自產生操作，全部屬於同一個批次。</summary>
    [Fact]
    public void Each_account_produces_its_own_operations_in_one_batch()
    {
        OperationPlan plan = Plan(new MailAction(MailActionKind.MarkRead), UnifiedInbox, [FolderThread(), LabelThread()], Both);

        Assert.Equal(
            "seen+ @Inbox e1 m1u5- | seen+ @AllMail e11 m1u20-",
            string.Join(" | ", plan.Operations.Select(Describe)));
        Assert.Equal([Folders, Labels], plan.Operations.Select(operation => operation.Account));
        Assert.Equal([new ThreadId(1), new ThreadId(11)], plan.Changed);
    }

    /// <summary>一個帳號缺少資料夾時只略過它的討論串，其他帳號照常執行。</summary>
    [Fact]
    public void One_account_without_an_archive_folder_does_not_stop_the_others()
    {
        OperationPlan plan = Plan(
            new MailAction(MailActionKind.Archive),
            UnifiedInbox,
            [FolderThread(), LabelThread()],
            WithAccounts(FolderAccount(FolderRole.Archive), LabelAccount()));

        Assert.Equal([new SkippedThread(new ThreadId(1), SkipReason.NoArchiveFolder)], plan.Skipped);
        Assert.Equal([new ThreadId(11)], plan.Changed);
        Assert.Equal("label-:GInbox @AllMail e11 m1u20+", Describe(plan.Operations[0]));
    }

    /// <summary>不能操作的帳號（停用或範例資料）的討論串略過，原因指出帳號不可用。</summary>
    [Fact]
    public void A_thread_of_an_account_that_cannot_be_operated_is_skipped()
    {
        OperationPlan plan = Plan(
            new MailAction(MailActionKind.MarkRead),
            UnifiedInbox,
            [FolderThread(), LabelThread()],
            WithAccounts(FolderAccount(canOperate: false), LabelAccount()));

        Assert.Equal([new SkippedThread(new ThreadId(1), SkipReason.AccountUnavailable)], plan.Skipped);
        Assert.Equal([new ThreadId(11)], plan.Changed);
    }

    /// <summary>檢視指名的集合不屬於討論串的帳號時略過，拖放到其他帳號的目標也一樣。</summary>
    [Fact]
    public void A_thread_of_another_account_is_skipped()
    {
        Assert.Equal("skip OtherAccount", Describe(Plan(new MailAction(MailActionKind.Archive), FolderView(Work), LabelThread())));
        Assert.Equal("skip OtherAccount", Describe(Plan(new MailAction(MailActionKind.DropOn, Work), UnifiedInbox, LabelThread())));
    }

    /// <summary>同一封郵件在同一個資料夾中的兩份合法副本都是目標，而且只各出現一次。</summary>
    [Fact]
    public void Two_lawful_copies_of_one_message_in_one_folder_are_both_targets()
    {
        ThreadFacts twice = Thread(
            20,
            Folders,
            Message(1, 0, [Copy(Inbox, 5, seen: false, flagged: true), Copy(Inbox, 6, seen: false, flagged: true)]));

        Assert.Equal("seen+ @Inbox e1 m1u5- m1u6-", Describe(Plan(new MailAction(MailActionKind.MarkRead), UnifiedInbox, twice)));
        Assert.Equal("star- @Inbox e1 m1u5+ m1u6+", Describe(Plan(new MailAction(MailActionKind.Unstar), UnifiedInbox, twice)));

        OperationPlan archived = Plan(new MailAction(MailActionKind.Archive), UnifiedInbox, twice);
        Assert.Equal("move>Archive @Inbox e1 m1u5 m1u6", Describe(archived));
        Assert.Equal(2, archived.Operations[0].Targets.Count);
    }

    /// <summary>加上星號只加在一份副本上，即使那封郵件在同一個資料夾中有兩份。</summary>
    [Fact]
    public void Starring_a_message_with_two_copies_adds_one_star()
    {
        ThreadFacts twice = Thread(20, Folders, Message(1, 0, [Copy(Inbox, 5), Copy(Inbox, 6)]));

        Assert.Equal("star+ @Inbox e1 m1u5-", Describe(Plan(new MailAction(MailActionKind.Star), UnifiedInbox, twice)));
    }

    /// <summary>同一封郵件帶多個標籤時，去掉一個不影響其他的；搬到垃圾桶則記錄全部。</summary>
    [Fact]
    public void A_message_with_several_labels_keeps_the_others_and_records_them_all_when_trashed()
    {
        ThreadFacts many = Thread(21, Labels, Message(1, 0, [Copy(AllMail, 20)], [GmailInbox, News, Travel]));

        Assert.Equal(
            "label-:News @AllMail e11 m1u20+",
            Describe(Plan(new MailAction(MailActionKind.RemoveLabel, News), UnifiedInbox, many)));
        Assert.Equal(
            "move>GTrash @AllMail e11 m1u20[GInbox,News,Travel]",
            Describe(Plan(new MailAction(MailActionKind.Delete), UnifiedInbox, many)));
    }

    /// <summary>
    /// 以日誌中的搬移產生的待定副本為目標的操作，資料夾是那個搬移的目的地，沒有世代，
    /// 而且相依於那個搬移。
    /// </summary>
    [Fact]
    public void An_operation_on_a_pending_copy_names_its_destination_and_depends_on_the_move()
    {
        ThreadFacts moving = Thread(
            22,
            Folders,
            Message(1, 0, [Copy(Inbox, 5, seen: false), Pending(42, Archive, seen: false)]));

        OperationPlan plan = Plan(new MailAction(MailActionKind.MarkRead), UnifiedInbox, moving);

        Assert.Equal("seen+ @Inbox e1 m1u5- | seen+ @Archive j42 m1j42-", Describe(plan));
        Assert.Equal(Archive, plan.Operations[1].Folder);
        Assert.Null(plan.Operations[1].Epoch);
        Assert.Equal(new PendingCopy(42), plan.Operations[1].DependsOn);
    }

    /// <summary>待定副本也可以是搬移的目標：它所在的資料夾就是產生它的搬移的目的地。</summary>
    [Fact]
    public void A_pending_copy_can_be_moved_again()
    {
        ThreadFacts moving = Thread(23, Folders, Message(1, 0, [Pending(42, Archive)]));

        OperationPlan plan = Plan(new MailAction(MailActionKind.Delete), FolderView(Archive), moving);

        Assert.Equal("move>Trash @Archive j42 m1j42", Describe(plan));
        Assert.Equal(new PendingCopy(42), plan.Operations[0].DependsOn);
    }

    /// <summary>
    /// 同一封郵件的兩份副本被一起搬移時，投影中有兩份相同的待定副本；一個待定副本的目標已經指它們全部，
    /// 所以計畫中只有一個目標（不會因為重複的目標而無法建立操作）。
    /// </summary>
    [Fact]
    public void Two_pending_copies_of_one_message_from_the_same_move_are_one_target()
    {
        ThreadFacts moving = Thread(
            25,
            Folders,
            Message(1, 0, [Pending(42, Archive, seen: false), Pending(42, Archive, seen: false)]));

        OperationPlan plan = Plan(new MailAction(MailActionKind.MarkRead), FolderView(Archive), moving);

        Assert.Equal("seen+ @Archive j42 m1j42-", Describe(plan));
    }

    /// <summary>同樣的事實一定得到同樣的計畫，不受副本在清單中的順序影響。</summary>
    [Fact]
    public void The_same_facts_always_give_the_same_plan_whatever_order_the_copies_arrive_in()
    {
        ThreadFacts forwards = Thread(
            24,
            Folders,
            Message(1, 0, [Copy(Inbox, 6, seen: false), Copy(Work, 16, seen: false), Copy(Inbox, 5, seen: false)]));
        ThreadFacts backwards = Thread(
            24,
            Folders,
            Message(1, 0, [Copy(Work, 16, seen: false), Copy(Inbox, 5, seen: false), Copy(Inbox, 6, seen: false)]));

        string expected = "seen+ @Inbox e1 m1u5- m1u6- | seen+ @Work e7 m1u16-";
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.MarkRead), UnifiedInbox, forwards)));
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.MarkRead), UnifiedInbox, backwards)));
    }

    /// <summary>逐封的命令只作用在指定的那一封郵件，不是討論串選出來的那一封。</summary>
    [Fact]
    public void A_single_message_command_acts_on_that_message_only()
    {
        ThreadFacts pair = Thread(
            25,
            Folders,
            Message(1, 0, [Copy(Inbox, 5)]),
            Message(2, 1, [Copy(Inbox, 6, flagged: true)]));

        Assert.Equal(
            "seen- @Inbox e1 m1u5+",
            Describe(Plan(new MailAction(MailActionKind.MarkUnread, message: new MessageId(1)), UnifiedInbox, pair)));
        Assert.Equal(
            "move>Trash @Inbox e1 m1u5",
            Describe(Plan(new MailAction(MailActionKind.Delete, message: new MessageId(1)), UnifiedInbox, pair)));
        Assert.Equal(
            "star- @Inbox e1 m2u6+",
            Describe(Plan(new MailAction(MailActionKind.Unstar, message: new MessageId(2)), UnifiedInbox, pair)));
    }

    /// <summary>逐封的加上星號看的是這封郵件有沒有星號，不是整個討論串。</summary>
    [Fact]
    public void Starring_a_single_message_looks_at_that_message_only()
    {
        ThreadFacts pair = Thread(
            26,
            Folders,
            Message(1, 0, [Copy(Inbox, 5)]),
            Message(2, 1, [Copy(Inbox, 6, flagged: true)]));

        Assert.Equal("unchanged", Describe(Plan(new MailAction(MailActionKind.Star), UnifiedInbox, pair)));
        Assert.Equal(
            "star+ @Inbox e1 m1u5-",
            Describe(Plan(new MailAction(MailActionKind.Star, message: new MessageId(1)), UnifiedInbox, pair)));
    }

    // ── 從這個檢視移除 ──────────────────────────────────────────────────

    /// <summary>一封在收件匣、一般資料夾與封存資料夾都有副本、而且有星號的郵件。</summary>
    private static ThreadFacts Spread() => Thread(
        30,
        Folders,
        Message(1, 0, [Copy(Inbox, 5, flagged: true), Copy(Work, 16), Copy(Archive, 25)]));

    public static TheoryData<MailboxView, string> RemoveFromFolderViewRows => new()
    {
        // 收件匣、一般資料夾與搜尋結果是封存
        { UnifiedInbox, "move>Archive @Inbox e1 m1u5" },
        { FolderView(Inbox), "move>Archive @Inbox e1 m1u5" },
        { FolderView(Work), "move>Archive @Work e7 m1u16" },
        { SearchResults, "move>Archive @Inbox e1 m1u5" },

        // 封存資料夾與所有郵件檢視是刪除
        { FolderView(Archive), "move>Trash @Archive e2 m1u25" },
        { AllMailView, "move>Trash @Inbox e1 m1u5 | move>Trash @Archive e2 m1u25 | move>Trash @Work e7 m1u16" },

        // 星號檢視是明確地移除星號，不是切換
        { StarredView, "star- @Inbox e1 m1u5+" },

        // 寄件備份、草稿、垃圾郵件與垃圾桶沒有定義移除的意義
        { SentView, "skip NotApplicableInView" },
        { DraftsView, "skip NotApplicableInView" },
        { FolderView(Junk), "skip NotApplicableInView" },
        { FolderView(Trash), "skip NotApplicableInView" },
    };

    [Theory]
    [MemberData(nameof(RemoveFromFolderViewRows))]
    public void Removing_from_a_view_of_a_folder_account_becomes_archive_delete_or_unstar(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.RemoveFromView), view, Spread())));

    /// <summary>標籤帳號的一封郵件，在所有郵件中、帶有收件匣與一個分類標籤、而且有星號。</summary>
    private static ThreadFacts Labelled() => Thread(
        31,
        Labels,
        Message(1, 0, [Copy(AllMail, 20, flagged: true)], [GmailInbox, News]));

    public static TheoryData<MailboxView, string> RemoveFromLabelViewRows => new()
    {
        { UnifiedInbox, "label-:GInbox @AllMail e11 m1u20+" },
        { SearchResults, "label-:GInbox @AllMail e11 m1u20+" },

        // 標籤的檢視只去掉目前的標籤，不連帶封存
        { LabelView(News), "label-:News @AllMail e11 m1u20+" },

        // 所有郵件（資料夾與跨帳號檢視）是刪除
        { AllMailFolderView, "move>GTrash @AllMail e11 m1u20[GInbox,News]" },
        { AllMailView, "move>GTrash @AllMail e11 m1u20[GInbox,News]" },

        { StarredView, "star- @AllMail e11 m1u20+" },
        { GmailFolderView(GmailTrash), "skip NotApplicableInView" },
        { GmailFolderView(GmailJunk), "skip NotApplicableInView" },
    };

    [Theory]
    [MemberData(nameof(RemoveFromLabelViewRows))]
    public void Removing_from_a_view_of_a_label_account_drops_only_the_current_label(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.RemoveFromView), view, Labelled())));

    // ── 拖放 ────────────────────────────────────────────────────────────

    public static TheoryData<FolderId, string> DropOnFolderAccountRows => new()
    {
        { Archive, "move>Archive @Inbox e1 m1u5" },
        { Other, "move>Other @Inbox e1 m1u5" },
        { Trash, "move>Trash @Inbox e1 m1u5" },
        { Junk, "move>Junk @Inbox e1 m1u5" },
    };

    /// <summary>拖到資料夾窗格的項目依它的角色轉成移動、刪除或標為垃圾郵件，來源仍是檢視的資料夾。</summary>
    [Theory]
    [MemberData(nameof(DropOnFolderAccountRows))]
    public void Dropping_on_a_folder_moves_the_copies_of_the_current_view(FolderId destination, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.DropOn, destination), UnifiedInbox, FolderThread())));

    /// <summary>拖到標籤加上它並去掉目前的標籤；拖到收件匣標籤只加上收件匣標籤。</summary>
    [Fact]
    public void Dropping_on_a_label_adds_it_and_drops_the_current_one()
    {
        Assert.Equal(
            "label+:Travel @AllMail e11 m1u20- | label-:News @AllMail e11 m1u20+",
            Describe(Plan(new MailAction(MailActionKind.DropOn, Travel), LabelView(News), Labelled())));
        Assert.Equal(
            "label-:News @AllMail e11 m1u20+",
            Describe(Plan(new MailAction(MailActionKind.DropOn, AllMail), LabelView(News), Labelled())));
    }

    /// <summary>從垃圾桶拖到標籤：先回到所有郵件，繫結之後才加上標籤。</summary>
    [Fact]
    public void Dropping_a_trashed_thread_on_a_label_brings_it_back_to_all_mail_first()
    {
        ThreadFacts trashed = Thread(32, Labels, Message(1, 0, [Copy(GmailTrash, 22)]));

        Assert.Equal(
            "move>AllMail @GTrash e12 m1u22 | label+:Travel @AllMail p0 m1p0-",
            Describe(Plan(new MailAction(MailActionKind.DropOn, Travel), GmailFolderView(GmailTrash), trashed)));
    }
}
