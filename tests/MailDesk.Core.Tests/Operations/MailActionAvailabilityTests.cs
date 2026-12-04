using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using static MailDesk.Core.Tests.Operations.MailActionFacts;

namespace MailDesk.Core.Tests.Operations;

/// <summary>
/// 只看檢視與作用對象所屬帳號就能判斷的可用性。需要讀取郵件才知道的條件（是否已讀、是否在收件匣、
/// 帳號有沒有封存資料夾）不影響可用性，執行之後才以略過的原因回報，所以跨帳號時一個帳號缺少資料夾
/// 不會讓整個命令不可用。
/// </summary>
public sealed class MailActionAvailabilityTests
{
    private static readonly IReadOnlyDictionary<AccountId, AccountFacts> OneFolderAccount = WithAccounts(FolderAccount());
    private static readonly IReadOnlyDictionary<AccountId, AccountFacts> OneLabelAccount = WithAccounts(LabelAccount());

    public static TheoryData<MailboxView, MailActionUnavailableReason?> ArchiveRows => new()
    {
        { FolderView(Archive), MailActionUnavailableReason.AlreadyInArchiveView },
        { DraftsView, MailActionUnavailableReason.DraftsView },
        { UnifiedInbox, null },
        { FolderView(Work), null },
        { FolderView(Trash), null },
        { FolderView(Junk), null },
        { StarredView, null },
        { AllMailView, null },
        { SentView, null },
        { SearchResults, null },
    };

    /// <summary>封存在封存資料夾的檢視中不可用；在垃圾桶與垃圾郵件的檢視中仍然可用，它把郵件救回來。</summary>
    [Theory]
    [MemberData(nameof(ArchiveRows))]
    public void Archiving_is_unavailable_in_the_archive_view(MailboxView view, MailActionUnavailableReason? expected) =>
        Assert.Equal(expected, MailActionAvailability.Evaluate(MailActionKind.Archive, view, OneFolderAccount));

    /// <summary>使用標籤的帳號的所有郵件是角色為封存的資料夾，所以封存在那個檢視中同樣不可用。</summary>
    [Fact]
    public void Archiving_is_unavailable_in_the_all_mail_folder_of_a_label_account() =>
        Assert.Equal(
            MailActionUnavailableReason.AlreadyInArchiveView,
            MailActionAvailability.Evaluate(MailActionKind.Archive, AllMailFolderView, OneLabelAccount));

    public static TheoryData<MailboxView, MailActionUnavailableReason?> MarkJunkRows => new()
    {
        { FolderView(Junk), MailActionUnavailableReason.AlreadyInJunkView },
        { DraftsView, MailActionUnavailableReason.DraftsView },
        { UnifiedInbox, null },
        { FolderView(Trash), null },
        { StarredView, null },
        { SearchResults, null },
    };

    [Theory]
    [MemberData(nameof(MarkJunkRows))]
    public void Marking_junk_is_unavailable_in_the_junk_view(MailboxView view, MailActionUnavailableReason? expected) =>
        Assert.Equal(expected, MailActionAvailability.Evaluate(MailActionKind.MarkJunk, view, OneFolderAccount));

    public static TheoryData<MailboxView, MailActionUnavailableReason?> DeletePermanentlyRows => new()
    {
        { FolderView(Trash), null },
        { FolderView(Junk), null },
        { UnifiedInbox, MailActionUnavailableReason.OnlyInTrashOrJunkView },
        { FolderView(Work), MailActionUnavailableReason.OnlyInTrashOrJunkView },
        { FolderView(Archive), MailActionUnavailableReason.OnlyInTrashOrJunkView },
        { StarredView, MailActionUnavailableReason.OnlyInTrashOrJunkView },
        { AllMailView, MailActionUnavailableReason.OnlyInTrashOrJunkView },
        { DraftsView, MailActionUnavailableReason.OnlyInTrashOrJunkView },
        { SentView, MailActionUnavailableReason.OnlyInTrashOrJunkView },
        { SearchResults, MailActionUnavailableReason.OnlyInTrashOrJunkView },
    };

    /// <summary>永久刪除只在垃圾桶與垃圾郵件的檢視可用。</summary>
    [Theory]
    [MemberData(nameof(DeletePermanentlyRows))]
    public void Deleting_permanently_is_available_only_in_the_trash_and_junk_views(MailboxView view, MailActionUnavailableReason? expected) =>
        Assert.Equal(expected, MailActionAvailability.Evaluate(MailActionKind.DeletePermanently, view, OneFolderAccount));

    /// <summary>草稿的檢視中搬移類的動作不可用；標記與星號照常可用。</summary>
    [Theory]
    [InlineData(MailActionKind.Archive, true)]
    [InlineData(MailActionKind.Delete, true)]
    [InlineData(MailActionKind.MarkJunk, true)]
    [InlineData(MailActionKind.MarkNotJunk, true)]
    [InlineData(MailActionKind.MoveToFolder, true)]
    [InlineData(MailActionKind.RemoveFromView, true)]
    [InlineData(MailActionKind.DropOn, true)]
    [InlineData(MailActionKind.MarkRead, false)]
    [InlineData(MailActionKind.MarkUnread, false)]
    [InlineData(MailActionKind.Star, false)]
    [InlineData(MailActionKind.Unstar, false)]
    public void Moving_actions_are_unavailable_in_the_drafts_view(MailActionKind kind, bool unavailable) =>
        Assert.Equal(
            unavailable ? MailActionUnavailableReason.DraftsView : null,
            MailActionAvailability.Evaluate(kind, DraftsView, OneFolderAccount));

    public static TheoryData<MailboxView, MailActionUnavailableReason?> RemoveFromViewRows => new()
    {
        { UnifiedInbox, null },
        { FolderView(Work), null },
        { FolderView(Archive), null },
        { StarredView, null },
        { AllMailView, null },
        { SearchResults, null },
        { SentView, MailActionUnavailableReason.NoRemoveInView },
        { FolderView(Junk), MailActionUnavailableReason.NoRemoveInView },
        { FolderView(Trash), MailActionUnavailableReason.NoRemoveInView },
        { DraftsView, MailActionUnavailableReason.DraftsView },
    };

    /// <summary>寄件備份、草稿、垃圾郵件與垃圾桶的檢視沒有定義「從這個檢視移除」的意義。</summary>
    [Theory]
    [MemberData(nameof(RemoveFromViewRows))]
    public void Removing_from_a_view_is_unavailable_where_it_has_no_meaning(MailboxView view, MailActionUnavailableReason? expected) =>
        Assert.Equal(expected, MailActionAvailability.Evaluate(MailActionKind.RemoveFromView, view, OneFolderAccount));

    /// <summary>作用對象中沒有使用標籤的帳號時，標籤類的動作不可用。</summary>
    [Theory]
    [InlineData(MailActionKind.MoveToLabel)]
    [InlineData(MailActionKind.AddLabel)]
    [InlineData(MailActionKind.RemoveLabel)]
    public void Label_actions_need_an_account_that_uses_labels(MailActionKind kind)
    {
        Assert.Equal(MailActionUnavailableReason.NoLabelAccount, MailActionAvailability.Evaluate(kind, UnifiedInbox, OneFolderAccount));
        Assert.Null(MailActionAvailability.Evaluate(kind, UnifiedInbox, OneLabelAccount));
    }

    /// <summary>移動與標籤的目的地只能屬於一個帳號，所以作用對象跨多個帳號時不可用。</summary>
    [Theory]
    [InlineData(MailActionKind.MoveToFolder)]
    [InlineData(MailActionKind.MoveToLabel)]
    [InlineData(MailActionKind.AddLabel)]
    [InlineData(MailActionKind.RemoveLabel)]
    public void Moving_and_labelling_need_the_target_to_be_in_one_account(MailActionKind kind) =>
        Assert.Equal(MailActionUnavailableReason.MultipleAccounts, MailActionAvailability.Evaluate(kind, UnifiedInbox, Both));

    /// <summary>其他動作跨帳號時照常可用，每個帳號各自產生操作。</summary>
    [Theory]
    [InlineData(MailActionKind.MarkRead)]
    [InlineData(MailActionKind.Archive)]
    [InlineData(MailActionKind.Delete)]
    [InlineData(MailActionKind.MarkJunk)]
    [InlineData(MailActionKind.RemoveFromView)]
    [InlineData(MailActionKind.DropOn)]
    public void Other_actions_stay_available_across_accounts(MailActionKind kind) =>
        Assert.Null(MailActionAvailability.Evaluate(kind, UnifiedInbox, Both));

    /// <summary>作用對象是空的時候判斷不出檢視的位置，與檢視有關的條件一律視為可用。</summary>
    [Fact]
    public void An_empty_target_leaves_the_view_conditions_undecided()
    {
        IReadOnlyDictionary<AccountId, AccountFacts> none = WithAccounts();

        Assert.Null(MailActionAvailability.Evaluate(MailActionKind.Archive, FolderView(Archive), none));
        Assert.Equal(
            MailActionUnavailableReason.OnlyInTrashOrJunkView,
            MailActionAvailability.Evaluate(MailActionKind.DeletePermanently, FolderView(Trash), none));
    }

    public static TheoryData<FolderRole, bool, bool, MailActionKind?> DropRows => new()
    {
        // 收件匣：不使用標籤的帳號是移到資料夾，使用標籤的帳號是移到收件匣標籤
        { FolderRole.Inbox, false, false, MailActionKind.MoveToFolder },
        { FolderRole.Inbox, true, true, MailActionKind.MoveToLabel },

        // 封存資料夾與 Gmail 的所有郵件都是移到資料夾
        { FolderRole.Archive, false, false, MailActionKind.MoveToFolder },
        { FolderRole.Archive, true, false, MailActionKind.MoveToFolder },

        { FolderRole.General, false, false, MailActionKind.MoveToFolder },
        { FolderRole.General, true, true, MailActionKind.MoveToLabel },

        { FolderRole.Trash, false, false, MailActionKind.Delete },
        { FolderRole.Junk, false, false, MailActionKind.MarkJunk },

        // 寄件備份與草稿不接受拖放
        { FolderRole.Sent, false, false, null },
        { FolderRole.Drafts, true, true, null },
    };

    /// <summary>拖到資料夾窗格的項目會執行的動作，讓拖曳時的游標說得出它是什麼。</summary>
    [Theory]
    [MemberData(nameof(DropRows))]
    public void A_drop_target_resolves_to_the_action_it_performs(FolderRole role, bool usesLabels, bool isLabel, MailActionKind? expected) =>
        Assert.Equal(expected, MailActionAvailability.DropAction(new CollectionFacts(Work, role, isLabel), usesLabels));
}
