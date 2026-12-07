using Dapper;
using MailDesk.Core.Content;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Export;

/// <summary>
/// 匯出原始郵件：完整原始內容一律經由內容服務取得（尚未下載時先下載，本機封存的原件直接讀取），
/// 寫到目的地旁的暫存檔，完整之後才改為正式的名稱。日誌只記錄數量與結果，不記錄檔名、路徑與主旨。
/// </summary>
public sealed partial class MessageExport : IMessageExport
{
    /// <summary>
    /// 資料夾或標籤中的郵件，依收信時間由舊到新：已確認的副本在這個資料夾，或帶有這個標籤。
    /// 孤兒、被取代的伺服器副本與本機草稿郵件（沒有原始內容）不匯出。
    /// </summary>
    private const string MessagesSql =
        """
        SELECT m.id AS Id, m.subject AS Subject, m.addresses AS Addresses, m.received_at AS ReceivedAt FROM message m
        WHERE m.orphaned_at IS NULL AND m.is_superseded = 0 AND substr(m.identity_key, 1, 2) <> 'd:'
          AND (EXISTS (SELECT 1 FROM placement p WHERE p.message_id = m.id AND p.folder_id = @Folder)
               OR EXISTS (SELECT 1 FROM message_label l WHERE l.message_id = m.id AND l.label_id = @Folder))
        ORDER BY m.received_at, m.id
        """;

    private const string PartialExtension = ".partial";

    private readonly IStorageReader _reader;
    private readonly IMessageContentService _content;
    private readonly ILogger<MessageExport> _logger;

    /// <param name="reader">唯讀的資料庫讀取：資料夾中的郵件。</param>
    /// <param name="content">郵件內容的服務：完整原始內容的取得與下載。</param>
    /// <param name="logger">日誌。</param>
    public MessageExport(IStorageReader reader, IMessageContentService content, ILogger<MessageExport> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _content = content;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<RawExportResult> ExportMessageAsync(MessageId message, string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        RawExportResult result = await WriteAsync(message, path, cancellationToken).ConfigureAwait(false);
        MessageExported(_logger, message.Value, result.Outcome);
        return result;
    }

    /// <inheritdoc />
    public async Task<FolderExportResult> ExportFolderAsync(
        FolderId collection,
        FolderExportFormat format,
        string destination,
        string fallbackName,
        IProgress<FolderExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(fallbackName);
        List<ExportRow> rows = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<ExportRow>(MessagesSql, new { Folder = collection.Value }, transaction).AsList(),
            cancellationToken).ConfigureAwait(false);
        FolderExportResult result = format == FolderExportFormat.EmlFiles
            ? await ExportFilesAsync(rows, destination, fallbackName, progress, cancellationToken).ConfigureAwait(false)
            : await ExportMboxAsync(rows, destination, progress, cancellationToken).ConfigureAwait(false);
        FolderExported(_logger, collection.Value, format, result.Exported, result.Skipped, result.Cancelled);
        return result;
    }

    /// <summary>每封一個 EML 檔；取消時已寫出的保留、寫到一半的刪除。</summary>
    private async Task<FolderExportResult> ExportFilesAsync(
        List<ExportRow> rows,
        string directory,
        string fallbackName,
        IProgress<FolderExportProgress>? progress,
        CancellationToken cancellationToken)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        int skipped = 0;
        try
        {
            foreach (ExportRow row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = ExportFileNames.Unique(
                    ExportFileNames.ForSubject(row.Subject, fallbackName),
                    ExportFileNames.EmlExtension,
                    candidate => used.Contains(candidate) || File.Exists(Path.Combine(directory, candidate)));
                used.Add(name);
                string path = Path.Combine(directory, name);
                RawExportResult result = await WriteAsync(new MessageId(row.Id), path, cancellationToken).ConfigureAwait(false);
                if (result.Outcome == ContentOutcome.Completed)
                {
                    files.Add(path);
                }
                else
                {
                    skipped++;
                }

                progress?.Report(new FolderExportProgress(files.Count + skipped, rows.Count));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new FolderExportResult(files.Count, skipped, Cancelled: true, files);
        }

        return new FolderExportResult(files.Count, skipped, Cancelled: false, files);
    }

    /// <summary>一個 mbox 檔；取消或失敗時整個不留下。</summary>
    private async Task<FolderExportResult> ExportMboxAsync(
        List<ExportRow> rows,
        string path,
        IProgress<FolderExportProgress>? progress,
        CancellationToken cancellationToken)
    {
        string temporary = TemporaryPath(path);
        int exported = 0;
        int skipped = 0;
        try
        {
            await using (var mbox = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                foreach (ExportRow row in rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var buffer = new MemoryStream();
                    RawExportResult result = await _content.ExportRawAsync(new MessageId(row.Id), buffer, progress: null, cancellationToken).ConfigureAwait(false);
                    if (result.Outcome == ContentOutcome.Completed)
                    {
                        IReadOnlyList<EmailAddress> from = MailJson.All(row.Addresses).From;
                        string? sender = from.Count > 0 ? from[0].Address : null;
                        await MboxWriter.AppendAsync(mbox, buffer.GetBuffer().AsMemory(0, (int)buffer.Length), sender, DateTimeOffset.FromUnixTimeMilliseconds(row.ReceivedAt), cancellationToken).ConfigureAwait(false);
                        exported++;
                    }
                    else
                    {
                        skipped++;
                    }

                    progress?.Report(new FolderExportProgress(exported + skipped, rows.Count));
                }

                await mbox.FlushAsync(cancellationToken).ConfigureAwait(false);
                mbox.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
            return new FolderExportResult(exported, skipped, Cancelled: false, [path]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDelete(temporary);
            return new FolderExportResult(exported, skipped, Cancelled: true, []);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>把完整原始內容寫到暫存檔，完整之後改為 <paramref name="path"/>；沒有完成時刪除暫存檔。</summary>
    private async Task<RawExportResult> WriteAsync(MessageId message, string path, CancellationToken cancellationToken)
    {
        string temporary = TemporaryPath(path);
        try
        {
            RawExportResult result;
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                result = await _content.ExportRawAsync(message, stream, progress: null, cancellationToken).ConfigureAwait(false);
                if (result.Outcome == ContentOutcome.Completed)
                {
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                }
            }

            if (result.Outcome != ContentOutcome.Completed)
            {
                TryDelete(temporary);
                return result;
            }

            File.Move(temporary, path, overwrite: true);
            return result;
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>目的地同一個資料夾中的暫存檔名，改名時不跨磁碟。</summary>
    private static string TemporaryPath(string path) =>
        Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new ArgumentException("The destination has no folder.", nameof(path)),
            "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + PartialExtension);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 被其他程式短暫開著時留下；檔名以句點開頭並以 .partial 結尾，看得出是沒有完成的檔案
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Exported message {MessageId} as an EML file: {Outcome}")]
    private static partial void MessageExported(ILogger logger, long messageId, ContentOutcome outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "Exported collection {FolderId} as {Format}: {Exported} written, {Skipped} skipped, cancelled: {Cancelled}")]
    private static partial void FolderExported(ILogger logger, long folderId, FolderExportFormat format, int exported, int skipped, bool cancelled);

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class ExportRow
    {
        public long Id { get; init; }

        public string Subject { get; init; } = string.Empty;

        public string Addresses { get; init; } = "{}";

        public long ReceivedAt { get; init; }
    }
#pragma warning restore CA1812
}
