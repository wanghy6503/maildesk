using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using static MailDesk.Core.Tests.Operations.MailActionFacts;

namespace MailDesk.Core.Tests.Operations;

/// <summary>
/// 策略表中不使用標籤的帳號那一欄，以及它依賴的來源範圍：搬移類的動作只處理檢視所在資料夾的副本，
/// 這是資料夾式用戶端的慣例，也避免把已歸檔或已刪除的副本一起搬走。
/// </summary>
public sealed class MailActionPlannerFolderTests
{
    /// <summary>收件匣有兩封、垃圾桶有一封不可見的郵件；第二封另外歸檔在一般資料夾中。</summary>
    private static ThreadFacts Mixed() => Thread(
        1,
        Folders,
        Message(1, 0, [Copy(Inbox, 5, seen: false)]),
        Message(2, 1, [Copy(Inbox, 6), Copy(Work, 16)]),
        Message(3, 2, [Copy(Trash, 7)]));

    /// <summary>討論串中有一封草稿，而且草稿和一般郵件一樣放在收件匣。</summary>
    private static ThreadFacts WithDraft() => Thread(
        5,
        Folders,
        Message(1, 0, [Copy(Inbox, 5)]),
        Message(2, 1, [Copy(Inbox, 9, seen: false)], draft: true));

    public static TheoryData<MailboxView, string> MarkReadRows => new()
    {
        { UnifiedInbox, "seen+ @Inbox e1 m1u5-" },
        { FolderView(Work), "seen+ @Inbox e1 m1u5-" },
        { StarredView, "seen+ @Inbox e1 m1u5-" },
        { SearchResults, "seen+ @Inbox e1 m1u5-" },
    };

    /// <summary>標為已讀作用在討論串中每封未讀郵件的每一份副本，與檢視無關。</summary>
    [Theory]
    [MemberData(nameof(MarkReadRows))]
    public void Marking_read_sets_every_unread_copy_of_the_thread_whatever_the_view(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.MarkRead), view, Mixed())));

    /// <summary>整個討論串已經讀過時沒有需要變更。</summary>
    [Fact]
    public void Marking_read_a_thread_that_is_already_read_changes_nothing()
    {
        ThreadFacts read = Thread(1, Folders, Message(1, 0, [Copy(Inbox, 5)]));

        OperationPlan plan = Plan(new MailAction(MailActionKind.MarkRead), UnifiedInbox, read);

        Assert.Equal("unchanged", Describe(plan));
        Assert.Equal([new ThreadId(1)], plan.Unchanged);
        Assert.Empty(plan.Changed);
    }

    public static TheoryData<MailboxView, string> MarkUnreadRows => new()
    {
        // 檢視是集合時優先取屬於該集合的最後一封，副本優先取來源範圍中的
        { UnifiedInbox, "seen- @Inbox e1 m2u6+" },
        { FolderView(Work), "seen- @Work e7 m2u16+" },

        // 不是單一集合的檢視沒有偏好，取討論串最後一封可見的郵件與它排序最前的副本
        { StarredView, "seen- @Inbox e1 m2u6+" },
        { AllMailView, "seen- @Inbox e1 m2u6+" },
        { SearchResults, "seen- @Inbox e1 m2u6+" },

        // 垃圾桶中那一封不可見，不會被選中；那封郵件在來源範圍中沒有副本時退回它的任一份副本
        { FolderView(Trash), "seen- @Inbox e1 m2u6+" },
    };

    /// <summary>標為未讀只讓一封郵件的一份副本變成未讀，一封未讀已經讓整個討論串成為未讀。</summary>
    [Theory]
    [MemberData(nameof(MarkUnreadRows))]
    public void Marking_unread_picks_one_copy_of_the_last_visible_message(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.MarkUnread), view, Mixed())));

    /// <summary>草稿不是標為未讀與加上星號會選中的郵件，即使它是最後一封。</summary>
    [Fact]
    public void Marking_unread_never_picks_a_draft_even_when_it_is_the_last_message()
    {
        Assert.Equal("seen- @Inbox e1 m1u5+", Describe(Plan(new MailAction(MailActionKind.MarkUnread), UnifiedInbox, WithDraft())));
        Assert.Equal("star+ @Inbox e1 m1u5-", Describe(Plan(new MailAction(MailActionKind.Star), UnifiedInbox, WithDraft())));
    }

    /// <summary>草稿的旗標仍然跟著討論串改變：標為已讀包含草稿中未讀的副本。</summary>
    [Fact]
    public void Marking_read_includes_a_draft_because_only_moving_leaves_drafts_behind() =>
        Assert.Equal("seen+ @Inbox e1 m2u9-", Describe(Plan(new MailAction(MailActionKind.MarkRead), UnifiedInbox, WithDraft())));

    /// <summary>加上星號只加在選出的那一封，不是每一封都加。</summary>
    [Fact]
    public void Starring_adds_one_star_to_the_chosen_message_only() =>
        Assert.Equal("star+ @Inbox e1 m2u6-", Describe(Plan(new MailAction(MailActionKind.Star), UnifiedInbox, Mixed())));

    /// <summary>討論串已經有星號時加上星號沒有需要變更；移除星號則去掉每一份副本的星號。</summary>
    [Fact]
    public void Starring_a_starred_thread_changes_nothing_and_unstarring_clears_every_copy()
    {
        ThreadFacts starred = Thread(
            2,
            Folders,
            Message(1, 0, [Copy(Inbox, 5, flagged: true), Copy(Archive, 25, flagged: true)]),
            Message(2, 1, [Copy(Work, 16)]));

        Assert.Equal("unchanged", Describe(Plan(new MailAction(MailActionKind.Star), UnifiedInbox, starred)));
        Assert.Equal(
            "star- @Inbox e1 m1u5+ | star- @Archive e2 m1u25+",
            Describe(Plan(new MailAction(MailActionKind.Unstar), UnifiedInbox, starred)));
    }

    public static TheoryData<MailboxView, string> ArchiveRows => new()
    {
        { UnifiedInbox, "move>Archive @Inbox e1 m1u5 m2u6" },
        { FolderView(Inbox), "move>Archive @Inbox e1 m1u5 m2u6" },
        { FolderView(Work), "move>Archive @Work e7 m2u16" },

        // 沒有單一來源資料夾的檢視只搬收件匣中的副本：封存的意思是離開收件匣
        { StarredView, "move>Archive @Inbox e1 m1u5 m2u6" },
        { AllMailView, "move>Archive @Inbox e1 m1u5 m2u6" },
        { SearchResults, "move>Archive @Inbox e1 m1u5 m2u6" },

        // 封存資料夾的檢視中沒有副本可以搬；寄件備份中這個討論串沒有副本
        { FolderView(Archive), "unchanged" },
        { SentView, "unchanged" },
    };

    /// <summary>封存把來源範圍中的副本搬到封存資料夾；來源範圍是檢視所在的資料夾。</summary>
    [Theory]
    [MemberData(nameof(ArchiveRows))]
    public void Archiving_moves_the_copies_of_the_current_view_into_the_archive_folder(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.Archive), view, Mixed())));

    /// <summary>草稿不隨討論串封存或刪除，即使它和一般郵件放在同一個資料夾。</summary>
    [Fact]
    public void Archiving_and_deleting_leave_a_draft_where_it_is()
    {
        Assert.Equal("move>Archive @Inbox e1 m1u5", Describe(Plan(new MailAction(MailActionKind.Archive), UnifiedInbox, WithDraft())));
        Assert.Equal("move>Trash @Inbox e1 m1u5", Describe(Plan(new MailAction(MailActionKind.Delete), UnifiedInbox, WithDraft())));
    }

    public static TheoryData<MailboxView, string> DeleteRows => new()
    {
        { UnifiedInbox, "move>Trash @Inbox e1 m1u5 m2u6" },
        { FolderView(Work), "move>Trash @Work e7 m2u16" },
        { StarredView, "move>Trash @Inbox e1 m1u5 m2u6 | move>Trash @Work e7 m2u16" },
        { SearchResults, "move>Trash @Inbox e1 m1u5 m2u6 | move>Trash @Work e7 m2u16" },

        // 垃圾桶的檢視中刪除改為永久刪除
        { FolderView(Trash), "expunge @Trash e3 m3u7" },

        // 垃圾郵件的檢視中來源範圍是垃圾郵件，這個討論串在那裡沒有副本
        { FolderView(Junk), "unchanged" },
    };

    /// <summary>刪除把來源範圍中不在垃圾桶的副本搬到垃圾桶；在垃圾桶的檢視中改為永久刪除。</summary>
    [Theory]
    [MemberData(nameof(DeleteRows))]
    public void Deleting_moves_the_copies_of_the_current_view_to_the_trash(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.Delete), view, Mixed())));

    /// <summary>永久刪除作用在討論串在垃圾桶與垃圾郵件中的所有副本。</summary>
    [Fact]
    public void Deleting_permanently_expunges_every_copy_in_the_trash_and_in_junk()
    {
        ThreadFacts discarded = Thread(
            4,
            Folders,
            Message(1, 0, [Copy(Trash, 7)]),
            Message(2, 1, [Copy(Junk, 40)]),
            Message(3, 2, [Copy(Inbox, 5)]));

        Assert.Equal(
            "expunge @Trash e3 m1u7 | expunge @Junk e4 m2u40",
            Describe(Plan(new MailAction(MailActionKind.DeletePermanently), FolderView(Trash), discarded)));
    }

    public static TheoryData<MailboxView, string> MarkJunkRows => new()
    {
        { UnifiedInbox, "move>Junk @Inbox e1 m1u5 m2u6" },
        { FolderView(Work), "move>Junk @Work e7 m2u16" },
        { StarredView, "move>Junk @Inbox e1 m1u5 m2u6 | move>Junk @Work e7 m2u16" },
        { SearchResults, "move>Junk @Inbox e1 m1u5 m2u6 | move>Junk @Work e7 m2u16" },
        { FolderView(Trash), "move>Junk @Trash e3 m3u7" },
    };

    /// <summary>標為垃圾郵件把來源範圍中不在垃圾郵件的副本搬到垃圾郵件資料夾。</summary>
    [Theory]
    [MemberData(nameof(MarkJunkRows))]
    public void Marking_junk_moves_the_copies_of_the_current_view(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.MarkJunk), view, Mixed())));

    /// <summary>標為垃圾郵件不像舊的作法連寄件備份的副本也搬走。</summary>
    [Fact]
    public void Marking_junk_leaves_the_copy_in_the_sent_folder_alone()
    {
        ThreadFacts alsoSent = Thread(
            1,
            Folders,
            Message(1, 0, [Copy(Inbox, 5)]),
            Message(2, 1, [Copy(Sent, 30)]));

        Assert.Equal("move>Junk @Inbox e1 m1u5", Describe(Plan(new MailAction(MailActionKind.MarkJunk), UnifiedInbox, alsoSent)));
        Assert.Equal("move>Junk @Inbox e1 m1u5", Describe(Plan(new MailAction(MailActionKind.MarkJunk), StarredView, alsoSent)));
    }

    /// <summary>同一個帳號、同一個資料夾與世代的目標合成一個操作，不管它們來自哪一個討論串。</summary>
    [Fact]
    public void Targets_of_several_threads_in_one_folder_become_one_operation()
    {
        ThreadFacts first = Thread(1, Folders, Message(2, 0, [Copy(Inbox, 6)]));
        ThreadFacts second = Thread(2, Folders, Message(1, 1, [Copy(Inbox, 5), Copy(Work, 16)]));

        OperationPlan plan = Plan(new MailAction(MailActionKind.Archive), StarredView, [first, second], Both);

        Assert.Equal("move>Archive @Inbox e1 m1u5 m2u6", Describe(plan));
        Assert.Single(plan.Operations);
        Assert.Equal([new ThreadId(1), new ThreadId(2)], plan.Changed);
    }

    /// <summary>不是垃圾郵件把垃圾郵件資料夾中的副本搬回收件匣。</summary>
    [Fact]
    public void Marking_not_junk_moves_the_copies_in_junk_back_to_the_inbox()
    {
        ThreadFacts junked = Thread(3, Folders, Message(1, 0, [Copy(Junk, 40)]));

        Assert.Equal("move>Inbox @Junk e4 m1u40", Describe(Plan(new MailAction(MailActionKind.MarkNotJunk), FolderView(Junk), junked)));
    }

    public static TheoryData<MailboxView, string> MoveRows => new()
    {
        { UnifiedInbox, "move>Other @Inbox e1 m1u5 m2u6" },
        { FolderView(Work), "move>Other @Work e7 m2u16" },
        { StarredView, "move>Other @Inbox e1 m1u5 m2u6 | move>Other @Work e7 m2u16" },
    };

    /// <summary>移動選擇器選一個資料夾時只搬來源範圍中的副本。</summary>
    [Theory]
    [MemberData(nameof(MoveRows))]
    public void Moving_to_a_folder_moves_only_the_copies_of_the_current_view(MailboxView view, string expected) =>
        Assert.Equal(expected, Describe(Plan(new MailAction(MailActionKind.MoveToFolder, Other), view, Mixed())));

    /// <summary>目的地是垃圾桶或垃圾郵件時，移動等同刪除與標為垃圾郵件。</summary>
    [Fact]
    public void Moving_to_the_trash_or_to_junk_is_the_same_as_deleting_or_marking_junk()
    {
        Assert.Equal(
            Describe(Plan(new MailAction(MailActionKind.Delete), UnifiedInbox, Mixed())),
            Describe(Plan(new MailAction(MailActionKind.MoveToFolder, Trash), UnifiedInbox, Mixed())));
        Assert.Equal(
            Describe(Plan(new MailAction(MailActionKind.MarkJunk), UnifiedInbox, Mixed())),
            Describe(Plan(new MailAction(MailActionKind.MoveToFolder, Junk), UnifiedInbox, Mixed())));
    }

    /// <summary>已經在目的地的副本不是搬移的目標。</summary>
    [Fact]
    public void A_copy_that_is_already_in_the_destination_is_left_alone()
    {
        ThreadFacts filed = Thread(1, Folders, Message(1, 0, [Copy(Inbox, 5), Copy(Other, 35)]));

        Assert.Equal("move>Other @Inbox e1 m1u5", Describe(Plan(new MailAction(MailActionKind.MoveToFolder, Other), StarredView, filed)));
    }

    /// <summary>
    /// 沒有單一來源資料夾的檢視中，封存只處理收件匣的副本：已經歸檔到其他資料夾的副本不被搬進封存。
    /// 刪除與移動在同一個檢視中仍然處理來源範圍中的每一份副本，只是不碰垃圾郵件與垃圾桶，
    /// 避免把已刪除的副本隨搬移救回。
    /// </summary>
    [Fact]
    public void Archiving_from_a_view_without_a_source_folder_touches_only_the_inbox_copies()
    {
        ThreadFacts filed = Thread(
            1,
            Folders,
            Message(1, 0, [Copy(Inbox, 5), Copy(Work, 16), Copy(Junk, 40)]));

        Assert.Equal("move>Archive @Inbox e1 m1u5", Describe(Plan(new MailAction(MailActionKind.Archive), StarredView, filed)));
        Assert.Equal(
            "move>Trash @Inbox e1 m1u5 | move>Trash @Work e7 m1u16",
            Describe(Plan(new MailAction(MailActionKind.Delete), StarredView, filed)));
    }

    /// <summary>寄件備份中的討論串可以移動與刪除，拖出去也可以；舊的作法在寄件備份的檢視中什麼都不做。</summary>
    [Fact]
    public void A_thread_in_the_sent_view_can_still_be_moved_or_dragged_out()
    {
        ThreadFacts sent = Thread(1, Folders, Message(1, 0, [Copy(Sent, 30)]));

        Assert.Equal("move>Other @Sent e5 m1u30", Describe(Plan(new MailAction(MailActionKind.MoveToFolder, Other), SentView, sent)));
        Assert.Equal("move>Other @Sent e5 m1u30", Describe(Plan(new MailAction(MailActionKind.DropOn, Other), SentView, sent)));
        Assert.Equal("move>Trash @Sent e5 m1u30", Describe(Plan(new MailAction(MailActionKind.Delete), SentView, sent)));
    }

    /// <summary>草稿不隨討論串搬移，所以草稿的檢視中搬移類的動作即使被叫用也沒有作用對象。</summary>
    [Fact]
    public void Nothing_moves_in_the_drafts_view_because_every_message_there_is_a_draft()
    {
        ThreadFacts drafting = Thread(1, Folders, Message(1, 0, [Copy(Drafts, 8)], draft: true));

        Assert.Equal("unchanged", Describe(Plan(new MailAction(MailActionKind.Archive), DraftsView, drafting)));
        Assert.Equal("unchanged", Describe(Plan(new MailAction(MailActionKind.Delete), DraftsView, drafting)));
    }

    /// <summary>從這個檢視移除在沒有封存資料夾的帳號上略過，原因指出缺少的資料夾。</summary>
    [Fact]
    public void Removing_from_a_view_is_skipped_when_the_account_has_no_archive_folder()
    {
        OperationPlan plan = Plan(
            new MailAction(MailActionKind.RemoveFromView),
            UnifiedInbox,
            [Mixed()],
            WithAccounts(FolderAccount(FolderRole.Archive)));

        Assert.Equal([new SkippedThread(new ThreadId(1), SkipReason.NoArchiveFolder)], plan.Skipped);
    }

    /// <summary>不使用標籤的帳號收到標籤類的動作時略過，原因指出帳號不使用標籤。</summary>
    [Theory]
    [InlineData(MailActionKind.MoveToLabel)]
    [InlineData(MailActionKind.AddLabel)]
    [InlineData(MailActionKind.RemoveLabel)]
    public void A_folder_account_skips_label_actions(MailActionKind kind) =>
        Assert.Equal("skip LabelsNotSupported", Describe(Plan(new MailAction(kind, Work), UnifiedInbox, Mixed())));

    /// <summary>帳號缺少動作需要的資料夾時略過整個討論串，原因指出缺少哪一個。</summary>
    [Theory]
    [InlineData(MailActionKind.Archive, FolderRole.Archive, SkipReason.NoArchiveFolder)]
    [InlineData(MailActionKind.Delete, FolderRole.Trash, SkipReason.NoTrashFolder)]
    [InlineData(MailActionKind.MarkJunk, FolderRole.Junk, SkipReason.NoJunkFolder)]
    [InlineData(MailActionKind.MarkNotJunk, FolderRole.Junk, SkipReason.NoJunkFolder)]
    [InlineData(MailActionKind.MarkNotJunk, FolderRole.Inbox, SkipReason.NoInbox)]
    public void A_thread_is_skipped_when_its_account_lacks_the_folder_the_action_needs(
        MailActionKind kind,
        FolderRole missing,
        SkipReason expected)
    {
        OperationPlan plan = Plan(new MailAction(kind), UnifiedInbox, [Mixed()], WithAccounts(FolderAccount(missing)));

        Assert.Equal([new SkippedThread(new ThreadId(1), expected)], plan.Skipped);
        Assert.Empty(plan.Operations);
    }

    /// <summary>統一收件匣是帳號的收件匣；帳號沒有收件匣時搬移類的動作略過它。</summary>
    [Fact]
    public void The_unified_inbox_needs_each_account_to_have_an_inbox_before_it_can_move_anything()
    {
        OperationPlan plan = Plan(new MailAction(MailActionKind.Archive), UnifiedInbox, [Mixed()], WithAccounts(FolderAccount(FolderRole.Inbox)));

        Assert.Equal([new SkippedThread(new ThreadId(1), SkipReason.NoInbox)], plan.Skipped);
    }
}
