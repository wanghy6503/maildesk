using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Folders;

/// <summary>
/// 資料夾與標籤管理的實作：建立、更名與刪除經由帳號的同步執行者在命令連線上立即執行，
/// 指定用途只改本機，清空與全部標為已讀寫入操作日誌。
/// </summary>
/// <remarks>
/// <para>
/// 伺服器的命令與本機的寫入是兩步：命令成功之後才在一個交易中更新集合。中間當機時集合的狀態與伺服器不一致，
/// 由下一次列出資料夾修正，這也是執行者在命令失敗時排定列出資料夾的原因。
/// </para>
/// <para>日誌只記錄帳號代碼與資料夾識別碼，不記錄名稱與路徑。</para>
/// </remarks>
public sealed partial class FolderManagement : IFolderManagement
{
    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly MailStore _store;
    private readonly IMailOperations _operations;
    private readonly OperationLog _log;
    private readonly IMailSyncService _sync;
    private readonly FolderCommandRunner _runner;
    private readonly ILogger _logger;

    /// <param name="writer">單一寫入者。</param>
    /// <param name="reader">唯讀連線。</param>
    /// <param name="store">郵件儲存。</param>
    /// <param name="operations">郵件操作的入口；全部標為已讀經由它套用動作策略。</param>
    /// <param name="log">操作日誌；清空資料夾直接寫入批次與操作。</param>
    /// <param name="sync">帳號的同步狀態；建立、更名與刪除需要帳號已經連上伺服器。</param>
    /// <param name="runner">把資料夾命令送到帳號的同步執行者。</param>
    /// <param name="logger">日誌。</param>
    public FolderManagement(
        IStorageWriter writer,
        IStorageReader reader,
        MailStore store,
        IMailOperations operations,
        OperationLog log,
        IMailSyncService sync,
        FolderCommandRunner runner,
        ILogger<FolderManagement> logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _reader = reader;
        _store = store;
        _operations = operations;
        _log = log;
        _sync = sync;
        _runner = runner;
        _logger = logger;
    }

    /// <inheritdoc />
    public async ValueTask<FolderCommandFacts?> GetFactsAsync(FolderTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return await _reader.ReadAsync(
            (connection, transaction) => FolderQueries.ReadFacts(connection, transaction, target, IsConnected),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<FolderNamingRules?> GetNamingRulesAsync(AccountId account, FolderId? parent, CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            (connection, transaction) => FolderQueries.ReadNamingRules(connection, transaction, account, parent),
            cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<FolderCommandResult> CreateAsync(AccountId account, FolderId? parent, string name, CancellationToken cancellationToken)
    {
        // 本機封存沒有伺服器也沒有階層：資料夾在本機的最上層立即建立
        bool local = await IsLocalArchiveAsync(account, cancellationToken).ConfigureAwait(false);
        if (local)
        {
            parent = null;
        }

        FolderNamingRules rules = await GetNamingRulesAsync(account, parent, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The account or the parent collection does not exist.");
        if (FolderNames.Check(name, rules.Separator, rules.Siblings) is { } problem)
        {
            throw new ArgumentException($"The name is not valid: {problem}.", nameof(name));
        }

        string trimmed = name.Trim();
        if (local)
        {
            FolderId created = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction => _store.AddArchiveFolder(transaction, account, trimmed),
                cancellationToken).ConfigureAwait(false);
            CollectionCreated(_logger, account.Value, created.Value);
            return FolderCommandResult.Success(created);
        }

        return await RunAsync(
            FolderCommandKind.Create,
            account,
            async (session, ct) =>
            {
                RemoteFolder? created;
                try
                {
                    created = await session.CreateFolderAsync(rules.ParentPath, trimmed, ct);
                }
                catch (MailErrorException exception) when (ImapErrorClassifier.HasResponseCode(exception.Error, "ALREADYEXISTS"))
                {
                    // 已經存在時不算失敗：郵件程式庫通常已經這樣處理，這裡涵蓋它仍然擲出的情形；列出那個資料夾，使用者得到他要的集合
                    string path = FolderNames.FullPath(rules.ParentPath, trimmed, session.Namespace.Delimiter, session.Namespace.Prefix);
                    created = await session.FindFolderAsync(path, ct);
                    if (created is null)
                    {
                        throw;
                    }
                }

                return await WriteCreatedAsync(account, created, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<FolderCommandResult> RenameAsync(FolderId collection, string name, CancellationToken cancellationToken)
    {
        CollectionDetails details = await DetailsAsync(collection, cancellationToken).ConfigureAwait(false);
        if (details.Role is not FolderRole.General)
        {
            throw new InvalidOperationException("The inbox and collections with a role keep their name.");
        }

        FolderNamingRules rules = await GetNamingRulesAsync(details.Account, details.Parent, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The account does not exist.");
        IReadOnlyList<string> siblings = [.. rules.Siblings.Where(sibling =>
            !string.Equals(sibling, FolderNames.LastSegment(details.Path, rules.Separator), StringComparison.Ordinal))];
        if (FolderNames.Check(name, rules.Separator, siblings) is { } problem)
        {
            throw new ArgumentException($"The name is not valid: {problem}.", nameof(name));
        }

        string trimmed = name.Trim();
        if (details.IsLocalArchive)
        {
            await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction => _store.RenameArchiveFolder(transaction, collection, trimmed),
                cancellationToken).ConfigureAwait(false);
            CollectionRenamed(_logger, details.Account.Value, collection.Value);
            return FolderCommandResult.Success();
        }

        return await RunAsync(
            FolderCommandKind.Rename,
            details.Account,
            async (session, ct) =>
            {
                RemoteFolder renamed = await session.RenameFolderAsync(details.Path, trimmed, ct);
                await _writer.ExecuteAsync(
                    WritePriority.Interactive,
                    ChangeOrigin.LocalAction,
                    transaction => _store.RenameCollection(transaction, collection, renamed.Path),
                    cancellationToken).ConfigureAwait(false);
                CollectionRenamed(_logger, details.Account.Value, collection.Value);
                return FolderCommandResult.Success();
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<FolderCommandResult> DeleteAsync(FolderId collection, CancellationToken cancellationToken)
    {
        CollectionDetails details = await DetailsAsync(collection, cancellationToken).ConfigureAwait(false);
        FolderCommandFacts facts = await GetFactsAsync(FolderTarget.ForCollection(details.Account, collection), cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The collection does not exist.");

        // 介面在開啟確認之前查過一次；條件可能在使用者看對話框的期間改變，所以執行前再檢查
        if (FolderCommandAvailability.Evaluate(FolderCommandKind.Delete, facts with { IsConnected = true }) is { } reason)
        {
            throw new InvalidOperationException($"The collection cannot be deleted: {reason}.");
        }

        if (details.IsLocalArchive)
        {
            await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction => _store.DeleteArchiveFolder(transaction, collection),
                cancellationToken).ConfigureAwait(false);
            CollectionDeleted(_logger, details.Account.Value, collection.Value);
            return FolderCommandResult.Success();
        }

        return await RunAsync(
            FolderCommandKind.Delete,
            details.Account,
            async (session, ct) =>
            {
                await session.DeleteFolderAsync(details.Path, ct);
                await _writer.ExecuteAsync(
                    WritePriority.Interactive,
                    ChangeOrigin.LocalAction,
                    transaction => _store.DeleteCollection(transaction, collection),
                    cancellationToken).ConfigureAwait(false);
                CollectionDeleted(_logger, details.Account.Value, collection.Value);
                return FolderCommandResult.Success();
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask AssignRoleAsync(FolderId collection, FolderRole role, CancellationToken cancellationToken)
    {
        if (role == FolderRole.Inbox)
        {
            throw new ArgumentException("The inbox is decided by the server and cannot be assigned.", nameof(role));
        }

        CollectionDetails details = await DetailsAsync(collection, cancellationToken).ConfigureAwait(false);
        if (details.IsLabel || details.UsesLabels)
        {
            throw new InvalidOperationException("Only folders of an account that does not use labels have an assignable role.");
        }

        if (details.Role == FolderRole.Inbox)
        {
            throw new InvalidOperationException("The inbox keeps its role.");
        }

        await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => _store.AssignRole(transaction, collection, FolderQueries.ToCollectionRole(role)),
            cancellationToken).ConfigureAwait(false);
        RoleAssigned(_logger, details.Account.Value, collection.Value, role);
    }

    /// <inheritdoc />
    public async ValueTask<OperationOutcome> EmptyAsync(FolderId collection, CancellationToken cancellationToken) =>
        await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => FolderQueries.WriteEmptyFolder(transaction, _log, collection),
            cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<OperationOutcome> MarkAllReadAsync(FolderTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        MailboxView view = target.Kind == FolderTargetKind.Collection
            ? await CollectionViewAsync(target, cancellationToken).ConfigureAwait(false)
            : ViewOf(target);
        IReadOnlyList<ThreadId> threads = await _reader.ReadAsync(
            (connection, transaction) => FolderQueries.ReadUnreadThreads(connection, transaction, view),
            cancellationToken).ConfigureAwait(false);
        return threads.Count == 0
            ? new OperationOutcome(null, [], [], [], CanUndo: false)
            : await _operations.PerformAsync(new MailAction(MailActionKind.MarkRead), view, threads, OperationSource.User, cancellationToken)
                .ConfigureAwait(false);
    }

    /// <summary>跨帳號檢視對應的檢視；全部標為已讀在它上面執行。</summary>
    private static MailboxView ViewOf(FolderTarget target) => target.Kind switch
    {
        FolderTargetKind.CrossAccountView => new MailboxView(target.View!.Value),
        _ => throw new ArgumentException("An account node has no messages of its own.", nameof(target)),
    };

    /// <summary>集合對應的資料夾或標籤檢視，與資料夾窗格前往它時的檢視相同。</summary>
    private async Task<MailboxView> CollectionViewAsync(FolderTarget target, CancellationToken cancellationToken)
    {
        CollectionDetails details = await DetailsAsync(target.Id!.Value, cancellationToken).ConfigureAwait(false);
        return new MailboxView(details.IsLabel ? MailboxViewKind.Label : MailboxViewKind.Folder, details.Account, target.Id);
    }

    private async Task<bool> IsLocalArchiveAsync(AccountId account, CancellationToken cancellationToken) =>
        await _reader.ReadAsync((connection, transaction) => FolderQueries.IsLocalArchive(connection, transaction, account), cancellationToken).ConfigureAwait(false);

    private bool IsConnected(AccountId account) =>
        _sync.StatusOf(account)?.State is AccountSyncState.Syncing or AccountSyncState.Synced;

    /// <summary>把一個資料夾命令交給帳號的同步執行者，並把連線與伺服器的失敗轉成結果。</summary>
    private async Task<FolderCommandResult> RunAsync(
        FolderCommandKind kind,
        AccountId account,
        Func<ImapSession, CancellationToken, Task<FolderCommandResult>> command,
        CancellationToken cancellationToken)
    {
        if (!IsConnected(account))
        {
            return FolderCommandResult.Failed(FolderCommandFailure.NotConnected);
        }

        try
        {
            return await _runner.RunAsync(account, command, cancellationToken).ConfigureAwait(false);
        }
        catch (MailErrorException exception)
        {
            FolderCommandFailure failure = Classify(kind, exception.Error);
            FolderCommandRejected(_logger, account.Value, exception.Error.Category, exception.Error.Reason, exception.Error.Diagnostic, failure);
            return FolderCommandResult.Failed(failure);
        }
    }

    /// <summary>
    /// 把伺服器或連線的錯誤轉成給使用者的原因。連線中斷與逾時的結果不明：命令可能已經生效，
    /// 由執行者排定的下一次列出資料夾決定實際的狀態。
    /// </summary>
    /// <remarks>
    /// 沒有回應碼的 NO 對建立與更名來說幾乎都是名稱的問題（保留字元、層級太深），對刪除則是伺服器不允許
    /// （例如還有本機看不到的下層）；已經存在只會出現在更名，建立的已經存在在這之前就視同成功。
    /// </remarks>
    private static FolderCommandFailure Classify(FolderCommandKind kind, MailError error) => error.Reason switch
    {
        MailErrorReason.FolderMissing => FolderCommandFailure.NotFound,
        MailErrorReason.AccessBlocked => FolderCommandFailure.NoPermission,
        MailErrorReason.CommandRejected when ImapErrorClassifier.HasResponseCode(error, "ALREADYEXISTS") => FolderCommandFailure.AlreadyExists,
        MailErrorReason.CommandRejected => kind == FolderCommandKind.Delete ? FolderCommandFailure.Rejected : FolderCommandFailure.NameRejected,
        MailErrorReason.ConnectionLost or MailErrorReason.TimedOut => FolderCommandFailure.Unknown,
        MailErrorReason.Unreachable => FolderCommandFailure.NotConnected,
        _ => FolderCommandFailure.ServerFailure,
    };

    private async Task<FolderCommandResult> WriteCreatedAsync(AccountId account, RemoteFolder created, CancellationToken cancellationToken)
    {
        FolderId id = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => _store.UpsertCollection(
                transaction,
                account,
                created.Treatment == FolderTreatment.Label ? CollectionKind.Label : CollectionKind.Folder,
                created.Path,
                created.Delimiter?.ToString(),
                created.Role),
            cancellationToken).ConfigureAwait(false);
        CollectionCreated(_logger, account.Value, id.Value);
        return FolderCommandResult.Success(id);
    }

    private async Task<CollectionDetails> DetailsAsync(FolderId collection, CancellationToken cancellationToken) =>
        await _reader.ReadAsync((connection, transaction) => FolderQueries.ReadDetails(connection, transaction, collection), cancellationToken)
            .ConfigureAwait(false)
        ?? throw new InvalidOperationException("The collection does not exist.");

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: created collection {FolderId}")]
    private static partial void CollectionCreated(ILogger logger, long accountId, long folderId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: renamed collection {FolderId}")]
    private static partial void CollectionRenamed(ILogger logger, long accountId, long folderId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: deleted collection {FolderId}")]
    private static partial void CollectionDeleted(ILogger logger, long accountId, long folderId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: collection {FolderId} was given the {Role} role by the user")]
    private static partial void RoleAssigned(ILogger logger, long accountId, long folderId, FolderRole role);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId}: a folder command failed with {Category}/{Reason} ({Diagnostic}); reported as {Failure}")]
    private static partial void FolderCommandRejected(
        ILogger logger,
        long accountId,
        MailErrorCategory category,
        MailErrorReason reason,
        string? diagnostic,
        FolderCommandFailure failure);
}

/// <summary>一個集合執行命令需要的基本資料。</summary>
/// <param name="Account">所屬帳號。</param>
/// <param name="Path">伺服器上的完整路徑。</param>
/// <param name="Parent">上層的集合；在最上層時為 <see langword="null"/>。</param>
/// <param name="Role">用途。</param>
/// <param name="IsLabel">是標籤而不是資料夾。</param>
/// <param name="UsesLabels">帳號使用標籤。</param>
internal sealed record CollectionDetails(AccountId Account, string Path, FolderId? Parent, FolderRole Role, bool IsLabel, bool UsesLabels)
{
    /// <summary>集合是本機封存的資料夾：命令立即在本機完成。</summary>
    public bool IsLocalArchive { get; init; }
}
