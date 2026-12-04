using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.Sync;

namespace MailDesk.Integration.Tests.Operations;

/// <summary>日誌中一個操作目前的狀態與它的目標結果。</summary>
/// <param name="State">狀態。</param>
/// <param name="Outcomes">每個目標的結果，依目標識別碼排序；尚未結束的目標是 <see langword="null"/>。</param>
/// <param name="Error">最後一次的錯誤類別與原因。</param>
internal sealed record OperationSnapshot(OperationState State, IReadOnlyList<string?> Outcomes, (string Category, string Reason)? Error);

/// <summary>
/// 以同步測試環境的資料庫建立郵件操作的意圖，就像介面做的一樣：讀出目標副本目前的世代與 UID，
/// 在一個來源是本機操作的交易中寫入批次與操作。測試接著只要等執行者把它送出。
/// </summary>
internal static class OperationFixtures
{
    /// <summary>建立一個設定旗標的操作。</summary>
    public static Task<long> SetFlagAsync(this SyncHarness harness, string folderPath, MailFlagKind flag, bool value, params string[] messageIds) =>
        harness.AppendAsync(
            folderPath,
            value ? "mail.markRead" : "mail.markUnread",
            messageIds,
            (folder, copies) => new PlannedOperation(
                harness.AccountId,
                folder,
                new SetFlagIntent(flag, value),
                [.. copies.Select(copy => new OperationTarget(copy.Message, copy.Copy) { Previous = !value })]));

    /// <summary>建立一個搬移的操作。</summary>
    public static async Task<long> MoveAsync(this SyncHarness harness, string folderPath, string destinationPath, params string[] messageIds)
    {
        FolderId destination = await harness.FolderAsync(destinationPath);
        return await harness.AppendAsync(
            folderPath,
            "mail.move",
            messageIds,
            (folder, copies) => new PlannedOperation(
                harness.AccountId,
                folder,
                new MoveIntent(destination),
                [.. copies.Select(copy => new OperationTarget(copy.Message, copy.Copy))]));
    }

    /// <summary>建立一個搬移的操作，目標是一封郵件在資料夾中的每一份副本（同一封郵件可以有多份合法的副本）。</summary>
    public static async Task<long> MoveEveryCopyAsync(this SyncHarness harness, string folderPath, string destinationPath, string messageId)
    {
        FolderId folder = await harness.FolderAsync(folderPath);
        FolderId destination = await harness.FolderAsync(destinationPath);
        List<(long Message, long Epoch, long Uid)> rows = await harness.QueryAsync<(long, long, long)>(
            """
            SELECT m.id, p.uid_validity, p.uid FROM message m JOIN placement p ON p.message_id = m.id
            WHERE m.account_id = @Account AND p.folder_id = @Folder AND m.header_message_id = @Header
            ORDER BY p.uid
            """,
            new { Account = harness.AccountId.Value, Folder = folder.Value, Header = messageId });
        return await harness.WriteAsync(transaction =>
        {
            long batch = harness.Operations.CreateBatch(transaction, "mail.move", 1, OperationSource.User);
            return harness.Operations.Append(
                transaction,
                batch,
                new PlannedOperation(
                    harness.AccountId,
                    folder,
                    new MoveIntent(destination),
                    [.. rows.Select(row => new OperationTarget(new MessageId(row.Message), new ConfirmedCopy(folder, (uint)row.Epoch, (uint)row.Uid)))]));
        });
    }

    /// <summary>建立一個永久刪除的操作。</summary>
    public static Task<long> ExpungeAsync(this SyncHarness harness, string folderPath, params string[] messageIds) =>
        harness.AppendAsync(
            folderPath,
            "mail.deletePermanently",
            messageIds,
            (folder, copies) => new PlannedOperation(
                harness.AccountId,
                folder,
                new ExpungeIntent(),
                [.. copies.Select(copy => new OperationTarget(copy.Message, copy.Copy))]));

    /// <summary>建立一個清空資料夾的操作，上界是資料夾檢查點的下一個 UID 減一。</summary>
    public static async Task<long> EmptyFolderAsync(this SyncHarness harness, string folderPath)
    {
        FolderId folder = await harness.FolderAsync(folderPath);
        long bound = (await harness.QueryAsync<long>("SELECT uid_next - 1 FROM folder_sync WHERE folder_id = @Folder", new { Folder = folder.Value })).Single();
        IReadOnlyList<TargetCopy> copies = await harness.CopiesUpToAsync(folder, bound);
        return await harness.WriteAsync(transaction =>
        {
            long batch = harness.Operations.CreateBatch(transaction, "folder.empty", 1, OperationSource.User);
            return harness.Operations.Append(
                transaction,
                batch,
                new PlannedOperation(
                    harness.AccountId,
                    folder,
                    new EmptyFolderIntent((uint)bound),
                    [.. copies.Select(copy => new OperationTarget(copy.Message, copy.Copy))]));
        });
    }

    /// <summary>一個操作目前的狀態、每個目標的結果與最後一次的錯誤。</summary>
    public static async Task<OperationSnapshot> SnapshotAsync(this SyncHarness harness, long operation)
    {
        (string State, string? Category, string? Reason) row = (await harness.QueryAsync<(string, string?, string?)>(
            "SELECT state, error_category, error_reason FROM operation WHERE id = @Id",
            new { Id = operation })).Single();
        IReadOnlyList<string?> outcomes = await harness.QueryAsync<string?>(
            "SELECT outcome FROM operation_target WHERE operation_id = @Id ORDER BY id",
            new { Id = operation });
        return new OperationSnapshot(
            Enum.Parse<OperationState>(row.State.Replace("_", string.Empty, StringComparison.Ordinal), ignoreCase: true),
            outcomes,
            row.Reason is null ? null : (row.Category!, row.Reason));
    }

    /// <summary>等到一個操作到達其中一個狀態。</summary>
    public static Task<OperationSnapshot> WaitForOperationAsync(this SyncHarness harness, long operation, params OperationState[] states) =>
        harness.WaitForOperationAsync(operation, null, states);

    /// <summary>等到一個操作到達其中一個狀態；手動時鐘時每次檢查之間推進 <paramref name="advance"/>，讓退避到期。</summary>
    public static async Task<OperationSnapshot> WaitForOperationAsync(
        this SyncHarness harness,
        long operation,
        TimeSpan? advance,
        params OperationState[] states)
    {
        OperationSnapshot? seen = null;
        await harness.WaitUntilAsync(
            async () =>
            {
                seen = await harness.SnapshotAsync(operation);
                return states.Contains(seen.State);
            },
            $"operation {operation} to reach {string.Join(" or ", states)}",
            advance);
        return seen!;
    }

    /// <summary>郵件在一個資料夾中的已確認副本。</summary>
    private static async Task<IReadOnlyList<TargetCopy>> CopiesAsync(this SyncHarness harness, FolderId folder, string[] messageIds)
    {
        List<(long Message, long Epoch, long Uid)> rows = await harness.QueryAsync<(long, long, long)>(
            """
            SELECT m.id, p.uid_validity, p.uid FROM message m JOIN placement p ON p.message_id = m.id
            WHERE m.account_id = @Account AND p.folder_id = @Folder AND m.header_message_id IN @Headers
            ORDER BY p.uid
            """,
            new { Account = harness.AccountId.Value, Folder = folder.Value, Headers = messageIds });
        Assert.Equal(messageIds.Length, rows.Count);
        return [.. rows.Select(row => new TargetCopy(new MessageId(row.Message), new ConfirmedCopy(folder, (uint)row.Epoch, (uint)row.Uid)))];
    }

    private static async Task<IReadOnlyList<TargetCopy>> CopiesUpToAsync(this SyncHarness harness, FolderId folder, long bound)
    {
        List<(long Message, long Epoch, long Uid)> rows = await harness.QueryAsync<(long, long, long)>(
            "SELECT message_id, uid_validity, uid FROM placement WHERE folder_id = @Folder AND uid <= @Bound ORDER BY uid",
            new { Folder = folder.Value, Bound = bound });
        return [.. rows.Select(row => new TargetCopy(new MessageId(row.Message), new ConfirmedCopy(folder, (uint)row.Epoch, (uint)row.Uid)))];
    }

    private static async Task<long> AppendAsync(
        this SyncHarness harness,
        string folderPath,
        string action,
        string[] messageIds,
        Func<FolderId, IReadOnlyList<TargetCopy>, PlannedOperation> plan)
    {
        FolderId folder = await harness.FolderAsync(folderPath);
        IReadOnlyList<TargetCopy> copies = await harness.CopiesAsync(folder, messageIds);
        return await harness.WriteAsync(transaction =>
        {
            long batch = harness.Operations.CreateBatch(transaction, action, messageIds.Length, OperationSource.User);
            return harness.Operations.Append(transaction, batch, plan(folder, copies));
        });
    }

    private sealed record TargetCopy(MessageId Message, ConfirmedCopy Copy);
}
