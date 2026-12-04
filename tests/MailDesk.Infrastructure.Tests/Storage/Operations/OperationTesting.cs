using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>建立操作與觀察投影結果的輔助方法。</summary>
internal static class OperationTesting
{
    /// <summary>在一個批次中寫入一個操作，來源是本機操作。</summary>
    public static Task<long> AppendAsync(
        this MailFixture fixture,
        PlannedOperation operation,
        long? dependsOn = null,
        OperationSource source = OperationSource.User,
        string action = "Test") =>
        fixture.WriteAsync(
            t => fixture.Operations.Append(t, fixture.Operations.CreateBatch(t, action, 1, source), operation, dependsOn),
            ChangeOrigin.LocalAction);

    /// <summary>在一個批次中依序寫入多個操作；<c>PlannedCopy</c> 換成同一個交易中剛建立的操作識別碼。</summary>
    public static Task<List<long>> AppendBatchAsync(this MailFixture fixture, params PlannedOperation[] operations) =>
        fixture.WriteAsync(
            t =>
            {
                long batch = fixture.Operations.CreateBatch(t, "Test", 1, OperationSource.User);
                var ids = new List<long>();
                foreach (PlannedOperation operation in operations)
                {
                    long? dependsOn = operation.DependsOn switch
                    {
                        PendingCopy pending => pending.Operation,
                        PlannedCopy planned => ids[planned.Operation],
                        _ => null,
                    };
                    ids.Add(fixture.Operations.Append(t, batch, operation, dependsOn));
                }

                return ids;
            },
            ChangeOrigin.LocalAction);

    /// <summary>設定一份已確認副本的旗標。</summary>
    public static PlannedOperation SetFlag(
        AccountId account, FolderId folder, MessageId message, long epoch, long uid, MailFlagKind flag, bool value, bool previous) =>
        new(account, folder, new SetFlagIntent(flag, value), [Target(message, folder, epoch, uid, previous)]);

    /// <summary>設定一封郵件的標籤；目標是它在所有郵件中的副本。</summary>
    public static PlannedOperation SetLabel(
        AccountId account, FolderId allMail, FolderId label, MessageId message, long epoch, long uid, bool value, bool previous) =>
        new(account, allMail, new SetLabelIntent(label, value), [Target(message, allMail, epoch, uid, previous)]);

    /// <summary>把一份已確認副本搬到另一個資料夾。</summary>
    public static PlannedOperation Move(
        AccountId account, FolderId folder, FolderId destination, MessageId message, long epoch, long uid, IReadOnlyList<FolderId>? previousLabels = null) =>
        new(
            account,
            folder,
            new MoveIntent(destination),
            [new OperationTarget(message, new ConfirmedCopy(folder, (uint)epoch, (uint)uid)) { PreviousLabels = previousLabels }]);

    /// <summary>永久刪除一份已確認副本。</summary>
    public static PlannedOperation Expunge(AccountId account, FolderId folder, MessageId message, long epoch, long uid) =>
        new(account, folder, new ExpungeIntent(), [new OperationTarget(message, new ConfirmedCopy(folder, (uint)epoch, (uint)uid))]);

    /// <summary>清空資料夾中 UID 不大於上界的副本。</summary>
    public static PlannedOperation EmptyFolder(AccountId account, FolderId folder, long epoch, long throughUid, params (MessageId Message, long Uid)[] targets) =>
        new(
            account,
            folder,
            new EmptyFolderIntent((uint)throughUid),
            [.. targets.Select(t => new OperationTarget(t.Message, new ConfirmedCopy(folder, (uint)epoch, (uint)t.Uid)))]);

    public static OperationTarget Target(MessageId message, FolderId folder, long epoch, long uid, bool? previous = null) =>
        new(message, new ConfirmedCopy(folder, (uint)epoch, (uint)uid)) { Previous = previous };

    /// <summary>郵件投影後的旗標與孤兒狀態。</summary>
    public static (bool Visible, bool Unread, bool Starred, bool Draft, bool Orphan) Flags(this MailFixture fixture, MessageId message)
    {
        (long visible, long unread, long starred, long draft, long? orphaned) = fixture
            .Query<(long, long, long, long, long?)>(
                "SELECT is_visible, is_unread, is_starred, is_draft, orphaned_at FROM message WHERE id = @id",
                new { id = message.Value })
            .Single();
        return (visible != 0, unread != 0, starred != 0, draft != 0, orphaned is not null);
    }

    /// <summary>討論串投影後所屬的資料夾與標籤，不含兩個檢視集合。</summary>
    public static HashSet<long> Collections(this MailFixture fixture, ThreadId thread) =>
        [.. fixture.Query<long>(
            "SELECT tf.folder_id FROM thread_folder tf JOIN folder f ON f.id = tf.folder_id WHERE tf.thread_id = @id AND f.kind <> 'view'",
            new { id = thread.Value })];

    /// <summary>一份已確認副本的旗標；副本不存在時為 <see langword="null"/>。</summary>
    public static PlacementFlagSet? Confirmed(this MailFixture fixture, FolderId folder, long epoch, long uid) =>
        fixture.Query<long?>(
                "SELECT flags FROM placement WHERE folder_id = @folder AND uid_validity = @epoch AND uid = @uid",
                new { folder = folder.Value, epoch, uid })
            .Select(f => (PlacementFlagSet?)f!.Value)
            .FirstOrDefault();

    /// <summary>郵件已確認的標籤。</summary>
    public static HashSet<long> ConfirmedLabels(this MailFixture fixture, MessageId message) =>
        [.. fixture.Query<long>("SELECT label_id FROM message_label WHERE message_id = @id", new { id = message.Value })];

    public static string State(this MailFixture fixture, long operation) =>
        fixture.Query<string>("SELECT state FROM operation WHERE id = @id", new { id = operation }).Single();

    public static List<string?> Outcomes(this MailFixture fixture, long operation) =>
        fixture.Query<string?>("SELECT outcome FROM operation_target WHERE operation_id = @id ORDER BY id", new { id = operation });
}
