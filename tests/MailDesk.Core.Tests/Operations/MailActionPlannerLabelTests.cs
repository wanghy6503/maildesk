using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using static MailDesk.Core.Tests.Operations.MailActionFacts;

namespace MailDesk.Core.Tests.Operations;

/// <summary>
/// 策略表中使用標籤的帳號那一欄。這種帳號每封郵件最多一份副本，位置只有所有郵件、垃圾郵件與垃圾桶三種，
/// 所以分類是標籤的加減，刪除與標為垃圾郵件則作用在整個討論串。
/// </summary>
public sealed class MailActionPlannerLabelTests
{
    /// <summary>兩封在所有郵件中、帶有收件匣標籤的郵件，第一封另外帶一個分類標籤；第三封已經在垃圾桶。</summary>
    private static ThreadFacts Mail() => Thread(
        11,
        Labels,
        Message(1, 0, [Copy(AllMail, 20)], [GmailInbox, News]),
        Message(2, 1, [Copy(AllMail, 21)], [GmailInbox]),
        Message(3, 2, [Copy(GmailTrash, 22)]));

    private static ThreadFacts Spam() => Thread(12, Labels, Message(1, 0, [Copy(GmailJunk, 30)]));

    /// <summary>討論串中有一封草稿，它和一般郵件一樣在所有郵件中。</summary>
    private static ThreadFacts WithDraft() => Thread(
        13,
        Labels,
        Message(1, 0, [Copy(AllMail, 20)], [GmailInbox]),
        Message(2, 1, [Copy(AllMail, 23)], [GmailDrafts], draft: true));

    private static ThreadFacts OnlyInAllMail() => Thread(14, Labels, Message(1, 0, [Copy(AllMail, 20)]));

    /// <summary>標為已讀作用在每一份沒有已讀旗標的副本，不管它在所有郵件還是在垃圾郵件。</summary>
    [Fact]
    public void Marking_read_sets_every_unread_copy_wherever_it_sits()
    {
        ThreadFacts unread = Thread(
            15,
            Labels,
            Message(1, 0, [Copy(AllMail, 20, seen: false)], [GmailInbox]),
            Message(2, 1, [Copy(GmailJunk, 30, seen: false)]));

        Assert.Equal(
            "seen+ @AllMail e11 m1u20- | seen+ @GJunk e13 m2u30-",
            Describe(Plan(new MailAction(MailActionKind.MarkRead), UnifiedInbox, unread)));
    }

    public static TheoryData<MailboxView, string> MarkUnreadRows => new()
    {
        // 收件匣的檢視裡，優先取帶有收件匣標籤的最後一封
        { UnifiedInbox, "seen- @AllMail e11 m2u21+" },

        // 標籤的檢視裡，優先取帶有該標籤的最後一封
        { LabelView(News), "seen- @AllMail e11 m1u20+" },

        // 不是單一集合的檢視沒有偏好；垃圾桶裡那一封不可見，不會被選中
        { StarredView, "seen- @AllMail e11 m2u21+" },
        { AllMailView, "seen- @AllMail e11 m2u21+" },
        { SearchResults, "seen- @AllMail e11 m2u21+" },
    };

    [Theory]
    [MemberData(nameof(MarkUnreadRows))]
    public void Marking_unread_picks_one_copy_of_the_last_visible_message(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.MarkUnread), view, Mail())));

    /// <summary>加上星號只加在選出的那一封；移除星號去掉每一份。</summary>
    [Fact]
    public void Starring_adds_one_star_and_unstarring_clears_every_copy()
    {
        Assert.Equal("star+ @AllMail e11 m2u21-", Describe(Plan(new MailAction(MailActionKind.Star), UnifiedInbox, Mail())));

        ThreadFacts starred = Thread(
            16,
            Labels,
            Message(1, 0, [Copy(AllMail, 20, flagged: true)], [GmailInbox]),
            Message(2, 1, [Copy(GmailTrash, 22, flagged: true)]));

        Assert.Equal(
            "star- @AllMail e11 m1u20+ | star- @GTrash e12 m2u22+",
            Describe(Plan(new MailAction(MailActionKind.Unstar), UnifiedInbox, starred)));
    }

    public static TheoryData<MailboxView, string> ArchiveRows => new()
    {
        // 封存就是去掉收件匣標籤，不限定來源：在哪一個檢視都一樣
        { UnifiedInbox, "label-:GInbox @AllMail e11 m1u20+ m2u21+" },
        { LabelView(News), "label-:GInbox @AllMail e11 m1u20+ m2u21+" },
        { StarredView, "label-:GInbox @AllMail e11 m1u20+ m2u21+" },
        { SearchResults, "label-:GInbox @AllMail e11 m1u20+ m2u21+" },

        // 垃圾郵件與垃圾桶的檢視中，封存改為把其中的副本救回所有郵件
        { GmailFolderView(GmailTrash), "move>AllMail @GTrash e12 m3u22" },
    };

    [Theory]
    [MemberData(nameof(ArchiveRows))]
    public void Archiving_removes_the_inbox_label_and_rescues_copies_out_of_the_trash(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.Archive), view, Mail())));

    [Fact]
    public void Archiving_in_the_junk_view_moves_the_copy_back_to_all_mail() =>
        Assert.Equal(
            "move>AllMail @GJunk e13 m1u30",
            Describe(Plan(new MailAction(MailActionKind.Archive), GmailFolderView(GmailJunk), Spam())));

    public static TheoryData<MailboxView, string> DeleteRows => new()
    {
        // 刪除作用在整個討論串，而且記錄每封郵件原本的標籤，復原才補得回來
        { UnifiedInbox, "move>GTrash @AllMail e11 m1u20[GInbox,News] m2u21[GInbox]" },
        { LabelView(News), "move>GTrash @AllMail e11 m1u20[GInbox,News] m2u21[GInbox]" },
        { AllMailFolderView, "move>GTrash @AllMail e11 m1u20[GInbox,News] m2u21[GInbox]" },

        // 垃圾桶的檢視中改為永久刪除
        { GmailFolderView(GmailTrash), "expunge @GTrash e12 m3u22" },
    };

    [Theory]
    [MemberData(nameof(DeleteRows))]
    public void Deleting_moves_the_whole_thread_to_the_trash_and_records_the_labels_it_had(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.Delete), view, Mail())));

    /// <summary>永久刪除作用在討論串在垃圾桶與垃圾郵件中的所有副本。</summary>
    [Fact]
    public void Deleting_permanently_expunges_every_copy_in_the_trash_and_in_junk()
    {
        ThreadFacts discarded = Thread(
            17,
            Labels,
            Message(1, 0, [Copy(AllMail, 20)], [GmailInbox]),
            Message(2, 1, [Copy(GmailTrash, 22)]),
            Message(3, 2, [Copy(GmailJunk, 30)]));

        Assert.Equal(
            "expunge @GTrash e12 m2u22 | expunge @GJunk e13 m3u30",
            Describe(Plan(new MailAction(MailActionKind.DeletePermanently), GmailFolderView(GmailJunk), discarded)));
    }

    /// <summary>標為垃圾郵件也作用在整個討論串，包含已經在垃圾桶中的那一份。</summary>
    [Fact]
    public void Marking_junk_moves_the_whole_thread_including_the_copy_in_the_trash() =>
        Assert.Equal(
            "move>GJunk @AllMail e11 m1u20[GInbox,News] m2u21[GInbox] | move>GJunk @GTrash e12 m3u22[]",
            Describe(Plan(new MailAction(MailActionKind.MarkJunk), UnifiedInbox, Mail())));

    /// <summary>不是垃圾郵件先把副本搬回所有郵件，繫結之後再加上收件匣標籤，郵件因此真的回到收件匣。</summary>
    [Fact]
    public void Marking_not_junk_moves_to_all_mail_and_then_adds_the_inbox_label()
    {
        OperationPlan plan = Plan(new MailAction(MailActionKind.MarkNotJunk), GmailFolderView(GmailJunk), Spam());

        Assert.Equal("move>AllMail @GJunk e13 m1u30 | label+:GInbox @AllMail p0 m1p0-", Describe(plan));
        Assert.Equal(new PlannedCopy(0), plan.Operations[1].DependsOn);
        Assert.Null(plan.Operations[1].Epoch);
        Assert.Equal(AllMail, plan.Operations[1].Folder);
    }

    /// <summary>封存、去掉標籤與丟垃圾桶在使用標籤的帳號中是三件不同的事。</summary>
    [Fact]
    public void Archiving_removing_a_label_and_trashing_are_three_different_operations()
    {
        string archived = Describe(Plan(new MailAction(MailActionKind.Archive), LabelView(News), Mail()));
        string unlabelled = Describe(Plan(new MailAction(MailActionKind.RemoveLabel, News), LabelView(News), Mail()));
        string trashed = Describe(Plan(new MailAction(MailActionKind.Delete), LabelView(News), Mail()));

        Assert.Equal("label-:GInbox @AllMail e11 m1u20+ m2u21+", archived);
        Assert.Equal("label-:News @AllMail e11 m1u20+", unlabelled);
        Assert.Equal("move>GTrash @AllMail e11 m1u20[GInbox,News] m2u21[GInbox]", trashed);
    }

    public static TheoryData<MailboxView, string> MoveToLabelRows => new()
    {
        // 加上目標標籤並只去掉目前的標籤，使用者其他的分類不受影響；
        // 在垃圾郵件或垃圾桶中的郵件先回到所有郵件，繫結後才加上標籤
        {
            UnifiedInbox,
            "label+:Travel @AllMail e11 m1u20- m2u21- | label-:GInbox @AllMail e11 m1u20+ m2u21+ "
            + "| move>AllMail @GTrash e12 m3u22 | label+:Travel @AllMail p2 m3p2-"
        },
        {
            LabelView(News),
            "label+:Travel @AllMail e11 m1u20- m2u21- | label-:News @AllMail e11 m1u20+ "
            + "| move>AllMail @GTrash e12 m3u22 | label+:Travel @AllMail p2 m3p2-"
        },

        // 沒有目前的標籤時去掉收件匣標籤
        {
            StarredView,
            "label+:Travel @AllMail e11 m1u20- m2u21- | label-:GInbox @AllMail e11 m1u20+ m2u21+ "
            + "| move>AllMail @GTrash e12 m3u22 | label+:Travel @AllMail p2 m3p2-"
        },
    };

    [Theory]
    [MemberData(nameof(MoveToLabelRows))]
    public void Moving_to_a_label_adds_it_and_drops_only_the_current_label(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.MoveToLabel, Travel), view, Mail())));

    /// <summary>目的地是收件匣標籤時只加上它，不去掉目前的標籤。</summary>
    [Fact]
    public void Moving_to_the_inbox_label_only_adds_it() =>
        Assert.Equal(
            "move>AllMail @GTrash e12 m3u22 | label+:GInbox @AllMail p0 m3p0-",
            Describe(Plan(new MailAction(MailActionKind.MoveToLabel, GmailInbox), StarredView, Mail())));

    public static TheoryData<MailboxView, string> MoveToAllMailRows => new()
    {
        { LabelView(News), "label-:News @AllMail e11 m1u20+ | move>AllMail @GTrash e12 m3u22" },
        { UnifiedInbox, "label-:GInbox @AllMail e11 m1u20+ m2u21+ | move>AllMail @GTrash e12 m3u22" },
        { StarredView, "label-:GInbox @AllMail e11 m1u20+ m2u21+ | move>AllMail @GTrash e12 m3u22" },
    };

    /// <summary>移到所有郵件就是去掉目前的標籤；在垃圾郵件或垃圾桶中的副本搬回所有郵件。</summary>
    [Theory]
    [MemberData(nameof(MoveToAllMailRows))]
    public void Moving_to_all_mail_drops_the_current_label(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.MoveToFolder, AllMail), view, Mail())));

    /// <summary>所有郵件只能是搬到垃圾桶或垃圾郵件的來源：其他目的地只改變標籤。</summary>
    [Fact]
    public void All_mail_is_only_a_source_for_moving_to_the_trash_or_to_junk()
    {
        Assert.Equal(
            "label+:Travel @AllMail e11 m1u20-",
            Describe(Plan(new MailAction(MailActionKind.MoveToLabel, Travel), AllMailFolderView, OnlyInAllMail())));
        Assert.Equal(
            "move>GTrash @AllMail e11 m1u20[]",
            Describe(Plan(new MailAction(MailActionKind.MoveToFolder, GmailTrash), AllMailFolderView, OnlyInAllMail())));
        Assert.Equal(
            "move>GJunk @AllMail e11 m1u20[]",
            Describe(Plan(new MailAction(MailActionKind.MoveToFolder, GmailJunk), AllMailFolderView, OnlyInAllMail())));
    }

    /// <summary>標籤選擇器只加減標籤，作用在所有郵件中的每封郵件，草稿也包含在內。</summary>
    [Fact]
    public void The_label_picker_adds_or_removes_one_label_on_the_messages_in_all_mail()
    {
        Assert.Equal(
            "label+:Travel @AllMail e11 m1u20- m2u21-",
            Describe(Plan(new MailAction(MailActionKind.AddLabel, Travel), UnifiedInbox, Mail())));
        Assert.Equal(
            "label-:News @AllMail e11 m1u20+",
            Describe(Plan(new MailAction(MailActionKind.RemoveLabel, News), UnifiedInbox, Mail())));
        Assert.Equal(
            "label+:Travel @AllMail e11 m1u20- m2u23-",
            Describe(Plan(new MailAction(MailActionKind.AddLabel, Travel), UnifiedInbox, WithDraft())));
    }

    /// <summary>已經是目標值的郵件不成為目標；全部都是時沒有需要變更。</summary>
    [Fact]
    public void Only_the_messages_whose_label_differs_from_the_target_value_become_targets()
    {
        Assert.Equal("unchanged", Describe(Plan(new MailAction(MailActionKind.AddLabel, GmailInbox), UnifiedInbox, Mail())));
        Assert.Equal("unchanged", Describe(Plan(new MailAction(MailActionKind.RemoveLabel, Travel), UnifiedInbox, Mail())));
    }

    /// <summary>草稿不隨討論串搬移，但標籤與旗標照常跟著改變。</summary>
    [Fact]
    public void A_draft_stays_behind_when_the_thread_is_trashed() =>
        Assert.Equal(
            "move>GTrash @AllMail e11 m1u20[GInbox]",
            Describe(Plan(new MailAction(MailActionKind.Delete), UnifiedInbox, WithDraft())));

    /// <summary>帳號缺少動作需要的集合時略過整個討論串，原因指出缺少哪一個。</summary>
    [Theory]
    [InlineData(MailActionKind.Archive, FolderRole.Archive, SkipReason.NoArchiveFolder)]
    [InlineData(MailActionKind.Archive, FolderRole.Inbox, SkipReason.NoInbox)]
    [InlineData(MailActionKind.Delete, FolderRole.Trash, SkipReason.NoTrashFolder)]
    [InlineData(MailActionKind.MarkJunk, FolderRole.Junk, SkipReason.NoJunkFolder)]
    [InlineData(MailActionKind.MarkNotJunk, FolderRole.Archive, SkipReason.NoArchiveFolder)]
    public void A_thread_is_skipped_when_its_account_lacks_the_collection_the_action_needs(
        MailActionKind kind,
        FolderRole missing,
        SkipReason expected)
    {
        OperationPlan plan = Plan(new MailAction(kind), UnifiedInbox, [Mail()], WithAccounts(LabelAccount(missing)));

        Assert.Equal([new SkippedThread(new ThreadId(11), expected)], plan.Skipped);
        Assert.Empty(plan.Operations);
    }

    /// <summary>目的地屬於其他帳號時略過，原因說明它不屬於這個帳號。</summary>
    [Fact]
    public void A_destination_that_belongs_to_another_account_skips_the_thread() =>
        Assert.Equal("skip OtherAccount", Describe(Plan(new MailAction(MailActionKind.MoveToLabel, Work), UnifiedInbox, Mail())));

    /// <summary>寄件備份與草稿不是搬移的目的地，介面不提供它們，策略也拒絕。</summary>
    [Theory]
    [InlineData(MailActionKind.MoveToFolder)]
    [InlineData(MailActionKind.DropOn)]
    public void Sent_and_drafts_are_never_move_destinations(MailActionKind kind)
    {
        Assert.Throws<ArgumentException>(() => Plan(new MailAction(kind, GmailSent), UnifiedInbox, Mail()));
        Assert.Throws<ArgumentException>(() => Plan(new MailAction(kind, GmailDrafts), UnifiedInbox, Mail()));
    }
}
