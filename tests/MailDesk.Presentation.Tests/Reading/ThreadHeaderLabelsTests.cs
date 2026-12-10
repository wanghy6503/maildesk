using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Reading;

/// <summary>
/// 討論串標頭的標籤：排除目前檢視的標籤、垃圾郵件、垃圾桶與資料夾窗格不顯示的系統標籤；名稱與順序與資料夾窗格相同。
/// </summary>
public sealed class ThreadHeaderLabelsTests : IDisposable
{
    private static readonly AccountId Gmail = Mail.Work;
    private static readonly MailFolder Inbox = Label(301, "INBOX", FolderRole.Inbox);
    private static readonly MailFolder Sent = Label(302, "[Gmail]/Sent Mail", FolderRole.Sent);
    private static readonly MailFolder Projects = Label(303, "Projects", FolderRole.General, Label(304, "Work", FolderRole.General));
    private static readonly MailFolder Travel = Label(305, "Travel", FolderRole.General);
    private static readonly MailFolder Junk = new(new FolderId(306), "[Gmail]/Spam", FolderRole.Junk, IsLabel: false, default, []);

    /// <summary>資料夾窗格的快照：重要郵件（307）是不顯示的系統標籤，不在其中。</summary>
    private static readonly IReadOnlyList<MailFolder> Folders = [Inbox, Sent, Junk, Projects, Travel];

    private readonly CultureScope _culture = CultureScope.Chinese();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void Labels_follow_the_folder_pane_order_and_names_and_leave_out_labels_the_pane_does_not_show()
    {
        IReadOnlyList<string> visible = ThreadHeaderLabels.Visible(Carried(305, 304, 307, 302, 301), new MailboxView(MailboxViewKind.AllMail, Gmail), Folders);

        Assert.Equal(["收件匣", "寄件備份", "Work", "Travel"], visible);
    }

    [Fact]
    public void The_label_of_the_current_label_view_is_left_out()
    {
        IReadOnlyList<string> visible = ThreadHeaderLabels.Visible(Carried(301, 304, 305), new MailboxView(MailboxViewKind.Label, Gmail, new FolderId(304)), Folders);

        Assert.Equal(["收件匣", "Travel"], visible);
    }

    [Fact]
    public void The_inbox_label_is_left_out_in_the_unified_inbox_and_in_the_inbox_itself()
    {
        Assert.Equal(["Travel"], ThreadHeaderLabels.Visible(Carried(301, 305), new MailboxView(MailboxViewKind.UnifiedInbox), Folders));
        Assert.Equal(["Travel"], ThreadHeaderLabels.Visible(Carried(301, 305), new MailboxView(MailboxViewKind.Label, Gmail, Inbox.Id), Folders));
    }

    [Fact]
    public void The_sent_label_is_left_out_in_sent_mail()
    {
        Assert.Equal(["Travel"], ThreadHeaderLabels.Visible(Carried(302, 305), new MailboxView(MailboxViewKind.Sent), Folders));
    }

    [Fact]
    public void Junk_and_trash_are_never_labels_in_the_header()
    {
        MailFolder trashLabel = Label(308, "Trash", FolderRole.Trash);
        MailFolder junkLabel = Label(309, "Spam", FolderRole.Junk);

        IReadOnlyList<string> visible = ThreadHeaderLabels.Visible(Carried(305, 306, 308, 309), new MailboxView(MailboxViewKind.AllMail, Gmail), [.. Folders, trashLabel, junkLabel]);

        Assert.Equal(["Travel"], visible);
    }

    [Fact]
    public void A_thread_without_labels_has_none()
    {
        Assert.Empty(ThreadHeaderLabels.Visible([], new MailboxView(MailboxViewKind.AllMail, Gmail), Folders));
    }

    private static MailFolder Label(long id, string name, FolderRole role, params MailFolder[] children) =>
        new(new FolderId(id), name, role, IsLabel: true, default, children);

    private static IReadOnlyList<ThreadLabel> Carried(params long[] ids) =>
        [.. ids.Select(id => new ThreadLabel(new FolderId(id), "label " + id, FolderRole.General))];
}
