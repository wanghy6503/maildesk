using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>
/// 投影的套用規則逐條固定：有效副本與有效標籤是已確認狀態依建立順序套上未結束的操作，
/// 目標副本已不存在時那個目標沒有效果，而過時的同步結果蓋不掉使用者的意圖。
/// </summary>
public sealed class ProjectionTests : IDisposable
{
    private readonly MailFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Setting_a_flag_projects_the_target_value_onto_the_effective_copy()
    {
        (AccountId account, FolderId inbox, _, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        Assert.True(_fixture.Flags(message.Id).Unread);

        await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, value: true, previous: false));

        Assert.False(_fixture.Flags(message.Id).Unread);
        Assert.Equal(PlacementFlagSet.None, _fixture.Confirmed(inbox, 1, 5));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_target_whose_copy_no_longer_exists_has_no_effect()
    {
        (AccountId account, FolderId inbox, FolderId archive, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5, flags: PlacementFlagSet.Seen);
        await _fixture.DeliverAsync(account, archive, TestMail.Message("<a@test>"), uid: 9, flags: PlacementFlagSet.Seen);
        await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, value: false, previous: true));
        Assert.True(_fixture.Flags(message.Id).Unread);

        // 同步發現其他用戶端刪除了那一份副本
        await _fixture.WriteAsync(t => _fixture.Store.RemovePlacement(t, inbox, 1, 5));

        Assert.False(_fixture.Flags(message.Id).Unread);
        Assert.Equal([archive.Value], _fixture.Collections(message.Thread));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Setting_a_label_adds_and_removes_it_from_the_effective_labels()
    {
        (AccountId account, FolderId all, _, _, FolderId work) = await GmailAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, all, Gmail("<a@test>", "1"), uid: 5);

        long added = await _fixture.AppendAsync(OperationTesting.SetLabel(account, all, work, message.Id, 1, 5, value: true, previous: false));
        Assert.Contains(work.Value, _fixture.Collections(message.Thread));
        Assert.Empty(_fixture.ConfirmedLabels(message.Id));

        await _fixture.WriteAsync(t => _fixture.Operations.Complete(t, added));
        Assert.Equal([work.Value], _fixture.ConfirmedLabels(message.Id));

        await _fixture.AppendAsync(OperationTesting.SetLabel(account, all, work, message.Id, 1, 5, value: false, previous: true));
        Assert.DoesNotContain(work.Value, _fixture.Collections(message.Thread));
        Assert.Equal([work.Value], _fixture.ConfirmedLabels(message.Id));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_move_removes_the_target_copy_and_adds_a_pending_copy_with_the_flags_it_had()
    {
        (AccountId account, FolderId inbox, FolderId archive, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5, flags: PlacementFlagSet.Seen | PlacementFlagSet.Flagged);

        await _fixture.AppendAsync(OperationTesting.Move(account, inbox, archive, message.Id, 1, 5));

        Assert.Equal([archive.Value], _fixture.Collections(message.Thread));
        (bool visible, bool unread, bool starred, _, bool orphan) = _fixture.Flags(message.Id);
        Assert.True(visible);
        Assert.False(unread);
        Assert.True(starred);
        Assert.False(orphan);

        // 已確認狀態不變：來源的副本要等伺服器完成搬移才移除
        Assert.Equal(PlacementFlagSet.Seen | PlacementFlagSet.Flagged, _fixture.Confirmed(inbox, 1, 5));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_move_whose_target_copy_is_gone_has_no_effect()
    {
        (AccountId account, FolderId inbox, FolderId archive, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        await _fixture.AppendAsync(OperationTesting.Move(account, inbox, archive, message.Id, 1, 5));
        await _fixture.WriteAsync(t => _fixture.Store.RemovePlacement(t, inbox, 1, 5));

        Assert.Empty(_fixture.Collections(message.Thread));
        Assert.True(_fixture.Flags(message.Id).Orphan);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Deleting_permanently_and_emptying_a_folder_remove_the_target_copies()
    {
        (AccountId account, FolderId inbox, _, FolderId trash, _) = await ImapAsync();
        StoredMessage first = await _fixture.DeliverAsync(account, trash, TestMail.Message("<a@test>"), uid: 5);
        StoredMessage second = await _fixture.DeliverAsync(account, trash, TestMail.Message("<b@test>"), uid: 6);
        StoredMessage later = await _fixture.DeliverAsync(account, trash, TestMail.Message("<c@test>"), uid: 9);
        await _fixture.DeliverAsync(account, inbox, TestMail.Message("<c@test>"), uid: 1);

        await _fixture.AppendAsync(OperationTesting.Expunge(account, trash, first.Id, 1, 5));
        Assert.True(_fixture.Flags(first.Id).Orphan);

        await _fixture.AppendAsync(OperationTesting.EmptyFolder(account, trash, 1, throughUid: 6, (second.Id, 6)));
        Assert.True(_fixture.Flags(second.Id).Orphan);

        // 上界之後到達的郵件不受影響
        Assert.Equal<long[]>([inbox.Value, trash.Value], [.. _fixture.Collections(later.Thread).Order()]);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task An_account_that_uses_labels_keeps_one_effective_copy_per_message_after_a_move()
    {
        (AccountId account, FolderId all, FolderId trash, _, FolderId work) = await GmailAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, all, Gmail("<a@test>", "1"), uid: 5);
        await _fixture.WriteAsync(t => _fixture.Store.SetLabels(t, message.Id, [work]));
        Assert.Equal<long[]>([.. new[] { all.Value, work.Value }.Order()], [.. _fixture.Collections(message.Thread).Order()]);

        await _fixture.AppendAsync(OperationTesting.Move(account, all, trash, message.Id, 1, 5, previousLabels: [work]));

        // 所有郵件中的那一份被移走，標籤因此不再是成員關係；垃圾桶中只有一份待定副本
        Assert.Equal([trash.Value], _fixture.Collections(message.Thread));
        Assert.False(_fixture.Flags(message.Id).Visible);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_message_whose_only_effective_copy_is_pending_is_not_an_orphan()
    {
        (AccountId account, FolderId inbox, FolderId archive, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long move = await _fixture.AppendAsync(OperationTesting.Move(account, inbox, archive, message.Id, 1, 5));

        // 伺服器完成搬移：郵件以待定副本出現在目的地，來源的已確認副本留到繫結時才移除
        await _fixture.WriteAsync(t => _fixture.Operations.MoveLeftSource(t, move));
        Assert.False(_fixture.Flags(message.Id).Orphan);
        Assert.Equal([archive.Value], _fixture.Collections(message.Thread));

        _fixture.Time.Advance(TimeSpan.FromDays(30));
        await _fixture.WriteAsync(t => _fixture.Store.PurgeOrphans(t, account, _fixture.Time.Now, 50));
        Assert.Single(_fixture.Query<long>("SELECT id FROM message WHERE id = @id", new { id = message.Id.Value }));

        // 目的資料夾的同步看到新的副本之後繫結：待定副本消失，來源的已確認副本一併移除
        await _fixture.WriteAsync(t => _fixture.Store.UpsertPlacement(t, message.Id, archive, 1, 20, PlacementFlagSet.None));
        await _fixture.WriteAsync(t => _fixture.Operations.BindMove(t, move, new Dictionary<MessageId, IReadOnlyList<BoundCopy>> { [message.Id] = [new BoundCopy(1, 20)] }));

        Assert.Equal([archive.Value], _fixture.Collections(message.Thread));
        Assert.Null(_fixture.Confirmed(inbox, 1, 5));
        Assert.Equal(PlacementFlagSet.None, _fixture.Confirmed(archive, 1, 20));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task An_orphan_that_is_still_the_target_of_an_unfinished_operation_is_not_purged()
    {
        (AccountId account, FolderId inbox, _, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(
            OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, value: true, previous: false));

        // 其他用戶端刪除了唯一的副本：郵件成為孤兒，但操作還沒結束
        await _fixture.WriteAsync(t => _fixture.Store.RemovePlacement(t, inbox, 1, 5));
        Assert.True(_fixture.Flags(message.Id).Orphan);

        _fixture.Time.Advance(TimeSpan.FromDays(30));
        await _fixture.WriteAsync(t => _fixture.Store.PurgeOrphans(t, account, _fixture.Time.Now, 50));
        Assert.Single(_fixture.Query<long>("SELECT id FROM message WHERE id = @id", new { id = message.Id.Value }));

        // 操作結束之後才清除
        await _fixture.WriteAsync(t => _fixture.Operations.Complete(t, operation));
        await _fixture.WriteAsync(t => _fixture.Store.PurgeOrphans(t, account, _fixture.Time.Now, 50));
        Assert.Empty(_fixture.Query<long>("SELECT id FROM message WHERE id = @id", new { id = message.Id.Value }));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Operations_apply_in_the_order_they_were_created()
    {
        (AccountId account, FolderId inbox, _, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);

        await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, value: true, previous: false));
        await _fixture.AppendAsync(OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, value: false, previous: true));

        Assert.True(_fixture.Flags(message.Id).Unread);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_stale_sync_result_does_not_override_a_pending_intent()
    {
        (AccountId account, FolderId inbox, _, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(
            OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, value: true, previous: false));
        Assert.False(_fixture.Flags(message.Id).Unread);

        // 同步以送出意圖之前的旗標寫入同一份副本
        await _fixture.WriteAsync(t => _fixture.Store.SetPlacementFlags(t, inbox, 1, 5, PlacementFlagSet.None));
        Assert.False(_fixture.Flags(message.Id).Unread);

        await _fixture.WriteAsync(t => _fixture.Operations.Complete(t, operation));

        Assert.False(_fixture.Flags(message.Id).Unread);
        Assert.Equal(PlacementFlagSet.Seen, _fixture.Confirmed(inbox, 1, 5));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_local_intent_keeps_the_flags_another_client_changed_in_the_meantime()
    {
        (AccountId account, FolderId inbox, _, _, _) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        long operation = await _fixture.AppendAsync(
            OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, value: true, previous: false));

        // 離線期間其他用戶端加上星號、去掉已讀；同步把伺服器的真實狀態寫進已確認狀態
        await _fixture.WriteAsync(t => _fixture.Store.SetPlacementFlags(t, inbox, 1, 5, PlacementFlagSet.Flagged));

        (_, bool unread, bool starred, _, _) = _fixture.Flags(message.Id);
        Assert.False(unread);
        Assert.True(starred);

        await _fixture.WriteAsync(t => _fixture.Operations.Complete(t, operation));

        Assert.Equal(PlacementFlagSet.Seen | PlacementFlagSet.Flagged, _fixture.Confirmed(inbox, 1, 5));
        (_, unread, starred, _, _) = _fixture.Flags(message.Id);
        Assert.False(unread);
        Assert.True(starred);
        _fixture.AssertConsistent();
    }

    private static IncomingMessage Gmail(string messageId, string providerId) =>
        TestMail.Message(messageId, providerMessageId: providerId, providerThreadId: providerId);

    private async Task<(AccountId Account, FolderId Inbox, FolderId Archive, FolderId Trash, FolderId Junk)> ImapAsync()
    {
        AccountId account = await _fixture.AddAccountAsync();
        return (
            account,
            await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox),
            await _fixture.CollectionAsync(account, "Archive", CollectionRole.Archive),
            await _fixture.CollectionAsync(account, "Trash", CollectionRole.Trash),
            await _fixture.CollectionAsync(account, "Junk", CollectionRole.Junk));
    }

    private async Task<(AccountId Account, FolderId All, FolderId Trash, FolderId Inbox, FolderId Work)> GmailAsync()
    {
        AccountId account = await _fixture.AddAccountAsync("gmail@example.com", usesLabels: true);
        return (
            account,
            await _fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All),
            await _fixture.CollectionAsync(account, "[Gmail]/Trash", CollectionRole.Trash),
            await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label),
            await _fixture.CollectionAsync(account, "Work", CollectionRole.General, CollectionKind.Label));
    }
}
