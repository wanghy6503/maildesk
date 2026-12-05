using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Storage.Drafts;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Lists;

/// <summary>
/// 草稿檢視與資料夾窗格的草稿計數由同一份資料讀出：計數等於草稿檢視的列數（跨帳號），
/// 被取代的伺服器副本不另成一列也不重複計算，其他用戶端建立的伺服器草稿照常計入；衝突副本的討論串在清單列上帶標示。
/// </summary>
public sealed class DraftListTests : IDisposable
{
    private readonly ListFixture _list = new();
    private readonly MailFixture _mail;

    public DraftListTests() => _mail = _list.Mail;

    public void Dispose() => _list.Dispose();

    [Fact]
    public async Task The_drafts_count_equals_the_rows_of_the_drafts_view_across_accounts_without_counting_superseded_server_copies()
    {
        TestAccount imap = await _mail.ImapAsync();
        TestAccount gmail = await _mail.GmailAsync();

        // 本機的新信與它在伺服器上的副本：只有一列
        DraftId local = await _mail.CreateDraftAsync(_mail.NewMessage(imap, "<local@example.com>"));
        StoredMessage superseded = await _mail.ServerCopyAsync(imap, "<local@example.com>");

        // 回覆收件匣中的郵件：草稿在來源的討論串，那個討論串因此出現在草稿檢視
        StoredMessage incoming = await _mail.DeliverAsync(imap.Id, imap.Inbox, TestMail.Message("<incoming@example.com>"), uid: 1, PlacementFlagSet.Seen);
        DraftId reply = await _mail.CreateDraftAsync(_mail.Reply(imap, incoming, "<incoming@example.com>"));

        // 其他用戶端建立、不屬於任何本機草稿的伺服器草稿
        StoredMessage foreign = await _mail.ServerCopyAsync(imap, "<foreign@example.com>");

        // 使用標籤的帳號：本機草稿與被取代的副本
        DraftId labelled = await _mail.CreateDraftAsync(_mail.NewMessage(gmail, "<labelled@example.com>"));
        await _mail.ServerCopyAsync(gmail, "<labelled@example.com>");

        (IReadOnlyList<ThreadSummary> rows, FolderCounts counts) = await ReadDraftsAsync();

        Assert.Equal(4, rows.Count);
        Assert.Equal(rows.Count, counts.Total);
        long[] expected = [Thread(local), Thread(reply), foreign.Thread.Value, Thread(labelled)];
        Assert.Equal(expected.Order(), rows.Select(row => row.Id.Value).Order());
        Assert.True(_mail.MessageState(superseded.Id).Superseded);
        Assert.All(rows, row => Assert.True(row.HasDraft));
        _mail.AssertConsistent();
    }

    [Fact]
    public async Task Discarding_and_restoring_a_draft_changes_the_count_and_the_rows_together()
    {
        TestAccount imap = await _mail.ImapAsync();
        DraftId first = await _mail.CreateDraftAsync(_mail.NewMessage(imap));
        await _mail.CreateDraftAsync(_mail.NewMessage(imap));

        await _mail.WriteAsync(t => _mail.Drafts.Discard(t, first), ChangeOrigin.LocalAction);
        (IReadOnlyList<ThreadSummary> afterDiscard, FolderCounts discarded) = await ReadDraftsAsync();

        await _mail.WriteAsync(t => _mail.Drafts.UndoDiscard(t, first), ChangeOrigin.LocalAction);
        (IReadOnlyList<ThreadSummary> afterUndo, FolderCounts restored) = await ReadDraftsAsync();

        Assert.Equal((1, 1), (afterDiscard.Count, discarded.Total));
        Assert.Equal((2, 2), (afterUndo.Count, restored.Total));
        _mail.AssertConsistent();
    }

    /// <summary>
    /// 帳號沒有草稿角色的集合時，本機副本在所有郵件檢視中，草稿檢視讀不到它、計數也不包含它；兩者仍然一致。
    /// 草稿應該也出現在草稿檢視，這個缺口固定在這裡，修正時一併改這個測試。
    /// </summary>
    [Fact]
    public async Task Without_a_drafts_collection_the_draft_is_neither_a_row_of_the_drafts_view_nor_counted()
    {
        TestAccount imap = await _mail.ImapAsync(withDrafts: false);
        await _mail.CreateDraftAsync(_mail.NewMessage(imap));

        (IReadOnlyList<ThreadSummary> rows, FolderCounts counts) = await ReadDraftsAsync();

        Assert.Empty(rows);
        Assert.Equal(0, counts.Total);
    }

    [Fact]
    public async Task Only_the_thread_of_an_editing_conflict_copy_is_marked_as_a_conflicting_version()
    {
        TestAccount imap = await _mail.ImapAsync();
        DraftId original = await _mail.CreateDraftAsync(_mail.NewMessage(imap));
        DraftId copy = await _mail.CreateDraftAsync(_mail.NewMessage(imap) with { ConflictOf = original });

        (IReadOnlyList<ThreadSummary> rows, FolderCounts counts) = await ReadDraftsAsync();

        Assert.Equal(2, counts.Total);
        Assert.False(rows.Single(row => row.Id.Value == Thread(original)).HasConflictDraft);
        Assert.True(rows.Single(row => row.Id.Value == Thread(copy)).HasConflictDraft);

        await _mail.WriteAsync(t => _mail.Drafts.Discard(t, copy), ChangeOrigin.LocalAction);
        (IReadOnlyList<ThreadSummary> after, _) = await ReadDraftsAsync();

        Assert.False(Assert.Single(after).HasConflictDraft);
    }

    private long Thread(DraftId draft) => _mail.Facts(draft).Thread!.Value;

    /// <summary>以新開啟的清單查詢讀出草稿檢視的全部列，再以資料夾窗格的讀取端讀出跨帳號的草稿計數。</summary>
    private async Task<(IReadOnlyList<ThreadSummary> Rows, FolderCounts Counts)> ReadDraftsAsync()
    {
        ThreadListPage page = await _list.FreshAsync(new MailboxView(MailboxViewKind.Drafts), 1000);
        Assert.False(page.HasMore);
        using var directory = new StorageMailboxDirectory(_mail.Storage, _mail.Storage, _list.Time, NullLogger<StorageMailboxDirectory>.Instance);
        MailboxDirectory snapshot = await directory.GetAsync(TestContext.Current.CancellationToken);
        return (page.Items, snapshot.CrossAccountCounts[MailboxViewKind.Drafts]);
    }
}
