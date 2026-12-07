using Dapper;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>
/// 本機封存的匯入、資料夾與名稱。匯入的每個檔案依序：讀入記憶體（唯讀，讀完立即關閉）、以 MIME 解析器驗證與解析、
/// 以原始內容的雜湊確認還沒有匯入過、把原始內容與每個部分寫入內容檔案區，再在一個互動優先級、來源為本機操作的寫入交易中
/// 寫入郵件、部分的內容參照、摘要與本機副本。
/// </summary>
/// <remarks>
/// 日誌只記錄數量與結果的種類，不記錄檔名、路徑、主旨與位址。
/// </remarks>
public sealed partial class LocalArchiveService : ILocalArchive
{
    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly MailStore _store;
    private readonly ContentStore _content;
    private readonly BodyTextDecoder _decoder;
    private readonly ILogger<LocalArchiveService> _logger;

    /// <param name="writer">寫入者。</param>
    /// <param name="reader">唯讀的資料庫讀取：匯入之前確認原始內容還沒有匯入過、找出預設的資料夾。</param>
    /// <param name="store">郵件儲存；必須是寫入者登錄的交易參與者。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="decoder">內文的解碼器（摘要與閱讀使用同一個）。</param>
    /// <param name="logger">日誌。</param>
    public LocalArchiveService(IStorageWriter writer, IStorageReader reader, MailStore store, ContentStore content, BodyTextDecoder decoder, ILogger<LocalArchiveService> logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _reader = reader;
        _store = store;
        _content = content;
        _decoder = decoder;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ArchiveImportResult> ImportAsync(
        IReadOnlyList<ArchiveImportItem> items,
        FolderId? destination,
        LocalArchiveNames names,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(names);
        FolderId? folder = destination ?? await ExistingDefaultFolderAsync(cancellationToken).ConfigureAwait(false);
        AccountId? archive = folder is { } chosen ? await ArchiveOfAsync(chosen, cancellationToken).ConfigureAwait(false) : null;
        var results = new List<ArchiveImportItemResult>(items.Count);
        bool cancelled = false;
        foreach (ArchiveImportItem item in items)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            (ArchiveImportItemResult result, AccountId? created, FolderId? createdFolder) = await ImportOneAsync(item, folder, names, cancellationToken).ConfigureAwait(false);
            archive ??= created;
            folder ??= createdFolder;
            results.Add(result);
            progress?.Report(results.Count);
        }

        var outcome = new ArchiveImportResult(archive, folder, results, cancelled);
        Imported(_logger, outcome.ImportedCount, outcome.DuplicateCount, outcome.SkippedCount, cancelled);
        return outcome;
    }

    /// <inheritdoc />
    public Task<FolderId> CreateFolderAsync(string name, LocalArchiveNames names, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(names);
        return WriteAsync(
            transaction =>
            {
                AccountId archive = _store.EnsureLocalArchive(transaction, names.ArchiveName, names.FolderName).Account;
                return _store.AddArchiveFolder(transaction, archive, name);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task RenameFolderAsync(FolderId folder, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return WriteAsync(
            transaction =>
            {
                _store.RenameArchiveFolder(transaction, folder, name);
                return true;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task DeleteFolderAsync(FolderId folder, CancellationToken cancellationToken = default) =>
        WriteAsync(
            transaction =>
            {
                _store.DeleteArchiveFolder(transaction, folder);
                return true;
            },
            cancellationToken);

    /// <inheritdoc />
    public Task RenameAsync(AccountId archive, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return WriteAsync(
            transaction =>
            {
                _store.RenameLocalArchive(transaction, archive, name);
                return true;
            },
            cancellationToken);
    }

    /// <summary>
    /// 匯入一個檔案。資料夾還沒決定（本機封存還不存在）時，在寫入郵件的同一個交易中建立本機封存與預設資料夾。
    /// </summary>
    private async Task<(ArchiveImportItemResult Result, AccountId? Archive, FolderId? Folder)> ImportOneAsync(
        ArchiveImportItem item,
        FolderId? folder,
        LocalArchiveNames names,
        CancellationToken cancellationToken)
    {
        (ReadOnlyMemory<byte> raw, ArchiveImportOutcome? failure) = await ReadAsync(item, cancellationToken).ConfigureAwait(false);
        if (failure is { } outcome)
        {
            return (new ArchiveImportItemResult(item.Name, outcome), null, null);
        }

        if (MessageFileParser.Parse(raw) is not { } parsed)
        {
            return (new ArchiveImportItemResult(item.Name, ArchiveImportOutcome.NotMail), null, null);
        }

        if (parsed.Problems.Count > 0)
        {
            ParsedWithProblems(_logger, parsed.Problems.Count);
        }

        // 已經匯入過的原始內容不再寫入內容檔案區
        if (folder is not null && await FindDuplicateAsync(parsed.RawHash, cancellationToken).ConfigureAwait(false) is { } duplicate)
        {
            return (duplicate with { Name = item.Name }, null, null);
        }

        StoredContent rawContent = await _content.WriteAsync(parsed.Raw, cancellationToken).ConfigureAwait(false);
        var parts = new Dictionary<string, StoredContent>(StringComparer.Ordinal);
        foreach ((string section, byte[] bytes) in parsed.Contents)
        {
            parts[section] = await _content.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        }

        return await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                AccountId? created = null;
                FolderId? createdFolder = null;
                FolderId target;
                if (folder is { } existing)
                {
                    target = existing;
                }
                else
                {
                    LocalArchiveAccount archive = _store.EnsureLocalArchive(transaction, names.ArchiveName, names.FolderName);
                    created = archive.Account;
                    target = archive.Folder ?? FirstFolder(transaction, archive.Account);
                    createdFolder = target;
                }

                ArchivedMessage stored = _store.WriteArchiveMessage(transaction, target, parsed.Message, rawContent.Hash.Value, PlacementFlagSet.Seen);
                if (!stored.Created)
                {
                    return (Duplicate(transaction, item.Name, stored), created, createdFolder);
                }

                var decoded = new List<DecodedBodyPart>();
                foreach (MessagePart part in parsed.Message.Parts.OrderBy(part => part.Section, StringComparer.Ordinal))
                {
                    if (!parts.TryGetValue(part.Section, out StoredContent content))
                    {
                        continue;
                    }

                    _store.WritePartContent(transaction, stored.Message, part.Section, content.Hash.Value, content.Length);
                    if (part.Role == PartRole.Body)
                    {
                        decoded.Add(new DecodedBodyPart(part.ContentType, _decoder.Decode(parsed.Contents[part.Section], part.Charset, stored.Message, part.Section).Text));
                    }
                }

                _store.SetSnippet(transaction, stored.Message, MessageSnippet.FromBody(decoded));
                return (new ArchiveImportItemResult(item.Name, ArchiveImportOutcome.Imported) { Message = stored.Message, Thread = stored.Thread }, created, createdFolder);
            },
            CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>讀入檔案的內容（唯讀，讀完立即關閉）；不存在、無法讀取或太大時傳回原因。</summary>
    private static async Task<(ReadOnlyMemory<byte> Content, ArchiveImportOutcome? Failure)> ReadAsync(ArchiveImportItem item, CancellationToken cancellationToken)
    {
        if (item.Content is { } content)
        {
            return content.Length > MessageFileParser.MaxSize ? (default, ArchiveImportOutcome.TooLarge) : (content, null);
        }

        MessageFileRead read = await MessageFileReader.ReadAsync(item.Path!, cancellationToken).ConfigureAwait(false);
        return read.Outcome switch
        {
            MessageFileReadOutcome.Read => (read.Content, null),
            MessageFileReadOutcome.NotFound => (default, ArchiveImportOutcome.NotFound),
            MessageFileReadOutcome.TooLarge => (default, ArchiveImportOutcome.TooLarge),
            _ => (default, ArchiveImportOutcome.Unreadable),
        };
    }

    private Task<ArchiveImportItemResult?> FindDuplicateAsync(string rawHash, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.Query<(long Message, long Thread, string Folder)>(
                    """
                    SELECT m.id, m.thread_id, f.path FROM message m
                    JOIN account a ON a.id = m.account_id AND a.kind = 'local_archive'
                    JOIN placement p ON p.message_id = m.id AND p.uid IS NULL
                    JOIN folder f ON f.id = p.folder_id
                    WHERE m.identity_key = @Key
                    """,
                    new { Key = MailStore.LocalArchiveKeyPrefix + rawHash },
                    transaction)
                .Select(row => new ArchiveImportItemResult(string.Empty, ArchiveImportOutcome.Duplicate)
                {
                    Message = new MessageId(row.Message),
                    Thread = new ThreadId(row.Thread),
                    ExistingFolder = row.Folder,
                })
                .FirstOrDefault(),
            cancellationToken);

    private static ArchiveImportItemResult Duplicate(IWriteTransaction transaction, string name, ArchivedMessage stored) =>
        new(name, ArchiveImportOutcome.Duplicate)
        {
            Message = stored.Message,
            Thread = stored.Thread,
            ExistingFolder = transaction.Query("SELECT path FROM folder WHERE id = @id", r => r.GetString(0), ("@id", stored.Folder.Value)).FirstOrDefault(),
        };

    /// <summary>本機封存最早建立的資料夾；本機封存不存在或沒有資料夾時為 <see langword="null"/>。</summary>
    private Task<FolderId?> ExistingDefaultFolderAsync(CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<long?>(
                    "SELECT min(f.id) FROM folder f JOIN account a ON a.id = f.account_id WHERE a.kind = 'local_archive' AND f.kind = 'folder'",
                    transaction: transaction) is { } id
                ? new FolderId(id)
                : (FolderId?)null,
            cancellationToken);

    private Task<AccountId?> ArchiveOfAsync(FolderId folder, CancellationToken cancellationToken) =>
        _reader.ReadAsync<AccountId?>(
            (connection, transaction) => connection.ExecuteScalar<long?>(
                    "SELECT f.account_id FROM folder f JOIN account a ON a.id = f.account_id WHERE f.id = @Id AND f.kind = 'folder' AND a.kind = 'local_archive'",
                    new { Id = folder.Value },
                    transaction) is { } account
                ? new AccountId(account)
                : throw new InvalidOperationException("The destination is not a local archive folder."),
            cancellationToken);

    private static FolderId FirstFolder(IWriteTransaction transaction, AccountId archive) =>
        FirstFolderOrNull(transaction, archive) ?? throw new InvalidOperationException("The local archive has no folder to import into.");

    private static FolderId? FirstFolderOrNull(IWriteTransaction transaction, AccountId archive) =>
        transaction.Int64OrNull("SELECT min(id) FROM folder WHERE account_id = @account AND kind = 'folder'", ("@account", archive.Value)) is { } id
            ? new FolderId(id)
            : null;

    private Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work, CancellationToken cancellationToken) =>
        _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, work, cancellationToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "Imported message files into the local archive: {Imported} imported, {Duplicates} already archived, {Skipped} skipped, cancelled: {Cancelled}")]
    private static partial void Imported(ILogger logger, int imported, int duplicates, int skipped, bool cancelled);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A message file was parsed with {Problems} data problem(s); the readable parts were imported")]
    private static partial void ParsedWithProblems(ILogger logger, int problems);
}
