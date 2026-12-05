using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Storage.Lists;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>
/// 讀取端依投影：清單列的待同步與需要處理在讀取時計算，閱讀區的郵件位置、是否在垃圾郵件與
/// 是否只在垃圾郵件或垃圾桶都看有效副本；日誌的讀取供復原、活動明細與狀態列使用。
/// </summary>
public sealed class OperationReadingTests : IDisposable
{
    private readonly ListFixture _fixture = new();
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private readonly CultureInfo _culture = CultureInfo.CurrentUICulture;

    public OperationReadingTests()
    {
        Directory.CreateDirectory(_scratch);

        // 位置的顯示名稱取自資源檔，固定在台灣繁體中文才能斷言文字
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-Hant-TW");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private MailFixture Mail => _fixture.Mail;

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = _culture;
        _fixture.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }

    [Fact]
    public async Task A_list_row_is_pending_sync_while_an_operation_is_unfinished_and_needs_attention_once_it_fails()
    {
        AccountId account = await Mail.AddAccountAsync();
        FolderId inbox = await Mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, "hello", minute: 10);
        (IThreadListQuery query, _, ListMirror mirror) = await _fixture.OpenAsync(new MailboxView(MailboxViewKind.UnifiedInbox));
        using (query)
        {
            Assert.False(Assert.Single(mirror.Items).IsPendingSync);

            long operation = await Mail.AppendAsync(
                OperationTesting.SetFlag(account, inbox, message.Id, 1, Uid(message, inbox), MailFlagKind.Flagged, value: true, previous: false));
            _fixture.Settle();
            Assert.True(Assert.Single(mirror.Items).IsPendingSync);
            Assert.False(mirror.Items[0].NeedsAttention);
            Assert.True(mirror.Items[0].IsStarred);

            await Mail.WriteAsync(t => Mail.Operations.Fail(t, operation, OperationFailure.Of(MailErrorCategory.Data, OperationReasons.FolderReadOnly)));
            _fixture.Settle();
            Assert.False(mirror.Items[0].IsPendingSync);
            Assert.True(mirror.Items[0].NeedsAttention);
            Assert.False(mirror.Items[0].IsStarred);

            await Mail.WriteAsync(t => Mail.Operations.Cancel(t, operation));
            _fixture.Settle();
            Assert.False(mirror.Items[0].IsPendingSync);
            Assert.False(mirror.Items[0].NeedsAttention);
        }
    }

    [Fact]
    public async Task The_list_follows_the_projection_and_reports_a_local_action_as_the_reason_a_thread_left()
    {
        AccountId account = await Mail.AddAccountAsync();
        FolderId inbox = await Mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId archive = await Mail.CollectionAsync(account, "Archive", CollectionRole.Archive);
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, "hello", minute: 10);
        (IThreadListQuery query, List<ThreadListChange> changes, ListMirror mirror) = await _fixture.OpenAsync(new MailboxView(MailboxViewKind.UnifiedInbox));
        using (query)
        {
            await Mail.AppendAsync(OperationTesting.Move(account, inbox, archive, message.Id, 1, Uid(message, inbox)));
            _fixture.Settle();

            Assert.Empty(mirror.Items);
            ThreadRemoval removal = Assert.Single(changes[^1].Removed);
            Assert.Equal(message.Thread, removal.Thread);
            Assert.Equal(RemovalReason.LocalAction, removal.Reason);
        }
    }

    [Fact]
    public async Task The_reading_pane_puts_a_message_where_the_projection_puts_it()
    {
        AccountId account = await Mail.AddAccountAsync();
        FolderId inbox = await Mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId junk = await Mail.CollectionAsync(account, "Junk", CollectionRole.Junk);
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, "hello", minute: 10);
        var content = new ContentStore(ProfileLayout.Resolve(_scratch).ContentDirectory, NullLogger<ContentStore>.Instance);
        var reader = new StorageThreadReader(Mail.Storage, Mail.Storage, Mail.Store, content, NullLogger<StorageThreadReader>.Instance);

        ThreadContent before = Assert.IsType<ThreadContent>(await reader.GetThreadAsync(message.Thread, Token));
        Assert.Equal(["收件匣"], Assert.Single(before.Messages).Locations);
        Assert.Equal([inbox], before.Messages[0].Collections);
        Assert.False(before.Messages[0].HasJunkPlacement);
        Assert.False(before.Messages[0].OnlyInJunkOrTrash);

        await Mail.AppendAsync(OperationTesting.Move(account, inbox, junk, message.Id, 1, Uid(message, inbox)));

        ThreadContent after = Assert.IsType<ThreadContent>(await reader.GetThreadAsync(message.Thread, Token));
        Assert.Equal(["垃圾郵件"], Assert.Single(after.Messages).Locations);
        Assert.Equal([junk], after.Messages[0].Collections);
        Assert.True(after.Messages[0].HasJunkPlacement);
        Assert.True(after.Messages[0].OnlyInJunkOrTrash);
    }

    [Fact]
    public async Task The_log_is_read_back_by_batch_by_account_and_as_a_count_of_what_is_still_unfinished()
    {
        AccountId account = await Mail.AddAccountAsync();
        AccountId other = await Mail.AddAccountAsync("other@example.com");
        FolderId inbox = await Mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId otherInbox = await Mail.CollectionAsync(other, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, "hello", minute: 10);
        StoredMessage elsewhere = await _fixture.DeliverAsync(other, otherInbox, "other", minute: 11);

        long batch = await Mail.WriteAsync(t =>
        {
            long id = Mail.Operations.CreateBatch(t, "MarkRead", 2, OperationSource.User);
            Mail.Operations.Append(t, id, OperationTesting.SetFlag(account, inbox, message.Id, 1, Uid(message, inbox), MailFlagKind.Seen, true, false));
            Mail.Operations.Append(t, id, OperationTesting.SetFlag(other, otherInbox, elsewhere.Id, 1, Uid(elsewhere, otherInbox), MailFlagKind.Seen, true, false));
            return id;
        });

        var reader = new StorageOperationReader(Mail.Storage);

        LoggedBatch found = Assert.IsType<LoggedBatch>(await reader.GetBatchAsync(batch, Token));
        Assert.Equal("MarkRead", found.Action);
        Assert.Equal(2, found.ThreadCount);
        Assert.Equal(OperationSource.User, found.Source);
        Assert.Equal(2, found.Operations.Count);
        Assert.Equal([message.Id, elsewhere.Id], found.Operations.Select(o => Assert.Single(o.Targets).Message));
        Assert.Equal([false, false], found.Operations.Select(o => Assert.Single(o.Targets).Previous!.Value));

        // 跨帳號的批次在每個帳號各出現一次，只帶那個帳號的操作
        LoggedBatch open = Assert.Single(await reader.GetOpenBatchesAsync(account, Token));
        Assert.Equal(batch, open.Id);
        Assert.Equal(account, Assert.Single(open.Operations).Account);
        Assert.Equal(1, await reader.CountUnfinishedAsync(account, Token));
        Assert.Equal(1, await reader.CountUnfinishedAsync(other, Token));

        await Mail.WriteAsync(t => Mail.Operations.Complete(t, found.Operations[0].Id));
        Assert.Empty(await reader.GetOpenBatchesAsync(account, Token));
        Assert.Equal(0, await reader.CountUnfinishedAsync(account, Token));
        Assert.Equal(2, Assert.IsType<LoggedBatch>(await reader.GetBatchAsync(batch, Token)).Operations.Count);
        Assert.Null(await reader.GetBatchAsync(batch + 100, Token));
    }

    private long Uid(StoredMessage message, FolderId folder) =>
        Mail.Query<long>(
            "SELECT uid FROM placement WHERE message_id = @message AND folder_id = @folder",
            new { message = message.Id.Value, folder = folder.Value }).Single();
}
