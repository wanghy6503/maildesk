using System.Text.Json;
using Dapper;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Conversion;

/// <summary>
/// 衍生內容的鍵：郵件、內文的內容雜湊、模式、引擎版本、字典版本、保護詞版本與管線版本。任何一項不同就是不同的衍生內容。
/// </summary>
/// <param name="Message">郵件。</param>
/// <param name="BodyHash">內文部分（部分編號、格式、是否截斷與解碼後的文字）的 SHA-256，64 個小寫十六進位字元。</param>
/// <param name="Mode">模式；不得是不轉換。</param>
/// <param name="EngineVersion">轉換引擎的版本。</param>
/// <param name="DictionaryVersion">字典的版本。</param>
/// <param name="TermsVersion">保護詞清單的版本。</param>
/// <param name="PipelineVersion">內容管線（消毒與轉換規則）的版本。</param>
public sealed record DerivedContentKey(
    MessageId Message,
    string BodyHash,
    ChineseConversionMode Mode,
    string EngineVersion,
    string DictionaryVersion,
    int TermsVersion,
    int PipelineVersion);

/// <summary>一次回收的結果。</summary>
/// <param name="Removed">移除的衍生內容列數。</param>
/// <param name="DeletedFiles">之後刪除的內容檔案數。</param>
public readonly record struct DerivedContentEviction(int Removed, int DeletedFiles);

/// <summary>
/// 內文的衍生內容快取：一封郵件的內文中每段需要轉換的原文與轉換的結果，內容存在內容檔案區，
/// <c>derived_content</c> 記錄完整的鍵、內容雜湊、大小與最後使用的時間。同一封郵件以同樣的鍵再次開啟時直接使用，不再呼叫引擎。
/// </summary>
/// <remarks>
/// <para>
/// 讀取一律以完整的鍵查詢，所以鍵的任何一項改變時舊的內容不再被使用，也不需要主動失效。結果的鍵是原文，
/// 所以內容管線一律由原文轉換。內容檔案遺失或無法解讀時視為沒有快取。
/// </para>
/// <para>
/// 寫入在背景依序進行（背景優先級），不延遲顯示；郵件在寫入之前被清除時不寫入。回收依最後使用的時間與總量上限，
/// 移除參照之後只刪除沒有被任何來源參照的檔案，與內文快取的回收使用同一套內容檔案區的機制，不影響原件。
/// </para>
/// </remarks>
public sealed partial class DerivedContentCache
{
    /// <summary>超過這麼久沒有使用的衍生內容在回收時移除。</summary>
    public static readonly TimeSpan UnusedRetention = TimeSpan.FromDays(30);

    /// <summary>最後使用的時間比現在早這麼久以上時，讀取才更新它（避免每次開信都寫入）。</summary>
    public static readonly TimeSpan TouchInterval = TimeSpan.FromHours(1);

    /// <summary>衍生內容的總量上限；超過時從最久沒有使用的開始移除。</summary>
    public const long MaxTotalBytes = 64L * 1024 * 1024;

    private const int EvictionBatch = 200;

    private const string KeyCondition =
        "message_id = @message AND body_hash = @body AND mode = @mode AND engine_version = @engine AND dictionary_version = @dictionary "
        + "AND terms_version = @terms AND pipeline_version = @pipeline";

    private static readonly JsonSerializerOptions Json = new();

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly ContentStore _content;
    private readonly TimeProvider _time;
    private readonly ILogger<DerivedContentCache> _logger;
    private readonly Lock _gate = new();
    private Task _pending = Task.CompletedTask;

    /// <param name="reader">讀取衍生內容的鍵。</param>
    /// <param name="writer">寫入與回收。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="timeProvider">最後使用的時間與回收的界線。</param>
    /// <param name="logger">日誌：只記錄郵件識別碼、數量與失敗的類型，不記錄任何文字。</param>
    public DerivedContentCache(IStorageReader reader, IStorageWriter writer, ContentStore content, TimeProvider timeProvider, ILogger<DerivedContentCache> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _content = content;
        _time = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// 讀取鍵完全相同的衍生內容；沒有、內容檔案遺失或無法解讀時傳回 <see langword="null"/>。不擲出例外（取消除外）。
    /// 讀到時在背景更新最後使用的時間。
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>?> TryReadAsync(DerivedContentKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        try
        {
            List<(string Hash, long LastUsed)> rows = await _reader.ReadAsync(
                (connection, transaction) => connection.Query<(string, long)>(
                    "SELECT content_hash, last_used_at FROM derived_content WHERE " + KeyCondition,
                    Parameters(key),
                    transaction).AsList(),
                cancellationToken).ConfigureAwait(false);
            if (rows is not [var found] || !ContentHash.TryParse(found.Hash, out ContentHash hash) || !_content.TryOpenRead(hash, out Stream? stream))
            {
                return null;
            }

            string[][]? pairs;
            await using (stream.ConfigureAwait(false))
            {
                pairs = await JsonSerializer.DeserializeAsync<string[][]>(stream, Json, cancellationToken).ConfigureAwait(false);
            }

            if (pairs is null || pairs.Any(pair => pair is not { Length: 1 or 2 } || pair.Any(text => text is null)))
            {
                return null;
            }

            long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
            if (now - found.LastUsed >= (long)TouchInterval.TotalMilliseconds)
            {
                Enqueue(() => TouchAsync(key, now));
            }

            var results = new Dictionary<string, string>(pairs.Length, StringComparer.Ordinal);
            foreach (string[] pair in pairs)
            {
                results[pair[0]] = pair.Length == 2 ? pair[1] : pair[0];
            }

            return results;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or IOException or SqliteException or UnauthorizedAccessException)
        {
            ReadFailed(_logger, key.Message.Value, exception.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// 在背景保存一封郵件的轉換結果（原文對應到轉換後的文字，未改變的文字對應到自己）。不等待寫入完成；
    /// 失敗只記錄。同一個鍵已有內容時以新的取代。
    /// </summary>
    public void Save(DerivedContentKey key, IReadOnlyDictionary<string, string> results)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(results);
        string[][] pairs = [.. results.Select(entry => string.Equals(entry.Key, entry.Value, StringComparison.Ordinal) ? new[] { entry.Key } : new[] { entry.Key, entry.Value })];
        Enqueue(() => SaveAsync(key, pairs));
    }

    /// <summary>等待目前排定的背景寫入（保存與更新最後使用的時間）都完成。</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate)
        {
            return _pending;
        }
    }

    /// <summary>
    /// 回收：移除超過 <see cref="UnusedRetention"/> 沒有使用的衍生內容，總量仍超過 <see cref="MaxTotalBytes"/> 時從最久沒有使用的開始移除；
    /// 提交後刪除不再被任何來源參照的內容檔案。
    /// </summary>
    /// <param name="sources">所有參照內容檔案的來源（包含衍生內容自己）。</param>
    /// <param name="cancellationToken">取消；已提交的移除不復原。</param>
    public async Task<DerivedContentEviction> CollectAsync(IEnumerable<IContentReferenceSource> sources, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        long cutoff = (_time.GetUtcNow() - UnusedRetention).ToUnixTimeMilliseconds();
        (int removed, List<string> hashes) = await _writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.Maintenance,
            transaction => Evict(transaction.Connection, transaction.Transaction, cutoff),
            cancellationToken).ConfigureAwait(false);
        int deleted = 0;
        if (hashes.Count > 0)
        {
            ContentCleanupResult result = await _content.DeleteUnreferencedAsync(
                hashes.Select(ContentHash.Parse),
                sources,
                _reader,
                cancellationToken).ConfigureAwait(false);
            deleted = result.DeletedFiles;
        }

        if (removed > 0)
        {
            Collected(_logger, removed, deleted);
        }

        return new DerivedContentEviction(removed, deleted);
    }

    private static object Parameters(DerivedContentKey key) => new
    {
        message = key.Message.Value,
        body = key.BodyHash,
        mode = DisplayConversionService.Name(key.Mode),
        engine = key.EngineVersion,
        dictionary = key.DictionaryVersion,
        terms = key.TermsVersion,
        pipeline = key.PipelineVersion,
    };

    private static (int Removed, List<string> Hashes) Evict(SqliteConnection connection, SqliteTransaction transaction, long cutoff)
    {
        var hashes = connection.Query<string>(
            "SELECT DISTINCT content_hash FROM derived_content WHERE last_used_at < @cutoff",
            new { cutoff },
            transaction).AsList();
        int removed = connection.Execute("DELETE FROM derived_content WHERE last_used_at < @cutoff", new { cutoff }, transaction);

        long total = connection.ExecuteScalar<long>("SELECT COALESCE(SUM(size), 0) FROM derived_content", transaction: transaction);
        while (total > MaxTotalBytes)
        {
            List<(long RowId, string Hash, long Size)> oldest = connection.Query<(long, string, long)>(
                "SELECT rowid, content_hash, size FROM derived_content ORDER BY last_used_at, rowid LIMIT @limit",
                new { limit = EvictionBatch },
                transaction).AsList();
            if (oldest.Count == 0)
            {
                break;
            }

            foreach ((long rowId, string hash, long size) in oldest)
            {
                if (total <= MaxTotalBytes)
                {
                    break;
                }

                connection.Execute("DELETE FROM derived_content WHERE rowid = @rowId", new { rowId }, transaction);
                hashes.Add(hash);
                total -= size;
                removed++;
            }
        }

        return (removed, [.. hashes.Distinct(StringComparer.Ordinal)]);
    }

    private void Enqueue(Func<Task> work)
    {
        lock (_gate)
        {
            _pending = _pending.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

#pragma warning disable CA1031 // 背景寫入的任何失敗都只記錄：沒有快取只是下次重新轉換
    private async Task SaveAsync(DerivedContentKey key, string[][] pairs)
    {
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(pairs, Json);
            StoredContent stored = await _content.WriteAsync(bytes).ConfigureAwait(false);
            long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
            await _writer.ExecuteAsync(
                WritePriority.Background,
                ChangeOrigin.Maintenance,
                transaction => transaction.Connection.Execute(
                    """
                    INSERT INTO derived_content (message_id, body_hash, mode, engine_version, dictionary_version, terms_version, pipeline_version, content_hash, size, last_used_at)
                    SELECT @message, @body, @mode, @engine, @dictionary, @terms, @pipeline, @hash, @size, @now
                    WHERE EXISTS (SELECT 1 FROM message WHERE id = @message)
                    ON CONFLICT (message_id, body_hash, mode, engine_version, dictionary_version, terms_version, pipeline_version)
                    DO UPDATE SET content_hash = excluded.content_hash, size = excluded.size, last_used_at = excluded.last_used_at
                    """,
                    new
                    {
                        message = key.Message.Value,
                        body = key.BodyHash,
                        mode = DisplayConversionService.Name(key.Mode),
                        engine = key.EngineVersion,
                        dictionary = key.DictionaryVersion,
                        terms = key.TermsVersion,
                        pipeline = key.PipelineVersion,
                        hash = stored.Hash.Value,
                        size = stored.Length,
                        now,
                    },
                    transaction.Transaction)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            SaveFailed(_logger, key.Message.Value, exception.GetType().Name);
        }
    }

    private async Task TouchAsync(DerivedContentKey key, long now)
    {
        try
        {
            await _writer.ExecuteAsync(
                WritePriority.Background,
                ChangeOrigin.Maintenance,
                transaction => transaction.Connection.Execute(
                    "UPDATE derived_content SET last_used_at = @now WHERE " + KeyCondition,
                    new
                    {
                        now,
                        message = key.Message.Value,
                        body = key.BodyHash,
                        mode = DisplayConversionService.Name(key.Mode),
                        engine = key.EngineVersion,
                        dictionary = key.DictionaryVersion,
                        terms = key.TermsVersion,
                        pipeline = key.PipelineVersion,
                    },
                    transaction.Transaction)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            SaveFailed(_logger, key.Message.Value, exception.GetType().Name);
        }
    }
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the derived display content of message {MessageId} failed ({Reason}); the text is converted again")]
    private static partial void ReadFailed(ILogger logger, long messageId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Saving the derived display content of message {MessageId} failed ({Reason}); it is converted again next time")]
    private static partial void SaveFailed(ILogger logger, long messageId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Removed} derived display content entr(ies) and deleted {DeletedFiles} content file(s)")]
    private static partial void Collected(ILogger logger, int removed, int deletedFiles);
}

/// <summary>衍生內容參照的內容檔案：可以回收的快取，被回收後重新轉換即可。</summary>
public sealed class DerivedContentReferenceSource : IContentReferenceSource
{
    public bool IsEvictable => true;

    public IEnumerable<string> ReadReferencedHashes(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.Query<string>("SELECT DISTINCT content_hash FROM derived_content", transaction: transaction).AsList();
}
