using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>
/// 上傳的入口：檢查重複、建立上傳要求並喚醒目的帳號的上傳工作。日誌只記錄要求與帳號的識別碼和郵件數。
/// </summary>
public sealed partial class ArchiveUploadService : IArchiveUpload
{
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly ArchiveUploadStore _store;
    private readonly ArchiveUploadWorkSource _source;
    private readonly ILogger<ArchiveUploadService> _logger;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者；要求以互動優先級、本機操作的來源寫入。</param>
    /// <param name="store">上傳的狀態機。</param>
    /// <param name="source">上傳工作的來源：建立要求之後喚醒目的帳號的工作，並通知活動明細。</param>
    /// <param name="logger">日誌。</param>
    public ArchiveUploadService(IStorageReader reader, IStorageWriter writer, ArchiveUploadStore store, ArchiveUploadWorkSource source, ILogger<ArchiveUploadService> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _store = store;
        _source = source;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<ArchiveUploadCheck> CheckAsync(IReadOnlyCollection<MessageId> messages, FolderId destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return _reader.ReadAsync((connection, transaction) => ArchiveUploadStore.Check(connection, transaction, messages, destination), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ArchiveUploadStarted?> UploadAsync(IReadOnlyCollection<MessageId> messages, FolderId destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        CreatedArchiveUpload? created = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => _store.CreateRequest(transaction, messages, destination),
            cancellationToken).ConfigureAwait(false);
        if (created is null)
        {
            UploadRefused(_logger, destination.Value, messages.Count);
            return null;
        }

        UploadRequested(_logger, created.Request, created.Account.Value, created.Messages);
        _source.NotifyChanged();
        _source.Wake(created.Account);
        return new ArchiveUploadStarted(created.Request, created.Messages);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Archive upload request {Request} to account {AccountId}: {Messages} message(s)")]
    private static partial void UploadRequested(ILogger logger, long request, long accountId, int messages);

    [LoggerMessage(Level = LogLevel.Information, Message = "Archive upload to collection {FolderId} was not created: the destination cannot receive uploads or none of the {Selected} selected message(s) is archived")]
    private static partial void UploadRefused(ILogger logger, long folderId, int selected);
}
